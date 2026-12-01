namespace CelestronManager.Core.Astronomy;

/// <summary>Equatorial coordinates. RA in hours [0,24), Dec in degrees.</summary>
public readonly record struct EquatorialCoordinates(double RaHours, double DecDeg)
{
    public double RaDeg => RaHours * 15.0;

    public double SeparationTo(EquatorialCoordinates other) =>
        AstroMath.AngularSeparation(RaDeg, DecDeg, other.RaDeg, other.DecDeg);

    public override string ToString() =>
        $"RA {AstroMath.FormatHours(RaHours)}  Dec {AstroMath.FormatDegrees(DecDeg)}";
}

/// <summary>Horizontal coordinates. Azimuth measured from north through east, degrees [0,360).</summary>
public readonly record struct HorizontalCoordinates(double AltDeg, double AzDeg)
{
    public double SeparationTo(HorizontalCoordinates other) =>
        AstroMath.AngularSeparation(AzDeg, AltDeg, other.AzDeg, other.AltDeg);

    public override string ToString() =>
        $"Alt {AstroMath.FormatDegrees(AltDeg)}  Az {AstroMath.FormatDegrees(AzDeg, signed: false)} ({CompassPoint(AzDeg)})";

    public static string CompassPoint(double azDeg)
    {
        string[] points = ["N", "NNE", "NE", "ENE", "E", "ESE", "SE", "SSE", "S", "SSW", "SW", "WSW", "W", "WNW", "NW", "NNW"];
        return points[(int)Math.Round(AstroMath.Normalize360(azDeg) / 22.5) % 16];
    }
}

/// <summary>Observer site. Longitude is positive east of Greenwich.</summary>
public sealed record ObserverLocation(double LatitudeDeg, double LongitudeDeg, double ElevationM = 0)
{
    public static ObserverLocation Default { get; } = new(40.0, -75.0);
}
