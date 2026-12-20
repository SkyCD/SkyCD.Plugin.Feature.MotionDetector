using SkyCD.SDK.Properties;
using SkyCD.SDK.Models;
using SkyCD.Plugin.Feature.MotionDetector.Configuration;
using SkyCD.SDK.Plugins;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Threading;
using Avalonia.Automation;
using Avalonia.Media.Imaging;
using SkyCD.Plugin.Feature.MotionDetector.Capture;
using SkyCD.Plugin.Feature.MotionDetector.Detectors;
using SkyCD.Plugin.Feature.MotionDetector.Exceptions;
using SkyCD.Plugin.Feature.MotionDetector.Models;
using SkyCD.Plugin.Feature.MotionDetector.Views;
using SkyCD.SDK.Capabilities.Catalog;
using SkyCD.SDK.Capabilities.Configuration;
using SkyCD.SDK.Capabilities.Sources;
using SkyCD.UI.Controls.Inputs;
using SkyCD.UI.Localization;

namespace SkyCD.Plugin.Feature.MotionDetector;

public sealed partial class MotionDetectorPlugin
{
    private const string SourceType = "motion-detector.capture";
    private static readonly string ProtectedEndpoint = JsonNamingPolicy.CamelCase.ConvertName(nameof(MotionDetectorSourceConfiguration.Endpoint));
    private const string CaptureRoot = "skycd.live_source_root";

    public LiveSourceType Type => LiveSourceType.SourceFactory;
    public System.Type ConfigurationModelType => typeof(MotionDetectorSourceConfiguration);

    public IReadOnlyCollection<string> SupportedFolderTypes { get; } = [SourceType];
    public string[] SecretPropertiesNames => [$"{KnownPropertyKeys.LiveSourceConfiguration}.{ProtectedEndpoint}"];

    public Task<ILiveSourceConfigurationArea> CreateConfigurationAreaAsync(string folderType, string? catalogPath,
        string? catalogParentId, ILiveSourceConfigurationModel? initialConfiguration, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (folderType != SourceType)
        {
            throw new ArgumentOutOfRangeException(nameof(folderType), folderType, "Unsupported source type.");
        }

        var kinds = GetSourceKinds();
        var fields = new CaptureSourceSetupView();
        var kind = fields.SourceKind;
        kind.ItemsSource = kinds.Select(item => item.DisplayName).ToArray();
        kind.SelectedIndex = 0;
        AutomationProperties.SetName(kind, LocalizationService.Current.Get(HostTextKeys.CaptureSourceType));
        var devices = fields.Devices;
        var location = fields.Location;
        var examples = StreamExamples.Urls;
        var streamLocation = fields.StreamLocation;
        streamLocation.ItemsSource = examples;
        streamLocation.ItemFilter = (search, item) => item is CaptureUrlOption option &&
            (option.Label.Contains(search ?? string.Empty, StringComparison.OrdinalIgnoreCase) ||
             option.Url.Contains(search ?? string.Empty, StringComparison.OrdinalIgnoreCase));
        var showExamples = fields.ShowExamples;
        AutomationProperties.SetName(showExamples, LocalizationService.Current.Get(HostTextKeys.CaptureUrlExamples));
        var streamField = fields.StreamField;
        showExamples.Click += (_, _) =>
        {
            streamLocation.Focus();
            streamLocation.IsDropDownOpen = false;
            streamLocation.FilterMode = AutoCompleteFilterMode.None;
            streamLocation.IsDropDownOpen = true;
        };
        streamLocation.DropDownClosed += (_, _) => streamLocation.FilterMode = AutoCompleteFilterMode.Custom;
        var cameraDirectoryAttribution = fields.CameraDirectoryAttribution;
        var preview = fields.Preview;
        preview.Content = LocalizationService.Current.Get(HostTextKeys.CapturePreview);
        var image = fields.PreviewImage;
        var status = fields.Status;
        var lifetime = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        IReadOnlyList<SourceDevice> cameras = [];
        SourceKind SelectedKind() => kinds[Math.Max(0, kind.SelectedIndex)];
        string? SelectedEndpoint(SourceKind selected) => selected.UseDevicePicker
            ? (devices.SelectedIndex >= 0 ? cameras[devices.SelectedIndex].Id : null)
            : selected.UseFilePicker ? location.FilePath : streamLocation.Text?.Trim();

        var directoryAvailable = false;

        void UpdateLocation()
        {
            var selected = SelectedKind();
            if (selected.UseDevicePicker)
            {
                cameras = GetDevices(selected.Id);
                devices.ItemsSource = cameras.Select(device => device.DisplayName).ToArray();
                devices.SelectedIndex = cameras.Count > 0 ? 0 : -1;
            }

            AutomationProperties.SetName(devices, selected.LocationLabel);
            location.Label = selected.LocationLabel;
            location.IsVisible = selected.UseFilePicker;
            AutomationProperties.SetName(streamLocation, selected.LocationLabel);
            streamLocation.PlaceholderText = selected.LocationLabel;
            streamField.IsVisible = CaptureSourceKinds.IsUrl(selected.Id);
            cameraDirectoryAttribution.IsVisible = streamField.IsVisible && directoryAvailable;
            devices.IsVisible = selected.UseDevicePicker;
        }

        kind.SelectionChanged += (_, _) => UpdateLocation();
        UpdateLocation();
        var loadingDirectory = false;
        streamLocation.DropDownOpening += async (_, _) =>
        {
            if (loadingDirectory || directoryAvailable)
            {
                return;
            }

            loadingDirectory = true;
            try
            {
                var directory = await PublicWebcamDirectory.LoadAsync();
                if (!lifetime.IsCancellationRequested && directory.Count > 0)
                {
                    streamLocation.ItemsSource = directory.Concat(examples).ToArray();
                    directoryAvailable = true;
                    cameraDirectoryAttribution.IsVisible = streamField.IsVisible;
                }
            }
            finally
            {
                loadingDirectory = false;
            }
        };
        CancellationTokenSource? activePreview = null;
        Task? previewCompletion = null;
        void StopPreview() => activePreview?.Cancel();
        kind.SelectionChanged += (_, _) => StopPreview();
        devices.SelectionChanged += (_, _) => StopPreview();
        location.PropertyChanged += (_, args) =>
        {
            if (args.Property == FilePicker.FilePathProperty)
            {
                StopPreview();
            }
        };
        streamLocation.TextChanged += (_, _) => StopPreview();
        preview.Click += async (_, _) =>
        {
            if (activePreview is not null)
            {
                StopPreview();
                return;
            }

            var selected = SelectedKind();
            if (selected.UseFilePicker && !location.TryValidateFile())
            {
                return;
            }

            if (SelectedEndpoint(selected) is not { Length: > 0 } endpoint)
            {
                status.Text = selected.LocationLabel;
                return;
            }

            using var running = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
            var token = running.Token;
            activePreview = running;
            preview.Content = Get(MotionDetectorKeys.StopPreview);
            var input = new SourceConfiguration(string.Empty, selected.Id, endpoint, string.Empty, string.Empty, string.Empty);
            try
            {
                previewCompletion = CapturePreviewer.StreamAsync(input, GetDetectorSettings(), async result =>
                {
                    await Dispatcher.UIThread.InvokeAsync(() =>
                    {
                        if (token.IsCancellationRequested)
                        {
                            return;
                        }

                        (image.Source as IDisposable)?.Dispose();
                        using var frame = result.Image is { } bytes ? new MemoryStream(bytes, writable: false) : null;
                        image.Source = frame is null ? null : new Bitmap(frame);
                        status.Text = result.Message;
                    });
                }, token);
                await previewCompletion;
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
            }
            catch (Exception)
            {
                if (!token.IsCancellationRequested)
                {
                    status.Text = Get(MotionDetectorKeys.PreviewFailed);
                }
            }
            finally
            {
                activePreview = null;
                previewCompletion = null;
                if (!lifetime.IsCancellationRequested)
                {
                    preview.Content = LocalizationService.Current.Get(HostTextKeys.CapturePreview);
                }
            }
        };

        var initial = initialConfiguration as MotionDetectorSourceConfiguration;
        if (initial is not null)
        {
            var index = Array.FindIndex(kinds.ToArray(), item => item.Id == initial.Kind);
            if (index >= 0) kind.SelectedIndex = index;
            var endpoint = initial.Endpoint ?? initial.Location;
            if (SelectedKind().UseDevicePicker) devices.SelectedIndex = Array.FindIndex(cameras.ToArray(), camera => camera.Id == endpoint);
            else if (SelectedKind().UseFilePicker) location.FilePath = endpoint;
            else streamLocation.Text = endpoint;
        }
        return Task.FromResult<ILiveSourceConfigurationArea>(new ConfigurationArea(fields, initial,
            () => (SelectedKind().Id, SelectedEndpoint(SelectedKind())), async token =>
        {
            token.ThrowIfCancellationRequested();
            var selected = SelectedKind();
            var endpoint = SelectedEndpoint(selected);
            if (selected.UseFilePicker && !location.TryValidateFile())
            {
                status.Text = location.ValidationFeedback ?? selected.LocationLabel;
                return null;
            }
            if (string.IsNullOrWhiteSpace(endpoint) ||
                CaptureSourceKinds.IsUrl(selected.Id) && !Uri.TryCreate(endpoint, UriKind.Absolute, out _))
            {
                status.Text = selected.LocationLabel;
                return null;
            }
            if (previewCompletion is { } previewTask)
            {
                StopPreview();
                try { await previewTask.WaitAsync(token); }
                catch (Exception) when (!token.IsCancellationRequested) { }
            }
            var protectEndpoint = CaptureSourceKinds.IsUrl(selected.Id) &&
                Uri.TryCreate(endpoint, UriKind.Absolute, out var address) &&
                (address.UserInfo.Length > 0 || address.Query.Length > 0 || address.Fragment.Length > 0);
            var detector = GetDetectorSettings();
            var output = GetOutputSettings();
            return new MotionDetectorSourceConfiguration
            {
                IsEnabled = initial?.IsEnabled ?? true,
                Kind = selected.Id,
                Location = protectEndpoint ? null : endpoint,
                Endpoint = protectEndpoint ? endpoint : null,
                DetectorId = initial?.DetectorId ?? detector.DetectorId,
                DetectorParameters = initial?.DetectorParameters ?? detector.Parameters,
                OutputFormat = initial?.OutputFormat ?? output.Format,
                IncludeRegions = initial?.IncludeRegions ?? output.IncludeRegions,
                RetentionGigabytes = initial?.RetentionGigabytes ?? output.RetentionGigabytes
            };
        }, () =>
        {
            lifetime.Cancel();
            lifetime.Dispose();
            (image.Source as IDisposable)?.Dispose();
        }));
    }

    private sealed class ConfigurationArea(CaptureSourceSetupView fields, MotionDetectorSourceConfiguration? initial,
        Func<(string Kind, string? Endpoint)> snapshot, Func<CancellationToken, Task<MotionDetectorSourceConfiguration?>> validate,
        Action dispose) : ILiveSourceConfigurationArea
    {
        private readonly (string Kind, string? Endpoint) original = snapshot();
        private MotionDetectorSourceConfiguration configuration = initial ?? new();
        public object Content => fields;
        public bool IsChanged => original != snapshot();
        public ILiveSourceConfigurationModel Configuration => configuration;
        public void Dispose() => dispose();
        public async Task<bool> ValidateAsync(CancellationToken cancellationToken = default)
        {
            var validated = await validate(cancellationToken);
            if (validated is null) return false;
            configuration = validated;
            return true;
        }
    }

    public Task RegisterAsync(CatalogItem folder, ICatalogMediaToken token, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.CompletedTask;
    }

    public Task UnregisterAsync(ICatalogMediaToken token, CancellationToken cancellationToken) => Task.CompletedTask;

    public IReadOnlyList<IBackgroundTask> CreateBackgroundTasks(CatalogItem folder, ICatalogMediaToken token)
    {
        var configuration = folder.Properties.GetValue<MotionDetectorSourceConfiguration>(KnownPropertyKeys.LiveSourceConfiguration);
        if (catalog is null || folder.SourceType != SourceType || configuration is null ||
            configuration.Kind is not { } kindId || !GetSourceKinds().Any(kind => kind.Id == kindId) ||
            folder.Properties.GetValueOrDefault(CaptureRoot) is not string destination ||
            !Path.IsPathFullyQualified(destination) || !Enum.IsDefined(configuration.OutputFormat))
        {
            throw new MotionDetectorSourceException(folder.Name);
        }

        var location = configuration.Endpoint ?? configuration.Location;
        if (string.IsNullOrWhiteSpace(location))
        {
            throw new MotionDetectorSourceException(folder.Name);
        }

        var detectorId = configuration.DetectorId ?? DetectorCatalog.FrameDifference;
        var detector = new SourceDetectorSettings(detectorId, DetectorCatalog.Normalize(detectorId, configuration.DetectorParameters));
        var output = new CaptureOutputSettings(configuration.OutputFormat, configuration.IncludeRegions, configuration.RetentionGigabytes);
        var source = new SourceConfiguration(folder.Id, kindId, location, destination, folder.Name, folder.Name);
        return [new CaptureSourceRunner(source, () => detector, catalog, token, Report,
            output: output, reportDiskFull: path => _ = ShowDiskFullAsync(path), logger: logger)];
    }
}
