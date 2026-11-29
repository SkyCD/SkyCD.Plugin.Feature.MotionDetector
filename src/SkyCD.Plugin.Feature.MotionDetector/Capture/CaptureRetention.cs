using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;

namespace SkyCD.Plugin.Feature.MotionDetector.Capture;

/// <summary>Tracks finalized files owned by one source.</summary>
internal sealed class CaptureRetention(string directory, long limitBytes, Action<string>? expired = null,
    string? sourceId = null, string? legacyDirectory = null)
{
    private readonly Queue<(string Path, long Size)> files = new();
    private long totalBytes;

    public void Initialize()
    {
        Directory.CreateDirectory(directory);
        EnsureRegularDirectory(directory);
        var current = EnumerateCaptures(directory, sourceId);
        var legacy = legacyDirectory is not null && Directory.Exists(legacyDirectory) &&
                     !File.GetAttributes(legacyDirectory).HasFlag(FileAttributes.ReparsePoint)
            ? EnumerateCaptures(legacyDirectory, null)
            : [];
        var existing = current.Concat(legacy)
            .Select(path => new FileInfo(path))
            .Where(file => file.Exists && !file.Attributes.HasFlag(FileAttributes.ReparsePoint))
            .OrderBy(file => file.LastWriteTimeUtc)
            .ThenBy(file => file.FullName, StringComparer.Ordinal);
        foreach (var file in existing)
        {
            Add(file);
        }

        Trim();
    }

    private static IEnumerable<string> EnumerateCaptures(string root, string? owner) =>
        Directory.EnumerateDirectories(root)
            .Where(path => DateOnly.TryParseExact(Path.GetFileName(path), "yyyy-MM-dd", CultureInfo.InvariantCulture,
                               DateTimeStyles.None, out _) &&
                           !File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint))
            .SelectMany(path => Directory.EnumerateFiles(path))
            .Where(path => IsCapture(path, owner));

    public bool Register(string path)
    {
        Add(new FileInfo(path));
        Trim();
        return File.Exists(path);
    }

    public static bool IsCapture(string path, string? sourceId = null)
    {
        var name = Path.GetFileNameWithoutExtension(path);
        var prefixLength = sourceId is null ? 11 : 12 + sourceId.Length;
        return name.Length == prefixLength + 32 &&
               (sourceId is null || name.AsSpan(11, sourceId.Length + 1).SequenceEqual(sourceId + "-")) &&
               Guid.TryParseExact(name.AsSpan(prefixLength), "N", out _) &&
               Path.GetExtension(path).ToLowerInvariant() is ".jpg" or ".webp" or ".tiff" or ".png" or ".avi" or ".mp4";
    }

    public static void EnsureRegularDirectory(string path)
    {
        if (File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint))
        {
            throw new IOException("The capture directory cannot be a symbolic link.");
        }
    }

    private void Add(FileInfo file)
    {
        var length = file.Length;
        files.Enqueue((file.FullName, length));
        totalBytes += length;
    }

    private void Trim()
    {
        while (totalBytes > limitBytes && files.TryPeek(out var oldest))
        {
            EnsureRegularDirectory(directory);
            var day = Path.GetDirectoryName(oldest.Path)!;
            EnsureRegularDirectory(day);
            EnsureRegularDirectory(Path.GetDirectoryName(day)!);
            File.Delete(oldest.Path);
            files.Dequeue();
            totalBytes -= oldest.Size;
            expired?.Invoke(oldest.Path);
        }
    }
}
