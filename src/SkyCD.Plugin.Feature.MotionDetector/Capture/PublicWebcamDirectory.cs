using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using SkyCD.Plugin.Feature.MotionDetector.Models;

namespace SkyCD.Plugin.Feature.MotionDetector.Capture;

/// <summary>Loads live video entries from the Norwegian Public Roads Administration's directory.</summary>
internal static class PublicWebcamDirectory
{
    public static readonly TimeSpan SnapshotInterval = TimeSpan.FromMinutes(1);
    private const string ImageHost = "weathercam.digitraffic.fi";
    private const string DirectoryUrl = "https://ogckart-sn1.atlas.vegvesen.no/ogc/features/v1/collections/datex_3_1:CctvSimple/items?f=json&limit=1000&filter=videoServiceLevel%3D1&filter-lang=cql2-text";
    private static readonly TimeSpan CacheLifetime = TimeSpan.FromMinutes(15);
    private static readonly HttpClient Client = new(new HttpClientHandler
    {
        AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate
    })
    { Timeout = TimeSpan.FromSeconds(8) };
    private static readonly SemaphoreSlim Gate = new(1);
    private static IReadOnlyList<CaptureUrlOption> cached = [];
    private static DateTimeOffset expires;

    public static bool IsSnapshot(string location) =>
        Uri.TryCreate(location, UriKind.Absolute, out var url) && url.Host == ImageHost;

    public static async Task<(double Latitude, double Longitude)?> FindCoordinatesAsync(string location)
    {
        if (!Uri.TryCreate(location, UriKind.Absolute, out var uri) || uri.Host != "kamera.vegvesen.no")
        {
            return null;
        }

        var entries = await LoadAsync().ConfigureAwait(false);
        var match = entries.FirstOrDefault(entry => entry.Url == uri.AbsoluteUri);
        return match is { Latitude: { } lat, Longitude: { } lon } ? (lat, lon) : null;
    }

    public static async Task<IReadOnlyList<CaptureUrlOption>> LoadAsync()
    {
        await Gate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (DateTimeOffset.UtcNow < expires)
            {
                return cached;
            }

            using var request = new HttpRequestMessage(HttpMethod.Get, DirectoryUrl);

            using var response = await Client.SendAsync(request).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
            using var body = await response.Content.ReadAsStreamAsync().ConfigureAwait(false);
            using var json = await JsonDocument.ParseAsync(body).ConfigureAwait(false);
            cached = ReadUrls(json.RootElement);
            expires = DateTimeOffset.UtcNow + CacheLifetime;
        }
        catch (Exception exception) when (exception is HttpRequestException or OperationCanceledException
                                              or IOException or JsonException or KeyNotFoundException
                                              or InvalidOperationException)
        {
            expires = DateTimeOffset.UtcNow.AddMinutes(1);
        }
        finally
        {
            Gate.Release();
        }

        return cached;
    }

    internal static IReadOnlyList<CaptureUrlOption> ReadUrls(JsonElement root)
    {
        var urls = new List<CaptureUrlOption>();
        foreach (var feature in root.GetProperty("features").EnumerateArray())
        {
            if (!feature.TryGetProperty("properties", out var camera) ||
                GetText(camera, "videoEncodingStandard") is not { } encoding ||
                !encoding.Equals("hls", StringComparison.OrdinalIgnoreCase) ||
                !Uri.TryCreate(GetText(camera, "videoUrl"), UriKind.Absolute, out var url) ||
                url.Scheme != Uri.UriSchemeHttps || url.Host != "kamera.vegvesen.no" ||
                !url.AbsolutePath.EndsWith(".m3u8", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var name = GetText(camera, "description") ?? GetText(camera, "cameraId");
            if (string.IsNullOrWhiteSpace(name))
            {
                continue;
            }

            var road = GetText(camera, "roadNumber");
            var label = string.IsNullOrWhiteSpace(road) ? name : $"{name} · {road}";
            var coordinates = ReadCoordinates(feature);
            urls.Add(new CaptureUrlOption(label, url.AbsoluteUri, coordinates?.Latitude, coordinates?.Longitude));
        }

        return urls.DistinctBy(item => item.Url)
            .OrderBy(item => item.Label, StringComparer.CurrentCultureIgnoreCase).ToArray();
    }

    private static (double Latitude, double Longitude)? ReadCoordinates(JsonElement feature)
    {
        if (!feature.TryGetProperty("geometry", out var geometry) ||
            GetText(geometry, "type") != "Point" ||
            !geometry.TryGetProperty("coordinates", out var coordinates) ||
            coordinates.ValueKind != JsonValueKind.Array || coordinates.GetArrayLength() < 2 ||
            coordinates[0].ValueKind != JsonValueKind.Number || coordinates[1].ValueKind != JsonValueKind.Number ||
            !coordinates[0].TryGetDouble(out var longitude) || !coordinates[1].TryGetDouble(out var latitude) ||
            longitude is < -180 or > 180 || latitude is < -90 or > 90)
        {
            return null;
        }

        return (latitude, longitude);
    }

    private static string? GetText(JsonElement element, string property) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(property, out var value) &&
        value.ValueKind == JsonValueKind.String ? value.GetString() : null;
}
