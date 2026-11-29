using System;
using System.IO;
using System.Text;
using OpenCvSharp;
using SharpAvi;
using SharpAvi.Output;

namespace SkyCD.Plugin.Feature.MotionDetector.Capture;

internal sealed class AviClipWriter : IDisposable
{
    private readonly FileStream file;
    private readonly AviWriter writer;
    private readonly IAviVideoStream video;
    private readonly CaptureFileMetadata metadata;

    public AviClipWriter(string path, Size size, double fps, CaptureFileMetadata metadata)
    {
        this.metadata = metadata;
        file = File.Open(path, FileMode.Open, FileAccess.ReadWrite, FileShare.Read);
        try
        {
            writer = new AviWriter(file, leaveOpen: true)
            {
                FramesPerSecond = (decimal)fps,
                EmitIndex1 = true,
                // SharpAvi reserves 16 bytes per super-index slot. Unused slots become header padding.
                MaxSuperIndexEntries = 1024
            };
            video = writer.AddVideoStream(size.Width, size.Height, BitsPerPixel.Bpp24);
            video.Codec = CodecIds.MotionJpeg;
        }
        catch
        {
            file.Dispose();
            throw;
        }
    }

    public void Write(Mat frame)
    {
        Cv2.ImEncode(".jpg", frame, out var jpeg);
        video.WriteFrame(true, jpeg, 0, jpeg.Length);
    }

    public void Complete()
    {
        writer.Close();
        WriteMetadata();
        file.Dispose();
    }

    private void WriteMetadata()
    {
        var comment = $"Captured: {metadata.Timestamp}";
        if (metadata.Source is { } source)
        {
            comment += $"\nSource: {source}";
        }
        if (metadata.Location is { } location)
        {
            comment += $"\nGPS: {location}";
        }

        using var payload = new MemoryStream();
        using (var info = new BinaryWriter(payload, Encoding.UTF8, leaveOpen: true))
        {
            info.Write("INFO"u8);
            WriteText(info, "ISFT"u8, CaptureFileMetadata.Software);
            WriteText(info, "ICRD"u8, metadata.Timestamp);
            WriteText(info, "ICMT"u8, comment);
        }

        // Replace trailing hdrl padding with a top-level INFO list. Media and index offsets stay the same.
        using var reader = new BinaryReader(file, Encoding.UTF8, leaveOpen: true);
        using var output = new BinaryWriter(file, Encoding.UTF8, leaveOpen: true);
        file.Position = 12;
        if (!reader.ReadBytes(4).AsSpan().SequenceEqual("LIST"u8))
        {
            throw new InvalidDataException("AVI header list is missing.");
        }
        var sizePosition = file.Position;
        var headerSize = reader.ReadUInt32();
        var end = file.Position + headerSize;
        if (!reader.ReadBytes(4).AsSpan().SequenceEqual("hdrl"u8))
        {
            throw new InvalidDataException("AVI stream headers are missing.");
        }
        while (file.Position + 8 <= end)
        {
            var chunkStart = file.Position;
            var chunk = reader.ReadBytes(4);
            var size = reader.ReadUInt32();
            var next = file.Position + size + (size & 1);
            var infoSize = 8 + payload.Length;
            if (next == end && chunk.AsSpan().SequenceEqual("JUNK"u8) && end - chunkStart >= infoSize + 8)
            {
                file.Position = sizePosition;
                output.Write(checked((uint)(chunkStart - sizePosition - 4)));
                file.Position = chunkStart;
                output.Write("LIST"u8);
                output.Write((uint)payload.Length);
                payload.WriteTo(file);
                output.Write("JUNK"u8);
                output.Write(checked((uint)(end - file.Position - 4)));
                return;
            }
            file.Position = next;
        }
        throw new InvalidDataException("AVI header padding is too small for capture metadata.");
    }

    private static void WriteText(BinaryWriter writer, ReadOnlySpan<byte> tag, string value)
    {
        var bytes = Encoding.UTF8.GetBytes(value);
        writer.Write(tag);
        writer.Write((uint)(bytes.Length + 1));
        writer.Write(bytes);
        writer.Write((byte)0);
        if ((bytes.Length & 1) == 0)
        {
            writer.Write((byte)0);
        }
    }

    public void Dispose()
    {
        try
        {
            writer.Close();
        }
        finally
        {
            file.Dispose();
        }
    }
}
