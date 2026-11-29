using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text.RegularExpressions;

if (args.Length != 2)
{
    Console.Error.WriteLine("Usage: CheckPackage <package.nupkg> <runtime>");
    return 2;
}

const long MiB = 1024 * 1024;
const string Root = "lib/net10.0/";
var package = new FileInfo(args[0]);
var platform = args[1].Split('-')[0];
var openCv = platform switch
{
    "win" => "OpenCvSharpExtern.dll",
    "linux" => "libOpenCvSharpExtern.so",
    "osx" => "libOpenCvSharpExtern.dylib",
    _ => throw new ArgumentException($"Unsupported runtime '{args[1]}'."),
};

if (package.Length > 128 * MiB)
    throw new InvalidDataException("Package exceeds the marketplace download limit.");

using var zip = ZipFile.OpenRead(package.FullName);
var files = zip.Entries.Where(entry => entry.Name.Length != 0).ToArray();
if (files.Sum(entry => entry.Length) > 288 * MiB)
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
    openCv,
];
foreach (var name in required)
{
    if (zip.GetEntry(Root + name) is null)
        throw new InvalidDataException($"Missing plugin file {name}.");
}

if (files.Count(entry => entry.FullName.StartsWith(Root + "mp4-codecs/", StringComparison.Ordinal)) != 5)
    throw new InvalidDataException("Expected five bundled codec libraries.");

if (files.Any(entry => Regex.IsMatch(entry.Name, @"^(?:(?:ffmpeg|ffprobe)(?:\.exe)?|SkyCD\.(?:UI|SDK)\.dll)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)))
    throw new InvalidDataException("The package includes an executable tool or a host-owned assembly.");

return 0;
