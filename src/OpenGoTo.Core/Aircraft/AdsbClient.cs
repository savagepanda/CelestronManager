using System.Globalization;
using System.Net.Http;
using System.Text.Json;

namespace OpenGoTo.Core.Aircraft;

/// <summary>Where aircraft positions come from.</summary>
public enum AircraftSource
{
    /// <summary>adsb.lol: a free, community ADS-B network (no account; data under ODbL).</summary>
    AdsbLol,
    /// <summary>Your own ADS-B receiver running dump1090, readsb or tar1090 (its aircraft.json).</summary>
    LocalReceiver,
}

/// <summary>
/// Downloads aircraft positions around the observer. Both sources speak the readsb JSON format:
/// adsb.lol's point query ({"ac": [...], "now": ms}) and a receiver's aircraft.json ({"aircraft": [...], "now": s}).
/// </summary>
public sealed class AdsbClient
{
    public const string Attribution = "Aircraft data: adsb.lol (ODbL)";
    private static readonly HttpClient Http = CreateHttp();

    private static HttpClient CreateHttp()
    {
        var http = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd(OpenGoTo.Core.AppInfo.UserAgent);
        return http;
    }

    /// <summary>
    /// Aircraft within <paramref name="radiusKm"/> of a place. The place is rounded to about 1 km before it is sent to adsb.lol.
    /// </summary>
    public async Task<List<AircraftReport>> FetchAsync(AircraftSource source, string localUrl, double latDeg, double lonDeg, double radiusKm, CancellationToken ct)
    {
        string url = source switch
        {
            AircraftSource.AdsbLol => string.Create(CultureInfo.InvariantCulture,
                $"https://api.adsb.lol/v2/point/{Math.Round(latDeg, 2)}/{Math.Round(lonDeg, 2)}/{Math.Clamp(Math.Round(radiusKm / 1.852), 1, 250)}"),
            _ => LocalAircraftJsonUrl(localUrl),
        };
        string json = await Http.GetStringAsync(url, ct).ConfigureAwait(false);
        var all = Parse(json, DateTime.UtcNow);
        if (source == AircraftSource.LocalReceiver)
        {
            // A receiver lists everything it hears; keep the ones in range.
            all = all.Where(a => Astronomy.Geodesy.GroundDistanceKm(latDeg, lonDeg, a.LatDeg, a.LonDeg) <= radiusKm).ToList();
        }
        return all;
    }

    /// <summary>
    /// The aircraft.json address of a receiver: as given if it ends in .json, else under data/
    /// (http://raspberrypi:8080 → http://raspberrypi:8080/data/aircraft.json).
    /// </summary>
    public static string LocalAircraftJsonUrl(string address)
    {
        address = address.Trim();
        if (address.Length == 0) throw new InvalidOperationException("Enter your ADS-B receiver's address in Settings (e.g. http://raspberrypi:8080).");
        if (!address.Contains("://", StringComparison.Ordinal)) address = "http://" + address;
        if (!Uri.TryCreate(address, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https"))
            throw new InvalidOperationException($"'{address}' is not a web address.");
        if (uri.AbsolutePath.EndsWith(".json", StringComparison.OrdinalIgnoreCase)) return uri.ToString();
        return new Uri(uri, uri.AbsolutePath.TrimEnd('/') + "/data/aircraft.json").ToString();
    }

    /// <summary>
    /// Reads readsb / dump1090 JSON. Aircraft on the ground, or without a position, height, speed or
    /// track, are left out (they can't be placed in the sky or followed).
    /// </summary>
    public static List<AircraftReport> Parse(string json, DateTime receivedUtc)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        DateTime now = receivedUtc;
        if (root.TryGetProperty("now", out var n) && n.ValueKind == JsonValueKind.Number)
        {
            double v = n.GetDouble();
            now = DateTime.UnixEpoch.AddMilliseconds(v > 1e11 ? v : v * 1000); // milliseconds (adsb.lol) or seconds (receivers)
            if (Math.Abs((now - receivedUtc).TotalMinutes) > 10) now = receivedUtc; // a receiver with a wrong clock
        }
        var list = new List<AircraftReport>();
        JsonElement items;
        if (!root.TryGetProperty("ac", out items) && !root.TryGetProperty("aircraft", out items)) return list;
        if (items.ValueKind != JsonValueKind.Array) return list;

        foreach (var a in items.EnumerateArray())
        {
            if (Str(a, "hex") is not { Length: > 0 } hex || hex.StartsWith('~')) continue; // ~ = non-ICAO (TIS-B) address
            if (Num(a, "lat") is not { } lat || Num(a, "lon") is not { } lon) continue;
            if (a.TryGetProperty("alt_baro", out var ab) && ab.ValueKind == JsonValueKind.String) continue; // "ground"
            double? geom = Num(a, "alt_geom");
            double? baro = Num(a, "alt_baro") ?? Num(a, "altitude");
            if ((geom ?? baro) is not { } altFt) continue;
            if ((Num(a, "gs") ?? Num(a, "speed")) is not { } gsKt) continue;
            if (Num(a, "track") is not { } track) continue;
            double rateFtMin = Num(a, "geom_rate") ?? Num(a, "baro_rate") ?? Num(a, "vert_rate") ?? 0;
            double seenPos = Num(a, "seen_pos") ?? Num(a, "seen") ?? 0;
            if (seenPos > 60) continue;

            list.Add(new AircraftReport(
                hex.ToLowerInvariant(),
                Str(a, "flight")?.Trim() is { Length: > 0 } f ? f : null,
                Str(a, "r")?.Trim() is { Length: > 0 } r ? r : null,
                Str(a, "t")?.Trim() is { Length: > 0 } t ? t : null,
                lat, lon,
                altFt * AircraftReport.FeetToMetres,
                geom is not null,
                gsKt * AircraftReport.KnotsToMps,
                track,
                rateFtMin * AircraftReport.FeetToMetres / 60,
                now.AddSeconds(-seenPos)));
        }
        return list;
    }

    private static string? Str(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static double? Num(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : null;
}
