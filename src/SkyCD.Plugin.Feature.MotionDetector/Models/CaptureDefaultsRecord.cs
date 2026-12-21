using System.Collections.Generic;
using System.Text.Json;
using System.Text.Json.Serialization;
using SkyCD.SDK.Database.Collections;

namespace SkyCD.Plugin.Feature.MotionDetector.Models;

internal sealed record CaptureDefaultsRecord : IModel<string>
{
    public string Id { get; init; } = "detector-settings";
    public string? DetectorId { get; init; }
    public Dictionary<string, double>? Parameters { get; init; }
    public CaptureOutputFormat OutputFormat { get; init; } = CaptureOutputFormat.JPEG;
    public bool IncludeRegions { get; init; }
    public decimal RetentionGigabytes { get; init; } = 10m;
    [JsonExtensionData]
    public Dictionary<string, JsonElement>? LegacyFields { get; init; }
}
