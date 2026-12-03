using System.Globalization;
using OpenGoTo.Core.Astronomy;
using OpenGoTo.Core.Catalog;

namespace OpenGoTo.Core.DarkSky;

/// <summary>A star of the star-count charts: J2000 position and visual magnitude.</summary>
public readonly record struct FieldStar(EquatorialCoordinates J2000, double Magnitude);

/// <summary>The Yale Bright Star Catalogue down to magnitude 6.5 (Data/starfield.txt, from tools/build_starfield.py).</summary>
public static class StarField
{
    private static readonly Lazy<IReadOnlyList<FieldStar>> Embedded = new(LoadEmbedded);

    public static IReadOnlyList<FieldStar> All => Embedded.Value;

    private static IReadOnlyList<FieldStar> LoadEmbedded()
    {
        var asm = typeof(StarField).Assembly;
        string name = asm.GetManifestResourceNames().Single(n => n.EndsWith("starfield.txt", StringComparison.Ordinal));
        using var reader = new StreamReader(asm.GetManifestResourceStream(name)!);
        var stars = new List<FieldStar>();
        bool header = false;
        string? line;
        while ((line = reader.ReadLine()) is not null)
        {
            if (line.Length == 0 || line[0] == '#') continue;
            if (!header) { header = true; continue; }
            var c = line.Split(';');
            stars.Add(new FieldStar(new EquatorialCoordinates(Num(c[0]), Num(c[1])), Num(c[2])));
        }
        return stars;
    }

    private static double Num(string s) => double.Parse(s, CultureInfo.InvariantCulture);
}

/// <summary>A star on a chart: x to the right and y up, in units of the chart's radius (the edge is 1).</summary>
public sealed record ChartStar(double X, double Y, double Magnitude);

/// <summary>A line of a constellation figure on a chart, in the chart's units.</summary>
public sealed record ChartLine(double X1, double Y1, double X2, double Y2);

/// <param name="Field">The star field, e.g. "Cygnus".</param>
/// <param name="Where">Where to look: "south-east, 55° up".</param>
/// <param name="AltDeg">How high the field's centre is.</param>
/// <param name="AzDeg">The field centre's azimuth.</param>
/// <param name="RadiusDeg">How much sky the chart covers, centre to edge.</param>
/// <param name="Levels">The charts to compare with the sky: the faintest magnitude each one shows, brightest first.</param>
/// <param name="Warning">Why a result now would read too bright (Moon, twilight, a low field); empty if none.</param>
public sealed record DarknessChart(string Field, string Where, double AltDeg, double AzDeg, double RadiusDeg,
    IReadOnlyList<ChartStar> Stars, IReadOnlyList<ChartLine> Lines, IReadOnlyList<double> Levels, string Warning);

/// <summary>
/// Estimates how dark the sky is by counting stars, the way the Globe at Night project does: a chart of a
/// well-known star field high in the sky is drawn several times, each showing stars down to a fainter
/// magnitude; the observer picks the faintest one that still matches what they see. That magnitude, the
/// faintest star the eye sees, gives the sky's brightness (and so its Bortle class). It needs no camera
/// calibration, which a phone's camera seen through a web page cannot offer.
/// </summary>
public static class DarknessTest
{
    public static readonly IReadOnlyList<double> Levels = [2.5, 3.0, 3.5, 4.0, 4.5, 5.0, 5.5, 6.0, 6.5];

    private sealed record Field(string Name, double RaHours, double DecDeg, double RadiusDeg);

    // Patterns most people can find, spread around the sky so one is always high up.
    private static readonly Field[] Fields =
    [
        new("Orion", 5.55, 2, 13),
        new("Gemini", 7.2, 24, 12),
        new("Leo", 10.6, 18, 13),
        new("The Big Dipper", 12.3, 55, 14),
        new("Boötes", 14.7, 28, 13),
        new("Hercules", 17.0, 30, 12),
        new("Cygnus", 20.5, 40, 13),
        new("The Square of Pegasus", 23.4, 22, 13),
        new("Cassiopeia", 0.9, 60, 11),
        new("Perseus", 3.4, 45, 12),
        new("Auriga", 5.6, 40, 11),
        new("Scorpius", 16.8, -32, 14),
        new("Sagittarius", 19.0, -28, 12),
        new("The Southern Cross", 12.5, -61, 12),
        new("Canis Major", 6.9, -22, 12),
    ];

    /// <summary>The chart for the highest field now.</summary>
    public static DarknessChart Build(ObserverLocation site, DateTime utc)
    {
        var toHz = SkyVectors.EquatorialToHorizontal(site, utc);
        Vec3 Horizontal(EquatorialCoordinates j2000) => toHz.Transform(SkyVectors.FromEquatorial(Transforms.PrecessFromJ2000(j2000, utc)));

        var best = Fields.MaxBy(f => SkyVectors.ToHorizontal(Horizontal(new(f.RaHours, f.DecDeg))).AltDeg)!;
        var centre = SkyVectors.ToHorizontal(Horizontal(new(best.RaHours, best.DecDeg)));

        // Looking at the centre with the zenith up: right is the way azimuth increases.
        var c = SkyVectors.FromHorizontal(centre);
        var up = (SkyVectors.FromHorizontal(centre with { AltDeg = Math.Min(centre.AltDeg + 0.01, 89.99) }) - c).Normalized();
        var right = (SkyVectors.FromHorizontal(centre with { AzDeg = centre.AzDeg + 0.01 }) - c).Normalized();
        if (centre.AltDeg > 89.9) right = new Vec3(1, 0, 0);
        double scale = Math.Tan(best.RadiusDeg * Math.PI / 180);
        double cosEdge = Math.Cos(best.RadiusDeg * 1.25 * Math.PI / 180);

        (double X, double Y)? Project(Vec3 v)
        {
            double d = v.Dot(c);
            if (d < cosEdge) return null;
            return (v.Dot(right) / d / scale, v.Dot(up) / d / scale);
        }

        var stars = new List<ChartStar>();
        foreach (var s in StarField.All)
            if (Project(Horizontal(s.J2000)) is { } p)
                stars.Add(new ChartStar(Math.Round(p.X, 4), Math.Round(p.Y, 4), s.Magnitude));

        var lines = new List<ChartLine>();
        foreach (var figure in Constellations.All)
            foreach (var strip in figure.Lines)
                for (int i = 1; i < strip.Count; i++)
                    if (Project(Horizontal(strip[i - 1])) is { } a && Project(Horizontal(strip[i])) is { } b)
                        lines.Add(new ChartLine(Math.Round(a.X, 4), Math.Round(a.Y, 4), Math.Round(b.X, 4), Math.Round(b.Y, 4)));

        var sky = SkyConditions.At(new SiteSky(SkyBrightness.NaturalSqm, SkySource.Assumed), site, utc);
        var warnings = new List<string>();
        if (sky.SunAltDeg > -18) warnings.Add(sky.SunAltDeg > -12 ? "It is not dark yet." : "It is still twilight: wait until it is fully dark.");
        if (sky.Moon.AltDeg > 0) warnings.Add($"The Moon is up ({sky.MoonIlluminated:P0} lit): its light is allowed for, but a moonless night gives a truer answer.");
        if (centre.AltDeg < 35) warnings.Add("The field is low, where haze adds to the glow.");

        string where = $"{HorizontalCoordinates.CompassPoint(centre.AzDeg)}, {centre.AltDeg:0}° up";
        if (centre.AltDeg > 75) where = "almost overhead";
        return new DarknessChart(best.Name, where, Math.Round(centre.AltDeg, 1), Math.Round(centre.AzDeg, 1), best.RadiusDeg, stars, lines, Levels, string.Join(" ", warnings));
    }

    /// <summary>
    /// The site's moonless, fully dark sky (mag/arcsec²) from the faintest chart the observer matched
    /// (<paramref name="faintestSeen"/>) in a field at <paramref name="field"/>. The stars there are dimmed by
    /// the air, so the eye's limit overhead is a little fainter; any moonlight and twilight there are taken out.
    /// </summary>
    public static double SqmFromCount(double faintestSeen, HorizontalCoordinates field, ObserverLocation site, DateTime utc)
    {
        double overhead = faintestSeen + SkyBrightness.ExtinctionPerAirmass * (SkyBrightness.Airmass(field.AltDeg) - 1);
        double measured = SkyBrightness.SqmFromNakedEyeLimit(overhead);

        var now = SkyConditions.At(new SiteSky(SkyBrightness.NaturalSqm, SkySource.Assumed), site, utc);
        double extra = 0;
        if (now.SunAltDeg <= -12)
        {
            extra += SkyBrightness.TwilightMcd(now.SunAltDeg);
            double separation = AstroMath.AngularSeparation(now.Moon.AzDeg, now.Moon.AltDeg, field.AzDeg, field.AltDeg);
            extra += SkyBrightness.MoonMcd(now.Moon.AltDeg, now.MoonIlluminated, separation, field.AltDeg);
        }
        // What is left once moonlight and twilight are taken out, but never darker than a natural sky.
        double moonless = Math.Max(SkyBrightness.SqmToMcd(measured) - extra, SkyBrightness.NaturalMcd);
        return Math.Round(SkyBrightness.McdToSqm(moonless), 2);
    }
}
