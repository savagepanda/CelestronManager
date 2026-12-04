using System.Diagnostics;
using System.Formats.Tar;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Extensions.Hosting.Systemd;
using Microsoft.Extensions.Hosting.WindowsServices;
using OpenGoTo.Core;

namespace OpenGoTo.Server;

/// <summary>A release's manifest.json: its version and each download's platform, size and SHA-256.</summary>
public sealed record UpdateManifest(string Product, string Version, IReadOnlyList<UpdateManifestFile> Files);

public sealed record UpdateManifestFile(string Name, string Rid, long Size, string Sha256);

/// <summary>What the server page shows about installing an update here.</summary>
/// <param name="CanInstall">Whether "Update now" can work on this install.</param>
/// <param name="Reason">Why not, when it can't.</param>
/// <param name="Busy">An update is being downloaded or installed.</param>
/// <param name="Message">How the last or current update is going.</param>
/// <param name="Installed">The version installed and waiting for a restart, if any.</param>
public sealed record UpdateInstallStatus(bool CanInstall, string? Reason, bool Busy, string? Message, string? Installed);

/// <summary>How an update went.</summary>
/// <param name="Restarting">The server restarts by itself in a moment; otherwise the user has to restart it.</param>
public sealed record UpdateInstallResult(bool Ok, string Message, bool Restarting = false);

/// <summary>How the server is run, which decides how it restarts after an update.</summary>
public enum UpdateRestart
{
    /// <summary>In a terminal or by hand: the user starts it again.</summary>
    Manual,
    /// <summary>The Windows service: PowerShell restarts it.</summary>
    WindowsService,
    /// <summary>The systemd service: exits with an error, and Restart=on-failure starts the new one.</summary>
    Systemd,
}

/// <summary>
/// Installs a newer release when the admin clicks "Update now" on the server page. It downloads the
/// release's manifest.json and manifest.sig, checks the signature against <see cref="UpdateKeys"/>,
/// downloads this platform's archive and checks its SHA-256 and size against the manifest, takes the
/// server binary out of it, and swaps it in. The old binary stays next to it (".old") so it can be put
/// back by hand. Then the server restarts if it runs as a service. Nothing is installed that doesn't
/// check out, and only a version newer than this one.
/// </summary>
public sealed class UpdateInstaller
{
    private const long MaxManifestBytes = 64 * 1024;
    private const long MaxArchiveBytes = 500L * 1024 * 1024;

    private readonly string _current;
    private readonly IReadOnlyList<string> _keys;
    private readonly string? _executable;
    private readonly string _staging;
    private readonly string? _rid;
    private readonly UpdateRestart _restart;
    private readonly ILogger _log;
    private readonly HttpMessageHandler? _handler;
    private readonly string _downloadBase;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly Lazy<string?> _cannot;
    private string? _message;
    private volatile string? _installed;

    /// <param name="currentVersion">This server's version.</param>
    /// <param name="keys">Public keys (PEM) the manifest may be signed with.</param>
    /// <param name="executable">The server binary to replace, or null if it isn't a release download.</param>
    /// <param name="staging">A folder for the download (in the data folder).</param>
    /// <param name="rid">This platform, as the downloads name it ("linux-arm64"), or null if there's none for it.</param>
    /// <param name="handler">For tests: answers instead of GitHub.</param>
    public UpdateInstaller(string currentVersion, IReadOnlyList<string> keys, string? executable, string staging, string? rid,
        UpdateRestart restart, ILogger log, HttpMessageHandler? handler = null, string? downloadBase = null)
    {
        _current = currentVersion;
        _keys = keys;
        _executable = executable;
        _staging = staging;
        _rid = rid;
        _restart = restart;
        _log = log;
        _handler = handler;
        _downloadBase = downloadBase ?? AppInfo.ProjectUrl + "/releases/download/";
        _cannot = new Lazy<string?>(WhyNot);
    }

    /// <summary>The installer for this running server.</summary>
    public static UpdateInstaller ForThisServer(string dataFolder, ILogger log)
    {
        // A release is one self-contained file, whose assembly has no path of its own. Built from source
        // (dotnet run, or bin/), it's a folder of DLLs, which this doesn't update.
        bool singleFile = string.IsNullOrEmpty(typeof(UpdateInstaller).Assembly.Location);
        var restart = WindowsServiceHelpers.IsWindowsService() ? UpdateRestart.WindowsService
            : SystemdHelpers.IsSystemdService() ? UpdateRestart.Systemd : UpdateRestart.Manual;
        return new UpdateInstaller(AppInfo.Version, UpdateKeys.Trusted, singleFile ? Environment.ProcessPath : null,
            Path.Combine(dataFolder, "update"), CurrentRid(), restart, log);
    }

    /// <summary>This platform as the release downloads name it, or null if no download is made for it.</summary>
    public static string? CurrentRid()
    {
        string? os = OperatingSystem.IsWindows() ? "win" : OperatingSystem.IsLinux() ? "linux" : OperatingSystem.IsMacOS() ? "osx" : null;
        string? arch = RuntimeInformation.ProcessArchitecture switch { Architecture.X64 => "x64", Architecture.Arm64 => "arm64", _ => null };
        return os is null || arch is null ? null : $"{os}-{arch}";
    }

    public UpdateInstallStatus Status => new(_cannot.Value is null, _cannot.Value, _gate.CurrentCount == 0, _message, _installed);

    public UpdateRestart Restart => _restart;

    /// <summary>Why an update can't be installed here, or null if it can.</summary>
    private string? WhyNot()
    {
        if (_current.EndsWith("-dev", StringComparison.Ordinal)) return "This is a development build: update it from the source.";
        if (_executable is null) return "This server isn't running from a release download, so it can't replace itself.";
        if (_rid is null) return "There is no download for this kind of computer.";
        string folder = Path.GetDirectoryName(_executable)!;
        try
        {
            string probe = Path.Combine(folder, $".opengoto-update-{Guid.NewGuid():N}");
            File.WriteAllBytes(probe, []);
            File.Delete(probe);
            return null;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
        {
            return _restart == UpdateRestart.Systemd
                ? $"The service can't write to {folder}. Run install.sh from the new download once; after that, updates install from here."
                : $"OpenGoTo can't replace its own file in {folder}. Install the new download as you installed this one.";
        }
    }

    /// <summary>A file in a release's downloads, the release named by its tag ("v0.2.0").</summary>
    private Uri Download(string tag, string file) => new(_downloadBase + Uri.EscapeDataString(tag) + "/" + Uri.EscapeDataString(file));

    /// <summary>Downloads, checks and swaps in <paramref name="release"/>. The caller restarts afterwards (<see cref="RestartSoon"/>).</summary>
    public async Task<UpdateInstallResult> InstallAsync(LatestRelease release, CancellationToken ct = default)
    {
        if (_cannot.Value is { } reason) return new(false, reason);
        if (!UpdateCheck.IsNewer(release.Version, _current)) return new(false, $"{release.Version} is not newer than this server ({_current}).");
        if (!await _gate.WaitAsync(0, ct)) return new(false, "An update is already being installed.");
        try
        {
            // Installing again before the restart would put the new version over the kept ".old" one.
            if (_installed is { } done) return new(false, $"OpenGoTo {done} is already installed. Restart the server to finish.");
            var result = await InstallCoreAsync(release, ct);
            if (result.Ok) _installed = release.Version;
            _message = result.Message;
            if (result.Ok) _log.LogInformation("{Message}", result.Message);
            else _log.LogWarning("Update to {Version} failed: {Message}", release.Version, result.Message);
            return result;
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or UnauthorizedAccessException or InvalidDataException or JsonException or TaskCanceledException)
        {
            _message = $"The update failed: {ex.Message}";
            _log.LogWarning("Update to {Version} failed: {Message}", release.Version, ex.Message);
            return new(false, _message);
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<UpdateInstallResult> InstallCoreAsync(LatestRelease release, CancellationToken ct)
    {
        using var http = _handler is null ? new HttpClient() : new HttpClient(_handler, disposeHandler: false);
        http.Timeout = TimeSpan.FromMinutes(15); // a 60 MB download over a slow field connection
        http.DefaultRequestHeaders.UserAgent.ParseAdd(AppInfo.UserAgent);

        _message = $"Downloading OpenGoTo {release.Version}…";
        byte[]? json = await GetSmallAsync(http, Download(release.Tag, "manifest.json"), ct);
        byte[]? sig = await GetSmallAsync(http, Download(release.Tag, "manifest.sig"), ct);
        if (json is null || sig is null)
            return new(false, $"OpenGoTo {release.Version} can't be installed from here (it has no signed manifest). Install it from the release page.");
        if (Verify(json, sig, _keys) is not { } manifest)
            return new(false, "The update's signature doesn't check out, so it wasn't installed.");
        if (manifest.Product != "opengoto-server" || manifest.Version != release.Version)
            return new(false, $"The signed manifest is for {manifest.Product} {manifest.Version}, not {release.Version}, so it wasn't installed.");
        if (manifest.Files.FirstOrDefault(f => f.Rid == _rid) is not { } file)
            return new(false, $"OpenGoTo {release.Version} has no download for {_rid}.");
        if (file.Size is <= 0 or > MaxArchiveBytes || !IsSafeName(file.Name))
            return new(false, "The update's manifest doesn't look right, so it wasn't installed.");

        Directory.CreateDirectory(_staging);
        string archive = Path.Combine(_staging, file.Name);
        try
        {
            string? hash = await DownloadAsync(http, Download(release.Tag, file.Name), archive, file.Size, ct);
            if (hash is null || !string.Equals(hash, file.Sha256, StringComparison.OrdinalIgnoreCase))
                return new(false, "The download doesn't match the signed manifest, so it wasn't installed.");

            _message = $"Installing OpenGoTo {release.Version}…";
            string target = _executable!;
            string fresh = target + ".new";
            if (!await ExtractAsync(archive, Path.GetFileName(target), fresh, ct))
                return new(false, $"The download has no {Path.GetFileName(target)} in it, so it wasn't installed.");
            Swap(target, fresh);
        }
        finally
        {
            File.Delete(archive);
        }

        return _restart == UpdateRestart.Manual
            ? new(true, $"OpenGoTo {release.Version} is installed. Close the server and start it again to finish.")
            : new(true, $"OpenGoTo {release.Version} is installed. The server is restarting…", Restarting: true);
    }

    /// <summary>The manifest, if <paramref name="signature"/> (DER, as openssl makes it) is one of the keys' signature of it.</summary>
    public static UpdateManifest? Verify(byte[] manifest, byte[] signature, IEnumerable<string> keys)
    {
        foreach (string pem in keys)
        {
            using var key = ECDsa.Create();
            key.ImportFromPem(pem);
            if (key.VerifyData(manifest, signature, HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence))
                return JsonSerializer.Deserialize<UpdateManifest>(manifest, JsonSerializerOptions.Web) is { Files: not null } m ? m : null;
        }
        return null;
    }

    private static bool IsSafeName(string name) =>
        name.Length is > 0 and < 100 && name.IndexOfAny(['/', '\\', ':']) < 0 && !name.StartsWith('.');

    /// <summary>A small file of the release, or null if the release doesn't have it.</summary>
    private static async Task<byte[]?> GetSmallAsync(HttpClient http, Uri url, CancellationToken ct)
    {
        using var r = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct);
        if (r.StatusCode == System.Net.HttpStatusCode.NotFound) return null;
        r.EnsureSuccessStatusCode();
        if (r.Content.Headers.ContentLength > MaxManifestBytes) throw new InvalidDataException("The manifest is too big.");
        var bytes = await r.Content.ReadAsByteArrayAsync(ct);
        return bytes.Length > MaxManifestBytes ? throw new InvalidDataException("The manifest is too big.") : bytes;
    }

    /// <summary>Downloads to <paramref name="path"/>; returns its SHA-256 (hex), or null if it isn't <paramref name="size"/> bytes.</summary>
    private static async Task<string?> DownloadAsync(HttpClient http, Uri url, string path, long size, CancellationToken ct)
    {
        using var r = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct);
        r.EnsureSuccessStatusCode();
        await using var source = await r.Content.ReadAsStreamAsync(ct);
        await using var file = File.Create(path);
        using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[81920];
        long total = 0;
        int n;
        while ((n = await source.ReadAsync(buffer, ct)) > 0)
        {
            total += n;
            if (total > size) return null;
            sha.AppendData(buffer, 0, n);
            await file.WriteAsync(buffer.AsMemory(0, n), ct);
        }
        return total == size ? Convert.ToHexStringLower(sha.GetHashAndReset()) : null;
    }

    /// <summary>Takes the file called <paramref name="name"/> at the top of the archive (.zip or .tar.gz) out to <paramref name="to"/>.</summary>
    public static async Task<bool> ExtractAsync(string archive, string name, string to, CancellationToken ct = default)
    {
        static string Top(string entry) => entry.StartsWith("./", StringComparison.Ordinal) ? entry[2..] : entry;
        File.Delete(to);
        if (archive.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
        {
            using var zip = ZipFile.OpenRead(archive);
            if (zip.Entries.FirstOrDefault(e => Top(e.FullName) == name) is not { } entry) return false;
            await using var input = entry.Open();
            await using var output = File.Create(to);
            await input.CopyToAsync(output, ct);
            return true;
        }
        await using (var gz = new GZipStream(File.OpenRead(archive), CompressionMode.Decompress))
        {
            using var tar = new TarReader(gz);
            while (await tar.GetNextEntryAsync(cancellationToken: ct) is { } entry)
            {
                if (entry.EntryType is not (TarEntryType.RegularFile or TarEntryType.V7RegularFile) || Top(entry.Name) != name || entry.DataStream is null)
                    continue;
                await using (var output = File.Create(to))
                    await entry.DataStream.CopyToAsync(output, ct);
                if (!OperatingSystem.IsWindows())
                    File.SetUnixFileMode(to, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute
                        | UnixFileMode.GroupRead | UnixFileMode.GroupExecute | UnixFileMode.OtherRead | UnixFileMode.OtherExecute);
                return true;
            }
        }
        return false;
    }

    /// <summary>
    /// Puts <paramref name="fresh"/> in place of <paramref name="target"/>, keeping the old one as ".old".
    /// A running program can't be overwritten on Windows, but it can be renamed, and so on Linux and macOS.
    /// </summary>
    public static void Swap(string target, string fresh)
    {
        string old = target + ".old";
        File.Delete(old);
        File.Move(target, old);
        try
        {
            File.Move(fresh, target);
        }
        catch
        {
            File.Move(old, target); // put it back
            throw;
        }
    }

    /// <summary>After an update, restarts the service in a moment (once the page has its answer).</summary>
    public void RestartSoon(IHostApplicationLifetime lifetime)
    {
        _ = Task.Run(async () =>
        {
            await Task.Delay(TimeSpan.FromSeconds(1));
            switch (_restart)
            {
                case UpdateRestart.WindowsService:
                    // The service can't start itself once stopped: a PowerShell outside it does both, and the
                    // stop disconnects the telescopes as any service stop does.
                    try
                    {
                        string powershell = Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe");
                        Process.Start(new ProcessStartInfo(powershell, "-NoProfile -NonInteractive -Command \"Restart-Service -Name OpenGoTo -Force\"")
                        {
                            UseShellExecute = false, CreateNoWindow = true,
                        });
                    }
                    catch (Exception ex)
                    {
                        _message = $"Installed, but the service couldn't restart itself ({ex.Message}). Restart the OpenGoTo service to finish.";
                        _log.LogWarning("{Message}", _message);
                    }
                    break;
                case UpdateRestart.Systemd:
                    // Any exit code but 0 is a failure, and Restart=on-failure (opengoto.service) starts it
                    // again, now the new version. 75 is "try again" (EX_TEMPFAIL).
                    Environment.ExitCode = 75;
                    lifetime.StopApplication();
                    break;
            }
        });
    }

    /// <summary>Removes what an update left half done (a download, an unpacked binary not swapped in).</summary>
    public void CleanUp()
    {
        try
        {
            if (Directory.Exists(_staging)) Directory.Delete(_staging, recursive: true);
            if (_executable is not null) File.Delete(_executable + ".new");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _log.LogDebug("Could not tidy up after an update: {Message}", ex.Message);
        }
    }
}
