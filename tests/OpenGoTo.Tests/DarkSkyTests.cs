using OpenGoTo.Core.Astronomy;
using OpenGoTo.Core.Catalog;
using OpenGoTo.Core.DarkSky;
using OpenGoTo.Core.Phone;
using OpenGoTo.Core.Session;

namespace OpenGoTo.Tests;

public class DarkSkyTests
{
    [Fact]
    public void Units_NaturalSkyIs22AndConversionsRoundTrip()
    {
        Assert.Equal(22.0, SkyBrightness.McdToSqm(SkyBrightness.NaturalMcd), 0.01);
        Assert.Equal(18.5, SkyBrightness.McdToSqm(SkyBrightness.SqmToMcd(18.5)), 1e-9);
        // Doubling the light brightens the sky by 0.75 magnitudes.
        Assert.Equal(22.0 - 2.5 * Math.Log10(2), SkyBrightness.SqmWithArtificial(SkyBrightness.NaturalMcd), 0.01);
    }

    [Theory]
    [InlineData(22.0, 1)]
    [InlineData(21.95, 2)]
    [InlineData(21.8, 3)]
    [InlineData(21.0, 4)]
    [InlineData(20.0, 5)]
    [InlineData(19.2, 6)]
    [InlineData(18.6, 7)]
    [InlineData(18.0, 8)]
    [InlineData(17.0, 9)]
    public void Bortle_FollowsTheUsualSqmScale(double sqm, int bortle)
    {
        Assert.Equal(bortle, SkyBrightness.BortleFromSqm(sqm));
        Assert.Equal(bortle, SkyBrightness.BortleFromSqm(SkyBrightness.SqmForBortle(bortle)));
    }

    [Fact]
    public void Limits_EyeAndTelescopeReachWhatObserversReport()
    {
        // A pristine sky shows stars to about 6.6, a city sky to about 4.
        Assert.InRange(SkyBrightness.NakedEyeLimit(22.0), 6.4, 6.8);
        Assert.InRange(SkyBrightness.NakedEyeLimit(18.0), 3.7, 4.3);
        foreach (double nelm in new[] { 3.5, 4.5, 5.5, 6.5 })
            Assert.Equal(nelm, SkyBrightness.NakedEyeLimit(SkyBrightness.SqmFromNakedEyeLimit(nelm)), 0.01);
        // An 8-inch reaches about 14 under a dark sky, and a magnitude less with half the aperture... and each step
        // of 2.5 in aperture is 2 magnitudes.
        Assert.InRange(SkyBrightness.TelescopeLimit(21.8, 203), 13.8, 14.8);
        Assert.Equal(5 * Math.Log10(2.5), SkyBrightness.TelescopeLimit(20, 250) - SkyBrightness.TelescopeLimit(20, 100), 1e-9);
    }

    [Fact]
    public void Moonlight_FullMoonBrightensADarkSkyToAbout18()
    {
        double withMoon = SkyBrightness.McdToSqm(SkyBrightness.SqmToMcd(21.8) + SkyBrightness.MoonMcd(45, 1, 60, 45));
        Assert.InRange(withMoon, 17.5, 18.8);
        // A half moon is much fainter than a full one (the phase effect), the sky far from it darker, and a set Moon adds nothing.
        Assert.True(SkyBrightness.MoonMcd(45, 0.5, 60, 45) < SkyBrightness.MoonMcd(45, 1, 60, 45) / 4);
        Assert.True(SkyBrightness.MoonMcd(45, 1, 120, 45) < SkyBrightness.MoonMcd(45, 1, 20, 45));
        Assert.Equal(0, SkyBrightness.MoonMcd(-5, 1, 60, 45));
    }

    [Fact]
    public void Twilight_FadesToNothingBy24Degrees()
    {
        Assert.Equal(12, SkyBrightness.McdToSqm(SkyBrightness.TwilightMcd(-6)), 0.01);
        Assert.True(SkyBrightness.TwilightMcd(-12) > SkyBrightness.NaturalMcd * 10);
        Assert.True(SkyBrightness.TwilightMcd(-18) < SkyBrightness.NaturalMcd);
        Assert.Equal(0, SkyBrightness.TwilightMcd(-25));
    }

    [Theory]
    [InlineData(40.758, -73.985, 9, 9)]    // Times Square
    [InlineData(51.507, -0.128, 8, 9)]     // central London
    [InlineData(41.663, -77.823, 1, 2)]    // Cherry Springs State Park, Pennsylvania
    [InlineData(36.23, -116.77, 1, 2)]     // Death Valley, Badwater Basin
    [InlineData(36.46, -116.87, 2, 4)]     // Furnace Creek resort, lit, in the middle of Death Valley
    [InlineData(30.0, -40.0, 1, 1)]        // mid-Atlantic
    [InlineData(65.0, 179.999, 1, 1)]      // across the date line
    [InlineData(65.0, -180.0, 1, 1)]
    public void Atlas_KnowsCitiesFromDarkSites(double lat, double lon, int brightest, int darkest)
    {
        var sky = SiteSky.For(new ObserverLocation(lat, lon), null, SkySource.Manual);
        Assert.Equal(SkySource.Atlas, sky.Source);
        Assert.InRange(sky.Bortle, brightest, darkest);
    }

    [Theory]
    [InlineData(40.80, -74.10, -73.90)]   // across Manhattan and the Hudson to the Palisades
    [InlineData(36.13, -115.40, -115.00)] // from Red Rock Canyon across the Las Vegas Strip
    public void Atlas_HasNoStepsWhereTheDetailedCellsMeetTheCoarseOnes(double lat, double west, double east)
    {
        // Every 50 m: the sky changes smoothly, with no jump where the map changes from 2' to 30" cells.
        double previous = double.NaN, biggest = 0;
        for (double lon = west; lon <= east; lon += 0.0005)
        {
            double sqm = SkyBrightness.SqmWithArtificial(SkyglowAtlas.Default!.ArtificialMcd(lat, lon)!.Value);
            if (!double.IsNaN(previous)) biggest = Math.Max(biggest, Math.Abs(sqm - previous));
            previous = sqm;
        }
        Assert.True(biggest < 0.1, $"The sky jumped by {biggest:0.00} mag between points 50 m apart");
    }

    [Fact]
    public void Atlas_SouthOf60IsUnknownAndAnOverrideWins()
    {
        var antarctica = SiteSky.For(new ObserverLocation(-75, 0), null, SkySource.Manual);
        Assert.Equal(SkySource.Assumed, antarctica.Source);
        Assert.Null(SkyglowAtlas.Default!.ArtificialMcd(-75, 0));

        var counted = SiteSky.For(new ObserverLocation(40.758, -73.985), 19.1, SkySource.StarCount);
        Assert.Equal(new SiteSky(19.1, SkySource.StarCount), counted);
        Assert.Contains("star count", counted.Describe());
    }

    private static Visibility Rate(ObjectKind kind, double mag, double size, int bortle, double apertureMm = 203) =>
        ObjectVisibility.Rate(kind, mag, size, new HorizontalCoordinates(60, 180),
            SkyConditions.Moonless(new SiteSky(SkyBrightness.SqmForBortle(bortle), SkySource.Manual)), apertureMm)!.Level;

    [Fact]
    public void Visibility_MatchesWhatAnEightInchShowsUnderDifferentSkies()
    {
        // M 101: a faint face-on galaxy, lovely from a dark site, lost from a city.
        Assert.Equal(Visibility.Easy, Rate(ObjectKind.Galaxy, 7.9, 24, 2));
        Assert.Equal(Visibility.Unlikely, Rate(ObjectKind.Galaxy, 7.9, 24, 8));
        // M 57 and M 13 are small and bright: fine from a suburb.
        Assert.True(Rate(ObjectKind.PlanetaryNebula, 8.8, 1.3, 6) <= Visibility.Good);
        Assert.True(Rate(ObjectKind.GlobularCluster, 5.8, 16.5, 6) <= Visibility.Good);
        // M 31 and M 42 have bright centres that show even from a city.
        Assert.True(Rate(ObjectKind.Galaxy, 3.4, 178, 8) <= Visibility.Good);
        Assert.True(Rate(ObjectKind.ClusterNebula, 4.0, 90, 8) <= Visibility.Good);
        // The North America Nebula is an even glow: a dark-sky object.
        Assert.True(Rate(ObjectKind.Nebula, 4.0, 120, 2) <= Visibility.Good);
        Assert.Equal(Visibility.Unlikely, Rate(ObjectKind.Nebula, 4.0, 120, 7));
        // The Pleiades and the planets are easy anywhere.
        Assert.Equal(Visibility.Easy, Rate(ObjectKind.OpenCluster, 1.2, 150, 9));
        Assert.Equal(Visibility.Easy, Rate(ObjectKind.Planet, 7.8, 0.04, 9));
    }

    [Fact]
    public void Visibility_SmallerTelescopesMoonAndAltitudeMakeThingsHarder()
    {
        Assert.True(Rate(ObjectKind.Galaxy, 7.9, 24, 4, 60) > Rate(ObjectKind.Galaxy, 7.9, 24, 4, 300));

        var site = new SiteSky(21.5, SkySource.Manual);
        var dark = SkyConditions.Moonless(site);
        var high = ObjectVisibility.Rate(ObjectKind.Galaxy, 8.4, 11, new HorizontalCoordinates(70, 180), dark, 203)!;
        var low = ObjectVisibility.Rate(ObjectKind.Galaxy, 8.4, 11, new HorizontalCoordinates(15, 180), dark, 203)!;
        Assert.True(low.Margin < high.Margin);

        // 2026-01-03 05:00 UTC: a full Moon high over the US east coast.
        var moonlit = SkyConditions.At(site, new ObserverLocation(40, -75), new DateTime(2026, 1, 3, 5, 0, 0, DateTimeKind.Utc));
        Assert.True(moonlit.MoonUp);
        Assert.True(moonlit.ZenithSqm < 19.5);
        var withMoon = ObjectVisibility.Rate(ObjectKind.Galaxy, 8.4, 11, moonlit.Moon with { AltDeg = Math.Max(moonlit.Moon.AltDeg - 30, 30) }, moonlit, 203)!;
        Assert.True(withMoon.Margin < high.Margin - 1);

        Assert.Null(ObjectVisibility.Rate(ObjectKind.Galaxy, null, 10, new HorizontalCoordinates(50, 0), dark, 203));
        Assert.Null(ObjectVisibility.Rate(ObjectKind.Sun, -26.7, 32, new HorizontalCoordinates(50, 0), dark, 203));
    }

    [Fact]
    public void DarknessTest_DrawsAFieldHighUpAndTurnsTheCountIntoAnSqm()
    {
        // Late on the night of a new moon, from the US east coast.
        var site = new ObserverLocation(40, -75);
        var utc = new DateTime(2025, 1, 29, 5, 0, 0, DateTimeKind.Utc);
        var chart = DarknessTest.Build(site, utc);

        Assert.True(chart.AltDeg > 45, $"{chart.Field} is only {chart.AltDeg}° up");
        Assert.Equal("", chart.Warning);
        Assert.NotEmpty(chart.Lines);
        // Each chart shows more stars than the one before.
        var counts = chart.Levels.Select(l => chart.Stars.Count(s => s.Magnitude <= l && s.X * s.X + s.Y * s.Y <= 1)).ToList();
        Assert.True(counts.Last() > 40 && counts.Last() > 4 * counts.First());
        Assert.Equal(counts.OrderBy(c => c), counts);

        var field = new HorizontalCoordinates(chart.AltDeg, chart.AzDeg);
        Assert.InRange(DarknessTest.SqmFromCount(6.5, field, site, utc), 21.5, 22.0);
        Assert.InRange(DarknessTest.SqmFromCount(4.0, field, site, utc), 17.6, 18.5);
    }

    [Fact]
    public void DarknessTest_TakesTheMoonOut()
    {
        var site = new ObserverLocation(40, -75);
        var fullMoon = new DateTime(2026, 1, 3, 5, 0, 0, DateTimeKind.Utc);
        var chart = DarknessTest.Build(site, fullMoon);
        Assert.Contains("Moon", chart.Warning);
        // Seeing only to magnitude 4.5 under a full Moon means a darker sky without it.
        var field = new HorizontalCoordinates(chart.AltDeg, chart.AzDeg);
        Assert.True(DarknessTest.SqmFromCount(4.5, field, site, fullMoon) > SkyBrightness.SqmFromNakedEyeLimit(4.5) + 0.3);
    }

    private static AppSettings SessionSettings() => new()
    {
        ReadOnly = true,
        FolderPath = Path.Combine(Path.GetTempPath(), "opengoto-tests"),
        WeatherEnabled = false,
        SatellitesEnabled = false,
        PhoneEnabled = false,
        LocationConfirmed = true,
        LatitudeDeg = 40.758, // Times Square: a Bortle 9 sky in the atlas
        LongitudeDeg = -73.985,
        Connection = ConnectionKind.SimulatorAux,
    };

    [Fact]
    public async Task Session_RatesTonightForTheSkyAndTakesASkySetByHandOrCounted()
    {
        using var context = new SessionContext();
        var session = await context.InvokeAsync(() => new TelescopeSession(SessionSettings(), new FixedAnswerPrompt(true)));
        try
        {
            await context.InvokeAsync(() =>
            {
                Assert.True(session.PlannerAutoLimit);
                Assert.Equal(SkySource.Atlas, session.SiteSky.Source);
                Assert.Equal(9, session.SiteSky.Bortle);
                Assert.Contains("Bortle 9", session.SkyQualityText);
                Assert.Contains("should show", session.TonightSummary);
                Assert.All(session.Tonight, r => Assert.NotEqual("Unlikely", r.Visibility));
                // Easiest first.
                Assert.Equal(session.Tonight.Select(r => r.VisibilityRank).OrderBy(r => r), session.Tonight.Select(r => r.VisibilityRank));
                int city = session.Tonight.Count;

                // A dark sky typed in as a Bortle class shows far more.
                var watch = System.Diagnostics.Stopwatch.StartNew();
                session.SkyInputText = "2";
                Assert.True(watch.ElapsedMilliseconds < 3000, $"Refreshing took {watch.ElapsedMilliseconds} ms");
                Assert.Equal(new SiteSky(SkyBrightness.SqmForBortle(2), SkySource.Manual), session.SiteSky);
                Assert.Equal("21.94", session.SkyInputText);
                Assert.True(session.Tonight.Count > city, $"{session.Tonight.Count} at Bortle 2, {city} at Bortle 9");

                // Nonsense is refused and the sky kept.
                session.SkyInputText = "12";
                Assert.Equal(2, session.SiteSky.Bortle);

                // A sky set here does not follow you 100 km away, but comes back when you return.
                session.SetLocation(41.663, -77.823);
                Assert.Equal(SkySource.Atlas, session.SiteSky.Source);
                session.SetLocation(40.758, -73.985);
                Assert.Equal(SkySource.Manual, session.SiteSky.Source);

                // A star count from the phone replaces it; the atlas can be had back.
                var counted = session.ApplyStarCount(5.0, new HorizontalCoordinates(70, 180));
                Assert.Equal(SkySource.StarCount, counted.Source);
                Assert.InRange(counted.Sqm, 18.5, 20.5);
                session.UseAtlasSkyCommand.Execute(null);
                Assert.Equal(SkySource.Atlas, session.SiteSky.Source);
                Assert.Equal("", session.SkyInputText);

                // The magnitude limit again, when asked for.
                session.PlannerAutoLimit = false;
                Assert.Contains("brighter than magnitude", session.TonightSummary);
                return true;
            });
        }
        finally
        {
            await context.InvokeAsync(session.ShutdownAsync);
        }
    }
}
