using System.Globalization;
using System.Net.Http;
using System.Text.Json;

namespace OpenGoTo.Core.Landmarks;

/// <summary>
/// Looks up the height of the ground above sea level from Open-Meteo's elevation service
/// (https://open-meteo.com, the Copernicus 90 m terrain model): free, no API key. The positions are
/// sent as they are (a landmark is only useful if it is exact), so it is only asked when a landmark is added.
/// </summary>
public sealed class ElevationClient
{
    public const string Attribution = "Elevation data by Open-Meteo.com (Copernicus DEM GLO-90)";

    private static readonly HttpClient SharedClient = CreateClient();
    private readonly HttpClient _http;

    public ElevationClient(HttpClient? http = null) => _http = http ?? SharedClient;

    private static HttpClient CreateClient()
    {
        var c = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
        c.DefaultRequestHeaders.UserAgent.ParseAdd(AppInfo.UserAgent);
        return c;
    }

    public static Uri BuildUri(IReadOnlyList<(double Lat, double Lon)> points)
    {
        string lats = string.Join(',', points.Select(p => p.Lat.ToString("0.00000", CultureInfo.InvariantCulture)));
        string lons = string.Join(',', points.Select(p => p.Lon.ToString("0.00000", CultureInfo.InvariantCulture)));
        return new Uri($"https://api.open-meteo.com/v1/elevation?latitude={lats}&longitude={lons}");
    }

    /// <summary>Heights of the ground (metres above sea level) at the points, in order.</summary>
    public async Task<double[]> FetchAsync(IReadOnlyList<(double Lat, double Lon)> points, CancellationToken ct = default)
    {
        using var response = await _http.GetAsync(BuildUri(points), ct).ConfigureAwait(false);
        string body = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
            throw new HttpRequestException($"The elevation service answered {(int)response.StatusCode} {response.ReasonPhrase}.");
        return Parse(body, points.Count);
    }

    /// <summary>Reads <c>{"elevation":[...]}</c>; throws <see cref="FormatException"/> unless it has <paramref name="count"/> numbers.</summary>
    public static double[] Parse(string json, int count)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("elevation", out var list) || list.ValueKind != JsonValueKind.Array)
                throw new FormatException("The elevation service's answer had no elevations.");
            var heights = list.EnumerateArray()
                .Select(e => e.ValueKind == JsonValueKind.Number ? e.GetDouble() : double.NaN)
                .ToArray();
            if (heights.Length != count || heights.Any(h => !double.IsFinite(h) || h is < -500 or > 9000))
                throw new FormatException("The elevation service's answer didn't fit the places asked about.");
            return heights;
        }
        catch (JsonException ex)
        {
            throw new FormatException("The elevation service's answer couldn't be read.", ex);
        }
    }
}
