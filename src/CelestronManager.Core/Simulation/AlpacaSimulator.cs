using System.Diagnostics;
using System.Globalization;
using System.Net;
using CelestronManager.Core.Astronomy;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace CelestronManager.Core.Simulation;

/// <summary>
/// An ASCOM Alpaca telescope (device 0) on localhost: by default a parked German equatorial mount
/// that works in J2000, the opposite of the Celestron connections, so the ASCOM path gets exercised.
/// </summary>
public sealed class AlpacaSimulator : IAsyncDisposable
{
    // ASCOM error numbers.
    private const int NotImplemented = 0x400, InvalidValue = 0x401, InvalidWhileParked = 0x408, InvalidOperation = 0x40B, NotConnected = 0x407;

    private readonly object _lock = new();
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private readonly double[] _axisRates = new double[2];
    private WebApplication? _app;
    private double _lastAdvance;
    private EquatorialCoordinates _position = new(5.5, 20);
    private EquatorialCoordinates? _gotoFrom, _gotoTarget;
    private double _gotoStart;
    private int _serverTransaction;

    public int Port { get; private set; }
    public double GotoSeconds { get; set; } = 2;

    /// <summary>ASCOM AlignmentMode: 0 alt-az, 1 polar, 2 German polar.</summary>
    public int AlignmentMode { get; set; } = 2;

    /// <summary>ASCOM EquatorialCoordinateType: 1 topocentric (of date), 2 J2000.</summary>
    public int EquatorialSystem { get; set; } = 2;

    public double SiteLatitude { get; set; } = 40;
    public double SiteLongitude { get; set; } = -75;
    public bool Connected { get; private set; }
    public bool Tracking { get; private set; }
    public bool AtPark { get; set; } = true;

    /// <summary>Read when connecting, like a real driver's capabilities.</summary>
    public bool CanUnpark { get; set; } = true;

    /// <summary>When set, GoTos fail with this message.</summary>
    public string? RefuseSlews { get; set; }

    /// <summary>Highest MoveAxis rate, °/s.</summary>
    public double MaxAxisRate { get; set; } = 3;

    public EquatorialCoordinates? LastSync { get; private set; }
    public IReadOnlyList<double> AxisRates => _axisRates;

    /// <summary>Where the mount points, in the driver's coordinates (J2000 by default).</summary>
    public EquatorialCoordinates Position
    {
        get { lock (_lock) { Advance(); return _position; } }
        set { lock (_lock) { Advance(); _position = value; } }
    }

    public async Task StartAsync()
    {
        var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions { Args = [], ContentRootPath = AppContext.BaseDirectory });
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(k => k.Listen(IPAddress.Loopback, 0));
        var app = builder.Build();
        app.MapMethods("/api/v1/telescope/0/{member}", ["GET", "PUT"], HandleAsync);
        app.MapGet("/management/apiversions", () => Results.Json(new Dictionary<string, object?> { ["Value"] = new[] { 1 }, ["ErrorNumber"] = 0, ["ErrorMessage"] = "" }));
        await app.StartAsync().ConfigureAwait(false);
        var address = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First();
        Port = new Uri(address).Port;
        _app = app;
    }

    private async Task<IResult> HandleAsync(HttpContext context, string member)
    {
        var args = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (k, v) in context.Request.Query) args[k] = v.ToString();
        if (HttpMethods.IsPut(context.Request.Method) && context.Request.HasFormContentType)
            foreach (var (k, v) in await context.Request.ReadFormAsync().ConfigureAwait(false)) args[k] = v.ToString();

        uint.TryParse(args.GetValueOrDefault("ClientTransactionID"), out uint clientTx);
        object? value;
        int error = 0;
        string message = "";
        lock (_lock)
        {
            Advance();
            try
            {
                value = HttpMethods.IsPut(context.Request.Method) ? Put(member.ToLowerInvariant(), args) : Get(member.ToLowerInvariant(), args);
            }
            catch (AlpacaError e)
            {
                value = null;
                error = e.Number;
                message = e.Message;
            }
        }
        var body = new Dictionary<string, object?>();
        if (value is not NoValue) body["Value"] = value;
        body["ClientTransactionID"] = clientTx;
        body["ServerTransactionID"] = (uint)Interlocked.Increment(ref _serverTransaction);
        body["ErrorNumber"] = error;
        body["ErrorMessage"] = message;
        return Results.Json(body);
    }

    private object? Get(string member, Dictionary<string, string> args)
    {
        switch (member)
        {
            case "connected": return Connected;
            case "connecting": return false;
            case "name": return "Alpaca simulator";
            case "description": return "Celestron Manager's simulated Alpaca telescope";
            case "driverinfo": return "Celestron Manager Alpaca simulator";
            case "driverversion": return "1.0";
            case "interfaceversion": return 3;
            case "supportedactions": return Array.Empty<string>();
        }
        if (!Connected) throw new AlpacaError(NotConnected, "Not connected");
        return member switch
        {
            "alignmentmode" => AlignmentMode,
            "equatorialsystem" => EquatorialSystem,
            "rightascension" => _position.RaHours,
            "declination" => _position.DecDeg,
            "slewing" => _gotoTarget is not null,
            "tracking" => Tracking,
            "atpark" => AtPark,
            "athome" => false,
            "sitelatitude" => SiteLatitude,
            "sitelongitude" => SiteLongitude,
            "siteelevation" => 0.0,
            "canslew" or "canslewasync" or "cansync" or "cansettracking" or "canpark" => true,
            "canunpark" => CanUnpark,
            "canslewaltaz" or "canslewaltazasync" or "cansyncaltaz" or "canfindhome" or "cansetpark" or "canpulseguide"
                or "cansetpierside" or "cansetguiderates" or "cansetrightascensionrate" or "cansetdeclinationrate" => false,
            "canmoveaxis" => Axis(args) <= 1,
            "axisrates" => Axis(args) <= 1 ? new[] { new Dictionary<string, double> { ["Minimum"] = 0, ["Maximum"] = MaxAxisRate } } : Array.Empty<object>(),
            "utcdate" => DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ss.fffffffZ", CultureInfo.InvariantCulture),
            "siderealtime" => Transforms.LocalSiderealDeg(DateTime.UtcNow, SiteLongitude) / 15,
            "trackingrate" => 0,
            _ => throw new AlpacaError(NotImplemented, $"{member} is not implemented"),
        };
    }

    private object? Put(string member, Dictionary<string, string> args)
    {
        if (member == "connected") { Connected = Bool(args, "Connected"); return NoValue.Instance; }
        if (member is "connect") { Connected = true; return NoValue.Instance; }
        if (member is "disconnect") { Connected = false; return NoValue.Instance; }
        if (!Connected) throw new AlpacaError(NotConnected, "Not connected");
        switch (member)
        {
            case "slewtocoordinatesasync" or "slewtocoordinates":
            {
                if (AtPark) throw new AlpacaError(InvalidWhileParked, "The telescope is parked");
                if (!Tracking) throw new AlpacaError(InvalidOperation, "Tracking must be on for RA/Dec slews");
                if (RefuseSlews is { } reason) throw new AlpacaError(InvalidOperation, reason);
                double ra = Number(args, "RightAscension"), dec = Number(args, "Declination");
                if (ra is < 0 or >= 24 || dec is < -90 or > 90) throw new AlpacaError(InvalidValue, "Coordinates out of range");
                _gotoFrom = _position;
                _gotoTarget = new EquatorialCoordinates(ra, dec);
                _gotoStart = _clock.Elapsed.TotalSeconds;
                return NoValue.Instance;
            }
            case "synctocoordinates":
            {
                if (AtPark) throw new AlpacaError(InvalidWhileParked, "The telescope is parked");
                if (!Tracking) throw new AlpacaError(InvalidOperation, "Tracking must be on to sync");
                LastSync = _position = new EquatorialCoordinates(Number(args, "RightAscension"), Number(args, "Declination"));
                return NoValue.Instance;
            }
            case "moveaxis":
            {
                int axis = Axis(args);
                double rate = Number(args, "Rate");
                if (axis > 1) throw new AlpacaError(InvalidValue, "Only axes 0 and 1 move");
                if (Math.Abs(rate) > MaxAxisRate) throw new AlpacaError(InvalidValue, $"Rate {rate} is outside 0-{MaxAxisRate}");
                if (AtPark && rate != 0) throw new AlpacaError(InvalidWhileParked, "The telescope is parked");
                _axisRates[axis] = rate;
                return NoValue.Instance;
            }
            case "abortslew":
                if (AtPark) throw new AlpacaError(InvalidWhileParked, "The telescope is parked");
                _gotoTarget = null;
                _axisRates[0] = _axisRates[1] = 0;
                return NoValue.Instance;
            case "tracking":
                if (AtPark && Bool(args, "Tracking")) throw new AlpacaError(InvalidWhileParked, "The telescope is parked");
                Tracking = Bool(args, "Tracking");
                return NoValue.Instance;
            case "unpark":
                if (!CanUnpark) throw new AlpacaError(NotImplemented, "Unpark is not implemented");
                AtPark = false;
                return NoValue.Instance;
            case "park": AtPark = true; Tracking = false; _gotoTarget = null; return NoValue.Instance;
            default: throw new AlpacaError(NotImplemented, $"{member} is not implemented");
        }
    }

    private void Advance()
    {
        double now = _clock.Elapsed.TotalSeconds, dt = now - _lastAdvance;
        _lastAdvance = now;
        if (_gotoTarget is { } target && _gotoFrom is { } from)
        {
            double f = GotoSeconds <= 0 ? 1 : Math.Min(1, (now - _gotoStart) / GotoSeconds);
            double dRa = AstroMath.Normalize180((target.RaHours - from.RaHours) * 15) / 15;
            _position = new EquatorialCoordinates(AstroMath.Normalize24(from.RaHours + dRa * f), from.DecDeg + (target.DecDeg - from.DecDeg) * f);
            if (f >= 1) _gotoTarget = null;
            return;
        }
        double ra = _position.RaHours + _axisRates[0] * dt / 15;
        if (!Tracking) ra += dt * 1.00273791 / 3600; // standing still, the mount's RA follows the sidereal time
        double dec = Math.Clamp(_position.DecDeg + _axisRates[1] * dt, -90, 90);
        _position = new EquatorialCoordinates(AstroMath.Normalize24(ra), dec);
    }

    private static int Axis(Dictionary<string, string> args) =>
        int.TryParse(args.GetValueOrDefault("Axis"), out int a) && a >= 0 ? a : throw new AlpacaError(InvalidValue, "Bad Axis");

    private static double Number(Dictionary<string, string> args, string key) =>
        double.TryParse(args.GetValueOrDefault(key), NumberStyles.Float, CultureInfo.InvariantCulture, out double v)
            ? v : throw new AlpacaError(InvalidValue, $"Bad {key}");

    private static bool Bool(Dictionary<string, string> args, string key) =>
        bool.TryParse(args.GetValueOrDefault(key), out bool v) ? v : throw new AlpacaError(InvalidValue, $"Bad {key}");

    public async ValueTask DisposeAsync()
    {
        if (_app is null) return;
        using (var cts = new CancellationTokenSource(TimeSpan.FromSeconds(2)))
        {
            try { await _app.StopAsync(cts.Token).ConfigureAwait(false); } catch (Exception) { }
        }
        await _app.DisposeAsync().ConfigureAwait(false);
        _app = null;
    }

    private sealed class AlpacaError(int number, string message) : Exception(message)
    {
        public int Number { get; } = number;
    }

    private sealed class NoValue
    {
        public static readonly NoValue Instance = new();
    }
}
