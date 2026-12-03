using CelestronManager.Core.Astronomy;
using CelestronManager.Core.Satellites;

namespace CelestronManager.Core.Tracking;

/// <summary>Something that crosses the sky too fast for sidereal tracking: a satellite or an aircraft.</summary>
public interface IMovingTarget
{
    /// <summary>"sat:25544" or "ac:a1b2c3".</summary>
    string Id { get; }
    string Name { get; }

    /// <summary>Where it is seen from the observer at a time (geometric altitude, no refraction), or null if not known.</summary>
    LookAngles? LookAt(DateTime utc);

    /// <summary>
    /// Its position is only known as it happens (someone points at it), so there is no use waiting
    /// at a meeting point: follow it as soon as the telescope gets there.
    /// </summary>
    bool IsLive => false;
}

/// <summary>A satellite, seen from one place.</summary>
public sealed class SatelliteTarget : IMovingTarget
{
    private readonly Vec3 _observer;

    public SatelliteTarget(Sgp4 orbit, ObserverLocation site)
    {
        Orbit = orbit;
        Site = site;
        _observer = Geodesy.ObserverEcef(site);
    }

    public Sgp4 Orbit { get; }
    public ObserverLocation Site { get; }
    public int CatalogNumber => Orbit.Elements.CatalogNumber;
    public string Id => IdFor(Orbit.Elements.CatalogNumber);
    public string Name => Orbit.Elements.Name;

    public static string IdFor(int catalogNumber) => $"sat:{catalogNumber}";

    public LookAngles? LookAt(DateTime utc)
    {
        if (EcefAt(utc) is not { } ecef) return null;
        return Geodesy.LookFromEnu(Geodesy.ToEnu(ecef - _observer, Site));
    }

    public Vec3? EcefAt(DateTime utc) =>
        Orbit.Propagate(utc) is { } state ? Geodesy.TemeToEcef(state.PositionKm, utc) : null;

    /// <summary>
    /// Whether the Sun lights the satellite (it is outside the Earth's shadow, taken as a cylinder),
    /// which is when it can be seen.
    /// </summary>
    public bool IsSunlit(DateTime utc)
    {
        if (Orbit.Propagate(utc) is not { } state) return false;
        var sun = SolarSystem.Compute(SolarSystemBody.Sun, utc).EquatorialOfDate;
        var s = new Vec3(AstroMath.CosD(sun.DecDeg) * AstroMath.CosD(sun.RaDeg), AstroMath.CosD(sun.DecDeg) * AstroMath.SinD(sun.RaDeg), AstroMath.SinD(sun.DecDeg));
        var r = state.PositionKm;
        double along = r.Dot(s);
        if (along > 0) return true;
        var perpendicular = r - s * along;
        return perpendicular.Length > Geodesy.EquatorialRadiusKm;
    }
}
