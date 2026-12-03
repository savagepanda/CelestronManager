using System.Collections.Specialized;
using OpenGoTo.Core.Phone;
using OpenGoTo.Core.Session;

namespace OpenGoTo.Server;

/// <summary>
/// One telescope the server drives: its own session (on its own thread), settings folder, key and
/// API. Several can run side by side, e.g. at a star party with every mount on the same WiFi.
/// </summary>
public sealed class Rig : IAsyncDisposable
{
    private readonly ILogger _log;

    private Rig(string id, string folder, SessionContext context, TelescopeSession session, ILogger log)
    {
        Id = id;
        Folder = folder;
        Context = context;
        Session = session;
        Prompt = (WebPrompt)session.Prompt;
        Bridge = new SessionPhoneBridge(session, context);
        Api = new PhoneApi(Bridge, session.Settings.PhoneKey);
        _log = log;
        session.Log.CollectionChanged += OnLog;
        Api.Start();
    }

    public string Id { get; }
    public string Folder { get; }
    public SessionContext Context { get; }
    public TelescopeSession Session { get; }
    public WebPrompt Prompt { get; }
    public SessionPhoneBridge Bridge { get; }
    public PhoneApi Api { get; }

    /// <summary>The telescope's key: whoever has it can use this telescope (it is in the telescope's link and QR code).</summary>
    public string Key => Session.Settings.PhoneKey;

    /// <summary>The id of the telescope a new server starts with.</summary>
    public const string MainId = "main";

    /// <summary>What the first telescope is called until it is given a name of its own.</summary>
    public const string MainName = "Main scope";

    public string Name => Session.Settings.Name is { Length: > 0 } n ? n : Id == MainId ? MainName : Id;

    /// <summary>Opens the telescope kept in <paramref name="folder"/>, creating its settings if new.</summary>
    public static async Task<Rig> OpenAsync(string id, string folder, ILogger log, string? name = null)
    {
        Directory.CreateDirectory(folder);
        var settings = AppSettings.Load(folder);
        if (name is not null) settings.Name = name;
        if (string.IsNullOrEmpty(settings.PhoneKey)) settings.PhoneKey = PhoneApi.NewKey();
        settings.Save();

        var context = new SessionContext($"Telescope {id}");
        context.UnhandledException += (_, ex) => log.LogError(ex, "[{Rig}] Unexpected error", id);
        var session = await context.InvokeAsync(() => new TelescopeSession(settings, new WebPrompt(), context));
        return new Rig(id, folder, context, session, log);
    }

    private void OnLog(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (e.Action != NotifyCollectionChangedAction.Add || e.NewItems is null) return;
        foreach (LogEntry entry in e.NewItems)
        {
            if (entry.IsError) _log.LogWarning("[{Rig}] {Message}", Id, entry.Message);
            else _log.LogInformation("[{Rig}] {Message}", Id, entry.Message);
        }
    }

    /// <summary>A summary for the server page.</summary>
    public Task<RigInfo> DescribeAsync() => Context.InvokeAsync(() => new RigInfo(
        Id, Name, Session.IsConnected, Session.ConnectionStatus, Session.MountState, Session.SelectedConnection.Label, Session.IsNightNow));

    public async ValueTask DisposeAsync()
    {
        await Api.DisposeAsync();
        try
        {
            await Context.InvokeAsync(Session.ShutdownAsync).WaitAsync(TimeSpan.FromSeconds(10));
        }
        catch (TimeoutException)
        {
            _log.LogWarning("[{Rig}] The telescope did not shut down in time.", Id);
        }
        Session.Log.CollectionChanged -= OnLog;
        Bridge.Dispose();
        Context.Dispose();
    }
}

/// <param name="Dark">True when the Sun is down at this telescope's location (the server page turns red then).</param>
public sealed record RigInfo(string Id, string Name, bool Connected, string ConnectionStatus, string MountState, string Connection, bool Dark);
