using System;
using System.Collections.Generic;
using System.Linq;
using OpenCvSharp;

namespace SkyCD.Plugin.Feature.MotionDetector.Detectors;

/// <summary>Associates nearby same-class regions across frames and reports their displacement.</summary>
internal sealed class RegionMotionTracker(double minimumMovement)
{
    private const int MaxTracks = 32;
    private const int MaxMissedFrames = 2;
    private List<Track> tracks = [];
    private Size trackedSize;

    public DetectionOutcome Update(IEnumerable<(Rect Bounds, int ClassId)> regions, Size frameSize)
    {
        if (trackedSize != frameSize)
        {
            trackedSize = frameSize;
            tracks.Clear();
        }

        var next = new List<Track>();
        var moving = new List<Rect>();
        foreach (var (bounds, classId) in regions.Take(MaxTracks))
        {
            var limit = Math.Max(minimumMovement * 2, Math.Max(bounds.Width, bounds.Height) / 2.0);
            var bestDistance = limit;
            var match = -1;
            for (var index = 0; index < tracks.Count; index++)
            {
                var candidate = tracks[index];
                if (candidate.ClassId != classId)
                {
                    continue;
                }

                var distance = Distance(candidate.Bounds, bounds);
                if (distance < bestDistance)
                {
                    match = index;
                    bestDistance = distance;
                }
            }

            if (match >= 0)
            {
                var previous = tracks[match];
                tracks.RemoveAt(match);
                if (Distance(previous.Reference, bounds) >= minimumMovement)
                {
                    moving.Add(bounds);
                    next.Add(new Track(bounds, bounds, classId, 0));
                    continue;
                }

                next.Add(previous with { Bounds = bounds, MissedFrames = 0 });
            }
            else
            {
                next.Add(new Track(bounds, bounds, classId, 0));
            }
        }

        next.AddRange(tracks.Where(track => track.MissedFrames < MaxMissedFrames)
            .Select(track => track with { MissedFrames = track.MissedFrames + 1 })
            .Take(MaxTracks - next.Count));
        tracks = next;
        var area = moving.Sum(region => region.Width * (long)region.Height);
        var score = Math.Min(1, area / (double)(frameSize.Width * (long)frameSize.Height));
        return new DetectionOutcome(moving.Count > 0, score, moving);
    }

    private static double Distance(Rect left, Rect right)
    {
        var dx = left.X - right.X + (left.Width - right.Width) / 2.0;
        var dy = left.Y - right.Y + (left.Height - right.Height) / 2.0;
        return Math.Sqrt(dx * dx + dy * dy);
    }

    private sealed record Track(Rect Bounds, Rect Reference, int ClassId, int MissedFrames);
}
