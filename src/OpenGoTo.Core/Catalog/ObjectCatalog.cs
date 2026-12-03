using System.Globalization;
using System.Reflection;
using OpenGoTo.Core.Astronomy;

namespace OpenGoTo.Core.Catalog;

/// <summary>
/// All selectable objects: solar-system bodies, bright stars (Yale BSC, V &lt;= 3.5) and
/// deep-sky objects (OpenNGC, including all Messier objects).
/// </summary>
public sealed class ObjectCatalog
{
    private readonly List<CelestialObject> _objects;
    private readonly Dictionary<string, CelestialObject> _byKey = new(StringComparer.Ordinal);
    private readonly List<(string Key, CelestialObject Obj)> _searchKeys = [];

    private ObjectCatalog(List<CelestialObject> objects)
    {
        _objects = objects;
        foreach (var o in objects)
        {
            foreach (var key in new[] { o.Id, o.Name }.Concat(o.Aliases).Select(Normalize).Distinct())
            {
                _byKey.TryAdd(key, o);
                _searchKeys.Add((key, o));
            }
        }
    }

    public IReadOnlyList<CelestialObject> Objects => _objects;

    public static ObjectCatalog LoadEmbedded()
    {
        var asm = typeof(ObjectCatalog).Assembly;
        string resource = asm.GetManifestResourceNames().Single(n => n.EndsWith("catalog.csv", StringComparison.Ordinal));
        using var stream = asm.GetManifestResourceStream(resource)!;
        using var reader = new StreamReader(stream);
        return Load(reader);
    }

    public static ObjectCatalog Load(TextReader reader)
    {
        var objects = new List<CelestialObject>();
        foreach (SolarSystemBody body in Enum.GetValues<SolarSystemBody>())
            objects.Add(new SolarSystemObject(body));

        bool headerSeen = false;
        string? line;
        while ((line = reader.ReadLine()) is not null)
        {
            if (line.Length == 0 || line[0] == '#') continue;
            if (!headerSeen) { headerSeen = true; continue; }
            var c = line.Split(';');
            if (c.Length < 8) continue;
            var kind = Enum.Parse<ObjectKind>(c[2]);
            var coords = new EquatorialCoordinates(
                double.Parse(c[3], CultureInfo.InvariantCulture),
                double.Parse(c[4], CultureInfo.InvariantCulture));
            double? mag = c[5].Length > 0 ? double.Parse(c[5], CultureInfo.InvariantCulture) : null;
            var aliases = c[7].Split('|', StringSplitOptions.RemoveEmptyEntries);
            double? size = c.Length > 8 && c[8].Length > 0 ? double.Parse(c[8], CultureInfo.InvariantCulture) : null;
            objects.Add(new FixedObject(c[0], c[1], kind, coords, mag, c[6], aliases, size > 0 ? size : null));
        }
        return new ObjectCatalog(objects);
    }

    /// <summary>Case/space-insensitive key: "m31", "M 31", "M031" all normalise to "M31".</summary>
    public static string Normalize(string s)
    {
        Span<char> buffer = stackalloc char[s.Length];
        int n = 0;
        foreach (char ch in s)
            if (char.IsLetterOrDigit(ch))
                buffer[n++] = char.ToUpperInvariant(ch);
        var key = new string(buffer[..n]);
        // Drop leading zeros of catalogue numbers: M031 -> M31, NGC0224 -> NGC224.
        int i = 0;
        while (i < key.Length && char.IsLetter(key[i])) i++;
        if (i > 0 && i < key.Length && key[i] == '0')
        {
            int j = i;
            while (j < key.Length - 1 && key[j] == '0') j++;
            if (char.IsDigit(key[j])) key = key[..i] + key[j..];
        }
        return key;
    }

    public CelestialObject? Find(string idOrName) =>
        _byKey.TryGetValue(Normalize(idOrName), out var o) ? o : null;

    /// <summary>
    /// Search by designation or name. Exact matches first, then prefix matches, then substring matches;
    /// within each group, brighter and better-known (solar system, stars, Messier) objects first.
    /// </summary>
    public IReadOnlyList<CelestialObject> Search(string query, int limit = 200)
    {
        string q = Normalize(query);
        if (q.Length == 0) return [];

        var best = new Dictionary<CelestialObject, int>(ReferenceEqualityComparer.Instance);
        foreach (var (key, obj) in _searchKeys)
        {
            int rank;
            if (key == q) rank = 0;
            else if (key.StartsWith(q, StringComparison.Ordinal))
            {
                // "M1" should not rank "M101" above "M1" itself, nor above names starting with M1...
                rank = char.IsDigit(q[^1]) && key.Length > q.Length && char.IsDigit(key[q.Length]) ? 2 : 1;
            }
            else if (q.Length >= 3 && key.Contains(q, StringComparison.Ordinal)) rank = 3;
            else continue;

            if (!best.TryGetValue(obj, out int existing) || rank < existing)
                best[obj] = rank;
        }

        return best
            .OrderBy(kv => kv.Value)
            .ThenBy(kv => Prominence(kv.Key))
            .ThenBy(kv => (kv.Key as FixedObject)?.Magnitude ?? 99)
            .Take(limit)
            .Select(kv => kv.Key)
            .ToList();
    }

    private static int Prominence(CelestialObject o) => o switch
    {
        SolarSystemObject => 0,
        { IsMessier: true } => 1,
        { Kind: ObjectKind.Star } => 2,
        _ => 3,
    };
}
