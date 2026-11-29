using System;
using System.IO;
using System.Runtime.InteropServices;
using FFmpeg.AutoGen.Bindings.DynamicallyLoaded;

namespace SkyCD.Plugin.Feature.MotionDetector.Capture;

internal static class BundledFfmpeg
{
    private static readonly Lazy<bool> Loaded = new(LoadLibraries);

    public static void EnsureLoaded() => _ = Loaded.Value;

    private static bool LoadLibraries()
    {
        var folder = Path.Combine(Path.GetDirectoryName(typeof(BundledFfmpeg).Assembly.Location)!, "mp4-codecs");
        if (OperatingSystem.IsWindows())
        {
            // Load package-local dependencies before the muxer or decoder needs them by basename.
            foreach (var library in new[] { "avutil-60.dll", "swresample-6.dll", "avcodec-62.dll", "avformat-62.dll", "swscale-9.dll" })
            {
                NativeLibrary.Load(Path.Combine(folder, library));
            }
        }
        DynamicallyLoadedBindings.LibrariesPath = folder;
        DynamicallyLoadedBindings.Initialize();
        return true;
    }
}
