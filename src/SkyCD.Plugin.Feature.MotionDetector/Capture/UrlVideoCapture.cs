using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using FFmpeg.AutoGen.Abstractions;
using OpenCvSharp;

namespace SkyCD.Plugin.Feature.MotionDetector.Capture;

/// <summary>Reads URL sources with the network-enabled FFmpeg libraries bundled with the plugin.</summary>
internal sealed unsafe class UrlVideoCapture : IDisposable
{
    private readonly AVIOInterruptCB_callback interrupt;
    private readonly byte*[] destination = new byte*[4];
    private readonly int[] stride = new int[4];
    private AVFormatContext* input;
    private AVCodecContext* codec;
    private AVFrame* frame;
    private AVPacket* packet;
    private SwsContext* scaler;
    private int streamIndex;
    private CancellationToken cancellation;
    private long deadline;
    private bool endOfStream;

    private UrlVideoCapture() => interrupt = _ => cancellation.IsCancellationRequested ||
        Environment.TickCount64 >= deadline ? 1 : 0;

    public double Fps { get; private set; }

    public static UrlVideoCapture? TryOpen(string location, CancellationToken cancellationToken)
    {
        var reader = new UrlVideoCapture();
        try
        {
            BundledFfmpeg.EnsureLoaded();
            if (reader.Open(location, cancellationToken))
            {
                return reader;
            }
        }
        catch (Exception error) when (error is DllNotFoundException or EntryPointNotFoundException or
                                           BadImageFormatException or NotSupportedException)
        {
            // The caller can still try the OpenCV backend.
        }
        reader.Dispose();
        return null;
    }

    private bool Open(string location, CancellationToken cancellationToken)
    {
        cancellation = cancellationToken;
        deadline = Environment.TickCount64 + 10_000;
        var context = ffmpeg.avformat_alloc_context();
        if (context is null)
        {
            return false;
        }
        context->interrupt_callback.callback = interrupt;
        var result = ffmpeg.avformat_open_input(&context, location, null, null);
        input = context;
        if (result < 0 || ffmpeg.avformat_find_stream_info(input, null) < 0)
        {
            return false;
        }

        AVCodec* decoder = null;
        streamIndex = ffmpeg.av_find_best_stream(input, AVMediaType.AVMEDIA_TYPE_VIDEO, -1, -1, &decoder, 0);
        if (streamIndex < 0 || decoder is null)
        {
            return false;
        }
        var stream = input->streams[streamIndex];
        codec = ffmpeg.avcodec_alloc_context3(decoder);
        frame = ffmpeg.av_frame_alloc();
        packet = ffmpeg.av_packet_alloc();
        if (codec is null || frame is null || packet is null ||
            ffmpeg.avcodec_parameters_to_context(codec, stream->codecpar) < 0 ||
            ffmpeg.avcodec_open2(codec, decoder, null) < 0)
        {
            return false;
        }

        var rate = ffmpeg.av_guess_frame_rate(input, stream, null);
        Fps = rate.den > 0 ? rate.num / (double)rate.den : 0;
        return true;
    }

    public bool Read(Mat output, CancellationToken cancellationToken)
    {
        cancellation = cancellationToken;
        deadline = Environment.TickCount64 + 5_000;
        while (!cancellationToken.IsCancellationRequested && Environment.TickCount64 < deadline)
        {
            var result = ffmpeg.avcodec_receive_frame(codec, frame);
            if (result >= 0)
            {
                return ConvertFrame(output);
            }
            if (result is not (-11 or -35) || endOfStream)
            {
                return false;
            }

            if (ffmpeg.av_read_frame(input, packet) < 0)
            {
                endOfStream = true;
                if (ffmpeg.avcodec_send_packet(codec, null) < 0)
                {
                    return false;
                }
                continue;
            }
            try
            {
                if (packet->stream_index == streamIndex && ffmpeg.avcodec_send_packet(codec, packet) < 0)
                {
                    return false;
                }
            }
            finally
            {
                ffmpeg.av_packet_unref(packet);
            }
        }
        return false;
    }

    private bool ConvertFrame(Mat output)
    {
        scaler = ffmpeg.sws_getCachedContext(scaler, frame->width, frame->height, (AVPixelFormat)frame->format,
            frame->width, frame->height, AVPixelFormat.AV_PIX_FMT_BGR24, (int)SwsFlags.SWS_BILINEAR, null, null, null);
        if (scaler is null)
        {
            return false;
        }
        output.Create(frame->height, frame->width, MatType.CV_8UC3);
        destination[0] = output.DataPointer;
        stride[0] = checked((int)output.Step());
        return ffmpeg.sws_scale(scaler, frame->data, frame->linesize, 0, frame->height, destination, stride) > 0;
    }

    public void Dispose()
    {
        if (scaler is not null)
        {
            ffmpeg.sws_freeContext(scaler);
        }
        var currentPacket = packet;
        var currentFrame = frame;
        var currentCodec = codec;
        var currentInput = input;
        if (currentPacket is not null)
        {
            ffmpeg.av_packet_free(&currentPacket);
        }
        if (currentFrame is not null)
        {
            ffmpeg.av_frame_free(&currentFrame);
        }
        if (currentCodec is not null)
        {
            ffmpeg.avcodec_free_context(&currentCodec);
        }
        if (currentInput is not null)
        {
            ffmpeg.avformat_close_input(&currentInput);
        }
        GC.KeepAlive(interrupt);
    }
}
