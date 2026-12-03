using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using OpenCvSharp;
using SkyCD.UI.Capture;
using SkyCD.Plugin.Feature.MotionDetector.Configuration;
using SkyCD.Plugin.Feature.MotionDetector.Detectors;
using SkyCD.Plugin.Feature.MotionDetector.Exceptions;
using SkyCD.Plugin.Feature.MotionDetector.Models;
using SkyCD.SDK.Capabilities.Sources;
using SkyCD.UI.Localization;

using SkyCD.SDK.Capabilities.Logging;

namespace SkyCD.Plugin.Feature.MotionDetector.Capture;

/// <summary>
/// One configured source's capture loop: opens the stream, runs the detector, writes motion frames into the
/// physical destination folder and lets <see cref="DestinationWatcher"/> hand them to the catalog. The loop
/// always runs on a worker task and waits between frames, so it never blocks the UI thread or busy-polls.
/// </summary>
internal sealed class CaptureSourceRunner : IDisposable
{
    private static readonly TimeSpan MinimumSaveInterval = TimeSpan.FromMilliseconds(200);
    private static readonly TimeSpan ReconnectDelay = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan LoopDelay = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan PauseCheckInterval = TimeSpan.FromMilliseconds(300);

    private readonly SourceConfiguration source;
    private readonly Func<SourceDetectorSettings> settings;
    private readonly ISourceFactoryHostApi host;
    private readonly Action<string> report;
    private readonly string? catalogParentId;
    private readonly (double Latitude, double Longitude)? coordinates;
    private readonly CaptureOutputSettings output;
    private readonly Action<string>? reportDiskFull;
    private readonly string captureDirectory;
    private readonly string fileSourceId;
    private readonly CaptureRetention retention;
    private readonly IPluginLogger? logger;
    private bool diskFullReported;
    private readonly CancellationTokenSource cancellation;
    private readonly CancellationToken catalogToken;
    private DestinationWatcher? watcher;
    private Task? loop;
    private int started;
    private string? lastReported;

    public CaptureSourceRunner(SourceConfiguration source, Func<SourceDetectorSettings> settings,
        ISourceFactoryHostApi host, Action<string> report, string? catalogParentId = null,
        (double Latitude, double Longitude)? coordinates = null, CaptureOutputSettings? output = null,
        Action<string>? reportDiskFull = null, CancellationToken catalogToken = default,
        IPluginLogger? logger = null)
    {
        this.source = source;
        this.settings = settings;
        this.host = host;
        this.report = report;
        this.catalogParentId = catalogParentId;
        this.coordinates = coordinates;
        this.output = output ?? new CaptureOutputSettings();
        this.reportDiskFull = reportDiskFull;
        this.catalogToken = catalogToken;
        this.logger = logger;
        cancellation = CancellationTokenSource.CreateLinkedTokenSource(catalogToken);
        fileSourceId = Guid.TryParse(source.SourceId, out var id)
            ? id.ToString("N")
            : Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(source.SourceId)));
        captureDirectory = source.DestinationFolder;
        retention = new CaptureRetention(captureDirectory, this.output.RetentionBytes,
            path => watcher?.EnqueueExpired(path), fileSourceId,
            Path.Combine(captureDirectory, $".skycd-capture-{fileSourceId}"));
    }

    public string SourceId => source.SourceId;

    public void Start()
    {
        if (catalogToken.IsCancellationRequested || Interlocked.Exchange(ref started, 1) == 1)
        {
            return;
        }

        try
        {
            Directory.CreateDirectory(captureDirectory);
            CaptureRetention.EnsureRegularDirectory(captureDirectory);
            watcher = new DestinationWatcher(source, host, Report, catalogParentId, coordinates, captureDirectory,
                catalogToken, logger);
        }
        catch (Exception exception) when (exception is System.IO.IOException or UnauthorizedAccessException
                                              or ArgumentException or NotSupportedException)
        {
            if (CaptureDisk.IsFull(source.DestinationFolder, exception))
            {
                ReportDiskFull();
            }
            logger?.Log(PluginLogLevel.Warning, "The capture output directory could not be opened.");
            Interlocked.Exchange(ref started, 0);
            Report(LocalizationService.Current.Format(MotionDetectorKeys.DestinationMissing,
                source.DestinationFolder));
            return;
        }

        logger?.Log(PluginLogLevel.Debug, "Starting a motion capture loop.");
        loop = Task.Run(RunAsync);
    }

    private async Task RunAsync()
    {
        try
        {
            retention.Initialize();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            ReportOutputError(exception);
            return;
        }

        var retryDelay = PublicWebcamDirectory.IsSnapshot(source.Location)
            ? PublicWebcamDirectory.SnapshotInterval
            : ReconnectDelay;
        if (!NativeOpenCv.EnsureLoaded())
        {
            logger?.Log(PluginLogLevel.Warning, "Motion capture cannot start because the native decoder is unavailable.");
            Report(LocalizationService.Current.Get(MotionDetectorKeys.NativeUnavailable));
            return;
        }

        var current = settings();
        var frameCoordinates = coordinates;
        if (frameCoordinates is null && CaptureSourceKinds.IsUrl(source.KindId))
        {
            frameCoordinates = await PublicWebcamDirectory.FindCoordinatesAsync(source.Location).ConfigureAwait(false);
        }

        var detectorId = current.DetectorId ?? DetectorCatalog.FrameDifference;
        using var detector = DetectorCatalog.Create(detectorId, current.Parameters);
        while (!cancellation.IsCancellationRequested)
        {
            if (!host.IsCatalogOpen)
            {
                await DelayAsync(TimeSpan.FromSeconds(1)).ConfigureAwait(false);
                continue;
            }

            if (IsPaused())
            {
                await DelayAsync(PauseCheckInterval).ConfigureAwait(false);
                continue;
            }

            if (!CaptureConnection.TryOpen(source, out var opened, out var error, cancellation.Token) || opened is null)
            {
                Report(error ?? LocalizationService.Current.Get(MotionDetectorKeys.SourceOpenFailed));
                await DelayAsync(retryDelay).ConfigureAwait(false);
                continue;
            }

            using (opened)
            {
                await ReadFramesAsync(opened, detector, frameCoordinates).ConfigureAwait(false);
            }

            await DelayAsync(IsPaused() ? PauseCheckInterval
                : source.KindId == CaptureSourceKinds.File ? LoopDelay : retryDelay)
                .ConfigureAwait(false);
        }
    }

    private async Task ReadFramesAsync(CaptureConnection opened, IMotionDetector? detector,
        (double Latitude, double Longitude)? frameCoordinates)
    {
        using var frame = new Mat();
        using var gray = new Mat();
        var lastWriteAttempt = DateTimeOffset.MinValue;
        var nextPauseCheck = DateTimeOffset.MinValue;
        var interval = opened.FrameInterval;
        var videoInterval = interval > TimeSpan.FromMilliseconds(100) ? interval : TimeSpan.FromMilliseconds(100);
        var sourceUrl = CaptureSourceKinds.IsUrl(source.KindId) ? source.Location : null;
        var clipStarted = DateTimeOffset.MinValue;
        var lastMotion = DateTimeOffset.MinValue;
        VideoClipWriter? clip = null;
        Size clipSize = default;
        try
        {
            while (!cancellation.IsCancellationRequested && host.IsCatalogOpen)
            {
                var now = DateTimeOffset.UtcNow;
                if (now >= nextPauseCheck)
                {
                    if (IsPaused())
                    {
                        return;
                    }

                    nextPauseCheck = now + PauseCheckInterval;
                }

                if (!opened.Read(frame, cancellation.Token) || frame.Empty())
                {
                    Report(LocalizationService.Current.Get(MotionDetectorKeys.SourceStreamEnded));
                    return;
                }
                if (cancellation.IsCancellationRequested)
                {
                    return;
                }

                Cv2.CvtColor(frame, gray, ColorConversionCodes.BGR2GRAY);
                var captured = DateTimeOffset.Now;
                var outcome = detector?.Process(frame, gray);
                var detected = outcome?.MotionDetected == true;
                if (detected)
                {
                    lastMotion = captured;
                }

                if (clip is not null && (captured - lastMotion >= TimeSpan.FromSeconds(2) ||
                                         captured - clipStarted >= TimeSpan.FromMinutes(1) || frame.Size() != clipSize))
                {
                    FinishClip(clip);
                    clip = null;
                }

                var writeInterval = output.IsVideo ? videoInterval : MinimumSaveInterval;
                if ((detected || clip is not null) && captured - lastWriteAttempt >= writeInterval)
                {
                    lastWriteAttempt = captured;
                    try
                    {
                        if (CaptureDisk.IsFull(captureDirectory, requiredBytes: output.IsVideo ? 1024 * 1024 : 1))
                        {
                            ReportDiskFull();
                        }
                        else
                        {
                            if (output.IncludeRegions && outcome is { } regions)
                            {
                                DetectorOverlay.DrawRegions(frame, regions);
                            }

                            if (output.IsVideo)
                            {
                                if (clip is null)
                                {
                                    clipSize = frame.Size();
                                    clip = new VideoClipWriter(captureDirectory, captured, output, clipSize,
                                        1 / videoInterval.TotalSeconds, fileSourceId, sourceUrl, frameCoordinates);
                                    clipStarted = captured;
                                    watcher?.EnqueueTemporary(clip.TemporaryPath);
                                }

                                clip.Write(frame);
                                if (CaptureDisk.IsFull(captureDirectory, requiredBytes: 1024 * 1024))
                                {
                                    ReportDiskFull();
                                }
                                else
                                {
                                    diskFullReported = false;
                                }
                            }
                            else if (FrameWriter.TryWrite(frame, captureDirectory, captured, frameCoordinates, output.Format,
                                         ReportDiskFull, fileSourceId, path => watcher?.EnqueueTemporary(path),
                                         path => watcher?.EnqueueExpired(path), sourceUrl) is { } path)
                            {
                                Publish(path);
                            }
                            else if (!diskFullReported)
                            {
                                ReportOutputError();
                            }
                        }
                    }
                    catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or OpenCVException)
                    {
                        if (clip is not null)
                        {
                            clip.Dispose();
                            watcher?.EnqueueExpired(clip.TemporaryPath);
                        }
                        clip = null;
                        ReportOutputError(exception);
                    }
                }

                await DelayAsync(interval).ConfigureAwait(false);
            }
        }
        finally
        {
            if (clip is not null)
            {
                FinishClip(clip);
            }
        }
    }

    private void FinishClip(VideoClipWriter clip)
    {
        using (clip)
        {
            try
            {
                Publish(clip.Complete());
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or OpenCVException)
            {
                watcher?.EnqueueExpired(clip.TemporaryPath);
                ReportOutputError(exception);
            }
        }
    }

    private void Publish(string path)
    {
        diskFullReported = false;
        try
        {
            retention.Register(path);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            ReportOutputError(exception);
        }
        finally
        {
            if (File.Exists(path))
            {
                watcher?.Enqueue(path);
            }
            else
            {
                watcher?.EnqueueExpired(Path.ChangeExtension(path, ".tmp"));
            }
        }
    }

    private void ReportOutputError(Exception? exception = null)
    {
        if (CaptureDisk.IsFull(source.DestinationFolder, exception))
        {
            ReportDiskFull();
            return;
        }

        if (logger?.IsEnabled(PluginLogLevel.Warning) == true)
        {
            logger.Log(PluginLogLevel.Warning, $"Motion capture could not write output ({exception.GetType().Name}).");
        }

        Report(exception is Mp4EncoderUnavailableException
            ? LocalizationService.Current.Get(MotionDetectorKeys.Mp4EncoderUnavailable)
            : LocalizationService.Current.Format(MotionDetectorKeys.FrameWriteFailed, source.DestinationFolder));
    }

    private void ReportDiskFull()
    {
        if (diskFullReported)
        {
            return;
        }

        diskFullReported = true;
        logger?.Log(PluginLogLevel.Warning, "Motion capture stopped writing because the destination disk is full.");
        Report(LocalizationService.Current.Format(MotionDetectorKeys.DiskFull, source.DestinationFolder));
        reportDiskFull?.Invoke(source.DestinationFolder);
    }

    private bool IsPaused() =>
        host is ICaptureFolderPauseState pauseState &&
        pauseState.IsCapturePaused(source.SourceId, source.CatalogFolder, catalogParentId);

    private async Task DelayAsync(TimeSpan delay)
    {
        try
        {
            await Task.Delay(delay, cancellation.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            // Shutdown.
        }
    }

    /// <summary>Reports a message only when it differs from the previous one, so a dead camera cannot spam.</summary>
    private void Report(string message)
    {
        if (string.Equals(lastReported, message, StringComparison.Ordinal))
        {
            return;
        }

        lastReported = message;
        report(message);
    }

    public async Task StopAsync()
    {
        cancellation.Cancel();
        try
        {
            if (loop is not null)
            {
                await loop.WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);
            }
        }
        catch (Exception exception) when (exception is TimeoutException or OperationCanceledException)
        {
            // The worker releases the connection when the outstanding read returns.
        }
        finally
        {
            if (watcher is not null)
            {
                await watcher.CompleteAsync().ConfigureAwait(false);
                watcher.Dispose();
            }
        }
    }

    public void Dispose() => cancellation.Dispose();
}
