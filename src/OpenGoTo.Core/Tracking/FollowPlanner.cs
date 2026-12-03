using System.Globalization;
using OpenGoTo.Core.Astronomy;
using OpenGoTo.Core.Horizon;

namespace OpenGoTo.Core.Tracking;

/// <summary>What limits following: how fast the mount can turn, the GoTo altitude limits, the skyline and the Sun.</summary>
/// <param name="BelowHorizonOk">
/// Down to <paramref name="MinAltDeg"/> even below the horizon: for something on the ground or the water
/// that the user is pointing at, seen from higher up.
/// </param>
/// <param name="Sun">Keeps the telescope away from the Sun; null when a solar filter is fitted (Sun protection off).</param>
public sealed record FollowLimits(double MaxRateDegPerSec, double MinAltDeg, double MaxAltDeg, HorizonProfile? Skyline = null, bool BelowHorizonOk = false, SunGuard? Sun = null)
{
    public const double DefaultMaxRateDegPerSec = 3.0;
}

/// <summary>Where the Sun is at a time, and how close to it the telescope may be pointed while it is up.</summary>
public sealed record SunGuard(Func<DateTime, HorizontalCoordinates> SunAt, double AvoidDeg)
{
    /// <summary>How far a position is from the Sun if that is too close (the Sun up and within <see cref="AvoidDeg"/>), else null.</summary>
    public double? TooClose(HorizontalCoordinates position, DateTime utc)
    {
        var sun = SunAt(utc);
        if (sun.AltDeg <= -1) return null;
        double sep = position.SeparationTo(sun);
        return sep < AvoidDeg ? sep : null;
    }
}

/// <summary>Why the telescope can't follow at a moment, best first.</summary>
public enum FollowIssue
{
    None,
    /// <summary>Turning faster than the mount can, usually when passing close overhead (an alt-az mount has to swing round in azimuth).</summary>
    TooFast,
    /// <summary>Higher than the highest GoTo altitude.</summary>
    TooHigh,
    BehindSkyline,
    /// <summary>Below the lowest GoTo altitude.</summary>
    TooLow,
    BelowHorizon,
    /// <summary>No position (no data, or the orbit model failed).</summary>
    Unknown,
}

/// <summary>One moment on a target's path across the sky, with the axis speeds it needs.</summary>
public sealed record PathPoint(DateTime Utc, LookAngles Look, double AzRateDegPerSec, double AltRateDegPerSec, FollowIssue Issue)
{
    /// <summary>The faster of the two axis speeds needed.</summary>
    public double RateDegPerSec => Math.Max(Math.Abs(AzRateDegPerSec), Math.Abs(AltRateDegPerSec));

    /// <summary>How fast it moves across the sky (not the same as the axis speeds near the zenith).</summary>
    public double SkyRateDegPerSec => Math.Sqrt(AltRateDegPerSec * AltRateDegPerSec +
                                                Math.Pow(AzRateDegPerSec * AstroMath.CosD(Look.AltDeg), 2));
}

/// <summary>How much of a stretch of a path the telescope can follow.</summary>
public sealed record FollowAssessment(
    IReadOnlyList<PathPoint> Path,
    /// <summary>Time inside the altitude limits and clear of the skyline (whether or not too fast).</summary>
    TimeSpan InView,
    /// <summary>Time that can actually be followed.</summary>
    TimeSpan Followable,
    DateTime? FirstFollowableUtc,
    /// <summary>Fastest axis speed needed while in view.</summary>
    double PeakRateDegPerSec,
    /// <summary>Time in view lost because it moves too fast (mostly near the zenith).</summary>
    TimeSpan TooFast,
    /// <summary>Time in view above the highest GoTo altitude.</summary>
    TimeSpan TooHigh,
    double MaxRateDegPerSec)
{
    public bool FollowableNow => Path.Count > 0 && Path[0].Issue == FollowIssue.None;
    public bool EverInView => InView > TimeSpan.Zero;
    public bool FullyFollowable => EverInView && Followable >= InView - TimeSpan.FromSeconds(1);
}

/// <summary>
/// Works out whether an alt-az mount can follow a moving target: samples its path and the axis
/// speeds it needs. Near the zenith the azimuth axis has to swing round much faster than the target
/// moves across the sky (the "keyhole"), which is usually what makes a high pass too fast.
/// </summary>
public static class FollowPlanner
{
    public static FollowIssue IssueAt(LookAngles look, double rateDegPerSec, FollowLimits limits)
    {
        if (look.AltDeg < 0 && !limits.BelowHorizonOk) return FollowIssue.BelowHorizon;
        if (look.AltDeg < limits.MinAltDeg) return FollowIssue.TooLow;
        if (limits.Skyline is { IsEmpty: false } sky && look.AltDeg < sky.AltitudeAt(look.AzDeg)) return FollowIssue.BehindSkyline;
        if (look.AltDeg > limits.MaxAltDeg) return FollowIssue.TooHigh;
        if (rateDegPerSec > limits.MaxRateDegPerSec) return FollowIssue.TooFast;
        return FollowIssue.None;
    }

    /// <summary>The axis speeds (°/s) needed at a time, from positions half a second either side.</summary>
    public static (double Az, double Alt)? RatesAt(IMovingTarget target, DateTime utc)
    {
        const double h = 0.5;
        if (target.LookAt(utc.AddSeconds(-h)) is not { } a || target.LookAt(utc.AddSeconds(h)) is not { } b) return null;
        return (AstroMath.Normalize180(b.AzDeg - a.AzDeg) / (2 * h), (b.AltDeg - a.AltDeg) / (2 * h));
    }

    public static PathPoint? PointAt(IMovingTarget target, DateTime utc, FollowLimits limits)
    {
        if (target.LookAt(utc) is not { } look) return null;
        var (az, alt) = RatesAt(target, utc) ?? (0, 0);
        double rate = Math.Max(Math.Abs(az), Math.Abs(alt));
        return new PathPoint(utc, look, az, alt, IssueAt(look, rate, limits));
    }

    /// <summary>Samples the path from <paramref name="from"/> to <paramref name="to"/> and sums up what can be followed.</summary>
    public static FollowAssessment Assess(IMovingTarget target, DateTime from, DateTime to, TimeSpan step, FollowLimits limits)
    {
        var path = new List<PathPoint>();
        for (var t = from; t <= to; t += step)
        {
            if (PointAt(target, t, limits) is { } p) path.Add(p);
        }
        return Summarise(path, step, limits);
    }

    public static FollowAssessment Summarise(IReadOnlyList<PathPoint> path, TimeSpan step, FollowLimits limits)
    {
        TimeSpan inView = TimeSpan.Zero, followable = TimeSpan.Zero, tooFast = TimeSpan.Zero, tooHigh = TimeSpan.Zero;
        DateTime? first = null;
        double peak = 0;
        foreach (var p in path)
        {
            bool visible = p.Issue is FollowIssue.None or FollowIssue.TooFast or FollowIssue.TooHigh;
            if (!visible) continue;
            inView += step;
            // Above the highest GoTo altitude the telescope waits at the limit, so the speed there doesn't count.
            if (p.Issue != FollowIssue.TooHigh) peak = Math.Max(peak, p.RateDegPerSec);
            switch (p.Issue)
            {
                case FollowIssue.None:
                    followable += step;
                    first ??= p.Utc;
                    break;
                case FollowIssue.TooFast: tooFast += step; break;
                case FollowIssue.TooHigh: tooHigh += step; break;
            }
        }
        return new FollowAssessment(path, inView, followable, first, peak, tooFast, tooHigh, limits.MaxRateDegPerSec);
    }

    /// <summary>One line on how well a whole pass (or the next few minutes) can be followed.</summary>
    public static string Describe(FollowAssessment a)
    {
        var c = CultureInfo.InvariantCulture;
        if (!a.EverInView) return "Never comes into view (below your altitude limit or behind the skyline).";
        string peak = a.PeakRateDegPerSec.ToString(a.PeakRateDegPerSec < 10 ? "0.0" : "0", c);
        if (a.FullyFollowable) return $"Can follow all of it (fastest {peak}°/s).";
        var parts = new List<string>();
        if (a.TooFast > TimeSpan.Zero)
            parts.Add($"too fast for {Duration(a.TooFast)} (needs up to {peak}°/s, the limit is {a.MaxRateDegPerSec.ToString("0.#", c)}°/s)");
        if (a.TooHigh > TimeSpan.Zero)
            parts.Add($"above the highest GoTo altitude for {Duration(a.TooHigh)}");
        string lost = string.Join("; ", parts);
        return a.Followable <= TimeSpan.Zero
            ? $"Can't follow: {lost}."
            : $"Can follow {Duration(a.Followable)} of {Duration(a.InView)}: {lost}.";
    }

    public static string Duration(TimeSpan t) =>
        t.TotalSeconds < 90 ? $"{Math.Round(t.TotalSeconds):0} s"
        : t.TotalMinutes < 90 ? $"{(int)t.TotalMinutes} min {t.Seconds:00} s"
        : $"{t.TotalHours:0.#} h";

    /// <summary>A short label for an issue, e.g. for a table.</summary>
    public static string Label(FollowIssue issue) => issue switch
    {
        FollowIssue.None => "Can follow",
        FollowIssue.TooFast => "Too fast",
        FollowIssue.TooHigh => "Too high",
        FollowIssue.BehindSkyline => "Behind skyline",
        FollowIssue.TooLow => "Too low",
        FollowIssue.BelowHorizon => "Below horizon",
        _ => "No position",
    };
}
