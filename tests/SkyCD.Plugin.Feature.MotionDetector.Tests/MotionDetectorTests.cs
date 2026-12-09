using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using MetadataExtractor;
using MetadataExtractor.Formats.Exif;
using OpenCvSharp;
using YamlDotNet.Serialization;
using SkyCD.Plugin.Feature.MotionDetector.Capture;
using SkyCD.Plugin.Feature.MotionDetector;
using SkyCD.Plugin.Feature.MotionDetector.Configuration;
using SkyCD.Plugin.Feature.MotionDetector.Detectors;
using SkyCD.Plugin.Feature.MotionDetector.Models;
using SkyCD.Plugin.Feature.MotionDetector.Views;
using SkyCD.SDK.Capabilities;
using SkyCD.SDK.Capabilities.Catalog;
using SkyCD.SDK.Capabilities.Sources;
using SkyCD.SDK.Capabilities.Configuration;
using SkyCD.SDK.Capabilities.Menu;
using SkyCD.SDK.Capabilities.Storage;
using SkyCD.TestSupport;
using SkyCD.UI.Capture;
using Xunit;

namespace SkyCD.Plugin.Feature.MotionDetector.Tests;

public sealed class MotionDetectorTests
{
    [Fact]
    public void Plugin_IsACaptureSourceNotAToolsCommand()
    {
        var plugin = new MotionDetectorPlugin();

        Assert.IsAssignableFrom<IActivatablePluginCapability>(plugin);
        Assert.IsAssignableFrom<ISourceFactoryPluginCapability>(plugin);
        var configuration = Assert.IsAssignableFrom<IPluginConfigurationCapability>(plugin);
        Assert.Equal("motion-detector", Assert.Single(configuration.Configurations).ConfigurationId);
        Assert.IsNotAssignableFrom<IMenuPluginCapability>(plugin);
        Assert.Equal("motion-detector", plugin.ProviderId);
    }

    [Fact]
    public void Plugin_OffersEverySourceKind()
    {
        var plugin = new MotionDetectorPlugin();

        var kinds = plugin.GetSourceKinds().Select(kind => kind.Id).ToArray();

        Assert.Equal(
            [CaptureSourceKinds.Device, CaptureSourceKinds.File, CaptureSourceKinds.Url],
            kinds);
        Assert.True(plugin.GetSourceKinds().Single(kind => kind.Id == CaptureSourceKinds.File).UseFilePicker);
        Assert.True(plugin.GetSourceKinds().Single(kind => kind.Id == CaptureSourceKinds.Device).UseDevicePicker);
    }

    [Fact]
    public void DetectorCatalog_ListsTheScientificDetectors()
    {
        var descriptors = DetectorCatalog.Describe();

        Assert.Equal(
            [
                DetectorCatalog.FrameDifference,
                DetectorCatalog.RunningAverage,
                DetectorCatalog.Mog2,
                DetectorCatalog.Knn,
                DetectorCatalog.Farneback,
                DetectorCatalog.EdgeChange,
                DetectorCatalog.PerceptualDifference,
                DetectorCatalog.BlobTracking,
                DetectorCatalog.Silhouette,
                DetectorCatalog.ObjectTracking,
                DetectorCatalog.PersonVehicle
            ],
            descriptors.Select(descriptor => descriptor.Id));
        Assert.All(descriptors, descriptor =>
        {
            Assert.False(string.IsNullOrWhiteSpace(descriptor.DisplayName));
            Assert.NotEmpty(descriptor.Parameters);
        });

        var mog2 = descriptors.Single(descriptor => descriptor.Id == DetectorCatalog.Mog2);
        Assert.Equal(
            ["history", "varianceThreshold", "learningRate", "minAreaPercent"],
            mog2.Parameters.Select(parameter => parameter.Key));
        Assert.All(mog2.Parameters, parameter =>
            Assert.True(parameter.Minimum <= parameter.DefaultValue &&
                        parameter.DefaultValue <= parameter.Maximum));
    }

    [Fact]
    public void Translations_NameEveryDetectorInBothLanguages()
    {
        Assert.Equal(["en", "lt"], new MotionDetectorPlugin().GetTranslations().Keys.OrderBy(key => key, StringComparer.Ordinal));
        var catalogs = new MotionDetectorPlugin().GetTranslations().ToDictionary(entry => entry.Key,
            entry => LocalizationCatalogTests.ParseCatalog(entry.Value));
        Assert.Equal(catalogs["en"].Keys.Order(StringComparer.Ordinal), catalogs["lt"].Keys.Order(StringComparer.Ordinal));
        Assert.All(catalogs["lt"].Values, value => Assert.False(string.IsNullOrWhiteSpace(value)));

        foreach (var (culture, yaml) in new MotionDetectorPlugin().GetTranslations())
        {
            foreach (var spec in DetectorCatalog.Specs)
            {
                Assert.Contains($"{spec.Id}:", yaml, StringComparison.Ordinal);
                Assert.Contains("name:", yaml, StringComparison.Ordinal);
                Assert.Contains("description:", yaml, StringComparison.Ordinal);
            }

            Assert.Contains("page:", yaml, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void DetectorCatalog_NormalizesParametersWithinTheirRanges()
    {
        var normalized = DetectorCatalog.Normalize(DetectorCatalog.FrameDifference,
            new Dictionary<string, double> { ["threshold"] = 999, ["minAreaPercent"] = -5 });

        Assert.Equal(255, normalized["threshold"]);
        Assert.Equal(0, normalized["minAreaPercent"]);
        Assert.Empty(DetectorCatalog.Normalize("unknown", null));
    }

    [Fact]
    public void StateStore_RoundTripsSourcesAndSettings()
    {
        var storage = new FakeStorage();
        var source = new SourceConfiguration(
            "source-1",
            CaptureSourceKinds.JpegUrl,
            "http://camera.local/frame.jpg",
            @"D:\captures",
            "Motion",
            "Front door");

        new PluginStateStore(storage).SaveSource(source);
        new PluginStateStore(storage).SaveSettings(new SourceDetectorSettings(
            DetectorCatalog.Mog2, new Dictionary<string, double> { ["learningRate"] = 0.5 }));

        var reloaded = new PluginStateStore(storage);

        Assert.Equal(source, Assert.Single(reloaded.LoadSources()));
        var settings = reloaded.LoadSettings();
        Assert.Equal(DetectorCatalog.Mog2, settings.DetectorId);
        Assert.Equal(0.5, settings.Parameters["learningRate"]);
        Assert.Equal(500, settings.Parameters["history"]);
    }

    [Fact]
    public void StateStore_DropsUnknownDetectorAndKeepsDefaults()
    {
        var storage = new FakeStorage();
        new PluginStateStore(storage).SaveSettings(new SourceDetectorSettings("unknown-detector", new Dictionary<string, double>()));

        var loaded = new PluginStateStore(storage).LoadSettings();

        Assert.Equal(DetectorCatalog.FrameDifference, loaded.DetectorId);
        Assert.Equal(PluginStateStore.DefaultSettings().Parameters, loaded.Parameters);
    }

    [Fact]
    public void StateStore_DeletesRemovedSource()
    {
        var storage = new FakeStorage();
        var store = new PluginStateStore(storage);
        store.SaveSource(Source("source-1"));
        store.SaveSource(Source("source-2"));

        store.DeleteSource("source-1");

        Assert.Equal("source-2", Assert.Single(new PluginStateStore(storage).LoadSources()).SourceId);
    }

    [Fact]
    public void StateStore_RoundTripsCaptureOutputSettings()
    {
        var storage = new FakeStorage();
        var store = new PluginStateStore(storage);
        Assert.Equal(new CaptureOutputSettings(), store.LoadOutputSettings());

        var output = new CaptureOutputSettings(CaptureOutputFormat.MP4, true, 2.5m);
        store.SaveSettings(PluginStateStore.DefaultSettings(), output);

        Assert.Equal(output, new PluginStateStore(storage).LoadOutputSettings());
    }

    [Theory]
    [InlineData(CaptureOutputFormat.JPEG)]
    [InlineData(CaptureOutputFormat.PNG)]
    [InlineData(CaptureOutputFormat.WEBP)]
    [InlineData(CaptureOutputFormat.TIFF)]
    public void CaptureImages_EmbedSourceTimeSoftwareAndGps(CaptureOutputFormat format)
    {
        using var workspace = new TestWorkspace();
        Assert.True(NativeOpenCv.EnsureLoaded());
        using var frame = new Mat(64, 96, MatType.CV_8UC3, Scalar.All(128));
        Cv2.Rectangle(frame, new Rect(12, 8, 28, 20), new Scalar(16, 90, 220), thickness: -1);
        var captured = new DateTimeOffset(2026, 4, 12, 14, 20, 2, TimeSpan.Zero);
        const string url = "https://user:password@example.test/live.m3u8?token=secret#preview";
        var path = Assert.IsType<string>(FrameWriter.TryWrite(frame, workspace.Root, captured, (-60.25, 5.5), format,
            sourceUrl: url));
        using var decoded = Cv2.ImRead(path);
        Assert.Equal(frame.Size(), decoded.Size());
        if (format != CaptureOutputFormat.JPEG)
        {
            Assert.Equal(0d, Cv2.Norm(frame, decoded, NormTypes.INF));
        }

        var metadata = ImageMetadataReader.ReadMetadata(path);
        var exif = Assert.Single(metadata.OfType<ExifIfd0Directory>());
        Assert.Equal("Source: https://example.test/live.m3u8", exif.GetString(ExifDirectoryBase.TagImageDescription));
        Assert.Equal(CaptureImageMetadata.Software, exif.GetString(ExifDirectoryBase.TagSoftware));
        Assert.Equal("2026:04:12 14:20:02", exif.GetString(ExifDirectoryBase.TagDateTime));

        var gps = Assert.Single(metadata.OfType<GpsDirectory>());
        Assert.True(gps.TryGetGeoLocation(out var location));
        Assert.Equal(-60.25, location.Latitude, 6);
        Assert.Equal(5.5, location.Longitude, 6);
    }

    [Theory]
    [InlineData(CaptureOutputFormat.AVI)]
    [InlineData(CaptureOutputFormat.MP4)]
    public void CaptureVideos_EmbedSourceTimeSoftwareAndGps(CaptureOutputFormat format)
    {
        using var workspace = new TestWorkspace();
        Assert.True(NativeOpenCv.EnsureLoaded());
        using var frame = new Mat(64, 96, MatType.CV_8UC3, Scalar.All(128));
        var captured = new DateTimeOffset(2026, 4, 12, 14, 20, 2, TimeSpan.Zero);
        using var clip = new VideoClipWriter(workspace.Root, captured, new CaptureOutputSettings(format), frame.Size(),
            10, sourceUrl: "https://user:password@example.test/live.m3u8?token=secret", coordinates: (-60.25, 5.5));
        clip.Write(frame);
        var path = clip.Complete();
        var tags = System.Text.Encoding.UTF8.GetString(File.ReadAllBytes(path));
        Assert.Contains(format == CaptureOutputFormat.AVI ? "INFO" : "mdta", tags, StringComparison.Ordinal);
        Assert.Contains(CaptureImageMetadata.Software, tags, StringComparison.Ordinal);
        Assert.Contains("https://example.test/live.m3u8", tags, StringComparison.Ordinal);
        Assert.Contains("2026-04-12T14:20:02", tags, StringComparison.Ordinal);
        Assert.Contains("-60.250000+005.500000/", tags, StringComparison.Ordinal);
        Assert.DoesNotContain("password", tags, StringComparison.Ordinal);
        Assert.DoesNotContain("secret", tags, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(CaptureOutputFormat.WEBP, ".webp")]
    [InlineData(CaptureOutputFormat.TIFF, ".tiff")]
    [InlineData(CaptureOutputFormat.PNG, ".png")]
    public void FrameWriter_WritesDecodableImages(CaptureOutputFormat format, string extension)
    {
        using var workspace = new TestWorkspace();
        Assert.True(NativeOpenCv.EnsureLoaded());
        using var frame = new Mat(32, 48, MatType.CV_8UC3, Scalar.All(100));
        var path = Assert.IsType<string>(FrameWriter.TryWrite(frame, workspace.Root, DateTimeOffset.Now, format: format));
        using var decoded = Cv2.ImRead(path);

        Assert.Equal(extension, Path.GetExtension(path));
        Assert.Equal(frame.Size(), decoded.Size());
    }

    [Theory]
    [InlineData(CaptureOutputFormat.AVI, ".avi")]
    [InlineData(CaptureOutputFormat.MP4, ".mp4")]
    public void VideoClipWriter_FinalizesDecodableClips(CaptureOutputFormat format, string extension)
    {
        using var workspace = new TestWorkspace();
        Assert.True(NativeOpenCv.EnsureLoaded());
        using var frame = new Mat(32, 48, MatType.CV_8UC3, Scalar.All(100));
        using var clip = new VideoClipWriter(workspace.Root, DateTimeOffset.Now, new CaptureOutputSettings(format),
            frame.Size(), 10);
        Assert.EndsWith(".tmp", clip.TemporaryPath);
        Assert.True(File.Exists(clip.TemporaryPath));
        clip.Write(frame);
        clip.Write(frame);
        var path = clip.Complete();
        Assert.False(File.Exists(clip.TemporaryPath));
        using var video = new VideoCapture(path);
        using var decoded = new Mat();

        Assert.Equal(extension, Path.GetExtension(path));
        Assert.True(video.Read(decoded));
        Assert.Equal(frame.Size(), decoded.Size());
        Assert.True(video.Read(decoded));
    }

    [Theory]
    [InlineData(CaptureOutputFormat.AVI, 47, 31)]
    [InlineData(CaptureOutputFormat.MP4, 46, 30)]
    public void VideoClipWriter_ProducesAPlayableClipWithoutAnExternalEncoder(CaptureOutputFormat format,
        int expectedWidth, int expectedHeight)
    {
        using var workspace = new TestWorkspace();
        Assert.True(NativeOpenCv.EnsureLoaded());
        using var frame = new Mat(31, 47, MatType.CV_8UC3, Scalar.All(70));
        using var clip = new VideoClipWriter(workspace.GetPath("Įrašai 日本"), DateTimeOffset.Now,
            new CaptureOutputSettings(format), frame.Size(), 10);
        clip.Write(frame);
        var path = clip.Complete();
        Assert.False(File.Exists(clip.TemporaryPath));
        // OpenCV's Windows reader can reject Unicode filenames. The writer must still create the requested file.
        var readbackPath = workspace.GetPath("readback" + Path.GetExtension(path));
        File.Copy(path, readbackPath);
        using var video = new VideoCapture(readbackPath);
        using var decoded = new Mat();
        Assert.True(video.Read(decoded));
        Assert.Equal(new Size(expectedWidth, expectedHeight), decoded.Size());
    }

    [Fact]
    public void CaptureDisk_DetectsInsufficientSpaceWithoutFillingTheDrive()
    {
        using var workspace = new TestWorkspace();
        Assert.True(CaptureDisk.IsFull(workspace.Root, requiredBytes: long.MaxValue));
    }

    [Fact]
    public void CaptureRetention_DeletesOldestCaptureAndPreservesUnrelatedFiles()
    {
        using var workspace = new TestWorkspace();
        var captured = DateTimeOffset.Now;
        var old = FrameWriter.CreateTargetPath(workspace.Root, captured.AddDays(-1), ".jpg");
        var current = FrameWriter.CreateTargetPath(workspace.Root, captured, ".mp4");
        var unrelated = Path.Combine(Path.GetDirectoryName(old)!, "family.jpg");
        File.WriteAllBytes(old, new byte[8]);
        File.WriteAllBytes(unrelated, new byte[8]);
        var removed = new List<string>();
        var retention = new CaptureRetention(workspace.Root, 10, removed.Add);
        retention.Initialize();

        File.WriteAllBytes(current, new byte[8]);
        Assert.True(retention.Register(current));

        Assert.Equal(old, Assert.Single(removed));
        Assert.False(File.Exists(old));
        Assert.True(File.Exists(unrelated));
    }

    [Fact]
    public async Task AddSourceAsync_PersistsAndReportsWithoutACaptureLoopWhenInactive()
    {
        using var workspace = new TestWorkspace();
        var storage = new FakeStorage();
        var host = new FakeHost { IsCatalogOpen = true };
        var plugin = new MotionDetectorPlugin();
        plugin.InitializeStorage(storage);
        plugin.InitializeSourceFactoryHost(host);

        var destination = workspace.Root;

        var added = await plugin.AddSourceAsync(new SourceDraft(
            CaptureSourceKinds.JpegUrl, "http://camera.local/frame.jpg", destination, string.Empty, string.Empty),
            "selected", CancellationToken.None);

        Assert.Equal(CaptureSourceKinds.JpegUrl, added.KindId);
        Assert.Equal("Motion", added.CatalogFolder);
        Assert.Equal(CaptureSourceKinds.JpegUrl, added.Label);
        Assert.Equal(added, Assert.Single(plugin.GetSources()));
        Assert.Equal(added, Assert.Single(new PluginStateStore(storage).LoadSources()));
        Assert.Equal("selected", new PluginStateStore(storage).GetSourceParent(added.SourceId));
        Assert.Contains(host.Messages, message => message.Contains(MotionDetectorKeys.SourceAdded, StringComparison.Ordinal));
    }

    [Fact]
    public async Task CatalogLifecycle_UsesTheCurrentCatalogAndResumesOnlyItsSources()
    {
        using var workspace = new TestWorkspace();
        Assert.True(NativeOpenCv.EnsureLoaded());
        using var frame = new Mat(72, 96, MatType.CV_8UC3);
        using var clip = new VideoClipWriter(workspace.Root, DateTimeOffset.UtcNow,
            new CaptureOutputSettings(CaptureOutputFormat.AVI), frame.Size(), 10);
        for (var index = 0; index < 30; index++)
        {
            frame.SetTo(Scalar.All(index % 2 == 0 ? 20 : 230));
            clip.Write(frame);
        }

        var source = Source("catalog-a-source") with
        {
            KindId = CaptureSourceKinds.File,
            Location = clip.Complete(),
            DestinationFolder = workspace.GetPath("captures-a")
        };
        var catalogA = new FakeStorage();
        var catalogB = new FakeStorage();
        var storage = new CatalogStorage { Current = catalogA };
        var store = new PluginStateStore(catalogA);
        var detector = new SourceDetectorSettings(DetectorCatalog.FrameDifference,
            new Dictionary<string, double> { ["threshold"] = 40 });
        var output = new CaptureOutputSettings(RetentionGigabytes: 2m);
        store.SaveSettings(detector, output);
        store.SaveSource(source);
        var host = new FakeHost { IsCatalogOpen = true };
        var plugin = new MotionDetectorPlugin();
        plugin.InitializeStorage(storage);
        plugin.InitializeSourceFactoryHost(host);

        try
        {
            await plugin.ActivateAsync();
            var firstImport = await host.FinalizedFrame.Task.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.Equal(source.SourceId, firstImport.Properties[ICaptureCatalogPlacement.SourceIdProperty]);

            host.IsCatalogOpen = false;
            storage.Current = null;
            plugin.OnCatalogLifecycle(CatalogLifecycle.Closed, null);
            Assert.Empty(plugin.GetSources());

            var catalogBImport = host.NextFinalizedFrame();
            storage.Current = catalogB;
            host.IsCatalogOpen = true;
            plugin.OnCatalogLifecycle(CatalogLifecycle.Opened, "catalog-b");
            Assert.Empty(plugin.GetSources());
            Assert.Equal(new CaptureOutputSettings(), plugin.GetOutputSettings());
            Assert.Equal(PluginStateStore.DefaultSettings().Parameters, plugin.GetDetectorSettings().Parameters);
            var noImportWindow = Task.Delay(1500);
            Assert.Same(noImportWindow, await Task.WhenAny(catalogBImport, noImportWindow));

            host.IsCatalogOpen = false;
            storage.Current = null;
            plugin.OnCatalogLifecycle(CatalogLifecycle.Closed, null);

            var resumedImport = host.NextFinalizedFrame();
            storage.Current = catalogA;
            host.IsCatalogOpen = true;
            plugin.OnCatalogLifecycle(CatalogLifecycle.Opened, "catalog-a");
            Assert.Equal(source, Assert.Single(plugin.GetSources()));
            Assert.Equal(output, plugin.GetOutputSettings());
            Assert.Equal(40, plugin.GetDetectorSettings().Parameters["threshold"]);
            var resumed = await resumedImport.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.Equal(source.SourceId, resumed.Properties[ICaptureCatalogPlacement.SourceIdProperty]);
        }
        finally
        {
            await plugin.DeactivateAsync();
        }
    }

    [Fact]
    public async Task FrameWriter_ProducesADecodableJpegAndQueuesItForTheNamedFolder()
    {
        using var workspace = new TestWorkspace();
        var host = new FakeHost();
        var source = Source("source-1") with
        {
            CatalogFolder = "Front door",
            DestinationFolder = workspace.Root
        };
        var coordinates = (Latitude: 60.37364, Longitude: 5.339726);
        using var watcher = new DestinationWatcher(source, host, _ => { }, "selected", coordinates);

        Assert.True(NativeOpenCv.EnsureLoaded());
        using var image = new Mat(32, 48, MatType.CV_8UC3, new Scalar(25, 50, 100));
        var path = Assert.IsType<string>(FrameWriter.TryWrite(image, workspace.Root, DateTimeOffset.Now, coordinates));
        watcher.Enqueue(path);
        using var decoded = Cv2.ImRead(path);
        Assert.Equal(image.Size(), decoded.Size());
        var bytes = await System.IO.File.ReadAllBytesAsync(path);
        Assert.Contains(CaptureImageMetadata.Software, System.Text.Encoding.ASCII.GetString(bytes), StringComparison.Ordinal);
        Assert.False(System.IO.File.Exists(path + ".tmp"));

        var frame = await host.ImportedFrame.Task.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Equal("Front door", frame.Folder);
        Assert.Equal(System.IO.Path.GetFileName(path), frame.Name);
        Assert.Equal("selected", frame.Properties[ICaptureCatalogPlacement.ParentIdProperty]);
        Assert.Equal(source.Location, frame.Properties["Source"]);
        Assert.Equal("60.37364", frame.Properties["GPSLatitude"]);
        Assert.Equal("5.339726", frame.Properties["GPSLongitude"]);
    }

    [Fact]
    public async Task Probe_RequiresAnOpenCatalogAndAQualifiedDestination()
    {
        using var workspace = new TestWorkspace();
        var plugin = new MotionDetectorPlugin();
        plugin.InitializeStorage(new FakeStorage());
        plugin.InitializeSourceFactoryHost(new FakeHost { IsCatalogOpen = false });

        var configuration = Source("source-1");

        var unavailable = await plugin.ProbeAsync(configuration);
        Assert.False(unavailable.IsAvailable);
        Assert.False(string.IsNullOrWhiteSpace(unavailable.Message));

        plugin.InitializeSourceFactoryHost(new FakeHost { IsCatalogOpen = true });
        var withoutDestination = await plugin.ProbeAsync(configuration with { DestinationFolder = "relative" });
        Assert.False(withoutDestination.IsAvailable);

        var destination = workspace.Root;

        var valid = await plugin.ProbeAsync(configuration with { DestinationFolder = destination });
        Assert.True(valid.IsAvailable);
    }

    [Fact]
    public void UniversalRuntime_UsesCurrentPlatformAndRejectsOtherArchitectures()
    {
        using var workspace = new TestWorkspace();
        var foreign = Path.Combine(workspace.Root, "runtimes", "unsupported-architecture", "native");
        System.IO.Directory.CreateDirectory(foreign);
        File.WriteAllBytes(Path.Combine(foreign, NativeOpenCv.LibraryFileName), []);

        Assert.Null(NativeOpenCv.ResolveNativeDirectory(workspace.Root));

        var current = Path.Combine(workspace.Root, "runtimes", NativeOpenCv.RuntimeIdentifier, "native");
        System.IO.Directory.CreateDirectory(current);
        File.WriteAllBytes(Path.Combine(current, NativeOpenCv.LibraryFileName), []);

        Assert.Equal(current, NativeOpenCv.ResolveNativeDirectory(workspace.Root));
    }

    [Fact]
    public void BundledOpenCvRuntime_LoadsOnTheCurrentPlatform()
    {
        Assert.True(NativeOpenCv.EnsureLoaded(),
            $"the {NativeOpenCv.LibraryFileName} bundled for {RuntimeInformation.RuntimeIdentifier} did not load");

        using var frame = new Mat(2, 2, MatType.CV_8UC1);
        Assert.Equal(2, frame.Rows);
    }

    public static IEnumerable<object[]> DetectorIds => DetectorCatalog.Specs.Select(spec => new object[] { spec.Id });

    public static IEnumerable<object[]> MainCaptureChoices =>
        from detector in DetectorCatalog.Specs
        from source in new MotionDetectorPlugin().GetSourceKinds()
        from includeRegions in new[] { false, true }
        select new object[] { detector.Id, source.Id, includeRegions };

    [Theory]
    [MemberData(nameof(MainCaptureChoices))]
    public void CaptureChoices_DecodeProcessAndWriteEveryOutputFormat(string detectorId, string sourceKind, bool includeRegions)
    {
        Assert.True(NativeOpenCv.EnsureLoaded());
        using var workspace = new TestWorkspace();
        var location = sourceKind switch
        {
            CaptureSourceKinds.File => CopySnapshotFixture(workspace.Root),
            CaptureSourceKinds.Url => "skycd-demo://mjpeg",
            CaptureSourceKinds.Device => "flashcap:test-camera",
            _ => throw new ArgumentOutOfRangeException(nameof(sourceKind), sourceKind, null)
        };
        var source = new SourceConfiguration("matrix", sourceKind, location, workspace.Root, "Matrix", "Matrix");
        var storage = new PluginStateStore(new FakeStorage());
        storage.SaveSource(source);
        var restored = Assert.Single(storage.LoadSources());
        Assert.Equal(sourceKind, restored.KindId);
        Assert.Equal(location, restored.Location);
        using var frame = ReadFixtureFrame(restored);
        using var gray = new Mat();
        using var detector = Assert.IsAssignableFrom<IMotionDetector>(DetectorCatalog.Create(detectorId, null));
        var detectorSettings = new SourceDetectorSettings(detectorId, DetectorCatalog.Normalize(detectorId, null));

        Cv2.CvtColor(frame, gray, ColorConversionCodes.BGR2GRAY);
        detector.Process(frame, gray);
        Cv2.Rectangle(frame, new Rect(0, 0, frame.Width / 2, frame.Height / 2), Scalar.All(255), -1);
        Cv2.CvtColor(frame, gray, ColorConversionCodes.BGR2GRAY);
        var detected = detector.Process(frame, gray);
        Assert.InRange(detected.Score, 0, 1);
        if (includeRegions)
        {
            DetectorOverlay.DrawRegions(frame, detected);
        }

        foreach (var format in Enum.GetValues<CaptureOutputFormat>())
        {
            var output = new CaptureOutputSettings(format, includeRegions);
            storage.SaveSettings(detectorSettings, output);
            Assert.Equal(detectorId, storage.LoadSettings().DetectorId);
            Assert.Equal(output, storage.LoadOutputSettings());
            VerifyCaptureOutput(frame, restored.DestinationFolder, storage.LoadOutputSettings());
        }
    }

    [Theory]
    [MemberData(nameof(FileAndStreamOutputs))]
    public async Task CaptureRunner_FinalizesAndImportsEveryFormatFromFileAndStream(string kind, CaptureOutputFormat format)
    {
        using var workspace = new TestWorkspace();
        var location = "skycd-demo://mjpeg";
        if (kind == CaptureSourceKinds.File)
        {
            using var fixture = typeof(StreamExamples).Assembly.GetManifestResourceStream(
                "SkyCD.MotionDetector.StreamExamples.stream.mjpg");
            Assert.NotNull(fixture);
            location = Path.Combine(workspace.Root, "fixture.mjpg");
            using var file = File.Create(location);
            await fixture.CopyToAsync(file);
        }

        var source = new SourceConfiguration("runner", kind, location, workspace.Root, "Motion", "Motion");
        var host = new FakeHost { IsCatalogOpen = true };
        var output = new CaptureOutputSettings(format);
        using var runner = new CaptureSourceRunner(source, PluginStateStore.DefaultSettings, host, _ => { },
            coordinates: (0, 0), output: output);
        runner.Start();
        try
        {
            var pending = await host.ImportedFrame.Task.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.EndsWith(".tmp", pending.Name, StringComparison.Ordinal);
            var final = await host.FinalizedFrame.Task.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.Equal(Path.ChangeExtension(pending.Name, output.Extension), final.Name);
            Assert.Equal(source.CatalogFolder, final.Folder);
            Assert.True(File.Exists(final.Properties["FullName"]));
            Assert.False(File.Exists(pending.Properties["FullName"]));
        }
        finally
        {
            await runner.StopAsync();
        }
    }

    public static IEnumerable<object[]> FileAndStreamOutputs =>
        from kind in new[] { CaptureSourceKinds.File, CaptureSourceKinds.Url }
        from format in Enum.GetValues<CaptureOutputFormat>()
        select new object[] { kind, format };

    [Theory]
    [InlineData(CaptureSourceKinds.Url, "jpeg")]
    [InlineData(CaptureSourceKinds.Url, "mjpeg")]
    [InlineData(CaptureSourceKinds.Url, "mms")]
    [InlineData(CaptureSourceKinds.JpegUrl, "jpeg")]
    [InlineData(CaptureSourceKinds.MjpegUrl, "mjpeg")]
    [InlineData(CaptureSourceKinds.MmsStream, "mms")]
    public void UrlInput_DecodesBuiltInAndLegacyStreamKinds(string kind, string transport)
    {
        var source = Source("transport") with { KindId = kind, Location = $"skycd-demo://{transport}" };
        using var frame = ReadFixtureFrame(source);
        Assert.False(frame.Empty());
        Assert.Equal(MatType.CV_8UC3, frame.Type());
    }

    [Theory]
    [InlineData("jpeg")]
    [InlineData("mjpeg")]
    [InlineData("mms")]
    public void BundledUrlDecoder_ReadsLoopbackMedia(string transport)
    {
        Assert.True(NativeOpenCv.EnsureLoaded());
        var location = StreamExamples.Resolve(new Uri($"skycd-demo://{transport}")).AbsoluteUri;
        using var capture = UrlVideoCapture.TryOpen(location, CancellationToken.None);
        Assert.NotNull(capture);
        using var frame = new Mat();
        Assert.True(capture.Read(frame, CancellationToken.None));
        Assert.Equal(MatType.CV_8UC3, frame.Type());
    }

    private static string CopySnapshotFixture(string directory)
    {
        using var fixture = typeof(StreamExamples).Assembly.GetManifestResourceStream(
            "SkyCD.MotionDetector.StreamExamples.snapshot.jpg");
        Assert.NotNull(fixture);
        var path = Path.Combine(directory, "fixture.jpg");
        using var file = File.Create(path);
        fixture.CopyTo(file);
        return path;
    }

    private static Mat ReadFixtureFrame(SourceConfiguration source)
    {
        if (source.KindId == CaptureSourceKinds.Device)
        {
            // Exercise the BGR frame contract at the webcam boundary without requiring a physical device.
            Assert.True(DeviceEnumerator.IsWebcamId(source.Location));
            return new Mat(96, 128, MatType.CV_8UC3, Scalar.All(24));
        }

        var success = CaptureConnection.TryOpen(source, out var connection, out var error);
        using var opened = connection;
        Assert.True(success, error);
        Assert.NotNull(opened);
        var frame = new Mat();
        if (!opened.Read(frame, CancellationToken.None) || frame.Empty())
        {
            frame.Dispose();
            throw new InvalidDataException($"Fixture '{source.Location}' did not return a frame.");
        }
        return frame;
    }

    private static void VerifyCaptureOutput(Mat frame, string directory, CaptureOutputSettings output)
    {
        var captured = DateTimeOffset.Now;
        using var decoded = new Mat();
        if (output.IsVideo)
        {
            using var clip = new VideoClipWriter(directory, captured, output, frame.Size(), 10);
            clip.Write(frame);
            clip.Write(frame);
            var path = clip.Complete();
            Assert.Equal(output.Extension, Path.GetExtension(path));
            using var video = new VideoCapture(path);
            Assert.True(video.Read(decoded));
            Assert.True(video.Read(decoded));
        }
        else
        {
            var path = Assert.IsType<string>(FrameWriter.TryWrite(frame, directory, captured, format: output.Format));
            Assert.Equal(output.Extension, Path.GetExtension(path));
            using var image = Cv2.ImRead(path);
            Assert.False(image.Empty());
            image.CopyTo(decoded);
        }

        Assert.Equal(frame.Size(), decoded.Size());
    }

    [Theory]
    [MemberData(nameof(DetectorIds))]
    public void DetectorCatalog_ProcessesStaticAndMovingFramesAcrossResolutionChanges(string id)
    {
        Assert.True(NativeOpenCv.EnsureLoaded());
        using var detector = Assert.IsAssignableFrom<IMotionDetector>(DetectorCatalog.Create(id, null));

        VerifyDetectorFrameSequence(detector, new Size(120, 80));
        VerifyDetectorFrameSequence(detector, new Size(480, 240));
    }

    private static void VerifyDetectorFrameSequence(IMotionDetector detector, Size size)
    {
        using var color = new Mat(size, MatType.CV_8UC3);
        using var gray = new Mat();
        var needsBackgroundWarmup = detector.Id is DetectorCatalog.Mog2 or DetectorCatalog.Knn;
        var detectsObjects = detector.Id is DetectorCatalog.ObjectTracking or DetectorCatalog.PersonVehicle;
        var warmupFrames = needsBackgroundWarmup ? 40 : 2;

        DetectionOutcome ProcessFrame(int? position)
        {
            color.SetTo(Scalar.All(0));
            if (position is int x)
            {
                Cv2.Rectangle(color, new Rect(x, 16, size.Width / 4, size.Height / 3), Scalar.All(240), -1);
            }
            Cv2.CvtColor(color, gray, ColorConversionCodes.BGR2GRAY);
            var outcome = detector.Process(color, gray);
            Assert.InRange(outcome.Score, 0, 1);
            Assert.All(outcome.Regions, region =>
            {
                Assert.InRange(region.X, 0, size.Width - 1);
                Assert.InRange(region.Y, 0, size.Height - 1);
                Assert.InRange(region.Width, 1, size.Width - region.X);
                Assert.InRange(region.Height, 1, size.Height - region.Y);
            });
            DetectorOverlay.DrawRegions(color, outcome);
            return outcome;
        }

        for (var index = 1; index < warmupFrames; index++)
        {
            ProcessFrame(null);
        }
        Assert.False(ProcessFrame(null).MotionDetected);

        var motion = new[] { ProcessFrame(12), ProcessFrame(24), ProcessFrame(36), ProcessFrame(null) };
        if (detectsObjects)
        {
            // The synthetic rectangle has no semantic class. This still runs the real model and postprocessing.
            Assert.All(motion, outcome => Assert.False(outcome.MotionDetected));
        }
        else
        {
            Assert.Contains(motion, outcome => outcome.MotionDetected && outcome.Regions.Count > 0);
        }
    }

    [Fact]
    public void RegionTracker_AccumulatesSmallDisplacementsForTheSameClass()
    {
        var tracker = new RegionMotionTracker(5);
        var frame = new Size(120, 80);
        Assert.False(tracker.Update([(new Rect(10, 20, 24, 24), 2)], frame).MotionDetected);
        Assert.False(tracker.Update([(new Rect(13, 20, 24, 24), 2)], frame).MotionDetected);
        var moved = new Rect(16, 20, 24, 24);

        Assert.Equal(moved, Assert.Single(tracker.Update([(moved, 2)], frame).Regions));
    }

    [Fact]
    public async Task OptionsSave_PersistsTheSelectedDetectorAndItsDraftParameters()
    {
        var storage = new FakeStorage();
        var plugin = new MotionDetectorPlugin();
        plugin.InitializeStorage(storage);
        plugin.InitializeSourceFactoryHost(new FakeHost { IsCatalogOpen = true });
        var model = new MotionDetectorOptionsViewModel(plugin);
        var selected = model.Detectors.Single(choice => choice.Id == DetectorCatalog.BlobTracking);
        model.SelectedDetector = selected;
        model.Parameters.Single(parameter => parameter.Key == "movementPixels").Value = 12;
        model.SelectedDetector = model.Detectors.Single(choice => choice.Id == DetectorCatalog.Silhouette);
        model.SelectedDetector = selected;

        Assert.NotEqual(DetectorCatalog.BlobTracking, new PluginStateStore(storage).LoadSettings().DetectorId);
        var result = await model.SaveAsync(new PluginConfigurationRequest { ConfigurationId = "motion-detector" },
            CancellationToken.None);

        Assert.True(result.Success);
        var saved = new PluginStateStore(storage).LoadSettings();
        Assert.Equal(DetectorCatalog.BlobTracking, saved.DetectorId);
        Assert.Equal(12, saved.Parameters["movementPixels"]);
    }

    [Fact]
    public void DeviceLocation_PreservesLegacyIndexesAndRecognizesFlashCapIds()
    {
        Assert.True(CaptureConnection.TryParseDeviceLocation("1", out var index, out var backend));
        Assert.Equal(1, index);
        Assert.Equal(OperatingSystem.IsWindows() ? VideoCaptureAPIs.DSHOW : VideoCaptureAPIs.ANY, backend);

        Assert.False(DeviceEnumerator.IsWebcamId("1"));
        Assert.True(DeviceEnumerator.IsWebcamId("flashcap:AVFoundation:camera"));
        Assert.False(CaptureConnection.TryParseDeviceLocation("flashcap:V4L2:/dev/video0", out _, out _));
    }

    [Fact]
    public void WindowsCameraId_CombinesBackendsButKeepsSeparateDeviceInstances()
    {
        var mediaFoundation = DeviceEnumerator.GetWindowsDeviceId(
            @"\\?\usb#vid_046d&pid_085c&mi_00#camera-a#{e5323777-f976-4f5b-9b55-b94699c46e44}\global");
        var directShow = DeviceEnumerator.GetWindowsDeviceId(
            @"\\?\USB#VID_046D&PID_085C&MI_00#CAMERA-A#{65e8773d-8f56-11d0-a3b9-00a0c9223196}\global");
        var secondCamera = DeviceEnumerator.GetWindowsDeviceId(
            @"\\?\usb#vid_046d&pid_085c&mi_00#camera-b#{65e8773d-8f56-11d0-a3b9-00a0c9223196}\global");

        Assert.NotNull(mediaFoundation);
        Assert.Equal(mediaFoundation, directShow);
        Assert.NotEqual(mediaFoundation, secondCamera);
    }

    private static SourceConfiguration Source(string id) =>
        new(id, CaptureSourceKinds.JpegUrl, "http://camera.local/frame.jpg", @"D:\captures", "Motion", id);

    private sealed class FakeHost : ISourceFactoryHostApi
    {
        public bool IsCatalogOpen { get; set; }

        public List<string> Messages { get; } = [];
        public TaskCompletionSource<SourceFile> ImportedFrame { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource<SourceFile> FinalizedFrame { get; private set; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task<SourceFile> NextFinalizedFrame()
        {
            FinalizedFrame = new(TaskCreationOptions.RunContinuationsAsynchronously);
            return FinalizedFrame.Task;
        }

        public Task ImportSourceFilesAsync(IReadOnlyList<SourceFile> files,
            CancellationToken cancellationToken = default)
        {
            if (files.Count > 0)
            {
                ImportedFrame.TrySetResult(files[0]);
                foreach (var file in files.Where(file => Path.GetExtension(file.Name) != ".tmp"))
                {
                    FinalizedFrame.TrySetResult(file);
                }
            }

            return Task.CompletedTask;
        }

        public Task NotifyAsync(string message, CancellationToken cancellationToken = default)
        {
            Messages.Add(message);
            return Task.CompletedTask;
        }
    }

    private sealed class CatalogStorage : IPluginDataStorage
    {
        public IPluginDataStorage? Current { get; set; }

        private IPluginDataStorage Storage => Current ?? throw new InvalidOperationException("No catalog is open.");

        public IPluginCollection OpenCollection(string name) => Storage.OpenCollection(name);

        public IPluginTemporaryCollection CreateTemporaryCollection(string name) =>
            Storage.CreateTemporaryCollection(name);
    }

    private sealed class FakeStorage : IPluginDataStorage
    {
        private readonly Dictionary<string, FakeCollection> collections = new(StringComparer.Ordinal);

        public IPluginCollection OpenCollection(string name)
        {
            if (!collections.TryGetValue(name, out var collection))
            {
                collection = new FakeCollection(name);
                collections[name] = collection;
            }

            return collection;
        }

        public IPluginTemporaryCollection CreateTemporaryCollection(string name) => new FakeCollection(name);

        private sealed class FakeCollection(string name) : IPluginTemporaryCollection
        {
            private readonly Dictionary<string, PluginDocumentRecord> records = new(StringComparer.Ordinal);

            public string Name { get; } = name;

            public PluginDocumentRecord? Get(string id) =>
                records.TryGetValue(id, out var record) ? record : null;

            public IReadOnlyList<PluginDocumentRecord> GetAll() => records.Values.ToArray();

            public void Upsert(string id, IReadOnlyDictionary<string, object?> fields) =>
                records[id] = new PluginDocumentRecord(id, fields);

            public void Delete(string id) => records.Remove(id);

            public void Dispose() => records.Clear();
        }
    }
}
