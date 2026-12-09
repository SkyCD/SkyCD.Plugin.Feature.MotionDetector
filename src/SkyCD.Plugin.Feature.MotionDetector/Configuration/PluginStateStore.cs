using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using SkyCD.Plugin.Feature.MotionDetector.Detectors;
using SkyCD.Plugin.Feature.MotionDetector.Models;
using SkyCD.SDK.Capabilities.Sources;
using SkyCD.SDK.Capabilities.Storage;
using SkyCD.SDK.Services;

namespace SkyCD.Plugin.Feature.MotionDetector.Configuration;

/// <summary>
/// Stores defaults for newly configured sources in the plugin database.
/// </summary>
internal sealed class PluginStateStore(IPluginDatabaseService storage)
{
    private const string SettingsCollection = "settings";
    private const string SettingsId = "detector-settings";
    private const string ParameterPrefix = "param.";

    public SourceDetectorSettings LoadSettings()
    {
        var record = storage.OpenCollection(SettingsCollection).Get(SettingsId);
        if (record is null)
        {
            return DefaultSettings();
        }

        var detectorId = ReadString(record.Fields, "DetectorId");
        var parameters = new Dictionary<string, double>(StringComparer.Ordinal);
        foreach (var (key, value) in record.Fields)
        {
            if (key.StartsWith(ParameterPrefix, StringComparison.Ordinal) && TryReadDouble(value, out var number))
            {
                parameters[key[ParameterPrefix.Length..]] = number;
            }
        }

        if (!DetectorCatalog.Specs.Any(spec => spec.Id == detectorId))
        {
            return DefaultSettings();
        }

        return new SourceDetectorSettings(detectorId, DetectorCatalog.Normalize(detectorId, parameters));
    }

    public CaptureOutputSettings LoadOutputSettings()
    {
        var fields = storage.OpenCollection(SettingsCollection).Get(SettingsId)?.Fields;
        if (fields is null)
        {
            return new CaptureOutputSettings();
        }

        var format = Enum.TryParse<CaptureOutputFormat>(ReadString(fields, "OutputFormat"), out var parsed) &&
                     Enum.IsDefined(parsed)
            ? parsed : CaptureOutputFormat.JPEG;
        var includeRegions = bool.TryParse(ReadString(fields, "IncludeRegions"), out var enabled) && enabled;
        var gigabytes = decimal.TryParse(ReadString(fields, "RetentionGigabytes"), NumberStyles.Number,
            CultureInfo.InvariantCulture, out var size) ? Math.Clamp(size, 0.01m, 100000m) : 10m;
        return new CaptureOutputSettings(format, includeRegions, gigabytes);
    }

    public void SaveSettings(SourceDetectorSettings settings, CaptureOutputSettings? output = null)
    {
        ArgumentNullException.ThrowIfNull(settings);
        output ??= LoadOutputSettings();
        var fields = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["DetectorId"] = settings.DetectorId,
            ["OutputFormat"] = output.Format.ToString(),
            ["IncludeRegions"] = output.IncludeRegions,
            ["RetentionGigabytes"] = output.RetentionGigabytes.ToString(CultureInfo.InvariantCulture)
        };
        foreach (var (key, value) in DetectorCatalog.Normalize(settings.DetectorId, settings.Parameters))
        {
            fields[ParameterPrefix + key] = value;
        }

        storage.OpenCollection(SettingsCollection).Upsert(SettingsId, fields);
    }

    public static SourceDetectorSettings DefaultSettings() =>
        new(DetectorCatalog.FrameDifference,
            DetectorCatalog.Normalize(DetectorCatalog.FrameDifference, stored: null));

    private static string? ReadString(IReadOnlyDictionary<string, object?> fields, string key) =>
        fields.TryGetValue(key, out var value) ? value?.ToString() : null;

    private static bool TryReadDouble(object? value, out double result)
    {
        switch (value)
        {
            case double number:
                result = number;
                return true;
            case float number:
                result = number;
                return true;
            case int number:
                result = number;
                return true;
            case long number:
                result = number;
                return true;
            case string text:
                return double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out result);
            default:
                result = 0;
                return false;
        }
    }
}
