using System.Net;
using System.Security.Cryptography.X509Certificates;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using OpenGoTo.Core.Phone;

namespace OpenGoTo.Tests;

/// <summary>
/// A small web host for tests: the phone page at / and one telescope's <see cref="PhoneApi"/> under api/,
/// as the server maps them, on a free loopback port (HTTP, or HTTPS with <paramref name="certificate"/>).
/// </summary>
public sealed class PhoneApiHost(IPhoneBridge bridge, string key, X509Certificate2? certificate = null) : IAsyncDisposable
{
    private WebApplication? _app;

    public PhoneApi Api { get; } = new(bridge, key);

    /// <summary>The address the host listens on once started, ending in "/".</summary>
    public Uri BaseAddress { get; private set; } = null!;

    public async Task StartAsync()
    {
        var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions { Args = [], ContentRootPath = AppContext.BaseDirectory });
        builder.Logging.ClearProviders();
        if (certificate is not null) builder.WebHost.UseKestrelHttpsConfiguration();
        builder.WebHost.ConfigureKestrel(k => k.Listen(IPAddress.Loopback, 0, l =>
        {
            if (certificate is not null) l.UseHttps(certificate);
        }));
        var app = builder.Build();
        app.MapGet("/", () => Results.Content(PhonePage.Html, "text/html; charset=utf-8"));
        PhoneApi.Map(app, _ => Api);
        await app.StartAsync();
        _app = app;

        string url = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single();
        BaseAddress = new Uri(url.TrimEnd('/') + "/");
        Api.Start();
    }

    public async ValueTask DisposeAsync()
    {
        await Api.DisposeAsync();
        if (_app is not null)
        {
            using (var cts = new CancellationTokenSource(TimeSpan.FromSeconds(2))) await _app.StopAsync(cts.Token);
            await _app.DisposeAsync();
            _app = null;
        }
    }
}
