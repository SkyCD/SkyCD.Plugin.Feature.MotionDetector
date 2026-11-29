param(
    [Parameter(Mandatory)][System.IO.FileInfo]$Package,
    [Parameter(Mandatory)][string]$Runtime
)

$ErrorActionPreference = 'Stop'
if ($Package.Length -gt 128MB) { throw 'Package exceeds the marketplace download limit.' }

$zip = [System.IO.Compression.ZipFile]::OpenRead($Package.FullName)
try {
    $files = @($zip.Entries | Where-Object Name)
    if (($files | Measure-Object Length -Sum).Sum -gt 288MB) { throw 'Package exceeds the marketplace extraction limit.' }
    if ($files | Where-Object Length -gt 128MB) { throw 'A native library exceeds the marketplace entry limit.' }
    $paths = $files.FullName
    $root = 'lib/net10.0/'
    $openCv = switch -Wildcard ($Runtime) {
        'win-*' { 'OpenCvSharpExtern.dll' }
        'linux-*' { 'libOpenCvSharpExtern.so' }
        'osx-*' { 'libOpenCvSharpExtern.dylib' }
    }
    foreach ($name in @('SkyCD.Plugin.Feature.MotionDetector.dll', 'SkyCD.Plugin.Feature.MotionDetector.deps.json',
            'OpenCvSharp.dll', 'FlashCap.dll', 'FlashCap.Core.dll', 'SharpAvi.dll', 'Magick.NET.Core.dll',
            'FFmpeg.AutoGen.Abstractions.dll', 'FFmpeg.AutoGen.Bindings.DynamicallyLoaded.dll', $openCv)) {
        if ($root + $name -notin $paths) { throw "Missing plugin file $name." }
    }
    if (@($paths | Where-Object { $_.StartsWith($root + 'mp4-codecs/') }).Count -ne 5) {
        throw 'Expected five bundled codec libraries.'
    }
    if ($files.Name -match '^(ffmpeg|ffprobe)\.exe$|^ffmpeg$|^ffprobe$|^SkyCD\.(UI|SDK)\.dll$') {
        throw 'The package includes an executable tool or a host-owned assembly.'
    }
} finally {
    $zip.Dispose()
}
