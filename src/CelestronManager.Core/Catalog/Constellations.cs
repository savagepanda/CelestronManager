using System.Globalization;
using CelestronManager.Core.Astronomy;

namespace CelestronManager.Core.Catalog;

/// <summary>Where a constellation's name goes (J2000).</summary>
public sealed record ConstellationLabel(string Name, EquatorialCoordinates Position);

/// <summary>
/// A constellation's stick figure: line strips through its brighter stars (J2000), and its name.
/// Serpens has two labels, one for each of its parts (Caput and Cauda).
/// </summary>
public sealed record ConstellationFigure(string Abbreviation, IReadOnlyList<ConstellationLabel> Labels,
    IReadOnlyList<IReadOnlyList<EquatorialCoordinates>> Lines)
{
    public string Name => Labels[0].Name;
}

/// <summary>
/// The 88 constellations' stick figures and names, from Data/constellations.txt
/// (d3-celestial by Olaf Frohn, BSD-3-Clause; rebuilt by tools/build_constellations.py).
/// </summary>
public static class Constellations
{
    private static readonly Lazy<IReadOnlyList<ConstellationFigure>> Embedded = new(LoadEmbedded);

    /// <summary>All figures, loaded once from the embedded data file.</summary>
    public static IReadOnlyList<ConstellationFigure> All => Embedded.Value;

    private static IReadOnlyList<ConstellationFigure> LoadEmbedded()
    {
        var asm = typeof(Constellations).Assembly;
        string resource = asm.GetManifestResourceNames().Single(n => n.EndsWith("constellations.txt", StringComparison.Ordinal));
        using var reader = new StreamReader(asm.GetManifestResourceStream(resource)!);
        return Load(reader);
    }

    /// <summary>
    /// Reads "N;Abbr;Name;RaHours;DecDeg" (label) and "L;Abbr;ra,dec ra,dec ..." (one line strip) rows.
    /// A constellation in two parts (Serpens) has a label row for each.
    /// </summary>
    public static IReadOnlyList<ConstellationFigure> Load(TextReader reader)
    {
        var labels = new Dictionary<string, List<ConstellationLabel>>(StringComparer.Ordinal);
        var lines = new Dictionary<string, List<IReadOnlyList<EquatorialCoordinates>>>(StringComparer.Ordinal);
        var order = new List<string>();
        string? row;
        while ((row = reader.ReadLine()) is not null)
        {
            if (row.Length == 0 || row[0] == '#') continue;
            var c = row.Split(';');
            if (c[0] == "N" && c.Length >= 5)
            {
                if (!labels.TryGetValue(c[1], out var list)) labels[c[1]] = list = [];
                list.Add(new ConstellationLabel(c[2], new EquatorialCoordinates(Num(c[3]), Num(c[4]))));
            }
            else if (c[0] == "L" && c.Length >= 3)
            {
                var strip = c[2].Split(' ', StringSplitOptions.RemoveEmptyEntries)
                    .Select(p => p.Split(','))
                    .Select(p => new EquatorialCoordinates(Num(p[0]), Num(p[1])))
                    .ToArray();
                if (strip.Length < 2) continue;
                if (!lines.TryGetValue(c[1], out var list))
                {
                    lines[c[1]] = list = [];
                    order.Add(c[1]);
                }
                list.Add(strip);
            }
        }
        return order
            .Where(labels.ContainsKey)
            .Select(id => new ConstellationFigure(id, labels[id], lines[id]))
            .ToArray();

        static double Num(string s) => double.Parse(s, CultureInfo.InvariantCulture);
    }
}
