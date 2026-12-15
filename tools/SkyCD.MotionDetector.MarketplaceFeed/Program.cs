using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;

if (args.Length != 3)
{
    Console.Error.WriteLine("Usage: MarketplaceFeed <releases.json> <output-directory> <site-url>");
    return 2;
}

const string Package = "SkyCD.Plugin.Feature.MotionDetector";
const string Project = "https://github.com/SkyCD/" + Package;
var platforms = new Dictionary<int, string>
{
    [1] = "win-x64",
    [3] = "linux-x64",
    [6] = "osx-arm64",
};

using var releases = JsonDocument.Parse(File.ReadAllText(args[0]));
var output = args[1];
var baseUrl = args[2].TrimEnd('/');
var packages = new SortedDictionary<Version, (string[] Platforms, string Url, string MinHostVersion)>();
foreach (var page in releases.RootElement.EnumerateArray())
{
    foreach (var release in page.EnumerateArray())
    {
        var tag = release.GetProperty("tag_name").GetString() ?? "";
        if (!Regex.IsMatch(tag, @"^v3\.[0-9]+\.[0-9]+$") ||
            release.GetProperty("draft").GetBoolean() || release.GetProperty("prerelease").GetBoolean())
            continue;

        var version = Version.Parse(tag[1..]);
        var assets = release.GetProperty("assets").EnumerateArray().ToDictionary(
            item => item.GetProperty("name").GetString()!,
            item => item.GetProperty("browser_download_url").GetString()!,
            StringComparer.Ordinal);
        if (assets.TryGetValue($"{Package}.{version}.nupkg", out var universalUrl))
        {
            var minHostVersion = version >= new Version(3, 0, 8) ? "3.0.3" : "3.0.1";
            packages[version] = (platforms.Values.ToArray(), universalUrl, minHostVersion);
            continue;
        }

        var expected = platforms.Select(platform =>
            (Version: new Version(version.Major, version.Minor, version.Build, platform.Key), Platform: platform.Value)).ToArray();
        if (expected.Any(entry => !assets.ContainsKey($"{Package}.{entry.Version}.nupkg")))
            continue;

        foreach (var entry in expected)
            packages[entry.Version] = ([entry.Platform], assets[$"{Package}.{entry.Version}.nupkg"], "3.0.0");
    }
}

var versions = packages.TakeLast(96).ToArray();
var entries = versions.Select(entry => new
{
    catalogEntry = new { id = Package, version = entry.Key.ToString(), listed = true },
    packageContent = entry.Value.Url,
}).ToArray();
WriteJson(Path.Combine(output, "registration", Package.ToLowerInvariant(), "index.json"), new
{
    count = entries.Length == 0 ? 0 : 1,
    items = entries.Length == 0 ? [] : new[] { new { count = entries.Length, items = entries } },
});
WriteJson(Path.Combine(output, "index.json"), new
{
    version = "3.0.0",
    resources = new[] { new Dictionary<string, string>
    {
        ["@id"] = $"{baseUrl}/registration/",
        ["@type"] = "RegistrationsBaseUrl/3.6.0",
    } },
});
File.Copy(Path.Combine("src", Package, "Assets", "icon.ico"), Path.Combine(output, "icon.ico"), overwrite: true);
WriteJson(Path.Combine(output, "plugins.json"), new
{
    schemaVersion = 1,
    publisher = "SkyCD",
    projectUrl = Project,
    feed = $"{baseUrl}/index.json",
    packages = new[]
    {
        new
        {
            id = Package,
            displayName = "Motion Detector",
            summary = "Captures images and video when motion is detected in cameras, files, or network streams.",
            license = "MIT",
            projectUrl = Project,
            icon = "./icon.ico",
            releases = versions.Reverse().Select(entry => new
            {
                version = entry.Key.ToString(),
                minHostVersion = entry.Value.MinHostVersion,
                platforms = entry.Value.Platforms,
            }),
        },
    },
});
return 0;

static void WriteJson<T>(string path, T value)
{
    Directory.CreateDirectory(Path.GetDirectoryName(path)!);
    File.WriteAllText(path, JsonSerializer.Serialize(value, new JsonSerializerOptions { WriteIndented = true }) + "\n");
}
