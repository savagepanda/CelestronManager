using OpenGoTo.Core.Astronomy;
using OpenGoTo.Core.DarkSky;
using OpenGoTo.Core.Horizon;
using static OpenGoTo.Core.Astronomy.AstroMath;

namespace OpenGoTo.Core.Catalog;

public enum SkyCondition { Daylight, CivilTwilight, NauticalTwilight, AstronomicalTwilight, Dark }

[Flags]
public enum ObjectCategory
{
    None = 0,
    SolarSystem = 1,
    Stars = 2,
    Galaxies = 4,
    Clusters = 8,
    Nebulae = 16,
    Other = 32,
    All = SolarSystem | Stars | Galaxies | Clusters | Nebulae | Other,
}

public sealed record PlannerOptions
{
    public double MinAltitudeDeg { get; init; } = 20;
    public double MagnitudeLimit { get; init; } = 10;
    public bool IncludeObjectsWithoutMagnitude { get; init; }
    public bool MessierOnly { get; init; }
    public ObjectCategory Categories { get; init; } = ObjectCategory.All;
    public int MaxResults { get; init; } = 500;

    /// <summary>The local skyline: objects behind trees and roofs are left out. Null for a flat horizon.</summary>
    public HorizonProfile? Horizon { get; init; }

    /// <summary>The sky now (light pollution, Moon, twilight), to rate how well each object will show. Null: no ratings.</summary>
    public SkyConditions? Sky { get; init; }

    /// <summary>The telescope's aperture (mm), for the ratings.</summary>
    public double ApertureMm { get; init; } = 203;

    /// <summary>
    /// Choose by what the sky and telescope show instead of <see cref="MagnitudeLimit"/>: objects rated unlikely
    /// are left out, and the easiest come first. Needs <see cref="Sky"/>.
    /// </summary>
    public bool AutoLimit { get; init; }
}

public sealed record VisibleObject(
    CelestialObject Object,
    HorizontalCoordinates Horizontal,
    double? Magnitude,
    bool Rising,
    DateTime TransitUtc,
    double TransitAltitudeDeg,
    // Hours until the object drops below the minimum altitude (or behind the skyline); null if it never does.
    double? HoursUntilBelowLimit,
    // Above the horizon but behind the local skyline (trees, roofs).
    bool BehindSkyline = false,
    // How well it will show under the sky there is; null when not rated.
    VisibilityRating? Rating = null);

/// <summary>Works out what is well placed in the sky for a site and time.</summary>
public static class TonightPlanner
{
    private const double SiderealRatio = 1.00273790935;

    // With the automatic limit nothing fainter is considered: beyond the reach of any amateur telescope.
    private const double AutoMagnitudeCeiling = 15;

    public static ObjectCategory CategoryOf(ObjectKind kind) => kind switch
    {
        ObjectKind.Planet or ObjectKind.Moon or ObjectKind.Sun => ObjectCategory.SolarSystem,
        ObjectKind.Star or ObjectKind.DoubleStar => ObjectCategory.Stars,
        ObjectKind.Galaxy => ObjectCategory.Galaxies,
        ObjectKind.OpenCluster or ObjectKind.GlobularCluster or ObjectKind.StarCloud => ObjectCategory.Clusters,
        ObjectKind.Nebula or ObjectKind.PlanetaryNebula or ObjectKind.ClusterNebula
            or ObjectKind.SupernovaRemnant or ObjectKind.DarkNebula => ObjectCategory.Nebulae,
        _ => ObjectCategory.Other,
    };

    public static SkyCondition GetSkyCondition(ObserverLocation site, DateTime utc)
    {
        double sunAlt = new SolarSystemObject(SolarSystemBody.Sun).GetHorizontal(utc, site).AltDeg;
        return sunAlt switch
        {
            > -0.833 => SkyCondition.Daylight,
            > -6 => SkyCondition.CivilTwilight,
            > -12 => SkyCondition.NauticalTwilight,
            > -18 => SkyCondition.AstronomicalTwilight,
            _ => SkyCondition.Dark,
        };
    }

    public static IReadOnlyList<VisibleObject> GetVisible(ObjectCatalog catalog, ObserverLocation site, DateTime utc, PlannerOptions options)
    {
        var results = new List<VisibleObject>();
        foreach (var obj in catalog.Objects)
        {
            if (obj.Kind == ObjectKind.Sun) continue;
            if ((options.Categories & CategoryOf(obj.Kind)) == 0) continue;
            if (options.MessierOnly && !obj.IsMessier) continue;

            bool auto = options.AutoLimit && options.Sky is not null;
            double magLimit = auto ? AutoMagnitudeCeiling : options.MagnitudeLimit;
            double? mag = obj is FixedObject f ? f.Magnitude : null;
            if (obj is FixedObject && (mag is null ? !options.IncludeObjectsWithoutMagnitude : mag > magLimit)) continue;

            var v = Evaluate(obj, site, utc, options.MinAltitudeDeg, options.Horizon, options.Sky, options.ApertureMm);
            if (v.Horizontal.AltDeg < options.MinAltitudeDeg || v.BehindSkyline) continue;
            if (v.Magnitude is { } m && m > magLimit) continue;
            if (auto && v.Rating?.Level == Visibility.Unlikely) continue;
            results.Add(v);
        }

        // Without a magnitude limit, the easiest first, so the best of a long list is at the top.
        var ordered = options.AutoLimit && options.Sky is not null
            ? results.OrderBy(v => v.Rating?.Level ?? Visibility.Challenging).ThenByDescending(v => v.Horizontal.AltDeg)
            : results.OrderByDescending(v => v.Horizontal.AltDeg);
        return ordered.Take(options.MaxResults).ToList();
    }

    /// <summary>
    /// Current position, transit and time above <paramref name="minAltitudeDeg"/> for one object. With a
    /// <paramref name="horizon"/>, the time ends when the object goes behind the skyline, if that is sooner.
    /// With a <paramref name="sky"/>, it is rated for how well it will show: where it is now if it is up, else
    /// at its highest.
    /// </summary>
    public static VisibleObject Evaluate(CelestialObject obj, ObserverLocation site, DateTime utc, double minAltitudeDeg,
        HorizonProfile? horizon = null, SkyConditions? sky = null, double apertureMm = 203)
    {
        double lst = Transforms.LocalSiderealDeg(utc, site.LongitudeDeg);
        var eq = obj.GetPositionOfDate(utc, site);
        var hz = Transforms.ToHorizontal(eq, site, utc);

        double ha = Normalize180(lst - eq.RaDeg); // degrees, negative = east of meridian
        var transit = utc.AddHours(-ha / 15.0 / SiderealRatio);
        double transitAlt = 90 - Math.Abs(site.LatitudeDeg - eq.DecDeg);
        bool hasSkyline = horizon is { IsEmpty: false };
        bool behind = hasSkyline && hz.AltDeg >= 0 && horizon!.Hides(hz);

        double? untilBelow;
        if (hasSkyline)
        {
            untilBelow = HoursUntilBelow(ha, eq.DecDeg, site.LatitudeDeg, minAltitudeDeg, horizon!);
        }
        else
        {
            untilBelow = null;
            double cosH0 = (SinD(minAltitudeDeg) - SinD(site.LatitudeDeg) * SinD(eq.DecDeg))
                           / (CosD(site.LatitudeDeg) * CosD(eq.DecDeg));
            if (hz.AltDeg < minAltitudeDeg)
            {
                untilBelow = 0;
            }
            else if (cosH0 > -1)
            {
                double h0 = AcosD(cosH0); // hour angle (deg) at which it reaches the limit going down
                untilBelow = Math.Max(0, (h0 - ha) / 15.0 / SiderealRatio);
            }
        }

        double? magnitude = obj.GetMagnitude(utc);
        VisibilityRating? rating = null;
        if (sky is not null)
        {
            var at = hz.AltDeg >= 10 || transitAlt < 10 ? hz : new HorizontalCoordinates(transitAlt, site.LatitudeDeg >= eq.DecDeg ? 180 : 0);
            rating = ObjectVisibility.Rate(obj.Kind, magnitude, obj.GetSizeArcmin(utc), at, sky, apertureMm);
        }
        return new VisibleObject(obj, hz, magnitude, ha < 0, transit, transitAlt, untilBelow, behind, rating);
    }

    /// <summary>
    /// Follows the object across the sky in steps of 1° of hour angle (4 minutes) until it drops below
    /// the altitude limit or behind the skyline. Null if it stays clear for a whole day.
    /// </summary>
    private static double? HoursUntilBelow(double haDeg, double decDeg, double latDeg, double minAltitudeDeg, HorizonProfile horizon)
    {
        for (int step = 0; step <= 360; step++)
        {
            var hz = FromHourAngle(haDeg + step, decDeg, latDeg);
            if (hz.AltDeg < horizon.LimitAt(hz.AzDeg, minAltitudeDeg))
                return step / 15.0 / SiderealRatio;
        }
        return null;
    }

    private static HorizontalCoordinates FromHourAngle(double haDeg, double decDeg, double latDeg)
    {
        double alt = AsinD(SinD(decDeg) * SinD(latDeg) + CosD(decDeg) * CosD(latDeg) * CosD(haDeg));
        double y = -CosD(decDeg) * SinD(haDeg);
        double x = SinD(decDeg) * CosD(latDeg) - CosD(decDeg) * SinD(latDeg) * CosD(haDeg);
        return new HorizontalCoordinates(alt, Normalize360(Atan2D(y, x)));
    }
}
