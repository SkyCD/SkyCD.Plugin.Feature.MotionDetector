using OpenCvSharp;

namespace SkyCD.Plugin.Feature.MotionDetector.Detectors;

/// <summary>Measures changes between cleaned foreground silhouettes in consecutive frames.</summary>
internal sealed class SilhouetteDetector(DetectorParameters parameters) : IMotionDetector
{
    private readonly BackgroundSubtractorMOG2 subtractor = BackgroundSubtractorMOG2.Create(detectShadows: false);
    private readonly Mat mask = new();
    private readonly Mat previous = new();
    private readonly Mat difference = new();
    private readonly Mat kernel = Cv2.GetStructuringElement(MorphShapes.Ellipse, new Size(5, 5));
    private readonly double minimumArea = parameters.Get("minAreaPercent", 0.2, 0, 100);

    public string Id => DetectorCatalog.Silhouette;

    public DetectionOutcome Process(Mat frame, Mat gray)
    {
        subtractor.Apply(gray, mask, 0.01);
        Cv2.MorphologyEx(mask, mask, MorphTypes.Open, kernel);
        Cv2.MorphologyEx(mask, mask, MorphTypes.Close, kernel);
        if (previous.Empty() || previous.Size() != mask.Size())
        {
            previous.Create(mask.Size(), MatType.CV_8UC1);
            previous.SetTo(Scalar.All(0));
            return new DetectionOutcome(false, 0, []);
        }

        Cv2.Absdiff(mask, previous, difference);
        mask.CopyTo(previous);
        return DetectionRegions.FromMask(difference, minimumArea);
    }

    public void Dispose()
    {
        subtractor.Dispose();
        mask.Dispose();
        previous.Dispose();
        difference.Dispose();
        kernel.Dispose();
    }
}
