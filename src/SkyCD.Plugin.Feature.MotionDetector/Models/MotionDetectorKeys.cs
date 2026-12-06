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

    public const string ProviderName = "window.general.providerName";
    public const string SourceKindFile = "window.general.sourceKind.File";
    public const string SourceKindDevice = "window.general.sourceKind.Device";
    public const string SourceKindUrl = "window.general.sourceKind.Url";
    public const string SourceKindJpegUrl = "window.general.sourceKind.JpegUrl";
    public const string SourceKindMjpegUrl = "window.general.sourceKind.MjpegUrl";
    public const string SourceKindMmsStream = "window.general.sourceKind.MmsStream";
    public const string LocationFile = "dialog.location.file";
    public const string LocationDevice = "dialog.location.device";
    public const string LocationUrl = "dialog.location.url";
    public const string DeviceName = "window.general.deviceName";
    public const string OptionsPage = "window.options.page";
    public const string OptionsHint = "window.options.hint";
    public const string DetectorLabel = "window.general.detectorLabel";
    public const string DetectorNone = "window.general.detectorNone";
    public const string ParametersLabel = "window.general.parametersLabel";
    public const string Save = "common.save";
    public const string Saved = "window.general.saved";
    public const string RestartHint = "window.general.restartHint";
    public const string CatalogUnavailable = "message.general.catalogUnavailable";
    public const string NativeUnavailable = "message.general.nativeUnavailable";
    public const string SourceDirectoryMissing = "window.general.sourceDirectoryMissing";
    public const string SourceFileMissing = "window.general.sourceFileMissing";
    public const string SourceUrlInvalid = "message.general.sourceUrlInvalid";
    public const string SourceOpenFailed = "message.general.sourceOpenFailed";
    public const string SourceStreamEnded = "window.general.sourceStreamEnded";
    public const string PreviewFailed = "message.general.previewFailed";
    public const string DestinationRequired = "message.general.destinationRequired";
    public const string DestinationMissing = "window.general.destinationMissing";
    public const string CatalogFolderRequired = "message.general.catalogFolderRequired";
    public const string LabelRequired = "message.general.labelRequired";
    public const string SourceAdded = "window.general.sourceAdded";
    public const string SourceRemoved = "window.general.sourceRemoved";
    public const string FrameWriteFailed = "message.general.frameWriteFailed";
    public const string DiskFullTitle = "window.general.diskFullTitle";
    public const string DiskFull = "window.general.diskFull";
    public const string OutputType = "window.general.outputType";
    public const string OutputImage = "window.general.outputImage";
    public const string OutputVideo = "window.general.outputVideo";
    public const string OutputFormat = "window.general.outputFormat";
    public const string OutputRegions = "window.general.outputRegions";
    public const string RetentionGigabytes = "window.general.retentionGigabytes";
    public const string FolderProvider = "window.general.folderProvider";
    public const string FolderLabel = "window.general.folderLabel";
    public const string FolderSourceType = "window.general.folderSourceType";
    public const string FolderDestination = "window.general.folderDestination";
    public const string FolderLatitude = "window.general.folderLatitude";
    public const string FolderLongitude = "window.general.folderLongitude";
    public const string HlsTestVideo = "window.general.hlsTestVideo";
    public const string Mp4EncoderUnavailable = "message.general.mp4EncoderUnavailable";
    public const string ImportFailed = "message.general.importFailed";
    public const string CaptureSuspended = "dialog.capture.suspended";

    /// <summary>Localization key for a detector name, for example <c>Detector.mog2.Name</c>.</summary>
    public static string DetectorName(string detectorId) => "ui.Detector." + detectorId + ".Name";

    /// <summary>Localization key for a detector description.</summary>
    public static string DetectorDescription(string detectorId) =>
        "ui.Detector." + detectorId + ".Description";

    /// <summary>Localization key for a detector parameter label.</summary>
    public static string ParameterName(string parameterKey) => "ui.Parameter." + parameterKey;
}
