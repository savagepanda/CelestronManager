using System.Globalization;
using System.IO.Compression;
using System.Net.Http;
using System.Text;

namespace CelestronManager.Core.Satellites;

/// <summary>
/// How bright a satellite is in itself: its magnitude 1000 km away and fully lit (the Quicksat
/// convention), and whether that is a measured value or a guess from its size or kind.
/// </summary>
public readonly record struct StandardMagnitude(double Value, bool Estimated);

/// <summary>
/// Standard magnitudes of satellites, from Mike McCants' Quicksat list (mmccants.org, free, no account):
/// observers' estimates for about 25,000 objects, and the radar size of many more. Downloaded once a
/// month and kept on disk next to the orbits. Objects not in it get a guess from their kind.
/// </summary>
public sealed class SatelliteMagnitudes
{
    public const string Attribution = "Satellite brightness: Mike McCants' Quicksat magnitudes";
    private const string Url = "https://www.mmccants.org/programs/qsmag.zip";
    private static readonly TimeSpan MaxAge = TimeSpan.FromDays(30);
    private static readonly TimeSpan RetryAfterFailure = TimeSpan.FromHours(6);
    private static readonly HttpClient Http = CreateHttp();

    /// <summary>A line of the list: the magnitude and the radar cross-section (m²), when given.</summary>
    public readonly record struct Entry(double? Magnitude, double? RcsM2);

    private readonly string _folder;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private IReadOnlyDictionary<int, Entry>? _table;
    private DateTime _lastAttemptUtc = DateTime.MinValue;

    public SatelliteMagnitudes(string folder) => _folder = folder;

    /// <summary>The program's shared list, kept with the satellite orbits.</summary>
    public static SatelliteMagnitudes Shared { get; } = new(Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CelestronManager", "satellites"));

    private string FilePath => Path.Combine(_folder, "quicksat.mag");

    private static HttpClient CreateHttp()
    {
        var http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("CelestronManager/1.0");
        return http;
    }

    /// <summary>Whether the list is loaded (from disk or a download).</summary>
    public bool HasList => _table is { Count: > 0 };

    /// <summary>
    /// Loads the list, downloading it first if it is missing or a month old (and <paramref name="download"/> allows).
    /// Returns why the download failed, or null; the list on disk (if any) is still used then.
    /// </summary>
    public async Task<string?> EnsureAsync(bool download, CancellationToken ct)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            _table ??= ReadFile();
            var age = File.Exists(FilePath) ? DateTime.UtcNow - File.GetLastWriteTimeUtc(FilePath) : TimeSpan.MaxValue;
            if (!download || (_table.Count > 0 && age < MaxAge) || DateTime.UtcNow - _lastAttemptUtc < RetryAfterFailure)
                return null;

            _lastAttemptUtc = DateTime.UtcNow;
            try
            {
                byte[] zip = await Http.GetByteArrayAsync(Url, ct).ConfigureAwait(false);
                using var archive = new ZipArchive(new MemoryStream(zip), ZipArchiveMode.Read);
                var entry = archive.Entries.FirstOrDefault(e => e.Name.EndsWith(".mag", StringComparison.OrdinalIgnoreCase))
                    ?? throw new InvalidDataException("The download has no magnitude list in it.");
                string text;
                using (var reader = new StreamReader(entry.Open(), Encoding.Latin1)) text = await reader.ReadToEndAsync(ct).ConfigureAwait(false);
                var parsed = Parse(text);
                if (parsed.Count < 1000) throw new InvalidDataException("The magnitude list is nearly empty.");
                Directory.CreateDirectory(_folder);
                string tmp = FilePath + ".tmp";
                await File.WriteAllTextAsync(tmp, text, Encoding.Latin1, ct).ConfigureAwait(false);
                File.Move(tmp, FilePath, overwrite: true);
                _table = parsed;
                return null;
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException or InvalidDataException or UnauthorizedAccessException)
            {
                if (ct.IsCancellationRequested) throw;
                string why = ex is TaskCanceledException ? "timed out" : ex.Message;
                return $"Could not download satellite magnitudes ({why}).";
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    private Dictionary<int, Entry> ReadFile()
    {
        try
        {
            return File.Exists(FilePath) ? Parse(File.ReadAllText(FilePath, Encoding.Latin1)) : [];
        }
        catch (IOException)
        {
            return [];
        }
    }

    /// <summary>
    /// Reads the fixed columns of quicksat.mag: catalogue number (1-5, Alpha-5 past 99999),
    /// magnitude (34-38) and radar cross-section in m² (52-55). Lines without either are skipped.
    /// </summary>
    public static Dictionary<int, Entry> Parse(string text)
    {
        var table = new Dictionary<int, Entry>();
        foreach (var line in text.Split('\n'))
        {
            if (line.Length < 5 || !char.IsDigit(line[1])) continue;
            int number;
            try { number = Tle.ParseCatalogNumber(line[..5]); }
            catch (FormatException) { continue; }
            double? mag = Field(line, 33, 5), rcs = Field(line, 51, 4);
            if (rcs <= 0) rcs = null;
            if (mag is null && rcs is null) continue;
            table[number] = new Entry(mag, rcs);
        }
        return table;
    }

    private static double? Field(string line, int start, int length)
    {
        if (line.Length <= start) return null;
        string s = line.Substring(start, Math.Min(length, line.Length - start)).Trim().TrimEnd('\r');
        return double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out double v) ? v : null;
    }

    /// <summary>The standard magnitude of a satellite: from the list if it is there, else a guess.</summary>
    public StandardMagnitude For(Tle tle) => For(_table, tle.CatalogNumber, tle.Name);

    public static StandardMagnitude For(IReadOnlyDictionary<int, Entry>? table, int catalogNumber, string name)
    {
        if (table is not null && table.TryGetValue(catalogNumber, out var e))
        {
            if (e.Magnitude is { } m) return new(m, false);
            // Fitted to the ~3,800 objects in the list with both: brightness goes with area (±0.9 mag).
            if (e.RcsM2 is { } rcs) return new(6.3 - 2.5 * Math.Log10(rcs), true);
        }
        return new(GuessFromName(name), true);
    }

    // Typical values (full phase, 1000 km) for kinds of objects missing from the list; the generic
    // ones are the medians of the list's rocket bodies, debris and other objects.
    private static readonly (string Prefix, double Mag)[] Kinds =
    [
        ("ISS", -2.5),
        ("CSS", -1.0),          // Tiangong: about a quarter of the ISS's size
        ("SPACEMOBILE", 1.5),   // a 64 m² flat antenna
        ("BLUEBIRD", 1.5),
        ("PROGRESS", 3.0), ("SOYUZ", 3.0), ("TIANZHOU", 3.0), ("SHENZHOU", 3.0), ("SZ-", 3.0),
        ("CREW DRAGON", 3.0), ("DRAGON", 3.0), ("CYGNUS", 3.0),
        ("STARLINK", 4.5),
    ];

    private static double GuessFromName(string name)
    {
        string n = name.Trim().ToUpperInvariant();
        foreach (var (prefix, mag) in Kinds)
            if (n.StartsWith(prefix, StringComparison.Ordinal)) return mag;
        if (n.Contains(" R/B", StringComparison.Ordinal)) return 4.0;
        if (n.Contains(" DEB", StringComparison.Ordinal)) return 6.5;
        return 5.0;
    }
}
