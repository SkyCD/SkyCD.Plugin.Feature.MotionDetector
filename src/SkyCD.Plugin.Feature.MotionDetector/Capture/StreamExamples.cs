using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Threading.Tasks;
using SkyCD.Plugin.Feature.MotionDetector.Models;
using SkyCD.UI.Capture;
using SkyCD.UI.Localization;

namespace SkyCD.Plugin.Feature.MotionDetector.Capture;

/// <summary>Serves generated test media on loopback so the actual capture backend reads each format.</summary>
internal static class StreamExamples
{
    private const string Scheme = "skycd-demo";
    private static readonly Dictionary<string, (string Asset, string ContentType)> Media = new(StringComparer.Ordinal)
    {
        ["jpeg"] = ("snapshot.jpg", "image/jpeg"),
        ["mjpeg"] = ("stream.mjpg", "multipart/x-mixed-replace; boundary=ffmpeg"),
        ["mms"] = ("stream.mmsh", "application/x-mms-framed")
    };

    private static readonly Lazy<int> ServerPort = new(StartServer);
    public static IReadOnlyList<CaptureUrlOption> Urls =>
        [new(LocalizationService.Current.Get(MotionDetectorKeys.HlsTestVideo),
            "https://test-streams.mux.dev/x36xhzz/x36xhzz.m3u8")];

    public static Uri Resolve(Uri url)
    {
        if (url.Scheme != Scheme || !Media.ContainsKey(url.Host))
        {
            return url;
        }

        return OpenLocalExample(url.Host);
    }

    private static Uri OpenLocalExample(string key)
    {
        var scheme = key == "mms" ? "mmsh" : "http";
        return new Uri($"{scheme}://127.0.0.1:{ServerPort.Value}/{key}");
    }

    private static int StartServer()
    {
        for (var attempt = 0; ; attempt++)
        {
            using var reservation = new TcpListener(IPAddress.Loopback, 0);
            reservation.Start();
            var port = ((IPEndPoint)reservation.LocalEndpoint).Port;
            reservation.Stop();

            var listener = new HttpListener();
            listener.Prefixes.Add($"http://127.0.0.1:{port}/");
            try
            {
                listener.Start();
                _ = ServeAsync(listener);
                return port;
            }
            catch (HttpListenerException) when (attempt < 2)
            {
                listener.Close();
            }
            catch
            {
                listener.Close();
                throw;
            }
        }
    }

    private static async Task ServeAsync(HttpListener listener)
    {
        while (listener.IsListening)
        {
            HttpListenerContext request;
            try
            {
                request = await listener.GetContextAsync().ConfigureAwait(false);
            }
            catch (HttpListenerException)
            {
                return;
            }

            _ = RespondAsync(request);
        }
    }

    private static async Task RespondAsync(HttpListenerContext request)
    {
        using var response = request.Response;
        if (!Media.TryGetValue(request.Request.Url?.AbsolutePath.TrimStart('/') ?? "", out var sample))
        {
            response.StatusCode = (int)HttpStatusCode.NotFound;
            return;
        }

        using var stream = typeof(StreamExamples).Assembly.GetManifestResourceStream(
            $"SkyCD.MotionDetector.StreamExamples.{sample.Asset}");
        if (stream is null)
        {
            response.StatusCode = (int)HttpStatusCode.NotFound;
            return;
        }

        response.ContentType = sample.ContentType;
        response.ContentLength64 = stream.Length;
        try
        {
            await stream.CopyToAsync(response.OutputStream).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is IOException or HttpListenerException)
        {
            // The preview can disconnect while changing sources.
        }
    }
}
