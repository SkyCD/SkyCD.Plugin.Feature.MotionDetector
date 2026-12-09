using System.Collections.Generic;

namespace SkyCD.Plugin.Feature.MotionDetector.Models;

/// <summary>One source kind a source factory can open, such as a file, a local device or a URL.</summary>
/// <param name="Id">Stable identifier saved in the capture configuration.</param>
/// <param name="DisplayName">Localized label shown in the source picker.</param>
/// <param name="LocationLabel">Localized label for the location field the kind requires.</param>
/// <param name="UseDevicePicker">True when the location is chosen from a device picker.</param>
/// <param name="UseFilePicker">True when the location is a local file path.</param>
internal sealed record SourceKind(
    string Id,
    string DisplayName,
    string LocationLabel,
    bool UseDevicePicker = false,
    bool UseFilePicker = false);

/// <summary>One source device the plugin can enumerate, such as a webcam.</summary>
/// <param name="Id">Stable identifier saved in the capture configuration.</param>
/// <param name="DisplayName">Localized label shown in the device picker.</param>
internal sealed record SourceDevice(string Id, string DisplayName);

/// <summary>
/// A saved source owned by the plugin. The destination is always a physical folder, and the catalog folder
/// names the virtual collection the produced files are imported into.
/// </summary>
/// <param name="SourceId">Stable identifier assigned by the plugin.</param>
/// <param name="KindId">The <see cref="SourceKind.Id"/> the source opens.</param>
/// <param name="Location">File path, device identifier or URL selected for the kind.</param>
/// <param name="DestinationFolder">Physical folder where captured files are written.</param>
/// <param name="CatalogFolder">Virtual catalog folder that receives the captured entries.</param>
/// <param name="Label">User-facing source name.</param>
internal sealed record SourceConfiguration(
    string SourceId,
    string KindId,
    string Location,
    string DestinationFolder,
    string CatalogFolder,
    string Label);

/// <summary>Result of validating or probing one source configuration.</summary>
/// <param name="IsAvailable">True when the source can be opened.</param>
/// <param name="Message">Localized explanation when the source is unavailable, otherwise null.</param>
internal sealed record SourceProbeResult(bool IsAvailable, string? Message)
{
    /// <summary>Creates a successful probe result.</summary>
    public static SourceProbeResult Available() => new(true, null);

    /// <summary>Creates a failed probe result with a localized explanation.</summary>
    public static SourceProbeResult Unavailable(string message) => new(false, message);
}

/// <summary>
/// One encoded preview frame with the detector overlay applied.
/// </summary>
/// <param name="Succeeded">True when a frame was captured.</param>
/// <param name="Image">Encoded bytes for the annotated frame, or null when capture failed.</param>
/// <param name="Message">Localized explanation when capture failed, otherwise null.</param>
internal sealed record SourcePreviewResult(bool Succeeded, byte[]? Image, string? Message)
{
    /// <summary>Creates a preview result describing why no frame could be captured.</summary>
    public static SourcePreviewResult Failed(string message) => new(false, null, message);

    /// <summary>Creates a preview result carrying the annotated frame.</summary>
    public static SourcePreviewResult Captured(byte[] image) => new(true, image, null);
}

/// <summary>Mutable detector settings the plugin persists and applies to every source without an override.</summary>
/// <param name="DetectorId">Selected detector identifier, or null to leave detection off.</param>
/// <param name="Parameters">Detector parameters keyed by the names the detector reports.</param>
internal sealed record SourceDetectorSettings(string? DetectorId, IReadOnlyDictionary<string, double> Parameters);

/// <summary>One selectable detector with its scientific name and tunable parameters.</summary>
internal sealed record SourceDetectorDescriptor(
    string Id,
    string DisplayName,
    string Description,
    IReadOnlyList<SourceDetectorParameter> Parameters);

/// <summary>One numeric detector parameter with its default, minimum and maximum.</summary>
internal sealed record SourceDetectorParameter(string Key, string DisplayName, double DefaultValue, double Minimum,
    double Maximum);
