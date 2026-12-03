using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using SkyCD.Plugin.Feature.MotionDetector.Models;
using SkyCD.SDK.Capabilities.Sources;
using SkyCD.SDK.Capabilities.Menu;
using SkyCD.UI.Capture;
using SkyCD.UI.Localization;

using SkyCD.SDK.Capabilities.Logging;

namespace SkyCD.Plugin.Feature.MotionDetector.Capture;

/// <summary>
/// Watches one source's physical destination folder and hands every captured image to the host for catalog
/// import. Files that already existed when the watcher started are ignored, so restarting a source never
/// re-imports an old folder. Imports are sequential, which preserves capture order and bounds DB pressure.
/// </summary>
internal sealed class DestinationWatcher : IDisposable
{
    private const int MaxBatch = 20;
    private const int StableChecks = 20;

    private readonly SourceConfiguration source;
    private readonly ISourceFactoryHostApi host;
    private readonly Action<string> report;
    private readonly string? catalogParentId;
    private readonly string? captureDirectory;
    private readonly Lazy<Task<(double Latitude, double Longitude)?>> coordinates;
    private readonly FileSystemWatcher? watcher;
    private readonly Channel<(string Path, bool Expired, bool Temporary)> pending =
        Channel.CreateUnbounded<(string, bool, bool)>();
    private readonly HashSet<string> known = new(StringComparer.OrdinalIgnoreCase);
    private readonly CancellationTokenSource cancellation;
    private readonly Task pump;
    private readonly IPluginLogger? logger;
    private bool disposed;

    public DestinationWatcher(SourceConfiguration source, ISourceFactoryHostApi host, Action<string> report,
        string? catalogParentId = null, (double Latitude, double Longitude)? coordinates = null,
        string? captureDirectory = null, CancellationToken catalogToken = default, IPluginLogger? logger = null)
    {
        this.source = source;
        this.host = host;
        this.report = report;
        this.catalogParentId = catalogParentId;
        this.captureDirectory = captureDirectory;
        this.logger = logger;
        this.coordinates = new Lazy<Task<(double Latitude, double Longitude)?>>(() =>
            coordinates is not null
                ? Task.FromResult(coordinates)
                : PublicWebcamDirectory.FindCoordinatesAsync(source.Location));
        var directory = captureDirectory ?? source.DestinationFolder;
        Directory.CreateDirectory(directory);
        if (captureDirectory is null)
        {
            SeedExisting();
            watcher = new FileSystemWatcher(directory)
            {
                IncludeSubdirectories = true,
                Filter = "*.*",
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.Size
            };
            watcher.Created += OnFile;
            watcher.Renamed += OnRenamed;
            watcher.EnableRaisingEvents = true;
        }
        cancellation = CancellationTokenSource.CreateLinkedTokenSource(catalogToken);
        pump = Task.Run(PumpAsync);
    }

    public string DestinationFolder => source.DestinationFolder;

    private void SeedExisting()
    {
        try
        {
            foreach (var path in Directory.EnumerateFiles(source.DestinationFolder, "*", SearchOption.AllDirectories))
            {
                if (IsImage(path))
                {
                    known.Add(path);
                }
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            report(LocalizationService.Current.Format(MotionDetectorKeys.DestinationMissing, source.DestinationFolder));
        }
    }

    private void OnFile(object sender, FileSystemEventArgs args) => Enqueue(args.FullPath);

    private void OnRenamed(object sender, RenamedEventArgs args) => Enqueue(args.FullPath);

    public void Enqueue(string path)
    {
        if (captureDirectory is null && !IsImage(path))
        {
            return;
        }

        if (captureDirectory is null)
        {
            lock (known)
            {
                if (!known.Add(path))
                {
                    return;
                }
            }
        }

        pending.Writer.TryWrite((path, false, false));
    }

    public void EnqueueTemporary(string path) => pending.Writer.TryWrite((path, false, true));

    public void EnqueueExpired(string path) => pending.Writer.TryWrite((path, true, false));

    public async Task CompleteAsync()
    {
        pending.Writer.TryComplete();
        try
        {
            await pump.WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            cancellation.Cancel();
        }
    }

    private static bool IsImage(string path) =>
        CaptureSourceKinds.ImageExtensions.Contains(Path.GetExtension(path).ToLowerInvariant());

    private async Task PumpAsync()
    {
        try
        {
            while (await pending.Reader.WaitToReadAsync(cancellation.Token).ConfigureAwait(false))
            {
                var batch = new List<SourceFile>(MaxBatch);
                while (batch.Count < MaxBatch && pending.Reader.TryRead(out var pendingFile))
                {
                    cancellation.Token.ThrowIfCancellationRequested();
                    if (pendingFile.Expired)
                    {
                        // A prior item in the same batch may have disappeared before import.
                        batch.RemoveAll(file => file.Properties["FullName"] == pendingFile.Path);
                        if (host is ICaptureRetentionHost retentionHost)
                        {
                            try
                            {
                                await retentionHost.RemoveExpiredCaptureAsync(source.SourceId, source.CatalogFolder,
                                    catalogParentId, pendingFile.Path, cancellation.Token).ConfigureAwait(false);
                            }
                            catch (Exception) when (!cancellation.IsCancellationRequested)
                            {
                                logger?.Log(PluginLogLevel.Warning, "Could not remove an expired motion capture from the catalog.");
                                report(LocalizationService.Current.Format(MotionDetectorKeys.ImportFailed,
                                    source.DestinationFolder));
                            }
                        }

                        continue;
                    }

                    var file = await BuildAsync(pendingFile.Path, pendingFile.Temporary, cancellation.Token)
                        .ConfigureAwait(false);
                    if (file is not null)
                    {
                        batch.Add(file);
                        if (pendingFile.Temporary)
                        {
                            break;
                        }
                    }
                }

                if (batch.Count == 0)
                {
                    continue;
                }

                try
                {
                    cancellation.Token.ThrowIfCancellationRequested();
                    await host.ImportSourceFilesAsync(batch, cancellation.Token).ConfigureAwait(false);
                    if (logger?.IsEnabled(PluginLogLevel.Debug) == true)
                    {
                        logger.Log(PluginLogLevel.Debug, $"Imported {batch.Count} motion capture files into the catalog.");
                    }
                }
                catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
                {
                    return;
                }
                catch (Exception)
                {
                    logger?.Log(PluginLogLevel.Warning, "Could not import motion captures into the catalog.");
                    report(LocalizationService.Current.Format(MotionDetectorKeys.ImportFailed,
                        source.DestinationFolder));
                }
            }
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            // Shutdown.
        }
    }

    private async Task<SourceFile?> BuildAsync(string path, bool temporary, CancellationToken cancellationToken)
    {
        var info = temporary ? new FileInfo(path) :
            await WaitForStableAsync(path, cancellationToken).ConfigureAwait(false);
        if (info is null)
        {
            return null;
        }

        var length = info.Exists ? info.Length : 0;
        var properties = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["Name"] = info.Name,
            ["Size"] = length.ToString(CultureInfo.InvariantCulture),
            ["LastWriteTime"] = info.LastWriteTime.ToString("O", CultureInfo.InvariantCulture),
            ["LastAccessTime"] = info.LastAccessTime.ToString("O", CultureInfo.InvariantCulture),
            ["CreationTime"] = info.CreationTime.ToString("O", CultureInfo.InvariantCulture),
            ["IsReadOnly"] = (info.Exists && info.IsReadOnly).ToString(CultureInfo.InvariantCulture),
            ["Attributes"] = (info.Exists ? info.Attributes : FileAttributes.Normal).ToString(),
            ["FullName"] = info.FullName
        };
        if (captureDirectory is not null)
        {
            properties[ICaptureCatalogPlacement.TemporaryPathProperty] = Path.ChangeExtension(info.FullName, ".tmp");
        }
        properties[ICaptureCatalogPlacement.SourceIdProperty] = source.SourceId;
        if (!string.IsNullOrWhiteSpace(catalogParentId))
        {
            properties[ICaptureCatalogPlacement.ParentIdProperty] = catalogParentId;
        }

        if (CaptureSourceKinds.IsUrl(source.KindId))
        {
            properties["Source"] = source.Location;
            if (await coordinates.Value.WaitAsync(cancellationToken).ConfigureAwait(false) is { } location)
            {
                properties["GPSLatitude"] = location.Latitude.ToString("R", CultureInfo.InvariantCulture);
                properties["GPSLongitude"] = location.Longitude.ToString("R", CultureInfo.InvariantCulture);
            }
        }

        return new SourceFile(
            source.CatalogFolder,
            captureDirectory is null
                ? info.LastWriteTime.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)
                : Path.GetFileName(info.DirectoryName)!,
            info.Name,
            length,
            properties);
    }

    /// <summary>
    /// Waits until the writer has finished flushing: the size must stay unchanged across two checks. A file
    /// that vanishes or never grows is dropped instead of imported half-written.
    /// </summary>
    private static async Task<FileInfo?> WaitForStableAsync(string path, CancellationToken cancellationToken)
    {
        long previous = -1;
        for (var attempt = 0; attempt < StableChecks; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var info = new FileInfo(path);
            if (!info.Exists)
            {
                return null;
            }

            if (info.Length > 0 && info.Length == previous)
            {
                return info;
            }

            previous = info.Length;
            await Task.Delay(150, cancellationToken).ConfigureAwait(false);
        }

        return null;
    }

    public void Dispose()
    {
        if (disposed)
        {
            return;
        }

        disposed = true;
        if (watcher is not null)
        {
            watcher.EnableRaisingEvents = false;
            watcher.Created -= OnFile;
            watcher.Renamed -= OnRenamed;
            watcher.Dispose();
        }
        cancellation.Cancel();
        pending.Writer.TryComplete();
        try
        {
            pump.Wait(TimeSpan.FromSeconds(5));
        }
        catch (AggregateException)
        {
            // Cancellation races are expected during shutdown.
        }

        cancellation.Dispose();
    }
}
