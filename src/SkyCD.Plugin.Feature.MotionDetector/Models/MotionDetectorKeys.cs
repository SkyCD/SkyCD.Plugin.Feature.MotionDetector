using SkyCD.SDK.Localization;
using SkyCD.UI.Localization;

namespace SkyCD.Plugin.Feature.MotionDetector.Models;

/// <summary>Short localization keys owned by the motion detector plugin, resolved in <see cref="Namespace"/>.</summary>
public static class MotionDetectorKeys
{
    /// <summary>Translation namespace for this plugin, derived like the host registry derives it.</summary>
    public static readonly string Namespace = TranslationNamespace.FromAssemblyName(
        typeof(MotionDetectorKeys).Assembly.GetName().Name, PluginId);

    /// <summary>Short-key lookups in <see cref="Namespace"/>.</summary>
    public static readonly ILocalizationScope Text = LocalizationService.Current.ForNamespace(Namespace);

    // Plugin id from AssemblyInfo.cs; used only when the assembly falls outside the SkyCD.Plugin.* convention.
    private const string PluginId = "SkyCD.Plugin.MotionDetector";

    public const string ProviderName = "ui.ProviderName";
    public const string SourceKindFile = "ui.SourceKind.File";
    public const string SourceKindDevice = "ui.SourceKind.Device";
    public const string SourceKindUrl = "ui.SourceKind.Url";
    public const string SourceKindJpegUrl = "ui.SourceKind.JpegUrl";
    public const string SourceKindMjpegUrl = "ui.SourceKind.MjpegUrl";
    public const string SourceKindMmsStream = "ui.SourceKind.MmsStream";
    public const string LocationFile = "ui.Location.File";
    public const string LocationDevice = "ui.Location.Device";
    public const string LocationUrl = "ui.Location.Url";
    public const string DeviceName = "ui.DeviceName";
    public const string OptionsPage = "ui.OptionsPage";
    public const string OptionsHint = "ui.OptionsHint";
    public const string DetectorLabel = "ui.DetectorLabel";
    public const string DetectorNone = "ui.DetectorNone";
    public const string ParametersLabel = "ui.ParametersLabel";
    public const string Save = "ui.Save";
    public const string Saved = "ui.Saved";
    public const string RestartHint = "ui.RestartHint";
    public const string CatalogUnavailable = "ui.CatalogUnavailable";
    public const string NativeUnavailable = "ui.NativeUnavailable";
    public const string SourceDirectoryMissing = "ui.SourceDirectoryMissing";
    public const string SourceFileMissing = "ui.SourceFileMissing";
    public const string SourceUrlInvalid = "ui.SourceUrlInvalid";
    public const string SourceOpenFailed = "ui.SourceOpenFailed";
    public const string SourceStreamEnded = "ui.SourceStreamEnded";
    public const string PreviewFailed = "ui.PreviewFailed";
    public const string DestinationRequired = "ui.DestinationRequired";
    public const string DestinationMissing = "ui.DestinationMissing";
    public const string CatalogFolderRequired = "ui.CatalogFolderRequired";
    public const string LabelRequired = "ui.LabelRequired";
    public const string SourceAdded = "ui.SourceAdded";
    public const string SourceRemoved = "ui.SourceRemoved";
    public const string FrameWritten = "ui.FrameWritten";
    public const string FrameWriteFailed = "ui.FrameWriteFailed";
    public const string DiskFullTitle = "ui.DiskFullTitle";
    public const string DiskFull = "ui.DiskFull";
    public const string OutputType = "ui.OutputType";
    public const string OutputImage = "ui.OutputImage";
    public const string OutputVideo = "ui.OutputVideo";
    public const string OutputFormat = "ui.OutputFormat";
    public const string OutputRegions = "ui.OutputRegions";
    public const string RetentionGigabytes = "ui.RetentionGigabytes";
    public const string FolderProvider = "ui.FolderProvider";
    public const string FolderLabel = "ui.FolderLabel";
    public const string FolderSourceType = "ui.FolderSourceType";
    public const string FolderDestination = "ui.FolderDestination";
    public const string FolderLatitude = "ui.FolderLatitude";
    public const string FolderLongitude = "ui.FolderLongitude";
    public const string HlsTestVideo = "ui.HlsTestVideo";
    public const string Mp4EncoderUnavailable = "ui.Mp4EncoderUnavailable";
    public const string ImportFailed = "ui.ImportFailed";
    public const string CaptureSuspended = "ui.CaptureSuspended";

    /// <summary>Localization key for a detector name, for example <c>Detector.mog2.Name</c>.</summary>
    public static string DetectorName(string detectorId) => "ui.Detector." + detectorId + ".Name";

    /// <summary>Localization key for a detector description.</summary>
    public static string DetectorDescription(string detectorId) =>
        "ui.Detector." + detectorId + ".Description";

    /// <summary>Localization key for a detector parameter label.</summary>
    public static string ParameterName(string parameterKey) => "ui.Parameter." + parameterKey;
}
