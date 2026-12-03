using OpenGoTo.Core.Astronomy;

namespace OpenGoTo.Core.Tracking;

/// <summary>
/// The parts of a mount the follower needs: its two axes (azimuth and altitude, in the mount's own
/// angles) read and driven at any speed, and a fast slew to get in front of the target.
/// </summary>
public interface IFollowDrive
{
    /// <summary>The fastest either axis can be driven (°/s).</summary>
    double MaxRateDegPerSec { get; }

    /// <summary>Stops any GoTo and sidereal tracking, ready to be driven. Throws if the mount can't be pointed yet (not aligned).</summary>
    Task BeginAsync(CancellationToken ct);

    /// <summary>Stops the axes and goes back to tracking the sky where the telescope points.</summary>
    Task EndAsync(CancellationToken ct);

    /// <summary>The axis angles (azimuth, altitude) that point at a place in the sky (geometric altitude; the drive adds refraction).</summary>
    (double Az, double Alt) ToAxes(HorizontalCoordinates sky);

    Task<(double Az, double Alt)> ReadAxesAsync(CancellationToken ct);

    /// <summary>Turns each axis at a steady speed (°/s, sign = direction) until told otherwise.</summary>
    Task SetRatesAsync(double azDegPerSec, double altDegPerSec, CancellationToken ct);

    /// <summary>Starts a fast slew to axis angles.</summary>
    Task StartSlewAsync(double az, double alt, CancellationToken ct);

    Task<bool> IsSlewDoneAsync(CancellationToken ct);
}

public enum FollowPhase { Starting, Slewing, Waiting, Following, Ended }

/// <summary>What the follower is doing, for the status line.</summary>
public sealed record FollowStatus(string TargetId, string TargetName, FollowPhase Phase, string Text, double? ErrorDeg, double? RateDegPerSec);

/// <summary>
/// Keeps the telescope on a moving target. It slews ahead to where the target will be once it is
/// in reach (above the altitude limit, and the slew has time to get there), waits, then sets both
/// axis speeds several times a second so the telescope reaches where the target will be a moment
/// later. That both matches the target's speed and removes any error.
/// <para>
/// Above the highest GoTo altitude it holds the altitude at the limit and keeps turning in azimuth.
/// The arrow buttons nudge the aim (<see cref="Nudge"/>), to centre something the prediction misses.
/// </para>
/// </summary>
public sealed class TargetFollower : IAsyncDisposable
{
    /// <summary>How far ahead each speed setting aims: the time constant for removing an error.</summary>
    public const double LeadSeconds = 1.0;

    /// <summary>
    /// How fast an axis's speed may change (°/s per second): a full-speed reversal takes about two
    /// seconds instead of one step, which spares the gears and doesn't jolt the tube and what hangs on it.
    /// </summary>
    public const double MaxAccelDegPerSec2 = 3.0;

    /// <summary>The most time one speed change may count, so a late tick can't make a big jump.</summary>
    private const double MaxRampStepSeconds = 0.5;

    private static readonly TimeSpan Tick = TimeSpan.FromMilliseconds(200);
    /// <summary>Assumed fast-slew speed when planning where to meet the target.</summary>
    private const double SlewDegPerSec = 3.0;
    private const double SlewOverheadSeconds = 5;
    private static readonly TimeSpan LookAheadForStart = TimeSpan.FromMinutes(30);
    private static readonly TimeSpan GiveUpWhenLost = TimeSpan.FromSeconds(15);

    private readonly IFollowDrive _drive;
    private readonly Func<DateTime> _clock;
    private readonly CancellationTokenSource _cts;
    private readonly Lock _gate = new();
    private double _offsetAz, _offsetAlt;     // degrees, added to the target position
    private int _nudgeAz, _nudgeAlt;          // -1, 0, 1 while an arrow is held
    private double _nudgeSpeed;               // °/s
    private volatile FollowStatus _status;
    private double _azRate, _altRate;         // °/s last set on the axes (following loop only)
    private DateTime _ratesSetUtc;

    public TargetFollower(IFollowDrive drive, IMovingTarget target, FollowLimits limits, Func<DateTime>? clock = null, CancellationToken ct = default)
    {
        _drive = drive;
        Target = target;
        Limits = limits;
        _clock = clock ?? (() => DateTime.UtcNow);
        _cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        _status = new FollowStatus(target.Id, target.Name, FollowPhase.Starting, $"Getting ready to follow {target.Name}...", null, null);
    }

    public IMovingTarget Target { get; }
    public FollowLimits Limits { get; }
    public FollowStatus Status => _status;
    public bool IsRunning => !Completion.IsCompleted;

    /// <summary>Finishes when following ends (the target set, was lost, or <see cref="StopAsync"/>).</summary>
    public Task Completion { get; private set; } = Task.CompletedTask;

    /// <summary>Progress and the reason it ended, for the log. Raised from a background thread.</summary>
    public event EventHandler<string>? Log;

    /// <summary>The aim's offset from the predicted position (degrees on each axis).</summary>
    public (double AzDeg, double AltDeg) Offset { get { lock (_gate) return (_offsetAz, _offsetAlt); } }

    public void Start() => Completion = Task.Run(() => RunAsync(_cts.Token));

    /// <summary>Moves the aim while an arrow is held: direction -1, 0 or 1 per axis, at <paramref name="degPerSec"/>.</summary>
    public void Nudge(int azDirection, int altDirection, double degPerSec)
    {
        lock (_gate)
        {
            _nudgeAz = Math.Sign(azDirection);
            _nudgeAlt = Math.Sign(altDirection);
            _nudgeSpeed = degPerSec;
        }
    }

    public async Task StopAsync()
    {
        await _cts.CancelAsync().ConfigureAwait(false);
        try { await Completion.ConfigureAwait(false); } catch (Exception) { }
    }

    public async ValueTask DisposeAsync()
    {
        await StopAsync().ConfigureAwait(false);
        _cts.Dispose();
    }

    private void SetStatus(FollowPhase phase, string text, double? error = null, double? rate = null) =>
        _status = new FollowStatus(Target.Id, Target.Name, phase, text, error, rate);

    private async Task RunAsync(CancellationToken ct)
    {
        string endMessage = $"Stopped following {Target.Name}.";
        bool begun = false;
        try
        {
            await _drive.BeginAsync(ct).ConfigureAwait(false);
            begun = true;
            var meet = await PlanMeetingAsync(ct).ConfigureAwait(false);
            if (meet is null)
            {
                endMessage = $"{Target.Name} doesn't come within reach in the next {LookAheadForStart.TotalMinutes:0} minutes.";
                return;
            }
            await SlewToMeetAsync(meet.Value, ct).ConfigureAwait(false);
            endMessage = await FollowAsync(Target.IsLive ? DateTime.MinValue : meet.Value.Utc, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            endMessage = $"Following {Target.Name} failed: {ex.Message}";
        }
        finally
        {
            if (begun)
            {
                // The axes keep turning at the last speed until told otherwise, so try hard to stop them.
                for (int attempt = 1; ; attempt++)
                {
                    try
                    {
                        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                        await _drive.EndAsync(timeout.Token).ConfigureAwait(false);
                        break;
                    }
                    catch (Exception) when (attempt < 3)
                    {
                        // try again
                    }
                    catch (Exception ex)
                    {
                        endMessage += $" Stopping the motors failed ({ex.Message}): the telescope may still be moving. Press Stop, or switch the mount off.";
                        break;
                    }
                }
            }
            SetStatus(FollowPhase.Ended, endMessage);
            Log?.Invoke(this, endMessage);
        }
    }

    private bool InReach(LookAngles look) =>
        FollowPlanner.IssueAt(look, 0, Limits with { MaxAltDeg = 90 }) == FollowIssue.None;

    /// <summary>
    /// The first moment the telescope can be waiting where the target will be: the target is in reach
    /// then, and a slew from where the telescope points now has time to get there first.
    /// </summary>
    private async Task<(DateTime Utc, double Az, double Alt)?> PlanMeetingAsync(CancellationToken ct)
    {
        SetStatus(FollowPhase.Starting, $"Working out where to meet {Target.Name}...");
        var (curAz, curAlt) = await _drive.ReadAxesAsync(ct).ConfigureAwait(false);
        var now = _clock();
        for (var t = now; t < now + LookAheadForStart; t += TimeSpan.FromSeconds(1))
        {
            if (Target.LookAt(t) is not { } look || !InReach(look)) continue;
            if (Limits.Sun?.TooClose(Aim(look), t) is not null) continue;
            var (az, alt) = _drive.ToAxes(Aim(look));
            double distance = Math.Max(Math.Abs(AstroMath.Normalize180(az - curAz)), Math.Abs(alt - curAlt));
            double slewSeconds = distance < 1 ? 0 : distance / SlewDegPerSec + SlewOverheadSeconds;
            if ((t - now).TotalSeconds >= slewSeconds) return (t, az, alt);
        }
        return null;
    }

    private async Task SlewToMeetAsync((DateTime Utc, double Az, double Alt) meet, CancellationToken ct)
    {
        var (curAz, curAlt) = await _drive.ReadAxesAsync(ct).ConfigureAwait(false);
        double distance = Math.Max(Math.Abs(AstroMath.Normalize180(meet.Az - curAz)), Math.Abs(meet.Alt - curAlt));
        if (distance < 2) return; // close enough for the follow loop to take up
        SetStatus(FollowPhase.Slewing, Target.IsLive
            ? $"Slewing to {Target.Name}..."
            : $"Slewing to meet {Target.Name} at {meet.Utc.ToLocalTime():HH:mm:ss}...");
        await _drive.StartSlewAsync(meet.Az, meet.Alt, ct).ConfigureAwait(false);
        var deadline = _clock() + TimeSpan.FromMinutes(3);
        while (!await _drive.IsSlewDoneAsync(ct).ConfigureAwait(false))
        {
            if (_clock() > deadline) throw new TimeoutException("the slew did not finish in time");
            await Task.Delay(300, ct).ConfigureAwait(false);
        }
    }

    /// <summary>The follow loop. Returns why it ended.</summary>
    private async Task<string> FollowAsync(DateTime meetUtc, CancellationToken ct)
    {
        DateTime? lostSince = null;
        bool followed = false;
        var lastTick = _clock();
        (_azRate, _altRate, _ratesSetUtc) = (0, 0, lastTick); // standing still after the slew
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            var now = _clock();
            ApplyNudge((now - lastTick).TotalSeconds);
            lastTick = now;

            // Aim at where the target will be a moment from now; before the meeting time, at the meeting point.
            var aimTime = now.AddSeconds(LeadSeconds);
            if (aimTime < meetUtc) aimTime = meetUtc;
            var look = Target.LookAt(aimTime);
            var current = Target.LookAt(now);

            if (look is null || current is null)
            {
                lostSince ??= now;
                if (now - lostSince > GiveUpWhenLost) return $"Lost {Target.Name}: no position for {GiveUpWhenLost.TotalSeconds:0} seconds.";
                await SetRampedRatesAsync(0, 0, ct).ConfigureAwait(false);
                SetStatus(FollowPhase.Following, $"No position for {Target.Name}; waiting for one...");
                await Task.Delay(Tick, ct).ConfigureAwait(false);
                continue;
            }
            lostSince = null;

            // It has set below the altitude limit (a tree in the way only pauses the view; keep going through it).
            if (followed && current.Value.AltDeg < Limits.MinAltDeg - 0.5)
                return $"{Target.Name} went below {Limits.MinAltDeg:0}° ({Describe(current.Value)}). Stopped following it.";
            if (!followed && now > meetUtc + TimeSpan.FromMinutes(1) && !InReach(current.Value))
                return $"{Target.Name} did not arrive where it was expected ({Describe(current.Value)}).";

            // Never follow into the Sun: stop before the telescope gets near it.
            if (Limits.Sun is { } sun && (sun.TooClose(Aim(look.Value), aimTime) ?? sun.TooClose(Aim(current.Value), now)) is { } sunDeg)
                return $"Stopped following {Target.Name}: the telescope would have come {sunDeg:0}° from the Sun " +
                       $"(the limit is {sun.AvoidDeg:0}°). Never look at or near the Sun without a solar filter; if one is fitted, " +
                       "turn Sun protection off under Safety in Settings.";

            var (wantAz, wantAlt) = _drive.ToAxes(Aim(look.Value));
            var (curAz, curAlt) = await _drive.ReadAxesAsync(ct).ConfigureAwait(false);
            double seconds = Math.Max((aimTime - _clock()).TotalSeconds, 0.2);
            double errAz = AstroMath.Normalize180(wantAz - curAz), errAlt = wantAlt - curAlt;
            double max = Math.Min(Limits.MaxRateDegPerSec, _drive.MaxRateDegPerSec);
            double wantAzRate = Math.Clamp(errAz / seconds, -max, max);
            double wantAltRate = Math.Clamp(errAlt / seconds, -max, max);
            var (azRate, altRate) = await SetRampedRatesAsync(wantAzRate, wantAltRate, ct).ConfigureAwait(false);

            if (now < meetUtc)
            {
                SetStatus(FollowPhase.Waiting, $"Waiting for {Target.Name}: it arrives in {FollowPlanner.Duration(meetUtc - now)} ({Describe(current.Value)}).");
            }
            else
            {
                if (InReach(current.Value)) followed = true;
                // How far the telescope is from the target now (on the sky, roughly).
                var (nowAz, nowAlt) = _drive.ToAxes(Aim(current.Value));
                double behind = Math.Sqrt(Math.Pow(AstroMath.Normalize180(nowAz - curAz) * AstroMath.CosD(current.Value.AltDeg), 2) + Math.Pow(nowAlt - curAlt, 2));
                double rate = Math.Max(Math.Abs(azRate), Math.Abs(altRate));
                string note = current.Value.AltDeg > Limits.MaxAltDeg ? " - above the GoTo limit, holding there"
                    : Math.Abs(azRate) >= max * 0.99 || Math.Abs(altRate) >= max * 0.99 ? " - at full speed, catching up"
                    : Math.Abs(wantAzRate - azRate) > 0.3 || Math.Abs(wantAltRate - altRate) > 0.3 ? " - changing speed" : "";
                SetStatus(FollowPhase.Following, $"Following {Target.Name}: {Describe(current.Value)}, {rate:0.00}°/s, {Format(behind)} off{note}.", behind, rate);
            }
            await Task.Delay(Tick, ct).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Sets the axis speeds, but changes each by no more than <see cref="MaxAccelDegPerSec2"/> allows
    /// since the last setting. Returns the speeds set. (Stopping when following ends is not ramped.)
    /// </summary>
    private async Task<(double Az, double Alt)> SetRampedRatesAsync(double az, double alt, CancellationToken ct)
    {
        var now = _clock();
        double step = MaxAccelDegPerSec2 * Math.Clamp((now - _ratesSetUtc).TotalSeconds, 0, MaxRampStepSeconds);
        az = Math.Clamp(az, _azRate - step, _azRate + step);
        alt = Math.Clamp(alt, _altRate - step, _altRate + step);
        await _drive.SetRatesAsync(az, alt, ct).ConfigureAwait(false);
        (_azRate, _altRate, _ratesSetUtc) = (az, alt, now);
        return (az, alt);
    }

    /// <summary>Where to point for a position: plus the nudged offset, kept inside the altitude limits.</summary>
    private HorizontalCoordinates Aim(LookAngles look)
    {
        var (dAz, dAlt) = Offset;
        double alt = Math.Clamp(look.AltDeg + dAlt, Limits.MinAltDeg, Limits.MaxAltDeg);
        return new HorizontalCoordinates(alt, AstroMath.Normalize360(look.AzDeg + dAz));
    }

    private void ApplyNudge(double seconds)
    {
        lock (_gate)
        {
            if (_nudgeAz == 0 && _nudgeAlt == 0) return;
            double step = _nudgeSpeed * Math.Clamp(seconds, 0, 1);
            _offsetAz = Math.Clamp(_offsetAz + _nudgeAz * step, -10, 10);
            _offsetAlt = Math.Clamp(_offsetAlt + _nudgeAlt * step, -10, 10);
        }
    }

    private static string Describe(LookAngles look) =>
        $"alt {look.AltDeg:0}°, az {look.AzDeg:0}° {HorizontalCoordinates.CompassPoint(look.AzDeg)}" +
        (double.IsFinite(look.RangeKm) ? $", {look.RangeKm:0} km away" : "");

    private static string Format(double deg) => deg < 1 ? $"{deg * 60:0}′" : $"{deg:0.0}°";
}
