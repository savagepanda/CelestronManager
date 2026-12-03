using OpenGoTo.Core.Astronomy;
using OpenGoTo.Core.Mount;
using OpenGoTo.Core.Simulation;
using OpenGoTo.Core.Tracking;
using static OpenGoTo.Core.Astronomy.AstroMath;

namespace OpenGoTo.Tests;

/// <summary>
/// A test target crossing the sky on a great circle from the east horizon to the west at a steady
/// speed, highest (<paramref name="peakAltDeg"/>, due south) at <paramref name="peakUtc"/>.
/// </summary>
internal sealed class CrossingTarget(DateTime peakUtc, double peakAltDeg, double degPerSec, string name = "Test target") : IMovingTarget
{
    public string Id => "test:1";
    public string Name => name;

    public LookAngles? LookAt(DateTime utc)
    {
        double theta = -(utc - peakUtc).TotalSeconds * degPerSec; // east (+) before the peak, west after
        if (Math.Abs(theta) >= 90) return new LookAngles(-10, theta > 0 ? 90 : 270, 500); // risen later / set
        var enu = new Vec3(SinD(theta), -CosD(theta) * CosD(peakAltDeg), CosD(theta) * SinD(peakAltDeg));
        return Geodesy.LookFromEnu(enu * 500);
    }
}

public class FollowPlannerTests
{
    private static readonly DateTime T0 = new(2026, 6, 1, 3, 0, 0, DateTimeKind.Utc);
    private static readonly FollowLimits Limits = new(3.0, 10, 85);

    [Fact]
    public void AModeratePass_CanBeFollowedAllTheWay()
    {
        var target = new CrossingTarget(T0, 45, 1.0);
        var a = FollowPlanner.Assess(target, T0.AddSeconds(-60), T0.AddSeconds(60), TimeSpan.FromSeconds(1), Limits);
        Assert.True(a.FullyFollowable);
        Assert.True(a.FollowableNow);
        // At 45° the azimuth axis turns at 1/cos(45°) = 1.41 times the sky speed.
        Assert.InRange(a.PeakRateDegPerSec, 1.38, 1.45);
        Assert.StartsWith("Can follow all of it", FollowPlanner.Describe(a));
    }

    [Fact]
    public void AnOverheadPass_IsTooFastNearTheTop()
    {
        // Peaks at 84°, under the 85° limit: the sky speed is fine but azimuth has to swing round.
        var target = new CrossingTarget(T0, 84, 1.0);
        var a = FollowPlanner.Assess(target, T0.AddSeconds(-60), T0.AddSeconds(60), TimeSpan.FromSeconds(1), Limits);
        Assert.False(a.FullyFollowable);
        Assert.True(a.TooFast > TimeSpan.Zero);
        Assert.True(a.Followable > TimeSpan.FromSeconds(60));
        Assert.True(a.PeakRateDegPerSec > 9, $"peak {a.PeakRateDegPerSec:0.0}°/s");
        string text = FollowPlanner.Describe(a);
        Assert.Contains("too fast", text);
        Assert.Contains("the limit is 3°/s", text);

        var top = FollowPlanner.PointAt(target, T0, Limits)!;
        Assert.Equal(FollowIssue.TooFast, top.Issue);
        Assert.InRange(top.SkyRateDegPerSec, 0.98, 1.02); // across the sky it is still 1°/s
    }

    [Fact]
    public void AboveTheGotoLimit_CountsAsTooHigh()
    {
        var target = new CrossingTarget(T0, 89, 0.3);
        var a = FollowPlanner.Assess(target, T0.AddSeconds(-60), T0.AddSeconds(60), TimeSpan.FromSeconds(1), Limits);
        Assert.True(a.TooHigh > TimeSpan.Zero);
        Assert.Contains("above the highest GoTo altitude", FollowPlanner.Describe(a));
    }

    [Theory]
    [InlineData(-3, FollowIssue.BelowHorizon)]
    [InlineData(5, FollowIssue.TooLow)]
    [InlineData(30, FollowIssue.None)]
    [InlineData(87, FollowIssue.TooHigh)]
    public void Issues_ByAltitude(double alt, FollowIssue expected) =>
        Assert.Equal(expected, FollowPlanner.IssueAt(new LookAngles(alt, 100, 10), 0.5, Limits));

    [Fact]
    public void SomethingOnTheGround_CanBeBelowTheHorizon()
    {
        var ground = Limits with { MinAltDeg = -10, BelowHorizonOk = true };
        Assert.Equal(FollowIssue.None, FollowPlanner.IssueAt(new LookAngles(-3, 100, double.NaN), 0.5, ground));
        Assert.Equal(FollowIssue.TooLow, FollowPlanner.IssueAt(new LookAngles(-12, 100, double.NaN), 0.5, ground));
    }

    [Fact]
    public void TheSkyline_BlocksLowParts()
    {
        var alts = Enumerable.Repeat<double?>(null, 360).ToArray();
        for (int az = 80; az <= 120; az++) alts[az] = 25;
        var limits = Limits with { Skyline = new Core.Horizon.HorizonProfile(alts) };
        Assert.Equal(FollowIssue.BehindSkyline, FollowPlanner.IssueAt(new LookAngles(20, 100, 10), 0.5, limits));
        Assert.Equal(FollowIssue.None, FollowPlanner.IssueAt(new LookAngles(20, 200, 10), 0.5, limits));
    }
}

public class FollowIntegrationTests
{
    private static readonly ObserverLocation Site = new(40, -75);

    private static EquatorialCoordinates SkyAt(double alt, double az) =>
        Transforms.ToEquatorial(new HorizontalCoordinates(alt, az), Site, DateTime.UtcNow);

    private static HorizontalCoordinates Apparent(HorizontalCoordinates hz) => hz with { AltDeg = hz.AltDeg + Transforms.RefractionDeg(hz.AltDeg) };

    private static async Task<(AuxSimulator Sim, AuxMount Mount, HiddenMount Hidden)> AlignedMountAsync()
    {
        var sim = new AuxSimulator { GotoFastDegPerSec = 6 };
        sim.Start();
        var hidden = new HiddenMount(75, 0.8, -0.5, 1.0, 1);
        var mount = new AuxMount(new TcpTransport("127.0.0.1", sim.Port), () => Site);
        await mount.ConnectAsync(CancellationToken.None);
        foreach (var star in new[] { SkyAt(30, 50), SkyAt(60, 170), SkyAt(35, 290) })
        {
            var (az, alt) = hidden.SkyToMotor(Apparent(Transforms.ToHorizontal(star, Site, DateTime.UtcNow)));
            sim.SetMotorDegrees(MountAxis.Azimuth, az);
            sim.SetMotorDegrees(MountAxis.Altitude, alt);
            await mount.SyncAsync(star, CancellationToken.None);
        }
        return (sim, mount, hidden);
    }

    /// <summary>Turns the (simulated) telescope by hand to a place in the sky; the alignment stays valid.</summary>
    private static void PointAt(AuxSimulator sim, HiddenMount hidden, double alt, double az)
    {
        var (mAz, mAlt) = hidden.SkyToMotor(Apparent(new HorizontalCoordinates(alt, az)));
        sim.SetMotorDegrees(MountAxis.Azimuth, mAz);
        sim.SetMotorDegrees(MountAxis.Altitude, mAlt);
    }

    private static async Task WaitForPhaseAsync(TargetFollower f, FollowPhase phase, int seconds)
    {
        var deadline = DateTime.UtcNow.AddSeconds(seconds);
        while (f.Status.Phase != phase && f.IsRunning && DateTime.UtcNow < deadline) await Task.Delay(100);
        Assert.True(f.Status.Phase == phase, $"expected {phase}: {f.Status.Text}");
    }

    /// <summary>How far the motors are from pointing at the target now (degrees).</summary>
    private static double Error(AuxSimulator sim, HiddenMount hidden, IMovingTarget target)
    {
        var look = target.LookAt(DateTime.UtcNow)!.Value;
        var (wantAz, wantAlt) = hidden.SkyToMotor(Apparent(look.Horizontal));
        return AngularSeparation(sim.GetMotorDegrees(MountAxis.Azimuth), sim.GetMotorDegrees(MountAxis.Altitude), wantAz, wantAlt);
    }

    [Fact]
    public async Task Aux_SlewsAheadThenFollowsAFastTarget()
    {
        var (sim, mount, hidden) = await AlignedMountAsync();
        await using var _ = sim;
        await using var __ = mount;

        // Peaks at 50° due south in 20 s, crossing the sky at 1°/s; the telescope points 30° west of that.
        var target = new CrossingTarget(DateTime.UtcNow.AddSeconds(20), 50, 1.0, "Fast thing");
        PointAt(sim, hidden, 50, 210);
        var logs = new List<string>();
        mount.Log += (_, m) => { lock (logs) logs.Add(m); };
        await mount.StartFollowingAsync(target, new FollowLimits(3.0, 10, 85));
        Assert.NotNull(mount.Follower);
        await WaitForPhaseAsync(mount.Follower!, FollowPhase.Slewing, 5);
        await WaitForPhaseAsync(mount.Follower!, FollowPhase.Following, 30);

        // Once caught up it stays within a few arcminutes, sampled over several seconds.
        await Task.Delay(3000);
        double worst = 0;
        for (int i = 0; i < 10; i++)
        {
            worst = Math.Max(worst, Error(sim, hidden, target));
            await Task.Delay(400);
        }
        Assert.True(worst < 0.1, $"worst error while following {worst * 60:0.0}′; status: {mount.Follower.Status.Text}");
        Assert.Contains("Following Fast thing", mount.Follower.Status.Text);

        // Any other command (here the arrow buttons) stops following; the telescope then tracks the sky.
        await mount.MoveAxisAsync(MountAxis.Azimuth, 5, CancellationToken.None);
        await mount.MoveAxisAsync(MountAxis.Azimuth, 0, CancellationToken.None);
        Assert.False(mount.Follower.IsRunning);
        Assert.Equal(FollowPhase.Ended, mount.Follower.Status.Phase);
        lock (logs) Assert.Contains(logs, l => l.StartsWith("Stopped following Fast thing"));
        await Task.Delay(1500);
        Assert.True((await mount.GetStatusAsync(CancellationToken.None)).IsTracking);
    }

    [Fact]
    public async Task Aux_NudgingMovesTheAim()
    {
        var (sim, mount, hidden) = await AlignedMountAsync();
        await using var _ = sim;
        await using var __ = mount;
        var target = new CrossingTarget(DateTime.UtcNow, 40, 0.2, "Slow thing");
        PointAt(sim, hidden, 40.5, 180.5);
        await mount.StartFollowingAsync(target, new FollowLimits(3.0, 10, 85));
        await WaitForPhaseAsync(mount.Follower!, FollowPhase.Following, 10);
        await Task.Delay(2500);
        Assert.True(Error(sim, hidden, target) < 0.1);

        mount.Follower.Nudge(0, 1, 0.5); // hold "up" for a second at 0.5°/s
        await Task.Delay(1000);
        mount.Follower.Nudge(0, 0, 0);
        var (_, dAlt) = mount.Follower.Offset;
        Assert.InRange(dAlt, 0.35, 0.65);
        await Task.Delay(2000);
        double err = Error(sim, hidden, target);
        Assert.InRange(err, dAlt - 0.1, dAlt + 0.1); // the telescope moved with the aim
    }

    [Fact]
    public async Task Aux_FollowsWhereThePhonePoints_BelowTheHorizonToo()
    {
        var (sim, mount, hidden) = await AlignedMountAsync();
        await using var _ = sim;
        await using var __ = mount;
        PointAt(sim, hidden, 3, 175);

        // A tap on a boat just below the horizon: the telescope goes there and stays.
        var target = new PointedTarget();
        target.Update(new HorizontalCoordinates(-1, 180), false, DateTime.UtcNow);
        await mount.StartFollowingAsync(target, new FollowLimits(3.0, -10, 85, null, BelowHorizonOk: true));
        await WaitForPhaseAsync(mount.Follower!, FollowPhase.Following, 20);
        await Task.Delay(2500);
        Assert.True(Error(sim, hidden, target) < 0.05, mount.Follower!.Status.Text);
        Assert.DoesNotContain("km away", mount.Follower.Status.Text);

        // Holding GoTo here as the boat moves off at 0.3°/s: the telescope keeps up with it.
        var start = DateTime.UtcNow;
        HorizontalCoordinates BoatAt(DateTime utc) => new(-1, 180 + 0.3 * (utc - start).TotalSeconds);
        while (DateTime.UtcNow - start < TimeSpan.FromSeconds(4))
        {
            target.Update(BoatAt(DateTime.UtcNow), true, DateTime.UtcNow);
            await Task.Delay(200);
        }
        var boat = BoatAt(DateTime.UtcNow);
        var (wantAz, wantAlt) = hidden.SkyToMotor(Apparent(boat));
        double behind = AngularSeparation(sim.GetMotorDegrees(MountAxis.Azimuth), sim.GetMotorDegrees(MountAxis.Altitude), wantAz, wantAlt);
        Assert.True(behind < 0.15, $"{behind:0.00}° behind the boat; {mount.Follower.Status.Text}");
        Assert.True(mount.Follower.IsRunning);
    }

    [Fact]
    public async Task Aux_EndsWhenTheTargetSets()
    {
        var (sim, mount, hidden) = await AlignedMountAsync();
        await using var __ = sim;
        await using var ___ = mount;
        // Low in the south-west and going down at 0.75°/s: it drops below 10° about 19 s from now (14° now),
        // which leaves a slow CI machine time to plan and slew before it sets.
        var target = new CrossingTarget(DateTime.UtcNow.AddSeconds(-60), 20, 0.75, "Setting thing");
        var now = target.LookAt(DateTime.UtcNow)!.Value;
        PointAt(sim, hidden, now.AltDeg, now.AzDeg);
        await mount.StartFollowingAsync(target, new FollowLimits(3.0, 10, 85));
        await WaitForPhaseAsync(mount.Follower!, FollowPhase.Following, 10);
        await WaitForPhaseAsync(mount.Follower!, FollowPhase.Ended, 40);
        Assert.Contains("went below 10°", mount.Follower!.Status.Text);
        await Task.Delay(1500);
        Assert.True((await mount.GetStatusAsync(CancellationToken.None)).IsTracking);
    }

    [Fact]
    public async Task Aux_RefusesToFollowBeforeAligning()
    {
        await using var sim = new AuxSimulator();
        sim.Start();
        await using var mount = new AuxMount(new TcpTransport("127.0.0.1", sim.Port), () => Site);
        await mount.ConnectAsync(CancellationToken.None);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            mount.StartFollowingAsync(new CrossingTarget(DateTime.UtcNow, 40, 0.5), new FollowLimits(3, 10, 85)));
    }

    [Fact]
    public async Task HandController_SaysFollowingIsNotSupported()
    {
        await using var sim = new NexStarSimulator();
        sim.Start();
        IMount mount = new NexStarMount(new TcpTransport("127.0.0.1", sim.Port), () => Site);
        await using var _ = mount;
        await mount.ConnectAsync(CancellationToken.None);
        Assert.NotNull(mount.FollowUnsupportedReason);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            mount.StartFollowingAsync(new CrossingTarget(DateTime.UtcNow, 40, 0.5), new FollowLimits(3, 10, 85)));
    }
}

public class PointedTargetTests
{
    private static readonly DateTime T0 = new(2026, 12, 2, 21, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void ATap_StaysPut()
    {
        var p = new PointedTarget();
        p.Update(new HorizontalCoordinates(-1.5, 120), false, T0);
        var look = p.LookAt(T0.AddMinutes(5))!.Value;
        Assert.Equal(-1.5, look.AltDeg, 6);
        Assert.Equal(120, look.AzDeg, 6);
        Assert.True(p.IsLive);
    }

    [Fact]
    public void Holding_WorksOutTheSpeed_CoastsOn_ThenStops()
    {
        // A boat crossing at 0.2°/s, the phone shaking by ±0.05° in the hand, five updates a second.
        var p = new PointedTarget();
        var rng = new Random(1);
        DateTime t = T0;
        for (int i = 0; i <= 15; i++)
        {
            t = T0.AddSeconds(i * 0.2);
            double shake() => (rng.NextDouble() - 0.5) * 0.1;
            p.Update(new HorizontalCoordinates(0.5 + shake(), 359.8 + 0.2 * i * 0.2 + shake()), true, t);
        }
        var (altRate, azRate) = p.Rate;
        Assert.InRange(azRate, 0.12, 0.28);
        Assert.InRange(altRate, -0.08, 0.08);
        // Past north without a jump: the boat is at 0.4° now.
        var now = p.LookAt(t)!.Value;
        Assert.InRange(Normalize180(now.AzDeg - 0.4), -0.1, 0.1);
        // It moves on for a moment after the last update, then holds still.
        var later = p.LookAt(t.AddSeconds(1))!.Value;
        Assert.InRange(Normalize180(later.AzDeg - now.AzDeg), 0.1, 0.3);
        var stopped = p.LookAt(t.AddSeconds(PointedTarget.CoastSeconds))!.Value;
        Assert.Equal(stopped.AzDeg, p.LookAt(t.AddSeconds(30))!.Value.AzDeg, 9);

        // Letting go: it stays where the phone points then.
        p.Update(new HorizontalCoordinates(0.6, 1), false, t.AddSeconds(0.1));
        Assert.Equal(1, p.LookAt(t.AddSeconds(10))!.Value.AzDeg, 6);
        Assert.Equal((0.0, 0.0), p.Rate);
    }
}
