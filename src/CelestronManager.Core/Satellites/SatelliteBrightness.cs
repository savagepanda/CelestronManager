using CelestronManager.Core.Astronomy;
using CelestronManager.Core.Tracking;

namespace CelestronManager.Core.Satellites;

/// <summary>
/// How bright a satellite looks: its standard magnitude (1000 km, fully lit), made fainter by
/// distance, by how much of its lit side faces us (a diffusely reflecting sphere) and by the air
/// it is seen through. Good to about a magnitude; tumbling rocket stages and flat panels flash
/// brighter, and the edge of the Earth's shadow (the penumbra) dims it more, than this says.
/// </summary>
public static class SatelliteBrightness
{
    /// <summary>Magnitudes lost per airmass to the air (a clear sky at a low site).</summary>
    public const double ExtinctionPerAirmass = 0.2;

    /// <summary>
    /// The light a diffuse sphere reflects at a phase angle (Sun-satellite-observer), relative to
    /// fully lit: 1 at 0°, 1/π at 90° (half lit), 0 at 180°.
    /// </summary>
    public static double PhaseFunction(double phaseDeg)
    {
        double p = Math.Clamp(phaseDeg, 0, 180) * Math.PI / 180;
        return (Math.Sin(p) + (Math.PI - p) * Math.Cos(p)) / Math.PI;
    }

    /// <summary>How much air it is seen through, relative to straight up (Kasten and Young).</summary>
    public static double Airmass(double altDeg)
    {
        double h = Math.Max(altDeg, 0);
        return 1 / (AstroMath.SinD(h) + 0.50572 * Math.Pow(h + 6.07995, -1.6364));
    }

    /// <summary>The magnitude seen, from the standard magnitude, distance, phase angle and altitude.</summary>
    public static double Magnitude(double standardMag, double rangeKm, double phaseDeg, double altDeg)
    {
        double phase = Math.Max(PhaseFunction(phaseDeg), 1e-4);
        return standardMag + 5 * Math.Log10(rangeKm / 1000) - 2.5 * Math.Log10(phase) + ExtinctionPerAirmass * Airmass(altDeg);
    }

    /// <summary>
    /// How bright it looks at a time, or null when it can't be seen in sunlight: below the horizon
    /// or in the Earth's shadow. (Whether the sky is dark enough is up to the caller.)
    /// </summary>
    public static double? MagnitudeAt(SatelliteTarget sat, double standardMag, DateTime utc)
    {
        if (Geometry(sat, utc) is not { } g || g.Look.AltDeg <= 0 || !sat.IsSunlit(utc)) return null;
        return Magnitude(standardMag, g.Look.RangeKm, g.PhaseDeg, g.Look.AltDeg);
    }

    /// <summary>The angle at the satellite between the Sun and the observer (0° = fully lit side towards us).</summary>
    public static double? PhaseAngleDeg(SatelliteTarget sat, DateTime utc) => Geometry(sat, utc)?.PhaseDeg;

    private static (LookAngles Look, double PhaseDeg)? Geometry(SatelliteTarget sat, DateTime utc)
    {
        if (sat.EcefAt(utc) is not { } satEcef) return null;
        var toObserver = Geodesy.ObserverEcef(sat.Site) - satEcef;
        double range = toObserver.Length;
        if (range <= 0) return null;
        var look = Geodesy.LookFromEnu(Geodesy.ToEnu(toObserver * -1, sat.Site));

        // The Sun's direction (far enough away to be the same from the Earth's centre and the satellite).
        var sun = SolarSystem.Compute(SolarSystemBody.Sun, utc).EquatorialOfDate;
        var sunTeme = new Vec3(AstroMath.CosD(sun.DecDeg) * AstroMath.CosD(sun.RaDeg), AstroMath.CosD(sun.DecDeg) * AstroMath.SinD(sun.RaDeg), AstroMath.SinD(sun.DecDeg));
        var sunEcef = Geodesy.TemeToEcef(sunTeme, utc);
        return (look, AstroMath.AcosD(sunEcef.Dot(toObserver) / range));
    }
}
