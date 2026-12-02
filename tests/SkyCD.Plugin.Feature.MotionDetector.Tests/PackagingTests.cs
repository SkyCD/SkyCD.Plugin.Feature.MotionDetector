using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Xml.Linq;
using SkyCD.TestSupport;
using Xunit;

namespace SkyCD.Plugin.Feature.MotionDetector.Tests;

public sealed class PackagingTests
{
    [Fact]
    public void Merger_SharedManagedFilesAndIsolatedNativeRuntimes()
    {
        using var workspace = new TestWorkspace();
        CreateInputs(workspace.Root);
        var output = Path.Combine(workspace.Root, "MotionDetector.3.0.2.nupkg");

        PackageMerger.Merge(workspace.Root, output);

        using var zip = ZipFile.OpenRead(output);
        Assert.NotNull(zip.GetEntry("lib/net10.0/managed.dll"));
        foreach (var runtime in new[] { "win-x64", "linux-x64", "osx-arm64" })
            Assert.NotNull(zip.GetEntry($"lib/net10.0/runtimes/{runtime}/native/mp4-codecs/codec"));
        Assert.Null(zip.GetEntry("lib/net10.0/mp4-codecs/codec"));
        using var contentTypes = zip.GetEntry("[Content_Types].xml")!.Open();
        Assert.Equal(3, XDocument.Load(contentTypes).Root!.Elements().Count());
        Assert.Equal(6, zip.Entries.Count);
    }

    [Theory]
    [InlineData("OtherPlugin", "3.0.2", "MotionDetector.3.0.2.nupkg")]
    [InlineData("MotionDetector", "3.0.3", "MotionDetector.3.0.2.nupkg")]
    [InlineData("MotionDetector", "3.0.2", "MotionDetector.3.0.3.nupkg")]
    public void Merger_RejectsMismatchedIdentity(string id, string version, string outputName)
    {
        using var workspace = new TestWorkspace();
        CreateInputs(workspace.Root, id, version);

        Assert.Throws<InvalidDataException>(() => PackageMerger.Merge(workspace.Root, Path.Combine(workspace.Root, outputName)));
    }

    private static void CreateInputs(string root, string finalId = "MotionDetector", string finalVersion = "3.0.2")
    {
        foreach (var runtime in new[] { "win-x64", "linux-x64", "osx-arm64" })
        {
            var folder = Path.Combine(root, "motion-detector-" + runtime);
            System.IO.Directory.CreateDirectory(folder);
            using var zip = ZipFile.Open(Path.Combine(folder, "input.nupkg"), ZipArchiveMode.Create);
            var id = runtime == "osx-arm64" ? finalId : "MotionDetector";
            var version = runtime == "osx-arm64" ? finalVersion : "3.0.2";
            Write(zip, "[Content_Types].xml", $"<Types><Default Extension=\"{runtime}\" ContentType=\"application/octet-stream\"/></Types>");
            Write(zip, "plugin.nuspec", $"<package><metadata><id>{id}</id><version>{version}</version></metadata></package>");
            Write(zip, "lib/net10.0/managed.dll", "shared");
            Write(zip, "lib/net10.0/mp4-codecs/codec", runtime);
        }
    }

    private static void Write(ZipArchive zip, string name, string content)
    {
        using var writer = new StreamWriter(zip.CreateEntry(name).Open());
        writer.Write(content);
    }
}
