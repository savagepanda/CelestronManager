using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace OpenGoTo.Tests;

/// <summary>
/// The server's routes for one telescope, as <c>opengoto-server</c> maps them: its pages, the browser
/// UI's API under api/desk/ and the phone API under api/, all behind the telescope's key.
/// </summary>
public sealed class ServerEndpointTests : IAsyncLifetime
{
    private readonly ServerHost _server = new();
    private HttpClient _http = null!;

    public async Task InitializeAsync()
    {
        await _server.StartAsync();
        _http = _server.Client();
    }

    public async Task DisposeAsync()
    {
        _http.Dispose();
        await _server.DisposeAsync();
    }

    private async Task<JsonElement> GetJsonAsync(string path)
    {
        using var r = await _http.GetAsync(path);
        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        return await r.Content.ReadFromJsonAsync<JsonElement>();
    }

    /// <summary>Posts and reads the answer, which must be JSON (not an empty reply).</summary>
    private async Task<JsonElement> PostAsync(string path, object? body = null)
    {
        using var r = await _http.PostAsJsonAsync(path, body ?? new { });
        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        Assert.Equal("application/json", r.Content.Headers.ContentType?.MediaType);
        return await r.Content.ReadFromJsonAsync<JsonElement>();
    }

    private static (bool Ok, string Message) Result(JsonElement e) => (e.GetProperty("ok").GetBoolean(), e.GetProperty("message").GetString() ?? "");

    // --- pages ------------------------------------------------------------------------------------

    [Fact]
    public async Task Serves_the_pages()
    {
        using var plain = new HttpClient { BaseAddress = _server.BaseAddress };
        using (var desk = await plain.GetAsync("r/main")) // redirected to r/main/
        {
            Assert.Equal(HttpStatusCode.OK, desk.StatusCode);
            Assert.EndsWith("/r/main/", desk.RequestMessage!.RequestUri!.AbsolutePath);
            Assert.Contains("assets/desk.js", await desk.Content.ReadAsStringAsync());
        }
        using (var js = await plain.GetAsync("r/main/assets/desk.js"))
        {
            Assert.Equal(HttpStatusCode.OK, js.StatusCode);
            Assert.Equal("text/javascript", js.Content.Headers.ContentType?.MediaType);
        }
        using (var phone = await plain.GetAsync("r/main/phone")) Assert.Equal(HttpStatusCode.OK, phone.StatusCode);
        using (var asset = await plain.GetAsync("r/main/assets/secrets.json")) Assert.Equal(HttpStatusCode.NotFound, asset.StatusCode);
        using (var other = await plain.GetAsync("r/nobody/")) Assert.Equal(HttpStatusCode.NotFound, other.StatusCode);
    }

    // --- the key ----------------------------------------------------------------------------------

    [Fact]
    public async Task Desk_api_needs_the_key()
    {
        using var plain = _server.Client(withKey: false);
        using (var r = await plain.GetAsync("api/desk/state")) Assert.Equal(HttpStatusCode.Unauthorized, r.StatusCode);
        using (var r = await plain.PostAsJsonAsync("api/desk/follow/stop", new { })) Assert.Equal(HttpStatusCode.Unauthorized, r.StatusCode);

        using var wrong = new HttpClient { BaseAddress = _http.BaseAddress };
        wrong.DefaultRequestHeaders.Add("X-Key", "not-the-key");
        using (var r = await wrong.GetAsync("api/desk/state")) Assert.Equal(HttpStatusCode.Unauthorized, r.StatusCode);

        var state = await GetJsonAsync("api/desk/state");
        Assert.Equal("Main scope", state.GetProperty("name").GetString());
        Assert.False(state.GetProperty("telescope").GetProperty("connected").GetBoolean());
    }

    [Fact]
    public async Task Unknown_telescope_is_not_found()
    {
        using var other = new HttpClient { BaseAddress = new Uri(_server.BaseAddress, "r/nobody/") };
        other.DefaultRequestHeaders.Add("X-Key", ServerHost.Key);
        using var r = await other.GetAsync("api/desk/state");
        Assert.Equal(HttpStatusCode.NotFound, r.StatusCode);
    }

    // --- answers ----------------------------------------------------------------------------------

    [Fact]
    public async Task Stopping_a_follow_and_refreshing_satellites_answer()
    {
        // Both were once taken for RequestDelegates and answered with an empty 200.
        Assert.True(Result(await PostAsync("api/desk/follow/stop")).Ok);
        Assert.True(Result(await PostAsync("api/desk/satellites/refresh")).Ok);
    }

    [Fact]
    public async Task Bad_requests_say_why()
    {
        Assert.Equal((false, "Nothing to follow."), Result(await PostAsync("api/desk/follow", new { id = "" })));
        Assert.Equal((false, "Unknown object."), Result(await PostAsync("api/desk/goto-object", new { id = "no such thing" })));
        Assert.Equal((false, "Bad position."), Result(await PostAsync("api/desk/slew-to", new { raHours = 1.0, decDeg = 95.0 })));
        Assert.Equal((false, "Bad location."), Result(await PostAsync("api/desk/location", new { latitude = 100.0, longitude = 0.0 })));
    }

    [Fact]
    public async Task Sets_the_location()
    {
        Assert.True(Result(await PostAsync("api/desk/location", new { latitude = 51.5, longitude = -0.1 })).Ok);
        var site = (await GetJsonAsync("api/desk/state")).GetProperty("site");
        Assert.Equal(51.5, site.GetProperty("latitudeDeg").GetDouble(), 6);
        Assert.Equal(-0.1, site.GetProperty("longitudeDeg").GetDouble(), 6);
    }

    [Fact]
    public async Task Object_info_for_something_not_listed_says_so_without_asking_the_web()
    {
        // No satellites are downloaded here, so a satellite is unknown: answered at once, offline.
        var info = await GetJsonAsync("api/desk/object-info?id=sat:25544");
        Assert.False(info.GetProperty("found").GetBoolean());
        Assert.Equal("It is no longer listed.", info.GetProperty("message").GetString());

        var phone = await GetJsonAsync("api/object-info?id=ac:abcdef");
        Assert.Equal("It is no longer listed.", phone.GetProperty("message").GetString());
    }

    // --- the phone API on the same telescope --------------------------------------------------------

    [Fact]
    public async Task Phone_selection_shows_in_the_browser_ui()
    {
        Assert.True(Result(await PostAsync("api/select", new { id = "M 31" })).Ok);
        var selected = (await GetJsonAsync("api/desk/state")).GetProperty("selected");
        Assert.Equal("M 31", selected.GetProperty("id").GetString());
        Assert.Contains("Andromeda", selected.GetProperty("title").GetString());
    }
}
