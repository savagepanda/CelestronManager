using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using OpenGoTo.Core.Phone;
using OpenGoTo.Core.Session;
using OpenGoTo.Server;

namespace OpenGoTo.Tests;

/// <summary>
/// The server's telescope routes (<see cref="RigRoutes"/>: pages, browser UI API and phone API) for
/// tests, on a free loopback port, with one telescope "main" on the simulated Evolution. Its data folder
/// is new and thrown away afterwards, and nothing is downloaded (weather, satellites, aircraft and map
/// tiles are off).
/// </summary>
public sealed class ServerHost : IAsyncDisposable
{
    public const string RigId = "main";
    public const string Key = "server-test-key";

    private readonly string _folder = Path.Combine(Path.GetTempPath(), "opengoto-server-tests", Guid.NewGuid().ToString("N"));
    private WebApplication? _app;

    /// <summary>The address the host listens on once started, ending in "/".</summary>
    public Uri BaseAddress { get; private set; } = null!;

    public RigRegistry Rigs { get; private set; } = null!;

    public Rig Rig => Rigs.Find(RigId)!;

    /// <summary>A client with the telescope's key, addressed at <c>/r/main/</c>.</summary>
    public HttpClient Client(bool withKey = true)
    {
        var http = new HttpClient { BaseAddress = new Uri(BaseAddress, $"r/{RigId}/") };
        if (withKey) http.DefaultRequestHeaders.Add("X-Key", Key);
        return http;
    }

    public async Task StartAsync()
    {
        // The telescope's settings, written first so the registry opens it rather than copying the desktop app's.
        new AppSettings
        {
            FolderPath = Path.Combine(_folder, "rigs", RigId), PhoneKey = Key, Connection = ConnectionKind.SimulatorAux,
            LocationConfirmed = true, LatitudeDeg = 45, LongitudeDeg = -75,
            WeatherEnabled = false, SatellitesEnabled = false, AircraftEnabled = false, MapTilesEnabled = false,
        }.Save();

        var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions { Args = [], ContentRootPath = AppContext.BaseDirectory });
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(k => k.Listen(IPAddress.Loopback, 0));
        builder.Services.AddSingleton(new ServerContext(_folder, new ServerConfig { AdminKey = "admin" }, PhoneCertificates.CreateAuthority(), []));
        builder.Services.AddSingleton<TileStore>();
        builder.Services.AddSingleton<RigRegistry>();
        builder.Services.AddHostedService(sp => sp.GetRequiredService<RigRegistry>());
        var app = builder.Build();
        Rigs = app.Services.GetRequiredService<RigRegistry>();
        RigRoutes.Map(app, Rigs, app.Services.GetRequiredService<TileStore>());
        await app.StartAsync();
        _app = app;

        string url = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single();
        BaseAddress = new Uri(url.TrimEnd('/') + "/");
    }

    public async ValueTask DisposeAsync()
    {
        if (_app is not null)
        {
            using (var cts = new CancellationTokenSource(TimeSpan.FromSeconds(15))) await _app.StopAsync(cts.Token);
            await _app.DisposeAsync();
            _app = null;
        }
        try { Directory.Delete(_folder, recursive: true); }
        catch (IOException) { /* a file still held open: the temp folder gets cleaned up eventually */ }
        catch (UnauthorizedAccessException) { }
    }
}
