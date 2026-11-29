using System.Linq;
using OpenCvSharp;

namespace SkyCD.Plugin.Feature.MotionDetector.Detectors;

/// <summary>Tracks connected foreground blobs after background subtraction.</summary>
internal sealed class BlobTrackingDetector(DetectorParameters parameters) : IMotionDetector
{
    private readonly Mog2Detector foreground = new(parameters);
    private readonly RegionMotionTracker tracker = new(parameters.Get("movementPixels", 5, 1, 100));
    private Size frameSize;

    public string Id => DetectorCatalog.BlobTracking;

    public DetectionOutcome Process(Mat frame, Mat gray)
    {
        var updatedSize = gray.Size();
        var outcome = foreground.Process(frame, gray);
        if (frameSize != updatedSize)
        {
            frameSize = updatedSize;
            return tracker.Update([], frameSize);
        }

        return tracker.Update(outcome.Regions.Select(region => (region, 0)), frameSize);
    }

    public void Dispose() => foreground.Dispose();
}
