using System.Text.Json;
using OpenGoTo.Core;

namespace OpenGoTo.Server;

/// <summary>A release newer than the running server.</summary>
/// <param name="Version">Its version, without the tag's "v".</param>
/// <param name="Url">Its page on GitHub, with the downloads.</param>
/// <param name="Tag">Its tag, such as "v0.2.0", which names its download folder.</param>
public sealed record LatestRelease(string Version, string Url, string Tag);

/// <summary>
/// Looks for a newer release on GitHub when the server starts and then once a day, so the server
/// page can say one is out. It only reads the latest release's number and page: nothing is downloaded
/// or installed, and nothing about this server is sent beyond what any web request carries. Off with
/// "CheckForUpdates": false in server.json; development builds don't look.
/// </summary>
public sealed class UpdateCheck : BackgroundService
{
    public static readonly string LatestReleaseApi = AppInfo.ProjectUrl.Replace("https://github.com/", "https://api.github.com/repos/") + "/releases/latest";

    private readonly bool _enabled;
    private readonly string _current;
    private readonly ILogger _log;
    private readonly HttpMessageHandler? _handler;

    /// <param name="handler">For tests: answers the request instead of GitHub.</param>
    public UpdateCheck(bool enabled, string currentVersion, ILogger log, HttpMessageHandler? handler = null)
    {
        _enabled = enabled;
        _current = currentVersion;
        _log = log;
        _handler = handler;
    }

    /// <summary>The newer release, or null if there is none (or it couldn't be looked up).</summary>
    public LatestRelease? Available { get; private set; }

    /// <summary>Whether it looks at all: on in server.json, and not a development build.</summary>
    public bool Enabled => _enabled && !_current.EndsWith("-dev", StringComparison.Ordinal);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!Enabled) return;
        using var timer = new PeriodicTimer(TimeSpan.FromDays(1));
        do await CheckAsync(stoppingToken);
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    /// <summary>Asks GitHub for the latest release. Without internet (a dark field), it quietly keeps what it knew.</summary>
    public async Task CheckAsync(CancellationToken ct = default)
    {
        try
        {
            using var http = _handler is null ? new HttpClient() : new HttpClient(_handler, disposeHandler: false);
            http.Timeout = TimeSpan.FromSeconds(15);
            http.DefaultRequestHeaders.UserAgent.ParseAdd(AppInfo.UserAgent);
            http.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
            var latest = ParseRelease(await http.GetStringAsync(LatestReleaseApi, ct));
            if (latest is not null && IsNewer(latest.Version, _current))
            {
                if (Available?.Version != latest.Version)
                    _log.LogInformation("OpenGoTo {Version} is out (this is {Current}): {Url}", latest.Version, _current, latest.Url);
                Available = latest;
            }
            else if (latest is not null)
            {
                Available = null;
            }
        }
        catch (Exception ex) when (!ct.IsCancellationRequested && ex is HttpRequestException or TaskCanceledException or JsonException)
        {
            _log.LogDebug("Could not look for a newer version: {Message}", ex.Message);
        }
    }

    /// <summary>The release in GitHub's answer for releases/latest, or null if it has no usable version.</summary>
    public static LatestRelease? ParseRelease(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        if (root.ValueKind != JsonValueKind.Object) return null;
        if (root.TryGetProperty("draft", out var draft) && draft.ValueKind == JsonValueKind.True) return null;
        if (root.TryGetProperty("prerelease", out var pre) && pre.ValueKind == JsonValueKind.True) return null;
        if (!root.TryGetProperty("tag_name", out var tag) || tag.GetString() is not { } tagName) return null;
        string version = tagName.TrimStart('v', 'V');
        if (Numbers(version) is null) return null;
        // Only ever link to this project's own release pages.
        string fallback = AppInfo.ProjectUrl + "/releases/latest";
        string url = root.TryGetProperty("html_url", out var u) && u.GetString() is { } s
            && s.StartsWith(AppInfo.ProjectUrl + "/releases/", StringComparison.Ordinal) ? s : fallback;
        return new LatestRelease(version, url, tagName);
    }

    /// <summary>
    /// Whether <paramref name="latest"/> is a later version than <paramref name="current"/>. A version with
    /// a suffix ("0.2.0-dev") comes before the same version without one.
    /// </summary>
    public static bool IsNewer(string latest, string current)
    {
        if (Numbers(latest) is not { } l || Numbers(current) is not { } c) return false;
        int byNumber = l.CompareTo(c);
        if (byNumber != 0) return byNumber > 0;
        return HasSuffix(current) && !HasSuffix(latest);
    }

    private static bool HasSuffix(string v) => v.IndexOfAny(['-', '+']) >= 0;

    /// <summary>"1.2.3" (or "v1.2", "1.2.3-beta") as a Version, with missing parts as 0.</summary>
    private static Version? Numbers(string v)
    {
        v = v.TrimStart('v', 'V');
        int end = v.IndexOfAny(['-', '+']);
        if (end >= 0) v = v[..end];
        var parts = v.Split('.');
        if (parts.Length is < 1 or > 4) return null;
        var n = new int[4];
        for (int i = 0; i < parts.Length; i++)
            if (!int.TryParse(parts[i], System.Globalization.NumberStyles.None, null, out n[i])) return null;
        return new Version(n[0], n[1], n[2], n[3]);
    }
}
