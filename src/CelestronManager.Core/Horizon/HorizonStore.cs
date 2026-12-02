using System.Text.Json;
using CelestronManager.Core.Astronomy;
using static CelestronManager.Core.Astronomy.AstroMath;

namespace CelestronManager.Core.Horizon;

/// <summary>
/// Skylines kept per observing location (a back yard and a dark site have different trees), in a
/// JSON file. A skyline belongs to a location within <see cref="SameSiteKm"/> of where it was traced.
/// </summary>
public sealed class HorizonStore
{
    /// <summary>Locations closer than this share a skyline: moving the telescope across a garden keeps it.</summary>
    public const double SameSiteKm = 0.3;

    private readonly string? _path;
    private readonly List<Entry> _entries;

    private HorizonStore(string? path, List<Entry> entries)
    {
        _path = path;
        _entries = entries;
    }

    /// <summary>A store that is never written to disk (tests, screenshot runs).</summary>
    public static HorizonStore InMemory() => new(null, []);

    /// <summary>Reads the file; a missing or unreadable file gives an empty store that will be written there.</summary>
    public static HorizonStore Load(string path)
    {
        List<Entry> entries = [];
        try
        {
            if (File.Exists(path))
                entries = JsonSerializer.Deserialize<List<Entry>>(File.ReadAllText(path), JsonOptions) ?? [];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
        }
        entries.RemoveAll(e => e.Altitudes is not { Length: HorizonProfile.Bins });
        return new HorizonStore(path, entries);
    }

    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = false };

    /// <summary>The skyline for this location (the nearest one traced within <see cref="SameSiteKm"/>), or an empty one.</summary>
    public HorizonProfile Find(ObserverLocation site) => FindEntry(site) is { } e ? new HorizonProfile(e.Altitudes) : HorizonProfile.Empty;

    /// <summary>When the skyline for this location was last changed; null if there is none.</summary>
    public DateTime? UpdatedUtc(ObserverLocation site) => FindEntry(site)?.UpdatedUtc;

    /// <summary>Stores the skyline for this location (replacing the one there) and saves the file.</summary>
    public void Set(ObserverLocation site, HorizonProfile profile, DateTime utc)
    {
        _entries.RemoveAll(e => DistanceKm(e.LatitudeDeg, e.LongitudeDeg, site) < SameSiteKm);
        if (!profile.IsEmpty)
            _entries.Add(new Entry(site.LatitudeDeg, site.LongitudeDeg, utc, [.. profile.Altitudes]));
        Save();
    }

    /// <summary>Forgets the skyline for this location.</summary>
    public void Remove(ObserverLocation site) => Set(site, HorizonProfile.Empty, DateTime.UtcNow);

    private Entry? FindEntry(ObserverLocation site) =>
        _entries.Select(e => (Entry: e, Km: DistanceKm(e.LatitudeDeg, e.LongitudeDeg, site)))
            .Where(x => x.Km < SameSiteKm)
            .OrderBy(x => x.Km)
            .Select(x => x.Entry)
            .FirstOrDefault();

    private void Save()
    {
        if (_path is null) return;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            File.WriteAllText(_path, JsonSerializer.Serialize(_entries, JsonOptions));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    /// <summary>Great-circle distance in km (haversine).</summary>
    private static double DistanceKm(double lat, double lon, ObserverLocation site)
    {
        double dLat = (site.LatitudeDeg - lat) * DegToRad, dLon = (site.LongitudeDeg - lon) * DegToRad;
        double a = Math.Pow(Math.Sin(dLat / 2), 2) + CosD(lat) * CosD(site.LatitudeDeg) * Math.Pow(Math.Sin(dLon / 2), 2);
        return 2 * 6371 * Math.Asin(Math.Min(1, Math.Sqrt(a)));
    }

    private sealed record Entry(double LatitudeDeg, double LongitudeDeg, DateTime UpdatedUtc, double?[] Altitudes);
}
