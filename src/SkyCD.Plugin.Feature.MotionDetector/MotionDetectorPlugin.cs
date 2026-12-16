using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Media;
using Avalonia.Threading;
using SkyCD.Plugin.Feature.MotionDetector.Capture;
using SkyCD.Plugin.Feature.MotionDetector.Configuration;
using SkyCD.Plugin.Feature.MotionDetector.Detectors;
using SkyCD.Plugin.Feature.MotionDetector.Exceptions;
using SkyCD.Plugin.Feature.MotionDetector.Models;
using SkyCD.Plugin.Feature.MotionDetector.Views;
using SkyCD.SDK.Capabilities;
using ILiveSource = SkyCD.SDK.Capabilities.Sources.ILiveSource;
using SkyCD.SDK.Capabilities.Catalog;
using SkyCD.SDK.Capabilities.Configuration;
using SkyCD.SDK.Capabilities.Storage;
using SkyCD.SDK.Capabilities.Logging;
using SkyCD.SDK.Capabilities.Ui;
using SkyCD.SDK.Localization;
using SkyCD.UI.Localization;
using SkyCD.UI.Dialogs;
using SkyCD.SDK.Services;

namespace SkyCD.Plugin.Feature.MotionDetector;

/// <summary>
/// Contributes motion-detector capture sources to Add To List, runs one bounded capture loop per configured
/// source folder, and stores each configured source in the catalog.
/// </summary>
public sealed partial class MotionDetectorPlugin : ILiveSource, IHasSecretProperties,
    IPluginConfigurationCapability
{
    private readonly ITranslationService? text;

    private string GetText(string key) => text?.Get(key) ?? MotionDetectorKeys.Text.Get(key);

    private string FormatText(string key, params object[] arguments) =>
        text?.Format(key, arguments) ?? MotionDetectorKeys.Text.Format(key, arguments);

    private readonly ICatalogService? catalog;
    private readonly ILogger? logger;
    private readonly IPluginDatabaseService? storage;
    private readonly IBackgroundTaskService? backgroundTasks;

    public MotionDetectorPlugin(ICatalogService? catalog = null, ITranslationService? translations = null,
        ILogger? logger = null,
        IPluginDatabaseService? storage = null, IBackgroundTaskService? backgroundTasks = null)
    {
        text = translations;
        this.catalog = catalog;
        this.logger = logger;
        this.storage = storage;
        this.backgroundTasks = backgroundTasks;
        translations?.RegisterCatalog(Catalogs);
    }


    private const string ProviderIdentifier = "motion-detector";

    private readonly SemaphoreSlim registrations = new(1, 1);
    private readonly Dictionary<ICatalogMediaToken, IAsyncDisposable> runners = new(ReferenceEqualityComparer.Instance);
    private int diskFullDialogOpen;

    /// <inheritdoc />
    public string ProviderId => ProviderIdentifier;

    /// <inheritdoc />
    public string DisplayName => GetText(MotionDetectorKeys.ProviderName);

    private async Task ShowDiskFullAsync(string destination)
    {
        if (Application.Current?.ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime ||
            Interlocked.Exchange(ref diskFullDialogOpen, 1) != 0)
        {
            return;
        }

        try
        {

            await Dispatcher.UIThread.InvokeAsync(() => QuestionDialog.AskAsync(
                GetText(MotionDetectorKeys.DiskFullTitle), FormatText(MotionDetectorKeys.DiskFull, destination),
                QuestionButtons.Ok, icon: QuestionIcon.Information)).ConfigureAwait(false);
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

    /// <summary>Gets whether sources and settings can be persisted into a currently open catalog.</summary>
    public bool IsCatalogAvailable => catalog?.OpenedCatalogPath is not null;

    internal bool CanSaveDefaults => storage is not null;

    /// <inheritdoc />
    internal IReadOnlyList<SourceKind> GetSourceKinds() =>
    [
        new(CaptureSourceKinds.Device, Get(MotionDetectorKeys.SourceKindDevice),
            Get(MotionDetectorKeys.LocationDevice), UseDevicePicker: true),
        new(CaptureSourceKinds.File, Get(MotionDetectorKeys.SourceKindFile),
            Get(MotionDetectorKeys.LocationFile), UseFilePicker: true),
        new(CaptureSourceKinds.Url, Get(MotionDetectorKeys.SourceKindUrl), Get(MotionDetectorKeys.LocationUrl))
    ];

    internal Func<IReadOnlyList<SourceDevice>> EnumerateDevices { private get; init; } = DeviceEnumerator.Enumerate;

    internal IReadOnlyList<SourceDevice> GetDevices(string kindId) =>
        kindId == CaptureSourceKinds.Device ? EnumerateDevices() : [];

    /// <inheritdoc />
    internal Task<SourceProbeResult> ProbeAsync(SourceConfiguration configuration,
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
                FormatText(MotionDetectorKeys.DestinationMissing,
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
    internal Task<SourcePreviewResult> CapturePreviewAsync(SourceConfiguration configuration,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        return CapturePreviewer.CaptureAsync(configuration, GetDetectorSettings(), cancellationToken);
    }

    /// <inheritdoc />
    internal IReadOnlyList<SourceDetectorDescriptor> GetDetectors() => DetectorCatalog.Describe();

    internal SourceDetectorSettings GetDetectorSettings() =>
        storage is null ? PluginStateStore.DefaultSettings() : new PluginStateStore(storage).LoadSettings();

    public CaptureOutputSettings GetOutputSettings() =>
        storage is null ? new CaptureOutputSettings() : new PluginStateStore(storage).LoadOutputSettings();

    internal Task SaveCaptureSettingsAsync(SourceDetectorSettings updated, CaptureOutputSettings output,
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
    private void Report(string message) => logger?.Log(PluginLogLevel.Information, message);

    private string Get(string key) => GetText(key);
}
