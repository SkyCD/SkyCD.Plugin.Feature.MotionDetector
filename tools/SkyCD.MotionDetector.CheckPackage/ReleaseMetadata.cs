using System.Security.Cryptography;
using System.Text.Json;
using System.Xml.Linq;
using System.IO.Compression;

internal static class ReleaseMetadata
{
    public static bool TryRun(string[] args)
    {
        switch (args.FirstOrDefault())
        {
            case "--release":
                using (var document = JsonDocument.Parse(File.ReadAllText(args[1])))
                {
                    var release = document.RootElement;
                    if (release.GetProperty("tagName").GetString() != args[2]
                        || release.GetProperty("isDraft").GetBoolean() || release.GetProperty("isPrerelease").GetBoolean())
                        throw new InvalidDataException("Only a published stable release with the exact requested tag may be mirrored.");
                }
                return true;
            case "--identity":
                using (var package = ZipFile.OpenRead(args[1]))
                {
                    var manifests = package.Entries.Where(entry => entry.FullName.EndsWith(".nuspec", StringComparison.Ordinal)).ToArray();
                    if (manifests.Length != 1)
                        throw new InvalidDataException("Expected exactly one NuGet manifest.");
                    using var source = manifests[0].Open();
                    var metadata = XDocument.Load(source).Root?.Elements().SingleOrDefault(node => node.Name.LocalName == "metadata");
                    if (metadata?.Elements().SingleOrDefault(node => node.Name.LocalName == "id")?.Value != args[2]
                        || metadata?.Elements().SingleOrDefault(node => node.Name.LocalName == "version")?.Value != args[3])
                        throw new InvalidDataException("Release package identity does not match the requested tag.");
                }
                return true;
            case "--registry-url":
                Console.WriteLine(RegistryUrl(args[1], args[2], args[3]));
                return true;
            case "--hash":
                using (var local = File.OpenRead(args[1]))
                using (var registry = File.OpenRead(args[2]))
                    if (!SHA256.HashData(local).SequenceEqual(SHA256.HashData(registry)))
                        throw new InvalidDataException("Registry package bytes differ from the immutable release asset; refusing success.");
                Console.WriteLine("Registry package SHA-256 matches the immutable release asset.");
                return true;
            case "--feed":
                Console.WriteLine(ShouldPublishFeed(args[1], args[2], args[3]) ? "true" : "false");
                return true;
            default:
                return false;
        }
    }

    private static string RegistryUrl(string indexPath, string packageId, string version)
    {
        using var document = JsonDocument.Parse(File.ReadAllText(indexPath));
        var resources = document.RootElement.GetProperty("resources").EnumerateArray()
            .Where(resource => resource.GetProperty("@type").GetString() == "PackageBaseAddress/3.0.0")
            .Select(resource => resource.GetProperty("@id").GetString()).ToArray();
        if (resources.Length != 1)
            throw new InvalidDataException("Registry must expose exactly one NuGet package-content resource.");
        if (!Uri.TryCreate(resources[0], UriKind.Absolute, out var uri)
            || uri.Scheme != "https" || uri.Host != "nuget.pkg.github.com" || uri.Port != 443
            || uri.UserInfo.Length != 0 || uri.Query.Length != 0 || uri.Fragment.Length != 0)
            throw new InvalidDataException("Registry package-content resource is not a trusted HTTPS endpoint.");
        packageId = packageId.ToLowerInvariant();
        version = version.ToLowerInvariant();
        return $"{uri.AbsoluteUri.TrimEnd('/')}/{packageId}/{version}/{packageId}.{version}.nupkg";
    }

    private static bool ShouldPublishFeed(string eventPath, string pagesPath, string repository)
    {
        using var eventDocument = JsonDocument.Parse(File.ReadAllText(eventPath));
        using var pages = JsonDocument.Parse(File.ReadAllText(pagesPath));
        var root = eventDocument.RootElement;
        if (!root.TryGetProperty("action", out var action) || action.GetString() != "completed"
            || !root.TryGetProperty("workflow_run", out var run)
            || !run.TryGetProperty("event", out var trigger) || trigger.GetString() != "push"
            || !run.TryGetProperty("head_repository", out var source)
            || !source.TryGetProperty("full_name", out var name) || name.GetString() != repository)
            return false;
        return pages.RootElement.EnumerateArray().Any(page => page.GetProperty("jobs").EnumerateArray()
            .Any(job => job.GetProperty("name").GetString() == "release"
                && job.GetProperty("conclusion").GetString() == "success"));
    }
}
