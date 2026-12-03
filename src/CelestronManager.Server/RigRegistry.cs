using System.Text;
using CelestronManager.Core.Session;

namespace CelestronManager.Server;

/// <summary>
/// The telescopes this server drives, each in its own folder under rigs/. Starts them all when the
/// server starts (the first time, one called "Main scope", with the desktop app's settings if it has any)
/// and shuts them down cleanly when it stops.
/// </summary>
public sealed class RigRegistry(ServerContext server, ILogger<RigRegistry> log) : IHostedService
{
    private readonly Dictionary<string, Rig> _rigs = new(StringComparer.Ordinal);
    private readonly SemaphoreSlim _gate = new(1, 1);

    private string RigsFolder => Path.Combine(server.DataFolder, "rigs");

    public Rig? Find(string id)
    {
        lock (_rigs) return _rigs.GetValueOrDefault(id);
    }

    public IReadOnlyList<Rig> All
    {
        get { lock (_rigs) return _rigs.Values.OrderBy(r => r.Name, StringComparer.CurrentCultureIgnoreCase).ToList(); }
    }

    public async Task StartAsync(CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(RigsFolder);
        var folders = Directory.GetDirectories(RigsFolder);
        if (folders.Length == 0)
        {
            string main = Path.Combine(RigsFolder, Rig.MainId);
            Directory.CreateDirectory(main);
            ImportDesktopSettings(main);
            folders = [main];
        }
        foreach (var folder in folders)
        {
            string id = Path.GetFileName(folder);
            try
            {
                var rig = await Rig.OpenAsync(id, folder, log);
                lock (_rigs) _rigs[id] = rig;
                log.LogInformation("Telescope \"{Name}\" ready at /r/{Id}/", rig.Name, id);
            }
            catch (Exception ex)
            {
                log.LogError(ex, "Could not start telescope {Id}", id);
            }
        }
    }

    /// <summary>The first time, start from the desktop app's location, connection and skyline (if it has been used here).</summary>
    private void ImportDesktopSettings(string folder)
    {
        foreach (var file in new[] { "settings.json", "horizon.json" })
        {
            string from = Path.Combine(AppSettings.Folder, file);
            if (!File.Exists(from)) continue;
            try
            {
                File.Copy(from, Path.Combine(folder, file));
                log.LogInformation("Copied the desktop app's {File}.", file);
            }
            catch (IOException ex)
            {
                log.LogWarning("Could not copy the desktop app's {File}: {Message}", file, ex.Message);
            }
        }
    }

    /// <summary>Adds a telescope with this name; its id comes from the name.</summary>
    public async Task<Rig> CreateAsync(string name)
    {
        name = name.Trim();
        if (name.Length is 0 or > 60) throw new ArgumentException("Give the telescope a name of up to 60 characters.");
        await _gate.WaitAsync();
        try
        {
            string id = UniqueId(Slug(name));
            var rig = await Rig.OpenAsync(id, Path.Combine(RigsFolder, id), log, name);
            lock (_rigs) _rigs[id] = rig;
            log.LogInformation("Added telescope \"{Name}\" at /r/{Id}/", name, id);
            return rig;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Stops a telescope and moves its folder to deleted/ (nothing is thrown away).</summary>
    public async Task<bool> RemoveAsync(string id)
    {
        await _gate.WaitAsync();
        try
        {
            Rig? rig;
            lock (_rigs)
            {
                if (!_rigs.Remove(id, out rig)) return false;
            }
            await rig.DisposeAsync();
            string deleted = Path.Combine(server.DataFolder, "deleted");
            Directory.CreateDirectory(deleted);
            Directory.Move(rig.Folder, Path.Combine(deleted, $"{id}-{DateTime.UtcNow:yyyyMMddHHmmss}"));
            log.LogInformation("Removed telescope \"{Name}\"", rig.Name);
            return true;
        }
        finally
        {
            _gate.Release();
        }
    }

    private string UniqueId(string slug)
    {
        string id = slug;
        for (int n = 2; Find(id) is not null || Directory.Exists(Path.Combine(RigsFolder, id)); n++) id = $"{slug}-{n}";
        return id;
    }

    /// <summary>"Ann's 8SE" → "anns-8se".</summary>
    public static string Slug(string name)
    {
        var sb = new StringBuilder();
        foreach (char ch in name.Normalize(NormalizationForm.FormD).ToLowerInvariant())
        {
            if (ch is >= 'a' and <= 'z' or >= '0' and <= '9') sb.Append(ch);
            else if (ch is ' ' or '-' or '_' or '.' && sb.Length > 0 && sb[^1] != '-') sb.Append('-');
        }
        string slug = sb.ToString().Trim('-');
        return slug.Length == 0 ? "scope" : slug.Length > 40 ? slug[..40].TrimEnd('-') : slug;
    }

    public async Task StopAsync(CancellationToken cancellationToken)
    {
        List<Rig> rigs;
        lock (_rigs)
        {
            rigs = [.. _rigs.Values];
            _rigs.Clear();
        }
        await Task.WhenAll(rigs.Select(r => r.DisposeAsync().AsTask()));
    }
}
