using System.Collections.Concurrent;

namespace CelestronManager.Server;

/// <summary>The server's own pages (Pages/*.html), embedded in the assembly.</summary>
public static class EmbeddedPage
{
    private static readonly ConcurrentDictionary<string, string> Cache = new();

    private static readonly HashSet<string> Names = typeof(EmbeddedPage).Assembly.GetManifestResourceNames()
        .Select(n => n[(n.IndexOf(".Pages.", StringComparison.Ordinal) + ".Pages.".Length)..]).ToHashSet(StringComparer.Ordinal);

    public static bool Exists(string fileName) => Names.Contains(fileName);

    public static string Get(string fileName) => Cache.GetOrAdd(fileName, name =>
    {
        var asm = typeof(EmbeddedPage).Assembly;
        string resource = asm.GetManifestResourceNames().Single(n => n.EndsWith("." + name, StringComparison.Ordinal));
        using var reader = new StreamReader(asm.GetManifestResourceStream(resource)!);
        return reader.ReadToEnd();
    });
}
