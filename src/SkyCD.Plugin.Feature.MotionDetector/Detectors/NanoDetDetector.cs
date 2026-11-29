using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using OpenCvSharp;
using OpenCvSharp.Dnn;

namespace SkyCD.Plugin.Feature.MotionDetector.Detectors;

/// <summary>Runs the bundled COCO NanoDet model and optionally tracks general objects across frames.</summary>
internal sealed class NanoDetDetector : IMotionDetector
{
    private const int InputSize = 416;
    private const int ClassCount = 80;
    private const int RegressionBins = 8;
    private const int MaximumCandidates = 256;
    private static readonly int[] Strides = [8, 16, 32, 64];
    private static readonly Lazy<byte[]> Model = new(ReadModel);
    private readonly Net net;
    private readonly string[] outputs;
    private readonly float minimumConfidence;
    private readonly RegionMotionTracker? tracker;

    public NanoDetDetector(string id, DetectorParameters parameters)
    {
        Id = id;
        minimumConfidence = (float)(parameters.Get("confidencePercent", 35, 5, 95) / 100);
        if (id == DetectorCatalog.ObjectTracking)
        {
            tracker = new RegionMotionTracker(parameters.Get("movementPixels", 5, 1, 100));
        }

        net = Net.ReadNetFromONNX(Model.Value)
              ?? throw new InvalidDataException("OpenCV could not load the bundled NanoDet model.");
        outputs = net.GetUnconnectedOutLayersNames().OfType<string>().ToArray();
    }

    public string Id { get; }

    public DetectionOutcome Process(Mat frame, Mat gray)
    {
        var scale = InputSize / (double)Math.Max(frame.Width, frame.Height);
        var width = Math.Max(1, (int)Math.Round(frame.Width * scale));
        var height = Math.Max(1, (int)Math.Round(frame.Height * scale));
        var xOffset = (InputSize - width) / 2;
        var yOffset = (InputSize - height) / 2;

        using var input = new Mat(InputSize, InputSize, MatType.CV_8UC3, Scalar.All(0));
        using var content = new Mat(input, new Rect(xOffset, yOffset, width, height));
        Cv2.Resize(frame, content, new Size(width, height), interpolation: InterpolationFlags.Area);

        using var blob = CvDnn.BlobFromImage(input, 1.0 / 57.6, new Size(InputSize, InputSize),
            new Scalar(103.53, 116.28, 123.675));
        net.SetInput(blob);
        var predictions = outputs.Select(_ => new Mat()).ToArray();
        try
        {
            net.Forward(predictions, outputs);
            var regions = Decode(predictions, frame.Size(), scale, xOffset, yOffset);
            if (tracker is not null)
            {
                return tracker.Update(regions.Select(region => (region.Bounds, region.ClassId)), frame.Size());
            }

            return new DetectionOutcome(regions.Count > 0,
                regions.Count > 0 ? regions[0].Confidence : 0, regions.Select(region => region.Bounds).ToArray());
        }
        finally
        {
            foreach (var prediction in predictions)
            {
                prediction.Dispose();
            }
        }
    }

    private List<Candidate> Decode(Mat[] predictions, Size frameSize, double scale, int xOffset, int yOffset)
    {
        var candidates = new List<Candidate>();
        foreach (var stride in Strides)
        {
            var side = InputSize / stride;
            var anchors = side * side;
            var scores = FindPrediction(predictions, anchors, ClassCount);
            var offsets = FindPrediction(predictions, anchors, RegressionBins * 4);
            if (scores is null || offsets is null)
            {
                continue;
            }

            for (var anchor = 0; anchor < anchors; anchor++)
            {
                var row = scores.AsSpan(anchor * ClassCount, ClassCount);
                var classId = 0;
                for (var index = 1; index < row.Length; index++)
                {
                    if (row[index] > row[classId])
                    {
                        classId = index;
                    }
                }

                var confidence = row[classId];
                if (confidence < minimumConfidence || (tracker is null && !IsPersonOrVehicle(classId)))
                {
                    continue;
                }

                var distances = offsets.AsSpan(anchor * RegressionBins * 4, RegressionBins * 4);
                var centerX = (anchor % side) * stride + (stride - 1) / 2.0 - xOffset;
                var centerY = (anchor / side) * stride + (stride - 1) / 2.0 - yOffset;
                var left = Pixel((centerX - Distance(distances, 0) * stride) / scale, frameSize.Width);
                var top = Pixel((centerY - Distance(distances, 1) * stride) / scale, frameSize.Height);
                var right = Pixel((centerX + Distance(distances, 2) * stride) / scale, frameSize.Width);
                var bottom = Pixel((centerY + Distance(distances, 3) * stride) / scale, frameSize.Height);
                if (right > left && bottom > top)
                {
                    candidates.Add(new Candidate(new Rect(left, top, right - left, bottom - top), classId, confidence));
                }
            }
        }

        var selected = new List<Candidate>();
        foreach (var group in candidates.OrderByDescending(item => item.Confidence).Take(MaximumCandidates)
                     .GroupBy(candidate => candidate.ClassId))
        {
            var byClass = group.ToArray();
            CvDnn.NMSBoxes(byClass.Select(candidate => candidate.Bounds),
                byClass.Select(candidate => candidate.Confidence), minimumConfidence, 0.6f, out var kept);
            selected.AddRange(kept.Select(index => byClass[index]));
        }

        selected.Sort((left, right) => right.Confidence.CompareTo(left.Confidence));
        return selected;
    }

    private static float[]? FindPrediction(IEnumerable<Mat> predictions, int anchors, int values)
    {
        var prediction = predictions.FirstOrDefault(item => item.Total() == (long)anchors * values);
        if (prediction is null)
        {
            return null;
        }

        using var rows = prediction.Reshape(1, anchors);
        return rows.GetArray(out float[] data) ? data : null;
    }

    private static double Distance(ReadOnlySpan<float> row, int side)
    {
        var bins = row.Slice(side * RegressionBins, RegressionBins);
        var sum = 0.0;
        var weighted = 0.0;
        for (var index = 0; index < bins.Length; index++)
        {
            var probability = Math.Exp(bins[index]);
            sum += probability;
            weighted += index * probability;
        }

        return weighted / sum;
    }

    private static int Pixel(double value, int limit) => Math.Clamp((int)Math.Round(value), 0, limit);

    // COCO class order: person, bicycle, car, motorcycle, airplane, bus, train, truck, boat.
    private static bool IsPersonOrVehicle(int classId) => classId is >= 0 and <= 8;

    private static byte[] ReadModel()
    {
        using var stream = typeof(NanoDetDetector).Assembly.GetManifestResourceStream("SkyCD.MotionDetector.NanoDet.onnx")
                           ?? throw new InvalidOperationException("The NanoDet model resource is missing.");
        using var bytes = new MemoryStream();
        stream.CopyTo(bytes);
        return bytes.ToArray();
    }

    public void Dispose() => net.Dispose();

    private sealed record Candidate(Rect Bounds, int ClassId, float Confidence);
}
