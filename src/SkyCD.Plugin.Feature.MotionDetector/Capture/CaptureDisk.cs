using System;
using System.IO;
using System.Linq;

namespace SkyCD.Plugin.Feature.MotionDetector.Capture;

internal static class CaptureDisk
{
    public static bool IsFull(string path, Exception? error = null, long requiredBytes = 1)
    {
        if (error is IOException && (error.HResult & 0xffff) is 39 or 112)
        {
            return true;
        }

        try
        {
            var fullPath = Path.GetFullPath(path);
            var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
            var drive = DriveInfo.GetDrives()
                .Where(candidate => fullPath.StartsWith(Path.TrimEndingDirectorySeparator(candidate.Name) +
                                                        Path.DirectorySeparatorChar, comparison))
                .OrderByDescending(candidate => candidate.Name.Length)
                .FirstOrDefault() ?? new DriveInfo(Path.GetPathRoot(fullPath)!);
            return drive.AvailableFreeSpace < requiredBytes;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return false;
        }
    }
}
