namespace OpenGoTo.Core;

/// <summary>
/// The app's folders in the user's profile. The project used to be called Celestron Manager, so the
/// first time one is used, the old "CelestronManager" folder is moved to the new name, keeping
/// settings, skylines, certificates and cached map tiles.
/// </summary>
public static class AppFolders
{
    private const string Name = "OpenGoTo";
    private const string OldName = "CelestronManager";

    private static readonly Dictionary<string, string> Resolved = new(StringComparer.Ordinal);

    /// <summary>Settings and skylines: %APPDATA%\OpenGoTo on Windows, ~/.config/OpenGoTo on Linux.</summary>
    public static string Roaming => Resolve(Environment.SpecialFolder.ApplicationData);

    /// <summary>Caches (map tiles, satellite orbits): %LOCALAPPDATA%\OpenGoTo on Windows, ~/.local/share/OpenGoTo on Linux.</summary>
    public static string Local => Resolve(Environment.SpecialFolder.LocalApplicationData);

    private static string Resolve(Environment.SpecialFolder folder)
    {
        string root = Environment.GetFolderPath(folder);
        lock (Resolved)
        {
            if (Resolved.TryGetValue(root, out var known)) return known;
            string path = MoveOldFolder(Path.Combine(root, OldName), Path.Combine(root, Name));
            Resolved[root] = path;
            return path;
        }
    }

    /// <summary>
    /// Moves <paramref name="oldPath"/> to <paramref name="newPath"/>; returns the folder to use. If both
    /// exist, the new one is kept, unless the old one's settings.json is newer (the new folder is left
    /// over from an earlier try): then the new one is set aside as "OpenGoTo.old-..." and replaced.
    /// </summary>
    public static string MoveOldFolder(string oldPath, string newPath)
    {
        if (!Directory.Exists(oldPath)) return newPath;
        try
        {
            if (Directory.Exists(newPath))
            {
                if (!SettingsAreNewer(oldPath, newPath)) return newPath;
                Directory.Move(newPath, $"{newPath}.old-{DateTime.Now:yyyyMMdd-HHmmss}");
            }
            Directory.Move(oldPath, newPath);
            return newPath;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return Directory.Exists(oldPath) ? oldPath : newPath; // in use (the old version still running?): try again next time
        }
    }

    private static bool SettingsAreNewer(string oldPath, string newPath)
    {
        var oldSettings = new FileInfo(Path.Combine(oldPath, "settings.json"));
        var newSettings = new FileInfo(Path.Combine(newPath, "settings.json"));
        return oldSettings.Exists && (!newSettings.Exists || newSettings.LastWriteTimeUtc < oldSettings.LastWriteTimeUtc);
    }
}
