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
        Assert.Contains("Alignment assistant", html);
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
        Assert.Contains("Alignment assistant", page);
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
    }
}
