using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.IO.Compression;
using System.Xml.Linq;

internal static class PackageMerger
{
    private const string Root = "lib/net10.0/";

    public static void Merge(string inputDirectory, string outputPath)
    {
        var runtimes = new[] { "win-x64", "linux-x64", "osx-arm64" };
        using var output = ZipFile.Open(outputPath, ZipArchiveMode.Create);
        var written = new HashSet<string>(StringComparer.Ordinal);
        (string Id, string Version)? identity = null;
        XDocument? contentTypes = null;
        foreach (var runtime in runtimes)
        {
            var packages = Directory.GetFiles(Path.Combine(inputDirectory, "motion-detector-" + runtime), "*.nupkg");
            if (packages.Length != 1)
                throw new InvalidDataException($"Expected one package for {runtime}.");
            using var input = ZipFile.OpenRead(packages[0]);
            var manifests = input.Entries.Where(entry => entry.FullName.EndsWith(".nuspec", StringComparison.Ordinal)).ToArray();
            if (manifests.Length != 1)
                throw new InvalidDataException($"Expected one package manifest for {runtime}.");
            using (var manifestStream = manifests[0].Open())
            {
                var manifest = XDocument.Load(manifestStream);
                var metadata = manifest.Root?.Elements().SingleOrDefault(element => element.Name.LocalName == "metadata");
                var id = metadata?.Elements().SingleOrDefault(element => element.Name.LocalName == "id")?.Value;
                var version = metadata?.Elements().SingleOrDefault(element => element.Name.LocalName == "version")?.Value;
                if (string.IsNullOrEmpty(id) || string.IsNullOrEmpty(version)
                    || Path.GetFileName(outputPath) != $"{id}.{version}.nupkg"
                    || (identity is not null && identity.Value != (id, version)))
                    throw new InvalidDataException($"Package identity does not match the universal output for {runtime}.");
                identity = (id, version);
            }
            foreach (var entry in input.Entries.Where(entry => entry.Name.Length != 0))
            {
                if (entry.FullName == "[Content_Types].xml")
                {
                    using var stream = entry.Open();
                    var document = XDocument.Load(stream);
                    if (contentTypes is null)
                        contentTypes = document;
                    else
                        foreach (var element in document.Root!.Elements().Where(element => element.Name.LocalName == "Default"))
                            if (!contentTypes.Root!.Elements().Any(existing => existing.Attribute("Extension")?.Value == element.Attribute("Extension")?.Value))
                                contentTypes.Root.Add(new XElement(element));
                    continue;
                }
                var relative = entry.FullName.StartsWith(Root, StringComparison.Ordinal) ? entry.FullName[Root.Length..] : "";
                var native = relative.StartsWith("mp4-codecs/", StringComparison.Ordinal)
                    || relative is "OpenCvSharpExtern.dll" or "libOpenCvSharpExtern.so" or "libOpenCvSharpExtern.dylib"
                    || relative.StartsWith("opencv_videoio_ffmpeg", StringComparison.Ordinal);
                var name = native ? Root + $"runtimes/{runtime}/native/" + relative : entry.FullName;
                // Managed IL and NuGet metadata are shared; platform-native files are isolated by RID.
                if (!written.Add(name))
                    continue;
                var target = output.CreateEntry(name, CompressionLevel.SmallestSize);
                using var source = entry.Open();
                using var destination = target.Open();
                source.CopyTo(destination);
            }
        }
        if (contentTypes is not null)
        {
            using var stream = output.CreateEntry("[Content_Types].xml").Open();
            contentTypes.Save(stream);
        }
    }
}
