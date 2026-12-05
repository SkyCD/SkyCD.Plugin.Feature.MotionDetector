using System.Diagnostics;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;

// Standalone regression runner: no test-framework dependency and no real publishing.
var root = Directory.GetCurrentDirectory();
while (!File.Exists(Path.Combine(root, "tools/SkyCD.MotionDetector.CheckPackage/Program.cs")))
    root = Directory.GetParent(root)?.FullName ?? throw new DirectoryNotFoundException("Repository root not found.");
var dotnet = Environment.GetEnvironmentVariable("DOTNET_HOST_PATH")
    ?? Environment.GetEnvironmentVariable("PATH")!.Split(Path.PathSeparator)
        .Select(directory => Path.Combine(directory, "dotnet")).First(File.Exists);
var tool = Path.Combine(root, "tools/SkyCD.MotionDetector.CheckPackage/bin/Release/net10.0/SkyCD.MotionDetector.CheckPackage.dll");
await Execute(dotnet, ["build", "tools/SkyCD.MotionDetector.CheckPackage", "-c", "Release", "--verbosity", "quiet"], root);
var count = 0;
foreach (var scenario in new[] { "success", "retry", "invalid-tag", "leading-zero-tag", "major-tag", "preview-tag", "ancestor", "draft", "prerelease", "identity", "payload", "host-digest-mismatch", "registry-mismatch", "registry-unreadable", "untrusted-resource" })
{
    var workspace = Path.Combine(Path.GetTempPath(), "motion-release-tools-" + Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(workspace);
    try
    {
        var package = Path.Combine(workspace, "asset.nupkg");
        WritePackage(package, scenario == "identity" ? "3.0.1" : "3.0.2", scenario != "payload");
        var registry = Path.Combine(workspace, "registry.nupkg");
        File.Copy(package, registry);
        if (scenario == "registry-mismatch")
            File.AppendAllText(registry, "different registry bytes");
        var index = Path.Combine(workspace, "index.json");
        File.WriteAllText(index, JsonSerializer.Serialize(new
        {
            resources = new[] { new Dictionary<string, string>
            {
                ["@type"] = "PackageBaseAddress/3.0.0",
                ["@id"] = scenario == "untrusted-resource" ? "https://untrusted.example/" : "https://nuget.pkg.github.com/SkyCD/download/"
            } }
        }));
        var release = Path.Combine(workspace, "release.json");
        File.WriteAllText(release, JsonSerializer.Serialize(new { tagName = "v3.0.2", isDraft = scenario == "draft", isPrerelease = scenario == "prerelease" }));
        var bin = Path.Combine(workspace, "bin");
        Directory.CreateDirectory(bin);
        WriteCommand("git", """
            if [[ "$1" == fetch ]]; then
              [[ "$*" == *'+refs/tags/v3.0.2:refs/tags/v3.0.2'* ]]
            elif [[ "$1" == merge-base ]]; then
              [[ "$*" == *'--is-ancestor v3.0.2^{commit} origin/main'* ]] || exit 99
              [[ "$TEST_SCENARIO" != ancestor ]]
            else exit 99; fi
            """);
        WriteCommand("gh", """
            [[ "$1" == release && "$3" == v3.0.2 ]] || exit 99
            [[ "$*" == *'--repo SkyCD/SkyCD.Plugin.Feature.MotionDetector'* ]] || exit 99
            if [[ "$2" == view ]]; then cat "$TEST_RELEASE";
            elif [[ "$2" == download ]]; then
              [[ "$*" == *'--pattern SkyCD.Plugin.Feature.MotionDetector.3.0.2.nupkg'* ]] || exit 99
              cp "$TEST_PACKAGE" "${@: -1}/SkyCD.Plugin.Feature.MotionDetector.3.0.2.nupkg"
            else exit 99; fi
            """);
        WriteCommand("dotnet", """
            if [[ "$1 $2" == 'nuget push' ]]; then
              [[ "$*" == *'--skip-duplicate'* && "$*" == *'--source https://nuget.pkg.github.com/SkyCD/index.json'* ]] || exit 99
              [[ "$*" == *'--api-key test-token'* ]] || exit 99
              sha256sum "$3" | cut -d' ' -f1 >> "$TEST_PUSH_LOG"
            else exec "$REAL_DOTNET" "$@"; fi
            """);
        WriteCommand("curl", """
            [[ "$*" == *'--location'* && "$*" != *'--location-trusted'* && "$*" == *'--proto-redir =https'* ]] || exit 99
            [[ "$*" == *'--user test-actor:test-token'* ]] || exit 99
            if [[ "$TEST_SCENARIO" == registry-unreadable ]]; then echo 'Registry content unavailable' >&2; exit 22; fi
            destination=''
            while (($#)); do
              if [[ "$1" == --output ]]; then destination="$2"; shift; fi
              url="$1"; shift
            done
            if [[ "$url" == 'https://nuget.pkg.github.com/SkyCD/index.json' ]]; then cp "$TEST_INDEX" "$destination";
            elif [[ "$url" == 'https://nuget.pkg.github.com/SkyCD/download/skycd.plugin.feature.motiondetector/3.0.2/skycd.plugin.feature.motiondetector.3.0.2.nupkg' ]]; then cp "$TEST_REGISTRY" "$destination";
            else exit 99; fi
            """);
        var log = Path.Combine(workspace, "push.log");
        var environment = new Dictionary<string, string>
        {
            ["PATH"] = bin + Path.PathSeparator + Environment.GetEnvironmentVariable("PATH"),
            ["GH_TOKEN"] = "test-token",
            ["GITHUB_ACTOR"] = "test-actor",
            ["GITHUB_REPOSITORY"] = "SkyCD/SkyCD.Plugin.Feature.MotionDetector",
            ["REAL_DOTNET"] = dotnet,
            ["TEST_SCENARIO"] = scenario,
            ["TEST_PACKAGE"] = package,
            ["TEST_REGISTRY"] = registry,
            ["TEST_INDEX"] = index,
            ["TEST_RELEASE"] = release,
            ["TEST_PUSH_LOG"] = log,
            ["VALIDATED_PACKAGE_SHA256"] = scenario == "host-digest-mismatch" ? new string('0', 64) :
                Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(package)))
        };
        var successful = scenario is "success" or "retry";
        for (var attempt = 0; attempt < (scenario == "retry" ? 2 : 1); attempt++)
        {
            var tag = scenario switch
            {
                "invalid-tag" => "v3.0.2;bad",
                "leading-zero-tag" => "v3.00.2",
                "major-tag" => "v2.0.2",
                "preview-tag" => "v3.0.2-preview",
                _ => "v3.0.2"
            };
            var result = await Execute("bash", ["tools/scripts/mirror-package.sh", tag], root, environment, false);
            Assert((result.ExitCode == 0) == successful, scenario + ": " + result.Output);
            Assert(!result.Output.Contains("test-token", StringComparison.Ordinal), "Credentials appeared in command output.");
        }
        var postPushFailure = scenario is "registry-mismatch" or "registry-unreadable" or "untrusted-resource";
        Assert(File.Exists(log) == (successful || postPushFailure), scenario + ": unexpected push invocation");
        if (File.Exists(log))
        {
            var hashes = File.ReadAllLines(log);
            var expected = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(package))).ToLowerInvariant();
            Assert(hashes.All(hash => hash == expected), "Published bytes differ from release asset.");
            Assert(hashes.Length == (scenario == "retry" ? 2 : 1), "Unexpected number of pushes.");
        }
        Console.WriteLine($"PASS mirror: {scenario}");
        count++;

        void WriteCommand(string name, string body)
        {
            var path = Path.Combine(bin, name);
            File.WriteAllText(path, "#!/usr/bin/env bash\nset -euo pipefail\n" + body + "\n");
            if (!OperatingSystem.IsWindows())
                File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
    }
    finally { Directory.Delete(workspace, true); }
}

foreach (var scenario in new[] { "mirror-failed", "branch", "release-failed", "release-cancelled", "release-null", "release-missing", "manual", "foreign", "pagination" })
{
    var workspace = Path.Combine(Path.GetTempPath(), "motion-release-tools-" + Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(workspace);
    try
    {
        var eventPath = Path.Combine(workspace, "event.json");
        File.WriteAllText(eventPath, JsonSerializer.Serialize(new
        {
            action = "completed",
            workflow_run = new
            {
                @event = scenario == "manual" ? "workflow_dispatch" : "push",
                conclusion = "failure",
                head_repository = new { full_name = scenario == "foreign" ? "other/repository" : "SkyCD/SkyCD.Plugin.Feature.MotionDetector" }
            }
        }));
        var jobsPath = Path.Combine(workspace, "jobs.json");
        var conclusion = scenario switch
        {
            "branch" => "skipped",
            "release-failed" => "failure",
            "release-cancelled" => "cancelled",
            "release-null" => null,
            _ => "success"
        };
        var jobs = new { jobs = new[] { new { name = "release", conclusion } } };
        File.WriteAllText(jobsPath, JsonSerializer.Serialize(scenario == "pagination" ? new object[] { new { jobs = Array.Empty<object>() }, jobs } : [jobs]));
        if (scenario == "release-missing") File.WriteAllText(jobsPath, "[]");
        var result = await Execute(dotnet, [tool, "--feed", eventPath, jobsPath, "SkyCD/SkyCD.Plugin.Feature.MotionDetector"], root);
        Assert(result.Output.Trim() == (scenario is "mirror-failed" or "pagination" ? "true" : "false"), "Unexpected feed decision: " + scenario);
        Console.WriteLine($"PASS feed: {scenario}");
        count++;
    }
    finally { Directory.Delete(workspace, true); }
}
Console.WriteLine($"Passed {count} release tooling regression tests.");
return;

static void Assert(bool condition, string message)
{
    if (!condition) throw new InvalidOperationException(message);
}

static async Task<(int ExitCode, string Output)> Execute(string command, string[] arguments, string directory,
    Dictionary<string, string>? environment = null, bool requireSuccess = true)
{
    var start = new ProcessStartInfo(command) { WorkingDirectory = directory, RedirectStandardOutput = true, RedirectStandardError = true };
    foreach (var argument in arguments) start.ArgumentList.Add(argument);
    if (environment is not null)
        foreach (var (key, value) in environment) start.Environment[key] = value;
    using var process = Process.Start(start)!;
    var stdout = process.StandardOutput.ReadToEndAsync();
    var stderr = process.StandardError.ReadToEndAsync();
    using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(2));
    try { await process.WaitForExitAsync(deadline.Token); }
    catch (OperationCanceledException) { process.Kill(true); throw; }
    var output = await stdout + await stderr;
    Assert(!requireSuccess || process.ExitCode == 0, output);
    return (process.ExitCode, output);
}

static void WritePackage(string path, string version, bool backend)
{
    using var package = ZipFile.Open(path, ZipArchiveMode.Create);
    Write("plugin.nuspec", $"<package xmlns=\"http://schemas.microsoft.com/packaging/2013/05/nuspec.xsd\"><metadata><id>SkyCD.Plugin.Feature.MotionDetector</id><version>{version}</version></metadata></package>");
    foreach (var name in new[] { "SkyCD.Plugin.Feature.MotionDetector.dll", "SkyCD.Plugin.Feature.MotionDetector.deps.json", "OpenCvSharp.dll", "FlashCap.dll", "FlashCap.Core.dll", "SharpAvi.dll", "Magick.NET.Core.dll", "FFmpeg.AutoGen.Abstractions.dll", "FFmpeg.AutoGen.Bindings.DynamicallyLoaded.dll" })
        Write("lib/net10.0/" + name);
    foreach (var (runtime, native) in new[] { ("win-x64", "OpenCvSharpExtern.dll"), ("linux-x64", "libOpenCvSharpExtern.so"), ("osx-arm64", "libOpenCvSharpExtern.dylib") })
    {
        var prefix = $"lib/net10.0/runtimes/{runtime}/native/";
        Write(prefix + native);
        for (var index = 0; index < 5; index++) Write(prefix + $"mp4-codecs/library{index}");
        if (runtime == "win-x64" && backend) Write(prefix + "opencv_videoio_ffmpeg4130_64.dll");
    }
    void Write(string name, string content = "fixture")
    {
        using var writer = new StreamWriter(package.CreateEntry(name).Open());
        writer.Write(content);
    }
}
