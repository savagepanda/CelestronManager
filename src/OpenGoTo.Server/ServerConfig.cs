using System.Text.Json;
using OpenGoTo.Core.Phone;
using OpenGoTo.Core.Session;

namespace OpenGoTo.Server;

/// <summary>The server's own settings (server.json in the data folder).</summary>
public sealed class ServerConfig
{
    /// <summary>HTTPS on every network interface: phones and other computers use this.</summary>
    public int HttpsPort { get; set; } = 8743;

    /// <summary>Plain HTTP, for a browser on this computer (or everywhere, with <see cref="HttpOnAllInterfaces"/>).</summary>
    public int HttpPort { get; set; } = 8744;

    /// <summary>
    /// Also serve plain HTTP to other computers. Easier (no certificate warning) but the telescope keys
    /// cross the network unencrypted, and phones need HTTPS for the compass, camera and GPS anyway.
    /// </summary>
    public bool HttpOnAllInterfaces { get; set; }

    /// <summary>Key for the server page, where telescopes are added and removed.</summary>
    public string AdminKey { get; set; } = "";

    /// <summary>Look on GitHub once a day for a newer release, to say so on the server page (<see cref="UpdateCheck"/>).</summary>
    public bool CheckForUpdates { get; set; } = true;

    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    public static ServerConfig LoadOrCreate(string folder)
    {
        string path = Path.Combine(folder, "server.json");
        ServerConfig config;
        try
        {
            config = File.Exists(path) ? JsonSerializer.Deserialize<ServerConfig>(File.ReadAllText(path), JsonOptions) ?? new() : new();
        }
        catch (JsonException)
        {
            config = new();
        }
        if (string.IsNullOrEmpty(config.AdminKey))
        {
            config.AdminKey = PhoneApi.NewKey();
            Directory.CreateDirectory(folder);
            File.WriteAllText(path, JsonSerializer.Serialize(config, JsonOptions));
        }
        return config;
    }
}

/// <summary>Where the server keeps its files, from --data, $OPENGOTO_DATA ($CELESTRON_MANAGER_DATA before the rename) or the default.</summary>
public static class DataFolder
{
    /// <summary>
    /// The default: "server" in the OpenGoTo settings folder (%APPDATA%\OpenGoTo on Windows,
    /// ~/.config/OpenGoTo on Linux), where the old desktop app kept its own settings.
    /// </summary>
    public static string Default => Path.Combine(AppSettings.Folder, "server");

    public static string Resolve(string[] args)
    {
        int i = Array.IndexOf(args, "--data");
        if (i >= 0 && i + 1 < args.Length) return Path.GetFullPath(args[i + 1]);
        foreach (var name in new[] { "OPENGOTO_DATA", "CELESTRON_MANAGER_DATA" })
            if (Environment.GetEnvironmentVariable(name) is { Length: > 0 } env) return Path.GetFullPath(env);
        return Default;
    }
}
