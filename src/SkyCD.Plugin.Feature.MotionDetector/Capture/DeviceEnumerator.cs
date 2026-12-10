using System;
using System.Collections.Generic;
using System.Linq;
using FlashCap;
using SkyCD.Plugin.Feature.MotionDetector.Models;

namespace SkyCD.Plugin.Feature.MotionDetector.Capture;

/// <summary>Discovers native webcam descriptors without starting a video stream.</summary>
internal static class DeviceEnumerator
{
    private const string Prefix = "flashcap:";
    private const string WindowsPrefix = Prefix + "windows:";

    public static IReadOnlyList<SourceDevice> Enumerate() =>
        GetDescriptors().DistinctBy(GetGroupId)
            .Select(device => new SourceDevice(GetGroupId(device), device.Name)).ToArray();

    public static IReadOnlyList<CaptureDeviceDescriptor> Find(string id)
    {
        if (!IsWebcamId(id))
        {
            return [];
        }

        // Look up IDs stored by releases that included the backend in the camera ID.
        foreach (var prefix in new[] { Prefix + "DirectShow:", Prefix + "MediaFoundation:" })
        {
            if (id.StartsWith(prefix, StringComparison.Ordinal))
            {
                id = GetWindowsDeviceId(id[prefix.Length..]) ?? id;
                break;
            }
        }

        return GetDescriptors().Where(device => string.Equals(GetGroupId(device), id, StringComparison.Ordinal)).ToArray();
    }

    public static bool IsWebcamId(string id) => id.StartsWith(Prefix, StringComparison.Ordinal);

    private static string GetId(CaptureDeviceDescriptor device) =>
        $"{Prefix}{device.DeviceType}:{device.Identity}";

    private static string GetGroupId(CaptureDeviceDescriptor device) =>
        device.DeviceType is DeviceTypes.MediaFoundation or DeviceTypes.DirectShow &&
        device.Identity is string identity
            ? GetWindowsDeviceId(identity) ?? GetId(device)
            : GetId(device);

    internal static string? GetWindowsDeviceId(string identity)
    {
        // The same PnP interface can have different interface-class GUIDs in the two APIs.
        const int guidLength = 38;
        var marker = identity.LastIndexOf("#{", StringComparison.Ordinal);
        if (!identity.StartsWith(@"\\?\", StringComparison.Ordinal) || marker < 0 ||
            identity.Length < marker + 1 + guidLength ||
            !Guid.TryParseExact(identity.AsSpan(marker + 1, guidLength), "B", out _))
        {
            return null;
        }

        return WindowsPrefix + (identity[..marker] + identity[(marker + 1 + guidLength)..]).ToUpperInvariant();
    }

    private static CaptureDeviceDescriptor[] GetDescriptors() =>
        new CaptureDevices().EnumerateDescriptors()
            .Where(device => device.DeviceType != DeviceTypes.VideoForWindows &&
                             device.Characteristics.Any(mode => mode.PixelFormat != PixelFormats.Unknown))
            .DistinctBy(GetId)
            .OrderByDescending(device => device.DeviceType == DeviceTypes.MediaFoundation)
            .ToArray();
}
