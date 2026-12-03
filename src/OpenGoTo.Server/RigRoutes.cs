using OpenGoTo.Core.Phone;

namespace OpenGoTo.Server;

/// <summary>
/// One telescope's pages and APIs under <c>/r/{rig}/</c>: the browser UI and its assets, the phone
/// page, the browser UI's API (<see cref="DeskApi"/>) and the phone API, each needing the telescope's key.
/// The server maps them, and so do the tests, so both run the same routes.
/// </summary>
public static class RigRoutes
{
    /// <summary>Maps the routes; returns the <c>/r/{rig}</c> group for the server to add to.</summary>
    public static RouteGroupBuilder Map(IEndpointRouteBuilder app, RigRegistry rigs, TileStore tiles)
    {
        // The browser UI (desk.html sends phones on to the phone page). Routing treats "/r/x" and "/r/x/"
        // alike; the pages use relative paths, so send the first to the second.
        app.MapGet("/r/{rig}", (string rig, HttpRequest request) =>
            !request.Path.Value!.EndsWith('/') ? Results.Redirect($"/r/{Uri.EscapeDataString(rig)}/")
            : rigs.Find(rig) is null ? Results.NotFound("There is no such telescope here.")
            : Results.Content(EmbeddedPage.Get("desk.html"), "text/html; charset=utf-8"));
        app.MapGet("/r/{rig}/assets/{file}", (string rig, string file, HttpResponse response) =>
        {
            if (rigs.Find(rig) is null || !EmbeddedPage.Exists(file)) return Results.NotFound();
            response.Headers.CacheControl = "no-cache"; // check with the server each time, so an update shows at once
            string type = Path.GetExtension(file) switch
            {
                ".js" => "text/javascript; charset=utf-8",
                ".css" => "text/css; charset=utf-8",
                _ => "text/plain; charset=utf-8",
            };
            return Results.Content(EmbeddedPage.Get(file), type);
        });
        app.MapGet("/r/{rig}/phone", (string rig) => rigs.Find(rig) is null
            ? Results.NotFound("There is no such telescope here.")
            : Results.Content(PhonePage.Html, "text/html; charset=utf-8"));

        var rigGroup = app.MapGroup("/r/{rig}");
        DeskApi.Map(rigGroup, rigs, tiles);
        PhoneApi.Map(rigGroup, c => c.GetRouteValue("rig") is string id ? rigs.Find(id)?.Api : null);
        return rigGroup;
    }
}
