using System.Text.RegularExpressions;
using OpenGoTo.Core.Help;

namespace OpenGoTo.Tests;

/// <summary>The help (docs/help): embedded whole, and every clip, picture and link into it is there.</summary>
public partial class HelpTests
{
    private static readonly string Root = FindRoot();

    private static string FindRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir != null; dir = dir.Parent)
            if (File.Exists(Path.Combine(dir.FullName, "docs", "help", "index.html"))) return dir.FullName;
        throw new DirectoryNotFoundException("The repository (docs/help/index.html) wasn't found above the test folder.");
    }

    private static string Read(params string[] path) => File.ReadAllText(Path.Combine([Root, .. path]));

    private static string Index => Read("docs", "help", "index.html");

    private static HashSet<string> ArticleIds() =>
        ArticleId().Matches(Index).Select(m => m.Groups[1].Value).ToHashSet(StringComparer.Ordinal);

    [Fact]
    public void Index_and_short_names_resolve()
    {
        using (var index = HelpSite.Open("", out string path))
        {
            Assert.NotNull(index);
            Assert.Equal("index.html", path);
            Assert.Contains("id=\"getting-started\"", new StreamReader(index!).ReadToEnd());
        }
        using (var wifi = HelpSite.Open("wifi", out string path))
        {
            Assert.NotNull(wifi);
            Assert.Equal("wifi.html", path);
        }
        Assert.Null(HelpSite.Open("no-such-page", out _));
        Assert.Null(HelpSite.Open("../OpenGoTo.Core.dll", out _));
    }

    [Fact]
    public void Every_help_file_is_embedded()
    {
        string help = Path.Combine(Root, "docs", "help");
        var files = Directory.GetFiles(help, "*", SearchOption.AllDirectories)
            .Where(f => !f.EndsWith(".md", StringComparison.OrdinalIgnoreCase))
            .Select(f => Path.GetRelativePath(help, f).Replace('\\', '/'));
        Assert.Empty(files.Except(HelpSite.Paths, StringComparer.OrdinalIgnoreCase));
    }

    [Fact]
    public void Every_clip_and_picture_is_there()
    {
        var clips = Clip().Matches(Index).Select(m => m.Groups[1].Value).ToList();
        Assert.NotEmpty(clips);
        foreach (string clip in clips)
        {
            Assert.Contains($"media/{clip}.mp4", HelpSite.Paths);
            Assert.Contains($"media/{clip}.webp", HelpSite.Paths);
        }
        foreach (Match img in Image().Matches(Index))
            Assert.Contains(img.Groups[1].Value, HelpSite.Paths);
    }

    [Fact]
    public void Links_within_the_help_go_to_articles()
    {
        var ids = ArticleIds();
        Assert.Contains("getting-started", ids);
        foreach (Match link in InternalLink().Matches(Index))
            Assert.True(ids.Contains(link.Groups[1].Value), $"index.html links to #{link.Groups[1].Value}, which isn't an article.");
    }

    [Fact]
    public void The_apps_open_articles_that_exist()
    {
        var ids = ArticleIds();
        var wanted = new List<(string From, string Id)>();
        // Links into the help from the phone remote, the server page, the browser UI and the wifi page.
        foreach (var file in new[] { new[] { "src", "OpenGoTo.Core", "Phone", "phone.html" }, ["src", "OpenGoTo.Server", "Pages", "server.html"],
                     ["src", "OpenGoTo.Server", "Pages", "desk.html"], ["docs", "help", "wifi.html"] })
            wanted.AddRange(HelpLink().Matches(Read(file)).Select(m => (file[^1], m.Groups[1].Value)));
        // The browser UI's ? button: the article for each page.
        string desk = Read("src", "OpenGoTo.Server", "Pages", "desk.js");
        string map = DeskHelpMap().Match(desk).Groups[1].Value;
        Assert.NotEmpty(map);
        wanted.AddRange(QuotedValue().Matches(map).Select(m => ("desk.js", m.Groups[1].Value)));
        wanted.Add(("desk.js", DeskHelpDefault().Match(desk).Groups[1].Value));
        // The desktop app's Help menu item.
        string window = Read("src", "OpenGoTo.App", "MainWindow.xaml.cs");
        string handler = window[window.IndexOf("void Help_Click", StringComparison.Ordinal)..];
        handler = handler[..handler.IndexOf("\n    }", StringComparison.Ordinal)];
        wanted.AddRange(QuotedArticle().Matches(handler).Select(m => ("MainWindow.xaml.cs", m.Groups[1].Value)));

        Assert.Contains(wanted, w => w.From == "MainWindow.xaml.cs");
        foreach (var (from, id) in wanted)
            Assert.True(ids.Contains(id), $"{from} opens the help at #{id}, which isn't an article.");
    }

    [GeneratedRegex(@"<article id=""([\w-]+)""")]
    private static partial Regex ArticleId();

    [GeneratedRegex(@"data-clip=""([\w-]+)""")]
    private static partial Regex Clip();

    [GeneratedRegex(@"<img [^>]*src=""([^""?#]+)")]
    private static partial Regex Image();

    [GeneratedRegex(@"href=""#([\w-]+)""")]
    private static partial Regex InternalLink();

    [GeneratedRegex(@"/help/[^""#]*#([\w-]+)""")]
    private static partial Regex HelpLink();

    [GeneratedRegex(@"const helpArticles = \{([^}]*)\}")]
    private static partial Regex DeskHelpMap();

    [GeneratedRegex(@"helpArticles\[openPage\] \|\| ""([\w-]+)""")]
    private static partial Regex DeskHelpDefault();

    [GeneratedRegex(@":\s*""([\w-]+)""")]
    private static partial Regex QuotedValue();

    /// <summary>The articles in the desktop app's handler: <c>? "tonight"</c> and the default <c>: "getting-started"</c>.</summary>
    [GeneratedRegex(@"(?<=[?:] )""([\w-]+)""")]
    private static partial Regex QuotedArticle();
}
