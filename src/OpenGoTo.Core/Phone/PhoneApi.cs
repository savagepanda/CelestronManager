using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using OpenGoTo.Core.Mount;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Json;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace OpenGoTo.Core.Phone;

/// <summary>
/// The JSON API for one telescope, under <c>api/</c>: what the phone page and the browser UI see
/// and do. Every call must carry the telescope's key (X-Key header or ?k=), so other people on the
/// same network cannot move it.
/// <para>
/// Moving is hold-to-move: the page repeats the move request while a button is held, and if the
/// repeats stop (the phone locks, loses WiFi or the page is closed) the axis is stopped after
/// <see cref="MoveTimeout"/>.
/// </para>
/// <para>
/// <c>api/events</c> is a stream of server-sent events: the <see cref="PhoneState"/> every time it
/// changes (when the bridge implements <see cref="IPhoneEvents"/>) and at least every few seconds.
/// </para>
/// </summary>
public sealed class PhoneApi : IAsyncDisposable
{
    private const string ItemKey = "OpenGoTo.PhoneApi";
    private const long MaxCaptureBytes = 5L * DarkSky.SkyCapture.MaxPixels + (1 << 20);
    private readonly byte[] _key;
    private readonly Lock _gate = new();
    private readonly Dictionary<MountAxis, (int Direction, long Stamp)> _held = [];
    private readonly CancellationTokenSource _stop = new();
    private Task? _watchdog;

    public PhoneApi(IPhoneBridge bridge, string key)
    {
        Bridge = bridge;
        _key = Encoding.UTF8.GetBytes(key);
    }

    public IPhoneBridge Bridge { get; }

    /// <summary>How long a held move keeps going without hearing from the page.</summary>
    public TimeSpan MoveTimeout { get; set; } = TimeSpan.FromSeconds(0.8);

    /// <summary>Starts the watchdog that stops moves the page stopped repeating.</summary>
    public void Start() => _watchdog ??= WatchdogAsync(_stop.Token);

    /// <summary>Makes a random key (URL-safe), for a telescope or the server page.</summary>
    public static string NewKey() =>
        Convert.ToBase64String(RandomNumberGenerator.GetBytes(18)).Replace('+', '-').Replace('/', '_').TrimEnd('=');

    public bool HasKey(HttpRequest request)
    {
        string? given = request.Headers["X-Key"].FirstOrDefault() ?? request.Query["k"].FirstOrDefault();
        return given is not null && CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(given), _key);
    }

    /// <summary>
    /// Maps the API under <c>api/</c> on <paramref name="routes"/>. <paramref name="resolve"/> finds the
    /// telescope's API for a request (from a route value, say); null answers 404.
    /// </summary>
    public static RouteGroupBuilder Map(IEndpointRouteBuilder routes, Func<HttpContext, PhoneApi?> resolve)
    {
        var api = routes.MapGroup("/api");
        api.AddEndpointFilter(async (ctx, next) =>
        {
            var http = ctx.HttpContext;
            http.Response.Headers.CacheControl = "no-store";
            if (resolve(http) is not { } phoneApi) return Results.NotFound(new PhoneResult(false, "There is no such telescope here."));
            if (!phoneApi.HasKey(http.Request))
                return Results.Json(new PhoneResult(false, "Open this page from the QR code in OpenGoTo."), statusCode: StatusCodes.Status401Unauthorized);
            http.Items[ItemKey] = phoneApi;
            return await next(ctx);
        });

        api.MapGet("/state", Handler(c => Of(c).Bridge.GetStateAsync()));
        // Two parameters, so this is a route handler (with the key check) rather than a bare RequestDelegate.
        api.MapGet("/events", (HttpContext c, CancellationToken _) => Of(c).StreamEventsAsync(c));
        api.MapGet("/sky", Handler(c => Of(c).Bridge.GetSkyAsync()));
        api.MapPost("/move", async (HttpContext c, MoveRequest req) =>
        {
            if (ParseAxis(req.Axis) is not { } axis || req.Dir is < -1 or > 1) return Results.BadRequest();
            await Of(c).MoveAsync(axis, req.Dir);
            return Results.Ok(new PhoneResult(true, ""));
        });
        api.MapPost("/stop", Handler(async c =>
        {
            var self = Of(c);
            lock (self._gate) self._held.Clear();
            await self.Bridge.AbortAsync();
            return new PhoneResult(true, "Stopped.");
        }));
        api.MapPost("/rate", async (HttpContext c, RateRequest req) =>
        {
            await Of(c).Bridge.SetRateAsync(Math.Clamp(req.Rate, 1, 9));
            return new PhoneResult(true, "");
        });
        api.MapPost("/goto", (HttpContext c, IdRequest req) => Of(c).Bridge.GotoAsync(req.Id ?? ""));
        api.MapPost("/select", (HttpContext c, IdRequest req) => Of(c).Bridge.SelectAsync(req.Id ?? ""));
        api.MapPost("/sync", (HttpContext c, IdRequest req) => Of(c).Bridge.SyncAsync(req.Id ?? ""));
        api.MapPost("/aim", async (HttpContext c, AimRequest req) =>
        {
            if (!(double.IsFinite(req.Alt) && double.IsFinite(req.Az) && req.Alt is >= -90 and <= 90))
                return Results.BadRequest(new PhoneResult(false, "Bad direction."));
            return Results.Ok(await Of(c).Bridge.AimAsync(req.Alt, req.Az, req.Track));
        });
        api.MapPost("/horizon", async (HttpContext c, HorizonRequest req) =>
        {
            if (req.Altitudes is not { Length: Horizon.HorizonProfile.Bins } alts ||
                alts.Any(a => a is { } v && !(double.IsFinite(v) && v is >= -90 and <= 90)))
                return Results.BadRequest(new PhoneResult(false, "The skyline needs one altitude per degree of azimuth."));
            return Results.Ok(await Of(c).Bridge.SetHorizonAsync(alts));
        });
        api.MapPost("/horizon/clear", Handler(c => Of(c).Bridge.ClearHorizonAsync()));
        api.MapGet("/landmarks", Handler(c => Of(c).Bridge.GetLandmarksAsync()));
        api.MapPost("/landmarks", async (HttpContext c, LandmarkRequest req) =>
        {
            if (!(double.IsFinite(req.Lat) && double.IsFinite(req.Lon) && req.Lat is >= -90 and <= 90 && req.Lon is >= -180 and <= 180))
                return Results.BadRequest(new PhoneResult(false, "Bad position."));
            if (!double.IsFinite(req.HeightAboveGround) || req.HeightAboveGround is < 0 or > 1000)
                return Results.BadRequest(new PhoneResult(false, "The height above the ground must be between 0 and 1000 m."));
            if (req.GroundElevation is { } g && !(double.IsFinite(g) && g is >= -500 and <= 9000))
                return Results.BadRequest(new PhoneResult(false, "The ground's height must be between -500 and 9000 m."));
            if ((req.Name?.Length ?? 0) > 100) return Results.BadRequest(new PhoneResult(false, "That name is too long."));
            return Results.Ok(await Of(c).Bridge.AddLandmarkAsync(new PhoneLandmarkRequest(req.Name, req.Lat, req.Lon, req.HeightAboveGround, req.GroundElevation)));
        });
        api.MapPost("/landmarks/remove", (HttpContext c, IdRequest req) => Of(c).Bridge.RemoveLandmarkAsync(req.Id ?? ""));
        api.MapPost("/landmarks/align", (HttpContext c, IdRequest req) => Of(c).Bridge.AlignOnLandmarkAsync(req.Id ?? ""));
        api.MapPost("/landmarks/goto", (HttpContext c, IdRequest req) => Of(c).Bridge.GotoLandmarkAsync(req.Id ?? ""));

        // The server's other tabs.
        api.MapGet("/search", (HttpContext c, string? q) =>
        {
            string text = (q ?? "").Trim();
            return Of(c).Bridge.SearchAsync(text.Length > 100 ? text[..100] : text);
        });
        api.MapGet("/tonight", Handler(c => Of(c).Bridge.GetTonightAsync(false, null)));
        api.MapPost("/tonight", async (HttpContext c, TonightRequest req) =>
        {
            if (req.Filters is { } f && !(double.IsFinite(f.MinAltitude) && double.IsFinite(f.MagnitudeLimit)))
                return Results.BadRequest(new PhoneResult(false, "Bad filter values."));
            var filters = req.Filters is { } g
                ? g with { MinAltitude = Math.Clamp(g.MinAltitude, -5, 89), MagnitudeLimit = Math.Clamp(g.MagnitudeLimit, -5, 25) }
                : null;
            return Results.Ok(await Of(c).Bridge.GetTonightAsync(true, filters));
        });
        api.MapGet("/darkness", async (HttpContext c) =>
            await Of(c).Bridge.GetDarknessAsync() is { } d ? Results.Ok(d) : Results.NotFound());
        api.MapPost("/darkness", (HttpContext c, StarCountRequest req) => Of(c).Bridge.StarCountAsync(req.Faintest, req.AltDeg, req.AzDeg));
        api.MapPost("/darkness/atlas", Handler(c => Of(c).Bridge.UseAtlasSkyAsync()));
        // A picture of the sky from the phone's camera, in SkyCapture's binary layout.
        api.MapPost("/darkness/camera", async (HttpContext c, CancellationToken token) =>
        {
            if (c.Request.ContentLength is > MaxCaptureBytes) return Results.BadRequest(new PhoneResult(false, "That picture is too big."));
            using var body = new MemoryStream();
            var buffer = new byte[81920];
            int read;
            while ((read = await c.Request.Body.ReadAsync(buffer, token)) > 0)
            {
                if (body.Length + read > MaxCaptureBytes) return Results.BadRequest(new PhoneResult(false, "That picture is too big."));
                body.Write(buffer, 0, read);
            }
            DarkSky.SkyCapture capture;
            try { capture = DarkSky.SkyCapture.Parse(body.GetBuffer().AsSpan(0, (int)body.Length)); }
            catch (InvalidDataException e) { return Results.BadRequest(new PhoneResult(false, "That picture couldn't be read: " + e.Message)); }
            // The phone's clock may be off; the server's says when the sky looked like this.
            return Results.Ok(await Of(c).Bridge.CameraSkyAsync(capture.With(capture.Info with { Utc = DateTime.UtcNow })));
        });
        api.MapPost("/darkness/camera/use", Handler(c => Of(c).Bridge.UseCameraSkyAsync()));
        api.MapGet("/weather", Handler(c => Of(c).Bridge.GetWeatherAsync(false)));
        api.MapGet("/satellites", Handler(c => Of(c).Bridge.GetSatellitesAsync()));
        api.MapPost("/weather/refresh", Handler(c => Of(c).Bridge.GetWeatherAsync(true)));
        api.MapGet("/alignment", Handler(c => Of(c).Bridge.GetAlignmentAsync()));
        api.MapPost("/alignment/clear", Handler(c => Of(c).Bridge.ClearAlignmentAsync()));
        api.MapGet("/settings", Handler(c => Of(c).Bridge.GetSettingsAsync()));
        api.MapPost("/settings", async (HttpContext c, PhoneSettingsUpdate req) =>
        {
            if (req.MinGotoAltitude is { } lo && !double.IsFinite(lo) || req.MaxGotoAltitude is { } hi && !double.IsFinite(hi) ||
                (req.Latitude?.Length ?? 0) > 40 || (req.Longitude?.Length ?? 0) > 40 || (req.Elevation?.Length ?? 0) > 20)
                return Results.BadRequest(new PhoneResult(false, "Bad settings."));
            return Results.Ok(await Of(c).Bridge.SaveSettingsAsync(req));
        });
        api.MapPost("/tracking", (HttpContext c, TrackingRequest req) => Of(c).Bridge.SetTrackingAsync(req.On));
        api.MapPost("/connect", (HttpContext c, PhoneConnectRequest req) => Of(c).Bridge.ConnectAsync(req));
        api.MapPost("/disconnect", Handler(async c =>
        {
            var self = Of(c);
            lock (self._gate) self._held.Clear();
            return await self.Bridge.DisconnectAsync();
        }));
        api.MapGet("/log", Handler(c => Of(c).Bridge.GetLogAsync()));
        api.MapGet("/object-info", (HttpContext c, string? id) => Of(c).Bridge.GetObjectInfoAsync(id ?? ""));
        api.MapPost("/prompt", (HttpContext c, PromptAnswer req) => Of(c).Bridge.AnswerPromptAsync(req.Id, req.Yes));
        return api;
    }

    private static PhoneApi Of(HttpContext c) => (PhoneApi)c.Items[ItemKey]!;

    /// <summary>
    /// A handler taking only the HttpContext would be taken for a RequestDelegate, which throws its
    /// result away; passed as a Delegate, its result is written as JSON.
    /// </summary>
    private static Delegate Handler<T>(Func<HttpContext, Task<T>> handler) => handler;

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
        await Bridge.MoveAsync(axis, start ? direction : 0);
    }

    /// <summary>Server-sent events: the state now, then again whenever it changes (at most 5 times a second) or every 5 seconds.</summary>
    private async Task StreamEventsAsync(HttpContext c)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(c.RequestAborted, _stop.Token);
        var ct = linked.Token;
        c.Response.ContentType = "text/event-stream";
        c.Response.Headers.CacheControl = "no-store";
        c.Response.Headers["X-Accel-Buffering"] = "no"; // nginx and friends: don't hold the stream back
        var json = c.RequestServices.GetService<IOptions<JsonOptions>>()?.Value.SerializerOptions ?? new JsonSerializerOptions(JsonSerializerDefaults.Web);
        using var changed = new SemaphoreSlim(0);
        void OnChanged(object? sender, EventArgs e)
        {
            if (changed.CurrentCount == 0) changed.Release();
        }
        var events = Bridge as IPhoneEvents;
        if (events is not null) events.Changed += OnChanged;
        try
        {
            string? last = null;
            while (!ct.IsCancellationRequested)
            {
                string payload = JsonSerializer.Serialize(await Bridge.GetStateAsync(), json);
                if (payload != last)
                {
                    await c.Response.WriteAsync($"event: state\ndata: {payload}\n\n", ct);
                    last = payload;
                }
                else
                {
                    await c.Response.WriteAsync(": keep-alive\n\n", ct);
                }
                await c.Response.Body.FlushAsync(ct);
                await changed.WaitAsync(TimeSpan.FromSeconds(5), ct);
                await Task.Delay(200, ct); // gather a burst of changes into one event
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (IOException)
        {
            // The browser went away.
        }
        finally
        {
            if (events is not null) events.Changed -= OnChanged;
        }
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
                    try { await Bridge.MoveAsync(axis, 0); }
                    catch (Exception) { /* the next tick or the app's own stop handles it */ }
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    /// <summary>Stops the watchdog and any move still held.</summary>
    public async ValueTask DisposeAsync()
    {
        _stop.Cancel();
        if (_watchdog is not null) await _watchdog;
        List<MountAxis> moving;
        lock (_gate)
        {
            moving = [.. _held.Keys];
            _held.Clear();
        }
        foreach (var axis in moving)
        {
            try { await Bridge.MoveAsync(axis, 0); } catch (Exception) { }
        }
    }

    private sealed record MoveRequest(string? Axis, int Dir);
    private sealed record RateRequest(int Rate);
    private sealed record IdRequest(string? Id);
    private sealed record AimRequest(double Alt, double Az, bool Track);
    private sealed record HorizonRequest(double?[]? Altitudes);
    private sealed record LandmarkRequest(string? Name, double Lat, double Lon, double HeightAboveGround, double? GroundElevation);
    private sealed record TonightRequest(PhoneTonightFilters? Filters);
    private sealed record StarCountRequest(double Faintest, double AltDeg, double AzDeg);
    private sealed record TrackingRequest(bool On);
    private sealed record PromptAnswer(int Id, bool Yes);
}

/// <summary>A bridge that says when what it would report has changed, so the API can push it.</summary>
public interface IPhoneEvents
{
    /// <summary>Raised (on any thread) when the state may have changed.</summary>
    event EventHandler? Changed;
}
