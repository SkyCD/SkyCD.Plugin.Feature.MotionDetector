using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using IconPacks.Avalonia.Lucide;
using SkyCD.Plugin.Feature.MotionDetector.Exceptions;
using SkyCD.Plugin.Feature.MotionDetector.Models;
using SkyCD.SDK.Capabilities.Sources;
using SkyCD.SDK.Capabilities.Configuration;
using SkyCD.UI.Localization;

namespace SkyCD.Plugin.Feature.MotionDetector.Views;

/// <summary>One selectable motion detector.</summary>
public sealed record DetectorChoice(string Id, string DisplayName, string Description)
{
    public PackIconLucideKind Icon => Id switch
    {
        "farneback" => PackIconLucideKind.Wind,
        "mog2" or "knn" or "running-average" => PackIconLucideKind.Layers,
        "edge-change" or "silhouette" => PackIconLucideKind.ScanLine,
        "perceptual-difference" => PackIconLucideKind.Eye,
        "blob-tracking" or "object-tracking" => PackIconLucideKind.Target,
        "person-vehicle" => PackIconLucideKind.Users,
        _ => PackIconLucideKind.Activity
    };
}

public sealed record CaptureOutputMode(bool IsVideo, string Label)
{
    public PackIconLucideKind Icon => IsVideo ? PackIconLucideKind.Video : PackIconLucideKind.Image;
}

public sealed record CaptureFormatChoice(CaptureOutputFormat Format)
{
    public bool IsVideo => Format is CaptureOutputFormat.AVI or CaptureOutputFormat.MP4;

    public PackIconLucideKind Icon => IsVideo ? PackIconLucideKind.Video : PackIconLucideKind.Image;
}

/// <summary>A numeric detector parameter bound to a slider row on the options page.</summary>
public sealed partial class DetectorParameterRow : ObservableObject
{
    public DetectorParameterRow(SourceDetectorParameter parameter, double value)
    {
        Key = parameter.Key;
        DisplayName = parameter.DisplayName;
        Minimum = parameter.Minimum;
        Maximum = parameter.Maximum;
        this.value = value;
    }

    public string Key { get; }

    public string DisplayName { get; }

    public double Minimum { get; }

    public double Maximum { get; }

    [ObservableProperty]
    private double value;

    public string ValueText => Value.ToString("0.###", CultureInfo.CurrentCulture);

    partial void OnValueChanged(double value) => OnPropertyChanged(nameof(ValueText));
}

/// <summary>
/// Options page for the global detector selection. The page reads the plugin's in-memory settings, so it opens
/// without touching storage; saving persists through plugin storage, which requires an open catalog.
/// </summary>
public sealed partial class MotionDetectorOptionsViewModel : ObservableObject
{
    private readonly MotionDetectorPlugin plugin;
    private readonly Dictionary<string, Dictionary<string, double>> remembered = new(StringComparer.Ordinal);
    private static readonly CaptureFormatChoice[] ImageFormats =
        [new(CaptureOutputFormat.JPEG), new(CaptureOutputFormat.WEBP), new(CaptureOutputFormat.TIFF), new(CaptureOutputFormat.PNG)];
    private static readonly CaptureFormatChoice[] VideoFormats = [new(CaptureOutputFormat.AVI), new(CaptureOutputFormat.MP4)];

    public MotionDetectorOptionsViewModel(MotionDetectorPlugin plugin)
    {
        this.plugin = plugin ?? throw new ArgumentNullException(nameof(plugin));
        IsCatalogOpen = plugin.IsCatalogAvailable;
        foreach (var detector in plugin.GetDetectors())
        {
            Detectors.Add(new DetectorChoice(detector.Id, detector.DisplayName, detector.Description));
        }

        var settings = plugin.GetDetectorSettings();
        SelectedDetector = Detectors.FirstOrDefault(choice => choice.Id == settings.DetectorId)
                           ?? Detectors.FirstOrDefault();
        if (SelectedDetector?.Id == settings.DetectorId && settings.DetectorId is not null)
        {
            remembered[settings.DetectorId] = new Dictionary<string, double>(settings.Parameters,
                StringComparer.Ordinal);
        }

        RebuildParameters();
        var localizer = LocalizationService.Current;
        OutputModes = [new(false, localizer.Get(MotionDetectorKeys.OutputImage)),
            new(true, localizer.Get(MotionDetectorKeys.OutputVideo))];
        var output = plugin.GetOutputSettings();
        SelectedOutputMode = OutputModes.Single(mode => mode.IsVideo == output.IsVideo);
        SelectedFormat = OutputFormats.Single(choice => choice.Format == output.Format);
        IncludeRegions = output.IncludeRegions;
        RetentionGigabytes = output.RetentionGigabytes;
    }

    public ObservableCollection<DetectorChoice> Detectors { get; } = [];

    public ObservableCollection<DetectorParameterRow> Parameters { get; } = [];

    public IReadOnlyList<CaptureOutputMode> OutputModes { get; }
    public IReadOnlyList<CaptureFormatChoice> OutputFormats => SelectedOutputMode?.IsVideo == true ? VideoFormats : ImageFormats;

    [ObservableProperty] private CaptureOutputMode? selectedOutputMode;
    [ObservableProperty] private CaptureFormatChoice? selectedFormat;
    [ObservableProperty] private bool includeRegions;
    [ObservableProperty] private decimal? retentionGigabytes;

    partial void OnSelectedOutputModeChanged(CaptureOutputMode? value)
    {
        OnPropertyChanged(nameof(OutputFormats));
        SelectedFormat = OutputFormats[0];
    }

    [ObservableProperty]
    private DetectorChoice? selectedDetector;

    [ObservableProperty]
    private bool isCatalogOpen;

    public bool HasParameters => Parameters.Count > 0;

    partial void OnSelectedDetectorChanged(DetectorChoice? oldValue, DetectorChoice? newValue)
    {
        RememberSelection(oldValue?.Id);
        RebuildParameters();
    }

    private void RebuildParameters()
    {
        Parameters.Clear();
        var choice = SelectedDetector;
        if (choice is null)
        {
            OnPropertyChanged(nameof(HasParameters));
            return;
        }

        var descriptor = plugin.GetDetectors().FirstOrDefault(detector => detector.Id == choice.Id);
        if (descriptor is null)
        {
            OnPropertyChanged(nameof(HasParameters));
            return;
        }

        var values = remembered.TryGetValue(descriptor.Id, out var stored)
            ? stored
            : descriptor.Parameters.ToDictionary(parameter => parameter.Key,
                parameter => parameter.DefaultValue, StringComparer.Ordinal);
        foreach (var parameter in descriptor.Parameters)
        {
            Parameters.Add(new DetectorParameterRow(parameter,
                values.TryGetValue(parameter.Key, out var value) ? value : parameter.DefaultValue));
        }

        OnPropertyChanged(nameof(HasParameters));
    }

    private void RememberSelection(string? id)
    {
        if (id is { Length: > 0 } && Parameters.Count > 0)
        {
            remembered[id] = Parameters.ToDictionary(row => row.Key, row => row.Value, StringComparer.Ordinal);
        }
    }

    internal async Task<PluginConfigurationResult> SaveAsync(PluginConfigurationRequest request,
        CancellationToken cancellationToken)
    {
        var parameters = Parameters.ToDictionary(row => row.Key, row => row.Value, StringComparer.Ordinal);
        var current = plugin.GetDetectorSettings();
        var format = (SelectedFormat is { } selected && OutputFormats.Contains(selected) ? selected : OutputFormats[0]).Format;
        var output = new CaptureOutputSettings(format, IncludeRegions, Math.Clamp(RetentionGigabytes ?? 10m, 0.01m, 100000m));
        try
        {
            if (IsCatalogOpen && (plugin.GetOutputSettings() != output || current.DetectorId != SelectedDetector?.Id ||
                                  !current.Parameters.OrderBy(pair => pair.Key)
                                      .SequenceEqual(parameters.OrderBy(pair => pair.Key))))
            {
                await plugin.SaveCaptureSettingsAsync(new SourceDetectorSettings(SelectedDetector?.Id, parameters),
                    output, cancellationToken);
            }

            return new PluginConfigurationResult { Success = true, Settings = request.CurrentSettings };
        }
        catch (MotionDetectorSettingsException)
        {
            return new PluginConfigurationResult
            {
                Success = false,
                Error = LocalizationService.Current.Get(MotionDetectorKeys.CatalogUnavailable)
            };
        }
        catch (MotionDetectorSourceException exception)
        {
            return new PluginConfigurationResult { Success = false, Error = exception.Message };
        }
    }
}
