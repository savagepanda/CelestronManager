using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography.X509Certificates;
using CelestronManager.Core.Astronomy;
using CelestronManager.Core.Catalog;
using CelestronManager.Core.Mount;
using CelestronManager.Core.Phone;

namespace CelestronManager.Tests;

public class AlignmentStarTests
{
    private static readonly ObjectCatalog Catalog = ObjectCatalog.LoadEmbedded();
    private static readonly ObserverLocation Site = new(51.48, 0.0);
    private static readonly DateTime When = new(2026, 1, 15, 22, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void Candidates_are_bright_and_well_placed()
    {
        var list = AlignmentStars.Candidates(Catalog, Site, When);
        Assert.NotEmpty(list);
        Assert.All(list, c => Assert.InRange(c.Horizontal.AltDeg, AlignmentStars.MinAltitudeDeg, AlignmentStars.MaxAltitudeDeg));
        Assert.All(list, c => Assert.True(c.Magnitude < 2.2));
    }

    [Fact]
    public void First_suggestion_is_a_candidate()
    {
        var list = AlignmentStars.Candidates(Catalog, Site, When);
        var first = AlignmentStars.Suggest(list, []);
        Assert.NotNull(first);
        Assert.Contains(first, list);
    }

    [Fact]
    public void Next_suggestion_is_far_in_azimuth_from_the_first()
    {
        var list = AlignmentStars.Candidates(Catalog, Site, When);
        var first = AlignmentStars.Suggest(list, [])!;
        var second = AlignmentStars.Suggest(list, [first.Horizontal])!;
        Assert.NotSame(first, second);
        double d = Math.Abs(first.Horizontal.AzDeg - second.Horizontal.AzDeg) % 360;
        Assert.True(Math.Min(d, 360 - d) > 60, $"only {d:0}° apart");
    }

    [Fact]
    public void Stars_next_to_a_sync_point_are_not_suggested()
    {
        var list = AlignmentStars.Candidates(Catalog, Site, When);
        var synced = list.Select(c => c.Horizontal).ToList();
        Assert.Null(AlignmentStars.Suggest(list, synced));
    }

    [Fact]
    public void Phone_sky_marks_candidates_and_suggestion()
    {
        var sky = PhoneSkyBuilder.Build(Catalog, Site, When, []);
        Assert.Contains(sky.Objects, o => o.Candidate);
        Assert.Contains(sky.Objects, o => o.Kind == "star" && !o.Candidate);
        Assert.Contains(sky.Objects, o => o.Id == sky.SuggestedId && o.Candidate);
        Assert.All(sky.Objects, o => Assert.True(o.Alt >= -5));
        Assert.DoesNotContain(sky.Objects, o => o.Name == "Sun");
    }

    [Fact]
    public void Phone_sky_has_the_well_known_deep_sky_objects_for_pointing_to_find()
    {
        var sky = PhoneSkyBuilder.Build(Catalog, Site, When, []);
        var deepSky = sky.Objects.Where(o => o.Kind == "deepsky").ToList();
        // Every Messier object above the horizon is there; faint unnamed galaxies are not.
        foreach (var m in Catalog.Objects.Where(o => o.IsMessier && o.GetHorizontal(When, Site).AltDeg >= -5))
            Assert.Contains(deepSky, o => o.Id == m.Id);
        Assert.InRange(deepSky.Count, 50, 400);
        Assert.All(deepSky, o => Assert.False(o.Candidate));
        Assert.All(sky.Objects, o => Assert.False(string.IsNullOrEmpty(o.Type)));
        Assert.DoesNotContain(sky.Objects, o => o.Kind == "star" && o.Mag > PhoneSkyBuilder.StarMagnitudeLimit);
    }

    [Fact]
    public void Describe_gives_kind_and_position_of_any_object()
    {
        var m31 = PhoneSkyBuilder.Describe(Catalog.Find("M 31")!, Site, When);
        Assert.Equal("deepsky", m31.Kind);
        Assert.Equal("And", m31.Constellation);
        Assert.Equal("star", PhoneSkyBuilder.Describe(Catalog.Find("Vega")!, Site, When).Kind);
        Assert.Equal("planet", PhoneSkyBuilder.Describe(Catalog.Find("Saturn")!, Site, When).Kind);
        var hz = Catalog.Find("M 31")!.GetHorizontal(When, Site);
        Assert.Equal(hz.AltDeg, m31.Alt, 1);
    }
}

public class PhoneCertificateTests
{
    [Fact]
    public void Server_certificate_chains_to_the_authority_and_names_the_addresses()
    {
        using var ca = PhoneCertificates.CreateAuthority();
        var ip = IPAddress.Parse("192.168.1.23");
        using var cert = PhoneCertificates.CreateServerCertificate(ca, ["localhost"], [ip]);

        Assert.True(cert.HasPrivateKey);
        Assert.True(PhoneCertificates.Covers(cert, [ip]));
        Assert.False(PhoneCertificates.Covers(cert, [IPAddress.Parse("10.0.0.5")]));
        Assert.True((cert.NotAfter - cert.NotBefore).TotalDays <= 398, "iPhones refuse certificates valid for longer");

        using var chain = new X509Chain();
        chain.ChainPolicy.TrustMode = X509ChainTrustMode.CustomRootTrust;
        chain.ChainPolicy.CustomTrustStore.Add(ca);
        chain.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
        Assert.True(chain.Build(cert), string.Join(", ", chain.ChainStatus.Select(s => s.StatusInformation)));
    }

    [Fact]
    public void Saved_certificates_are_reused()
    {
        string folder = Path.Combine(Path.GetTempPath(), "cm-phone-test-" + Guid.NewGuid().ToString("N"));
        try
        {
            var ips = new[] { IPAddress.Parse("192.168.1.23") };
            using var ca1 = PhoneCertificates.LoadOrCreateAuthority(folder);
            using var ca2 = PhoneCertificates.LoadOrCreateAuthority(folder);
            Assert.Equal(ca1.Thumbprint, ca2.Thumbprint);

            using var s1 = PhoneCertificates.LoadOrCreateServerCertificate(folder, ca1, ips);
            using var s2 = PhoneCertificates.LoadOrCreateServerCertificate(folder, ca1, ips);
            Assert.Equal(s1.Thumbprint, s2.Thumbprint);

            // A new address needs a new certificate.
            using var s3 = PhoneCertificates.LoadOrCreateServerCertificate(folder, ca1, [.. ips, IPAddress.Parse("10.0.0.5")]);
            Assert.NotEqual(s1.Thumbprint, s3.Thumbprint);
        }
        finally
        {
            try { Directory.Delete(folder, true); } catch (IOException) { }
        }
    }
}

public sealed class PhoneServerTests : IAsyncLifetime
{
    private const string Key = "test-key";
    private readonly FakeBridge _bridge = new();
    private PhoneServer _server = null!;
    private HttpClient _http = null!;

    public async Task InitializeAsync()
    {
        _server = new PhoneServer(_bridge, Key, null, null, 0, 0) { MoveTimeout = TimeSpan.FromMilliseconds(300) };
        await _server.StartAsync();
        _http = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{_server.HttpPort}/") };
        _http.DefaultRequestHeaders.Add("X-Key", Key);
    }

    public async Task DisposeAsync()
    {
        _http.Dispose();
        await _server.DisposeAsync();
    }

    [Fact]
    public async Task Serves_the_page_without_a_key()
    {
        using var plain = new HttpClient();
        var html = await plain.GetStringAsync($"http://127.0.0.1:{_server.HttpPort}/");
        Assert.Contains("Celestron Manager remote", html);
    }

    [Fact]
    public async Task Api_needs_the_key()
    {
        using var plain = new HttpClient();
        var r = await plain.GetAsync($"http://127.0.0.1:{_server.HttpPort}/api/state");
        Assert.Equal(HttpStatusCode.Unauthorized, r.StatusCode);
        r = await plain.GetAsync($"http://127.0.0.1:{_server.HttpPort}/api/state?k=wrong");
        Assert.Equal(HttpStatusCode.Unauthorized, r.StatusCode);
        r = await plain.PostAsJsonAsync($"http://127.0.0.1:{_server.HttpPort}/api/move", new { axis = "az", dir = 1 });
        Assert.Equal(HttpStatusCode.Unauthorized, r.StatusCode);
        Assert.Empty(_bridge.Calls);

        var state = await _http.GetFromJsonAsync<PhoneState>("api/state");
        Assert.True(state!.Connected);
        Assert.Equal(5, state.Rate);
        Assert.Equal("M 31", state.Selected!.Id);
        Assert.Equal(3, state.SelectionSeq);
    }

    [Fact]
    public async Task Held_move_starts_once_and_stops_when_the_phone_goes_quiet()
    {
        for (int i = 0; i < 4; i++)
        {
            (await _http.PostAsJsonAsync("api/move", new { axis = "az", dir = 1 })).EnsureSuccessStatusCode();
            await Task.Delay(100);
        }
        Assert.Equal(["move Azimuth 1"], _bridge.Calls.ToArray());

        await WaitFor(() => _bridge.Calls.Count >= 2, 2000);
        Assert.Equal(["move Azimuth 1", "move Azimuth 0"], _bridge.Calls.ToArray());
    }

    [Fact]
    public async Task Release_and_reverse_are_passed_on()
    {
        await _http.PostAsJsonAsync("api/move", new { axis = "alt", dir = 1 });
        await _http.PostAsJsonAsync("api/move", new { axis = "alt", dir = -1 });
        await _http.PostAsJsonAsync("api/move", new { axis = "alt", dir = 0 });
        Assert.Equal(["move Altitude 1", "move Altitude -1", "move Altitude 0"], _bridge.Calls.ToArray());
    }

    [Fact]
    public async Task Bad_move_requests_are_refused()
    {
        var r = await _http.PostAsJsonAsync("api/move", new { axis = "roll", dir = 1 });
        Assert.Equal(HttpStatusCode.BadRequest, r.StatusCode);
        r = await _http.PostAsJsonAsync("api/move", new { axis = "az", dir = 9 });
        Assert.Equal(HttpStatusCode.BadRequest, r.StatusCode);
        Assert.Empty(_bridge.Calls);
    }

    [Fact]
    public async Task Stop_goto_sync_and_rate_reach_the_app()
    {
        await _http.PostAsJsonAsync("api/move", new { axis = "az", dir = 1 });
        (await _http.PostAsJsonAsync("api/stop", new { })).EnsureSuccessStatusCode();
        var g = await (await _http.PostAsJsonAsync("api/goto", new { id = "HR 7001" })).Content.ReadFromJsonAsync<PhoneResult>();
        var s = await (await _http.PostAsJsonAsync("api/sync", new { id = "HR 7001" })).Content.ReadFromJsonAsync<PhoneResult>();
        await _http.PostAsJsonAsync("api/rate", new { rate = 42 });
        await _http.PostAsJsonAsync("api/select", new { id = "HR 1708" });
        Assert.True(g!.Ok);
        Assert.True(s!.Ok);
        Assert.Equal(["move Azimuth 1", "abort", "goto HR 7001", "sync HR 7001", "rate 9", "select HR 1708"], _bridge.Calls.ToArray());

        // Stop also cleared the held move, so the watchdog has nothing left to stop.
        await Task.Delay(600);
        Assert.Equal(6, _bridge.Calls.Count);
    }

    [Fact]
    public async Task Https_works_with_the_generated_certificate()
    {
        using var ca = PhoneCertificates.CreateAuthority();
        using var cert = PhoneCertificates.CreateServerCertificate(ca, ["localhost"], [IPAddress.Loopback]);
        await using var server = new PhoneServer(_bridge, Key, cert, ca, 0, null);
        await server.StartAsync();

        bool trusted = false;
        using var handler = new HttpClientHandler
        {
            ServerCertificateCustomValidationCallback = (_, c, _, _) =>
            {
                using var chain = new X509Chain();
                chain.ChainPolicy.TrustMode = X509ChainTrustMode.CustomRootTrust;
                chain.ChainPolicy.CustomTrustStore.Add(ca);
                chain.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
                return trusted = c is not null && chain.Build(c);
            },
        };
        using var https = new HttpClient(handler);
        var page = await https.GetStringAsync($"https://127.0.0.1:{server.HttpsPort}/");
        Assert.Contains("Celestron Manager remote", page);
        Assert.True(trusted);

        var der = await https.GetByteArrayAsync($"https://127.0.0.1:{server.HttpsPort}/ca.cer");
        Assert.Equal(ca.Thumbprint, X509CertificateLoader.LoadCertificate(der).Thumbprint);
    }

    [Fact]
    public async Task Skyline_reaches_the_app_and_bad_ones_are_refused()
    {
        var altitudes = new double?[360];
        for (int i = 90; i < 180; i++) altitudes[i] = 25;
        var r = await _http.PostAsJsonAsync("api/horizon", new { altitudes });
        r.EnsureSuccessStatusCode();
        Assert.True((await r.Content.ReadFromJsonAsync<PhoneResult>())!.Ok);

        Assert.Equal(HttpStatusCode.BadRequest, (await _http.PostAsJsonAsync("api/horizon", new { altitudes = new double?[10] })).StatusCode);
        altitudes[0] = 400;
        Assert.Equal(HttpStatusCode.BadRequest, (await _http.PostAsJsonAsync("api/horizon", new { altitudes })).StatusCode);
        Assert.Equal(["horizon 90"], _bridge.Calls.ToArray());
    }

    [Fact]
    public async Task Remote_tabs_reach_the_app()
    {
        var found = await _http.GetFromJsonAsync<PhoneObjectRow[]>("api/search?q=%20%20andromeda%20");
        Assert.Equal("M 31", Assert.Single(found!).Id);

        var tonight = await _http.GetFromJsonAsync<PhoneTonight>("api/tonight");
        Assert.True(tonight!.Filters.Galaxies);
        var r = await _http.PostAsJsonAsync("api/tonight",
            new { filters = new PhoneTonightFilters(true, false, true, false, false, true, 500, 9) });
        Assert.Equal(89, (await r.Content.ReadFromJsonAsync<PhoneTonight>())!.Filters.MinAltitude); // clamped
        (await _http.PostAsJsonAsync("api/tonight", new { })).EnsureSuccessStatusCode();

        Assert.Single((await _http.GetFromJsonAsync<PhoneWeather>("api/weather"))!.Hours);
        (await _http.PostAsJsonAsync("api/weather/refresh", new { })).EnsureSuccessStatusCode();
        Assert.Equal("1-star", (await _http.GetFromJsonAsync<PhoneAlignment>("api/alignment"))!.Info);
        (await _http.PostAsJsonAsync("api/alignment/clear", new { })).EnsureSuccessStatusCode();
        (await _http.PostAsJsonAsync("api/horizon/clear", new { })).EnsureSuccessStatusCode();
        Assert.Equal("WifiAux", (await _http.GetFromJsonAsync<PhoneSettings>("api/settings"))!.Connection);
        (await _http.PostAsJsonAsync("api/tracking", new { on = true })).EnsureSuccessStatusCode();
        (await _http.PostAsJsonAsync("api/connect", new { kind = "SimulatorAux" })).EnsureSuccessStatusCode();
        (await _http.PostAsJsonAsync("api/disconnect", new { })).EnsureSuccessStatusCode();
        Assert.Equal("Hello", (await _http.GetFromJsonAsync<PhoneLogEntry[]>("api/log"))![0].Message);

        Assert.Equal(["search andromeda", "tonight False", "tonight True 89", "tonight True none", "weather False", "weather True",
            "alignment", "clear alignment", "clear horizon", "settings", "tracking True", "connect SimulatorAux", "disconnect", "log"],
            _bridge.Calls.ToArray());
    }

    [Fact]
    public async Task Settings_from_the_phone_reach_the_app_and_bad_ones_are_refused()
    {
        var r = await _http.PostAsJsonAsync("api/settings", new { latitude = "51.476900", longitude = "-0.000500", elevation = "46" });
        Assert.True((await r.Content.ReadFromJsonAsync<PhoneResult>())!.Ok);
        r = await _http.PostAsJsonAsync("api/settings", new { weatherEnabled = false });
        r.EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.BadRequest,
            (await _http.PostAsJsonAsync("api/settings", new { latitude = new string('1', 100) })).StatusCode);
        Assert.Equal(["save 51.476900 -0.000500 46 ", "save    False"], _bridge.Calls.ToArray());
    }

    private static async Task WaitFor(Func<bool> condition, int ms)
    {
        var until = DateTime.UtcNow.AddMilliseconds(ms);
        while (!condition() && DateTime.UtcNow < until) await Task.Delay(20);
    }

    private sealed class FakeBridge : IPhoneBridge
    {
        public ConcurrentQueue<string> Calls { get; } = new();

        public Task<PhoneState> GetStateAsync() =>
            Task.FromResult(new PhoneState(true, "aux", true, "1-star sync", 1, new PhonePoint(40, 120), false, 5, "",
                new PhoneSkyObject("M 31", "Andromeda Galaxy", "deepsky", 3.4, 50, 60, "And", false), 3));

        public Task<PhoneSky> GetSkyAsync() => Task.FromResult(new PhoneSky(DateTime.UtcNow, [], null));

        public Task MoveAsync(MountAxis axis, int direction) { Calls.Enqueue($"move {axis} {direction}"); return Task.CompletedTask; }
        public Task SetRateAsync(int rate) { Calls.Enqueue($"rate {rate}"); return Task.CompletedTask; }
        public Task<PhoneResult> GotoAsync(string id) { Calls.Enqueue($"goto {id}"); return Task.FromResult(new PhoneResult(true, "Slewing")); }
        public Task<PhoneResult> SelectAsync(string id) { Calls.Enqueue($"select {id}"); return Task.FromResult(new PhoneResult(true, "")); }
        public Task<PhoneResult> SyncAsync(string id) { Calls.Enqueue($"sync {id}"); return Task.FromResult(new PhoneResult(true, "Synced")); }
        public Task AbortAsync() { Calls.Enqueue("abort"); return Task.CompletedTask; }

        public Task<PhoneResult> SetHorizonAsync(IReadOnlyList<double?> altitudes)
        {
            Calls.Enqueue($"horizon {altitudes.Count(a => a is not null)}");
            return Task.FromResult(new PhoneResult(true, "Saved"));
        }

        private static readonly PhoneObjectRow M31 = new("M 31", "Andromeda Galaxy", "Galaxy", 3.4, "And", 50, 60, "50°", "60° NE", "Rising", "23:10", "All night");
        private static readonly PhoneResult Done = new(true, "Done");

        private T Call<T>(string call, T result) { Calls.Enqueue(call); return result; }

        public Task<IReadOnlyList<PhoneObjectRow>> SearchAsync(string query) =>
            Task.FromResult<IReadOnlyList<PhoneObjectRow>>(Call($"search {query}", new[] { M31 }));

        public Task<PhoneTonight> GetTonightAsync(bool refresh, PhoneTonightFilters? filters) =>
            Task.FromResult(Call($"tonight {refresh}{(refresh ? filters is null ? " none" : $" {filters.MinAltitude}" : "")}",
                new PhoneTonight(filters ?? new PhoneTonightFilters(true, false, true, true, true, false, 20, 10), "1 object", [M31])));

        public Task<PhoneWeather> GetWeatherAsync(bool refresh) => Task.FromResult(Call($"weather {refresh}",
            new PhoneWeather(true, false, "Clear", "Best dark window", "Forecast", [new("Tue 22:00", true, "Clear sky", 95, "Excellent", "2%", "0 / 0 / 2", "-", "8° / 2°", "60%", "Calm")])));

        public Task<PhoneAlignment> GetAlignmentAsync() =>
            Task.FromResult(Call("alignment", new PhoneAlignment(true, true, "1-star", ["1. Alt 40"], [M31], "No skyline", false)));

        public Task<PhoneResult> ClearAlignmentAsync() => Task.FromResult(Call("clear alignment", Done));
        public Task<PhoneResult> ClearHorizonAsync() => Task.FromResult(Call("clear horizon", Done));

        public Task<PhoneSettings> GetSettingsAsync() => Task.FromResult(Call("settings", new PhoneSettings("40", "-74", "10", true, 10, 85, false, false,
            true, false, "WifiAux", [new("WifiAux", "Evolution WiFi", "", true, false)], "1.2.3.4", "2000", "COM3", ["COM3"])));

        public Task<PhoneResult> SaveSettingsAsync(PhoneSettingsUpdate u) =>
            Task.FromResult(Call($"save {u.Latitude} {u.Longitude} {u.Elevation} {u.WeatherEnabled}", Done));

        public Task<PhoneResult> SetTrackingAsync(bool on) => Task.FromResult(Call($"tracking {on}", Done));
        public Task<PhoneResult> ConnectAsync(PhoneConnectRequest request) => Task.FromResult(Call($"connect {request.Kind}", Done));
        public Task<PhoneResult> DisconnectAsync() => Task.FromResult(Call("disconnect", Done));

        public Task<IReadOnlyList<PhoneLogEntry>> GetLogAsync() =>
            Task.FromResult<IReadOnlyList<PhoneLogEntry>>(Call("log", new[] { new PhoneLogEntry("21:00:00", "Hello", false) }));
    }
}
