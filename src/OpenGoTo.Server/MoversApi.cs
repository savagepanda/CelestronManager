using System.Text.Json;
using System.Text.Json.Serialization;
using OpenGoTo.Core.Phone;
using OpenGoTo.Core.Session;

namespace OpenGoTo.Server;

/// <summary>
/// Satellites and aircraft for the browser UI: the pass list, the aircraft around, what the sky view
/// draws, and following one with the telescope.
/// </summary>
public static class MoversApi
{
    // Issues as words ("TooFast"), not numbers.
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() } };

    public static void Map(RouteGroupBuilder desk)
    {
        desk.MapGet("/satellites", (HttpContext c, CancellationToken _) =>
        {
            var rig = DeskApi.Of(c);
            return rig.Context.InvokeAsync(() => Results.Json(new
            {
                status = rig.Session.SatelliteStatus,
                passes = rig.Session.SatellitePassRows(),
            }, Json));
        });
        // A lambda taking only the HttpContext would be taken for a RequestDelegate, which drops what it
        // returns (the page then gets an empty reply): the declared return type makes it a handler.
        desk.MapPost("/satellites/refresh", Task<PhoneResult> (HttpContext c) =>
        {
            var rig = DeskApi.Of(c);
            return rig.Context.InvokeAsync(() =>
            {
                _ = rig.Session.RefreshSatellitesAsync(force: true);
                return new PhoneResult(true, "");
            });
        });
        // Asking for the aircraft keeps their positions coming for the next half minute.
        desk.MapGet("/aircraft", (HttpContext c, CancellationToken _) =>
        {
            var rig = DeskApi.Of(c);
            return rig.Context.InvokeAsync(() =>
            {
                var s = rig.Session;
                if (s.AircraftEnabled) s.WantAircraft();
                return Results.Json(new { enabled = s.AircraftEnabled, status = s.AircraftStatus, aircraft = s.AircraftRows() }, Json);
            });
        });
        desk.MapGet("/sky/movers", (HttpContext c, bool? aircraft) =>
        {
            var rig = DeskApi.Of(c);
            return rig.Context.InvokeAsync(() =>
            {
                var s = rig.Session;
                if (aircraft == true && s.AircraftEnabled) s.WantAircraft();
                return Results.Json(new { now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), movers = s.SkyMovers() }, Json);
            });
        });
        desk.MapPost("/follow", (HttpContext c, FollowRequest req) =>
            string.IsNullOrEmpty(req.Id) || req.Id.Length > 40
                ? Task.FromResult(new PhoneResult(false, "Nothing to follow."))
                : DeskApi.Background(DeskApi.Of(c), s => s.FollowAsync(req.Id)));
        desk.MapPost("/follow/stop", Task<PhoneResult> (HttpContext c) => DeskApi.Background(DeskApi.Of(c), s => s.StopFollowingAsync()));
    }

    private sealed record FollowRequest(string? Id);
}
