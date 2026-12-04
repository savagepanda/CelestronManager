using System.Text.Json;
using System.Windows.Input;
using OpenGoTo.Core.Aircraft;
using OpenGoTo.Core.Astronomy;
using OpenGoTo.Core.Phone;
using OpenGoTo.Core.Session;
using CommunityToolkit.Mvvm.Input;
using Microsoft.AspNetCore.Http.Json;
using Microsoft.Extensions.Options;

namespace OpenGoTo.Server;

/// <summary>
/// The browser UI's own API, under <c>/r/{rig}/api/desk/</c> (next to the phone API, with the same
/// key): the page's panels as one pushed state, its buttons as commands and its settings
/// as properties, plus map tiles and what the sky view draws.
/// <para>
/// Unlike the phone API, these run the session's own commands, so GoTo near the Sun, aligning and
/// the like ask first: the question shows in the browser (see <see cref="WebPrompt"/>).
/// </para>
/// </summary>
public static class DeskApi
{
    public static void Map(RouteGroupBuilder rig, RigRegistry rigs, TileStore tiles)
    {
        var desk = rig.MapGroup("/api/desk");
        desk.AddEndpointFilter(async (ctx, next) =>
        {
            var http = ctx.HttpContext;
            http.Response.Headers.CacheControl = "no-store";
            if (http.GetRouteValue("rig") is not string id || rigs.Find(id) is not { } r)
                return Results.NotFound(new PhoneResult(false, "There is no such telescope here."));
            if (!r.Api.HasKey(http.Request))
                return Results.Json(new PhoneResult(false, "Open this page from the telescope's link."), statusCode: StatusCodes.Status401Unauthorized);
            http.Items[typeof(Rig)] = r;
            return await next(ctx);
        });

        desk.MapGet("/state", (HttpContext c, CancellationToken _) => Of(c).Context.InvokeAsync(() => Build(Of(c))));
        desk.MapGet("/events", (HttpContext c, CancellationToken ct) => StreamAsync(c, Of(c), ct));
        desk.MapPost("/command", (HttpContext c, CommandRequest req) => RunCommandAsync(Of(c), req.Name ?? "", req.Arg));
        desk.MapPost("/set", (HttpContext c, Dictionary<string, JsonElement> values) => SetAsync(Of(c), values));
        desk.MapPost("/goto-object", (HttpContext c, IdRequest req) =>
            WithObject(Of(c), req.Id, (s, obj) => s.SlewToAsync(obj)));
        desk.MapPost("/align-on", (HttpContext c, IdRequest req) =>
            WithObject(Of(c), req.Id, (s, obj) => s.AlignOnAsync(obj)));
        desk.MapPost("/slew-to", (HttpContext c, PointRequest req) =>
        {
            if (!double.IsFinite(req.RaHours) || !double.IsFinite(req.DecDeg) || Math.Abs(req.DecDeg) > 90)
                return Task.FromResult(new PhoneResult(false, "Bad position."));
            var target = new EquatorialCoordinates(((req.RaHours % 24) + 24) % 24, req.DecDeg);
            return Background(Of(c), s => s.SlewToPositionAsync(target));
        });
        desk.MapPost("/location", (HttpContext c, LocationRequest req) =>
        {
            if (!double.IsFinite(req.Latitude) || !double.IsFinite(req.Longitude) || Math.Abs(req.Latitude) > 90 || Math.Abs(req.Longitude) > 180)
                return Task.FromResult(new PhoneResult(false, "Bad location."));
            var rig = Of(c);
            return rig.Context.InvokeAsync(() =>
            {
                rig.Session.SetLocation(req.Latitude, req.Longitude);
                return new PhoneResult(true, rig.Session.LastMessage);
            });
        });
        desk.MapGet("/horizon", (HttpContext c, CancellationToken _) => Of(c).Context.InvokeAsync(() =>
            new { altitudes = Of(c).Session.Horizon.IsEmpty ? null : Of(c).Session.Horizon.Altitudes }));
        desk.MapGet("/tiles/{z:int}/{x:int}/{y:int}", async (HttpContext c, int z, int x, int y, CancellationToken ct) =>
        {
            var rig = Of(c);
            bool download = await rig.Context.InvokeAsync(() => rig.Session.MapTilesEnabled);
            var png = await tiles.GetAsync(z, x, y, download, ct);
            if (png is null) return Results.NotFound();
            c.Response.Headers.CacheControl = "private, max-age=86400";
            return Results.File(png, "image/png");
        });
        // The Info button: more about an object from the web (Wikipedia, SIMBAD, Wikidata, SatNOGS, Planespotters).
        desk.MapGet("/object-info", async (HttpContext c, string? id) =>
        {
            var rig = Of(c);
            var query = await rig.Context.InvokeAsync(() => rig.Session.InfoQueryFor(id));
            var info = query is null
                ? Core.Info.ObjectInfo.Nothing("It is no longer listed.")
                : await Core.Info.ObjectInfoLookup.Shared.GetAsync(query);
            return Results.Json(info);
        });
        SkyData.Map(desk);
        MoversApi.Map(desk);
        StarParty.Map(desk, rigs);
    }

    internal static Rig Of(HttpContext c) => (Rig)c.Items[typeof(Rig)]!;

    // --- state ------------------------------------------------------------------------------------

    /// <summary>Everything the panels show. Runs on the session's thread.</summary>
    public static DeskState Build(Rig rig)
    {
        var s = rig.Session;
        var now = DateTime.UtcNow;
        DeskSelected? selected = null;
        if (s.SelectedObject is { } row)
        {
            var obj = row.Object;
            var hz = obj.GetHorizontal(now, s.Site);
            var eq = obj.GetPositionOfDate(now, s.Site);
            selected = new DeskSelected(obj.Id, s.SelectedTitle, s.SelectedDetails, hz.AltDeg, hz.AzDeg, eq.RaHours, eq.DecDeg,
                s.GotoAltitudeProblem(hz.AltDeg));
        }
        var site = s.Site;
        return new DeskState(
            rig.Name,
            new DeskTelescope(s.IsConnected, s.IsBusy, s.CanConnect, s.ConnectionStatus, s.MountState, s.IsTracking, s.IsSlewing,
                s.MountRa, s.MountDec, s.MountAlt, s.MountAz, s.TelescopePosition?.AltDeg, s.TelescopePosition?.AzDeg, s.AlignmentInfo,
                s.SlewRate, s.IsAuxConnection, s.IsEquatorial, s.PadUpHint, s.PadDownHint, s.PadLeftHint, s.PadRightHint,
                s.IsFollowing, s.FollowText, s.FollowTargetId, s.FollowUnsupportedReason),
            new DeskConnection(
                s.SelectedConnection.Kind.ToString(),
                s.ConnectionOptions.Select(o => new DeskConnectionOption(o.Kind.ToString(), o.Label, o.Help, o.UsesNetwork, o.UsesSerial,
                    o.UsesAscomDriver, o.UsesAlpaca, !o.UsesAscomDriver || OperatingSystem.IsWindows())).ToList(),
                s.Host, s.Port, s.SerialPort, [.. s.SerialPorts],
                s.AscomDrivers.Select(d => new AscomDriverRow(d.ProgId, d.Name)).ToList(), s.SelectedAscomDriver?.ProgId,
                OperatingSystem.IsWindows() ? s.AscomNote : "ASCOM drivers need Windows. Use ASCOM Alpaca for other brands of mount.",
                s.AlpacaFound.Select(a => a.ToString()).ToList(),
                s.SelectedAlpacaFound is { } found ? s.AlpacaFound.IndexOf(found) : -1,
                s.AlpacaDevice, s.AlpacaNote, s.IsFindingAlpaca,
                s.MountsFound.Select(m => m.ToString()).ToList(),
                s.SelectedMountFound is { } mount ? s.MountsFound.IndexOf(mount) : -1,
                s.MountsNote, s.IsFindingMounts),
            selected,
            s.SelectionSeq,
            new DeskAlignment(s.AlignmentInfo, [.. s.SyncPoints], s.AlignmentValues.Select(v => new DeskNameValue(v.Name, v.Value)).ToList(),
                s.CanFineTune, s.AltCorrectionText, s.AzCorrectionText, TelescopeSession.CorrectionStepLabels, s.CorrectionStepIndex),
            new DeskSettings(s.LatitudeText, s.LongitudeText, s.ElevationText, !s.LocationNeedsSetting, s.MinGotoAltitude, s.MaxGotoAltitude,
                s.ReverseAzimuthButtons, s.ReverseAltitudeButtons, s.NightMode, s.WeatherEnabled, s.MapTilesEnabled, s.MapSize.ToString(),
                s.Settings.ShareActivity,
                s.SunProtection, s.StopAtAltitudeLimits, s.CheckAlignmentStars,
                s.ApertureMm, s.TelescopeFocalLengthMm, s.EyepiecesText, s.OpticsSummary,
                s.SkyQualityText, s.SkyInputText),
            new DeskSite(site.LatitudeDeg, site.LongitudeDeg, site.ElevationM),
            new DeskClock(s.LocalTime, s.SiderealTime, s.SkyCondition),
            new DeskWeatherLine(s.WeatherEnabled, s.IsFetchingWeather, s.WeatherSummary, s.WeatherStatus, s.WeatherOutlook),
            s.HorizonStatus,
            s.HasHorizon,
            s.HorizonSeq,
            new DeskMovers(s.SatellitesEnabled, s.SatelliteStatus, s.SatellitePassesSeq, s.AircraftEnabled, s.AircraftStatus,
                s.AircraftSource.ToString(), s.AircraftReceiverUrl, s.AircraftRadiusKm, s.FollowMaxRate, s.AircraftLookupsEnabled),
            s.LastMessage,
            s.LogSeq,
            rig.Prompt.Pending);
    }

    /// <summary>Server-sent events: the state now, then whenever it changes (at most 5 times a second) or every 5 seconds.</summary>
    private static async Task StreamAsync(HttpContext c, Rig rig, CancellationToken ct)
    {
        c.Response.ContentType = "text/event-stream";
        c.Response.Headers["X-Accel-Buffering"] = "no";
        var json = c.RequestServices.GetRequiredService<IOptions<JsonOptions>>().Value.SerializerOptions;
        using var changed = new SemaphoreSlim(0);
        void OnChanged(object? sender, EventArgs e)
        {
            if (changed.CurrentCount == 0) changed.Release();
        }
        rig.Bridge.Changed += OnChanged;
        try
        {
            string? last = null;
            while (!ct.IsCancellationRequested)
            {
                string payload = JsonSerializer.Serialize(await rig.Context.InvokeAsync(() => Build(rig)), json);
                await c.Response.WriteAsync(payload == last ? ": keep-alive\n\n" : $"event: state\ndata: {payload}\n\n", ct);
                await c.Response.Body.FlushAsync(ct);
                last = payload;
                await changed.WaitAsync(TimeSpan.FromSeconds(5), ct);
                await Task.Delay(200, ct);
            }
        }
        catch (Exception ex) when (ex is OperationCanceledException or IOException)
        {
        }
        finally
        {
            rig.Bridge.Changed -= OnChanged;
        }
    }

    // --- commands ---------------------------------------------------------------------------------

    /// <summary>The window's buttons the browser may press.</summary>
    private static readonly Dictionary<string, Func<TelescopeSession, string?, ICommand>> Commands = new(StringComparer.OrdinalIgnoreCase)
    {
        ["connect"] = (s, _) => s.ConnectCommand,
        ["disconnect"] = (s, _) => s.DisconnectCommand,
        ["abort"] = (s, _) => s.AbortCommand,
        ["goto"] = (s, _) => s.GotoCommand,
        ["sync"] = (s, _) => s.SyncCommand,
        ["clearAlignment"] = (s, _) => s.ClearAlignmentCommand,
        ["nudge"] = (s, _) => s.NudgeAlignmentCommand,
        ["resetCorrection"] = (s, _) => s.ResetCorrectionCommand,
        ["refreshTonight"] = (s, _) => s.RefreshTonightCommand,
        ["refreshAlignmentStars"] = (s, _) => s.RefreshAlignmentStarsCommand,
        ["refreshWeather"] = (s, _) => s.RefreshWeatherCommand,
        ["refreshSerialPorts"] = (s, _) => s.RefreshSerialPortsCommand,
        ["refreshAscomDrivers"] = (s, _) => s.RefreshAscomDriversCommand,
        ["findAlpaca"] = (s, _) => s.FindAlpacaCommand,
        ["findMounts"] = (s, _) => s.FindMountsCommand,
        ["clearHorizon"] = (s, _) => s.ClearHorizonCommand,
        ["saveSettings"] = (s, _) => s.SaveSettingsCommand,
        ["useAtlasSky"] = (s, _) => s.UseAtlasSkyCommand,
    };

    private static readonly HashSet<string> NudgeDirections = ["Up", "Down", "Left", "Right"];

    private static Task<PhoneResult> RunCommandAsync(Rig rig, string name, string? arg)
    {
        if (name.Equals("clearSelection", StringComparison.OrdinalIgnoreCase))
            return rig.Context.InvokeAsync(() => { rig.Session.SelectedObject = null; return new PhoneResult(true, ""); });
        if (!Commands.TryGetValue(name, out var pick)) return Task.FromResult(new PhoneResult(false, "Unknown command."));
        if (name.Equals("nudge", StringComparison.OrdinalIgnoreCase) && (arg is null || !NudgeDirections.Contains(arg)))
            return Task.FromResult(new PhoneResult(false, "Nudge Up, Down, Left or Right."));
        return Background(rig, s =>
        {
            var command = pick(s, arg);
            object? parameter = name.Equals("nudge", StringComparison.OrdinalIgnoreCase) ? arg : null;
            if (!command.CanExecute(parameter)) return Task.CompletedTask;
            if (command is IAsyncRelayCommand a) return a.ExecuteAsync(parameter);
            command.Execute(parameter);
            return Task.CompletedTask;
        });
    }

    /// <summary>
    /// Runs work on the session and answers once it is done, or after a moment if it is still going
    /// (it may be waiting for a question to be answered in the browser, or for a slow mount).
    /// </summary>
    internal static async Task<PhoneResult> Background(Rig rig, Func<TelescopeSession, Task> work)
    {
        var task = rig.Context.InvokeAsync(() => work(rig.Session));
        if (await Task.WhenAny(task, Task.Delay(1500)) != task)
        {
            _ = task.ContinueWith(t => _ = t.Exception, TaskScheduler.Default);
            return new PhoneResult(true, "");
        }
        try
        {
            await task;
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or IOException or TimeoutException or OperationCanceledException)
        {
            return new PhoneResult(false, ex.Message);
        }
        return await rig.Context.InvokeAsync(() => new PhoneResult(true, rig.Session.LastMessage));
    }

    private static Task<PhoneResult> WithObject(Rig rig, string? id, Func<TelescopeSession, Core.Catalog.CelestialObject, Task> work) =>
        rig.Session.Catalog.Find(id ?? "") is not { } obj
            ? Task.FromResult(new PhoneResult(false, "Unknown object."))
            : Background(rig, s => work(s, obj));

    // --- settings and other values --------------------------------------------------------------

    /// <summary>The window's fields the browser may change, by name.</summary>
    private static readonly Dictionary<string, Action<TelescopeSession, JsonElement>> Setters = new(StringComparer.OrdinalIgnoreCase)
    {
        ["connection"] = (s, v) =>
        {
            if (Enum.TryParse<ConnectionKind>(v.GetString(), out var kind) && s.ConnectionOptions.FirstOrDefault(o => o.Kind == kind) is { } o)
                s.SelectedConnection = o;
        },
        ["host"] = (s, v) => s.Host = Text(v, 200),
        ["port"] = (s, v) => s.Port = Text(v, 10),
        ["serialPort"] = (s, v) => s.SerialPort = Text(v, 100),
        ["alpacaDevice"] = (s, v) => s.AlpacaDevice = Text(v, 5),
        ["ascomDriver"] = (s, v) => s.SelectedAscomDriver = s.AscomDrivers.FirstOrDefault(d => d.ProgId == v.GetString()) ?? s.SelectedAscomDriver,
        ["alpacaFound"] = (s, v) =>
        {
            int i = v.GetInt32();
            if (i >= 0 && i < s.AlpacaFound.Count) s.SelectedAlpacaFound = s.AlpacaFound[i];
        },
        ["mountFound"] = (s, v) =>
        {
            int i = v.GetInt32();
            if (i >= 0 && i < s.MountsFound.Count) s.SelectedMountFound = s.MountsFound[i];
        },
        ["slewRate"] = (s, v) => s.SlewRate = Math.Clamp(v.GetInt32(), 1, 9),
        ["tracking"] = (s, v) => s.IsTracking = v.GetBoolean(),
        ["reverseAzimuthButtons"] = (s, v) => s.ReverseAzimuthButtons = v.GetBoolean(),
        ["reverseAltitudeButtons"] = (s, v) => s.ReverseAltitudeButtons = v.GetBoolean(),
        ["minGotoAltitude"] = (s, v) => s.MinGotoAltitude = Finite(v),
        ["maxGotoAltitude"] = (s, v) => s.MaxGotoAltitude = Finite(v),
        // Turning Sun protection off asks (in the browser) for a solar filter first.
        ["sunProtection"] = (s, v) => s.SunProtection = v.GetBoolean(),
        ["stopAtAltitudeLimits"] = (s, v) => s.StopAtAltitudeLimits = v.GetBoolean(),
        ["checkAlignmentStars"] = (s, v) => s.CheckAlignmentStars = v.GetBoolean(),
        ["latitude"] = (s, v) => s.LatitudeText = Text(v, 40),
        ["longitude"] = (s, v) => s.LongitudeText = Text(v, 40),
        ["elevation"] = (s, v) => s.ElevationText = Text(v, 20),
        ["nightMode"] = (s, v) => s.NightMode = v.GetBoolean(),
        ["weatherEnabled"] = (s, v) => s.WeatherEnabled = v.GetBoolean(),
        ["mapTilesEnabled"] = (s, v) => s.MapTilesEnabled = v.GetBoolean(),
        ["mapSize"] = (s, v) =>
        {
            if (Enum.TryParse<MiniMapSize>(v.GetString(), out var size)) s.MapSize = size;
        },
        ["satellitesEnabled"] = (s, v) => s.SatellitesEnabled = v.GetBoolean(),
        ["aircraftEnabled"] = (s, v) => s.AircraftEnabled = v.GetBoolean(),
        ["aircraftSource"] = (s, v) =>
        {
            if (Enum.TryParse<AircraftSource>(v.GetString(), out var source) && Enum.IsDefined(source)) s.AircraftSource = source;
        },
        ["aircraftReceiverUrl"] = (s, v) => s.AircraftReceiverUrl = Text(v, 200),
        ["aircraftRadiusKm"] = (s, v) => s.AircraftRadiusKm = Finite(v),
        ["aircraftLookupsEnabled"] = (s, v) => s.AircraftLookupsEnabled = v.GetBoolean(),
        ["followMaxRate"] = (s, v) => s.FollowMaxRate = Finite(v),
        ["correctionStepIndex"] = (s, v) => s.CorrectionStepIndex = Math.Clamp(v.GetInt32(), 0, TelescopeSession.CorrectionStepLabels.Count - 1),
        ["shareActivity"] = (s, v) =>
        {
            s.Settings.ShareActivity = v.GetBoolean();
            s.Settings.Save();
        },
        ["apertureMm"] = (s, v) => s.ApertureMm = Finite(v),
        ["focalLengthMm"] = (s, v) => s.TelescopeFocalLengthMm = Finite(v),
        ["eyepieces"] = (s, v) => s.EyepiecesText = Text(v, 600),
        ["skyInput"] = (s, v) => s.SkyInputText = Text(v, 20),
        ["name"] = (s, v) =>
        {
            s.Settings.Name = Text(v, 60).Trim();
            s.Settings.Save();
        },
    };

    private static string Text(JsonElement v, int max)
    {
        string text = v.GetString() ?? "";
        return text.Length > max ? text[..max] : text;
    }

    private static double Finite(JsonElement v)
    {
        double d = v.GetDouble();
        return double.IsFinite(d) ? d : throw new FormatException("Not a number.");
    }

    private static Task<PhoneResult> SetAsync(Rig rig, Dictionary<string, JsonElement> values) => rig.Context.InvokeAsync(() =>
    {
        var unknown = values.Keys.Where(k => !Setters.ContainsKey(k)).ToList();
        if (unknown.Count > 0) return new PhoneResult(false, $"Unknown setting: {string.Join(", ", unknown)}.");
        try
        {
            foreach (var (name, value) in values) Setters[name](rig.Session, value);
        }
        catch (Exception ex) when (ex is InvalidOperationException or FormatException)
        {
            return new PhoneResult(false, $"Bad value: {ex.Message}");
        }
        return new PhoneResult(true, "");
    });

    private sealed record CommandRequest(string? Name, string? Arg);
    private sealed record IdRequest(string? Id);
    private sealed record PointRequest(double RaHours, double DecDeg);
    private sealed record LocationRequest(double Latitude, double Longitude);
}
