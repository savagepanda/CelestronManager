using System.Collections.Concurrent;
using CelestronManager.Core.Astronomy;
using CelestronManager.Core.Tracking;

namespace CelestronManager.Core.Mount;

/// <summary>
/// Drives the Evolution's motor controllers directly over the AUX bus: through the built-in
/// WiFi (TCP, 1.2.3.4:2000 in direct-connect mode) or a serial AUX/PC port (19200 baud).
/// <para>
/// On the AUX bus the motors only know their own shaft angles, so this class keeps its own
/// pointing model (<see cref="AlignmentModel"/>) built from Sync points, and does alt-az
/// tracking itself by continuously updating the motor guide rates.
/// </para>
/// </summary>
public sealed class AuxMount : IMount
{
    public const string DefaultWifiHost = "1.2.3.4";
    public const int DefaultWifiPort = 2000;
    public const int DefaultSerialBaudRate = 19200;

    private const double DegPerStep = 360.0 / AuxPacket.StepsPerRevolution;
    private static readonly TimeSpan ReplyTimeout = TimeSpan.FromMilliseconds(1500);
    private const double TrackingLeadSeconds = 2.0;
    /// <summary>Fastest guide rate sent: the 24-bit rate (1/1024″/s) tops out at 4.55°/s.</summary>
    private const double MaxGuideRateDegPerSec = 4.4;
    private const double MaxTrackRateArcsecPerSec = MaxGuideRateDegPerSec * 3600;

    private readonly ITransport _transport;
    private readonly Func<ObserverLocation> _site;
    private readonly Func<DateTime> _clock;
    private readonly SemaphoreSlim _requestLock = new(1, 1);
    private readonly AuxPacketParser _parser = new();
    private readonly ConcurrentDictionary<(byte Device, byte Command), TaskCompletionSource<AuxPacket>> _pending = new();
    private readonly CancellationTokenSource _lifetime = new();
    private readonly int[] _axisRates = new int[2];
    private readonly int[] _lastGuideRate = [int.MinValue, int.MinValue];
    private ByteInbox? _inbox;
    private Task? _trackingLoop;
    private CancellationTokenSource? _gotoCts;
    private Task _gotoTask = Task.CompletedTask;
    private volatile bool _trackingEnabled = true;
    // Boxed so that reads/writes from the tracking thread are atomic.
    private volatile TrackTarget? _track;
    private string _versions = "";
    private TargetFollower? _follower;
    private volatile bool _following;

    public AuxMount(ITransport transport, Func<ObserverLocation> site, Func<DateTime>? clock = null)
    {
        _transport = transport;
        _site = site;
        _clock = clock ?? (() => DateTime.UtcNow);
    }

    public AlignmentModel Alignment { get; } = new();

    /// <summary>Lowest altitude a GoTo may aim at.</summary>
    public double MinGotoAltitudeDeg { get; set; } = 0;

    /// <summary>Highest altitude a GoTo may aim at.</summary>
    public double MaxGotoAltitudeDeg { get; set; } = 90;

    /// <summary>Raised (from a background thread) with progress and errors of background GoTo/tracking work.</summary>
    public event EventHandler<string>? Log;

    public string Description => $"Evolution motors (AUX) via {_transport.Description} {_versions}".TrimEnd();
    public bool IsConnected { get; private set; }
    public bool IsGotoInProgress => !_gotoTask.IsCompleted;
    public event EventHandler<Exception>? ConnectionLost;

    public async Task ConnectAsync(CancellationToken ct)
    {
        await _transport.OpenAsync(ct).ConfigureAwait(false);
        _inbox = new ByteInbox(_transport);
        _inbox.BytesReceived += OnBytes;
        _inbox.Closed += ex => { IsConnected = false; ConnectionLost?.Invoke(this, ex); };
        _inbox.Start();

        try
        {
            var azm = await RequestAsync(AuxDevice.AzmMotor, AuxCommand.GetVersion, [], ct).ConfigureAwait(false);
            var alt = await RequestAsync(AuxDevice.AltMotor, AuxCommand.GetVersion, [], ct).ConfigureAwait(false);
            _versions = $"(AZM v{FormatVersion(azm.Data)}, ALT v{FormatVersion(alt.Data)})";
        }
        catch (TimeoutException)
        {
            throw new IOException("Connected, but the motor controllers did not answer. Make sure the mount is switched on " +
                                  "and nothing else (e.g. the SkyPortal app) is connected to it.");
        }

        IsConnected = true;
        _trackingLoop = Task.Run(() => TrackingLoopAsync(_lifetime.Token));
    }

    private static string FormatVersion(byte[] d) => d.Length >= 2 ? $"{d[0]}.{d[1]:00}" : "?";

    public async Task<MountStatus> GetStatusAsync(CancellationToken ct)
    {
        var (motorAz, motorAlt) = await GetMotorAnglesAsync(ct).ConfigureAwait(false);
        var utc = _clock();
        var apparent = Alignment.MotorToSky(motorAz, motorAlt);
        var hz = RemoveRefraction(apparent);
        var eq = Transforms.ToEquatorial(hz, _site(), utc);
        bool slewing = IsGotoInProgress || _axisRates[0] != 0 || _axisRates[1] != 0;
        bool tracking = _trackingEnabled && _track is not null && !slewing;
        return new MountStatus(eq, hz, slewing, tracking, Alignment.IsAligned, Alignment.Describe());
    }

    public async Task GotoAsync(EquatorialCoordinates target, CancellationToken ct)
    {
        if (!Alignment.IsAligned)
            throw new InvalidOperationException("Sync on at least one star before using GoTo in WiFi/AUX mode " +
                                                "(slew to a bright star with the arrow buttons, centre it, select it and press Align on selected).");
        var hz = Transforms.ToHorizontal(target, _site(), _clock());
        if (GotoAltitudeLimits.Problem(hz.AltDeg, MinGotoAltitudeDeg, MaxGotoAltitudeDeg) is { } problem)
            throw new InvalidOperationException($"Target is {problem} (altitude {hz.AltDeg:0.0}°).");

        await StopFollowingAsync().ConfigureAwait(false);
        await StopGotoAsync().ConfigureAwait(false);
        await StopMotionAsync(ct).ConfigureAwait(false);
        _track = null;
        _gotoCts = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        var token = _gotoCts.Token;
        _gotoTask = Task.Run(() => RunGotoAsync(target, token), CancellationToken.None);
    }

    private async Task RunGotoAsync(EquatorialCoordinates target, CancellationToken ct)
    {
        try
        {
            // Fast slew to where the target will be, then a slow approach to where it is now.
            foreach (bool fast in new[] { true, false })
            {
                var (azSteps, altSteps) = TargetSteps(target);
                byte cmd = fast ? AuxCommand.GotoFast : AuxCommand.GotoSlow;
                await RequestAsync(AuxDevice.AzmMotor, cmd, AuxPacket.Int24(azSteps), ct).ConfigureAwait(false);
                await RequestAsync(AuxDevice.AltMotor, cmd, AuxPacket.Int24(altSteps), ct).ConfigureAwait(false);
                await WaitForSlewDoneAsync(TimeSpan.FromMinutes(fast ? 4 : 1), ct).ConfigureAwait(false);
            }
            _lastGuideRate[0] = _lastGuideRate[1] = int.MinValue;
            _track = new TrackTarget(target);
            Log?.Invoke(this, "GoTo complete.");
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            Log?.Invoke(this, $"GoTo failed: {ex.Message}");
            try { await StopMotionAsync(CancellationToken.None).ConfigureAwait(false); } catch (Exception) { }
        }
    }

    private (int az, int alt) TargetSteps(EquatorialCoordinates target)
    {
        var hz = Transforms.ToHorizontal(target, _site(), _clock());
        var (motorAz, motorAlt) = Alignment.SkyToMotor(AddRefraction(hz));
        return (DegreesToSteps(motorAz), DegreesToSteps(motorAlt));
    }

    private async Task WaitForSlewDoneAsync(TimeSpan timeout, CancellationToken ct)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (true)
        {
            await Task.Delay(400, ct).ConfigureAwait(false);
            var az = await RequestAsync(AuxDevice.AzmMotor, AuxCommand.SlewDone, [], ct).ConfigureAwait(false);
            var alt = await RequestAsync(AuxDevice.AltMotor, AuxCommand.SlewDone, [], ct).ConfigureAwait(false);
            if (IsDone(az) && IsDone(alt)) return;
            if (DateTime.UtcNow > deadline) throw new TimeoutException("The slew did not finish in time.");
        }

        static bool IsDone(AuxPacket p) => p.Data.Length > 0 && p.Data[0] != 0;
    }

    public async Task SyncAsync(EquatorialCoordinates actual, CancellationToken ct)
    {
        await StopFollowingAsync().ConfigureAwait(false);
        var (motorAz, motorAlt) = await GetMotorAnglesAsync(ct).ConfigureAwait(false);
        var hz = Transforms.ToHorizontal(actual, _site(), _clock());
        var apparent = AddRefraction(hz);
        Alignment.AddPoint(new AlignmentModel.Point(motorAz, motorAlt, apparent.AzDeg, apparent.AltDeg, ""));
        _lastGuideRate[0] = _lastGuideRate[1] = int.MinValue;
        _track = new TrackTarget(actual);
        Log?.Invoke(this, $"Synced. {Alignment.Describe()}");
    }

    public async Task MoveAxisAsync(MountAxis axis, int rate, CancellationToken ct)
    {
        rate = Math.Clamp(rate, -9, 9);
        byte device = axis == MountAxis.Azimuth ? AuxDevice.AzmMotor : AuxDevice.AltMotor;
        if (rate != 0) await StopFollowingAsync().ConfigureAwait(false);
        if (rate != 0)
        {
            await StopGotoAsync().ConfigureAwait(false);
            _axisRates[(int)axis] = rate;
            await SetGuideRateAsync(device, 0, ct).ConfigureAwait(false);
        }
        byte cmd = rate >= 0 ? AuxCommand.MovePos : AuxCommand.MoveNeg;
        await RequestAsync(device, cmd, [(byte)Math.Abs(rate)], ct).ConfigureAwait(false);
        _axisRates[(int)axis] = rate;

        if (_axisRates[0] == 0 && _axisRates[1] == 0)
            await TrackCurrentPositionAsync(ct).ConfigureAwait(false);
        else
            _track = null;
    }

    public async Task AbortAsync(CancellationToken ct)
    {
        await StopFollowingAsync().ConfigureAwait(false);
        await StopGotoAsync().ConfigureAwait(false);
        await StopMotionAsync(ct).ConfigureAwait(false);
        await TrackCurrentPositionAsync(ct).ConfigureAwait(false);
    }

    public async Task SetTrackingAsync(bool enabled, CancellationToken ct)
    {
        await StopFollowingAsync().ConfigureAwait(false);
        _trackingEnabled = enabled;
        if (!enabled)
        {
            await SetGuideRateAsync(AuxDevice.AzmMotor, 0, ct).ConfigureAwait(false);
            await SetGuideRateAsync(AuxDevice.AltMotor, 0, ct).ConfigureAwait(false);
        }
        else if (_track is null && Alignment.IsAligned)
        {
            await TrackCurrentPositionAsync(ct).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Sets the alignment's manual correction (arcminutes, see <see cref="AlignmentModel"/>) and moves
    /// the telescope by the change, so the object it is on stays put in the model while the eyepiece
    /// view shifts. While tracking, the tracking loop re-points by itself within a couple of seconds;
    /// otherwise a slow GoTo goes back to where it was pointing, with the new correction.
    /// </summary>
    public async Task SetPointingCorrectionAsync(double altArcmin, double azArcmin, CancellationToken ct)
    {
        if (!Alignment.IsAligned)
            throw new InvalidOperationException("Align on a star before fine-tuning the pointing.");
        Alignment.AltCorrectionArcmin = altArcmin;
        Alignment.AzCorrectionArcmin = azArcmin;
        _lastGuideRate[0] = _lastGuideRate[1] = int.MinValue; // send fresh tracking rates
        if (_track is not { } target || IsGotoInProgress || _axisRates[0] != 0 || _axisRates[1] != 0) return;
        if (_trackingEnabled) return;
        var (azSteps, altSteps) = TargetSteps(target.Coordinates);
        await RequestAsync(AuxDevice.AzmMotor, AuxCommand.GotoSlow, AuxPacket.Int24(azSteps), ct).ConfigureAwait(false);
        await RequestAsync(AuxDevice.AltMotor, AuxCommand.GotoSlow, AuxPacket.Int24(altSteps), ct).ConfigureAwait(false);
    }

    public void ClearAlignment()
    {
        _ = StopFollowingAsync();
        Alignment.Clear();
        _track = null;
    }

    // --- following satellites and aircraft -------------------------------------------------------

    public string? FollowUnsupportedReason => null;

    public TargetFollower? Follower => _follower;

    public async Task StartFollowingAsync(IMovingTarget target, FollowLimits limits)
    {
        if (!Alignment.IsAligned)
            throw new InvalidOperationException("Align on a star before following anything (the telescope needs to know where it points).");
        await StopFollowingAsync().ConfigureAwait(false);
        var follower = new TargetFollower(new FollowDrive(this), target, limits, _clock, _lifetime.Token);
        follower.Log += (_, msg) => Log?.Invoke(this, msg);
        _follower = follower;
        follower.Start();
    }

    public async Task StopFollowingAsync()
    {
        if (_follower is not { IsRunning: true } follower) return;
        await follower.StopAsync().ConfigureAwait(false);
    }

    /// <summary>The motors as the follower drives them: motor angles and guide rates, through the alignment model.</summary>
    private sealed class FollowDrive(AuxMount m) : IFollowDrive
    {
        public double MaxRateDegPerSec => MaxGuideRateDegPerSec;

        public async Task BeginAsync(CancellationToken ct)
        {
            if (!m.Alignment.IsAligned) throw new InvalidOperationException("Align on a star first.");
            await m.StopGotoAsync().ConfigureAwait(false);
            m._following = true;
            m._track = null;
            await m.StopMotionAsync(ct).ConfigureAwait(false);
        }

        public async Task EndAsync(CancellationToken ct)
        {
            try
            {
                await m.StopMotionAsync(ct).ConfigureAwait(false);
            }
            finally
            {
                m._following = false;
            }
            await m.TrackCurrentPositionAsync(ct).ConfigureAwait(false);
        }

        public (double Az, double Alt) ToAxes(HorizontalCoordinates sky) => m.Alignment.SkyToMotor(AddRefraction(sky));

        public Task<(double Az, double Alt)> ReadAxesAsync(CancellationToken ct) => m.GetMotorAnglesAsync(ct);

        public async Task SetRatesAsync(double azDegPerSec, double altDegPerSec, CancellationToken ct)
        {
            await m.SetGuideRateAsync(AuxDevice.AzmMotor, azDegPerSec * 3600, ct).ConfigureAwait(false);
            await m.SetGuideRateAsync(AuxDevice.AltMotor, altDegPerSec * 3600, ct).ConfigureAwait(false);
        }

        public async Task StartSlewAsync(double az, double alt, CancellationToken ct)
        {
            await m.SetGuideRateAsync(AuxDevice.AzmMotor, 0, ct).ConfigureAwait(false);
            await m.SetGuideRateAsync(AuxDevice.AltMotor, 0, ct).ConfigureAwait(false);
            await m.RequestAsync(AuxDevice.AzmMotor, AuxCommand.GotoFast, AuxPacket.Int24(DegreesToSteps(az)), ct).ConfigureAwait(false);
            await m.RequestAsync(AuxDevice.AltMotor, AuxCommand.GotoFast, AuxPacket.Int24(DegreesToSteps(alt)), ct).ConfigureAwait(false);
            m._lastGuideRate[0] = m._lastGuideRate[1] = int.MinValue; // a GoTo resets the guide rates
        }

        public async Task<bool> IsSlewDoneAsync(CancellationToken ct)
        {
            var az = await m.RequestAsync(AuxDevice.AzmMotor, AuxCommand.SlewDone, [], ct).ConfigureAwait(false);
            var alt = await m.RequestAsync(AuxDevice.AltMotor, AuxCommand.SlewDone, [], ct).ConfigureAwait(false);
            return az.Data.Length > 0 && az.Data[0] != 0 && alt.Data.Length > 0 && alt.Data[0] != 0;
        }
    }

    private async Task TrackCurrentPositionAsync(CancellationToken ct)
    {
        if (!Alignment.IsAligned) { _track = null; return; }
        var status = await GetStatusAsync(ct).ConfigureAwait(false);
        _lastGuideRate[0] = _lastGuideRate[1] = int.MinValue;
        _track = new TrackTarget(status.Position);
    }

    private async Task StopGotoAsync()
    {
        if (_gotoCts is null) return;
        await _gotoCts.CancelAsync().ConfigureAwait(false);
        try { await _gotoTask.ConfigureAwait(false); } catch (Exception) { }
        _gotoCts.Dispose();
        _gotoCts = null;
    }

    private async Task StopMotionAsync(CancellationToken ct)
    {
        foreach (byte device in new[] { AuxDevice.AzmMotor, AuxDevice.AltMotor })
        {
            await RequestAsync(device, AuxCommand.MovePos, [0], ct).ConfigureAwait(false);
            await SetGuideRateAsync(device, 0, ct).ConfigureAwait(false);
        }
        _axisRates[0] = _axisRates[1] = 0;
    }

    // --- tracking -------------------------------------------------------------------------

    private sealed record TrackTarget(EquatorialCoordinates Coordinates);

    private bool ShouldTrack => _trackingEnabled && !_following && !IsGotoInProgress && _axisRates[0] == 0 && _axisRates[1] == 0;

    private async Task TrackingLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(1000, ct).ConfigureAwait(false);
                var target = _track;
                if (target is null || !ShouldTrack) continue;
                await UpdateTrackingRatesAsync(target.Coordinates, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                Log?.Invoke(this, $"Tracking update failed: {ex.Message}");
            }
        }
    }

    /// <summary>
    /// Sets each motor's rate so it reaches the target's position <see cref="TrackingLeadSeconds"/> from now.
    /// Repeating this every second both follows the sky and removes any accumulated error.
    /// </summary>
    private async Task UpdateTrackingRatesAsync(EquatorialCoordinates target, CancellationToken ct)
    {
        var (curAz, curAlt) = await GetMotorAnglesAsync(ct).ConfigureAwait(false);
        var future = Transforms.ToHorizontal(target, _site(), _clock().AddSeconds(TrackingLeadSeconds));
        var (wantAz, wantAlt) = Alignment.SkyToMotor(AddRefraction(future));

        if (!ShouldTrack) return; // a slew started while we were reading the motors
        double azRate = AstroMath.Normalize180(wantAz - curAz) * 3600 / TrackingLeadSeconds;
        double altRate = AstroMath.Normalize180(wantAlt - curAlt) * 3600 / TrackingLeadSeconds;
        await SetGuideRateAsync(AuxDevice.AzmMotor, azRate, ct).ConfigureAwait(false);
        await SetGuideRateAsync(AuxDevice.AltMotor, altRate, ct).ConfigureAwait(false);
    }

    /// <summary>Guide rates are 24-bit magnitudes in units of 1/1024 arcsec per second; the command gives the sign.</summary>
    private async Task SetGuideRateAsync(byte device, double arcsecPerSec, CancellationToken ct)
    {
        arcsecPerSec = Math.Clamp(arcsecPerSec, -MaxTrackRateArcsecPerSec, MaxTrackRateArcsecPerSec);
        int value = (int)Math.Round(arcsecPerSec * 1024);
        int index = device == AuxDevice.AzmMotor ? 0 : 1;
        if (value == _lastGuideRate[index]) return;
        byte cmd = value < 0 ? AuxCommand.SetNegGuideRate : AuxCommand.SetPosGuideRate;
        await RequestAsync(device, cmd, AuxPacket.Int24(Math.Min(Math.Abs(value), 0xFFFFF0)), ct).ConfigureAwait(false);
        _lastGuideRate[index] = value;
    }

    // --- motor angles -----------------------------------------------------------------------

    private async Task<(double az, double alt)> GetMotorAnglesAsync(CancellationToken ct)
    {
        var az = await RequestAsync(AuxDevice.AzmMotor, AuxCommand.GetPosition, [], ct).ConfigureAwait(false);
        var alt = await RequestAsync(AuxDevice.AltMotor, AuxCommand.GetPosition, [], ct).ConfigureAwait(false);
        return (StepsToDegrees(az.DataAsInt()), AstroMath.Normalize180(StepsToDegrees(alt.DataAsInt())));
    }

    public static double StepsToDegrees(int steps) => AstroMath.Normalize360(steps * DegPerStep);

    public static int DegreesToSteps(double deg) =>
        (int)Math.Round(AstroMath.Normalize360(deg) / DegPerStep) & (AuxPacket.StepsPerRevolution - 1);

    private static HorizontalCoordinates AddRefraction(HorizontalCoordinates hz) =>
        hz with { AltDeg = hz.AltDeg + Transforms.RefractionDeg(hz.AltDeg) };

    private static HorizontalCoordinates RemoveRefraction(HorizontalCoordinates apparent)
    {
        double trueAlt = apparent.AltDeg;
        for (int i = 0; i < 3; i++) trueAlt = apparent.AltDeg - Transforms.RefractionDeg(trueAlt);
        return apparent with { AltDeg = trueAlt };
    }

    // --- request / response -----------------------------------------------------------------

    private void OnBytes(ReadOnlyMemory<byte> data)
    {
        IReadOnlyList<AuxPacket> packets;
        lock (_parser) packets = _parser.Feed(data.Span);
        foreach (var p in packets)
        {
            // The WiFi module echoes everything on the bus, including our own requests (source = App).
            if (p.Destination != AuxDevice.App || p.Source == AuxDevice.App) continue;
            if (_pending.TryRemove((p.Source, p.Command), out var tcs)) tcs.TrySetResult(p);
        }
    }

    private async Task<AuxPacket> RequestAsync(byte device, byte command, byte[] data, CancellationToken ct)
    {
        await _requestLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            for (int attempt = 1; ; attempt++)
            {
                var tcs = new TaskCompletionSource<AuxPacket>(TaskCreationOptions.RunContinuationsAsynchronously);
                _pending[(device, command)] = tcs;
                await _transport.WriteAsync(new AuxPacket(AuxDevice.App, device, command, data).Encode(), ct).ConfigureAwait(false);
                try
                {
                    return await tcs.Task.WaitAsync(ReplyTimeout, ct).ConfigureAwait(false);
                }
                catch (TimeoutException) when (attempt < 3)
                {
                    // retry
                }
                finally
                {
                    _pending.TryRemove(new KeyValuePair<(byte, byte), TaskCompletionSource<AuxPacket>>((device, command), tcs));
                }
            }
        }
        finally
        {
            _requestLock.Release();
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (IsConnected)
        {
            // Leave the motors stopped rather than running at the last tracking rate.
            await StopFollowingAsync().ConfigureAwait(false);
            await StopGotoAsync().ConfigureAwait(false);
            _track = null;
            try
            {
                using var stopTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
                await StopMotionAsync(stopTimeout.Token).ConfigureAwait(false);
            }
            catch (Exception) { /* connection may already be gone */ }
        }
        IsConnected = false;
        await _lifetime.CancelAsync().ConfigureAwait(false);
        if (IsGotoInProgress) { try { await _gotoTask.ConfigureAwait(false); } catch (Exception) { } }
        if (_trackingLoop is not null) { try { await _trackingLoop.ConfigureAwait(false); } catch (Exception) { } }
        if (_inbox is not null) await _inbox.DisposeAsync().ConfigureAwait(false);
        await _transport.DisposeAsync().ConfigureAwait(false);
        _lifetime.Dispose();
    }
}
