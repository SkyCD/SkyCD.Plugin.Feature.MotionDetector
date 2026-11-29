using System;
using System.Globalization;
using System.IO;
using OpenCvSharp;
using SkyCD.Plugin.Feature.MotionDetector.Models;

namespace SkyCD.Plugin.Feature.MotionDetector.Capture;

/// <summary>Writes captured frames into the source's physical destination folder without half-written files.</summary>
internal static class FrameWriter
{
    private static readonly ImageEncodingParam[] JpegQuality =
        [new(ImwriteFlags.JpegQuality, 90)];

    /// <summary>Writes one frame and returns its full path, or null when the write failed.</summary>
    public static string? TryWrite(Mat frame, string destinationFolder, DateTimeOffset capturedAt,
        (double Latitude, double Longitude)? coordinates = null, CaptureOutputFormat format = CaptureOutputFormat.JPEG,
        Action? diskFull = null, string? sourceId = null, Action<string>? opened = null, Action<string>? abandoned = null,
        string? sourceUrl = null)
    {
        ArgumentNullException.ThrowIfNull(frame);
        if (string.IsNullOrWhiteSpace(destinationFolder))
        {
            return null;
        }

        var temporary = string.Empty;
        try
        {
            var extension = new CaptureOutputSettings(format).Extension;
            var target = CreateTargetPath(destinationFolder, capturedAt, extension, sourceId);
            temporary = Path.ChangeExtension(target, ".tmp");
            Cv2.ImEncode(extension, frame, out var image, format == CaptureOutputFormat.JPEG ? JpegQuality : []);
            if (image.Length == 0)
            {
                return null;
            }

            if (CaptureDisk.IsFull(destinationFolder, requiredBytes: image.LongLength))
            {
                diskFull?.Invoke();
                return null;
            }

            using (var file = File.Open(temporary, FileMode.CreateNew, FileAccess.Write))
            {
                opened?.Invoke(temporary);
                CaptureImageMetadata.Write(file, image, format, frame.Size(),
                    new CaptureFileMetadata(capturedAt, sourceUrl, coordinates));
            }
            File.Move(temporary, target);
            return target;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException
                                              or OpenCVException or ArgumentException
                                              or NotSupportedException)
        {
            if (CaptureDisk.IsFull(destinationFolder, exception))
            {
                diskFull?.Invoke();
            }

            if (!string.IsNullOrEmpty(temporary))
            {
                try { File.Delete(temporary); abandoned?.Invoke(temporary); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }

            return null;
        }
    }

    internal static string CreateTargetPath(string destination, DateTimeOffset capturedAt, string extension,
        string? sourceId = null)
    {
        var folder = Path.Combine(destination, capturedAt.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
        Directory.CreateDirectory(folder);
        CaptureRetention.EnsureRegularDirectory(folder);
        var name = string.Create(CultureInfo.InvariantCulture, $"{capturedAt:HHmmss-fff}-{Guid.NewGuid():N}{extension}");
        return Path.Combine(folder, sourceId is null ? name : name.Insert(11, sourceId + "-"));
    }
}
