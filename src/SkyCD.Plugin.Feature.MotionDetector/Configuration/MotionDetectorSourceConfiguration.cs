using System.Text.Json.Serialization;
using SkyCD.SDK.Capabilities.Sources;

namespace SkyCD.Plugin.Feature.MotionDetector.Configuration;

internal sealed class MotionDetectorSourceConfiguration : ILiveSourceConfigurationModel
{
    [JsonPropertyName(LiveSourceConfiguration.IsEnabledProperty)]
    public bool IsEnabled { get; init; } = true;

    [JsonPropertyName("skycd.motion_detector_configuration")]
    public string? Settings { get; init; }

    [JsonPropertyName("skycd.motion_detector_endpoint")]
    public string? Endpoint { get; init; }
}
