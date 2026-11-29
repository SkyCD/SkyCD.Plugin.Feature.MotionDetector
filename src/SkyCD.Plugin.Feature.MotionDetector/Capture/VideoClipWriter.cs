using System;
using System.IO;
using OpenCvSharp;
using SkyCD.Plugin.Feature.MotionDetector.Models;

namespace SkyCD.Plugin.Feature.MotionDetector.Capture;

internal sealed class VideoClipWriter : IDisposable
{
    private readonly string target;
    private readonly AviClipWriter? avi;
    private readonly Mp4ClipWriter? mp4;
    private bool completed;

    public VideoClipWriter(string directory, DateTimeOffset captured, CaptureOutputSettings settings, Size size,
        double fps, string? sourceId = null, string? sourceUrl = null,
        (double Latitude, double Longitude)? coordinates = null)
    {
        target = FrameWriter.CreateTargetPath(directory, captured, settings.Extension, sourceId);
        TemporaryPath = Path.ChangeExtension(target, ".tmp");
        var metadata = new CaptureFileMetadata(captured, sourceUrl, coordinates);
        using (File.Open(TemporaryPath, FileMode.CreateNew, FileAccess.Write))
        {
        }
        try
        {
            if (settings.Format == CaptureOutputFormat.AVI)
            {
                avi = new AviClipWriter(TemporaryPath, size, fps, metadata);
            }
            else
            {
                mp4 = new Mp4ClipWriter(TemporaryPath, size, fps, metadata);
            }
        }
        catch
        {
            DeleteTemporary();
            throw;
        }
    }

    public string TemporaryPath { get; }

    public void Write(Mat frame)
    {
        if (avi is not null)
        {
            avi.Write(frame);
        }
        else
        {
            mp4!.Write(frame);
        }
    }

    public string Complete()
    {
        if (avi is not null)
        {
            avi.Complete();
        }
        else
        {
            mp4!.Complete();
        }
        File.Move(TemporaryPath, target);
        completed = true;
        return target;
    }

    public void Dispose()
    {
        try
        {
            avi?.Dispose();
            mp4?.Dispose();
        }
        finally
        {
            if (!completed)
            {
                DeleteTemporary();
            }
        }
    }

    private void DeleteTemporary()
    {
        try { File.Delete(TemporaryPath); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}
