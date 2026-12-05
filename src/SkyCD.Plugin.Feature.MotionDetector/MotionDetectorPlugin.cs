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

namespace SkyCD.Plugin.Feature.MotionDetector;

/// <summary>
/// Contributes motion-detector capture sources to Add To List, runs one bounded capture loop per configured
/// source, and stores sources plus detector settings in the open catalog through plugin storage.
/// </summary>
public sealed class MotionDetectorPlugin : IPluginCapability, IActivatablePluginCapability,
    ISourceFactoryPluginCapability, ISourceFactoryHostConsumer, IPluginStorageConsumer,
    IPluginConfigurationCapability, ILocalizationPluginCapability, ICatalogLifecyclePluginCapability,
    ILiveCapturePreview, ICaptureUrlExamples, ICaptureCatalogPlacement, IHostDialogConsumer, IPluginLoggerConsumer
{
    private const string ProviderIdentifier = "motion-detector";

    private readonly object gate = new();
    private readonly SemaphoreSlim syncGate = new(1, 1);
    private readonly List<SourceConfiguration> sources = [];
    private readonly Dictionary<string, CaptureSourceRunner> runners = new(StringComparer.Ordinal);
    private SourceDetectorSettings settings = PluginStateStore.DefaultSettings();
    private CaptureOutputSettings outputSettings = new();
    private IPluginStorageApi? storage;
    private ISourceFactoryHostApi? captureHost;
    private IHostDialogApi? dialogApi;
    private IPluginLogger? logger;
    private int diskFullDialogOpen;
    private bool activated;
    private bool suspended;
    private bool loaded;
    private CancellationTokenSource catalogLifetime = new();

    /// <inheritdoc />
    public event EventHandler? SourcesChanged;

    /// <inheritdoc />
    public string ProviderId => ProviderIdentifier;

    /// <inheritdoc />
    public string DisplayName => LocalizationService.Current.Get(MotionDetectorKeys.ProviderName);

    public void InitializeDialogApi(IHostDialogApi dialogApi) => this.dialogApi = dialogApi;

    public void InitializeLogger(IPluginLogger logger) => this.logger = logger;

    private async Task ShowDiskFullAsync(string destination)
    {
        if (dialogApi is not { } dialog || Interlocked.Exchange(ref diskFullDialogOpen, 1) != 0)
        {
            return;
        }

        try
        {
            var localizer = LocalizationService.Current;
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
    public bool IsCatalogAvailable
    {
        get
        {
            var host = captureHost;
            return !Volatile.Read(ref suspended) && host is { IsCatalogOpen: true } && storage is not null;
        }
    }

    /// <inheritdoc />
    public void InitializeStorage(IPluginStorageApi pluginStorage)
    {
        ArgumentNullException.ThrowIfNull(pluginStorage);
        storage = pluginStorage;
    }

    /// <inheritdoc />
    public void InitializeSourceFactoryHost(ISourceFactoryHostApi host)
    {
        ArgumentNullException.ThrowIfNull(host);
        captureHost = host;
    }

    /// <inheritdoc />
    public async Task ActivateAsync(CancellationToken cancellationToken = default)
    {
        lock (gate)
        {
            if (activated)
            {
                return;
            }

            activated = true;
        }

        await SyncRuntimeAsync().ConfigureAwait(false);
        logger?.Log(PluginLogLevel.Information, "Motion detection activated.");
    }

    /// <inheritdoc />
    public async Task DeactivateAsync(CancellationToken cancellationToken = default)
    {
        lock (gate)
        {
            activated = false;
        }

        await StopAllAsync().ConfigureAwait(false);
        logger?.Log(PluginLogLevel.Information, "Motion detection stopped.");
    }

    /// <inheritdoc />
    public void OnCatalogLifecycle(CatalogLifecycle lifecycle, string? catalogPath)
    {
        if (lifecycle is not (CatalogLifecycle.Closed or CatalogLifecycle.Opened))
        {
            return;
        }

        lock (gate)
        {
            // Cancel queued imports immediately while the old capture loops wind down asynchronously.
            catalogLifetime.Cancel();
            catalogLifetime.Dispose();
            catalogLifetime = new CancellationTokenSource();
            Volatile.Write(ref suspended, lifecycle == CatalogLifecycle.Closed);
            sources.Clear();
            settings = PluginStateStore.DefaultSettings();
            outputSettings = new CaptureOutputSettings();
            loaded = false;
            if (IsCatalogAvailable)
            {
                TryLoadState();
            }
        }

        _ = lifecycle == CatalogLifecycle.Closed ? StopAllAsync() : RestartRunnersAsync();
        SourcesChanged?.Invoke(this, EventArgs.Empty);
    }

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
                LocalizationService.Current.Format(MotionDetectorKeys.DestinationMissing,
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
    public IReadOnlyList<SourceConfiguration> GetSources()
    {
        lock (gate)
        {
            return sources.ToArray();
        }
    }

    /// <inheritdoc />
    public Task<SourceConfiguration> AddSourceAsync(SourceDraft draft,
        CancellationToken cancellationToken = default) => AddSourceAsync(draft, null, cancellationToken);

    public async Task<SourceConfiguration> AddSourceAsync(SourceDraft draft, string? catalogParentId,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(draft);
        CancellationToken catalogToken;
        lock (gate)
        {
            RequireOpenCatalog();
            catalogToken = catalogLifetime.Token;
        }
        var label = string.IsNullOrWhiteSpace(draft.Label) ? draft.KindId : draft.Label.Trim();
        var configuration = new SourceConfiguration(
            Guid.NewGuid().ToString("N"),
            draft.KindId,
            draft.Location.Trim(),
            Path.GetFullPath(draft.DestinationFolder),
            string.IsNullOrWhiteSpace(draft.CatalogFolder) ? "Motion" : draft.CatalogFolder.Trim(),
            label);

        try
        {
            Directory.CreateDirectory(configuration.DestinationFolder);
            var coordinates = CaptureSourceKinds.IsUrl(configuration.KindId)
                ? await PublicWebcamDirectory.FindCoordinatesAsync(configuration.Location).ConfigureAwait(false)
                : null;
            cancellationToken.ThrowIfCancellationRequested();
            lock (gate)
            {
                catalogToken.ThrowIfCancellationRequested();
                RequireOpenCatalog();
                RequireStore().SaveSource(configuration, catalogParentId, coordinates);
                sources.Add(configuration);
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException
                                              or ArgumentException or NotSupportedException)
        {
            throw new MotionDetectorSourceException(label);
        }

        await SyncRuntimeAsync().ConfigureAwait(false);
        SourcesChanged?.Invoke(this, EventArgs.Empty);
        Report(LocalizationService.Current.Format(MotionDetectorKeys.SourceAdded, label));
        return configuration;
    }

    /// <inheritdoc />
    public async Task RemoveSourceAsync(string sourceId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourceId);
        cancellationToken.ThrowIfCancellationRequested();
        CaptureSourceRunner? runner = null;
        SourceConfiguration? removed = null;
        lock (gate)
        {
            RequireOpenCatalog();
            RequireStore().DeleteSource(sourceId);
            if (runners.Remove(sourceId, out var existing))
            {
                runner = existing;
            }

            removed = sources.FirstOrDefault(source => source.SourceId == sourceId);
            sources.RemoveAll(source => source.SourceId == sourceId);
        }

        if (runner is not null)
        {
            await runner.StopAsync().ConfigureAwait(false);
            runner.Dispose();
        }

        SourcesChanged?.Invoke(this, EventArgs.Empty);
        if (removed is not null)
        {
            Report(LocalizationService.Current.Format(MotionDetectorKeys.SourceRemoved, removed.Label));
        }
    }

    /// <inheritdoc />
    public IReadOnlyList<SourceDetectorDescriptor> GetDetectors() => DetectorCatalog.Describe();

    /// <inheritdoc />
    public SourceDetectorSettings GetDetectorSettings()
    {
        lock (gate)
        {
            return settings;
        }
    }

    /// <inheritdoc />
    public CaptureOutputSettings GetOutputSettings()
    {
        lock (gate)
        {
            return outputSettings;
        }
    }

    public Task SaveDetectorSettingsAsync(SourceDetectorSettings updated,
        CancellationToken cancellationToken = default) =>
        SaveCaptureSettingsAsync(updated, GetOutputSettings(), cancellationToken);

    public async Task SaveCaptureSettingsAsync(SourceDetectorSettings updated, CaptureOutputSettings output,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(updated);
        cancellationToken.ThrowIfCancellationRequested();
        var detectorId = updated.DetectorId ?? DetectorCatalog.FrameDifference;
        var normalized = new SourceDetectorSettings(
            detectorId,
            DetectorCatalog.Normalize(detectorId, updated.Parameters));
        try
        {
            lock (gate)
            {
                RequireOpenCatalog();
                RequireStore().SaveSettings(normalized, output);
                settings = normalized;
                outputSettings = output;
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException
                                              or ArgumentException or NotSupportedException)
        {
            throw new MotionDetectorSettingsException();
        }

        await RestartRunnersAsync().ConfigureAwait(false);
        Report(Get(MotionDetectorKeys.Saved));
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
    public IReadOnlyDictionary<string, string> GetTranslations() => MotionDetectorTranslations.All;

    /// <summary>Cultures with an embedded catalog. Implements the SDK#38 contract once released.</summary>
    public IReadOnlySet<string> GetSupportedCultures() => MotionDetectorTranslations.GetSupportedCultures();

    /// <summary>One embedded YAML catalog, or null so the host falls back to English.</summary>
    public string? GetCatalog(string cultureName) => MotionDetectorTranslations.GetCatalog(cultureName);

    private PluginStateStore RequireStore() =>
        storage is not null
            ? new PluginStateStore(storage)
            : throw new MotionDetectorSettingsException();

    private void RequireOpenCatalog()
    {
        if (!IsCatalogAvailable)
        {
            throw new MotionDetectorSettingsException();
        }
    }

    private async Task SyncRuntimeAsync()
    {
        await syncGate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (!Volatile.Read(ref activated) || !IsCatalogAvailable)
            {
                await StopRunnersLockedAsync(keep: []).ConfigureAwait(false);
                return;
            }

            List<CaptureSourceRunner> stops = [];
            List<(CaptureSourceRunner Runner, SourceConfiguration Source, string? Parent,
                (double Latitude, double Longitude)? Coordinates)> starts = [];
            CancellationToken catalogToken;
            lock (gate)
            {
                if (!IsCatalogAvailable || !TryLoadState())
                {
                    return;
                }

                catalogToken = catalogLifetime.Token;
                foreach (var (sourceId, runner) in runners.ToArray())
                {
                    if (sources.All(source => source.SourceId != sourceId))
                    {
                        runners.Remove(sourceId);
                        stops.Add(runner);
                    }
                }

                foreach (var source in sources)
                {
                    if (runners.ContainsKey(source.SourceId))
                    {
                        continue;
                    }

                    var parent = RequireStore().GetSourceParent(source.SourceId);
                    var coordinates = RequireStore().GetSourceCoordinates(source.SourceId);
                    var runner = new CaptureSourceRunner(source, GetDetectorSettings, RequireHost(), Report,
                        parent, coordinates, GetOutputSettings(),
                        destination => _ = ShowDiskFullAsync(destination), catalogToken, logger);
                    runners[source.SourceId] = runner;
                    starts.Add((runner, source, parent, coordinates));
                }
            }

            foreach (var runner in stops)
            {
                await runner.StopAsync().ConfigureAwait(false);
                runner.Dispose();
            }

            foreach (var (runner, source, parent, coordinates) in starts)
            {
                if (catalogToken.IsCancellationRequested)
                {
                    break;
                }

                if (captureHost is ISourceFactoryFolderHost folders)
                {
                    await folders.SetSourceFolderConfigurationAsync(source, parent,
                        BuildSourceFolderConfiguration(source, coordinates)).ConfigureAwait(false);
                }
                lock (gate)
                {
                    if (runners.TryGetValue(source.SourceId, out var current) && current == runner)
                    {
                        runner.Start();
                    }
                }
            }
        }
        finally
        {
            syncGate.Release();
        }
    }

    private Dictionary<string, string> BuildSourceFolderConfiguration(SourceConfiguration source,
        (double Latitude, double Longitude)? coordinates)
    {
        var detector = GetDetectorSettings();
        var output = GetOutputSettings();
        static string Localized(string key) => ISourceFactoryFolderHost.LocalizationValuePrefix + key;
        var sourceKindKey = source.KindId switch
        {
            CaptureSourceKinds.Device => MotionDetectorKeys.SourceKindDevice,
            CaptureSourceKinds.File => MotionDetectorKeys.SourceKindFile,
            CaptureSourceKinds.JpegUrl => MotionDetectorKeys.SourceKindJpegUrl,
            CaptureSourceKinds.MjpegUrl => MotionDetectorKeys.SourceKindMjpegUrl,
            CaptureSourceKinds.MmsStream => MotionDetectorKeys.SourceKindMmsStream,
            _ => MotionDetectorKeys.SourceKindUrl
        };
        var values = new Dictionary<string, string>
        {
            [MotionDetectorKeys.FolderProvider] = Localized(MotionDetectorKeys.ProviderName),
            [UiKeys.NameLabel] = source.CatalogFolder,
            [MotionDetectorKeys.FolderLabel] = source.Label,
            [MotionDetectorKeys.FolderSourceType] = Localized(sourceKindKey),
            [UiKeys.Location] = source.Location,
            [MotionDetectorKeys.FolderDestination] = source.DestinationFolder,
            [MotionDetectorKeys.DetectorLabel] = Localized(MotionDetectorKeys.DetectorName(detector.DetectorId ?? DetectorCatalog.FrameDifference)),
            [MotionDetectorKeys.OutputType] = Localized(output.IsVideo ? MotionDetectorKeys.OutputVideo : MotionDetectorKeys.OutputImage),
            [MotionDetectorKeys.OutputFormat] = output.Format.ToString(),
            [MotionDetectorKeys.OutputRegions] = Localized(output.IncludeRegions ? UiKeys.Yes : UiKeys.No),
            [MotionDetectorKeys.RetentionGigabytes] = output.RetentionGigabytes.ToString(CultureInfo.InvariantCulture)
        };
        foreach (var (key, value) in detector.Parameters)
        {
            values[MotionDetectorKeys.ParameterName(key)] = value.ToString("R", CultureInfo.InvariantCulture);
        }
        if (coordinates is { } location)
        {
            values[MotionDetectorKeys.FolderLatitude] = location.Latitude.ToString("R", CultureInfo.InvariantCulture);
            values[MotionDetectorKeys.FolderLongitude] = location.Longitude.ToString("R", CultureInfo.InvariantCulture);
        }
        return values;
    }

    private async Task StopAllAsync()
    {
        await syncGate.WaitAsync().ConfigureAwait(false);
        try
        {
            await StopRunnersLockedAsync(keep: []).ConfigureAwait(false);
        }
        finally
        {
            syncGate.Release();
        }
    }

    private async Task RestartRunnersAsync()
    {
        await syncGate.WaitAsync().ConfigureAwait(false);
        try
        {
            await StopRunnersLockedAsync(keep: []).ConfigureAwait(false);
        }
        finally
        {
            syncGate.Release();
        }

        await SyncRuntimeAsync().ConfigureAwait(false);
    }

    private async Task StopRunnersLockedAsync(IReadOnlyCollection<string> keep)
    {
        List<CaptureSourceRunner> stops = [];
        lock (gate)
        {
            foreach (var (sourceId, runner) in runners.ToArray())
            {
                if (keep.Contains(sourceId))
                {
                    continue;
                }

                runners.Remove(sourceId);
                stops.Add(runner);
            }
        }

        foreach (var runner in stops)
        {
            await runner.StopAsync().ConfigureAwait(false);
            runner.Dispose();
        }
    }

    private bool TryLoadState()
    {
        if (loaded)
        {
            return true;
        }

        if (storage is null)
        {
            return false;
        }

        try
        {
            var store = new PluginStateStore(storage);
            var loadedSources = store.LoadSources();
            var loadedSettings = store.LoadSettings();
            var loadedOutput = store.LoadOutputSettings();
            sources.Clear();
            sources.AddRange(loadedSources);
            settings = loadedSettings;
            outputSettings = loadedOutput;
            loaded = true;

            return true;
        }
        catch (InvalidOperationException)
        {
            // Storage is catalog-scoped; a closed catalog is a pause, not an error.
            return false;
        }
        catch (Exception exception)
        {
            if (logger?.IsEnabled(PluginLogLevel.Warning) == true)
            {
                logger.Log(PluginLogLevel.Warning, $"Motion detector state could not load ({exception.GetType().Name}).");
            }

            Report(exception.Message);
            return false;
        }
    }

    private ISourceFactoryHostApi RequireHost() =>
        captureHost ?? throw new MotionDetectorSettingsException();

    private void Report(string message)
    {
        var host = captureHost;
        if (host is null)
        {
            return;
        }

        _ = host.NotifyAsync(message).ContinueWith(
            static task => _ = task.Exception, CancellationToken.None,
            TaskContinuationOptions.OnlyOnFaulted, TaskScheduler.Default);
    }

    private static string Get(string key) => LocalizationService.Current.Get(key);
}
