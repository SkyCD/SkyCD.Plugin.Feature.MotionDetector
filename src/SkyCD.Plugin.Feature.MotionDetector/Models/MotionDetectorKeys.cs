using System.Text;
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

    private const string DetectorPrefix = "window.motion.detector.";

    public const string SettingsException = "exceptions.sky_cd.plugin.feature.motion_detector.exceptions.motion_detector_settings_exception";
    public const string SourceException = "exceptions.sky_cd.plugin.feature.motion_detector.exceptions.motion_detector_source_exception";
    public const string Mp4EncoderException = "exceptions.sky_cd.plugin.feature.motion_detector.exceptions.mp4_encoder_unavailable_exception";

    public const string ProviderName = "window.general.provider_name";
    public const string SourceKindFile = "window.general.source_kind.file";
    public const string SourceKindDevice = "window.general.source_kind.device";
    public const string SourceKindUrl = "window.general.source_kind.url";
    public const string SourceKindJpegUrl = "window.general.source_kind.jpeg_url";
    public const string SourceKindMjpegUrl = "window.general.source_kind.mjpeg_url";
    public const string SourceKindMmsStream = "window.general.source_kind.mms_stream";
    public const string LocationFile = "dialog.location.file";
    public const string LocationDevice = "dialog.location.device";
    public const string LocationUrl = "dialog.location.url";
    public const string DeviceName = "window.general.device_name";
    public const string OptionsPage = "window.options.page";
    public const string OptionsHint = "window.options.hint";
    public const string DetectorLabel = "window.options.detector.label";
    public const string DetectorNone = "window.options.detector.none";
    public const string ParametersLabel = "window.options.parameter.label";
    public const string Save = "common.save";
    public const string Saved = "window.options.saved";
    public const string RestartHint = "window.options.restart_hint";
    public const string CatalogUnavailable = "message.options.catalog_unavailable";
    public const string SettingsUnavailable = "message.options.settings_unavailable";
    public const string NativeUnavailable = "message.general.native_unavailable";
    public const string SourceDirectoryMissing = "window.general.source_directory_missing";
    public const string SourceFileMissing = "window.general.source_file_missing";
    public const string SourceUrlInvalid = "message.general.source_url_invalid";
    public const string SourceOpenFailed = "message.general.source_open_failed";
    public const string SourceStreamEnded = "window.general.source_stream_ended";
    public const string PreviewFailed = "message.general.preview_failed";
    public const string DestinationRequired = "message.general.destination_required";
    public const string DestinationMissing = "window.general.destination_missing";
    public const string CatalogFolderRequired = "message.general.catalog_folder_required";
    public const string LabelRequired = "message.general.label_required";
    public const string SourceAdded = "window.general.source_added";
    public const string SourceRemoved = "window.general.source_removed";
    public const string FrameWriteFailed = "message.general.frame_write_failed";
    public const string DiskFullTitle = "window.general.disk_full.title";
    public const string DiskFull = "window.general.disk_full.message";
    public const string OutputType = "window.options.output.type";
    public const string OutputImage = "window.options.output.image";
    public const string OutputVideo = "window.options.output.video";
    public const string OutputFormat = "window.options.output.format";
    public const string OutputRegions = "window.options.output.regions";
    public const string RetentionGigabytes = "window.options.retention_gigabytes";
    public const string FolderProvider = "window.general.folder.provider";
    public const string FolderLabel = "window.general.folder.label";
    public const string FolderSourceType = "window.general.folder.source_type";
    public const string FolderDestination = "window.general.folder.destination";
    public const string FolderLatitude = "window.general.folder.latitude";
    public const string FolderLongitude = "window.general.folder.longitude";
    public const string HlsTestVideo = "window.general.hls_test_video";
    public const string ImportFailed = "message.general.import_failed";
    public const string StopPreview = "dialog.capture.preview.stop";
    public const string CaptureSuspended = "dialog.capture.suspended";

    /// <summary>Localization key for a detector name, for example <c>window.motion.detector.mog2.name</c>.</summary>
    public static string DetectorName(string detectorId) => DetectorPrefix + detectorId + ".name";

    /// <summary>Localization key for a detector description.</summary>
    public static string DetectorDescription(string detectorId) => DetectorPrefix + detectorId + ".description";

    /// <summary>Localization key for a detector parameter label.</summary>
    public static string ParameterName(string parameterKey)
    {
        // Parameter keys are camelCase in code and snake_case in the catalogs, for example minAreaPercent.
        var key = new StringBuilder("window.options.parameter.");
        foreach (var character in parameterKey)
        {
            if (char.IsUpper(character))
            {
                key.Append('_').Append(char.ToLowerInvariant(character));
            }
            else
            {
                key.Append(character);
            }
        }

        return key.ToString();
    }
}
