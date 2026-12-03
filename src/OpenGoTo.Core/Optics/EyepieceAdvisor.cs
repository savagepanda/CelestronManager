using OpenGoTo.Core.Catalog;

namespace OpenGoTo.Core.Optics;

/// <summary>Which eyepiece to use, and why, in a line or two.</summary>
public sealed record EyepieceAdvice(EyepieceView? Best, string Text);

/// <summary>
/// Picks an eyepiece for what is being looked at. For the sky's objects that is a matter of the
/// object's size and kind: the field has to hold it, and each kind has a magnification it looks best
/// at (described by the exit pupil: big for faint glows, small for planets and double stars). For a
/// satellite or aircraft it is the field that matters: it has to be wide enough to keep a fast mover
/// in view despite the telescope's pointing error, so the advice is a wide eyepiece to find it and
/// the highest power that still holds it.
/// </summary>
public static class EyepieceAdvisor
{
    public const string NoEyepieces = "Add your eyepieces in Settings to get a suggestion.";

    /// <summary>The Moon as the eye sees it, to compare magnified views with (arcminutes).</summary>
    private const double MoonArcmin = 31;

    /// <summary>The share of the field an object should fill at most, so it can be found and framed.</summary>
    private const double FillLimit = 0.8;

    public static EyepieceAdvice ForObject(TelescopeOptics optics, ObjectKind kind, double? sizeArcmin)
    {
        var views = optics.Views();
        if (views.Count == 0) return new(null, NoEyepieces);
        if (kind == ObjectKind.Sun)
            return new(null, "Only with a proper solar filter over the front of the telescope: never look at the Sun without one.");

        var usable = Usable(optics, views);
        var (idealPupil, why) = Ideal(kind);
        var fitting = sizeArcmin is { } s ? usable.Where(v => s <= FillLimit * v.TrueFieldDeg * 60).ToList() : usable;
        if (fitting.Count == 0)
        {
            var widest = views.MaxBy(v => v.TrueFieldDeg)!;
            return new(widest, $"{widest.Short}: it is {Angle(sizeArcmin!.Value * 60)} across, wider than this field, so sweep across it.");
        }
        var best = fitting.MinBy(v => Math.Abs(Math.Log(v.ExitPupilMm / idealPupil)))!;
        // Small things: also say how big they look magnified.
        string size = sizeArcmin is { } a ? $" It is {Angle(a * 60)} across" + (a < 10
            ? $"; at {best.Magnification:0}× it looks {MoonCompare(a * best.Magnification)}." : ".") : "";
        return new(best, $"{best.Short}: {why}.{size}");
    }

    /// <summary>
    /// For a satellite or aircraft: <paramref name="sizeM"/> its length or wingspan (if known),
    /// <paramref name="rangeKm"/> how far away it is and <paramref name="rateDegPerSec"/> how fast the
    /// telescope has to turn to follow it.
    /// </summary>
    public static EyepieceAdvice ForMover(TelescopeOptics optics, double? sizeM, double rangeKm, double rateDegPerSec, bool aircraft)
    {
        var views = optics.Views();
        if (views.Count == 0) return new(null, NoEyepieces);

        // How far off the telescope may point: a typical alt-az alignment (0.1-0.2°) and orbit or position
        // errors, plus lag that grows with speed. Aircraft positions arrive a second or more late and are
        // flown on in between, so they lag more.
        double errorDeg = aircraft ? 0.15 + rateDegPerSec * 1.0 : 0.15 + rateDegPerSec * 0.15;
        double sizeDeg = sizeM is { } m && rangeKm > 0 ? m / (rangeKm * 1000) * 180 / Math.PI : 0;
        double needed = sizeDeg + 2 * errorDeg;

        var widest = views.MaxBy(v => v.TrueFieldDeg)!;
        var keep = Usable(optics, views).Where(v => v.TrueFieldDeg >= needed).MaxBy(v => v.Magnification);
        string text;
        if (keep is null)
            text = $"Hard to keep in view: it needs about {EyepieceView.FieldText(needed)} of field and your widest is the {widest.Short}. " +
                   "Get it in the finder first.";
        else if (keep == widest)
            text = $"{widest.Short}: it needs a wide field to stay in view.";
        else
            text = $"Find it with the {widest.Short}, then the {keep.Short} once the telescope follows it steadily.";

        if (sizeDeg > 0)
        {
            var at = keep ?? widest;
            double apparentArcmin = sizeDeg * 60 * at.Magnification;
            text += $" It is {Angle(sizeDeg * 3600)} across" + (sizeDeg > FillLimit * at.TrueFieldDeg
                ? $", more than the field of the {at.Eyepiece.Label}."
                : $"; at {at.Magnification:0}× it looks {MoonCompare(apparentArcmin)}.");
        }
        return new(keep ?? widest, text);
    }

    /// <summary>Eyepieces up to the most useful magnification (or the lowest-power one if all go beyond it).</summary>
    private static List<EyepieceView> Usable(TelescopeOptics optics, List<EyepieceView> views)
    {
        var usable = views.Where(v => v.Magnification <= optics.MaxUsefulMagnification * 1.05).ToList();
        return usable.Count > 0 ? usable : [views[0]];
    }

    /// <summary>The exit pupil each kind looks best at, and why.</summary>
    private static (double PupilMm, string Why) Ideal(ObjectKind kind) => kind switch
    {
        ObjectKind.Star => (TelescopeOptics.EyePupilMm, "low power makes it easy to centre (a star stays a point at any power)"),
        ObjectKind.DoubleStar => (0.6, "high power to split the pair"),
        ObjectKind.Planet => (0.7, "as much power as the air holds steady; go lower if it shimmers"),
        ObjectKind.Moon => (1.5, "medium power shows the craters along the shadow line"),
        ObjectKind.Galaxy => (2.5, "medium power darkens the sky around it"),
        ObjectKind.GlobularCluster => (1.2, "higher power starts to show its stars"),
        ObjectKind.OpenCluster => (3, "low to medium power frames the cluster"),
        ObjectKind.PlanetaryNebula => (1, "it is small and bright, so takes high power"),
        ObjectKind.Nebula or ObjectKind.ClusterNebula or ObjectKind.SupernovaRemnant or ObjectKind.DarkNebula or ObjectKind.StarCloud
            => (4, "low power for a large faint glow"),
        _ => (2.5, "medium power"),
    };

    /// <summary>"45″" or "3.2′" or "1.5°".</summary>
    public static string Angle(double arcsec) =>
        arcsec < 90 ? $"{arcsec:0}″" : arcsec < 5400 ? $"{arcsec / 60:0.#}′" : $"{arcsec / 3600:0.#}°";

    /// <summary>How big something looking <paramref name="arcmin"/> across seems, next to the Moon.</summary>
    private static string MoonCompare(double arcmin)
    {
        double r = arcmin / MoonArcmin;
        if (r >= 1.5) return $"{(r < 3 ? r.ToString("0.#") : r.ToString("0"))}× as wide as the Moon looks to the eye";
        if (r >= 0.67) return "about as wide as the Moon looks to the eye";
        return $"{1 / r:0}× narrower than the Moon looks to the eye";
    }
}
