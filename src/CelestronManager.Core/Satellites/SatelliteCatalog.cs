using System.Net.Http;

namespace CelestronManager.Core.Satellites;

/// <summary>
/// Orbital elements of the satellites worth a telescope: the space stations and CelesTrak's list of
/// the brightest satellites, downloaded from celestrak.org (free, no account) and kept on disk, so
/// they also work in the field. One copy is shared by every telescope the program drives.
/// <para>
/// Elements age: the ISS drifts a few kilometres a day from its prediction (about the field of view
/// of a telescope), so they are downloaded again when 12 hours old. CelesTrak asks for no more than that.
/// </para>
/// </summary>
public sealed class SatelliteCatalog
{
    public const string Attribution = "Satellite orbits: CelesTrak";
    private static readonly TimeSpan MaxAge = TimeSpan.FromHours(12);
    private static readonly TimeSpan RetryAfterFailure = TimeSpan.FromMinutes(30);
    private static readonly string[] Groups = ["stations", "visual"];
    private static readonly HttpClient Http = CreateHttp();

    private readonly string _folder;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private List<Tle>? _elements;
    private DateTime _lastAttemptUtc = DateTime.MinValue;

    public SatelliteCatalog(string folder) => _folder = folder;

    /// <summary>The program's shared catalogue, kept next to the map tiles.</summary>
    public static SatelliteCatalog Shared { get; } = new(Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CelestronManager", "satellites"));

    private string FilePath => Path.Combine(_folder, "elements.tle");

    private static HttpClient CreateHttp()
    {
        var http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("CelestronManager/1.0");
        return http;
    }

    /// <summary>When the elements on disk were downloaded; null if there are none.</summary>
    public DateTime? DownloadedUtc => File.Exists(FilePath) ? File.GetLastWriteTimeUtc(FilePath) : null;

    /// <summary>
    /// The elements, downloading fresh ones first if those on disk are old (and <paramref name="download"/> allows).
    /// Falls back to the ones on disk if the download fails; <c>Error</c> then says why.
    /// </summary>
    public async Task<(IReadOnlyList<Tle> Elements, string? Error)> GetAsync(bool download, CancellationToken ct)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            _elements ??= ReadFile();
            var age = DownloadedUtc is { } d ? DateTime.UtcNow - d : TimeSpan.MaxValue;
            bool stale = _elements.Count == 0 || age > MaxAge;
            if (!download || !stale || DateTime.UtcNow - _lastAttemptUtc < RetryAfterFailure)
                return (_elements, null);

            _lastAttemptUtc = DateTime.UtcNow;
            try
            {
                var text = new System.Text.StringBuilder();
                foreach (var group in Groups)
                {
                    string url = $"https://celestrak.org/NORAD/elements/gp.php?GROUP={group}&FORMAT=tle";
                    text.AppendLine(await Http.GetStringAsync(url, ct).ConfigureAwait(false));
                }
                var parsed = Distinct(Tle.ParseMany(text.ToString()));
                if (parsed.Count == 0) throw new FormatException("CelesTrak sent no orbital elements.");
                Directory.CreateDirectory(_folder);
                string tmp = FilePath + ".tmp";
                await File.WriteAllTextAsync(tmp, text.ToString(), ct).ConfigureAwait(false);
                File.Move(tmp, FilePath, overwrite: true);
                _elements = parsed;
                _lastAttemptUtc = DateTime.MinValue;
                return (_elements, null);
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException or FormatException or UnauthorizedAccessException)
            {
                if (ct.IsCancellationRequested) throw;
                string why = ex is TaskCanceledException ? "timed out" : ex.Message;
                return (_elements, $"Could not download satellite orbits from CelesTrak ({why}).");
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    private List<Tle> ReadFile()
    {
        try
        {
            return File.Exists(FilePath) ? Distinct(Tle.ParseMany(File.ReadAllText(FilePath))) : [];
        }
        catch (IOException)
        {
            return [];
        }
    }

    // A satellite in both lists (the ISS is a "station" and "visual") once; and modules docked to a
    // station (Poisk, Nauka...) share its elements, so only the station itself (the lowest number) is kept.
    private static List<Tle> Distinct(IEnumerable<Tle> all) =>
        all.GroupBy(t => t.CatalogNumber).Select(g => g.MaxBy(t => t.EpochUtc)!)
            .GroupBy(t => (t.EpochUtc, t.Line2.Length >= 63 ? t.Line2[8..63] : t.Line2))
            .Select(g => g.MinBy(t => t.CatalogNumber)!)
            .ToList();
}
