using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.StaticFiles;

namespace OpenGoTo.Core.Help;

/// <summary>
/// The user help (docs/help in the repository), embedded in this assembly so it works in the field
/// without internet: the server and the desktop app's phone remote serve it at /help/. The same files
/// are the help on the project site (<see cref="OnlineUrl"/>).
/// </summary>
public static class HelpSite
{
    public const string OnlineUrl = "https://savagepanda.github.io/OpenGoTo/help/";

    private const string Prefix = "help/";
    private static readonly FileExtensionContentTypeProvider ContentTypes = new();

    /// <summary>Published path (e.g. "media/connect.mp4") to manifest resource name.</summary>
    private static readonly Dictionary<string, string> Resources = typeof(HelpSite).Assembly.GetManifestResourceNames()
        .Select(n => (Name: n, Path: n.Replace('\\', '/')))
        .Where(r => r.Path.StartsWith(Prefix, StringComparison.Ordinal))
        .ToDictionary(r => r.Path[Prefix.Length..], r => r.Name, StringComparer.OrdinalIgnoreCase);

    /// <summary>Every help file's path under /help/.</summary>
    public static IReadOnlyCollection<string> Paths => Resources.Keys;

    /// <summary>The file at <paramref name="path"/> ("" is the index; "wifi" finds wifi.html), or null.</summary>
    public static Stream? Open(string? path, out string resolvedPath)
    {
        resolvedPath = string.IsNullOrEmpty(path) || path.EndsWith('/') ? (path ?? "") + "index.html" : path;
        if (!Resources.ContainsKey(resolvedPath) && Resources.ContainsKey(resolvedPath + ".html")) resolvedPath += ".html";
        return Resources.TryGetValue(resolvedPath, out var name) ? typeof(HelpSite).Assembly.GetManifestResourceStream(name) : null;
    }

    /// <summary>Serves the help at /help/ (and /help redirects there).</summary>
    public static void Map(IEndpointRouteBuilder app)
    {
        app.MapGet("/help/{**path}", (string? path, HttpContext ctx) =>
        {
            // Routing matches "/help" and "/help/" alike; the page's relative links need the slash.
            if (string.IsNullOrEmpty(path) && !ctx.Request.Path.Value!.EndsWith('/'))
                return Results.Redirect("/help/" + ctx.Request.QueryString);
            var stream = Open(path, out string resolved);
            if (stream is null) return Results.NotFound();
            if (!ContentTypes.TryGetContentType(resolved, out var type)) type = "application/octet-stream";
            if (type.StartsWith("text/", StringComparison.Ordinal) || type == "application/javascript") type += "; charset=utf-8";
            // Pages are checked each time; clips and pictures are named with ?v= when they change.
            ctx.Response.Headers.CacheControl = resolved.EndsWith(".html", StringComparison.OrdinalIgnoreCase) ? "no-cache" : "public, max-age=604800";
            return Results.Stream(stream, type, enableRangeProcessing: true); // range requests: Safari plays video only with them
        });
    }
}
