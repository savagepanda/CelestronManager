using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using CelestronManager.Core.Mount;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace CelestronManager.Core.Phone;

/// <summary>
/// A small web server for the phone remote (alignment assistant, telescope control and the laptop's tabs):
/// serves the phone page and a JSON API.
/// Every API call must carry the pairing key (from the QR code), so other people on the same
/// network cannot move the telescope.
/// <para>
/// Moving from the phone is hold-to-move: the page repeats the move request while a button is held,
/// and if the repeats stop (the phone locks, loses WiFi or the page is closed) the axis is stopped
/// after <see cref="MoveTimeout"/>.
/// </para>
/// </summary>
public sealed class PhoneServer : IAsyncDisposable
{
    private readonly IPhoneBridge _bridge;
    private readonly byte[] _key;
    private readonly X509Certificate2? _certificate;
    private readonly X509Certificate2? _authority;
    private readonly int _httpsPort;
    private readonly int? _loopbackHttpPort;
    private readonly Lock _gate = new();
    private readonly Dictionary<MountAxis, (int Direction, long Stamp)> _held = [];
    private WebApplication? _app;
    private CancellationTokenSource? _watchdogStop;
    private Task? _watchdog;

    /// <param name="certificate">Server certificate; null serves only the loopback HTTP port (for tests).</param>
    /// <param name="authority">The certificate authority offered for download at /ca.cer, so a phone can trust it.</param>
    /// <param name="httpsPort">Port on all network interfaces (0 picks a free one).</param>
    /// <param name="loopbackHttpPort">Optional plain-HTTP port on this PC only, for opening the page on the PC itself.</param>
    public PhoneServer(IPhoneBridge bridge, string key, X509Certificate2? certificate, X509Certificate2? authority, int httpsPort, int? loopbackHttpPort)
    {
        _bridge = bridge;
        _key = Encoding.UTF8.GetBytes(key);
        _certificate = certificate;
        _authority = authority;
        _httpsPort = httpsPort;
        _loopbackHttpPort = loopbackHttpPort;
    }

    /// <summary>How long a held move keeps going without hearing from the phone.</summary>
    public TimeSpan MoveTimeout { get; init; } = TimeSpan.FromSeconds(0.8);

    /// <summary>Ports actually in use once started.</summary>
    public int HttpsPort { get; private set; }
    public int HttpPort { get; private set; }

    /// <summary>Makes a random pairing key (URL-safe).</summary>
    public static string NewKey() =>
        Convert.ToBase64String(RandomNumberGenerator.GetBytes(18)).Replace('+', '-').Replace('/', '_').TrimEnd('=');

    public async Task StartAsync()
    {
        var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions { Args = [], ContentRootPath = AppContext.BaseDirectory });
        builder.Logging.ClearProviders();
        builder.WebHost.UseKestrelHttpsConfiguration();
        builder.WebHost.ConfigureKestrel(k =>
        {
            k.AddServerHeader = false;
            if (_certificate is not null) k.ListenAnyIP(_httpsPort, l => l.UseHttps(_certificate));
            if (_loopbackHttpPort is { } http) k.Listen(IPAddress.Loopback, http);
        });
        var app = builder.Build();
        MapRoutes(app);
        await app.StartAsync();
        _app = app;

        foreach (var url in app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()?.Addresses ?? [])
        {
            var uri = new Uri(url.Replace("[::]", "localhost").Replace("0.0.0.0", "localhost"));
            if (uri.Scheme == "https") HttpsPort = uri.Port; else HttpPort = uri.Port;
        }

        _watchdogStop = new CancellationTokenSource();
        _watchdog = WatchdogAsync(_watchdogStop.Token);
    }

    private void MapRoutes(WebApplication app)
    {
        app.Use(async (ctx, next) =>
        {
            if (ctx.Request.Path.StartsWithSegments("/api"))
            {
                ctx.Response.Headers.CacheControl = "no-store";
                if (!HasKey(ctx.Request))
                {
                    ctx.Response.StatusCode = StatusCodes.Status401Unauthorized;
                    await ctx.Response.WriteAsJsonAsync(new PhoneResult(false, "Open this page from the QR code in Celestron Manager."));
                    return;
                }
            }
            await next(ctx);
        });

        app.MapGet("/", () => Results.Content(PhonePage.Html, "text/html; charset=utf-8"));
        app.MapGet("/ca.cer", () => _authority is null
            ? Results.NotFound()
            : Results.File(_authority.Export(X509ContentType.Cert), "application/x-x509-ca-cert", "CelestronManager.cer"));

        var api = app.MapGroup("/api");
        api.MapGet("/state", () => _bridge.GetStateAsync());
        api.MapGet("/sky", () => _bridge.GetSkyAsync());
        api.MapPost("/move", async (MoveRequest req) =>
        {
            if (ParseAxis(req.Axis) is not { } axis || req.Dir is < -1 or > 1) return Results.BadRequest();
            await MoveAsync(axis, req.Dir);
            return Results.Ok(new PhoneResult(true, ""));
        });
        api.MapPost("/stop", async () =>
        {
            lock (_gate) _held.Clear();
            await _bridge.AbortAsync();
            return new PhoneResult(true, "Stopped.");
        });
        api.MapPost("/rate", async (RateRequest req) =>
        {
            await _bridge.SetRateAsync(Math.Clamp(req.Rate, 1, 9));
            return new PhoneResult(true, "");
        });
        api.MapPost("/goto", (IdRequest req) => _bridge.GotoAsync(req.Id ?? ""));
        api.MapPost("/select", (IdRequest req) => _bridge.SelectAsync(req.Id ?? ""));
        api.MapPost("/sync", (IdRequest req) => _bridge.SyncAsync(req.Id ?? ""));
        api.MapPost("/horizon", async (HorizonRequest req) =>
        {
            if (req.Altitudes is not { Length: Horizon.HorizonProfile.Bins } alts ||
                alts.Any(a => a is { } v && !(double.IsFinite(v) && v is >= -90 and <= 90)))
                return Results.BadRequest(new PhoneResult(false, "The skyline needs one altitude per degree of azimuth."));
            return Results.Ok(await _bridge.SetHorizonAsync(alts));
        });
        api.MapPost("/horizon/clear", () => _bridge.ClearHorizonAsync());

        // The phone remote: the laptop's other tabs.
        api.MapGet("/search", (string? q) =>
        {
            string text = (q ?? "").Trim();
            return _bridge.SearchAsync(text.Length > 100 ? text[..100] : text);
        });
        api.MapGet("/tonight", () => _bridge.GetTonightAsync(false, null));
        api.MapPost("/tonight", async (TonightRequest req) =>
        {
            if (req.Filters is { } f && !(double.IsFinite(f.MinAltitude) && double.IsFinite(f.MagnitudeLimit)))
                return Results.BadRequest(new PhoneResult(false, "Bad filter values."));
            var filters = req.Filters is { } g
                ? g with { MinAltitude = Math.Clamp(g.MinAltitude, -5, 89), MagnitudeLimit = Math.Clamp(g.MagnitudeLimit, -5, 25) }
                : null;
            return Results.Ok(await _bridge.GetTonightAsync(true, filters));
        });
        api.MapGet("/weather", () => _bridge.GetWeatherAsync(false));
        api.MapPost("/weather/refresh", () => _bridge.GetWeatherAsync(true));
        api.MapGet("/alignment", () => _bridge.GetAlignmentAsync());
        api.MapPost("/alignment/clear", () => _bridge.ClearAlignmentAsync());
        api.MapGet("/settings", () => _bridge.GetSettingsAsync());
        api.MapPost("/settings", async (PhoneSettingsUpdate req) =>
        {
            if (req.MinGotoAltitude is { } lo && !double.IsFinite(lo) || req.MaxGotoAltitude is { } hi && !double.IsFinite(hi) ||
                (req.Latitude?.Length ?? 0) > 40 || (req.Longitude?.Length ?? 0) > 40 || (req.Elevation?.Length ?? 0) > 20)
                return Results.BadRequest(new PhoneResult(false, "Bad settings."));
            return Results.Ok(await _bridge.SaveSettingsAsync(req));
        });
        api.MapPost("/tracking", (TrackingRequest req) => _bridge.SetTrackingAsync(req.On));
        api.MapPost("/connect", (PhoneConnectRequest req) => _bridge.ConnectAsync(req));
        api.MapPost("/disconnect", async () =>
        {
            lock (_gate) _held.Clear();
            return await _bridge.DisconnectAsync();
        });
        api.MapGet("/log", () => _bridge.GetLogAsync());
    }

    private bool HasKey(HttpRequest request)
    {
        string? given = request.Headers["X-Key"].FirstOrDefault() ?? request.Query["k"].FirstOrDefault();
        return given is not null && CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(given), _key);
    }

    private static MountAxis? ParseAxis(string? axis) => axis switch
    {
        "az" => MountAxis.Azimuth,
        "alt" => MountAxis.Altitude,
        _ => null,
    };

    private async Task MoveAsync(MountAxis axis, int direction)
    {
        bool start;
        lock (_gate)
        {
            bool had = _held.TryGetValue(axis, out var previous);
            if (direction == 0)
            {
                _held.Remove(axis);
                start = false;
            }
            else
            {
                _held[axis] = (direction, Environment.TickCount64);
                start = !had || previous.Direction != direction;
                if (!start) return; // a repeat while held: only keeps the watchdog happy
            }
        }
        await _bridge.MoveAsync(axis, start ? direction : 0);
    }

    private async Task WatchdogAsync(CancellationToken ct)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(100));
        try
        {
            while (await timer.WaitForNextTickAsync(ct))
            {
                List<MountAxis> expired;
                lock (_gate)
                {
                    long now = Environment.TickCount64;
                    expired = _held.Where(h => now - h.Value.Stamp > MoveTimeout.TotalMilliseconds).Select(h => h.Key).ToList();
                    foreach (var axis in expired) _held.Remove(axis);
                }
                foreach (var axis in expired)
                {
                    try { await _bridge.MoveAsync(axis, 0); }
                    catch (Exception) { /* the next tick or the app's own stop handles it */ }
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    public async ValueTask DisposeAsync()
    {
        _watchdogStop?.Cancel();
        if (_watchdog is not null) await _watchdog;
        List<MountAxis> moving;
        lock (_gate)
        {
            moving = [.. _held.Keys];
            _held.Clear();
        }
        foreach (var axis in moving)
        {
            try { await _bridge.MoveAsync(axis, 0); } catch (Exception) { }
        }
        if (_app is not null)
        {
            using (var cts = new CancellationTokenSource(TimeSpan.FromSeconds(2))) await _app.StopAsync(cts.Token);
            await _app.DisposeAsync();
            _app = null;
        }
        _watchdogStop?.Dispose();
    }

    private sealed record MoveRequest(string? Axis, int Dir);
    private sealed record RateRequest(int Rate);
    private sealed record IdRequest(string? Id);
    private sealed record HorizonRequest(double?[]? Altitudes);
    private sealed record TonightRequest(PhoneTonightFilters? Filters);
    private sealed record TrackingRequest(bool On);
}

/// <summary>The phone page, embedded in this assembly.</summary>
internal static class PhonePage
{
    private static readonly Lazy<string> Page = new(() =>
    {
        var asm = typeof(PhonePage).Assembly;
        string name = asm.GetManifestResourceNames().Single(n => n.EndsWith("phone.html", StringComparison.Ordinal));
        using var reader = new StreamReader(asm.GetManifestResourceStream(name)!);
        return reader.ReadToEnd();
    });

    public static string Html => Page.Value;
}
