using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Data;
using Avalonia.Layout;
using Avalonia.Threading;
using Avalonia.Automation;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using SkyCD.Plugin.Feature.MotionDetector.Capture;
using SkyCD.Plugin.Feature.MotionDetector.Detectors;
using SkyCD.Plugin.Feature.MotionDetector.Exceptions;
using SkyCD.Plugin.Feature.MotionDetector.Models;
using SkyCD.SDK.Capabilities.Catalog;
using SkyCD.SDK.Capabilities.Configuration;
using LiveSourceType = SkyCD.SDK.Capabilities.Sources.LiveSourceType;
using SkyCD.UI.Localization;

namespace SkyCD.Plugin.Feature.MotionDetector;

public sealed partial class MotionDetectorPlugin
{
    private const string SourceType = "motion-detector.capture";
    private const string SourceSettings = "skycd.motion_detector_configuration";
    private const string ProtectedEndpoint = "skycd.motion_detector_endpoint";
    private const string CaptureRoot = "skycd.live_source_root";

    public LiveSourceType Type => LiveSourceType.SourceFactory;
    public IReadOnlyCollection<string> SupportedFolderTypes { get; } = [SourceType];
    public string[] SecretPropertiesNames => [ProtectedEndpoint];

    public Task<PluginConfigurationPage?> GetFormFieldsForCreateAsync(string folderType, string? catalogPath,
        string? catalogParentId, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (folderType != SourceType)
        {
            return Task.FromResult<PluginConfigurationPage?>(null);
        }

        var kinds = GetSourceKinds();
        var kind = new ComboBox
        {
            ItemsSource = kinds.Select(item => item.DisplayName).ToArray(),
            SelectedIndex = 0,
            Classes = { "source-field" },
        };
        AutomationProperties.SetName(kind, LocalizationService.Current.Get(UiKeys.CaptureSourceType));
        var devices = new ComboBox { Classes = { "source-field" } };
        var location = new TextBox { Classes = { "source-field" } };
        var examples = StreamExamples.Urls;
        var streamLocation = new AutoCompleteBox
        {
            Classes = { "source-field" },
            ItemsSource = examples,
            ValueMemberBinding = new Binding(nameof(CaptureUrlOption.Url)),
            ItemTemplate = new FuncDataTemplate<CaptureUrlOption>((option, _) => new TextBlock { Text = option?.Label }),
            ItemFilter = (search, item) => item is CaptureUrlOption option &&
                (option.Label.Contains(search ?? string.Empty, StringComparison.OrdinalIgnoreCase) ||
                 option.Url.Contains(search ?? string.Empty, StringComparison.OrdinalIgnoreCase)),
            FilterMode = AutoCompleteFilterMode.Custom,
            MinimumPrefixLength = 0,
        };
        var showExamples = new Button { Content = "▾", Classes = { "icon-action", "source-field" } };
        AutomationProperties.SetName(showExamples, LocalizationService.Current.Get(UiKeys.CaptureUrlExamples));
        var streamField = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        Grid.SetColumn(showExamples, 1);
        streamField.Children.Add(streamLocation);
        streamField.Children.Add(showExamples);
        showExamples.Click += (_, _) =>
        {
            streamLocation.Focus();
            streamLocation.IsDropDownOpen = false;
            streamLocation.FilterMode = AutoCompleteFilterMode.None;
            streamLocation.IsDropDownOpen = true;
        };
        streamLocation.DropDownClosed += (_, _) => streamLocation.FilterMode = AutoCompleteFilterMode.Custom;
        var cameraDirectoryAttribution = new TextBlock
        {
            Classes = { "caption" },
            Text = "Statens vegvesen (NLOD)",
            IsVisible = false,
        };
        var browse = new Button
        {
            Content = LocalizationService.Current.Get(UiKeys.BrowseSourcePath),
            Classes = { "text-action" },
            HorizontalAlignment = HorizontalAlignment.Left,
        };
        var preview = new Button
        {
            Content = LocalizationService.Current.Get(UiKeys.CapturePreview),
            Classes = { "text-action" },
            HorizontalAlignment = HorizontalAlignment.Left,
        };
        var image = new Image();
        var status = new TextBlock { TextWrapping = Avalonia.Media.TextWrapping.Wrap };
        var lifetime = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        IReadOnlyList<SourceDevice> cameras = [];
        SourceKind SelectedKind() => kinds[Math.Max(0, kind.SelectedIndex)];
        string? SelectedEndpoint(SourceKind selected) => selected.UseDevicePicker
            ? (devices.SelectedIndex >= 0 ? cameras[devices.SelectedIndex].Id : null)
            : (selected.UseFilePicker ? location.Text : streamLocation.Text)?.Trim();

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

            AutomationProperties.SetName(location, selected.LocationLabel);
            AutomationProperties.SetName(devices, selected.LocationLabel);
            location.PlaceholderText = selected.LocationLabel;
            location.IsVisible = selected.UseFilePicker;
            AutomationProperties.SetName(streamLocation, selected.LocationLabel);
            streamLocation.PlaceholderText = selected.LocationLabel;
            streamField.IsVisible = CaptureSourceKinds.IsUrl(selected.Id);
            cameraDirectoryAttribution.IsVisible = streamField.IsVisible && directoryAvailable;
            devices.IsVisible = selected.UseDevicePicker;
            browse.IsVisible = selected.UseFilePicker;
        }

        kind.SelectionChanged += (_, _) => UpdateLocation();
        UpdateLocation();
        var fields = new StackPanel
        {
            Children = { kind, devices, location, browse, streamField, cameraDirectoryAttribution, preview, status, image },
        };
        fields.Bind(StackPanel.SpacingProperty, fields.GetResourceObservable("SkySpaceSm"));
        image.Bind(Layoutable.MaxHeightProperty, fields.GetResourceObservable("SkyCapturePreviewHeight"));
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
        browse.Click += async (_, _) =>
        {
            if (TopLevel.GetTopLevel(fields)?.StorageProvider is not { CanOpen: true } picker)
            {
                return;
            }

            var files = await picker.OpenFilePickerAsync(new FilePickerOpenOptions());
            if (!lifetime.IsCancellationRequested && files.FirstOrDefault()?.TryGetLocalPath() is { } path)
            {
                location.Text = path;
            }
        };
        CancellationTokenSource? activePreview = null;
        Task? previewCompletion = null;
        void StopPreview() => activePreview?.Cancel();
        kind.SelectionChanged += (_, _) => StopPreview();
        devices.SelectionChanged += (_, _) => StopPreview();
        location.TextChanged += (_, _) => StopPreview();
        streamLocation.TextChanged += (_, _) => StopPreview();
        preview.Click += async (_, _) =>
        {
            if (activePreview is not null)
            {
                StopPreview();
                return;
            }

            var selected = SelectedKind();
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
                    preview.Content = LocalizationService.Current.Get(UiKeys.CapturePreview);
                }
            }
        };

        return Task.FromResult<PluginConfigurationPage?>(new(() => fields, async token =>
        {
            token.ThrowIfCancellationRequested();
            var selected = SelectedKind();
            var endpoint = SelectedEndpoint(selected);
            if (string.IsNullOrWhiteSpace(endpoint) ||
                selected.UseFilePicker && !File.Exists(endpoint) ||
                CaptureSourceKinds.IsUrl(selected.Id) && !Uri.TryCreate(endpoint, UriKind.Absolute, out _))
            {
                return new PluginConfigurationResult { Success = false, Error = selected.LocationLabel };
            }

            if (previewCompletion is { } previewTask)
            {
                StopPreview();
                try
                {
                    await previewTask.WaitAsync(token);
                }
                catch (Exception) when (!token.IsCancellationRequested)
                {
                    // The preview owns its error feedback. A valid capture can still be configured.
                }
            }

            var protectEndpoint = CaptureSourceKinds.IsUrl(selected.Id) &&
                Uri.TryCreate(endpoint, UriKind.Absolute, out var address) &&
                (address.UserInfo.Length > 0 || address.Query.Length > 0 || address.Fragment.Length > 0);
            var settings = new CaptureFolderSettings(selected.Id, protectEndpoint ? null : endpoint,
                GetDetectorSettings(), GetOutputSettings());
            return new PluginConfigurationResult
            {
                Success = true,
                Settings = new Dictionary<string, string?>
                {
                    [SourceSettings] = JsonSerializer.Serialize(settings),
                    [ProtectedEndpoint] = protectEndpoint ? endpoint : null,
                },
            };
        }, () =>
        {
            lifetime.Cancel();
            lifetime.Dispose();
            (image.Source as IDisposable)?.Dispose();
        }));
    }

    public Task RegisterAsync(CatalogRecord folder, ICatalogMediaToken token, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (catalog is null || folder.SourceType != SourceType ||
            folder.Properties.GetValueOrDefault(SourceSettings) is not string encoded ||
            folder.Properties.GetValueOrDefault(CaptureRoot) is not string destination ||
            !Path.IsPathFullyQualified(destination) ||
            JsonSerializer.Deserialize<CaptureFolderSettings>(encoded) is not { } settings ||
            !GetSourceKinds().Any(kind => kind.Id == settings.Kind) ||
            settings.Detector is null || settings.Output is null)
        {
            throw new MotionDetectorSourceException(folder.Name);
        }

        var location = folder.Properties.GetValueOrDefault(ProtectedEndpoint) as string ?? settings.Location;
        if (string.IsNullOrWhiteSpace(location))
        {
            throw new MotionDetectorSourceException(folder.Name);
        }

        var detectorId = settings.Detector.DetectorId ?? DetectorCatalog.FrameDifference;
        var detector = new SourceDetectorSettings(detectorId, DetectorCatalog.Normalize(detectorId, settings.Detector.Parameters));
        var source = new SourceConfiguration(folder.Id, settings.Kind, location, destination, folder.Name, folder.Name);
        lock (gate)
        {
            if (runners.ContainsKey(token))
            {
                return Task.CompletedTask;
            }

            var runner = new CaptureSourceRunner(source, () => detector, catalog, token, Report,
                output: settings.Output, reportDiskFull: path => _ = ShowDiskFullAsync(path), logger: logger);
            runners.Add(token, runner);
            runner.Start();
        }

        return Task.CompletedTask;
    }

    public async Task UnregisterAsync(ICatalogMediaToken token, CancellationToken cancellationToken)
    {
        CaptureSourceRunner? runner;
        lock (gate)
        {
            runners.Remove(token, out runner);
        }

        if (runner is not null)
        {
            using (runner)
            {
                await runner.StopAsync().ConfigureAwait(false);
            }
        }
    }

    private sealed record CaptureFolderSettings(string Kind, string? Location, SourceDetectorSettings Detector,
        CaptureOutputSettings Output);
}
