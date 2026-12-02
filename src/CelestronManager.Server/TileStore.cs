using System.Collections.Concurrent;
using CelestronManager.Core.Map;

namespace CelestronManager.Server;

/// <summary>
/// OpenStreetMap tiles for the browser's map, kept on disk so the map still works in the field
/// without internet once an area has been seen. Shares the desktop app's tile folder. Downloads at
/// most two tiles at a time and identifies the app, as the OSM tile usage policy asks.
/// </summary>
public sealed class TileStore
{
    public const string Attribution = "© OpenStreetMap contributors";
    private static readonly TimeSpan MaxAge = TimeSpan.FromDays(30);
    private readonly HttpClient _http;
    private readonly SemaphoreSlim _downloads = new(2);
    private readonly ConcurrentDictionary<(int, int, int), DateTime> _retryAfter = new();

    public TileStore()
    {
        _http = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("CelestronManager/1.0");
    }

    public static string Folder { get; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CelestronManager", "tiles");

    /// <summary>The tile's PNG bytes, or null when it is not on disk and can't (or may not) be downloaded.</summary>
    public async Task<byte[]?> GetAsync(int z, int x, int y, bool download, CancellationToken ct)
    {
        if (z is < 0 or > 19) return null;
        int n = 1 << z;
        if (x < 0 || x >= n || y < 0 || y >= n) return null;
        string path = Path.Combine(Folder, z.ToString(), x.ToString(), y + ".png");
        var file = new FileInfo(path);
        bool fresh = file.Exists && DateTime.UtcNow - file.LastWriteTimeUtc < MaxAge;
        if (file.Exists && (fresh || !download)) return await ReadAsync(path, ct);
        if (!download || (_retryAfter.TryGetValue((z, x, y), out var t) && DateTime.UtcNow < t))
            return file.Exists ? await ReadAsync(path, ct) : null;

        await _downloads.WaitAsync(ct);
        try
        {
            var bytes = await _http.GetByteArrayAsync(WebMercator.OsmTileUri(z, x, y), ct);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            await File.WriteAllBytesAsync(path, bytes, ct);
            return bytes;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException or UnauthorizedAccessException)
        {
            _retryAfter[(z, x, y)] = DateTime.UtcNow.AddMinutes(2);
            return file.Exists ? await ReadAsync(path, ct) : null; // an old tile beats none
        }
        finally
        {
            _downloads.Release();
        }
    }

    private static async Task<byte[]?> ReadAsync(string path, CancellationToken ct)
    {
        try { return await File.ReadAllBytesAsync(path, ct); }
        catch (IOException) { return null; }
    }
}
