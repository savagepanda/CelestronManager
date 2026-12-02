using CelestronManager.Core.Astronomy;
using CelestronManager.Core.Mount;
using CelestronManager.Core.Simulation;

namespace CelestronManager.Tests;

public class AscomTests
{
    private static readonly ObserverLocation Site = new(40, -75);
    private static readonly DateTime Now = new(2026, 12, 2, 3, 0, 0, DateTimeKind.Utc);

    private static async Task<(AlpacaSimulator sim, AscomMount mount, List<string> log)> ConnectAsync(Action<AlpacaSimulator>? setup = null)
    {
        var sim = new AlpacaSimulator { GotoSeconds = 0.5 };
        setup?.Invoke(sim);
        await sim.StartAsync();
        var mount = AscomMount.ForAlpaca("127.0.0.1", sim.Port, 0, () => Site, () => Now);
        var log = new List<string>();
        mount.Log += (_, msg) => { lock (log) log.Add(msg); };
        await mount.ConnectAsync(CancellationToken.None);
        return (sim, mount, log);
    }

    [Fact]
    public async Task Alpaca_ReportsPositionOfDate_FromJ2000Driver()
    {
        var (sim, mount, _) = await ConnectAsync();
        await using var _s = sim;
        await using var _m = mount;
        Assert.True(mount.IsConnected);
        Assert.True(mount.IsEquatorial);
        Assert.Contains("Alpaca simulator", mount.Description);

        var j2000 = new EquatorialCoordinates(5.5, 20);
        sim.Position = j2000;
        var status = await mount.GetStatusAsync(CancellationToken.None);
        var expected = Transforms.PrecessFromJ2000(j2000, Now);
        Assert.True(status.Position.SeparationTo(expected) < 1 / 3600.0 * 20, "within the sim's sidereal drift");
        Assert.True(status.Position.SeparationTo(j2000) > 0.2, "26 years of precession is about 0.36°");
        Assert.Contains("parked", status.AlignmentInfo);
    }

    [Fact]
    public async Task Alpaca_GotoUnparksTracksAndArrives()
    {
        var (sim, mount, log) = await ConnectAsync();
        await using var _s = sim;
        await using var _m = mount;
        Assert.True(sim.AtPark);

        var target = new EquatorialCoordinates(10.1395, 11.967); // of date
        await mount.GotoAsync(target, CancellationToken.None);
        Assert.False(sim.AtPark);
        Assert.True(sim.Tracking);
        Assert.Contains(log, l => l.Contains("Unparked"));
        Assert.True((await mount.GetStatusAsync(CancellationToken.None)).IsSlewing);

        await Task.Delay(800);
        var status = await mount.GetStatusAsync(CancellationToken.None);
        Assert.False(status.IsSlewing);
        Assert.True(status.IsTracking);
        Assert.True(status.Position.SeparationTo(target) < 1 / 3600.0, "back in coordinates of date");
        Assert.True(sim.Position.SeparationTo(Transforms.PrecessToJ2000(target, Now)) < 1 / 3600.0, "the driver got J2000");
    }

    [Fact]
    public async Task Alpaca_SyncSendsJ2000()
    {
        var (sim, mount, _) = await ConnectAsync(s => s.AtPark = false);
        await using var _s = sim;
        await using var _m = mount;

        var actual = new EquatorialCoordinates(18.6156, 38.7837);
        await mount.SyncAsync(actual, CancellationToken.None);
        Assert.True(sim.LastSync!.Value.SeparationTo(Transforms.PrecessToJ2000(actual, Now)) < 1 / 3600.0);
    }

    [Fact]
    public async Task Alpaca_MoveAxisUsesAllowedRates()
    {
        var (sim, mount, _) = await ConnectAsync(s => { s.AtPark = false; s.MaxAxisRate = 3; });
        await using var _s = sim;
        await using var _m = mount;

        await mount.MoveAxisAsync(MountAxis.Azimuth, 9, CancellationToken.None); // 4 °/s wanted, 3 allowed
        Assert.Equal(3, sim.AxisRates[0], 6);
        await mount.MoveAxisAsync(MountAxis.Altitude, -7, CancellationToken.None);
        Assert.Equal(-1, sim.AxisRates[1], 6);
        Assert.True((await mount.GetStatusAsync(CancellationToken.None)).IsSlewing);

        await mount.AbortAsync(CancellationToken.None);
        Assert.Equal(0, sim.AxisRates[0]);
        Assert.Equal(0, sim.AxisRates[1]);
        Assert.False((await mount.GetStatusAsync(CancellationToken.None)).IsSlewing);
    }

    [Fact]
    public async Task Alpaca_TrackingAndRefusals()
    {
        var (sim, mount, _) = await ConnectAsync(s => s.AtPark = false);
        await using var _s = sim;
        await using var _m = mount;

        await mount.SetTrackingAsync(true, CancellationToken.None);
        Assert.True(sim.Tracking);
        await mount.SetTrackingAsync(false, CancellationToken.None);
        Assert.False(sim.Tracking);

        // A driver's refusal comes back as InvalidOperationException (shown to the user), with its reason.
        sim.RefuseSlews = "Below the horizon limit";
        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => mount.GotoAsync(new(1, 2), CancellationToken.None));
        Assert.Contains("Below the horizon limit", refused.Message);

        var (sim2, mount2, _) = await ConnectAsync(s => s.CanUnpark = false); // starts parked
        await using var _s2 = sim2;
        await using var _m2 = mount2;
        refused = await Assert.ThrowsAsync<InvalidOperationException>(() => mount2.GotoAsync(new(1, 2), CancellationToken.None));
        Assert.Contains("parked", refused.Message);
    }

    [Fact]
    public async Task Alpaca_AltAzTopocentricDriver()
    {
        var (sim, mount, _) = await ConnectAsync(s => { s.AlignmentMode = 0; s.EquatorialSystem = 1; s.AtPark = false; });
        await using var _s = sim;
        await using var _m = mount;
        Assert.False(mount.IsEquatorial);

        var target = new EquatorialCoordinates(3.79, 24.1);
        await mount.GotoAsync(target, CancellationToken.None);
        await Task.Delay(800);
        Assert.True(sim.Position.SeparationTo(target) < 1 / 3600.0, "no conversion for coordinates of date");
    }

    [Fact]
    public async Task Alpaca_LostServerIsAnIOException()
    {
        var (sim, mount, _) = await ConnectAsync();
        await using var _m = mount;
        await sim.DisposeAsync();
        var ex = await Assert.ThrowsAnyAsync<Exception>(() => mount.GetStatusAsync(CancellationToken.None));
        Assert.True(ex is IOException or TimeoutException or InvalidOperationException, ex.GetType().Name);
    }

    [Theory]
    [InlineData(4, 4)]          // no limits listed
    [InlineData(0.0084, 0.0084)]
    public void PickRate_NoRanges(double wanted, double expected) => Assert.Equal(expected, AscomMount.PickRate([], wanted));

    [Fact]
    public void PickRate_NearestAllowed()
    {
        (double, double)[] ranges = [(0.002, 0.002), (0.004, 0.004), (0.5, 0.5), (1.5, 1.5)];
        Assert.Equal(0.004, AscomMount.PickRate(ranges, 0.0084)); // 2x sidereal -> the 1x rate is the closest one
        Assert.Equal(1.5, AscomMount.PickRate(ranges, 4));
        Assert.Equal(0.5, AscomMount.PickRate(ranges, 0.3));
        Assert.Equal(0.3, AscomMount.PickRate([(0, 3)], 0.3));
        Assert.Equal(0.002, AscomMount.PickRate([(0, 0), (0.002, 0.002)], 0.0084)); // a zero-only range is useless
    }

    [Theory]
    [InlineData(22, 0, 1)] // Evolution, tracking off: alt-az
    [InlineData(20, 0, 2)] // AVX in the northern hemisphere: EQ north
    [InlineData(22, 3, 3)] // whatever the hand controller was already doing wins
    public async Task NexStar_TrackingModeFollowsMount(byte model, byte modeAtConnect, byte expected)
    {
        await using var sim = new NexStarSimulator { Model = model, TrackingMode = modeAtConnect };
        sim.Start();
        await using var mount = new NexStarMount(new TcpTransport("127.0.0.1", sim.Port), () => Site);
        await mount.ConnectAsync(CancellationToken.None);
        Assert.Equal(expected is 2 or 3, mount.IsEquatorial);
        await mount.SetTrackingAsync(false, CancellationToken.None);
        Assert.Equal(0, sim.TrackingMode);
        await mount.SetTrackingAsync(true, CancellationToken.None);
        Assert.Equal(expected, sim.TrackingMode);
    }
}
