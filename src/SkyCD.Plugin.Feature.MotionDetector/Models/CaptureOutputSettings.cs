using System;

namespace SkyCD.Plugin.Feature.MotionDetector.Models;

public enum CaptureOutputFormat
{
    JPEG,
    WEBP,
    TIFF,
    PNG,
    AVI,
    MP4
}

public sealed record CaptureOutputSettings(CaptureOutputFormat Format = CaptureOutputFormat.JPEG,
    bool IncludeRegions = false, decimal RetentionGigabytes = 10)
{
    public bool IsVideo => Format is CaptureOutputFormat.AVI or CaptureOutputFormat.MP4;

    internal long RetentionBytes => (long)(Math.Clamp(RetentionGigabytes, 0.01m, 100000m) * 1_000_000_000m);

    internal string Extension => Format == CaptureOutputFormat.JPEG ? ".jpg" : $".{Format.ToString().ToLowerInvariant()}";
}
