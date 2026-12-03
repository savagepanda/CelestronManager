using OpenGoTo.Core.Astronomy;
using static OpenGoTo.Core.Astronomy.AstroMath;

namespace OpenGoTo.Core.DarkSky;

/// <summary>
/// Sky brightness and what it lets you see. Brightness is given in magnitudes per square arcsecond (the
/// unit of a Sky Quality Meter, "SQM": bigger is darker; 22 is a pristine sky, 17 a city centre) or as a
/// luminance in mcd/m², which can be added up (the natural sky plus artificial light plus moonlight).
/// </summary>
public static class SkyBrightness
{
    /// <summary>The natural night sky overhead, without the Moon: airglow, starlight and zodiacal light (Falchi et al. 2016).</summary>
    public const double NaturalSqm = 22.0;

    /// <summary><see cref="NaturalSqm"/> as a luminance (mcd/m²).</summary>
    public const double NaturalMcd = 0.171;

    /// <summary>Magnitudes lost per airmass to the air, for a clear sky at a low site (V band).</summary>
    public const double ExtinctionPerAirmass = 0.2;

    // mag/arcsec² = 12.5825 - 2.5 log10(L in cd/m²), so that 0.171 mcd/m² is 22.0.
    private const double SqmZeroPoint = 12.5825;

    public static double McdToSqm(double mcd) => SqmZeroPoint - 2.5 * Math.Log10(Math.Max(mcd, 1e-6) / 1000);

    public static double SqmToMcd(double sqm) => 1000 * Math.Pow(10, (SqmZeroPoint - sqm) / 2.5);

    /// <summary>The sky with this much artificial light (mcd/m²) added to the natural sky.</summary>
    public static double SqmWithArtificial(double artificialMcd) => McdToSqm(NaturalMcd + Math.Max(0, artificialMcd));

    // Lower edges (SQM) of Bortle classes 1-8; anything brighter than class 8 is 9. The usual conversion,
    // as used by lightpollutionmap.info and others.
    private static readonly double[] BortleEdges = [21.99, 21.89, 21.69, 20.49, 19.50, 18.94, 18.38, 17.80];

    // A typical sky for each class, for when only the class is known.
    private static readonly double[] BortleTypical = [22.0, 21.94, 21.79, 21.1, 20.0, 19.22, 18.66, 18.1, 17.5];

    /// <summary>The Bortle class (1 darkest, 9 inner city) of a sky this bright.</summary>
    public static int BortleFromSqm(double sqm)
    {
        for (int i = 0; i < BortleEdges.Length; i++)
            if (sqm >= BortleEdges[i]) return i + 1;
        return 9;
    }

    /// <summary>A typical SQM reading under a Bortle class.</summary>
    public static double SqmForBortle(int bortle) => BortleTypical[Math.Clamp(bortle, 1, 9) - 1];

    public static string BortleName(int bortle) => Math.Clamp(bortle, 1, 9) switch
    {
        1 => "excellent dark site",
        2 => "typical dark site",
        3 => "rural sky",
        4 => "rural/suburban transition",
        5 => "suburban sky",
        6 => "bright suburban sky",
        7 => "suburban/urban transition",
        8 => "city sky",
        _ => "inner-city sky",
    };

    /// <summary>
    /// The faintest star the eye sees overhead under a sky this bright, after dark adaptation: the usual fit
    /// to Schaefer's model of the eye (NELM = 7.93 - 5 log10(10^(4.316 - SQM/5) + 1)).
    /// </summary>
    public static double NakedEyeLimit(double sqm) => 7.93 - 5 * Math.Log10(Math.Pow(10, 4.316 - sqm / 5) + 1);

    /// <summary>The sky brightness that makes <paramref name="nakedEyeLimit"/> the faintest star seen: the inverse of <see cref="NakedEyeLimit"/>.</summary>
    public static double SqmFromNakedEyeLimit(double nakedEyeLimit)
    {
        double x = Math.Pow(10, (7.93 - Math.Min(nakedEyeLimit, 7.8)) / 5) - 1;
        return Math.Clamp(5 * (4.316 - Math.Log10(x)), 15, NaturalSqm);
    }

    /// <summary>
    /// The faintest star a telescope shows under a sky this bright. The aperture gathers (D/7 mm)² times the
    /// eye's light, 5·log10(D/7) magnitudes; a typical telescope passes about 60% of it (-0.5 mag), and the
    /// high magnification used to hunt faint stars darkens the background (+1 mag). Below 7 mm it is the eye's.
    /// </summary>
    public static double TelescopeLimit(double sqm, double apertureMm)
    {
        double eye = NakedEyeLimit(sqm);
        return apertureMm <= 7 ? eye : eye + 5 * Math.Log10(apertureMm / 7) + 0.5;
    }

    /// <summary>Air mass along a line of sight (Kasten and Young 1989): 1 overhead, about 38 at the horizon.</summary>
    public static double Airmass(double altDeg)
    {
        double h = Math.Max(altDeg, 0);
        return 1 / (SinD(h) + 0.50572 * Math.Pow(h + 6.07995, -1.6364));
    }

    /// <summary>
    /// Moonlight scattered into the sky at a point (mcd/m²), from the Moon's altitude and how much of it is lit,
    /// the point's altitude and how far it is from the Moon: Krisciunas and Schaefer (1991). Zero when the Moon is down.
    /// </summary>
    public static double MoonMcd(double moonAltDeg, double illuminatedFraction, double separationDeg, double altDeg)
    {
        if (moonAltDeg <= 0 || illuminatedFraction <= 0) return 0;
        double alpha = AcosD(2 * Math.Clamp(illuminatedFraction, 0, 1) - 1); // phase angle: 0 at full moon
        double moonIlluminance = Math.Pow(10, -0.4 * (3.84 + 0.026 * alpha + 4e-9 * Math.Pow(alpha, 4)));
        double rho = Math.Max(separationDeg, 10); // the model is not meant for the Moon's glare itself
        double scattering = Math.Pow(10, 5.36) * (1.06 + Math.Pow(CosD(rho), 2)) + Math.Pow(10, 6.15 - rho / 40);
        double k = ExtinctionPerAirmass;
        double nanoLamberts = scattering * moonIlluminance
                              * Math.Pow(10, -0.4 * k * KsAirmass(90 - moonAltDeg))
                              * (1 - Math.Pow(10, -0.4 * k * KsAirmass(90 - Math.Max(altDeg, 0))));
        return nanoLamberts * 3.1831e-3; // 1 nL = 3.1831e-6 cd/m²
    }

    // The air mass formula Krisciunas and Schaefer used with their fit.
    private static double KsAirmass(double zenithDeg) => 1 / Math.Sqrt(1 - 0.96 * Math.Pow(SinD(Math.Min(zenithDeg, 90)), 2));

    /// <summary>
    /// Twilight overhead (mcd/m²) for the Sun this far below the horizon: about 12 mag/arcsec² when it is 6° down
    /// (the end of civil twilight), fading by a magnitude per degree, gone by the time it is 24° down.
    /// </summary>
    public static double TwilightMcd(double sunAltDeg)
    {
        if (sunAltDeg <= -24) return 0;
        double sqm = 12 + (-6 - Math.Min(sunAltDeg, -6));
        return SqmToMcd(sqm);
    }
}

/// <summary>Where the site's sky darkness (on a moonless night) came from.</summary>
public enum SkySource
{
    /// <summary>The light-pollution atlas, for the site's location.</summary>
    Atlas,

    /// <summary>Typed in or picked as a Bortle class.</summary>
    Manual,

    /// <summary>A star count from the phone.</summary>
    StarCount,

    /// <summary>Not known (outside the atlas): a suburban sky is assumed.</summary>
    Assumed,

    /// <summary>Measured with the phone's camera against the stars in the picture.</summary>
    Camera,
}

/// <summary>The site's sky on a moonless, fully dark night.</summary>
public sealed record SiteSky(double Sqm, SkySource Source)
{
    public int Bortle => SkyBrightness.BortleFromSqm(Sqm);
    public double NakedEyeLimit => SkyBrightness.NakedEyeLimit(Sqm);

    /// <summary>"Bortle 5 (suburban sky), SQM 19.9, from the light-pollution atlas".</summary>
    public string Describe() =>
        $"Bortle {Bortle} ({SkyBrightness.BortleName(Bortle)}), SQM {Sqm:0.0}, " + Source switch
        {
            SkySource.Atlas => "from the light-pollution atlas",
            SkySource.Manual => "set by you",
            SkySource.StarCount => "from your star count",
            SkySource.Camera => "measured with your phone's camera",
            _ => "assumed (no atlas data here)",
        };

    /// <summary>
    /// The site's sky: <paramref name="overrideSqm"/> when set, else the atlas at the site, else a suburban
    /// sky. <paramref name="atlas"/> defaults to the one built into the app.
    /// </summary>
    public static SiteSky For(ObserverLocation site, double? overrideSqm, SkySource overrideSource, SkyglowAtlas? atlas = null)
    {
        if (overrideSqm is { } sqm) return new SiteSky(Math.Clamp(sqm, 15, SkyBrightness.NaturalSqm), overrideSource);
        atlas ??= SkyglowAtlas.Default;
        return atlas?.ArtificialMcd(site.LatitudeDeg, site.LongitudeDeg) is { } mcd
            ? new SiteSky(SkyBrightness.SqmWithArtificial(mcd), SkySource.Atlas)
            : new SiteSky(SkyBrightness.SqmForBortle(5), SkySource.Assumed);
    }
}

/// <summary>
/// The sky at one moment: the site's darkness plus moonlight and twilight. Built once for a list of
/// objects, then asked how bright the sky is at each one.
/// </summary>
public sealed class SkyConditions
{
    private SkyConditions(SiteSky site, double sunAltDeg, HorizontalCoordinates moon, double moonLit, bool ratedForDarkness)
    {
        Site = site;
        SunAltDeg = sunAltDeg;
        Moon = moon;
        MoonIlluminated = moonLit;
        RatedForDarkness = ratedForDarkness;
    }

    public SiteSky Site { get; }
    public double SunAltDeg { get; }
    public HorizontalCoordinates Moon { get; }
    public double MoonIlluminated { get; }

    /// <summary>
    /// It is daylight or early twilight, so the sky is described as it will be once dark (and moonless):
    /// the list shows what to look forward to.
    /// </summary>
    public bool RatedForDarkness { get; }

    public bool MoonUp => !RatedForDarkness && Moon.AltDeg > 0;

    public static SkyConditions At(SiteSky site, ObserverLocation location, DateTime utc)
    {
        double sunAlt = Transforms.ToHorizontal(SolarSystem.Compute(SolarSystemBody.Sun, utc, location).EquatorialOfDate, location, utc).AltDeg;
        var moon = SolarSystem.Compute(SolarSystemBody.Moon, utc, location);
        var moonHz = Transforms.ToHorizontal(moon.EquatorialOfDate, location, utc);
        return new SkyConditions(site, sunAlt, moonHz, moon.IlluminatedFraction, ratedForDarkness: sunAlt > -12);
    }

    /// <summary>
    /// The site's moonless, fully dark sky (mag/arcsec²) from a reading <paramref name="measuredSqm"/> of the sky
    /// at <paramref name="where"/> now: any moonlight and twilight there are taken out, but it is never darker
    /// than a natural sky.
    /// </summary>
    public static double MoonlessSqm(double measuredSqm, HorizontalCoordinates where, ObserverLocation site, DateTime utc)
    {
        var now = At(new SiteSky(SkyBrightness.NaturalSqm, SkySource.Assumed), site, utc);
        double extra = 0;
        if (now.SunAltDeg <= -12)
        {
            extra += SkyBrightness.TwilightMcd(now.SunAltDeg);
            double separation = AngularSeparation(now.Moon.AzDeg, now.Moon.AltDeg, where.AzDeg, where.AltDeg);
            extra += SkyBrightness.MoonMcd(now.Moon.AltDeg, now.MoonIlluminated, separation, where.AltDeg);
        }
        double moonless = Math.Max(SkyBrightness.SqmToMcd(measuredSqm) - extra, SkyBrightness.NaturalMcd);
        return Math.Round(SkyBrightness.McdToSqm(moonless), 2);
    }

    /// <summary>The site's sky on a moonless night once it is fully dark.</summary>
    public static SkyConditions Moonless(SiteSky site) =>
        new(site, -90, new HorizontalCoordinates(-90, 0), 0, ratedForDarkness: true);

    /// <summary>The sky's brightness (mag/arcsec²) in this direction now.</summary>
    public double SqmAt(HorizontalCoordinates where)
    {
        double mcd = SkyBrightness.SqmToMcd(Site.Sqm);
        if (!RatedForDarkness)
        {
            mcd += SkyBrightness.TwilightMcd(SunAltDeg);
            double separation = AngularSeparation(Moon.AzDeg, Moon.AltDeg, where.AzDeg, where.AltDeg);
            mcd += SkyBrightness.MoonMcd(Moon.AltDeg, MoonIlluminated, separation, where.AltDeg);
        }
        return SkyBrightness.McdToSqm(mcd);
    }

    /// <summary>The sky overhead now.</summary>
    public double ZenithSqm => SqmAt(new HorizontalCoordinates(90, 0));

    /// <summary>"Moon 64% lit, up" style note on what brightens the sky now; empty when nothing does.</summary>
    public string Brighteners()
    {
        if (RatedForDarkness) return "";
        var parts = new List<string>();
        if (SunAltDeg > -18) parts.Add("twilight");
        if (Moon.AltDeg > 0) parts.Add($"the Moon ({MoonIlluminated:P0} lit)");
        return string.Join(" and ", parts);
    }
}
