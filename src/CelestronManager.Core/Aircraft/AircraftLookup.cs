using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using CelestronManager.Core.Astronomy;

namespace CelestronManager.Core.Aircraft;

/// <summary>An airport at one end of a flight.</summary>
public sealed record Airport(string Name, string? Iata, string? Icao, string? City, string? Country, double LatDeg, double LonDeg)
{
    /// <summary>"London (LHR)", or the airport's name when there is no city.</summary>
    public string Short
    {
        get
        {
            string code = Iata ?? Icao ?? "";
            string place = City is { Length: > 0 } c ? c : Name;
            return code.Length > 0 ? $"{place} ({code})" : place;
        }
    }
}

/// <summary>What an aircraft is and where it flies, from adsbdb.com: any part may be unknown.</summary>
public sealed record AircraftDetails(string? Model, string? Owner, string? Airline, string? FlightNumber, Airport? From, Airport? To)
{
    public static readonly AircraftDetails None = new(null, null, null, null, null, null);
}

/// <summary>An aircraft's details as shown: model, operator, flight and route.</summary>
public sealed record AircraftAbout(string? Model, string? Operator, string? Flight, string? Route, bool RouteDoubtful)
{
    /// <summary>
    /// The details for an aircraft now at a place. Routes are looked up by callsign, and airlines reuse
    /// callsigns, so a route the aircraft is well off (going by it would be a quarter longer than flying
    /// direct, plus 150 km) is marked doubtful.
    /// </summary>
    public static AircraftAbout? From(AircraftDetails? d, double latDeg, double lonDeg)
    {
        if (d is null || d == AircraftDetails.None) return null;
        string? route = null;
        bool doubtful = false;
        if (d.From is { } a && d.To is { } b)
        {
            route = $"{a.Short} → {b.Short}";
            double direct = Geodesy.GroundDistanceKm(a.LatDeg, a.LonDeg, b.LatDeg, b.LonDeg);
            double via = Geodesy.GroundDistanceKm(a.LatDeg, a.LonDeg, latDeg, lonDeg) + Geodesy.GroundDistanceKm(latDeg, lonDeg, b.LatDeg, b.LonDeg);
            doubtful = via > direct * 1.25 + 150;
        }
        string? flight = (d.Airline, d.FlightNumber) switch
        {
            ({ } airline, { } number) => $"{airline} flight {number}",
            ({ } airline, null) => airline,
            _ => null,
        };
        string? op = d.Owner is { } o && !string.Equals(o, d.Airline, StringComparison.OrdinalIgnoreCase) ? o : null;
        return new AircraftAbout(d.Model, op, flight, route, doubtful);
    }
}

/// <summary>
/// Looks up an aircraft's model and owner (by its ICAO address) and its flight's route (by callsign)
/// at adsbdb.com: free, no account. Only the address and callsign are sent, not the observer's location.
/// </summary>
public sealed class AircraftLookup
{
    public const string Attribution = "Aircraft and routes: adsbdb.com";
    private static readonly HttpClient Http = CreateHttp();
    private static readonly TimeSpan Spacing = TimeSpan.FromSeconds(1.5);
    private static readonly TimeSpan RetryFailed = TimeSpan.FromMinutes(10);
    private const int MaxRemembered = 5000;

    /// <summary>One lookup for every telescope the program drives: they see the same aircraft.</summary>
    public static AircraftLookup Shared { get; } = new();

    private readonly object _gate = new();
    private readonly Dictionary<string, AircraftDetails> _known = [];
    private readonly Dictionary<string, DateTime> _failedUtc = [];
    private readonly Queue<(string Key, string Hex, string? Callsign)> _queue = new();
    private readonly HashSet<string> _queued = [];
    private bool _working;
    private DateTime _pausedUntilUtc = DateTime.MinValue;

    /// <summary>
    /// What is known about an aircraft, or null if not yet: it is then asked for in the background, one
    /// aircraft every 1.5 s (adsbdb is free and shared), and each one only once.
    /// </summary>
    public AircraftDetails? Get(string hex, string? callsign)
    {
        string key = hex.ToLowerInvariant() + "|" + callsign;
        lock (_gate)
        {
            if (_known.TryGetValue(key, out var d)) return d;
            if (_failedUtc.TryGetValue(key, out var failed) && DateTime.UtcNow - failed < RetryFailed) return null;
            if (_queued.Add(key)) _queue.Enqueue((key, hex, callsign));
            if (!_working)
            {
                _working = true;
                _ = Task.Run(WorkAsync);
            }
        }
        return null;
    }

    private async Task WorkAsync()
    {
        while (true)
        {
            (string Key, string Hex, string? Callsign) next;
            TimeSpan wait;
            lock (_gate)
            {
                if (_queue.Count == 0) { _working = false; return; }
                next = _queue.Dequeue();
                _queued.Remove(next.Key);
                wait = _pausedUntilUtc - DateTime.UtcNow;
            }
            if (wait > TimeSpan.Zero) await Task.Delay(wait).ConfigureAwait(false);
            try
            {
                var details = await LookUpAsync(next.Hex, next.Callsign, CancellationToken.None).ConfigureAwait(false);
                lock (_gate)
                {
                    if (_known.Count >= MaxRemembered) _known.Clear();
                    _known[next.Key] = details;
                }
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException)
            {
                lock (_gate)
                {
                    _failedUtc[next.Key] = DateTime.UtcNow;
                    // Asked too often: leave it alone for a minute.
                    if (ex is HttpRequestException { StatusCode: HttpStatusCode.TooManyRequests }) _pausedUntilUtc = DateTime.UtcNow.AddMinutes(1);
                }
            }
            await Task.Delay(Spacing).ConfigureAwait(false);
        }
    }

    private static HttpClient CreateHttp()
    {
        var http = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("CelestronManager/1.0");
        return http;
    }

    /// <summary>
    /// The aircraft's details; <see cref="AircraftDetails.None"/> when adsbdb knows neither it nor its callsign.
    /// Throws HttpRequestException on other failures (a 429 when asked too often).
    /// </summary>
    public async Task<AircraftDetails> LookUpAsync(string hex, string? callsign, CancellationToken ct)
    {
        string cs = callsign is { Length: > 0 } c ? "?callsign=" + Uri.EscapeDataString(c) : "";
        var details = await GetAsync($"https://api.adsbdb.com/v0/aircraft/{Uri.EscapeDataString(hex)}{cs}", ct).ConfigureAwait(false);
        // Either one unknown makes the whole answer a 404: ask for the aircraft and the route apart.
        if (details is null && callsign is { Length: > 0 })
        {
            var plane = await GetAsync($"https://api.adsbdb.com/v0/aircraft/{Uri.EscapeDataString(hex)}", ct).ConfigureAwait(false);
            var route = await GetAsync($"https://api.adsbdb.com/v0/callsign/{Uri.EscapeDataString(callsign)}", ct).ConfigureAwait(false);
            if (plane is not null || route is not null)
                details = new AircraftDetails(plane?.Model, plane?.Owner, route?.Airline, route?.FlightNumber, route?.From, route?.To);
        }
        return details ?? AircraftDetails.None;
    }

    private static async Task<AircraftDetails?> GetAsync(string url, CancellationToken ct)
    {
        using var response = await Http.GetAsync(url, ct).ConfigureAwait(false);
        if (response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.BadRequest) return null;
        response.EnsureSuccessStatusCode();
        return Parse(await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
    }

    /// <summary>Reads adsbdb's answer: {"response": {"aircraft": {...}, "flightroute": {...}}}; null if it has neither.</summary>
    public static AircraftDetails? Parse(string json)
    {
        using var doc = JsonDocument.Parse(json);
        if (!doc.RootElement.TryGetProperty("response", out var r) || r.ValueKind != JsonValueKind.Object) return null;
        string? model = null, owner = null, airline = null, number = null;
        Airport? from = null, to = null;
        if (r.TryGetProperty("aircraft", out var a) && a.ValueKind == JsonValueKind.Object)
        {
            string? maker = Str(a, "manufacturer"), type = Str(a, "type");
            model = maker is null ? type
                : type is null ? Tidy(maker)
                : type.StartsWith(maker, StringComparison.OrdinalIgnoreCase) ? type
                : $"{Tidy(maker)} {type}";
            owner = Str(a, "registered_owner");
        }
        if (r.TryGetProperty("flightroute", out var f) && f.ValueKind == JsonValueKind.Object)
        {
            if (f.TryGetProperty("airline", out var al) && al.ValueKind == JsonValueKind.Object) airline = Str(al, "name");
            number = Str(f, "callsign_iata") ?? Str(f, "callsign");
            from = AirportOf(f, "origin");
            to = AirportOf(f, "destination");
        }
        return model is null && owner is null && airline is null && from is null && to is null ? null
            : new AircraftDetails(model, owner, airline, number, from, to);
    }

    private static Airport? AirportOf(JsonElement e, string name)
    {
        if (!e.TryGetProperty(name, out var p) || p.ValueKind != JsonValueKind.Object || Str(p, "name") is not { } n) return null;
        if (Num(p, "latitude") is not { } lat || Num(p, "longitude") is not { } lon) return null;
        return new Airport(n, Str(p, "iata_code"), Str(p, "icao_code"), Str(p, "municipality"), Str(p, "country_name"), lat, lon);
    }

    private static readonly HashSet<string> CompanyWords = new(StringComparer.OrdinalIgnoreCase)
        { "SAS", "SA", "S.A.", "SPA", "INC", "INC.", "CO", "CO.", "LTD", "LTD.", "GMBH", "CORP", "CORP.", "CORPORATION", "COMPANY", "LLC", "AG", "PLC", "AB" };

    // "THE BOEING COMPANY" → "Boeing", "Airbus Sas" → "Airbus"; short all-caps names ("ATR") are left alone.
    private static string Tidy(string s)
    {
        var words = s.Split(' ', StringSplitOptions.RemoveEmptyEntries).ToList();
        while (words.Count > 1 && CompanyWords.Contains(words[^1].TrimEnd(','))) words.RemoveAt(words.Count - 1);
        if (words.Count > 1 && words[0].Equals("THE", StringComparison.OrdinalIgnoreCase)) words.RemoveAt(0);
        if (words.Count > 0) words[^1] = words[^1].TrimEnd(',');
        s = string.Join(' ', words);
        return s.Length > 3 && s.ToUpperInvariant() == s ? CultureInfo.InvariantCulture.TextInfo.ToTitleCase(s.ToLowerInvariant()) : s;
    }

    private static string? Str(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String && v.GetString()?.Trim() is { Length: > 0 } s ? s : null;

    private static double? Num(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : null;
}
