namespace SkyCD.Plugin.Feature.MotionDetector.Exceptions;

public sealed class MotionDetectorLocalizationException(string detail)
    : System.InvalidOperationException($"Motion detector localization error: {detail}.");
