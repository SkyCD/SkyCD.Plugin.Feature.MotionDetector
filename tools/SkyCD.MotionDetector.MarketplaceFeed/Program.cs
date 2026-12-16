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
const string VersionPattern = @"3\.[0-9]+\.[0-9]+(?:-alpha\.[0-9]+)?";
var releaseTag = new Regex(@"^v" + VersionPattern + "$");
var universalAsset = new Regex($@"^{Regex.Escape(Package)}\.(?<version>{VersionPattern})\.nupkg$");
var packages = new SortedDictionary<string, (string[] Platforms, string Url, string MinHostVersion)>(new FeedVersionComparer());
foreach (var page in releases.RootElement.EnumerateArray())
{
    foreach (var release in page.EnumerateArray())
    {
        var tag = release.GetProperty("tag_name").GetString() ?? "";
        if (!releaseTag.IsMatch(tag) ||
            release.GetProperty("draft").GetBoolean() || release.GetProperty("prerelease").GetBoolean())
            continue;

        var assets = release.GetProperty("assets").EnumerateArray().ToDictionary(
            item => item.GetProperty("name").GetString()!,
            item => item.GetProperty("browser_download_url").GetString()!,
            StringComparer.Ordinal);

        // The universal asset name carries the package version, which may be a prerelease such as
        // 3.0.0-alpha.10 while the host 3.0.0 is still unreleased; the tag only identifies the release.
        var universalName = assets.Keys.FirstOrDefault(name => universalAsset.IsMatch(name));
        if (universalName is not null)
        {
            var version = universalAsset.Match(universalName).Groups["version"].Value;
            var minHostVersion = Version.Parse(version.Split('-')[0]) >= new Version(3, 0, 8) ? "3.0.3" : "3.0.1";
            packages[version] = (platforms.Values.ToArray(), assets[universalName], minHostVersion);
            continue;
        }

        // The legacy per-platform layout predates prereleases: only stable tags used it and every
        // asset name embeds the tag version, so the tag remains the version source there.
        if (!Regex.IsMatch(tag, @"^v3\.[0-9]+\.[0-9]+$"))
            continue;

        var tagVersion = Version.Parse(tag[1..]);
        var expected = platforms.Select(platform =>
            (Version: new Version(tagVersion.Major, tagVersion.Minor, tagVersion.Build, platform.Key), Platform: platform.Value)).ToArray();
        if (expected.Any(entry => !assets.ContainsKey($"{Package}.{entry.Version}.nupkg")))
            continue;

        foreach (var entry in expected)
            packages[entry.Version.ToString()] = ([entry.Platform], assets[$"{Package}.{entry.Version}.nupkg"], "3.0.0");
    }
}

var versions = packages.TakeLast(96).ToArray();
var entries = versions.Select(entry => new
{
    catalogEntry = new { id = Package, version = entry.Key, listed = true },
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
                version = entry.Key,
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

// Orders feed version strings, which mix stable (3.0.8), legacy four-part (3.0.0.1) and prerelease
// (3.0.0-alpha.10) forms. The tool has no package dependencies, so NuGetVersion is not available and
// cannot express the legacy four-part forms anyway.
sealed class FeedVersionComparer : IComparer<string>
{
    public int Compare(string? left, string? right)
    {
        if (left is null || right is null)
            return left is null ? right is null ? 0 : 1 : -1;

        var core = Version.Parse(left.Split('-')[0]).CompareTo(Version.Parse(right.Split('-')[0]));
        if (core != 0)
            return core;

        var leftSuffix = SplitSuffix(left);
        var rightSuffix = SplitSuffix(right);
        if (leftSuffix is null)
            return rightSuffix is null ? 0 : -1;
        if (rightSuffix is null)
            return 1;

        for (var index = 0; index < Math.Max(leftSuffix.Length, rightSuffix.Length); index++)
        {
            if (index >= leftSuffix.Length)
                return -1;
            if (index >= rightSuffix.Length)
                return 1;

            var leftNumeric = int.TryParse(leftSuffix[index], out var leftPart);
            var rightNumeric = int.TryParse(rightSuffix[index], out var rightPart);
            if (leftNumeric != rightNumeric)
                return leftNumeric ? 1 : -1;

            var part = leftNumeric ? leftPart.CompareTo(rightPart) : string.Compare(leftSuffix[index], rightSuffix[index], StringComparison.Ordinal);
            if (part != 0)
                return part;
        }

        return 0;
    }

    static string[]? SplitSuffix(string version)
    {
        var dash = version.IndexOf('-');
        return dash < 0 ? null : version[(dash + 1)..].Split('.');
    }
}
