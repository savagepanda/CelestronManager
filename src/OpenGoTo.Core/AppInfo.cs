using System.Reflection;

namespace OpenGoTo.Core;

/// <summary>Facts about the app itself.</summary>
public static class AppInfo
{
    public const string ProjectUrl = "https://github.com/savagepanda/OpenGoTo";

    /// <summary>
    /// This build's version, such as "0.2.0": a release's tag without the "v", or "0.0.0-dev" when
    /// built from source (see Directory.Build.props).
    /// </summary>
    public static string Version { get; } = ReadVersion();

    /// <summary>Built from source rather than by the release workflow.</summary>
    public static bool IsDevelopmentBuild => Version.EndsWith("-dev", StringComparison.Ordinal);

    private static string ReadVersion()
    {
        string? v = typeof(AppInfo).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        if (string.IsNullOrEmpty(v)) return "0.0.0-dev";
        int plus = v.IndexOf('+'); // the SDK adds "+<commit>"
        return plus >= 0 ? v[..plus] : v;
    }

    /// <summary>
    /// Sent with every web request. OpenStreetMap's tile policy (and good manners towards the other
    /// free services) asks for an agent that names the app and says where to find out about it.
    /// </summary>
    public const string UserAgent = "OpenGoTo/1.0 (+" + ProjectUrl + ")";
}
