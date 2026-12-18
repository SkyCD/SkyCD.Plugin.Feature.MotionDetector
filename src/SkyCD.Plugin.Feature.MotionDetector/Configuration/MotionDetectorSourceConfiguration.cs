using SkyCD.SDK.Capabilities.Sources;

namespace SkyCD.Plugin.Feature.MotionDetector.Configuration;

internal sealed class MotionDetectorSourceConfiguration : ILiveSourceConfigurationModel
{
    public bool IsEnabled { get; init; } = true;

    public string? Settings { get; init; }

    public string? Endpoint { get; init; }
}
