using OpenGoTo.Core.Astronomy;

namespace OpenGoTo.Core.Catalog;

public enum ObjectKind
{
    Star,
    DoubleStar,
    Galaxy,
    OpenCluster,
    GlobularCluster,
    ClusterNebula,
    Nebula,
    PlanetaryNebula,
    SupernovaRemnant,
    DarkNebula,
    StarCloud,
    Planet,
    Moon,
    Sun,
    Other,
}

/// <summary>Something the telescope can be pointed at.</summary>
public abstract class CelestialObject
{
    protected CelestialObject(string id, string name, ObjectKind kind, string constellation, IReadOnlyList<string> aliases)
    {
        Id = id;
        Name = name;
        Kind = kind;
        Constellation = constellation;
        Aliases = aliases;
    }

    /// <summary>Primary designation, e.g. "M 31", "NGC 7000", "HR 2491", "Jupiter".</summary>
    public string Id { get; }

    /// <summary>Display name, e.g. "Andromeda Galaxy" or "Sirius".</summary>
    public string Name { get; }

    public ObjectKind Kind { get; }
    public string Constellation { get; }
    public IReadOnlyList<string> Aliases { get; }

    public string DisplayName => Name == Id ? Id : $"{Name} ({Id})";

    public bool IsMessier => Aliases.Any(a => a.StartsWith("M ", StringComparison.Ordinal));

    /// <summary>Visual magnitude at the given time, if known.</summary>
    public abstract double? GetMagnitude(DateTime utc);

    /// <summary>How big it looks (its longest dimension, in arcminutes) at the given time, if known.</summary>
    public virtual double? GetSizeArcmin(DateTime utc) => null;

    /// <summary>Apparent equatorial position referred to the equinox of date (JNow), as seen from <paramref name="site"/>.</summary>
    public abstract EquatorialCoordinates GetPositionOfDate(DateTime utc, ObserverLocation site);

    public HorizontalCoordinates GetHorizontal(DateTime utc, ObserverLocation site) =>
        Transforms.ToHorizontal(GetPositionOfDate(utc, site), site, utc);

    public static string KindLabel(ObjectKind kind) => kind switch
    {
        ObjectKind.DoubleStar => "Double star",
        ObjectKind.OpenCluster => "Open cluster",
        ObjectKind.GlobularCluster => "Globular cluster",
        ObjectKind.ClusterNebula => "Cluster + nebula",
        ObjectKind.PlanetaryNebula => "Planetary nebula",
        ObjectKind.SupernovaRemnant => "Supernova remnant",
        ObjectKind.DarkNebula => "Dark nebula",
        ObjectKind.StarCloud => "Star cloud/association",
        _ => kind.ToString(),
    };

    public override string ToString() => DisplayName;
}

/// <summary>A catalogued object with fixed J2000 coordinates.</summary>
public sealed class FixedObject : CelestialObject
{
    public FixedObject(string id, string name, ObjectKind kind, EquatorialCoordinates j2000, double? magnitude,
        string constellation, IReadOnlyList<string> aliases, double? sizeArcmin = null)
        : base(id, name, kind, constellation, aliases)
    {
        J2000 = j2000;
        Magnitude = magnitude;
        SizeArcmin = sizeArcmin;
    }

    public EquatorialCoordinates J2000 { get; }
    public double? Magnitude { get; }

    /// <summary>The major axis from the catalogue (arcminutes), if known.</summary>
    public double? SizeArcmin { get; }

    public override double? GetMagnitude(DateTime utc) => Magnitude;

    public override double? GetSizeArcmin(DateTime utc) => SizeArcmin;

    public override EquatorialCoordinates GetPositionOfDate(DateTime utc, ObserverLocation site) =>
        Transforms.PrecessFromJ2000(J2000, utc);
}

/// <summary>Sun, Moon or a planet; position is computed for the requested time.</summary>
public sealed class SolarSystemObject : CelestialObject
{
    public SolarSystemObject(SolarSystemBody body)
        : base(body.ToString(), body.ToString(),
            body switch { SolarSystemBody.Moon => ObjectKind.Moon, SolarSystemBody.Sun => ObjectKind.Sun, _ => ObjectKind.Planet },
            "", [body.ToString()])
    {
        Body = body;
    }

    public SolarSystemBody Body { get; }

    public override double? GetMagnitude(DateTime utc) => SolarSystem.Compute(Body, utc).Magnitude;

    /// <summary>The disc's diameter from its size and distance; Saturn's includes its rings.</summary>
    public override double? GetSizeArcmin(DateTime utc)
    {
        double km = Body switch
        {
            SolarSystemBody.Sun => 1_392_700,
            SolarSystemBody.Moon => 3_474.8,
            SolarSystemBody.Mercury => 4_879,
            SolarSystemBody.Venus => 12_104,
            SolarSystemBody.Mars => 6_779,
            SolarSystemBody.Jupiter => 139_820,
            SolarSystemBody.Saturn => 270_000, // the rings' span; the globe is 116,460 km
            SolarSystemBody.Uranus => 50_724,
            SolarSystemBody.Neptune => 49_244,
            _ => 0,
        };
        double distanceKm = SolarSystem.Compute(Body, utc).DistanceAu * 149_597_870.7;
        return km > 0 && distanceKm > 0 ? 2 * Math.Atan(km / 2 / distanceKm) * 180 / Math.PI * 60 : null;
    }

    public override EquatorialCoordinates GetPositionOfDate(DateTime utc, ObserverLocation site) =>
        SolarSystem.Compute(Body, utc, site).EquatorialOfDate;
}
