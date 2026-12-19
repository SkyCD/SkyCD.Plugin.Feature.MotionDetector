using SkyCD.SDK.Services;
using SkyCD.SDK.Collections;
using SkyCD.SDK.Plugins;
using SkyCD.SDK.Capabilities.Catalog;
using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using OpenCvSharp;
using SkyCD.Plugin.Feature.MotionDetector.Configuration;
using SkyCD.Plugin.Feature.MotionDetector.Detectors;
using SkyCD.Plugin.Feature.MotionDetector.Exceptions;
using SkyCD.Plugin.Feature.MotionDetector.Models;
using SkyCD.UI.Localization;

using SkyCD.SDK.Capabilities.Logging;

namespace SkyCD.Plugin.Feature.MotionDetector.Capture;

/// <summary>
/// One configured source's capture loop: opens the stream, runs the detector, writes motion frames into the
/// physical destination folder and lets <see cref="DestinationWatcher"/> hand them to the catalog. The loop
/// always runs on a worker task and waits between frames, so it never blocks the UI thread or busy-polls.
/// </summary>
internal sealed class CaptureSourceRunner : IBackgroundTask
{
    private static readonly TimeSpan MinimumSaveInterval = TimeSpan.FromMilliseconds(200);
    private static readonly TimeSpan ReconnectDelay = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan LoopDelay = TimeSpan.FromSeconds(1);

    private readonly SourceConfiguration source;
    private readonly Func<SourceDetectorSettings> settings;
    private readonly ICatalogCollection catalog;
    private readonly ICatalogMediaToken token;
    private readonly Action<string> report;
    private readonly (double Latitude, double Longitude)? coordinates;
    private readonly CaptureOutputSettings output;
    private readonly Action<string>? reportDiskFull;
    private readonly string captureDirectory;
    private readonly string fileSourceId;
    private readonly CaptureRetention retention;
    private readonly ILogger? logger;
    private bool diskFullReported;
    private CancellationToken cancellation;
    private DestinationWatcher? watcher;
    private string? lastReported;

    public CaptureSourceRunner(SourceConfiguration source, Func<SourceDetectorSettings> settings,
        ICatalogCollection catalog, ICatalogMediaToken token, Action<string> report,
        (double Latitude, double Longitude)? coordinates = null, CaptureOutputSettings? output = null,
        Action<string>? reportDiskFull = null,
        ILogger? logger = null)
    {
        this.source = source;
        this.settings = settings;
        this.catalog = catalog;
        this.token = token;
        this.report = report;
        this.coordinates = coordinates;
        this.output = output ?? new CaptureOutputSettings();
        this.reportDiskFull = reportDiskFull;
        this.logger = logger;
        fileSourceId = Guid.TryParse(source.SourceId, out var id)
            ? id.ToString("N")
            : Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(source.SourceId)));
        captureDirectory = source.DestinationFolder;
        retention = new CaptureRetention(captureDirectory, this.output.RetentionBytes,
            path => watcher?.EnqueueExpired(path), fileSourceId,
            Path.Combine(captureDirectory, $".skycd-capture-{fileSourceId}"));
    }

    public int RescheduleInterval => 0;

    public async Task RunAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        cancellation = cancellationToken;
        try
        {
            Directory.CreateDirectory(captureDirectory);
            CaptureRetention.EnsureRegularDirectory(captureDirectory);
            watcher = new DestinationWatcher(source, catalog, token, Report, coordinates, captureDirectory,
                cancellationToken, logger);
        }
        catch (Exception exception) when (exception is System.IO.IOException or UnauthorizedAccessException
                                              or ArgumentException or NotSupportedException)
        {
            if (CaptureDisk.IsFull(source.DestinationFolder, exception))
            {
                ReportDiskFull();
            }
            logger?.Log(PluginLogLevel.Warning, "The capture output directory could not be opened.");
            Report(MotionDetectorKeys.Text.Format(MotionDetectorKeys.DestinationMissing,
                source.DestinationFolder));
            return;
        }

        logger?.Log(PluginLogLevel.Debug, "Starting a motion capture loop.");
        try
        {
            await CaptureAsync().ConfigureAwait(false);
        }
        finally
        {
            if (watcher is { } running)
            {
                using (running)
                {
                    await running.CompleteAsync().ConfigureAwait(false);
                }

                watcher = null;
            }
        }
    }

    private async Task CaptureAsync()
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
            Report(MotionDetectorKeys.Text.Get(MotionDetectorKeys.NativeUnavailable));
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
            if (!CaptureConnection.TryOpen(source, out var opened, out var error, cancellation) || opened is null)
            {
                Report(error ?? MotionDetectorKeys.Text.Get(MotionDetectorKeys.SourceOpenFailed));
                await DelayAsync(retryDelay).ConfigureAwait(false);
                continue;
            }

            using (opened)
            {
                await ReadFramesAsync(opened, detector, frameCoordinates).ConfigureAwait(false);
            }

            await DelayAsync(source.KindId == CaptureSourceKinds.File ? LoopDelay : retryDelay)
                .ConfigureAwait(false);
        }
    }

    private async Task ReadFramesAsync(CaptureConnection opened, IMotionDetector? detector,
        (double Latitude, double Longitude)? frameCoordinates)
    {
        using var frame = new Mat();
        using var gray = new Mat();
        var lastWriteAttempt = DateTimeOffset.MinValue;
        var interval = opened.FrameInterval;
        var videoInterval = interval > TimeSpan.FromMilliseconds(100) ? interval : TimeSpan.FromMilliseconds(100);
        var sourceUrl = CaptureSourceKinds.IsUrl(source.KindId) &&
            Uri.TryCreate(source.Location, UriKind.Absolute, out var address)
            ? address.GetComponents(UriComponents.SchemeAndServer | UriComponents.Path, UriFormat.UriEscaped)
            : null;
        var clipStarted = DateTimeOffset.MinValue;
        var lastMotion = DateTimeOffset.MinValue;
        VideoClipWriter? clip = null;
        Size clipSize = default;
        try
        {
            while (!cancellation.IsCancellationRequested)
            {
                var now = DateTimeOffset.UtcNow;
                if (!opened.Read(frame, cancellation) || frame.Empty())
                {
                    Report(MotionDetectorKeys.Text.Get(MotionDetectorKeys.SourceStreamEnded));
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
                                         ReportDiskFull, fileSourceId, null, null, sourceUrl) is { } path)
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
                watcher?.EnqueueExpired(path);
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
            logger.Log(PluginLogLevel.Warning, $"Motion capture could not write output ({exception?.GetType().Name ?? "unknown error"}).");
        }

        Report(exception is Mp4EncoderUnavailableException
            ? MotionDetectorKeys.Text.Get(MotionDetectorKeys.Mp4EncoderException)
            : MotionDetectorKeys.Text.Format(MotionDetectorKeys.FrameWriteFailed, source.DestinationFolder));
    }

    private void ReportDiskFull()
    {
        if (diskFullReported)
        {
            return;
        }

        diskFullReported = true;
        logger?.Log(PluginLogLevel.Warning, "Motion capture stopped writing because the destination disk is full.");
        Report(MotionDetectorKeys.Text.Format(MotionDetectorKeys.DiskFull, source.DestinationFolder));
        reportDiskFull?.Invoke(source.DestinationFolder);
    }

    private async Task DelayAsync(TimeSpan delay)
    {
        try
        {
            await Task.Delay(delay, cancellation).ConfigureAwait(false);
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
}
