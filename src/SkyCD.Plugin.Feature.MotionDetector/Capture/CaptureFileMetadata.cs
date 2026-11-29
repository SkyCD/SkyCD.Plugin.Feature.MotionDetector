using System;
using System.Globalization;

namespace SkyCD.Plugin.Feature.MotionDetector.Capture;

internal sealed record CaptureFileMetadata(DateTimeOffset CapturedAt, string? SourceUrl,
    (double Latitude, double Longitude)? Coordinates)
{
    public const string Software = "SkyCD (with Motion Detection plugin)";

    public string? Source
    {
        get
        {
            if (!Uri.TryCreate(SourceUrl, UriKind.Absolute, out var url) || url.Host.Length == 0)
            {
                return null;
            }

            // Credentials and query tokens belong to the input connection, not a shareable capture.
            var address = url.GetComponents(UriComponents.SchemeAndServer | UriComponents.Path, UriFormat.UriEscaped);
            return address.Length <= 8192 ? address : null;
        }
    }

    public (double Latitude, double Longitude)? Gps =>
        Coordinates is { Latitude: >= -90 and <= 90, Longitude: >= -180 and <= 180 } point ? point : null;

    public string Timestamp => CapturedAt.UtcDateTime.ToString("O", CultureInfo.InvariantCulture);

    public string? Location => Gps is { } point
        ? string.Create(CultureInfo.InvariantCulture,
            $"{point.Latitude:+00.000000;-00.000000;+00.000000}{point.Longitude:+000.000000;-000.000000;+000.000000}/")
        : null;
}
