using System.Text.Json;
using OpenGoTo.Core.Astronomy;
using OpenGoTo.Core.Horizon;

namespace OpenGoTo.Core.Landmarks;

/// <summary>
/// Landmarks kept per observing location (what can be seen from the back yard is not what can be seen
/// from a dark site), in a JSON file. A landmark belongs to a location within
/// <see cref="HorizonStore.SameSiteKm"/> of where it was added.
/// </summary>
public sealed class LandmarkStore
{
    /// <summary>At most this many landmarks for one location.</summary>
    public const int MaxPerSite = 20;

    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = false };
    private readonly string? _path;
    private readonly List<Entry> _entries;

    private LandmarkStore(string? path, List<Entry> entries)
    {
        _path = path;
        _entries = entries;
    }

    /// <summary>A store that is never written to disk (tests, screenshot runs).</summary>
    public static LandmarkStore InMemory() => new(null, []);

    /// <summary>Reads the file; a missing or unreadable file gives an empty store that will be written there.</summary>
    public static LandmarkStore Load(string path)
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
        entries.RemoveAll(e => e.Landmark is null || string.IsNullOrEmpty(e.Landmark.Id));
        return new LandmarkStore(path, entries);
    }

    /// <summary>The landmarks added at this location, in the order they were added.</summary>
    public IReadOnlyList<Landmark> Find(ObserverLocation site) =>
        _entries.Where(e => Near(e, site)).Select(e => e.Landmark).ToList();

    /// <summary>Adds a landmark for this location (replacing one with the same id) and saves the file.</summary>
    public void Add(ObserverLocation site, Landmark landmark)
    {
        _entries.RemoveAll(e => e.Landmark.Id == landmark.Id);
        _entries.Add(new Entry(site.LatitudeDeg, site.LongitudeDeg, landmark));
        var here = _entries.Where(e => Near(e, site)).ToList();
        foreach (var old in here.Take(Math.Max(0, here.Count - MaxPerSite))) _entries.Remove(old);
        Save();
    }

    /// <summary>Forgets a landmark; false if there was none with that id.</summary>
    public bool Remove(string id)
    {
        bool removed = _entries.RemoveAll(e => e.Landmark.Id == id) > 0;
        if (removed) Save();
        return removed;
    }

    private static bool Near(Entry e, ObserverLocation site) =>
        Geodesy.GroundDistanceKm(e.LatitudeDeg, e.LongitudeDeg, site.LatitudeDeg, site.LongitudeDeg) < HorizonStore.SameSiteKm;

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

    private sealed record Entry(double LatitudeDeg, double LongitudeDeg, Landmark Landmark);
}
