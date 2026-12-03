using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace OpenGoTo.Core.Phone;

/// <summary>
/// The desktop app's small web server for the phone remote: serves the phone page and the JSON API
/// (<see cref="PhoneApi"/>) for the one telescope this app drives.
/// </summary>
public sealed class PhoneServer : IAsyncDisposable
{
    private readonly PhoneApi _api;
    private readonly X509Certificate2? _certificate;
    private readonly X509Certificate2? _authority;
    private readonly int _httpsPort;
    private readonly int? _loopbackHttpPort;
    private WebApplication? _app;

    /// <param name="certificate">Server certificate; null serves only the loopback HTTP port (for tests).</param>
    /// <param name="authority">The certificate authority offered for download at /ca.cer, so a phone can trust it.</param>
    /// <param name="httpsPort">Port on all network interfaces (0 picks a free one).</param>
    /// <param name="loopbackHttpPort">Optional plain-HTTP port on this PC only, for opening the page on the PC itself.</param>
    public PhoneServer(IPhoneBridge bridge, string key, X509Certificate2? certificate, X509Certificate2? authority, int httpsPort, int? loopbackHttpPort)
    {
        _api = new PhoneApi(bridge, key);
        _certificate = certificate;
        _authority = authority;
        _httpsPort = httpsPort;
        _loopbackHttpPort = loopbackHttpPort;
    }

    /// <summary>How long a held move keeps going without hearing from the phone.</summary>
    public TimeSpan MoveTimeout { get => _api.MoveTimeout; init => _api.MoveTimeout = value; }

    /// <summary>Ports actually in use once started.</summary>
    public int HttpsPort { get; private set; }
    public int HttpPort { get; private set; }

    /// <summary>Makes a random pairing key (URL-safe).</summary>
    public static string NewKey() =>
        Convert.ToBase64String(RandomNumberGenerator.GetBytes(18)).Replace('+', '-').Replace('/', '_').TrimEnd('=');

    public async Task StartAsync()
    {
        var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions { Args = [], ContentRootPath = AppContext.BaseDirectory });
        builder.Logging.ClearProviders();
        builder.WebHost.UseKestrelHttpsConfiguration();
        builder.WebHost.ConfigureKestrel(k =>
        {
            k.AddServerHeader = false;
            if (_certificate is not null) k.ListenAnyIP(_httpsPort, l => l.UseHttps(_certificate));
            if (_loopbackHttpPort is { } http) k.Listen(IPAddress.Loopback, http);
        });
        var app = builder.Build();
        app.MapGet("/", () => Results.Content(PhonePage.Html, "text/html; charset=utf-8"));
        app.MapGet("/ca.cer", () => _authority is null
            ? Results.NotFound()
            : Results.File(_authority.Export(X509ContentType.Cert), "application/x-x509-ca-cert", "OpenGoTo.cer"));
        PhoneApi.Map(app, _ => _api);
        Help.HelpSite.Map(app); // so the phone's Help link works in the field, without internet
        await app.StartAsync();
        _app = app;

        foreach (var url in app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()?.Addresses ?? [])
        {
            var uri = new Uri(url.Replace("[::]", "localhost").Replace("0.0.0.0", "localhost"));
            if (uri.Scheme == "https") HttpsPort = uri.Port; else HttpPort = uri.Port;
        }
        _api.Start();
    }

    public async ValueTask DisposeAsync()
    {
        await _api.DisposeAsync();
        if (_app is not null)
        {
            using (var cts = new CancellationTokenSource(TimeSpan.FromSeconds(2))) await _app.StopAsync(cts.Token);
            await _app.DisposeAsync();
            _app = null;
        }
    }
}

/// <summary>The phone page, embedded in this assembly.</summary>
public static class PhonePage
{
    private static readonly Lazy<string> Page = new(() =>
    {
        var asm = typeof(PhonePage).Assembly;
        string name = asm.GetManifestResourceNames().Single(n => n.EndsWith("phone.html", StringComparison.Ordinal));
        using var reader = new StreamReader(asm.GetManifestResourceStream(name)!);
        return reader.ReadToEnd();
    });

    public static string Html => Page.Value;
}
