using System.Collections.Concurrent;
using OpenGoTo.Core.Astronomy;
using OpenGoTo.Core.Tracking;

namespace OpenGoTo.Core.Mount;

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
    /// <summary>How often the arrow buttons and following are checked against the altitude limits.</summary>
    private static readonly TimeSpan LimitCheckInterval = TimeSpan.FromMilliseconds(250);
    /// <summary>An arrow move stops where it would be this far ahead, so it halts before the limit, not after.</summary>
    private const double LimitLookAheadSeconds = 0.5;
    /// <summary>How far past its altitude limits following may overshoot before it is stopped.</summary>
    private const double FollowLimitMarginDeg = 2;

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
    private Task? _limitLoop;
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

    /// <summary>
    /// Stop the arrow buttons, tracking and following at the GoTo altitude limits (once aligned, when
    /// the telescope knows where it points). Off, only GoTo keeps to them.
    /// </summary>
    public bool StopAtAltitudeLimits { get; set; } = true;

    /// <summary>Refuse an alignment point that makes the model implausible (<see cref="AlignmentModel.Implausibility"/>).</summary>
    public bool CheckAlignment { get; set; } = true;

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
        _limitLoop = Task.Run(() => LimitLoopAsync(_lifetime.Token));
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
                await GotoStepsAsync(fast ? AuxCommand.GotoFast : AuxCommand.GotoSlow, azSteps, altSteps, ct).ConfigureAwait(false);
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
        var before = Alignment.Snapshot();
        Alignment.AddPoint(new AlignmentModel.Point(motorAz, motorAlt, apparent.AzDeg, apparent.AltDeg, ""));
        if (CheckAlignment && Alignment.Implausibility() is { } why)
        {
            Alignment.Restore(before);
            throw new InvalidOperationException(
                $"Not aligned: {why}. That object is probably not the one centred in the eyepiece, or an earlier alignment " +
                "was on the wrong star. Check which star is centred, or clear the alignment and start again. " +
                "(This check can be turned off under Safety in Settings.)");
        }
        _lastGuideRate[0] = _lastGuideRate[1] = int.MinValue;
        _track = new TrackTarget(actual);
        Log?.Invoke(this, $"Synced. {Alignment.Describe()}");
    }

    /// <summary>
    /// Syncs on something on the ground centred in the eyepiece, seen in direction <paramref name="apparent"/>
    /// (as it appears: no starlight refraction is added). The telescope then stays still instead of
    /// tracking the sky, which would carry it off the landmark.
    /// </summary>
    public async Task SyncOnLandmarkAsync(HorizontalCoordinates apparent, string label, CancellationToken ct)
    {
        await StopFollowingAsync().ConfigureAwait(false);
        var (motorAz, motorAlt) = await GetMotorAnglesAsync(ct).ConfigureAwait(false);
        var before = Alignment.Snapshot();
        Alignment.AddPoint(new AlignmentModel.Point(motorAz, motorAlt, apparent.AzDeg, apparent.AltDeg, label, IsLandmark: true));
        if (CheckAlignment && Alignment.Implausibility() is { } why)
        {
            Alignment.Restore(before);
            throw new InvalidOperationException(
                $"Not aligned: {why}. That landmark is probably not the one centred in the eyepiece, its position on the map is off, " +
                "or an earlier alignment was on the wrong object. Check which one is centred, or clear the alignment and start again. " +
                "(This check can be turned off under Safety in Settings.)");
        }
        _lastGuideRate[0] = _lastGuideRate[1] = int.MinValue;
        _track = null;
        await SetGuideRateAsync(AuxDevice.AzmMotor, 0, ct).ConfigureAwait(false);
        await SetGuideRateAsync(AuxDevice.AltMotor, 0, ct).ConfigureAwait(false);
        Log?.Invoke(this, $"Synced on {label}. {Alignment.Describe()}");
    }

    /// <summary>
    /// The lowest saved landmark's altitude, or +infinity. The arrow buttons may take the telescope down
    /// to just below it, though it is below the lowest GoTo altitude, so a landmark low on the horizon can
    /// still be centred once aligned.
    /// </summary>
    public double LowestLandmarkAltDeg { get; set; } = double.PositiveInfinity;

    private double ArrowMinAltitudeDeg => Math.Min(MinGotoAltitudeDeg, LowestLandmarkAltDeg - 1);

    public async Task MoveAxisAsync(MountAxis axis, int rate, CancellationToken ct)
    {
        rate = Math.Clamp(rate, -9, 9);
        byte device = axis == MountAxis.Azimuth ? AuxDevice.AzmMotor : AuxDevice.AltMotor;
        if (rate != 0) await StopFollowingAsync().ConfigureAwait(false);
        if (rate != 0 && StopAtAltitudeLimits && Alignment.IsAligned)
        {
            var (motorAz, motorAlt) = await GetMotorAnglesAsync(ct).ConfigureAwait(false);
            if (MoveLimitProblem(axis, rate, motorAz, motorAlt) is { } problem)
            {
                Log?.Invoke(this, $"Not moving: {problem}");
                return;
            }
        }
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
        await GotoStepsAsync(AuxCommand.GotoSlow, azSteps, altSteps, ct).ConfigureAwait(false);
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
            await m.GotoStepsAsync(AuxCommand.GotoFast, DegreesToSteps(az), DegreesToSteps(alt), ct).ConfigureAwait(false);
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
                await UpdateTrackingRatesAsync(target, ct).ConfigureAwait(false);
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
    private async Task UpdateTrackingRatesAsync(TrackTarget track, CancellationToken ct)
    {
        var (curAz, curAlt) = await GetMotorAnglesAsync(ct).ConfigureAwait(false);
        var future = Transforms.ToHorizontal(track.Coordinates, _site(), _clock().AddSeconds(TrackingLeadSeconds));

        // Following the sky down into the ground (or up into the mount) is what the limits are there to stop.
        if (StopAtAltitudeLimits && GotoAltitudeLimits.Problem(future.AltDeg, MinGotoAltitudeDeg, MaxGotoAltitudeDeg) is { } problem)
        {
            if (!ReferenceEquals(_track, track)) return; // a new target meanwhile
            _track = null;
            await SetGuideRateAsync(AuxDevice.AzmMotor, 0, ct).ConfigureAwait(false);
            await SetGuideRateAsync(AuxDevice.AltMotor, 0, ct).ConfigureAwait(false);
            Log?.Invoke(this, $"Tracking stopped: the telescope would go {problem} (altitude {future.AltDeg:0.0}°).");
            return;
        }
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

    // --- altitude limits for the arrow buttons and following -------------------------------

    /// <summary>
    /// Stops an arrow-button move before it takes the telescope past the GoTo altitude limits, and
    /// following that has gone well past them. Needs the alignment, to know the altitude.
    /// </summary>
    private async Task LimitLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(LimitCheckInterval, ct).ConfigureAwait(false);
                if (!StopAtAltitudeLimits || !Alignment.IsAligned) continue;
                var follower = _following ? _follower : null;
                if (_axisRates[0] == 0 && _axisRates[1] == 0 && follower is null) continue;
                var (motorAz, motorAlt) = await GetMotorAnglesAsync(ct).ConfigureAwait(false);

                foreach (var axis in new[] { MountAxis.Azimuth, MountAxis.Altitude })
                {
                    int rate = _axisRates[(int)axis];
                    if (rate == 0 || MoveLimitProblem(axis, rate, motorAz, motorAlt) is not { } problem) continue;
                    if (_axisRates[(int)axis] != rate) continue; // the button was let go or changed meanwhile
                    byte device = axis == MountAxis.Azimuth ? AuxDevice.AzmMotor : AuxDevice.AltMotor;
                    await RequestAsync(device, AuxCommand.MovePos, [0], ct).ConfigureAwait(false);
                    _axisRates[(int)axis] = 0;
                    Log?.Invoke(this, $"Stopped: {problem}");
                    if (_axisRates[0] == 0 && _axisRates[1] == 0) await TrackCurrentPositionAsync(ct).ConfigureAwait(false);
                }

                if (follower is { IsRunning: true } && _following)
                {
                    double alt = SkyAltitude(motorAz, motorAlt);
                    if (alt < follower.Limits.MinAltDeg - FollowLimitMarginDeg || alt > follower.Limits.MaxAltDeg + FollowLimitMarginDeg)
                    {
                        Log?.Invoke(this, $"Stopped following {follower.Target.Name}: the telescope went outside the GoTo altitude limits (altitude {alt:0.0}°).");
                        await StopFollowingAsync().ConfigureAwait(false);
                    }
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                Log?.Invoke(this, $"Altitude limit check failed: {ex.Message}");
            }
        }
    }

    /// <summary>
    /// Why moving an axis at an arrow-button rate from here would take the telescope past an altitude
    /// limit (looking a moment ahead, so it stops in time), or null. Moving back towards the allowed
    /// range is always fine.
    /// </summary>
    private string? MoveLimitProblem(MountAxis axis, int rate, double motorAz, double motorAlt)
    {
        if (rate == 0) return null;
        double ahead = Math.Sign(rate) * Math.Max(AscomMount.SpeedDegPerSec[Math.Min(Math.Abs(rate), 9)] * LimitLookAheadSeconds, 0.05);
        double now = SkyAltitude(motorAz, motorAlt);
        double next = axis == MountAxis.Azimuth ? SkyAltitude(motorAz + ahead, motorAlt) : SkyAltitude(motorAz, motorAlt + ahead);
        if (next < ArrowMinAltitudeDeg && next < now) return $"the telescope is at the lowest GoTo altitude ({ArrowMinAltitudeDeg:0}°).";
        if (next > MaxGotoAltitudeDeg && next > now) return $"the telescope is at the highest GoTo altitude ({MaxGotoAltitudeDeg:0}°).";
        return null;
    }

    /// <summary>The altitude (true, without refraction) the telescope points at for motor angles.</summary>
    private double SkyAltitude(double motorAz, double motorAlt) => RemoveRefraction(Alignment.MotorToSky(motorAz, motorAlt)).AltDeg;

    // --- GoTo without going the long way round ------------------------------------------------

    private const int HalfTurnSteps = AuxPacket.StepsPerRevolution / 2;

    /// <summary>
    /// Sends both motors to positions (24-bit counts of a turn). The counts wrap round: 0 and 2^24 are
    /// the same place. Whether a motor controller's GoTo takes the short way across that point, or
    /// treats the count as a plain number (or a signed one, wrapping at half a turn) and turns nearly a
    /// whole turn the other way, isn't documented, and on the altitude axis the long way drives the tube
    /// into the mount. So a GoTo that crosses either point is first driven across it with a fixed-rate
    /// move, whose direction is never in doubt.
    /// </summary>
    private async Task GotoStepsAsync(byte command, int azSteps, int altSteps, CancellationToken ct)
    {
        await CrossWrapPointAsync(AuxDevice.AltMotor, altSteps, ct).ConfigureAwait(false);
        await CrossWrapPointAsync(AuxDevice.AzmMotor, azSteps, ct).ConfigureAwait(false);
        await RequestAsync(AuxDevice.AzmMotor, command, AuxPacket.Int24(azSteps), ct).ConfigureAwait(false);
        await RequestAsync(AuxDevice.AltMotor, command, AuxPacket.Int24(altSteps), ct).ConfigureAwait(false);
    }

    /// <summary>
    /// True if a GoTo from one count to another would go the long way round on a controller that
    /// reads counts as plain numbers (wrapping at 0) or as signed ones (wrapping at half a turn).
    /// </summary>
    public static bool MightGoTheLongWay(int fromSteps, int toSteps)
    {
        static int Signed(int s) => s >= HalfTurnSteps ? s - AuxPacket.StepsPerRevolution : s;
        return Math.Abs(toSteps - fromSteps) > HalfTurnSteps || Math.Abs(Signed(toSteps) - Signed(fromSteps)) > HalfTurnSteps;
    }

    /// <summary>The short way from one count to another, in counts (sign = direction).</summary>
    private static int ShortSteps(int fromSteps, int toSteps)
    {
        int d = (toSteps - fromSteps) & (AuxPacket.StepsPerRevolution - 1);
        return d >= HalfTurnSteps ? d - AuxPacket.StepsPerRevolution : d;
    }

    private async Task<int> GetStepsAsync(byte device, CancellationToken ct) =>
        (await RequestAsync(device, AuxCommand.GetPosition, [], ct).ConfigureAwait(false)).DataAsInt() & (AuxPacket.StepsPerRevolution - 1);

    /// <summary>Turns a motor the short way past the wrap-around points between it and <paramref name="target"/>, if any.</summary>
    private async Task CrossWrapPointAsync(byte device, int target, CancellationToken ct)
    {
        for (int attempt = 0; attempt < 4; attempt++)
        {
            int pos = await GetStepsAsync(device, ct).ConfigureAwait(false);
            if (!MightGoTheLongWay(pos, target)) return;
            int delta = ShortSteps(pos, target);
            double remainingDeg = Math.Abs(delta) * DegPerStep;
            int rate = remainingDeg > 10 ? 9 : remainingDeg > 3 ? 8 : 7;
            var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(2 * remainingDeg / AscomMount.SpeedDegPerSec[rate] + 10);
            await RequestAsync(device, delta > 0 ? AuxCommand.MovePos : AuxCommand.MoveNeg, [(byte)rate], ct).ConfigureAwait(false);
            try
            {
                while (true)
                {
                    await Task.Delay(100, ct).ConfigureAwait(false);
                    pos = await GetStepsAsync(device, ct).ConfigureAwait(false);
                    if (!MightGoTheLongWay(pos, target) || Math.Sign(ShortSteps(pos, target)) != Math.Sign(delta)) break;
                    if (DateTime.UtcNow > deadline) throw new TimeoutException("the motor did not turn past its wrap-around point in time.");
                }
            }
            finally
            {
                using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                await RequestAsync(device, AuxCommand.MovePos, [0], stop.Token).ConfigureAwait(false);
            }
        }
        throw new InvalidOperationException("GoTo stopped: could not turn the motor the short way to the target.");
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

    private static HorizontalCoordinates RemoveRefraction(HorizontalCoordinates apparent) =>
        apparent with { AltDeg = Transforms.TrueAltitudeDeg(apparent.AltDeg) };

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
        if (_limitLoop is not null) { try { await _limitLoop.ConfigureAwait(false); } catch (Exception) { } }
        if (_inbox is not null) await _inbox.DisposeAsync().ConfigureAwait(false);
        await _transport.DisposeAsync().ConfigureAwait(false);
        _lifetime.Dispose();
    }
}
