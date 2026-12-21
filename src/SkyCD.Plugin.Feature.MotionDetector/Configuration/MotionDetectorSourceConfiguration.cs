using System.Collections.Generic;
using SkyCD.Plugin.Feature.MotionDetector.Models;
using SkyCD.SDK.Sources.Live.Configuration;

namespace SkyCD.Plugin.Feature.MotionDetector.Configuration;

internal sealed class MotionDetectorSourceConfiguration : ILiveSourceConfigurationModel
{
    public bool IsEnabled { get; init; } = true;

    public string? Kind { get; init; }

    public string? Location { get; init; }

    public string? Endpoint { get; init; }

    public string? DetectorId { get; init; }

    public IReadOnlyDictionary<string, double> DetectorParameters { get; init; } = new Dictionary<string, double>();

    public CaptureOutputFormat OutputFormat { get; init; } = CaptureOutputFormat.JPEG;

    public bool IncludeRegions { get; init; }

    public decimal RetentionGigabytes { get; init; } = 10;
}
