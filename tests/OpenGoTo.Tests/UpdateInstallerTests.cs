using System.Formats.Tar;
using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using OpenGoTo.Server;

namespace OpenGoTo.Tests;

/// <summary>
/// "Update now" (<see cref="UpdateInstaller"/>): a release made up here, signed with a key made up here,
/// served by a fake GitHub, installed over a fake server binary in a folder thrown away afterwards.
/// </summary>
public sealed class UpdateInstallerTests : IDisposable
{
    private const string Base = "https://example.test/releases/download/";
    private static readonly LatestRelease Release = new("0.2.0", "https://example.test/releases/tag/v0.2.0", "v0.2.0");

    private readonly string _folder = Path.Combine(Path.GetTempPath(), "opengoto-update-tests", Guid.NewGuid().ToString("N"));
    private readonly ECDsa _key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    private readonly FakeGitHub _github = new();

    public UpdateInstallerTests() => Directory.CreateDirectory(Path.Combine(_folder, "app"));

    public void Dispose()
    {
        _key.Dispose();
        try { Directory.Delete(_folder, recursive: true); } catch (IOException) { }
    }

    private string Exe => Path.Combine(_folder, "app", "opengoto-server.exe");

    private UpdateInstaller Installer(string current = "0.1.0", string? rid = "win-x64", IReadOnlyList<string>? keys = null) =>
        new(current, keys ?? [_key.ExportSubjectPublicKeyInfoPem()], Exe, Path.Combine(_folder, "data", "update"), rid,
            UpdateRestart.Manual, NullLogger.Instance, _github, Base);

    /// <summary>Puts a release on the fake GitHub: a zip with the new binary, and its manifest signed with <paramref name="signer"/>.</summary>
    private byte[] Publish(string version = "0.2.0", string content = "new server", ECDsa? signer = null, Action<Dictionary<string, object>>? change = null)
    {
        byte[] zip = Zip("opengoto-server.exe", content);
        var file = new Dictionary<string, object>
        {
            ["name"] = "opengoto-server-win-x64.zip", ["rid"] = "win-x64", ["size"] = zip.Length,
            ["sha256"] = Convert.ToHexStringLower(SHA256.HashData(zip)),
        };
        change?.Invoke(file);
        byte[] manifest = JsonSerializer.SerializeToUtf8Bytes(new { product = "opengoto-server", version, files = new[] { file } });
        _github.Files["v0.2.0/manifest.json"] = manifest;
        _github.Files["v0.2.0/manifest.sig"] = (signer ?? _key).SignData(manifest, HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence);
        _github.Files["v0.2.0/opengoto-server-win-x64.zip"] = zip;
        return zip;
    }

    private static byte[] Zip(string name, string content)
    {
        using var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            using (var w = new StreamWriter(zip.CreateEntry(name).Open()))
                w.Write(content);
            zip.CreateEntry("install-service.ps1").Open().Dispose();
        }
        return ms.ToArray();
    }

    [Fact]
    public async Task InstallsASignedRelease()
    {
        File.WriteAllText(Exe, "old server");
        Publish();

        var result = await Installer().InstallAsync(Release);

        Assert.True(result.Ok, result.Message);
        Assert.False(result.Restarting); // run by hand: the user restarts it
        Assert.Equal("new server", File.ReadAllText(Exe));
        Assert.Equal("old server", File.ReadAllText(Exe + ".old")); // kept, to go back by hand
        Assert.False(File.Exists(Exe + ".new"));
        Assert.Empty(Directory.GetFiles(Path.Combine(_folder, "data", "update"))); // the download is gone
    }

    [Fact]
    public async Task InstallsOnlyOnceBeforeTheRestart()
    {
        // A second click (say after reloading the page) would put the new version over the kept old one.
        File.WriteAllText(Exe, "old server");
        Publish();
        var installer = Installer();
        Assert.True((await installer.InstallAsync(Release)).Ok);
        Assert.Equal("0.2.0", installer.Status.Installed);

        var again = await installer.InstallAsync(Release);
        Assert.False(again.Ok);
        Assert.Contains("already installed", again.Message);
        Assert.Equal("old server", File.ReadAllText(Exe + ".old"));
    }

    [Fact]
    public async Task TrustsTheSpareKeyToo()
    {
        File.WriteAllText(Exe, "old server");
        using var spare = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        Publish(signer: spare);
        var installer = Installer(keys: [_key.ExportSubjectPublicKeyInfoPem(), spare.ExportSubjectPublicKeyInfoPem()]);
        Assert.True((await installer.InstallAsync(Release)).Ok);
    }

    [Fact]
    public async Task RefusesAnotherKeysSignature()
    {
        File.WriteAllText(Exe, "old server");
        using var other = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        Publish(signer: other);
        await AssertRefused("signature");
    }

    [Fact]
    public async Task RefusesAChangedManifest()
    {
        File.WriteAllText(Exe, "old server");
        Publish();
        var json = _github.Files["v0.2.0/manifest.json"];
        _github.Files["v0.2.0/manifest.json"] = Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(json).Replace("0.2.0", "0.2.1"));
        await AssertRefused("signature");
    }

    [Fact]
    public async Task RefusesADownloadThatDoesNotMatch()
    {
        File.WriteAllText(Exe, "old server");
        Publish();
        _github.Files["v0.2.0/opengoto-server-win-x64.zip"] = Zip("opengoto-server.exe", "something else");
        await AssertRefused("doesn't match");
    }

    [Fact]
    public async Task RefusesAnOldSignedManifestUnderANewTag()
    {
        // A genuine manifest for 0.1.5, put up as 0.2.0: going back to an older version needs a hand install.
        File.WriteAllText(Exe, "old server");
        Publish(version: "0.1.5");
        await AssertRefused("not 0.2.0");
    }

    [Fact]
    public async Task RefusesFileNamesWithAPath()
    {
        File.WriteAllText(Exe, "old server");
        Publish(change: f => f["name"] = "../../evil.zip");
        await AssertRefused("doesn't look right");
    }

    [Fact]
    public async Task SaysWhenAReleaseHasNoManifest()
    {
        File.WriteAllText(Exe, "old server");
        var result = await Installer().InstallAsync(Release);
        Assert.False(result.Ok);
        Assert.Contains("no signed manifest", result.Message);
        Assert.Equal("old server", File.ReadAllText(Exe));
    }

    [Fact]
    public async Task SaysWhenThereIsNoDownloadForThisComputer()
    {
        File.WriteAllText(Exe, "old server");
        Publish();
        var result = await Installer(rid: "linux-arm64").InstallAsync(Release);
        Assert.False(result.Ok);
        Assert.Contains("no download for linux-arm64", result.Message);
    }

    [Fact]
    public async Task OnlyGoesForward()
    {
        File.WriteAllText(Exe, "old server");
        Publish();
        Assert.False((await Installer(current: "0.2.0").InstallAsync(Release)).Ok);
        Assert.Equal("old server", File.ReadAllText(Exe));
    }

    [Theory]
    [InlineData("0.0.0-dev", true, "development build")]
    [InlineData("0.1.0", false, "release download")]
    public void SaysWhyItCannotInstall(string version, bool hasExe, string reason)
    {
        var installer = new UpdateInstaller(version, [], hasExe ? Exe : null, _folder, "win-x64", UpdateRestart.Manual, NullLogger.Instance);
        Assert.False(installer.Status.CanInstall);
        Assert.Contains(reason, installer.Status.Reason);
    }

    [Fact]
    public void CanInstallIntoAWritableFolder() => Assert.True(Installer().Status.CanInstall);

    [Fact]
    public async Task TakesTheBinaryOutOfATarball()
    {
        // As release.yml packs Linux and macOS: tar -czf x.tar.gz -C folder .
        string archive = Path.Combine(_folder, "opengoto-server-linux-arm64.tar.gz");
        await using (var gz = new GZipStream(File.Create(archive), CompressionLevel.Fastest))
        await using (var tar = new TarWriter(gz))
        {
            await tar.WriteEntryAsync(new PaxTarEntry(TarEntryType.Directory, "./"));
            foreach (var (name, text) in new[] { ("./install.sh", "#!/bin/sh"), ("./opengoto-server", "linux server") })
                await tar.WriteEntryAsync(new PaxTarEntry(TarEntryType.RegularFile, name) { DataStream = new MemoryStream(Encoding.UTF8.GetBytes(text)) });
        }
        string to = Path.Combine(_folder, "opengoto-server.new");
        Assert.True(await UpdateInstaller.ExtractAsync(archive, "opengoto-server", to));
        Assert.Equal("linux server", File.ReadAllText(to));
        Assert.False(await UpdateInstaller.ExtractAsync(archive, "missing", to));
    }

    private async Task AssertRefused(string why)
    {
        var result = await Installer().InstallAsync(Release);
        Assert.False(result.Ok);
        Assert.Contains(why, result.Message);
        Assert.Equal("old server", File.ReadAllText(Exe)); // untouched
        Assert.False(File.Exists(Exe + ".new"));
    }

    private sealed class FakeGitHub : HttpMessageHandler
    {
        public Dictionary<string, byte[]> Files { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            string path = request.RequestUri!.AbsoluteUri.StartsWith(Base, StringComparison.Ordinal) ? Uri.UnescapeDataString(request.RequestUri.AbsoluteUri[Base.Length..]) : "";
            return Task.FromResult(Files.TryGetValue(path, out var bytes)
                ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(bytes) }
                : new HttpResponseMessage(HttpStatusCode.NotFound));
        }
    }
}
