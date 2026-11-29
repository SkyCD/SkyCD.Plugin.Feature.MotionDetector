using System;
using System.Globalization;
using System.IO;
using System.Threading;
using OpenCvSharp;
using SkyCD.Plugin.Feature.MotionDetector.Configuration;
using SkyCD.Plugin.Feature.MotionDetector.Models;
using SkyCD.SDK.Capabilities.Sources;
using SkyCD.UI.Localization;

namespace SkyCD.Plugin.Feature.MotionDetector.Capture;

/// <summary>Opens the OpenCV capture for one configured source kind and owns the native handle.</summary>
internal sealed class CaptureConnection : IDisposable
{
    private CaptureConnection(VideoCapture capture)
    {
        Capture = capture;
    }

    private CaptureConnection(WebcamCapture webcam)
    {
        this.webcam = webcam;
    }

    private CaptureConnection(UrlVideoCapture urlCapture)
    {
        this.urlCapture = urlCapture;
    }

    private VideoCapture? Capture { get; }
    private readonly WebcamCapture? webcam;
    private readonly UrlVideoCapture? urlCapture;

    private int disposed;

    public static bool TryOpen(SourceConfiguration source, out CaptureConnection? connection,
        out string? error, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        connection = null;
        error = null;

        if (!NativeOpenCv.EnsureLoaded())
        {
            error = LocalizationService.Current.Get(MotionDetectorKeys.NativeUnavailable);
            return false;
        }

        VideoCapture? capture = null;
        try
        {
            var isDevice = source.KindId == CaptureSourceKinds.Device;
            if (isDevice && DeviceEnumerator.IsWebcamId(source.Location))
            {
                var webcam = WebcamCapture.OpenAsync(source.Location, cancellationToken).GetAwaiter().GetResult();
                if (webcam is not null)
                {
                    connection = new CaptureConnection(webcam);
                    return true;
                }

                error = LocalizationService.Current.Get(MotionDetectorKeys.SourceOpenFailed);
                return false;
            }

            capture = new VideoCapture();
            if (isDevice)
            {
                if (!TryParseDeviceLocation(source.Location, out var index, out var backend))
                {
                    error = LocalizationService.Current.Get(MotionDetectorKeys.SourceOpenFailed);
                    return false;
                }

                capture.Open(index, backend);
            }
            else if (CaptureSourceKinds.IsUrl(source.KindId))
            {
                if (!Uri.TryCreate(source.Location, UriKind.Absolute, out var url))
                {
                    error = LocalizationService.Current.Get(MotionDetectorKeys.SourceUrlInvalid);
                    return false;
                }

                url = StreamExamples.Resolve(url);
                var location = url.OriginalString;
                if (url.Scheme == "mms")
                {
                    // FFmpeg exposes the HTTP and TCP variants as separate protocols.
                    var endpoint = location[(location.IndexOf(':') + 1)..];
                    var networkCapture = UrlVideoCapture.TryOpen("mmsh:" + endpoint, cancellationToken);
                    if (networkCapture is null && !cancellationToken.IsCancellationRequested)
                    {
                        networkCapture = UrlVideoCapture.TryOpen("mmst:" + endpoint, cancellationToken);
                    }
                    if (networkCapture is not null)
                    {
                        connection = new CaptureConnection(networkCapture);
                        return true;
                    }
                    cancellationToken.ThrowIfCancellationRequested();
                    if (!capture.Open("mmsh:" + endpoint, VideoCaptureAPIs.ANY) &&
                        !cancellationToken.IsCancellationRequested)
                    {
                        capture.Open("mmst:" + endpoint, VideoCaptureAPIs.ANY);
                    }
                }
                else
                {
                    if (UrlVideoCapture.TryOpen(location, cancellationToken) is { } networkCapture)
                    {
                        connection = new CaptureConnection(networkCapture);
                        return true;
                    }
                    cancellationToken.ThrowIfCancellationRequested();
                    capture.Open(location, VideoCaptureAPIs.ANY);
                }
            }
            else
            {
                if (!File.Exists(source.Location))
                {
                    error = LocalizationService.Current.Get(MotionDetectorKeys.SourceFileMissing);
                    return false;
                }

                capture.Open(source.Location, VideoCaptureAPIs.ANY);
            }

            if (!capture.IsOpened())
            {
                error = LocalizationService.Current.Get(MotionDetectorKeys.SourceOpenFailed);
                return false;
            }

            connection = new CaptureConnection(capture);
            capture = null;
            return true;
        }
        catch (Exception exception) when (exception is OpenCVException or ArgumentException
                                              or DllNotFoundException or BadImageFormatException
                                              or InvalidOperationException or IOException or UnauthorizedAccessException
                                              or System.Runtime.InteropServices.ExternalException or NotSupportedException
                                              or OperationCanceledException)
        {
            error = LocalizationService.Current.Get(MotionDetectorKeys.SourceOpenFailed);
            return false;
        }
        finally
        {
            capture?.Dispose();
        }
    }

    internal static bool TryParseDeviceLocation(string location, out int index, out VideoCaptureAPIs backend)
    {
        backend = OperatingSystem.IsWindows() ? VideoCaptureAPIs.DSHOW : VideoCaptureAPIs.ANY;
        return int.TryParse(location, NumberStyles.Integer, CultureInfo.InvariantCulture, out index) && index >= 0;
    }

    public bool Read(Mat frame, CancellationToken cancellationToken) =>
        webcam?.Read(frame, cancellationToken) ?? urlCapture?.Read(frame, cancellationToken) ?? Capture!.Read(frame);

    /// <summary>Milliseconds between reads; a source that reports no usable frame rate is polled at 10 fps.</summary>
    public TimeSpan FrameInterval
    {
        get
        {
            if (webcam is not null)
            {
                return TimeSpan.Zero;
            }

            var fps = urlCapture?.Fps ?? Capture!.Fps;
            if (!double.IsFinite(fps) || fps <= 0.5 || fps > 120)
            {
                return TimeSpan.FromMilliseconds(100);
            }

            return TimeSpan.FromMilliseconds(Math.Max(30, 1000 / fps));
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref disposed, 1) == 0)
        {
            webcam?.Dispose();
            urlCapture?.Dispose();
            Capture?.Dispose();
        }
    }
}
