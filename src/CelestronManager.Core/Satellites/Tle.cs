using System.Globalization;

namespace CelestronManager.Core.Satellites;

/// <summary>
/// A two-line element set: a satellite's orbit at one moment (its epoch), as published by
/// NORAD / CelesTrak. Angles are in degrees, the mean motion in revolutions per day.
/// </summary>
public sealed record Tle(
    string Name,
    int CatalogNumber,
    DateTime EpochUtc,
    double BStar,
    double InclinationDeg,
    double RaanDeg,
    double Eccentricity,
    double ArgPerigeeDeg,
    double MeanAnomalyDeg,
    double MeanMotionRevPerDay,
    string Line1,
    string Line2)
{
    /// <summary>Orbital period in minutes.</summary>
    public double PeriodMinutes => 1440.0 / MeanMotionRevPerDay;

    /// <summary>Parses one element set: an optional name line followed by lines 1 and 2.</summary>
    public static Tle Parse(string? name, string line1, string line2)
    {
        line1 = line1.TrimEnd();
        line2 = line2.TrimEnd();
        if (line1.Length < 64 || line1[0] != '1' || line2.Length < 63 || line2[0] != '2')
            throw new FormatException("Not a two-line element set.");
        if (!ChecksumOk(line1) || !ChecksumOk(line2))
            throw new FormatException("Bad checksum in a two-line element set.");

        int catalog = ParseCatalogNumber(line1.Substring(2, 5));
        if (ParseCatalogNumber(line2.Substring(2, 5)) != catalog)
            throw new FormatException("The two lines are for different satellites.");

        int year2 = int.Parse(line1.Substring(18, 2), CultureInfo.InvariantCulture);
        double day = Number(line1.Substring(20, 12));
        int year = year2 < 57 ? 2000 + year2 : 1900 + year2;
        var epoch = new DateTime(year, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddDays(day - 1);

        return new Tle(
            string.IsNullOrWhiteSpace(name) ? catalog.ToString(CultureInfo.InvariantCulture) : StripNamePrefix(name),
            catalog,
            epoch,
            ImpliedExponent(line1.Substring(53, 8)),
            Number(line2.Substring(8, 8)),
            Number(line2.Substring(17, 8)),
            Number("0." + line2.Substring(26, 7).Trim()),
            Number(line2.Substring(34, 8)),
            Number(line2.Substring(43, 8)),
            Number(line2.Substring(52, 11)),
            line1,
            line2);
    }

    /// <summary>Reads every element set in a file in the usual three-line (name, 1, 2) or two-line form.</summary>
    public static List<Tle> ParseMany(string text)
    {
        var result = new List<Tle>();
        var lines = text.Split('\n').Select(l => l.TrimEnd('\r')).Where(l => l.Trim().Length > 0).ToList();
        for (int i = 0; i < lines.Count; i++)
        {
            if (!lines[i].StartsWith("1 ", StringComparison.Ordinal) || i + 1 >= lines.Count || !lines[i + 1].StartsWith("2 ", StringComparison.Ordinal))
                continue;
            string? name = i > 0 && !lines[i - 1].StartsWith("1 ", StringComparison.Ordinal) && !lines[i - 1].StartsWith("2 ", StringComparison.Ordinal)
                ? lines[i - 1] : null;
            try { result.Add(Parse(name, lines[i], lines[i + 1])); }
            catch (FormatException) { /* skip a damaged entry */ }
            i++;
        }
        return result;
    }

    // "0 ISS (ZARYA)" in some three-line files.
    private static string StripNamePrefix(string name)
    {
        name = name.Trim();
        return name.StartsWith("0 ", StringComparison.Ordinal) ? name[2..].Trim() : name;
    }

    /// <summary>Catalogue numbers past 99999 use a letter for the first digit (the "Alpha-5" scheme: A = 10, skipping I and O).</summary>
    internal static int ParseCatalogNumber(string field)
    {
        field = field.Trim();
        if (field.Length > 0 && char.IsLetter(field[0]))
        {
            const string letters = "ABCDEFGHJKLMNPQRSTUVWXYZ";
            int lead = letters.IndexOf(char.ToUpperInvariant(field[0]));
            if (lead < 0) throw new FormatException("Bad catalogue number.");
            return (lead + 10) * 10000 + int.Parse(field[1..], CultureInfo.InvariantCulture);
        }
        return int.Parse(field, CultureInfo.InvariantCulture);
    }

    private static double Number(string s) => double.Parse(s.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture);

    /// <summary>" 28098-4" means 0.28098e-4.</summary>
    private static double ImpliedExponent(string s)
    {
        s = s.Trim();
        if (s.Length == 0) return 0;
        int sign = 1;
        if (s[0] is '-' or '+') { if (s[0] == '-') sign = -1; s = s[1..]; }
        int exp = s.LastIndexOfAny(['-', '+']);
        if (exp <= 0) return sign * Number("0." + s);
        double mantissa = Number("0." + s[..exp]);
        int e = int.Parse(s[exp..], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture);
        return sign * mantissa * Math.Pow(10, e);
    }

    private static bool ChecksumOk(string line)
    {
        if (line.Length < 69 || !char.IsDigit(line[68])) return true; // no checksum given
        int sum = 0;
        for (int i = 0; i < 68; i++)
        {
            char c = line[i];
            if (char.IsDigit(c)) sum += c - '0';
            else if (c == '-') sum += 1;
        }
        return sum % 10 == line[68] - '0';
    }
}
