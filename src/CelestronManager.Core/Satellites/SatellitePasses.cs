using CelestronManager.Core.Astronomy;
using CelestronManager.Core.Tracking;

namespace CelestronManager.Core.Satellites;

/// <summary>One pass of a satellite over the observer, from when it rises above the altitude limit until it sets below it.</summary>
public sealed record SatellitePass(
    SatelliteTarget Satellite,
    DateTime StartUtc,
    double StartAzDeg,
    DateTime PeakUtc,
    double PeakAltDeg,
    double PeakAzDeg,
    DateTime EndUtc,
    double EndAzDeg,
    /// <summary>When it is sunlit against a dark sky (Sun below -6°), so it can be seen; null if never.</summary>
    DateTime? VisibleFromUtc,
    DateTime? VisibleToUtc,
    FollowAssessment Follow,
    /// <summary>How bright it gets while visible (smaller is brighter); null if never visible or not worked out.</summary>
    double? PeakMagnitude = null,
    /// <summary>The magnitude rests on a guessed standard magnitude (from its size or kind), not a measured one.</summary>
    bool MagnitudeEstimated = false)
{
    public TimeSpan Duration => EndUtc - StartUtc;
    public bool IsVisible => VisibleFromUtc is not null;
}

/// <summary>Finds when satellites pass over.</summary>
public static class SatellitePasses
{
    private static readonly TimeSpan CoarseStep = TimeSpan.FromSeconds(30);

    /// <summary>
    /// Passes between <paramref name="fromUtc"/> and <paramref name="toUtc"/> that climb above
    /// <paramref name="limits"/>' lowest altitude. A pass already under way at the start is included.
    /// With <paramref name="standardMag"/>, each pass also says how bright it gets.
    /// </summary>
    public static List<SatellitePass> Find(SatelliteTarget sat, DateTime fromUtc, DateTime toUtc, FollowLimits limits,
        StandardMagnitude? standardMag = null)
    {
        var passes = new List<SatellitePass>();
        double minAlt = limits.MinAltDeg;
        double Alt(DateTime t) => sat.LookAt(t)?.AltDeg ?? double.NaN;

        double prev = Alt(fromUtc);
        if (double.IsNaN(prev)) return passes;
        DateTime? start = prev >= minAlt ? fromUtc : null;
        // A pass that starts before the end is followed to its end (low orbits are up for minutes, not hours).
        var hardEnd = toUtc + TimeSpan.FromMinutes(30);
        for (var t = fromUtc + CoarseStep; t <= hardEnd && (t <= toUtc + CoarseStep || start is not null); t += CoarseStep)
        {
            double alt = Alt(t);
            if (double.IsNaN(alt)) break;
            if (start is null && alt >= minAlt)
            {
                start = Crossing(Alt, t - CoarseStep, t, minAlt, rising: true);
            }
            else if (start is { } s && alt < minAlt)
            {
                var end = Crossing(Alt, t - CoarseStep, t, minAlt, rising: false);
                if (end > s) passes.Add(Build(sat, s, end, limits, standardMag));
                start = null;
            }
            prev = alt;
        }
        return passes;
    }

    /// <summary>Narrows down when the altitude crosses <paramref name="level"/> between two times (to a fraction of a second).</summary>
    private static DateTime Crossing(Func<DateTime, double> alt, DateTime a, DateTime b, double level, bool rising)
    {
        for (int i = 0; i < 20 && (b - a).TotalSeconds > 0.2; i++)
        {
            var mid = a + (b - a) / 2;
            bool above = alt(mid) >= level;
            if (above == rising) b = mid; else a = mid;
        }
        return rising ? b : a;
    }

    private static SatellitePass Build(SatelliteTarget sat, DateTime start, DateTime end, FollowLimits limits, StandardMagnitude? standardMag)
    {
        // Sample every two seconds: the peak, when it is visible and how much can be followed.
        var step = TimeSpan.FromSeconds(2);
        var path = new List<PathPoint>();
        for (var t = start; t <= end; t += step)
            if (FollowPlanner.PointAt(sat, t, limits) is { } p) path.Add(p);
        if (path.Count == 0 || path[^1].Utc < end)
            if (FollowPlanner.PointAt(sat, end, limits) is { } last) path.Add(last);

        var peak = path.MaxBy(p => p.Look.AltDeg)!;
        DateTime? visibleFrom = null, visibleTo = null;
        double? brightest = null;
        for (int i = 0; i < path.Count; i += 5) // every 10 s
        {
            var t = path[i].Utc;
            if (!IsDarkEnough(sat.Site, t) || !sat.IsSunlit(t)) continue;
            visibleFrom ??= t;
            visibleTo = t;
            if (standardMag is { } sm && SatelliteBrightness.MagnitudeAt(sat, sm.Value, t) is { } m && (brightest is null || m < brightest))
                brightest = m;
        }
        var startLook = path[0].Look;
        var endLook = path[^1].Look;
        return new SatellitePass(sat, start, startLook.AzDeg, peak.Utc, peak.Look.AltDeg, peak.Look.AzDeg, end, endLook.AzDeg,
            visibleFrom, visibleTo, FollowPlanner.Summarise(path, step, limits),
            brightest, standardMag?.Estimated ?? false);
    }

    /// <summary>The Sun is low enough (below -6°) for a sunlit satellite to stand out.</summary>
    public static bool IsDarkEnough(ObserverLocation site, DateTime utc) =>
        new Catalog.SolarSystemObject(SolarSystemBody.Sun).GetHorizontal(utc, site).AltDeg < -6;
}
