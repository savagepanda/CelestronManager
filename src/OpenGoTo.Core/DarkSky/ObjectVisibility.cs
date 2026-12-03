using OpenGoTo.Core.Astronomy;
using OpenGoTo.Core.Catalog;

namespace OpenGoTo.Core.DarkSky;

/// <summary>How hard something is to see in the telescope from here, now.</summary>
public enum Visibility
{
    Easy,
    Good,
    Challenging,
    Unlikely,
}

/// <param name="Margin">How far inside what the sky and telescope allow (magnitudes): bigger is easier, below 0 out of reach.</param>
/// <param name="Detail">Why, in a short sentence.</param>
public sealed record VisibilityRating(Visibility Level, double Margin, string Detail)
{
    public string Label => Level switch
    {
        Visibility.Easy => "Easy",
        Visibility.Good => "Good",
        Visibility.Challenging => "Challenging",
        _ => "Unlikely",
    };
}

/// <summary>
/// Rates how well an object will show in the telescope under the sky there is: the site's light pollution,
/// the Moon and twilight at the object's place in the sky, and the air it is seen through.
/// <para>
/// Stars, planets and small objects are compared with the faintest star the telescope reaches against that
/// sky. Galaxies and nebulae are spread out, so what matters is how their surface brightness compares with
/// the sky's: a telescope does not make either brighter per square arcsecond, but a bigger one (and a bigger
/// object) lets the eye pick out a fainter glow. The thresholds are a rule of thumb, set so that familiar
/// objects come out as observers find them (M 101 needs a dark sky, M 57 and M 13 show from a suburb).
/// </para>
/// </summary>
public static class ObjectVisibility
{
    // A concentrated object's centre is brighter than its average over the catalogued size, and that
    // centre is what is seen first.
    private const double ConcentrationBonus = 1.0;

    // How much brighter than the telescope's limit a concentrated object's total light has to be for its
    // centre to show regardless of its average surface brightness.
    private const double CoreShowsThrough = 5.5;

    // How much more light a small glow needs than a star to be seen as easily.
    private const double DiffusePenalty = 1.5;

    // An open cluster is seen as its stars, the brightest of which are roughly 3 magnitudes fainter than the
    // cluster's combined light.
    private const double ClusterStarOffset = 3.0;

    /// <param name="magnitude">The object's visual magnitude (null: unknown, so no rating).</param>
    /// <param name="sizeArcmin">Its longest dimension (null: unknown, so it is rated as a small object).</param>
    /// <param name="where">Where it is in the sky; below 10° it is rated as if 10° up.</param>
    public static VisibilityRating? Rate(ObjectKind kind, double? magnitude, double? sizeArcmin,
        HorizontalCoordinates where, SkyConditions sky, double apertureMm)
    {
        if (kind == ObjectKind.Sun) return null;
        var at = where.AltDeg >= 10 ? where : where with { AltDeg = 10 };
        double skySqm = sky.SqmAt(at);

        if (kind == ObjectKind.DarkNebula)
        {
            // Seen only as a lack of the stars and glow behind it: needs a truly dark sky.
            double m = skySqm - 21.3;
            return Grade(m * 2, $"A dark nebula: it needs a dark sky (yours is SQM {skySqm:0.0} there).");
        }
        if (magnitude is not { } mag) return null;

        double extinction = SkyBrightness.ExtinctionPerAirmass * (SkyBrightness.Airmass(at.AltDeg) - 1);
        double seen = mag + extinction;
        double limit = SkyBrightness.TelescopeLimit(skySqm, apertureMm);

        bool extended = sizeArcmin is > 1.5 && kind is ObjectKind.Galaxy or ObjectKind.GlobularCluster or ObjectKind.Nebula
            or ObjectKind.ClusterNebula or ObjectKind.PlanetaryNebula or ObjectKind.SupernovaRemnant or ObjectKind.Other;

        if (kind is ObjectKind.OpenCluster or ObjectKind.StarCloud)
        {
            double brightest = seen + ClusterStarOffset;
            return Grade(limit - brightest, $"Its brighter stars are around magnitude {brightest:0.0}; your telescope reaches {limit:0.0} here.");
        }

        if (!extended)
        {
            // A small object's light is concentrated almost like a star's; unknown sizes count as small, but
            // a deep-sky object never as sharp as a star.
            double effective = seen + (kind is ObjectKind.Star or ObjectKind.DoubleStar or ObjectKind.Planet or ObjectKind.Moon ? 0 : DiffusePenalty);
            return Grade(limit - effective,
                $"Magnitude {seen:0.0} at this height; your telescope reaches {limit:0.0} here.");
        }

        double size = sizeArcmin!.Value;
        double minor = kind switch
        {
            ObjectKind.Galaxy => size * 0.5,                          // mostly tilted discs
            ObjectKind.SupernovaRemnant when size > 60 => size * 0.1, // big remnants are thin arcs (the Veil)
            _ => size,
        };
        double areaArcsec2 = Math.PI / 4 * size * minor * 3600;
        double surface = seen + 2.5 * Math.Log10(areaArcsec2);
        // Galaxies, globulars, planetaries and nebulae around a cluster (M 42) are brightest in the middle;
        // a plain emission nebula (the North America) is an even glow.
        double core = kind is ObjectKind.Galaxy or ObjectKind.GlobularCluster or ObjectKind.ClusterNebula
            or ObjectKind.PlanetaryNebula ? ConcentrationBonus : 0;
        double contrast = surface - core - skySqm; // how much fainter than the sky, per square arcsecond
        double allowance = 2.0 + 1.5 * Math.Log10(Math.Max(apertureMm, 20) / 100) + 0.5 * Math.Log10(Math.Max(size, 1) / 10);
        double margin = (allowance - contrast) * 1.5; // on the same scale as a star's margin
        // A bright centre shows even where the rest is lost (M 31 and M 42 from a city): the brighter the
        // object's total light, the more of it the centre has.
        if (core > 0) margin = Math.Max(margin, limit - seen - CoreShowsThrough);
        // However small, a glow needs more light than a star to be seen: it never does better than a star
        // DiffusePenalty magnitudes brighter.
        margin = Math.Min(margin, limit - seen - DiffusePenalty);
        return Grade(margin,
            $"Surface brightness {surface:0.0} mag/arcsec² against a sky of {skySqm:0.0} here" +
            (margin < 0 ? ": too faint for this sky." : "."));
    }

    private static VisibilityRating Grade(double margin, string detail) => new(margin switch
    {
        >= 3 => Visibility.Easy,
        >= 1.5 => Visibility.Good,
        >= 0 => Visibility.Challenging,
        _ => Visibility.Unlikely,
    }, margin, detail);
}
