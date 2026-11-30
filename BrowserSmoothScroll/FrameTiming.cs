using System.Diagnostics;
using System.Globalization;

namespace BrowserSmoothScroll;

/// <summary>
/// Frame-timing analysis over the service's debug tick log.
///
/// The log records one line per animation frame, so it is a real record of what the pump
/// delivered. These metrics turn that into the numbers that predict how smooth a scroll
/// looks on a high-refresh display: the frame interval distribution (not just its mean),
/// how far the per-frame step wanders, and whether that wander is a smooth curve or a
/// saw-tooth caused by re-quantising a curve onto integer pixels.
/// </summary>
internal static class FrameTiming
{
    public sealed class Report
    {
        public int Frames { get; init; }
        public int Events { get; init; }
        public double EventHz { get; init; }
        public double IntervalMeanMs { get; init; }
        public double IntervalSdMs { get; init; }
        public double IntervalMaxMs { get; init; }
        public double IntervalP95Ms { get; init; }
        public int StallsOverTwoTicks { get; init; }
        public double StepMeanPx { get; init; }
        public double StepSdPx { get; init; }
        public double StepMaxPx { get; init; }
        public double StepJumpP95Px { get; init; }
        public double OnGridRatio { get; init; }
        // 1.0 = perfectly smooth velocity profile, 0 = pure saw-tooth.
        public double RampSmoothness { get; init; }
        public double SmoothnessScore { get; init; }
        public string Verdict { get; init; } = "";
        public double StreamSmoothness { get; set; }
        public double StreamHz { get; set; }
        public double StreamGapSdMs { get; set; }
    }

    public static Report Analyze(
        IReadOnlyList<(long Ticks, int OutV, int OutH)> frames,
        int targetTickMs,
        int events,
        IReadOnlyList<(long Ticks, int Delta)>? injected = null)
    {
        if (frames.Count < 3)
        {
            return new Report { Frames = frames.Count, Events = events };
        }

        var intervals = new List<double>(frames.Count);
        var stalls = 0;
        for (var i = 1; i < frames.Count; i++)
        {
            var ms = (frames[i].Ticks - frames[i - 1].Ticks) / (double)Stopwatch.Frequency * 1000.0;
            intervals.Add(ms);
            if (ms > targetTickMs * 2)
            {
                stalls++;
            }
        }

        var steps = new List<double>(frames.Count);
        foreach (var frame in frames)
        {
            var step = Math.Abs(frame.OutV) + Math.Abs(frame.OutH);
            if (step > 0)
            {
                steps.Add(step);
            }
        }

        var jumps = new List<double>(steps.Count);
        for (var i = 1; i < steps.Count; i++)
        {
            jumps.Add(Math.Abs(steps[i] - steps[i - 1]));
        }

        var secondDiffs = new List<double>(steps.Count);
        for (var i = 2; i < steps.Count; i++)
        {
            secondDiffs.Add(Math.Abs((steps[i] - steps[i - 1]) - (steps[i - 1] - steps[i - 2])));
        }

        var meanInterval = intervals.Average();
        var sdInterval = StdDev(intervals, meanInterval);
        var sortedIntervals = intervals.OrderBy(static v => v).ToArray();
        var meanStep = steps.Count > 0 ? steps.Average() : 0;
        var sdStep = steps.Count > 1 ? StdDev(steps, meanStep) : 0;
        var sortedJumps = jumps.OrderBy(static v => v).ToArray();
        var jumpP95 = sortedJumps.Length > 0 ? Percentile(sortedJumps, 0.95) : 0;

        // Second difference relative to the mean step: small means the step signal is a
        // smooth ramp; large means alternating step sizes, which reads as judder.
        var secondDiffMean = secondDiffs.Count > 0 ? secondDiffs.Average() : 0;
        var rampSmoothness = meanStep > 0 ? Math.Clamp(1.0 - (secondDiffMean / meanStep), 0.0, 1.0) : 1.0;

        var onGrid = intervals.Count(ms => Math.Abs(ms - targetTickMs) <= targetTickMs * 0.5);
        var onGridRatio = intervals.Count == 0 ? 0 : onGrid / (double)intervals.Count;

        // The window scrolls on the injected wheel stream, so the stream is what the user
        // sees; the pump metrics only explain why the stream looks the way it does.
        var (injectedSmoothness, injectedHz, injectedJitter) =
            AnalyzeStream(injected ?? Array.Empty<(long Ticks, int Delta)>());

        // A stalled pump only matters if it starves the stream, so it is weighted far below
        // the stream's own evenness.
        var streamPenalty = Math.Min(50, (1.0 - injectedSmoothness) * 90.0);
        var stallPenalty = Math.Min(20, stalls * 5.0);
        _ = jumpP95;
        _ = rampSmoothness;
        var intervalPenalty = Math.Min(10, sdInterval * 2.5);
        var score = Math.Max(0, 100 - streamPenalty - stallPenalty - intervalPenalty);

        var report = new Report
        {
            Frames = frames.Count,
            Events = events,
            EventHz = events,
            IntervalMeanMs = Round(meanInterval),
            IntervalSdMs = Round(sdInterval),
            IntervalMaxMs = Round(sortedIntervals[^1]),
            IntervalP95Ms = Round(Percentile(sortedIntervals, 0.95)),
            StallsOverTwoTicks = stalls,
            StepMeanPx = Round(meanStep),
            StepSdPx = Round(sdStep),
            StepMaxPx = Round(steps.Count > 0 ? steps.Max() : 0),
            StepJumpP95Px = Round(jumpP95),
            OnGridRatio = Round(onGridRatio),
            RampSmoothness = Round(rampSmoothness),
            SmoothnessScore = Round(score),
            Verdict = score >= 95 ? "smooth" : score >= 85 ? "acceptable" : score >= 70 ? "visible judder" : "rough"
        };

        report.StreamSmoothness = Round(injectedSmoothness);
        report.StreamHz = Round(injectedHz);
        report.StreamGapSdMs = Round(injectedJitter);
        return report;
    }

    /// <summary>
    /// Evenness of the wheel stream the window actually receives: the mean size of the
    /// frame-to-frame change in emitted units, relative to the mean unit size. 1.0 means every
    /// emit changed by the same amount (a smooth glide); low values mean a saw-tooth.
    /// </summary>
    public static (double Smoothness, double Hz, double GapSdMs) AnalyzeStream(
        IReadOnlyList<(long Ticks, int Delta)> injected)
    {
        if (injected.Count <= 3)
        {
            return (1.0, 0, 0);
        }

        var mags = injected.Select(p => (double)Math.Abs(p.Delta)).Where(m => m > 0).ToArray();
        if (mags.Length < 3)
        {
            return (1.0, 0, 0);
        }

        var deltas = new List<double>(mags.Length);
        for (var i = 1; i < mags.Length; i++)
        {
            deltas.Add(Math.Abs(mags[i] - mags[i - 1]));
        }

        var magMean = mags.Average();
        var smoothness = magMean > 0 ? Math.Clamp(1.0 - (deltas.Average() / magMean), 0.0, 1.0) : 1.0;

        var span = (injected[^1].Ticks - injected[0].Ticks) / (double)Stopwatch.Frequency;
        var hz = span > 0 ? mags.Length / span : 0;

        var gaps = new List<double>(injected.Count);
        for (var i = 1; i < injected.Count; i++)
        {
            gaps.Add((injected[i].Ticks - injected[i - 1].Ticks) / (double)Stopwatch.Frequency * 1000.0);
        }

        var gapSd = gaps.Count > 1 ? StdDev(gaps, gaps.Average()) : 0;
        return (smoothness, hz, gapSd);
    }

    private static double Percentile(double[] sorted, double fraction)
    {
        if (sorted.Length == 0)
        {
            return 0;
        }

        var index = (int)Math.Floor((sorted.Length - 1) * fraction);
        return sorted[Math.Clamp(index, 0, sorted.Length - 1)];
    }

    private static double StdDev(IReadOnlyList<double> values, double mean)
    {
        if (values.Count < 2)
        {
            return 0;
        }

        var variance = values.Sum(v => (v - mean) * (v - mean)) / (values.Count - 1);
        return Math.Sqrt(variance);
    }

    private static double Round(double value) => Math.Round(value, 2);
}
