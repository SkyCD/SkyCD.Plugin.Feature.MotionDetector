using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using FlashCap;
using OpenCvSharp;

namespace SkyCD.Plugin.Feature.MotionDetector.Capture;

/// <summary>Adapts FlashCap's push stream to the motion detector's frame reader.</summary>
internal sealed class WebcamCapture : IDisposable
{
    private static readonly TimeSpan FrameTimeout = TimeSpan.FromSeconds(3);
    private readonly CaptureDevice device;
    private readonly Channel<byte[]> frames;

    private WebcamCapture(CaptureDevice device, Channel<byte[]> frames)
    {
        this.device = device;
        this.frames = frames;
    }

    public static async Task<WebcamCapture?> OpenAsync(string id, CancellationToken cancellationToken)
    {
        foreach (var descriptor in DeviceEnumerator.Find(id))
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                if (await TryStartAsync(descriptor, cancellationToken).ConfigureAwait(false) is { } capture)
                {
                    return capture;
                }
            }
            catch (Exception exception) when (exception is ArgumentException or InvalidOperationException
                                                  or IOException or UnauthorizedAccessException or ExternalException
                                                  or NotSupportedException)
            {
                // The same camera may be available through a second backend.
            }
        }

        return null;
    }

    private static async Task<WebcamCapture?> TryStartAsync(CaptureDeviceDescriptor descriptor,
        CancellationToken cancellationToken)
    {
        var mode = descriptor.Characteristics
            .Where(mode => mode.PixelFormat != PixelFormats.Unknown)
            .OrderBy(mode => Math.Abs((long)mode.Width * mode.Height - 640L * 480))
            .ThenBy(mode => Math.Abs((double)mode.FramesPerSecond - 30))
            .FirstOrDefault();
        if (mode is null)
        {
            return null;
        }

        var frames = Channel.CreateBounded<byte[]>(new BoundedChannelOptions(1)
        {
            FullMode = BoundedChannelFullMode.DropOldest,
            SingleReader = true
        });
        CaptureDevice? device = await descriptor.OpenAsync(mode,
            buffer => { frames.Writer.TryWrite(buffer.Buffer.CopyImage()); }, cancellationToken)
            .ConfigureAwait(false);
        try
        {
            await device.StartAsync(cancellationToken).ConfigureAwait(false);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(FrameTimeout);
            try
            {
                if (await frames.Reader.WaitToReadAsync(timeout.Token).ConfigureAwait(false))
                {
                    var capture = new WebcamCapture(device, frames);
                    device = null;
                    return capture;
                }
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                // A backend that opens but delivers no frames should still fall back.
            }

            return null;
        }
        finally
        {
            if (device is not null)
            {
                frames.Writer.TryComplete();
                await device.DisposeAsync().ConfigureAwait(false);
            }
        }
    }

    public bool Read(Mat destination, CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(FrameTimeout);
        try
        {
            var bytes = frames.Reader.ReadAsync(timeout.Token).AsTask().GetAwaiter().GetResult();
            using var decoded = Cv2.ImDecode(bytes, ImreadModes.Color);
            if (decoded.Empty())
            {
                return false;
            }

            decoded.CopyTo(destination);
            return true;
        }
        catch (Exception exception) when (exception is OperationCanceledException or ChannelClosedException)
        {
            return false;
        }
    }

    public void Dispose()
    {
        frames.Writer.TryComplete();
        device.Dispose();
    }
}
