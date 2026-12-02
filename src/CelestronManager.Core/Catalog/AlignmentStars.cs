using CelestronManager.Core.Astronomy;
using CelestronManager.Core.Horizon;

namespace CelestronManager.Core.Catalog;

/// <summary>Bright stars and planets that make good alignment targets, and which one to try next.</summary>
public static class AlignmentStars
{
    public const double MinAltitudeDeg = 20;
    public const double MaxAltitudeDeg = 75;

    /// <summary>A candidate must stand at least this far above the skyline, so it is clear of the treetops.</summary>
    public const double SkylineClearanceDeg = 3;

    /// <summary>
    /// Named stars brighter than magnitude 2.2 and the bright planets between 20° and 75° altitude, brightest first.
    /// With a <paramref name="horizon"/>, stars behind or just above the skyline are left out.
    /// </summary>
    public static IReadOnlyList<VisibleObject> Candidates(ObjectCatalog catalog, ObserverLocation site, DateTime utc, int max = 20, HorizonProfile? horizon = null) =>
        catalog.Objects
            .OfType<FixedObject>()
            .Where(o => o.Kind == ObjectKind.Star && o.Magnitude < 2.2 && !o.Name.StartsWith("HR", StringComparison.Ordinal))
            .Select(o => TonightPlanner.Evaluate(o, site, utc, MinAltitudeDeg))
            .Concat(catalog.Objects.OfType<SolarSystemObject>()
                .Where(p => p.Body is SolarSystemBody.Jupiter or SolarSystemBody.Saturn or SolarSystemBody.Venus or SolarSystemBody.Mars)
                .Select(p => TonightPlanner.Evaluate(p, site, utc, MinAltitudeDeg)))
            .Where(v => v.Horizontal.AltDeg is > MinAltitudeDeg and < MaxAltitudeDeg)
            .Where(v => horizon is null || v.Horizontal.AltDeg >= horizon.AltitudeAt(v.Horizontal.AzDeg) + SkylineClearanceDeg)
            .OrderBy(v => v.Magnitude)
            .Take(max)
            .ToList();

    /// <summary>
    /// The candidate to align on next. With no sync points yet: a bright star with no other bright
    /// star close to it, at a comfortable height, so it is easy to be sure which one it is. After that:
    /// the one farthest in azimuth from the stars already used (90° or more apart is best).
    /// Candidates within 10° of a sync point are skipped, since syncing there again adds nothing.
    /// </summary>
    public static VisibleObject? Suggest(IReadOnlyList<VisibleObject> candidates, IReadOnlyList<HorizontalCoordinates> synced)
    {
        VisibleObject? best = null;
        double bestScore = double.NegativeInfinity;
        foreach (var c in candidates)
        {
            if (synced.Any(s => s.SeparationTo(c.Horizontal) < 10)) continue;
            double mag = c.Magnitude ?? 2;
            // 0 at 45°, growing towards 20° and 75°; extra below 30°, where trees and houses get in the way.
            double alt = c.Horizontal.AltDeg;
            double heightPenalty = Math.Abs(alt - 45) / 30 + (alt < 30 ? (30 - alt) / 10 : 0);
            double score;
            if (synced.Count == 0)
            {
                double nearest = candidates.Where(o => !ReferenceEquals(o, c))
                    .Select(o => o.Horizontal.SeparationTo(c.Horizontal))
                    .DefaultIfEmpty(90).Min();
                score = -mag + Math.Min(nearest, 25) / 15 - heightPenalty;
            }
            else
            {
                double spread = synced.Min(s => AzimuthDifference(s.AzDeg, c.Horizontal.AzDeg));
                score = Math.Min(spread, 120) / 30 - mag * 0.5 - heightPenalty;
            }
            if (score > bestScore) { bestScore = score; best = c; }
        }
        return best;
    }

    private static double AzimuthDifference(double a, double b)
    {
        double d = Math.Abs(a - b) % 360;
        return d > 180 ? 360 - d : d;
    }
}
