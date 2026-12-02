using System.Collections.Concurrent;
using System.Net.Http;
using System.Net.Sockets;
using ASCOM.Alpaca.Clients;
using ASCOM.Alpaca.Discovery;
using ASCOM.Common;
using ASCOM.Common.Alpaca;
using ASCOM.Common.DeviceInterfaces;
using CelestronManager.Core.Astronomy;

namespace CelestronManager.Core.Mount;

/// <summary>A telescope driver installed with the ASCOM Platform, e.g. "ASCOM.Celestron.Telescope".</summary>
public sealed record AscomDriverInfo(string ProgId, string Name);

/// <summary>An ASCOM Alpaca telescope found on the network.</summary>
public sealed record AlpacaTelescopeInfo(string Name, string Host, int Port, int DeviceNumber)
{
    public override string ToString() => $"{Name} ({Host}:{Port}, device {DeviceNumber})";
}

/// <summary>
/// Any mount with an ASCOM driver: one installed on this PC (COM), or an Alpaca device on the network.
/// The mount (or its driver) keeps the pointing model, so this app only sends GoTo, Sync, moves and tracking,
/// like it does with a Celestron hand controller.
/// </summary>
public sealed class AscomMount : IMount
{
    public const int DefaultAlpacaPort = 11111;

    /// <summary>Arrow-pad speeds 1-9 in degrees per second: 2x, 4x, 8x, 16x, 32x sidereal, then 0.3-4 °/s, like a Celestron hand controller.</summary>
    internal static readonly double[] SpeedDegPerSec = [0, 0.0084, 0.0167, 0.0334, 0.0668, 0.134, 0.3, 1, 2, 4];

    private readonly Func<ITelescopeV3> _create;
    private readonly string _where;
    private readonly bool _isCom;
    private readonly Func<ObserverLocation> _site;
    private readonly Func<DateTime> _clock;
    private readonly int[] _axisRates = new int[2];
    private readonly bool[] _canMove = new bool[2];
    private readonly (double Min, double Max)[][] _rates = [[], []];
    private DriverThread? _thread;
    private ITelescopeV3? _t;
    private Task<MountStatus>? _statusCall;
    private EquatorialCoordinateType _system = EquatorialCoordinateType.Topocentric;
    private AlignmentMode _mode = AlignmentMode.AltAz;
    private string _name = "ASCOM telescope";
    private bool _canSlew, _canSlewAsync, _canSync, _canSetTracking, _canUnpark;

    private AscomMount(Func<ITelescopeV3> create, string where, bool isCom, Func<ObserverLocation> site, Func<DateTime>? clock)
    {
        _create = create;
        _where = where;
        _isCom = isCom;
        _site = site;
        _clock = clock ?? (() => DateTime.UtcNow);
    }

    /// <summary>A driver installed on this PC, by its ProgID.</summary>
    public static AscomMount ForDriver(string progId, Func<ObserverLocation> site, Func<DateTime>? clock = null)
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("ASCOM drivers need Windows.");
#pragma warning disable CA1416 // checked above; the analyser doesn't follow the check into the lambda
        return new AscomMount(() => new ASCOM.Com.DriverAccess.Telescope(progId), $"ASCOM driver {progId}", isCom: true, site, clock);
#pragma warning restore CA1416
    }

    /// <summary>An Alpaca telescope at host:port.</summary>
    public static AscomMount ForAlpaca(string host, int port, int deviceNumber, Func<ObserverLocation> site, Func<DateTime>? clock = null) =>
        new(() => new AlpacaTelescope(ServiceType.Http, host, port, deviceNumber,
                establishConnectionTimeout: 5, standardDeviceResponseTimeout: 10, longDeviceResponseTimeout: 100,
                userAgentProductName: "CelestronManager"),
            $"Alpaca {host}:{port} device {deviceNumber}", isCom: false, site, clock);

    /// <summary>Telescope drivers installed with the ASCOM Platform; empty if it isn't installed.</summary>
    public static IReadOnlyList<AscomDriverInfo> InstalledDrivers()
    {
        if (!OperatingSystem.IsWindows()) return [];
        try
        {
            return ASCOM.Com.Profile.GetDrivers(DeviceTypes.Telescope)
                .Select(r => new AscomDriverInfo(r.ProgID, string.IsNullOrWhiteSpace(r.Name) ? r.ProgID : r.Name))
                .OrderBy(d => d.Name, StringComparer.CurrentCultureIgnoreCase)
                .ToList();
        }
        catch (Exception)
        {
            return [];
        }
    }

    /// <summary>Shows a driver's own settings window (serial port, mount model etc.). Returns when it is closed.</summary>
    public static Task ShowSetupDialogAsync(string progId)
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("ASCOM drivers need Windows.");
        var thread = new DriverThread("ASCOM setup", sta: true);
#pragma warning disable CA1416 // checked above
        return thread.RunAsync(() =>
        {
            using var t = new ASCOM.Com.DriverAccess.Telescope(progId);
            t.SetupDialog();
            return true;
        }).ContinueWith(task => { thread.Dispose(); task.GetAwaiter().GetResult(); }, TaskScheduler.Default);
#pragma warning restore CA1416
    }

    /// <summary>Looks for Alpaca telescopes on the local network (about 2 seconds).</summary>
    public static async Task<IReadOnlyList<AlpacaTelescopeInfo>> DiscoverAlpacaAsync(CancellationToken ct)
    {
        var devices = await AlpacaDiscovery.GetAscomDevicesAsync(DeviceTypes.Telescope, numberOfPolls: 2, pollInterval: 200,
            discoveryDuration: 2, cancellationToken: ct).ConfigureAwait(false);
        return devices
            .Select(d => new AlpacaTelescopeInfo(d.AscomDeviceName, d.HostName is { Length: > 0 } h ? h : d.IpAddress, d.IpPort, d.AlpacaDeviceNumber))
            .Distinct()
            .ToList();
    }

    public string Description => $"{_name} via {_where}";
    public bool IsConnected { get; private set; }
    public bool IsEquatorial => _mode != AlignmentMode.AltAz;
    public event EventHandler<Exception>? ConnectionLost { add { } remove { } }

    /// <summary>Things worth telling the user, e.g. that the mount was unparked. Raised on a background thread.</summary>
    public event EventHandler<string>? Log;

    public async Task ConnectAsync(CancellationToken ct)
    {
        _thread = new DriverThread("ASCOM telescope", sta: _isCom);
        var siteDiff = await RunAsync(() =>
        {
            _t = _create();
            _t.Connected = true;
            var t = _t;
            _name = Try(() => t.Name, "") is { Length: > 0 } n ? n.Trim() : _name;
            _system = Try(() => t.EquatorialSystem, EquatorialCoordinateType.Topocentric);
            _mode = Try(() => t.AlignmentMode, AlignmentMode.AltAz);
            _canSlew = Try(() => t.CanSlew, false);
            _canSlewAsync = Try(() => t.CanSlewAsync, false);
            _canSync = Try(() => t.CanSync, false);
            _canSetTracking = Try(() => t.CanSetTracking, false);
            _canUnpark = Try(() => t.CanUnpark, false);
            foreach (var axis in new[] { MountAxis.Azimuth, MountAxis.Altitude })
            {
                var a = ToAscom(axis);
                _canMove[(int)axis] = Try(() => t.CanMoveAxis(a), false);
                _rates[(int)axis] = _canMove[(int)axis] ? Try(() => ReadRates(t.AxisRates(a)), []) : [];
            }
            var site = _site();
            double dLat = Try(() => t.SiteLatitude - site.LatitudeDeg, 0);
            double dLon = Try(() => AstroMath.Normalize180(t.SiteLongitude - site.LongitudeDeg), 0);
            return Math.Max(Math.Abs(dLat), Math.Abs(dLon));
        }, ct).ConfigureAwait(false);
        IsConnected = true;

        string mode = _mode switch { AlignmentMode.GermanPolar => "German equatorial", AlignmentMode.Polar => "equatorial (fork)", _ => "alt-az" };
        Log?.Invoke(this, $"{_name}: {mode} mount, coordinates {(_system == EquatorialCoordinateType.J2000 ? "J2000" : "of date")}.");
        if (_system is EquatorialCoordinateType.J2050 or EquatorialCoordinateType.B1950)
            Log?.Invoke(this, $"The driver uses {_system} coordinates, which this app doesn't convert; positions may be off by a few arcminutes.");
        if (siteDiff > 0.05)
            Log?.Invoke(this, "The driver's site location differs from this app's (Settings). The mount uses its own; set the same location in both.");
        if (!_canMove[0] && !_canMove[1])
            Log?.Invoke(this, "This driver can't move the axes directly, so the arrow pad won't work.");
    }

    public async Task<MountStatus> GetStatusAsync(CancellationToken ct)
    {
        // A driver call that hangs shouldn't pile up one more status request every second behind it.
        if (_statusCall is { IsCompleted: false } pending) return await pending.WaitAsync(ct).ConfigureAwait(false);
        var call = RunAsync(() =>
        {
            var t = Telescope;
            var raw = new EquatorialCoordinates(t.RightAscension, t.Declination);
            bool slewing = t.Slewing;
            bool tracking = Try(() => t.Tracking, false);
            bool parked = Try(() => t.AtPark, false);
            var utc = _clock();
            var position = FromDriver(raw, utc);
            var hz = Transforms.ToHorizontal(position, _site(), utc);
            bool moving = slewing || _axisRates[0] != 0 || _axisRates[1] != 0;
            return new MountStatus(position, hz, moving, tracking, IsAligned: true,
                parked ? $"{_name}: parked" : $"Pointing model kept by {_name}");
        }, CancellationToken.None);
        _statusCall = call;
        return await call.WaitAsync(ct).ConfigureAwait(false);
    }

    public Task GotoAsync(EquatorialCoordinates target, CancellationToken ct) => RunAsync(() =>
    {
        var t = Telescope;
        if (!_canSlewAsync && !_canSlew) throw new InvalidOperationException($"{_name}'s driver can't GoTo coordinates.");
        EnsureUnparked(t);
        EnsureTracking(t); // ASCOM drivers refuse RA/Dec slews while tracking is off
        var c = ToDriver(target, _clock());
        if (_canSlewAsync) t.SlewToCoordinatesAsync(c.RaHours, c.DecDeg);
        else t.SlewToCoordinates(c.RaHours, c.DecDeg); // blocks until it arrives
        return true;
    }, ct);

    public Task SyncAsync(EquatorialCoordinates actual, CancellationToken ct) => RunAsync(() =>
    {
        var t = Telescope;
        if (!_canSync)
            throw new InvalidOperationException($"{_name}'s driver can't sync, so it can't be aligned from this app. Align with the mount's own software.");
        EnsureUnparked(t);
        EnsureTracking(t);
        var c = ToDriver(actual, _clock());
        t.SyncToCoordinates(c.RaHours, c.DecDeg);
        return true;
    }, ct);

    public Task MoveAxisAsync(MountAxis axis, int rate, CancellationToken ct) => RunAsync(() =>
    {
        var t = Telescope;
        rate = Math.Clamp(rate, -9, 9);
        int i = (int)axis;
        if (!_canMove[i]) throw new InvalidOperationException($"{_name}'s driver can't move its axes directly, so the arrow pad doesn't work with it.");
        if (rate != 0) EnsureUnparked(t);
        double degPerSec = rate == 0 ? 0 : Math.Sign(rate) * PickRate(_rates[i], SpeedDegPerSec[Math.Abs(rate)]);
        t.MoveAxis(ToAscom(axis), degPerSec);
        _axisRates[i] = rate;
        return true;
    }, ct);

    public Task AbortAsync(CancellationToken ct) => RunAsync(() =>
    {
        var t = Telescope;
        Exception? error = null;
        try { t.AbortSlew(); } catch (Exception ex) { error = ex; }
        foreach (var axis in new[] { MountAxis.Azimuth, MountAxis.Altitude })
        {
            if (!_canMove[(int)axis]) continue;
            try { t.MoveAxis(ToAscom(axis), 0); _axisRates[(int)axis] = 0; } catch (Exception ex) { error ??= ex; }
        }
        if (error is not null && Try(() => t.Slewing, false)) throw error;
        return true;
    }, ct);

    public Task SetTrackingAsync(bool enabled, CancellationToken ct) => RunAsync(() =>
    {
        var t = Telescope;
        if (!_canSetTracking) throw new InvalidOperationException($"{_name}'s driver doesn't let other programs switch tracking.");
        if (enabled) EnsureUnparked(t);
        t.Tracking = enabled;
        return true;
    }, ct);

    public void ClearAlignment() { /* the mount or its driver keeps the alignment */ }

    public async ValueTask DisposeAsync()
    {
        IsConnected = false;
        var thread = _thread;
        _thread = null;
        if (thread is null) return;
        try
        {
            await thread.RunAsync(() =>
            {
                if (_t is null) return true;
                try { _t.Connected = false; } catch (Exception) { }
                try { _t.Dispose(); } catch (Exception) { }
                _t = null;
                return true;
            }).WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);
        }
        catch (Exception)
        {
            // A hung driver: leave its (background) thread behind.
        }
        thread.Dispose();
    }

    // --- helpers ---------------------------------------------------------------------------

    private ITelescopeV3 Telescope => _t ?? throw new IOException("The telescope is not connected.");

    private static TelescopeAxis ToAscom(MountAxis axis) => axis == MountAxis.Azimuth ? TelescopeAxis.Primary : TelescopeAxis.Secondary;

    private EquatorialCoordinates FromDriver(EquatorialCoordinates c, DateTime utc) =>
        _system == EquatorialCoordinateType.J2000 ? Transforms.PrecessFromJ2000(c, utc) : c;

    private EquatorialCoordinates ToDriver(EquatorialCoordinates c, DateTime utc)
    {
        var d = _system == EquatorialCoordinateType.J2000 ? Transforms.PrecessToJ2000(c, utc) : c;
        return new EquatorialCoordinates(AstroMath.Normalize24(d.RaHours), Math.Clamp(d.DecDeg, -90, 90));
    }

    private void EnsureUnparked(ITelescopeV3 t)
    {
        if (!Try(() => t.AtPark, false)) return;
        if (!_canUnpark) throw new InvalidOperationException($"{_name} is parked. Unpark it with the mount's own software first.");
        t.Unpark();
        Log?.Invoke(this, $"Unparked {_name}.");
    }

    private void EnsureTracking(ITelescopeV3 t)
    {
        if (_canSetTracking && !Try(() => t.Tracking, true)) t.Tracking = true;
    }

    private static (double Min, double Max)[] ReadRates(IAxisRates rates)
    {
        var list = new List<(double, double)>();
        foreach (var o in (System.Collections.IEnumerable)rates)
            if (o is IRate r) list.Add((Math.Min(r.Minimum, r.Maximum), Math.Max(r.Minimum, r.Maximum)));
        return [.. list];
    }

    /// <summary>The allowed rate closest to <paramref name="wanted"/> (°/s, positive); the wanted rate if the driver lists none.</summary>
    public static double PickRate(IReadOnlyList<(double Min, double Max)> ranges, double wanted)
    {
        if (ranges.Count == 0) return wanted;
        double best = double.NaN, bestErr = double.MaxValue;
        foreach (var (min, max) in ranges)
        {
            double candidate = Math.Clamp(wanted, min, max);
            if (candidate <= 0) continue;
            double err = Math.Abs(Math.Log(candidate / wanted));
            if (err < bestErr) { best = candidate; bestErr = err; }
        }
        return double.IsNaN(best) ? wanted : best;
    }

    private static T Try<T>(Func<T> get, T fallback)
    {
        try { return get(); }
        catch (Exception) { return fallback; }
    }

    private Task<T> RunAsync<T>(Func<T> call, CancellationToken ct)
    {
        var thread = _thread ?? throw new IOException("The telescope is not connected.");
        ct.ThrowIfCancellationRequested();
        return Translate(thread.RunAsync(call)).WaitAsync(ct);
    }

    /// <summary>Turns driver exceptions into the ones the app handles: IOException for lost contact, InvalidOperationException for refusals.</summary>
    private async Task<T> Translate<T>(Task<T> task)
    {
        try
        {
            return await task.ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not (InvalidOperationException or IOException or TimeoutException or OperationCanceledException))
        {
            if (ex is HttpRequestException or SocketException or ASCOM.NotConnectedException or System.Runtime.InteropServices.COMException)
                throw new IOException(ex.Message, ex);
            throw new InvalidOperationException($"{_name}: {ex.Message}", ex);
        }
        catch (TaskCanceledException ex)
        {
            throw new TimeoutException($"{_name} didn't answer in time.", ex); // HTTP timeouts in the Alpaca client
        }
    }

    /// <summary>
    /// Runs every call into a driver on one thread, in order. COM drivers must be called from the
    /// single-threaded apartment that created them; .NET's blocking waits on an STA thread pump COM messages.
    /// </summary>
    private sealed class DriverThread : IDisposable
    {
        private readonly BlockingCollection<Action> _queue = [];

        public DriverThread(string name, bool sta)
        {
            var thread = new Thread(() => { foreach (var work in _queue.GetConsumingEnumerable()) work(); })
            {
                IsBackground = true,
                Name = name,
            };
            if (sta && OperatingSystem.IsWindows()) thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
        }

        public Task<T> RunAsync<T>(Func<T> call)
        {
            var tcs = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
            try
            {
                _queue.Add(() =>
                {
                    try { tcs.SetResult(call()); }
                    catch (Exception ex) { tcs.SetException(ex); }
                });
            }
            catch (InvalidOperationException)
            {
                tcs.SetException(new IOException("The telescope is not connected."));
            }
            return tcs.Task;
        }

        public void Dispose() => _queue.CompleteAdding();
    }
}
