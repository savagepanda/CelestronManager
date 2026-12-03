using CelestronManager.Core.Astronomy;
using CelestronManager.Core.Catalog;
using CelestronManager.Core.Satellites;
using CelestronManager.Core.Tracking;

namespace CelestronManager.Tests;

public class SatelliteBrightnessTests
{
    [Fact]
    public void PhaseFunction_IsOneFullyLitAndOneOverPiHalfLit()
    {
        Assert.Equal(1, SatelliteBrightness.PhaseFunction(0), 1e-12);
        Assert.Equal(1 / Math.PI, SatelliteBrightness.PhaseFunction(90), 1e-12);
        Assert.Equal(0, SatelliteBrightness.PhaseFunction(180), 1e-12);
    }

    [Fact]
    public void Magnitude_FollowsDistancePhaseAndAir()
    {
        // At the standard distance, fully lit, overhead: only the air (0.2 mag) is added.
        Assert.Equal(-2.3, SatelliteBrightness.Magnitude(-2.5, 1000, 0, 90), 0.01);
        // Twice as far: 1.5 mag fainter. Half lit: 1.24 mag fainter.
        Assert.Equal(-2.3 + 5 * Math.Log10(2), SatelliteBrightness.Magnitude(-2.5, 2000, 0, 90), 0.01);
        Assert.Equal(-2.3 + 2.5 * Math.Log10(Math.PI), SatelliteBrightness.Magnitude(-2.5, 1000, 90, 90), 0.01);
        // Low down it is seen through much more air.
        Assert.True(SatelliteBrightness.Magnitude(0, 1000, 0, 10) - SatelliteBrightness.Magnitude(0, 1000, 0, 90) > 0.8);
    }

    private const string Sample =
        "00001 d Desig...  Name.......... Mag.  Sz1 Sz2 Sz3 RCS Comments 69900\n" +
        "00127   61 15M    Trans 4A RkDbM                   .36\r\n" +
        "20580   90 37B    HST             1.5 13.3 4.3 0.0  29 occ flare to -4\n" +
        "25544   98 67A    ISS            -2.5              399\n" +
        "44235   19 29A    Starlink 31\n" +
        "A0002   26 160B   Starlink 37711  5.5\n";

    [Fact]
    public void Parse_ReadsTheQuicksatColumns()
    {
        var table = SatelliteMagnitudes.Parse(Sample);
        Assert.Equal(4, table.Count); // not the header, nor a line with neither magnitude nor size
        Assert.Equal(new SatelliteMagnitudes.Entry(-2.5, 399), table[25544]);
        Assert.Equal(new SatelliteMagnitudes.Entry(1.5, 29), table[20580]);
        Assert.Equal(new SatelliteMagnitudes.Entry(null, 0.36), table[127]);
        Assert.Equal(5.5, table[100002].Magnitude); // Alpha-5: A0002 is 100002
    }

    [Fact]
    public void For_UsesTheListThenTheSizeThenTheKind()
    {
        var table = SatelliteMagnitudes.Parse(Sample);
        Assert.Equal(new StandardMagnitude(-2.5, false), SatelliteMagnitudes.For(table, 25544, "ISS (ZARYA)"));
        var fromSize = SatelliteMagnitudes.For(table, 127, "TRANSIT 4A DEB");
        Assert.True(fromSize.Estimated);
        Assert.Equal(6.3 - 2.5 * Math.Log10(0.36), fromSize.Value, 1e-9);
        Assert.Equal(new StandardMagnitude(-1.0, true), SatelliteMagnitudes.For(table, 48274, "CSS (TIANHE)"));
        Assert.Equal(new StandardMagnitude(4.0, true), SatelliteMagnitudes.For(null, 1, "CZ-2C R/B"));
        Assert.Equal(new StandardMagnitude(5.0, true), SatelliteMagnitudes.For(null, 1, "SOMESAT"));
    }

    private static SatelliteTarget Iss() =>
        new(new Sgp4(Tle.Parse("ISS", SatelliteTests.Iss1, SatelliteTests.Iss2)), new ObserverLocation(40, -75));

    [Fact]
    public void PhaseAngle_IsWhatIsLeftOfTheSatellitesDistanceFromTheSun()
    {
        // With the Sun far away, the phase angle is 180° less how far the satellite looks from the Sun:
        // checks the frames against the Sun's own alt-az, worked out separately.
        var iss = Iss();
        var sun = new SolarSystemObject(SolarSystemBody.Sun);
        foreach (var utc in new[] { new DateTime(2024, 1, 1, 22, 55, 17, DateTimeKind.Utc), new DateTime(2024, 1, 2, 0, 32, 2, DateTimeKind.Utc) })
        {
            var look = iss.LookAt(utc)!.Value;
            double elongation = look.Horizontal.SeparationTo(sun.GetHorizontal(utc, iss.Site));
            Assert.Equal(180 - elongation, SatelliteBrightness.PhaseAngleDeg(iss, utc)!.Value, 0.1);
        }
    }

    [Fact]
    public void IssEveningPasses_AreAsBrightAsTheIssLooks()
    {
        // The evening passes at 40°N 75°W on 1 January 2024. At 22:52 UTC it is in sunlight all the way,
        // 30° high and 765 km away at best: the ISS looks about magnitude -2 to -3 on a pass like that.
        // At 00:29 it is seen for only a moment, low in the west (10°, ~1,700 km away), with its lit side
        // mostly turned away, before it goes into the Earth's shadow: much fainter.
        var iss = Iss();
        var from = new DateTime(2024, 1, 1, 12, 0, 0, DateTimeKind.Utc);
        var passes = SatellitePasses.Find(iss, from, from.AddDays(1), new FollowLimits(3, 10, 85), new StandardMagnitude(-2.5, false));
        var visible = passes.Where(p => p.IsVisible).ToList();
        Assert.Equal(2, visible.Count);
        Assert.InRange(visible[0].PeakMagnitude!.Value, -3.5, -1.5);
        Assert.InRange(visible[1].PeakMagnitude!.Value, 0.5, 3.5);
        Assert.All(passes.Where(p => !p.IsVisible), p => Assert.Null(p.PeakMagnitude));
        Assert.All(passes, p => Assert.False(p.MagnitudeEstimated));
    }
}
