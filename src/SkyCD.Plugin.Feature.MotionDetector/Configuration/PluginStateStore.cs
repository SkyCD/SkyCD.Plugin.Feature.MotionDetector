using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using SkyCD.Plugin.Feature.MotionDetector.Detectors;
using SkyCD.Plugin.Feature.MotionDetector.Models;
using SkyCD.SDK.Collections;
using SkyCD.SDK.Services;

namespace SkyCD.Plugin.Feature.MotionDetector.Configuration;

/// <summary>Stores defaults for newly configured sources in the typed plugin collection.</summary>
internal sealed class PluginStateStore(IPluginDatabaseService storage)
{
    private const string SettingsId = "detector-settings";
    private IPluginCollection<CaptureDefaultsRecord, string> Records => storage.GetCollection<CaptureDefaultsRecord, string>("settings");

    public SourceDetectorSettings LoadSettings()
    {
        var record = Records.FindById(SettingsId);
        if (record is null || !DetectorCatalog.Specs.Any(spec => spec.Id == record.DetectorId)) return DefaultSettings();
        var parameters = record.Parameters ?? ReadLegacyParameters(record.LegacyFields);
        return new SourceDetectorSettings(record.DetectorId, DetectorCatalog.Normalize(record.DetectorId, parameters));
    }

    private static Dictionary<string, double> ReadLegacyParameters(Dictionary<string, JsonElement>? fields)
    {
        var parameters = new Dictionary<string, double>(StringComparer.Ordinal);
        foreach (var (key, value) in fields ?? [])
        {
            if (key.StartsWith("param.", StringComparison.Ordinal) &&
                double.TryParse(value.ToString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var number))
                parameters[key[6..]] = number;
        }
        return parameters;
    }

    public CaptureOutputSettings LoadOutputSettings()
    {
        var record = Records.FindById(SettingsId);
        if (record is null) return new CaptureOutputSettings();
        var format = Enum.IsDefined(record.OutputFormat) ? record.OutputFormat : CaptureOutputFormat.JPEG;
        return new CaptureOutputSettings(format, record.IncludeRegions, Math.Clamp(record.RetentionGigabytes, 0.01m, 100000m));
    }

    public void SaveSettings(SourceDetectorSettings settings, CaptureOutputSettings? output = null)
    {
        ArgumentNullException.ThrowIfNull(settings);
        output ??= LoadOutputSettings();
        Records[SettingsId] = new CaptureDefaultsRecord
        {
            DetectorId = settings.DetectorId,
            Parameters = new Dictionary<string, double>(DetectorCatalog.Normalize(settings.DetectorId, settings.Parameters)),
            OutputFormat = output.Format,
            IncludeRegions = output.IncludeRegions,
            RetentionGigabytes = output.RetentionGigabytes
        };
    }

    public static SourceDetectorSettings DefaultSettings() =>
        new(DetectorCatalog.FrameDifference, DetectorCatalog.Normalize(DetectorCatalog.FrameDifference, stored: null));
}
