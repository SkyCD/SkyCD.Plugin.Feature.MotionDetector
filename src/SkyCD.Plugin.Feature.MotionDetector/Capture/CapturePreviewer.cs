using System;
using System.Threading;
using System.Threading.Tasks;
using OpenCvSharp;
using SkyCD.Plugin.Feature.MotionDetector.Configuration;
using SkyCD.Plugin.Feature.MotionDetector.Detectors;
using SkyCD.Plugin.Feature.MotionDetector.Models;
using SkyCD.SDK.Capabilities.Sources;
using SkyCD.UI.Localization;

namespace SkyCD.Plugin.Feature.MotionDetector.Capture;

/// <summary>Captures one annotated frame for the Add To List preview dialog.</summary>
internal static class CapturePreviewer
{
    private const int WarmupFrames = 12;
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan PreviewFrameInterval = TimeSpan.FromMilliseconds(80);

    public static Task StreamAsync(SourceConfiguration source, SourceDetectorSettings settings,
        Func<SourcePreviewResult, Task> publish, CancellationToken cancellationToken) =>
        Task.Run(async () =>
        {
            if (!NativeOpenCv.EnsureLoaded())
            {
                await publish(SourcePreviewResult.Failed(
                    LocalizationService.Current.Get(MotionDetectorKeys.NativeUnavailable))).ConfigureAwait(false);
                return;
            }

            using var detector = DetectorCatalog.Create(settings.DetectorId, settings.Parameters);
            using var frame = new Mat();
            using var gray = new Mat();
            while (!cancellationToken.IsCancellationRequested)
            {
                if (!CaptureConnection.TryOpen(source, out var connection, out var error, cancellationToken) ||
                    connection is null)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    await publish(SourcePreviewResult.Failed(error ??
                        LocalizationService.Current.Get(MotionDetectorKeys.SourceOpenFailed))).ConfigureAwait(false);
                    return;
                }

                var receivedFrames = false;
                using (connection)
                {
                    var interval = connection.FrameInterval > PreviewFrameInterval
                        ? connection.FrameInterval
                        : PreviewFrameInterval;
                    while (!cancellationToken.IsCancellationRequested)
                    {
                        var clock = System.Diagnostics.Stopwatch.StartNew();
                        if (!connection.Read(frame, cancellationToken) || frame.Empty())
                        {
                            break;
                        }

                        receivedFrames = true;
                        Cv2.CvtColor(frame, gray, ColorConversionCodes.BGR2GRAY);
                        var outcome = detector?.Process(frame, gray)
                                      ?? new DetectionOutcome(true, 0, Array.Empty<Rect>());
                        DetectorOverlay.DrawRegions(frame, outcome);
                        Cv2.ImEncode(".jpg", frame, out var image);
                        await publish(SourcePreviewResult.Captured(image)).ConfigureAwait(false);

                        var remaining = interval - clock.Elapsed;
                        if (remaining > TimeSpan.Zero)
                        {
                            await Task.Delay(remaining, cancellationToken).ConfigureAwait(false);
                        }
                    }
                }

                cancellationToken.ThrowIfCancellationRequested();
                if (!receivedFrames || source.KindId == CaptureSourceKinds.Device)
                {
                    await publish(SourcePreviewResult.Failed(
                        LocalizationService.Current.Get(MotionDetectorKeys.PreviewFailed))).ConfigureAwait(false);
                    return;
                }

                // Finite clips loop, and image endpoints can yield a single frame per connection.
                var delay = PublicWebcamDirectory.IsSnapshot(source.Location)
                    ? PublicWebcamDirectory.SnapshotInterval
                    : TimeSpan.FromMilliseconds(300);
                await Task.Delay(delay, cancellationToken).ConfigureAwait(false);
            }
        }, cancellationToken);

    public static async Task<SourcePreviewResult> CaptureAsync(SourceConfiguration source,
        SourceDetectorSettings settings, CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(Timeout);
        try
        {
            return await Task.Run(() => Capture(source, settings, timeout.Token), timeout.Token)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return SourcePreviewResult.Failed(
                LocalizationService.Current.Get(MotionDetectorKeys.PreviewFailed));
        }
    }

    private static SourcePreviewResult Capture(SourceConfiguration source,
        SourceDetectorSettings settings, CancellationToken cancellationToken)
    {
        if (!CaptureConnection.TryOpen(source, out var connection, out var error, cancellationToken) || connection is null)
        {
            return SourcePreviewResult.Failed(error ??
                LocalizationService.Current.Get(MotionDetectorKeys.SourceOpenFailed));
        }

        using (connection)
        using (var detector = DetectorCatalog.Create(settings.DetectorId, settings.Parameters))
        using (var frame = new Mat())
        using (var gray = new Mat())
        using (var best = new Mat())
        {
            var bestScore = -1.0;
            DetectionOutcome bestOutcome = default;
            for (var index = 0; index < WarmupFrames; index++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!connection.Read(frame, cancellationToken) || frame.Empty())
                {
                    break;
                }

                Cv2.CvtColor(frame, gray, ColorConversionCodes.BGR2GRAY);
                var outcome = detector?.Process(frame, gray)
                              ?? new DetectionOutcome(true, 0, Array.Empty<Rect>());
                if (index == 0 || outcome.Score > bestScore)
                {
                    bestScore = outcome.Score;
                    bestOutcome = outcome;
                    frame.CopyTo(best);
                }

                if (connection.FrameInterval > TimeSpan.FromMilliseconds(40))
                {
                    Thread.Sleep(connection.FrameInterval);
                }
            }

            if (best.Empty())
            {
                return SourcePreviewResult.Failed(
                    LocalizationService.Current.Get(MotionDetectorKeys.SourceStreamEnded));
            }

            DetectorOverlay.Draw(best, settings.DetectorId, bestOutcome);
            Cv2.ImEncode(".png", best, out var image);
            return SourcePreviewResult.Captured(image);
        }
    }
}
