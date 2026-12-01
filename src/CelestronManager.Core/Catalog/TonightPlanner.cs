using CelestronManager.Core.Astronomy;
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
}

public sealed record VisibleObject(
    CelestialObject Object,
    HorizontalCoordinates Horizontal,
    double? Magnitude,
    bool Rising,
    DateTime TransitUtc,
    double TransitAltitudeDeg,
    // Hours until the object drops below the minimum altitude; null if it never does (circumpolar).
    double? HoursUntilBelowLimit);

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

            var v = Evaluate(obj, site, utc, options.MinAltitudeDeg);
            if (v.Horizontal.AltDeg < options.MinAltitudeDeg) continue;
            if (v.Magnitude is { } m && m > options.MagnitudeLimit) continue;
            results.Add(v);
        }

        return results
            .OrderByDescending(v => v.Horizontal.AltDeg)
            .Take(options.MaxResults)
            .ToList();
    }

    /// <summary>Current position, transit and time above <paramref name="minAltitudeDeg"/> for one object.</summary>
    public static VisibleObject Evaluate(CelestialObject obj, ObserverLocation site, DateTime utc, double minAltitudeDeg)
    {
        double lst = Transforms.LocalSiderealDeg(utc, site.LongitudeDeg);
        var eq = obj.GetPositionOfDate(utc, site);
        var hz = Transforms.ToHorizontal(eq, site, utc);

        double ha = Normalize180(lst - eq.RaDeg); // degrees, negative = east of meridian
        var transit = utc.AddHours(-ha / 15.0 / SiderealRatio);
        double transitAlt = 90 - Math.Abs(site.LatitudeDeg - eq.DecDeg);

        double? untilBelow = null;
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

        return new VisibleObject(obj, hz, obj.GetMagnitude(utc), ha < 0, transit, transitAlt, untilBelow);
    }
}
