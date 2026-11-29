using System;
using System.IO;
using System.Runtime.InteropServices;
using FFmpeg.AutoGen.Abstractions;
using OpenCvSharp;
using SkyCD.Plugin.Feature.MotionDetector.Exceptions;

namespace SkyCD.Plugin.Feature.MotionDetector.Capture;

/// <summary>Writes MPEG-4 video directly into an MP4 container using the bundled shared libraries.</summary>
internal sealed unsafe class Mp4ClipWriter : IDisposable
{
    private readonly Mat resized = new();
    private readonly Mat yuv = new();
    private AVFormatContext* output;
    private AVCodecContext* codec;
    private AVStream* stream;
    private AVFrame* frame;
    private AVPacket* packet;
    private long frameNumber;

    public Mp4ClipWriter(string path, Size size, double fps, CaptureFileMetadata metadata)
    {
        try
        {
            BundledFfmpeg.EnsureLoaded();
            Open(path, size, fps, metadata);
        }
        catch (Exception exception) when (exception is DllNotFoundException or EntryPointNotFoundException
                                              or BadImageFormatException or NotSupportedException)
        {
            Dispose();
            throw new Mp4EncoderUnavailableException(exception);
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    private void Open(string path, Size size, double fps, CaptureFileMetadata metadata)
    {
        AVFormatContext* container = null;
        var status = ffmpeg.avformat_alloc_output_context2(&container, null, "mp4", path);
        output = container;
        Check(status);
        var encoder = ffmpeg.avcodec_find_encoder(AVCodecID.AV_CODEC_ID_MPEG4);
        if (encoder is null)
        {
            throw new Mp4EncoderUnavailableException();
        }

        codec = ffmpeg.avcodec_alloc_context3(encoder);
        stream = ffmpeg.avformat_new_stream(output, null);
        frame = ffmpeg.av_frame_alloc();
        packet = ffmpeg.av_packet_alloc();
        if (codec is null || stream is null || frame is null || packet is null)
        {
            throw new IOException("Could not allocate the MP4 writer.");
        }

        codec->width = Math.Max(2, size.Width & ~1);
        codec->height = Math.Max(2, size.Height & ~1);
        codec->pix_fmt = AVPixelFormat.AV_PIX_FMT_YUV420P;
        codec->framerate = ffmpeg.av_d2q(fps, 10000);
        codec->time_base = new AVRational { num = codec->framerate.den, den = codec->framerate.num };
        codec->bit_rate = Math.Clamp((long)(codec->width * (double)codec->height * fps / 5), 200_000, 20_000_000);
        codec->flags |= ffmpeg.AV_CODEC_FLAG_GLOBAL_HEADER;
        Check(ffmpeg.avcodec_open2(codec, encoder, null));
        Check(ffmpeg.avcodec_parameters_from_context(stream->codecpar, codec));
        stream->time_base = codec->time_base;
        stream->avg_frame_rate = codec->framerate;
        frame->format = (int)codec->pix_fmt;
        frame->width = codec->width;
        frame->height = codec->height;
        Check(ffmpeg.av_frame_get_buffer(frame, 32));

        Check(ffmpeg.av_dict_set(&output->metadata, "creation_time", metadata.Timestamp, 0));
        Check(ffmpeg.av_dict_set(&output->metadata, "software", CaptureFileMetadata.Software, 0));
        if (metadata.Source is { } source)
        {
            Check(ffmpeg.av_dict_set(&output->metadata, "source", source, 0));
        }
        if (metadata.Location is { } location)
        {
            Check(ffmpeg.av_dict_set(&output->metadata, "com.apple.quicktime.location.ISO6709", location, 0));
        }
        Check(ffmpeg.avio_open(&output->pb, path, ffmpeg.AVIO_FLAG_WRITE));
        AVDictionary* options = null;
        try
        {
            Check(ffmpeg.av_dict_set(&options, "movflags", "use_metadata_tags", 0));
            Check(ffmpeg.avformat_write_header(output, &options));
        }
        finally
        {
            ffmpeg.av_dict_free(&options);
        }
    }

    public void Write(Mat source)
    {
        var size = new Size(codec->width, codec->height);
        if (source.Size() != size)
        {
            Cv2.Resize(source, resized, size, interpolation: InterpolationFlags.Area);
            source = resized;
        }

        Cv2.CvtColor(source, yuv, ColorConversionCodes.BGR2YUV_I420);
        Check(ffmpeg.av_frame_make_writable(frame));
        var data = yuv.DataPointer;
        for (var plane = 0; plane < 3; plane++)
        {
            var width = plane == 0 ? size.Width : size.Width / 2;
            var height = plane == 0 ? size.Height : size.Height / 2;
            for (var row = 0; row < height; row++)
            {
                Buffer.MemoryCopy(data, frame->data[(uint)plane] + row * frame->linesize[(uint)plane], width, width);
                data += width;
            }
        }
        frame->pts = frameNumber++;
        frame->duration = 1;
        Encode(frame);
    }

    public void Complete()
    {
        Encode(null);
        Check(ffmpeg.av_write_trailer(output));
        Check(ffmpeg.avio_closep(&output->pb));
    }

    private void Encode(AVFrame* input)
    {
        Check(ffmpeg.avcodec_send_frame(codec, input));
        while (true)
        {
            var status = ffmpeg.avcodec_receive_packet(codec, packet);
            if (status == ffmpeg.AVERROR_EOF || (input is not null && status is -11 or -35))
            {
                return;
            }
            Check(status);
            try
            {
                if (packet->duration <= 0)
                {
                    packet->duration = 1;
                }
                ffmpeg.av_packet_rescale_ts(packet, codec->time_base, stream->time_base);
                packet->stream_index = stream->index;
                Check(ffmpeg.av_interleaved_write_frame(output, packet));
            }
            finally
            {
                ffmpeg.av_packet_unref(packet);
            }
        }
    }

    private static void Check(int result)
    {
        if (result >= 0)
        {
            return;
        }

        // AVERROR is the negative errno. Windows and Unix share ENOSPC (28).
        if (result == -28)
        {
            throw new IOException("The capture drive is full.", unchecked((int)0x80070070));
        }
        var message = stackalloc byte[256];
        ffmpeg.av_strerror(result, message, 256);
        throw new IOException(Marshal.PtrToStringUTF8((nint)message));
    }

    public void Dispose()
    {
        if (packet is not null)
        {
            var handle = packet;
            ffmpeg.av_packet_free(&handle);
            packet = null;
        }
        if (frame is not null)
        {
            var handle = frame;
            ffmpeg.av_frame_free(&handle);
            frame = null;
        }
        if (codec is not null)
        {
            var handle = codec;
            ffmpeg.avcodec_free_context(&handle);
            codec = null;
        }
        if (output is not null)
        {
            if (output->pb is not null)
            {
                ffmpeg.avio_closep(&output->pb);
            }
            ffmpeg.avformat_free_context(output);
            output = null;
        }
        yuv.Dispose();
        resized.Dispose();
    }
}
