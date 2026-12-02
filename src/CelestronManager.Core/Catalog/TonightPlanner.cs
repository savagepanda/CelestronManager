using CelestronManager.Core.Astronomy;
using CelestronManager.Core.Horizon;
using static CelestronManager.Core.Astronomy.AstroMath;

namespace CelestronManager.Core.Catalog;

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
    bool BehindSkyline = false);

/// <summary>Works out what is well placed in the sky for a site and time.</summary>
public static class TonightPlanner
{
    private const double SiderealRatio = 1.00273790935;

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

            double? mag = obj is FixedObject f ? f.Magnitude : null;
            if (obj is FixedObject && (mag is null ? !options.IncludeObjectsWithoutMagnitude : mag > options.MagnitudeLimit)) continue;

            var v = Evaluate(obj, site, utc, options.MinAltitudeDeg, options.Horizon);
            if (v.Horizontal.AltDeg < options.MinAltitudeDeg || v.BehindSkyline) continue;
            if (v.Magnitude is { } m && m > options.MagnitudeLimit) continue;
            results.Add(v);
        }

        return results
            .OrderByDescending(v => v.Horizontal.AltDeg)
            .Take(options.MaxResults)
            .ToList();
    }

    /// <summary>
    /// Current position, transit and time above <paramref name="minAltitudeDeg"/> for one object. With a
    /// <paramref name="horizon"/>, the time ends when the object goes behind the skyline, if that is sooner.
    /// </summary>
    public static VisibleObject Evaluate(CelestialObject obj, ObserverLocation site, DateTime utc, double minAltitudeDeg, HorizonProfile? horizon = null)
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

        return new VisibleObject(obj, hz, obj.GetMagnitude(utc), ha < 0, transit, transitAlt, untilBelow, behind);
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
