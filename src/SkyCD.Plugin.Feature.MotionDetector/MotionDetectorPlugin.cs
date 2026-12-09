using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Media;
using SkyCD.Plugin.Feature.MotionDetector.Capture;
using SkyCD.Plugin.Feature.MotionDetector.Configuration;
using SkyCD.Plugin.Feature.MotionDetector.Detectors;
using SkyCD.Plugin.Feature.MotionDetector.Exceptions;
using SkyCD.Plugin.Feature.MotionDetector.Models;
using SkyCD.Plugin.Feature.MotionDetector.Views;
using SkyCD.SDK.Capabilities;
using SkyCD.SDK.Capabilities.Sources;
using SkyCD.SDK.Capabilities.Catalog;
using SkyCD.SDK.Capabilities.Configuration;
using SkyCD.SDK.Capabilities.Storage;
using SkyCD.SDK.Capabilities.Logging;
using SkyCD.SDK.Capabilities.Ui;
using SkyCD.SDK.Localization;
using SkyCD.UI.Capture;
using SkyCD.UI.Localization;
using SkyCD.SDK.Services;

namespace SkyCD.Plugin.Feature.MotionDetector;

/// <summary>
/// Contributes motion-detector capture sources to Add To List, runs one bounded capture loop per configured
/// source folder, and stores each configured source in the catalog.
/// </summary>
public sealed partial class MotionDetectorPlugin(ICatalogService? catalog = null, ITranslationProvider? translations = null,
    IHostDialogService? dialogApi = null, ILogger? logger = null,
    IPluginDatabaseService? storage = null) : ILiveSource, IHasSecretProperties,
    IPluginConfigurationCapability, ILocalizationPluginCapability,
    ILiveCapturePreview, ICaptureUrlExamples,
    ITranslationRegistryConsumer
{
    private readonly ITranslationProvider text = translations ?? new ScopedTranslationProvider(MotionDetectorKeys.Text);

    private const string ProviderIdentifier = "motion-detector";

    private readonly object gate = new();
    private readonly Dictionary<ICatalogMediaToken, CaptureSourceRunner> runners = new(ReferenceEqualityComparer.Instance);
    private int diskFullDialogOpen;

    /// <inheritdoc />
    public string ProviderId => ProviderIdentifier;

    /// <inheritdoc />
    public string DisplayName => text.Get(MotionDetectorKeys.ProviderName);

    private async Task ShowDiskFullAsync(string destination)
    {
        if (dialogApi is not { } dialog || Interlocked.Exchange(ref diskFullDialogOpen, 1) != 0)
        {
            return;
        }

        try
        {
            var localizer = text;
            await dialog.AskAsync(new QuestionRequest(localizer.Get(MotionDetectorKeys.DiskFullTitle),
                localizer.Format(MotionDetectorKeys.DiskFull, destination), QuestionButtons.Ok)).ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            Report(exception.Message);
        }
        finally
        {
            Interlocked.Exchange(ref diskFullDialogOpen, 0);
        }
    }

    public IReadOnlyList<CaptureUrlOption> CaptureUrlExamples => StreamExamples.Urls;
    public string CaptureUrlDirectoryAttribution => "Statens vegvesen (NLOD)";
    public async Task<IReadOnlyList<CaptureUrlOption>> LoadCaptureUrlExamplesAsync() =>
        [.. await PublicWebcamDirectory.LoadAsync().ConfigureAwait(false), .. CaptureUrlExamples];

    /// <summary>Gets whether sources and settings can be persisted into a currently open catalog.</summary>
    public bool IsCatalogAvailable => catalog?.OpenedCatalogPath is not null;

    /// <inheritdoc />
    public IReadOnlyList<SourceKind> GetSourceKinds() =>
    [
        new(CaptureSourceKinds.Device, Get(MotionDetectorKeys.SourceKindDevice),
            Get(MotionDetectorKeys.LocationDevice), UseDevicePicker: true),
        new(CaptureSourceKinds.File, Get(MotionDetectorKeys.SourceKindFile),
            Get(MotionDetectorKeys.LocationFile), UseFilePicker: true),
        new(CaptureSourceKinds.Url, Get(MotionDetectorKeys.SourceKindUrl), Get(MotionDetectorKeys.LocationUrl))
    ];

    /// <inheritdoc />
    public IReadOnlyList<SourceDevice> GetDevices(string kindId) =>
        kindId == CaptureSourceKinds.Device ? DeviceEnumerator.Enumerate() : [];

    /// <inheritdoc />
    public Task<SourceProbeResult> ProbeAsync(SourceConfiguration configuration,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        return Task.FromResult(Probe(configuration));
    }

    private SourceProbeResult Probe(SourceConfiguration configuration)
    {
        if (!IsCatalogAvailable)
        {
            return SourceProbeResult.Unavailable(Get(MotionDetectorKeys.CatalogUnavailable));
        }

        if (string.IsNullOrWhiteSpace(configuration.DestinationFolder) ||
            !Path.IsPathFullyQualified(configuration.DestinationFolder))
        {
            return SourceProbeResult.Unavailable(Get(MotionDetectorKeys.DestinationRequired));
        }

        try
        {
            Directory.CreateDirectory(configuration.DestinationFolder);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException
                                              or ArgumentException or NotSupportedException)
        {
            return SourceProbeResult.Unavailable(
                text.Format(MotionDetectorKeys.DestinationMissing,
                    configuration.DestinationFolder));
        }

        if (configuration.KindId == CaptureSourceKinds.File)
        {
            return File.Exists(configuration.Location)
                ? SourceProbeResult.Available()
                : SourceProbeResult.Unavailable(Get(MotionDetectorKeys.SourceFileMissing));
        }

        if (CaptureSourceKinds.IsUrl(configuration.KindId))
        {
            return Uri.TryCreate(configuration.Location, UriKind.Absolute, out _)
                ? SourceProbeResult.Available()
                : SourceProbeResult.Unavailable(Get(MotionDetectorKeys.SourceUrlInvalid));
        }

        if (configuration.KindId == CaptureSourceKinds.Device)
        {
            if (DeviceEnumerator.IsWebcamId(configuration.Location))
            {
                return DeviceEnumerator.Find(configuration.Location).Count > 0
                    ? SourceProbeResult.Available()
                    : SourceProbeResult.Unavailable(Get(MotionDetectorKeys.SourceOpenFailed));
            }

            var opened = CaptureConnection.TryOpen(configuration, out var connection, out var error);
            connection?.Dispose();
            return opened
                ? SourceProbeResult.Available()
                : SourceProbeResult.Unavailable(error ?? Get(MotionDetectorKeys.SourceOpenFailed));
        }

        return SourceProbeResult.Unavailable(Get(MotionDetectorKeys.SourceOpenFailed));
    }

    /// <inheritdoc />
    public Task<SourcePreviewResult> CapturePreviewAsync(SourceConfiguration configuration,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        return CapturePreviewer.CaptureAsync(configuration, GetDetectorSettings(), cancellationToken);
    }

    public Task StreamPreviewAsync(SourceConfiguration source, Func<SourcePreviewResult, Task> publish,
        CancellationToken cancellationToken) =>
        CapturePreviewer.StreamAsync(source, GetDetectorSettings(), publish, cancellationToken);

    /// <inheritdoc />
    public IReadOnlyList<SourceDetectorDescriptor> GetDetectors() => DetectorCatalog.Describe();

    public SourceDetectorSettings GetDetectorSettings() =>
        storage is null ? PluginStateStore.DefaultSettings() : new PluginStateStore(storage).LoadSettings();

    public CaptureOutputSettings GetOutputSettings() =>
        storage is null ? new CaptureOutputSettings() : new PluginStateStore(storage).LoadOutputSettings();

    public Task SaveCaptureSettingsAsync(SourceDetectorSettings updated, CaptureOutputSettings output,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (storage is null)
        {
            throw new MotionDetectorSettingsException();
        }

        new PluginStateStore(storage).SaveSettings(updated, output);
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public IReadOnlyList<PluginConfigurationDescriptor> Configurations =>
        [new(ProviderIdentifier, Get(MotionDetectorKeys.OptionsPage), Order: -40)];

    /// <inheritdoc />
    public Task<PluginConfigurationPage> CreatePageAsync(PluginConfigurationRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        cancellationToken.ThrowIfCancellationRequested();
        if (!request.ConfigurationId.Equals(ProviderIdentifier, StringComparison.OrdinalIgnoreCase))
        {
            return Task.FromResult(new PluginConfigurationPage(
                () => new TextBlock
                {
                    Text = $"Unsupported configuration '{request.ConfigurationId}'.",
                    TextWrapping = TextWrapping.Wrap
                },
                _ => Task.FromResult(new PluginConfigurationResult
                {
                    Success = false,
                    Error = $"Unsupported configuration '{request.ConfigurationId}'."
                })));
        }

        var model = new MotionDetectorOptionsViewModel(this);
        var view = new MotionDetectorOptionsView { DataContext = model };
        return Task.FromResult(new PluginConfigurationPage(
            () => view,
            token => model.SaveAsync(request, token)));
    }

    /// <inheritdoc />
    private static readonly EmbeddedTranslationCatalog Catalogs =
        new(typeof(MotionDetectorPlugin).Assembly, "SkyCD.Plugin.Feature.MotionDetector.Translations.");

    /// <inheritdoc />
    /// <inheritdoc />
    public void InitializeTranslationRegistry(ITranslationRegistry registry) =>
        registry.RegisterCatalog(Catalogs);

    /// <inheritdoc />
    public IReadOnlyDictionary<string, string> GetTranslations() => Catalogs.GetTranslations();

    private void Report(string message) => logger?.Log(PluginLogLevel.Information, message);

    private string Get(string key) => text.Get(key);
}
