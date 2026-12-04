using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using OpenGoTo.Core.Phone;
using OpenGoTo.Server;
using QRCoder;

// OpenGoTo's headless service: every telescope ("rig") it drives gets a page at /r/<id>/ for
// browsers and phones. The server page at / (with the admin key) adds and removes telescopes.
//
//   opengoto-server [--data <folder>] [--open-browser]
//
// Settings, skylines and certificates live in the data folder (see DataFolder); ports and the admin
// key are in server.json there. --open-browser opens the server page on this computer once it is up.

bool openBrowser = args.Contains("--open-browser");
args = args.Where(a => a != "--open-browser").ToArray(); // not a configuration key
string dataFolder = DataFolder.Resolve(args);
Directory.CreateDirectory(dataFolder);
var config = ServerConfig.LoadOrCreate(dataFolder);
var addresses = PhoneCertificates.LocalAddresses();
var authority = PhoneCertificates.LoadOrCreateAuthority(dataFolder);
var certificate = PhoneCertificates.LoadOrCreateServerCertificate(dataFolder, authority, addresses);
var server = new ServerContext(dataFolder, config, authority, addresses);

var builder = WebApplication.CreateBuilder(new WebApplicationOptions { Args = args, ContentRootPath = AppContext.BaseDirectory });
builder.Host.UseWindowsService(o => o.ServiceName = "OpenGoTo");
builder.Host.UseSystemd();
builder.Logging.AddFilter("Microsoft.AspNetCore", LogLevel.Warning);
builder.WebHost.ConfigureKestrel(k =>
{
    k.AddServerHeader = false;
    k.ListenAnyIP(config.HttpsPort, l => l.UseHttps(certificate));
    if (config.HttpOnAllInterfaces) k.ListenAnyIP(config.HttpPort);
    else k.Listen(IPAddress.Loopback, config.HttpPort);
});
builder.Services.AddSingleton(server);
builder.Services.AddSingleton<TileStore>();
builder.Services.AddResponseCompression(o =>
{
    o.EnableForHttps = true; // nothing secret is compressed alongside attacker-controlled text here
    o.MimeTypes = ["application/json", "text/html", "application/javascript", "text/css", "image/svg+xml"];
});
builder.Services.AddSingleton<RigRegistry>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<RigRegistry>());
builder.Services.AddSingleton(sp => new UpdateCheck(config.CheckForUpdates, OpenGoTo.Core.AppInfo.Version, sp.GetRequiredService<ILogger<UpdateCheck>>()));
builder.Services.AddHostedService(sp => sp.GetRequiredService<UpdateCheck>());
builder.Services.AddSingleton(sp => UpdateInstaller.ForThisServer(dataFolder, sp.GetRequiredService<ILogger<UpdateInstaller>>()));

var app = builder.Build();
app.UseResponseCompression();
var rigs = app.Services.GetRequiredService<RigRegistry>();
var updates = app.Services.GetRequiredService<UpdateCheck>();
var installer = app.Services.GetRequiredService<UpdateInstaller>();
installer.CleanUp(); // anything a failed update left

app.Use(async (ctx, next) =>
{
    ctx.Response.Headers["X-Content-Type-Options"] = "nosniff";
    ctx.Response.Headers["Referrer-Policy"] = "no-referrer"; // the keys are in the page addresses
    await next(ctx);
});
app.MapGet("/", () => Results.Content(EmbeddedPage.Get("server.html"), "text/html; charset=utf-8"));
OpenGoTo.Core.Help.HelpSite.Map(app); // the user help, including /help/wifi

app.MapGet("/ca.cer", () => Results.File(authority.Export(X509ContentType.Cert), "application/x-x509-ca-cert", "OpenGoTo.cer"));

// --- the server page: add and remove telescopes (admin key) ------------------------------------

var admin = app.MapGroup("/admin/api");
admin.AddEndpointFilter(async (ctx, next) =>
{
    ctx.HttpContext.Response.Headers.CacheControl = "no-store";
    string? given = ctx.HttpContext.Request.Headers["X-Key"].FirstOrDefault();
    if (given is null || !CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(given), Encoding.UTF8.GetBytes(config.AdminKey)))
        return Results.Json(new PhoneResult(false, "Open this page from the link the server printed when it started."), statusCode: StatusCodes.Status401Unauthorized);
    return await next(ctx);
});
admin.MapGet("/rigs", async (HttpRequest request) =>
{
    var list = new List<object>();
    foreach (var rig in rigs.All)
        list.Add(new { info = await rig.DescribeAsync(), links = server.LinksFor(rig, request) });
    var about = new { version = OpenGoTo.Core.AppInfo.Version, update = updates.Available, install = installer.Status };
    return Results.Ok(new { rigs = list, addresses = server.Addresses.Select(a => a.ToString()), server = about });
});
admin.MapPost("/rigs", async (NameRequest req, HttpContext c) =>
{
    try
    {
        var rig = await rigs.CreateAsync(req.Name ?? "");
        return Results.Ok(new { info = await rig.DescribeAsync(), links = server.LinksFor(rig, c.Request) });
    }
    catch (ArgumentException ex)
    {
        return Results.BadRequest(new PhoneResult(false, ex.Message));
    }
});
admin.MapDelete("/rigs/{id}", async (string id) =>
    await rigs.RemoveAsync(id) ? Results.Ok(new PhoneResult(true, "Removed.")) : Results.NotFound(new PhoneResult(false, "No such telescope.")));
// "Update now" on the server page: install the newer release, then restart (see UpdateInstaller).
admin.MapPost("/update", async (HttpContext c, IHostApplicationLifetime lifetime) =>
{
    if (updates.Available is not { } release) return Results.BadRequest(new PhoneResult(false, "There is no newer version to install."));
    // Not the request's token: closing the page mustn't stop an update half way.
    var result = await installer.InstallAsync(release, lifetime.ApplicationStopping);
    if (!result.Ok) return Results.BadRequest(new PhoneResult(false, result.Message));
    if (result.Restarting) c.Response.OnCompleted(() => { installer.RestartSoon(lifetime); return Task.CompletedTask; });
    return Results.Ok(result);
});
admin.MapPost("/qr", (TextRequest req) => Results.Ok(new { svg = QrSvg(req.Text ?? "") }));

// --- one telescope: its pages and API (the telescope's key) -------------------------------------

var rigGroup = RigRoutes.Map(app, rigs, app.Services.GetRequiredService<TileStore>());
rigGroup.MapGet("/api/links", (string rig, HttpContext c) =>
{
    if (rigs.Find(rig) is not { } r) return Results.NotFound();
    if (!r.Api.HasKey(c.Request)) return Results.Unauthorized();
    c.Response.Headers.CacheControl = "no-store";
    var links = server.LinksFor(r, c.Request);
    return Results.Ok(new { name = r.Name, links, qr = links.Phone.Select(QrSvg).ToList() });
});

app.Lifetime.ApplicationStarted.Register(() =>
{
    var log = app.Services.GetRequiredService<ILogger<ServerContext>>();
    log.LogInformation("OpenGoTo server {Version}. Data folder: {Folder}", OpenGoTo.Core.AppInfo.Version, dataFolder);
    log.LogInformation("Server page on this computer: http://localhost:{Port}/#admin={Key}", config.HttpPort, config.AdminKey);
    foreach (var a in addresses)
        log.LogInformation("Server page on the network:   https://{Address}:{Port}/#admin={Key}", ServerContext.HostText(a), config.HttpsPort, config.AdminKey);
    if (openBrowser)
    {
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo($"http://localhost:{config.HttpPort}/#admin={config.AdminKey}") { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            log.LogWarning("Could not open a browser: {Message}", ex.Message);
        }
    }
});

app.Run();

static string QrSvg(string text)
{
    using var generator = new QRCodeGenerator();
    using var data = generator.CreateQrCode(text, QRCodeGenerator.ECCLevel.M);
    return new SvgQRCode(data).GetGraphic(6);
}

internal sealed record NameRequest(string? Name);
internal sealed record TextRequest(string? Text);
