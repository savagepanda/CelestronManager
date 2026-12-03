using System.Globalization;
using System.Text.RegularExpressions;

namespace OpenGoTo.Core.Optics;

/// <summary>An eyepiece: its focal length, how wide a view it shows (apparent field) and an optional name.</summary>
public sealed record Eyepiece(double FocalLengthMm, double ApparentFieldDeg, string Name = "")
{
    public const double DefaultApparentFieldDeg = 50;

    /// <summary>"25 mm" or "25 mm Plössl".</summary>
    public string Label => $"{FocalLengthMm.ToString("0.#", CultureInfo.InvariantCulture)} mm" + (Name.Length > 0 ? " " + Name : "");

    /// <summary>"25 mm 50°" or "25 mm 50° Plössl", as typed in the settings.</summary>
    public override string ToString() =>
        $"{FocalLengthMm.ToString("0.#", CultureInfo.InvariantCulture)} mm {ApparentFieldDeg.ToString("0.#", CultureInfo.InvariantCulture)}°" +
        (Name.Length > 0 ? " " + Name : "");

    /// <summary>
    /// Reads a list typed as text, one eyepiece per line or separated by commas: the focal length,
    /// then the apparent field (50° if left out), then any name. "25 mm 50° Plössl, 9 52, 6mm 82".
    /// Entries that don't start with a sensible focal length are skipped and listed in <paramref name="problems"/>.
    /// </summary>
    public static List<Eyepiece> ParseList(string text, out List<string> problems)
    {
        var list = new List<Eyepiece>();
        problems = [];
        foreach (var raw in text.Split([',', ';', '\n', '\r'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var m = Entry.Match(raw);
            if (!m.Success || !double.TryParse(m.Groups["fl"].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double fl) || fl < 1 || fl > 100)
            {
                problems.Add(raw);
                continue;
            }
            double afov = DefaultApparentFieldDeg;
            if (m.Groups["af"].Success)
            {
                afov = double.Parse(m.Groups["af"].Value, CultureInfo.InvariantCulture);
                if (afov < 20 || afov > 120) { problems.Add(raw); continue; }
            }
            string name = m.Groups["name"].Value.Trim();
            if (name.Length > 40) name = name[..40];
            list.Add(new Eyepiece(fl, afov, name));
            if (list.Count == 30) break;
        }
        return list;
    }

    public static string FormatList(IEnumerable<Eyepiece> eyepieces) => string.Join(", ", eyepieces);

    private static readonly Regex Entry = new(
        @"^(?<fl>\d+(\.\d+)?)\s*(mm)?(\s+(?<af>\d+(\.\d+)?)\s*(°|deg)?)?(\s+(?<name>.*))?$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
}

/// <summary>The telescope's optics: the main mirror or lens, and the eyepieces to choose from.</summary>
public sealed record TelescopeOptics(double ApertureMm, double FocalLengthMm, IReadOnlyList<Eyepiece> Eyepieces)
{
    /// <summary>The widest a dark-adapted eye's pupil opens; a wider exit pupil wastes light.</summary>
    public const double EyePupilMm = 7;

    /// <summary>Beyond about this, the air's unsteadiness (seeing) blurs any telescope.</summary>
    public const double SeeingLimitX = 350;

    /// <summary>The most useful magnification: about 2× the aperture in mm, and no more than the air allows.</summary>
    public double MaxUsefulMagnification => Math.Min(2 * ApertureMm, SeeingLimitX);

    /// <summary>What an eyepiece gives in this telescope.</summary>
    public EyepieceView View(Eyepiece e)
    {
        double mag = FocalLengthMm / e.FocalLengthMm;
        return new EyepieceView(e, mag, e.ApparentFieldDeg / mag, ApertureMm / mag);
    }

    /// <summary>The views of all eyepieces, lowest power first.</summary>
    public List<EyepieceView> Views() => Eyepieces.Select(View).OrderBy(v => v.Magnification).ToList();
}

/// <summary>An eyepiece in a telescope: magnification, true field (degrees of sky) and exit pupil.</summary>
public sealed record EyepieceView(Eyepiece Eyepiece, double Magnification, double TrueFieldDeg, double ExitPupilMm)
{
    /// <summary>"25 mm (81×, 0.62° field)".</summary>
    public string Short => $"{Eyepiece.Label} ({Magnification:0}×, {FieldText(TrueFieldDeg)} field)";

    public static string FieldText(double deg) => deg >= 1 ? $"{deg:0.0}°" : deg >= 0.1 ? $"{deg:0.00}°" : $"{deg * 60:0}′";
}
