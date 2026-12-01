using System.IO;
using System.Net.Http;
using System.Windows.Media.Imaging;
using CelestronManager.Core.Map;

namespace CelestronManager.App.Sky;

/// <summary>
/// OpenStreetMap tiles for the map, kept in memory and on disk (so the map still works in the
/// field without internet once an area has been seen). Downloads at most two tiles at a time and
/// identifies the app, as the OSM tile usage policy asks. Use from the UI thread.
/// </summary>
public sealed class TileCache
{
    public const string Attribution = "© OpenStreetMap contributors";
    /// <summary>For small maps; the OSM attribution guidelines accept "© OpenStreetMap".</summary>
    public const string ShortAttribution = "© OpenStreetMap";

    public static TileCache Shared { get; } = new();

    private static readonly TimeSpan MaxAge = TimeSpan.FromDays(30);
    private static readonly HttpClient Http = CreateClient();
    private static readonly string Folder =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CelestronManager", "tiles");

    private readonly Dictionary<(int Z, int X, int Y), BitmapSource> _tiles = [];
    private readonly HashSet<(int Z, int X, int Y)> _pending = [];
    private readonly Dictionary<(int Z, int X, int Y), DateTime> _retryAfter = [];
    private readonly SemaphoreSlim _downloads = new(2);
    private bool _downloadEnabled = true;

    /// <summary>Raised (on the UI thread) when a tile has arrived.</summary>
    public event EventHandler? TileLoaded;

    /// <summary>When off, only tiles already on disk are shown.</summary>
    public bool DownloadEnabled
    {
        get => _downloadEnabled;
        set
        {
            if (value && !_downloadEnabled) _retryAfter.Clear();
            _downloadEnabled = value;
        }
    }

    private static HttpClient CreateClient()
    {
        var c = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
        c.DefaultRequestHeaders.UserAgent.ParseAdd("CelestronManager/1.0");
        return c;
    }

    /// <summary>A loaded tile, or null (it is then fetched, and <see cref="TileLoaded"/> fires when it arrives).</summary>
    public BitmapSource? Get(int z, int x, int y)
    {
        var key = (z, x, y);
        if (_tiles.TryGetValue(key, out var tile)) return tile;
        if (_pending.Contains(key) || (_retryAfter.TryGetValue(key, out var t) && DateTime.UtcNow < t)) return null;
        _pending.Add(key);
        _ = LoadAsync(key, DownloadEnabled);
        return null;
    }

    /// <summary>A tile if it is already in memory; never fetches.</summary>
    public BitmapSource? Peek(int z, int x, int y) => _tiles.GetValueOrDefault((z, x, y));

    private async Task LoadAsync((int Z, int X, int Y) key, bool download)
    {
        BitmapSource? tile = null;
        try
        {
            tile = await Task.Run(() => LoadOrDownloadAsync(key, download));
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or IOException
                                       or UnauthorizedAccessException or NotSupportedException or FileFormatException)
        {
        }
        _pending.Remove(key);
        if (tile is null)
        {
            _retryAfter[key] = DateTime.UtcNow.AddMinutes(download ? 2 : 0.5);
            return;
        }
        if (_tiles.Count > 400)
        {
            // Drop tiles from other zoom levels first; they are on disk if needed again.
            foreach (var old in _tiles.Keys.Where(k => k.Z != key.Z).Take(200).ToList()) _tiles.Remove(old);
        }
        _tiles[key] = tile;
        TileLoaded?.Invoke(this, EventArgs.Empty);
    }

    private async Task<BitmapSource?> LoadOrDownloadAsync((int Z, int X, int Y) key, bool download)
    {
        string path = Path.Combine(Folder, key.Z.ToString(), key.X.ToString(), key.Y + ".png");
        var file = new FileInfo(path);
        if (file.Exists && (!download || DateTime.UtcNow - file.LastWriteTimeUtc < MaxAge))
            return Decode(await File.ReadAllBytesAsync(path));
        if (!download) return null;

        await _downloads.WaitAsync();
        try
        {
            byte[] bytes = await Http.GetByteArrayAsync(WebMercator.OsmTileUri(key.Z, key.X, key.Y));
            var tile = Decode(bytes);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            await File.WriteAllBytesAsync(path, bytes);
            return tile;
        }
        catch (Exception ex) when (file.Exists && ex is HttpRequestException or OperationCanceledException)
        {
            return Decode(await File.ReadAllBytesAsync(path)); // offline: an old tile is better than none
        }
        finally
        {
            _downloads.Release();
        }
    }

    private static BitmapSource Decode(byte[] bytes)
    {
        var image = new BitmapImage();
        image.BeginInit();
        image.CacheOption = BitmapCacheOption.OnLoad;
        image.StreamSource = new MemoryStream(bytes);
        image.EndInit();
        image.Freeze();
        return image;
    }
}
