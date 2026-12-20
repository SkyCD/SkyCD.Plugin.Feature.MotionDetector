using SkyCD.SDK.Services;
using SkyCD.SDK.Collections;
using SkyCD.SDK.Models;
using SkyCD.SDK.Capabilities.Catalog;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using SkyCD.SDK.Properties;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using SkyCD.Plugin.Feature.MotionDetector.Models;
using SkyCD.SDK.Capabilities.Menu;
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
    private const int StableChecks = 20;

    private readonly SourceConfiguration source;
    private readonly ICatalogCollection catalog;
    private readonly Action<string> report;
    private readonly string? captureDirectory;
    private readonly Lazy<Task<(double Latitude, double Longitude)?>> coordinates;
    private readonly FileSystemWatcher? watcher;
    private readonly Channel<(string Path, bool Expired)> pending =
        Channel.CreateUnbounded<(string, bool)>();
    private readonly HashSet<string> known = new(StringComparer.OrdinalIgnoreCase);
    private readonly CancellationTokenSource cancellation;
    private readonly Task pump;
    private readonly ILogger? logger;
    private bool disposed;

    public DestinationWatcher(SourceConfiguration source, ICatalogCollection catalog, Action<string> report,
        (double Latitude, double Longitude)? coordinates = null,
        string? captureDirectory = null, CancellationToken catalogToken = default, ILogger? logger = null)
    {
        this.source = source;
        this.catalog = catalog;
        this.report = report;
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
            report(MotionDetectorKeys.Text.Format(MotionDetectorKeys.DestinationMissing, source.DestinationFolder));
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

        pending.Writer.TryWrite((path, false));
    }

    public void EnqueueExpired(string path) => pending.Writer.TryWrite((path, true));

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
            using var repository = catalog.Active;
            await foreach (var (path, expired) in pending.Reader.ReadAllAsync(cancellation.Token).ConfigureAwait(false))
            {
                try
                {
                    if (expired)
                    {
                        await repository.Items.DeleteAsync(CatalogId(RecordId(path)), cancellation.Token).ConfigureAwait(false);
                    }
                    else if (await BuildAsync(path, cancellation.Token).ConfigureAwait(false) is { } record)
                    {
                        await repository.Items.UpsertAsync(record, cancellation.Token).ConfigureAwait(false);
                    }
                }
                catch (Exception) when (!cancellation.IsCancellationRequested)
                {
                    logger?.Log(PluginLogLevel.Warning, "Could not update a motion capture in the catalog.");
                    report(MotionDetectorKeys.Text.Format(MotionDetectorKeys.ImportFailed, source.DestinationFolder));
                }
            }
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            // Shutdown.
        }
    }

    private string RecordId(string path) => Path.GetRelativePath(source.DestinationFolder, path)
        .Replace(Path.DirectorySeparatorChar, '/');

    private string CatalogId(string sourceRecordId)
    {
        const string pluginId = "SkyCD.Plugin.MotionDetector";
        var folderId = source.SourceId;
        var identity = $"4:live{pluginId.Length}:{pluginId}{folderId.Length}:{folderId}{sourceRecordId.Length}:{sourceRecordId}";
        return "source-" + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(identity)));
    }

    private async Task<CatalogItem?> BuildAsync(string path, CancellationToken cancellationToken)
    {
        if (await WaitForStableAsync(path, cancellationToken).ConfigureAwait(false) is not { } info)
        {
            return null;
        }

        var properties = new Dictionary<string, object?>
        {
            ["LastWriteTime"] = info.LastWriteTime.ToString("O", CultureInfo.InvariantCulture),
            ["LastAccessTime"] = info.LastAccessTime.ToString("O", CultureInfo.InvariantCulture),
            ["CreationTime"] = info.CreationTime.ToString("O", CultureInfo.InvariantCulture),
            ["IsReadOnly"] = info.IsReadOnly,
            ["Attributes"] = info.Attributes.ToString(),
        };
        if (CaptureSourceKinds.IsUrl(source.KindId) &&
            await coordinates.Value.WaitAsync(cancellationToken).ConfigureAwait(false) is { } location)
        {
            properties["GPSLatitude"] = location.Latitude.ToString("R", CultureInfo.InvariantCulture);
            properties["GPSLongitude"] = location.Longitude.ToString("R", CultureInfo.InvariantCulture);
        }

        var sourceRecordId = RecordId(info.FullName);
        properties[KnownPropertyKeys.LiveSourceRecordId] = sourceRecordId;
        return new CatalogItem(CatalogId(sourceRecordId), info.Name, CatalogItemKind.File)
        {
            ParentId = source.SourceId,
            SourceFilePath = info.FullName,
            Size = info.Length,
            Properties = new SkyCD.SDK.Properties.PropertiesCollection(properties),
        };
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
