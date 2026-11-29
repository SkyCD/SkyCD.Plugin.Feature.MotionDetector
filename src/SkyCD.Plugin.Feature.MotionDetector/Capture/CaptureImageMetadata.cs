using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using ImageMagick;
using OpenCvSharp;
using SkyCD.Plugin.Feature.MotionDetector.Models;

namespace SkyCD.Plugin.Feature.MotionDetector.Capture;

/// <summary>Embeds EXIF into freshly encoded images without a second encode.</summary>
internal static class CaptureImageMetadata
{
    public const string Software = CaptureFileMetadata.Software;
    private const int EntrySize = 12;
    private const int TiffHeaderSize = 8;

    public static void Write(Stream destination, ReadOnlySpan<byte> image, CaptureOutputFormat format, Size size,
        CaptureFileMetadata metadata)
    {
        var profile = CreateProfile(metadata);
        ReadOnlySpan<byte> identifier = "Exif\0\0"u8;
        if (!profile.AsSpan().StartsWith(identifier))
        {
            throw new InvalidDataException("The serialized capture EXIF profile has no identifier.");
        }
        var exif = profile.AsSpan(identifier.Length);

        switch (format)
        {
            case CaptureOutputFormat.JPEG:
                destination.Write(image[..2]);
                Span<byte> header = [0xff, 0xe1, 0, 0];
                BinaryPrimitives.WriteUInt16BigEndian(header[2..], checked((ushort)(profile.Length + 2)));
                destination.Write(header);
                destination.Write(profile);
                destination.Write(image[2..]);
                break;
            case CaptureOutputFormat.PNG:
                WritePng(destination, image, exif);
                break;
            case CaptureOutputFormat.TIFF:
                WriteTiff(destination, image, exif);
                break;
            case CaptureOutputFormat.WEBP:
                WriteWebP(destination, image, exif, size);
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(format));
        }
    }

    private static byte[] CreateProfile(CaptureFileMetadata metadata)
    {
        var profile = new ExifProfile();
        if (metadata.Source is { } source)
        {
            profile.SetValue(ExifTag.ImageDescription, "Source: " + source);
        }
        profile.SetValue(ExifTag.Software, Software);
        profile.SetValue(ExifTag.DateTime, metadata.CapturedAt.ToString("yyyy:MM:dd HH:mm:ss", CultureInfo.InvariantCulture));

        if (metadata.Gps is { } point)
        {
            profile.SetValue(ExifTag.GPSVersionID, [2, 3, 0, 0]);
            profile.SetValue(ExifTag.GPSLatitudeRef, point.Latitude < 0 ? "S" : "N");
            profile.SetValue(ExifTag.GPSLatitude, ToDegreesMinutesSeconds(point.Latitude));
            profile.SetValue(ExifTag.GPSLongitudeRef, point.Longitude < 0 ? "W" : "E");
            profile.SetValue(ExifTag.GPSLongitude, ToDegreesMinutesSeconds(point.Longitude));
        }

        return profile.ToByteArray() ?? throw new InvalidDataException("Could not serialize the capture EXIF profile.");
    }

    private static Rational[] ToDegreesMinutesSeconds(double coordinate)
    {
        const long perSecond = 1_000_000;
        const long perMinute = 60 * perSecond;
        const long perDegree = 60 * perMinute;
        var absolute = (long)Math.Round(Math.Abs(coordinate) * perDegree);
        var degrees = (uint)(absolute / perDegree);
        var minutes = (uint)(absolute % perDegree / perMinute);
        var seconds = (uint)(absolute % perMinute);
        return [new Rational(degrees), new Rational(minutes), new Rational(seconds, 1_000_000)];
    }

    private static void WriteTiff(Stream destination, ReadOnlySpan<byte> image, Span<byte> exif)
    {
        if (!image.StartsWith("II*\0"u8) || !exif.StartsWith("II*\0"u8))
        {
            throw new InvalidDataException("Expected little-endian TIFF data.");
        }

        var originalDirectory = (int)BinaryPrimitives.ReadUInt32LittleEndian(image[4..]);
        var metadataDirectory = (int)BinaryPrimitives.ReadUInt32LittleEndian(exif[4..]);
        var profileOffset = AlignToWord(image.Length);
        var mergedDirectory = AlignToWord(profileOffset + exif.Length);
        RebaseProfileDirectory(exif, metadataDirectory, (uint)profileOffset);

        var original = ReadEntries(image, originalDirectory);
        var metadataEntries = ReadEntries(exif, metadataDirectory);
        var originalCount = BinaryPrimitives.ReadUInt16LittleEndian(image[originalDirectory..]);
        var next = BinaryPrimitives.ReadUInt32LittleEndian(image[(originalDirectory + 2 + originalCount * EntrySize)..]);
        foreach (var (tag, bytes) in metadataEntries)
        {
            original[tag] = bytes;
        }

        destination.Write(image[..4]);
        using var writer = new BinaryWriter(destination, Encoding.ASCII, leaveOpen: true);
        writer.Write((uint)mergedDirectory);
        destination.Write(image[TiffHeaderSize..]);
        if (profileOffset != image.Length)
        {
            writer.Write((byte)0);
        }
        destination.Write(exif);
        if (mergedDirectory != profileOffset + exif.Length)
        {
            writer.Write((byte)0);
        }
        writer.Write((ushort)original.Count);
        foreach (var entry in original.Values)
        {
            writer.Write(entry);
        }
        writer.Write(next);
    }

    private static int AlignToWord(int size) => checked(size + (size & 1));

    private static SortedDictionary<ushort, byte[]> ReadEntries(ReadOnlySpan<byte> tiff, int directory)
    {
        var entries = new SortedDictionary<ushort, byte[]>();
        var count = BinaryPrimitives.ReadUInt16LittleEndian(tiff[directory..]);
        for (var index = 0; index < count; index++)
        {
            var entry = tiff.Slice(directory + 2 + index * EntrySize, EntrySize);
            entries[BinaryPrimitives.ReadUInt16LittleEndian(entry)] = entry.ToArray();
        }
        return entries;
    }

    // The profile was serialized as its own TIFF. Only its offsets move when it is appended.
    private static void RebaseProfileDirectory(Span<byte> exif, int directory, uint delta)
    {
        var count = BinaryPrimitives.ReadUInt16LittleEndian(exif[directory..]);
        for (var index = 0; index < count; index++)
        {
            var entry = exif.Slice(directory + 2 + index * EntrySize, EntrySize);
            var dataSize = BinaryPrimitives.ReadUInt16LittleEndian(entry[2..]) switch
            {
                1 or 2 => 1, // BYTE or ASCII
                4 => 4,      // LONG
                5 => 8,      // RATIONAL
                _ => throw new InvalidDataException("Unexpected capture EXIF entry type.")
            };
            var components = BinaryPrimitives.ReadUInt32LittleEndian(entry[4..]);
            var value = BinaryPrimitives.ReadUInt32LittleEndian(entry[8..]);
            if (BinaryPrimitives.ReadUInt16LittleEndian(entry) == 0x8825)
            {
                RebaseProfileDirectory(exif, (int)value, delta);
            }
            else if (components * dataSize <= 4)
            {
                continue;
            }
            BinaryPrimitives.WriteUInt32LittleEndian(entry[8..], checked(value + delta));
        }
    }

    private static void WritePng(Stream destination, ReadOnlySpan<byte> image, ReadOnlySpan<byte> exif)
    {
        const int afterImageHeader = 33;
        destination.Write(image[..afterImageHeader]);
        Span<byte> chunk = stackalloc byte[8];
        BinaryPrimitives.WriteInt32BigEndian(chunk, exif.Length);
        "eXIf"u8.CopyTo(chunk[4..]);
        destination.Write(chunk);
        destination.Write(exif);

        // PNG uses the IEEE CRC-32 over the chunk type and payload.
        uint crc = uint.MaxValue;
        foreach (var bytes in new[] { "eXIf"u8.ToArray(), exif.ToArray() })
        {
            foreach (var value in bytes)
            {
                crc ^= value;
                for (var bit = 0; bit < 8; bit++)
                {
                    crc = (crc >> 1) ^ ((crc & 1) != 0 ? 0xedb88320u : 0);
                }
            }
        }
        BinaryPrimitives.WriteUInt32BigEndian(chunk, ~crc);
        destination.Write(chunk[..4]);
        destination.Write(image[afterImageHeader..]);
    }

    private static void WriteWebP(Stream destination, ReadOnlySpan<byte> image, ReadOnlySpan<byte> exif, Size size)
    {
        var extended = image.Slice(12, 4).SequenceEqual("VP8X"u8);
        using var writer = new BinaryWriter(destination, Encoding.ASCII, leaveOpen: true);
        writer.Write("RIFF"u8);
        writer.Write(checked((uint)(image.Length - 8 + (extended ? 0 : 18) + 8 + exif.Length + (exif.Length & 1))));
        writer.Write("WEBP"u8);
        if (extended)
        {
            writer.Write(image.Slice(12, 8));
            writer.Write((byte)(image[20] | 0x08));
            writer.Write(image[21..]);
        }
        else
        {
            writer.Write("VP8X"u8);
            writer.Write(10u);
            var hasAlpha = image.Slice(12, 4).SequenceEqual("VP8L"u8) && (image[24] & 0x10) != 0;
            writer.Write(hasAlpha ? 0x18u : 0x08u);
            WriteUInt24(writer, size.Width - 1);
            WriteUInt24(writer, size.Height - 1);
            writer.Write(image[12..]);
        }
        writer.Write("EXIF"u8);
        writer.Write((uint)exif.Length);
        writer.Write(exif);
        if ((exif.Length & 1) != 0)
        {
            writer.Write((byte)0);
        }
    }

    private static void WriteUInt24(BinaryWriter writer, int value)
    {
        writer.Write((ushort)value);
        writer.Write((byte)(value >> 16));
    }
}
