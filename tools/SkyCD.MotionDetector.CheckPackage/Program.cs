using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text.RegularExpressions;

if (ReleaseMetadata.TryRun(args))
    return 0;

if (args.Length == 3 && args[0] == "--merge")
{
    PackageMerger.Merge(args[1], args[2]);
    return 0;
}

if (args.Length != 2)
{
    Console.Error.WriteLine("Usage: CheckPackage <package.nupkg> <runtime|all> or --merge <input-directory> <output.nupkg>");
    return 2;
}

const long MiB = 1024 * 1024;
const string Root = "lib/net10.0/";
var package = new FileInfo(args[0]);
var universal = args[1] == "all";
if (args[1] is not ("all" or "win-x64" or "linux-x64" or "osx-arm64"))
    throw new ArgumentException($"Unsupported runtime '{args[1]}'.");

if (package.Length > (universal ? 320 : 128) * MiB)
    throw new InvalidDataException("Package exceeds the marketplace download limit.");

using var zip = ZipFile.OpenRead(package.FullName);
var files = zip.Entries.Where(entry => entry.Name.Length != 0).ToArray();
if (files.Sum(entry => entry.Length) > (universal ? 640 : 288) * MiB)
    throw new InvalidDataException("Package exceeds the marketplace extraction limit.");
if (files.Any(entry => entry.Length > 128 * MiB))
    throw new InvalidDataException("A file exceeds the marketplace entry limit.");

string[] required =
[
    "SkyCD.Plugin.Feature.MotionDetector.dll",
    "SkyCD.Plugin.Feature.MotionDetector.deps.json",
    "OpenCvSharp.dll",
    "FlashCap.dll",
    "FlashCap.Core.dll",
    "SharpAvi.dll",
    "Magick.NET.Core.dll",
    "FFmpeg.AutoGen.Abstractions.dll",
    "FFmpeg.AutoGen.Bindings.DynamicallyLoaded.dll",
];
foreach (var name in required)
{
    if (zip.GetEntry(Root + name) is null)
        throw new InvalidDataException($"Missing plugin file {name}.");
}

foreach (var runtime in universal ? new[] { "win-x64", "linux-x64", "osx-arm64" } : new[] { args[1] })
{
    var nativeRoot = universal ? Root + $"runtimes/{runtime}/native/" : Root;
    var nativeName = runtime.StartsWith("win", StringComparison.Ordinal) ? "OpenCvSharpExtern.dll"
        : runtime.StartsWith("osx", StringComparison.Ordinal) ? "libOpenCvSharpExtern.dylib" : "libOpenCvSharpExtern.so";
    if (zip.GetEntry(nativeRoot + nativeName) is null)
        throw new InvalidDataException($"Missing native runtime {runtime}.");
    if (runtime == "win-x64" && !files.Any(entry => entry.FullName.StartsWith(nativeRoot + "opencv_videoio_ffmpeg", StringComparison.Ordinal)
        && entry.FullName.EndsWith(".dll", StringComparison.Ordinal)))
        throw new InvalidDataException("Missing Windows OpenCV video backend.");
    if (files.Count(entry => entry.FullName.StartsWith(nativeRoot + "mp4-codecs/", StringComparison.Ordinal)) != 5)
        throw new InvalidDataException($"Expected five bundled codec libraries for {runtime}.");
}

if (files.Any(entry => Regex.IsMatch(entry.Name, @"^(?:(?:ffmpeg|ffprobe)(?:\.exe)?|SkyCD\.(?:UI|SDK)\.dll)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)))
    throw new InvalidDataException("The package includes an executable tool or a host-owned assembly.");

return 0;
