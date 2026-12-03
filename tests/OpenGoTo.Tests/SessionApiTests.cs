using System.Net;
using System.Net.Http.Json;
using OpenGoTo.Core.Phone;
using OpenGoTo.Core.Session;

namespace OpenGoTo.Tests;

/// <summary>A headless session behind the web API, as the server runs it: pushed state and questions answered in the browser.</summary>
public sealed class SessionApiTests : IAsyncLifetime
{
    private const string Key = "session-key";
    private readonly SessionContext _context = new();
    private readonly WebPrompt _prompt = new();
    private TelescopeSession _session = null!;
    private SessionPhoneBridge _bridge = null!;
    private PhoneServer _server = null!;
    private HttpClient _http = null!;

    public async Task InitializeAsync()
    {
        var settings = new AppSettings
        {
            ReadOnly = true, FolderPath = Path.Combine(Path.GetTempPath(), "opengoto-tests"),
            WeatherEnabled = false, LocationConfirmed = true, LatitudeDeg = 45, LongitudeDeg = -75,
            Connection = ConnectionKind.SimulatorAux,
        };
        _session = await _context.InvokeAsync(() => new TelescopeSession(settings, _prompt, _context));
        _bridge = new SessionPhoneBridge(_session, _context);
        _server = new PhoneServer(_bridge, Key, null, null, 0, 0);
        await _server.StartAsync();
        _http = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{_server.HttpPort}/") };
        _http.DefaultRequestHeaders.Add("X-Key", Key);
    }

    public async Task DisposeAsync()
    {
        _http.Dispose();
        await _server.DisposeAsync();
        await _context.InvokeAsync(_session.ShutdownAsync);
        _bridge.Dispose();
        _context.Dispose();
    }

    [Fact]
    public async Task Event_stream_needs_the_key_and_pushes_the_state()
    {
        using var plain = new HttpClient();
        var r = await plain.GetAsync($"http://127.0.0.1:{_server.HttpPort}/api/events", HttpCompletionOption.ResponseHeadersRead);
        Assert.Equal(HttpStatusCode.Unauthorized, r.StatusCode);

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        using var response = await _http.GetAsync("api/events", HttpCompletionOption.ResponseHeadersRead, cts.Token);
        Assert.Equal("text/event-stream", response.Content.Headers.ContentType?.MediaType);
        using var reader = new StreamReader(await response.Content.ReadAsStreamAsync(cts.Token));
        Assert.Equal("event: state", await reader.ReadLineAsync(cts.Token));
        string? data = await reader.ReadLineAsync(cts.Token);
        Assert.StartsWith("data: {", data);
        Assert.Contains("\"connected\":false", data);

        // Connecting changes the state, which is pushed without asking.
        await _http.PostAsJsonAsync("api/connect", new { }, cts.Token);
        string? line;
        bool pushed = false;
        while ((line = await reader.ReadLineAsync(cts.Token)) is not null)
        {
            if (line.StartsWith("data: ", StringComparison.Ordinal) && line.Contains("\"connected\":true"))
            {
                pushed = true;
                break;
            }
        }
        Assert.True(pushed);
    }

    [Fact]
    public async Task GoTo_where_the_phone_points_needs_a_direction_and_an_aligned_telescope()
    {
        var bad = await _http.PostAsJsonAsync("api/aim", new { alt = 95.0, az = 10.0, track = false });
        Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);

        var r = await (await _http.PostAsJsonAsync("api/aim", new { alt = -1.0, az = 180.0, track = false })).Content.ReadFromJsonAsync<PhoneResult>();
        Assert.False(r!.Ok);
        Assert.Contains("isn't connected", r.Message);

        await _http.PostAsJsonAsync("api/connect", new { });
        r = await (await _http.PostAsJsonAsync("api/aim", new { alt = -1.0, az = 180.0, track = true })).Content.ReadFromJsonAsync<PhoneResult>();
        Assert.False(r!.Ok);
        Assert.Contains("Align the telescope", r.Message);
    }

    [Fact]
    public async Task A_question_is_answered_in_the_browser()
    {
        await _http.PostAsJsonAsync("api/connect", new { });
        // Align (as the browser UI's button does) asks first; the session waits for the answer.
        var align = _context.InvokeAsync(async () =>
        {
            _session.SelectedObject = _session.AlignmentStars[0];
            await _session.SyncCommand.ExecuteAsync(null);
        });

        PhonePrompt? question = null;
        for (int i = 0; i < 50 && question is null; i++)
        {
            var state = await _http.GetFromJsonAsync<PhoneState>("api/state");
            question = state!.Prompts?.FirstOrDefault();
            if (question is null) await Task.Delay(100);
        }
        Assert.NotNull(question);
        Assert.True(question.Question);
        Assert.Equal("Align", question.Title);
        Assert.False(align.IsCompleted);

        var answer = await (await _http.PostAsJsonAsync("api/prompt", new { id = question.Id, yes = true })).Content.ReadFromJsonAsync<PhoneResult>();
        Assert.True(answer!.Ok);
        await align.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Single(await _context.InvokeAsync(() => _session.SyncPoints.ToList()));
        Assert.Empty((await _http.GetFromJsonAsync<PhoneState>("api/state"))!.Prompts!);

        var again = await (await _http.PostAsJsonAsync("api/prompt", new { id = question.Id, yes = true })).Content.ReadFromJsonAsync<PhoneResult>();
        Assert.False(again!.Ok);
    }

    [Fact]
    public async Task Unanswered_questions_get_no()
    {
        var prompt = new WebPrompt { QuestionTimeout = TimeSpan.FromMilliseconds(100) };
        Assert.False(await prompt.ConfirmAsync("Near the Sun", "Continue?", PromptStyle.Warning).WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Empty(prompt.Pending);
    }
}
