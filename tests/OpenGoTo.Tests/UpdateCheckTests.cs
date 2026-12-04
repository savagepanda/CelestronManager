using System.Net;
using Microsoft.Extensions.Logging.Abstractions;
using OpenGoTo.Core;
using OpenGoTo.Server;

namespace OpenGoTo.Tests;

/// <summary>The server's daily look for a newer release (<see cref="UpdateCheck"/>), with GitHub's answer made up.</summary>
public sealed class UpdateCheckTests
{
    [Theory]
    [InlineData("0.2.0", "0.1.0", true)]
    [InlineData("0.1.1", "0.1.0", true)]
    [InlineData("1.0", "0.9.9", true)]
    [InlineData("0.10.0", "0.9.0", true)] // by number, not as text
    [InlineData("v0.2.0", "0.1.0", true)]
    [InlineData("0.2.0", "0.2.0-dev", true)] // a release beats a build of the same number with a suffix
    [InlineData("0.1.0", "0.1.0", false)]
    [InlineData("0.1.0", "0.2.0", false)]
    [InlineData("0.2.0-beta", "0.2.0", false)]
    [InlineData("nightly", "0.1.0", false)]
    [InlineData("0.2.0", "", false)]
    public void ComparesVersions(string latest, string current, bool newer) =>
        Assert.Equal(newer, UpdateCheck.IsNewer(latest, current));

    [Fact]
    public void ReadsGitHubsAnswer()
    {
        var r = UpdateCheck.ParseRelease(Release("v0.3.0", AppInfo.ProjectUrl + "/releases/tag/v0.3.0"));
        Assert.Equal(new LatestRelease("0.3.0", AppInfo.ProjectUrl + "/releases/tag/v0.3.0", "v0.3.0"), r);
    }

    [Fact]
    public void LinksOnlyToThisProjectsReleases()
    {
        var r = UpdateCheck.ParseRelease(Release("v0.3.0", "https://example.com/opengoto.exe"));
        Assert.Equal(AppInfo.ProjectUrl + "/releases/latest", r?.Url);
    }

    [Theory]
    [InlineData("""{"tag_name":"v0.3.0","prerelease":true}""")]
    [InlineData("""{"tag_name":"v0.3.0","draft":true}""")]
    [InlineData("""{"tag_name":"latest-build"}""")]
    [InlineData("""{"message":"Not Found"}""")]
    [InlineData("[]")]
    public void IgnoresAnswersWithoutARelease(string json) => Assert.Null(UpdateCheck.ParseRelease(json));

    [Fact]
    public async Task ReportsANewerRelease()
    {
        var github = new FakeGitHub(Release("v0.2.0", AppInfo.ProjectUrl + "/releases/tag/v0.2.0"));
        var check = new UpdateCheck(true, "0.1.0", NullLogger.Instance, github);
        await check.CheckAsync();
        Assert.Equal("0.2.0", check.Available?.Version);
        Assert.Equal(UpdateCheck.LatestReleaseApi, github.Asked?.ToString());
        Assert.Contains("OpenGoTo", github.UserAgent);
    }

    [Fact]
    public async Task SaysNothingWhenUpToDate()
    {
        var check = new UpdateCheck(true, "0.2.0", NullLogger.Instance, new FakeGitHub(Release("v0.2.0", "")));
        await check.CheckAsync();
        Assert.Null(check.Available);
    }

    [Fact]
    public async Task KeepsWhatItKnewWhenOffline()
    {
        var github = new FakeGitHub(Release("v0.2.0", ""));
        var check = new UpdateCheck(true, "0.1.0", NullLogger.Instance, github);
        await check.CheckAsync();
        github.Offline = true;
        await check.CheckAsync(); // no exception
        Assert.Equal("0.2.0", check.Available?.Version);
    }

    [Theory]
    [InlineData(false, "0.1.0")] // "CheckForUpdates": false
    [InlineData(true, "0.0.0-dev")] // built from source
    public void DoesNotLookWhenOff(bool setting, string version) =>
        Assert.False(new UpdateCheck(setting, version, NullLogger.Instance).Enabled);

    [Fact]
    public void ABuildFromSourceIsADevelopmentBuild()
    {
        Assert.Equal("0.0.0-dev", AppInfo.Version);
        Assert.True(AppInfo.IsDevelopmentBuild);
    }

    private static string Release(string tag, string url) => $$"""{"tag_name":"{{tag}}","html_url":"{{url}}","draft":false,"prerelease":false}""";

    private sealed class FakeGitHub(string answer) : HttpMessageHandler
    {
        public bool Offline { get; set; }
        public Uri? Asked { get; private set; }
        public string UserAgent { get; private set; } = "";

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            if (Offline) throw new HttpRequestException("No route to host");
            Asked = request.RequestUri;
            UserAgent = request.Headers.UserAgent.ToString();
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(answer) });
        }
    }
}
