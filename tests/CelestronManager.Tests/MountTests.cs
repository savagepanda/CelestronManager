using CelestronManager.Core.Astronomy;
using CelestronManager.Core.Mount;
using CelestronManager.Core.Simulation;
using static CelestronManager.Core.Astronomy.AstroMath;

namespace CelestronManager.Tests;

/// <summary>A "true" mount orientation the code under test has to discover from sync points.</summary>
internal sealed class HiddenMount(double azOffsetDeg, double tiltNorthDeg, double tiltEastDeg, double altIndexDeg, double azSign)
{
    private readonly double[,] _r = Mul(RotZ(azOffsetDeg), Mul(RotY(tiltNorthDeg), RotX(tiltEastDeg)));

    /// <summary>Motor angles at which the telescope points at the given (apparent) sky position.</summary>
    public (double az, double alt) SkyToMotor(HorizontalCoordinates sky)
    {
        double[] v = [CosD(sky.AltDeg) * CosD(sky.AzDeg), CosD(sky.AltDeg) * SinD(sky.AzDeg), SinD(sky.AltDeg)];
        var u = new double[3];
        for (int i = 0; i < 3; i++)
            for (int j = 0; j < 3; j++)
                u[i] += _r[j, i] * v[j];
        double a = Atan2D(u[1], u[0]);
        double b = AsinD(u[2]);
        return (Normalize360(azSign * a), b - altIndexDeg);
    }

    private static double[,] RotZ(double d) => new double[,] { { CosD(d), -SinD(d), 0 }, { SinD(d), CosD(d), 0 }, { 0, 0, 1 } };
    private static double[,] RotY(double d) => new double[,] { { CosD(d), 0, SinD(d) }, { 0, 1, 0 }, { -SinD(d), 0, CosD(d) } };
    private static double[,] RotX(double d) => new double[,] { { 1, 0, 0 }, { 0, CosD(d), -SinD(d) }, { 0, SinD(d), CosD(d) } };

    private static double[,] Mul(double[,] a, double[,] b)
    {
        var r = new double[3, 3];
        for (int i = 0; i < 3; i++)
            for (int j = 0; j < 3; j++)
                for (int k = 0; k < 3; k++)
                    r[i, j] += a[i, k] * b[k, j];
        return r;
    }
}

public class AlignmentModelTests
{
    private static readonly HorizontalCoordinates[] Stars =
    [
        new(25, 40), new(55, 160), new(35, 285), new(70, 330), new(15, 200),
    ];

    private static readonly HorizontalCoordinates[] Probes =
    [
        new(10, 0), new(45, 90), new(80, 180), new(30, 250), new(60, 20), new(20, 135),
    ];

    private static double WorstError(AlignmentModel model, HiddenMount hidden, IEnumerable<HorizontalCoordinates> probes) =>
        probes.Max(p =>
        {
            var (maz, malt) = hidden.SkyToMotor(p);
            return model.MotorToSky(maz, malt).SeparationTo(p);
        });

    private static AlignmentModel Align(HiddenMount hidden, int count)
    {
        var model = new AlignmentModel();
        foreach (var s in Stars.Take(count))
        {
            var (maz, malt) = hidden.SkyToMotor(s);
            model.AddPoint(new AlignmentModel.Point(maz, malt, s.AzDeg, s.AltDeg, ""));
        }
        return model;
    }

    [Fact]
    public void OneStar_LevelMount_IsExact()
    {
        var hidden = new HiddenMount(123.4, 0, 0, 2.5, 1);
        var model = Align(hidden, 1);
        Assert.True(WorstError(model, hidden, Probes) < 1e-6);
    }

    [Fact]
    public void OneStar_TiltedMount_IsApproximateNearTheStar()
    {
        var hidden = new HiddenMount(-50, 1.0, -0.5, 0, 1);
        var model = Align(hidden, 1);
        Assert.True(WorstError(model, hidden, [new(30, 45)]) < 0.5);
    }

    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(5)]
    public void MultiStar_TiltedMount_IsAccurateEverywhere(int stars)
    {
        var hidden = new HiddenMount(211.7, 1.8, -2.4, -3.1, 1);
        var model = Align(hidden, stars);
        double worst = WorstError(model, hidden, Probes);
        Assert.True(worst < 0.01, $"worst error {worst * 60:0.00}'");
        Assert.InRange(model.TiltDeg, 2.9, 3.1);
        Assert.InRange(model.AltitudeIndexDeg, -3.2, -3.0);
    }

    [Fact]
    public void ThreeStars_DetectReversedAzimuthMotor()
    {
        var hidden = new HiddenMount(17, 0.7, 0.3, 1.2, -1);
        var model = Align(hidden, 3);
        Assert.Equal(-1, model.AzimuthSign);
        Assert.True(WorstError(model, hidden, Probes) < 0.01);
    }

    [Fact]
    public void Correction_MovesTheTelescopeTheWayItSays()
    {
        var hidden = new HiddenMount(17, 0.7, 0.3, 1.2, 1);
        var model = Align(hidden, 3);
        var target = new HorizontalCoordinates(35, 120);
        var (az0, alt0) = model.SkyToMotor(target);

        model.AltCorrectionArcmin = 10;
        var (az1, alt1) = model.SkyToMotor(target);
        Assert.Equal(10 / 60.0, alt1 - alt0, 6);  // up by 10'
        Assert.Equal(0, Normalize180(az1 - az0), 6);

        model.AltCorrectionArcmin = 0;
        model.AzCorrectionArcmin = -30;
        var (az2, alt2) = model.SkyToMotor(target);
        Assert.InRange(Normalize180(az2 - az0), -0.51, -0.49); // anticlockwise by about 30' (the mount is slightly tilted)

        // The corrected model is still a consistent pair of mappings.
        model.AltCorrectionArcmin = 7;
        var (maz, malt) = model.SkyToMotor(target);
        Assert.True(model.MotorToSky(maz, malt).SeparationTo(target) < 1e-6);
    }

    [Fact]
    public void Correction_IsResetByANewPointAndReportedWithPointErrors()
    {
        var hidden = new HiddenMount(17, 0.7, 0.3, 1.2, 1);
        var model = Align(hidden, 2);
        model.AltCorrectionArcmin = 5;
        Assert.Contains("fine-tuned", model.Describe());
        // Fit errors leave the manual correction out: a 2-star fit is exact.
        Assert.All(model.Points, p => Assert.True(model.ErrorArcmin(p) < 0.01));

        var star = Stars[2];
        var (maz, malt) = hidden.SkyToMotor(star);
        model.AddPoint(new AlignmentModel.Point(maz, malt, star.AzDeg, star.AltDeg, ""));
        model.LabelLastPoint("Vega");
        Assert.False(model.HasCorrection);
        Assert.Equal("Vega", model.Points[^1].Label);
        Assert.Equal(17, model.AzimuthZeroDeg, 0);
        Assert.InRange(model.TiltDeg, 0.6, 0.9);
    }

    [Fact]
    public void ResyncNearSamePoint_ReplacesIt()
    {
        var model = new AlignmentModel();
        model.AddPoint(new(10, 20, 30, 40, "a"));
        model.AddPoint(new(10.5, 20.5, 30.5, 40.5, "b"));
        Assert.Single(model.Points);
    }
}

public class MountIntegrationTests
{
    private static readonly ObserverLocation Site = new(40, -75);

    private static EquatorialCoordinates SkyAt(double alt, double az) =>
        Transforms.ToEquatorial(new HorizontalCoordinates(alt, az), Site, DateTime.UtcNow);

    private static HorizontalCoordinates Apparent(EquatorialCoordinates eq)
    {
        var hz = Transforms.ToHorizontal(eq, Site, DateTime.UtcNow);
        return hz with { AltDeg = hz.AltDeg + Transforms.RefractionDeg(hz.AltDeg) };
    }

    private static void PointSimulatorAt(AuxSimulator sim, HiddenMount hidden, EquatorialCoordinates eq)
    {
        var (az, alt) = hidden.SkyToMotor(Apparent(eq));
        sim.SetMotorDegrees(MountAxis.Azimuth, az);
        sim.SetMotorDegrees(MountAxis.Altitude, alt);
    }

    private static double PointingError(AuxSimulator sim, HiddenMount hidden, EquatorialCoordinates target)
    {
        // Compare in motor space: where the motors are vs. where they should be for the target.
        var (wantAz, wantAlt) = hidden.SkyToMotor(Apparent(target));
        double az = sim.GetMotorDegrees(MountAxis.Azimuth), alt = sim.GetMotorDegrees(MountAxis.Altitude);
        return AngularSeparation(az, alt, wantAz, wantAlt);
    }

    [Theory]
    [InlineData(4.9, "below")]
    [InlineData(5, null)]
    [InlineData(45, null)]
    [InlineData(85, null)]
    [InlineData(85.1, "above")]
    [InlineData(90, "above")]
    public void GotoAltitudeLimits_Problem(double alt, string? expected)
    {
        var problem = GotoAltitudeLimits.Problem(alt, 5, 85);
        if (expected is null) Assert.Null(problem);
        else Assert.StartsWith(expected, problem);
    }

    [Theory]
    [InlineData(5, 85, true)]
    [InlineData(0, 90, true)]
    [InlineData(5, 95, false)]  // past the zenith
    [InlineData(50, 55, false)] // too narrow a range
    [InlineData(-20, 85, false)]
    public void GotoAltitudeLimits_Validate(double min, double max, bool ok) =>
        Assert.Equal(ok, GotoAltitudeLimits.Validate(min, max) is null);

    [Fact]
    public async Task Aux_AlignGotoAndTrack()
    {
        await using var sim = new AuxSimulator { GotoFastDegPerSec = 120, GotoSlowDegPerSec = 20 };
        sim.Start();
        var hidden = new HiddenMount(75, 1.2, -0.8, 1.5, 1);
        await using var mount = new AuxMount(new TcpTransport("127.0.0.1", sim.Port), () => Site);
        await mount.ConnectAsync(CancellationToken.None);
        Assert.Contains("7.11", mount.Description);

        await Assert.ThrowsAsync<InvalidOperationException>(() => mount.GotoAsync(SkyAt(45, 90), CancellationToken.None));

        foreach (var star in new[] { SkyAt(30, 50), SkyAt(60, 170), SkyAt(35, 290) })
        {
            PointSimulatorAt(sim, hidden, star);
            await mount.SyncAsync(star, CancellationToken.None);
        }
        Assert.Equal(3, mount.Alignment.Points.Count);

        // Altitude limits: too close to overhead, and too low, are both refused before anything moves.
        mount.MinGotoAltitudeDeg = 5;
        mount.MaxGotoAltitudeDeg = 80;
        var high = await Assert.ThrowsAsync<InvalidOperationException>(() => mount.GotoAsync(SkyAt(86, 200), CancellationToken.None));
        Assert.Contains("above", high.Message);
        var low = await Assert.ThrowsAsync<InvalidOperationException>(() => mount.GotoAsync(SkyAt(2, 200), CancellationToken.None));
        Assert.Contains("below", low.Message);
        Assert.False(mount.IsGotoInProgress);

        var target = SkyAt(50, 120);
        await mount.GotoAsync(target, CancellationToken.None);
        var deadline = DateTime.UtcNow.AddSeconds(30);
        while (mount.IsGotoInProgress && DateTime.UtcNow < deadline) await Task.Delay(100);
        Assert.False(mount.IsGotoInProgress);
        Assert.True(PointingError(sim, hidden, target) < 0.02, $"after goto: {PointingError(sim, hidden, target) * 60:0.00}'");

        var status = await mount.GetStatusAsync(CancellationToken.None);
        Assert.True(status.Position.SeparationTo(target) < 0.02);
        Assert.True(status.IsAligned);

        // Tracking keeps the target centred as the sky turns (~15"/s).
        await Task.Delay(4500);
        Assert.NotEqual(0, sim.GetGuideRateArcsecPerSec(MountAxis.Azimuth));
        double err = PointingError(sim, hidden, target);
        Assert.True(err < 0.01, $"while tracking: {err * 3600:0}\"");
    }

    [Fact]
    public async Task Aux_ManualSlewThenStopTracksNewPosition()
    {
        await using var sim = new AuxSimulator();
        sim.Start();
        await using var mount = new AuxMount(new TcpTransport("127.0.0.1", sim.Port), () => Site);
        await mount.ConnectAsync(CancellationToken.None);
        var hidden = new HiddenMount(0, 0, 0, 0, 1);
        var star = SkyAt(40, 100);
        PointSimulatorAt(sim, hidden, star);
        await mount.SyncAsync(star, CancellationToken.None);

        await mount.MoveAxisAsync(MountAxis.Azimuth, 9, CancellationToken.None);
        await Task.Delay(500);
        Assert.True(sim.IsMoving(MountAxis.Azimuth));
        Assert.True((await mount.GetStatusAsync(CancellationToken.None)).IsSlewing);
        await mount.MoveAxisAsync(MountAxis.Azimuth, 0, CancellationToken.None);
        Assert.False(sim.IsMoving(MountAxis.Azimuth));

        var stoppedAt = (await mount.GetStatusAsync(CancellationToken.None)).Position;
        Assert.True(stoppedAt.SeparationTo(star) > 1.0);
        await Task.Delay(3500);
        var later = (await mount.GetStatusAsync(CancellationToken.None)).Position;
        Assert.True(later.SeparationTo(stoppedAt) < 0.01, "should keep tracking the spot where the slew stopped");
    }

    [Fact]
    public async Task Aux_PointingCorrectionMovesTheTelescope()
    {
        await using var sim = new AuxSimulator { GotoSlowDegPerSec = 2 };
        sim.Start();
        await using var mount = new AuxMount(new TcpTransport("127.0.0.1", sim.Port), () => Site);
        await mount.ConnectAsync(CancellationToken.None);
        var hidden = new HiddenMount(0, 0, 0, 0, 1);
        var star = SkyAt(40, 100);
        PointSimulatorAt(sim, hidden, star);
        await mount.SyncAsync(star, CancellationToken.None);

        // While tracking: the tracking loop moves the telescope 30' up (relative to the star's own motion).
        await mount.SetPointingCorrectionAsync(30, 0, CancellationToken.None);
        await Task.Delay(6000); // tracking closes the gap over a few seconds
        var (_, altNow) = hidden.SkyToMotor(Apparent(star));
        double moved = sim.GetMotorDegrees(MountAxis.Altitude) - altNow;
        Assert.InRange(moved * 60, 27, 33);
        Assert.True((await mount.GetStatusAsync(CancellationToken.None)).Position.SeparationTo(star) < 0.05,
            "the model still says it is on the star");

        // Not tracking: a slow GoTo makes the move.
        await mount.SetTrackingAsync(false, CancellationToken.None);
        await mount.SetPointingCorrectionAsync(30, 60, CancellationToken.None);
        await Task.Delay(2000);
        double azMoved = Normalize180(sim.GetMotorDegrees(MountAxis.Azimuth) - hidden.SkyToMotor(Apparent(star)).az);
        Assert.InRange(azMoved * 60, 50, 70);
    }

    [Fact]
    public async Task NexStar_ConnectGotoSyncSlew()
    {
        await using var sim = new NexStarSimulator { GotoSeconds = 1 };
        sim.Start();
        await using var mount = new NexStarMount(new TcpTransport("127.0.0.1", sim.Port), () => Site);
        await mount.ConnectAsync(CancellationToken.None);
        Assert.Contains("v5.35", mount.Description);

        var target = new EquatorialCoordinates(10.1395, 11.967);
        await mount.GotoAsync(target, CancellationToken.None);
        Assert.True((await mount.GetStatusAsync(CancellationToken.None)).IsSlewing);
        await Task.Delay(1300);
        var status = await mount.GetStatusAsync(CancellationToken.None);
        Assert.False(status.IsSlewing);
        Assert.True(status.Position.SeparationTo(target) < 0.001);
        Assert.True(status.IsAligned);
        Assert.True(status.IsTracking);

        var sync = new EquatorialCoordinates(10.14, 11.97);
        await mount.SyncAsync(sync, CancellationToken.None);
        Assert.True(sim.LastSync!.Value.SeparationTo(sync) < 0.001);

        await mount.MoveAxisAsync(MountAxis.Altitude, -6, CancellationToken.None);
        Assert.Equal(-6, sim.AxisRates[1]);
        await mount.AbortAsync(CancellationToken.None);
        Assert.Equal(0, sim.AxisRates[1]);

        await mount.SetTrackingAsync(false, CancellationToken.None);
        Assert.Equal(0, sim.TrackingMode);
    }
}
