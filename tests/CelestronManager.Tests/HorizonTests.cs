using CelestronManager.Core.Astronomy;
using CelestronManager.Core.Catalog;
using CelestronManager.Core.Horizon;
using CelestronManager.Core.Phone;

namespace CelestronManager.Tests;

public class HorizonProfileTests
{
    private static double?[] Blank() => new double?[HorizonProfile.Bins];

    [Fact]
    public void Empty_profile_is_a_flat_horizon()
    {
        Assert.True(HorizonProfile.Empty.IsEmpty);
        Assert.Equal(0, HorizonProfile.Empty.AltitudeAt(123.4));
        Assert.False(HorizonProfile.Empty.Hides(new HorizontalCoordinates(0.5, 10)));
    }

    [Fact]
    public void Interpolates_between_degrees_and_around_north()
    {
        var alt = Blank();
        alt[359] = 10;
        alt[0] = 20;
        alt[1] = 30;
        var h = new HorizonProfile(alt);
        Assert.Equal(25, h.AltitudeAt(0.5), 6);
        Assert.Equal(15, h.AltitudeAt(359.5), 6);
        Assert.Equal(15, h.AltitudeAt(-0.5), 6);
    }

    [Fact]
    public void Short_gaps_are_filled_and_long_ones_stay_clear()
    {
        var alt = Blank();
        alt[10] = 10;
        alt[14] = 30;  // 3-degree gap: filled
        alt[100] = 5;  // 85-degree gap before it: left unknown
        var h = new HorizonProfile(alt);
        Assert.Equal(20, h[12]!.Value, 6);
        Assert.Null(h[50]);
        Assert.Equal(0, h.AltitudeAt(50));
        Assert.Equal(6, h.KnownDegrees); // 10, the 3 filled in, 14 and 100
    }

    [Fact]
    public void Edges_of_a_traced_stretch_do_not_leak_far()
    {
        var alt = Blank();
        for (int i = 100; i <= 120; i++) alt[i] = 30;
        var h = new HorizonProfile(alt);
        Assert.Equal(30, h.AltitudeAt(120.4), 6);
        Assert.Equal(0, h.AltitudeAt(120.6));
        Assert.Equal(0, h.AltitudeAt(99.4));
    }

    [Fact]
    public void Points_are_binned_by_degree_and_averaged()
    {
        var h = HorizonProfile.FromPoints([new(10, 45.2), new(20, 44.8), new(5, 270)]);
        Assert.Equal(15, h[45]!.Value, 6);
        Assert.Equal(5, h[270]!.Value, 6);
        Assert.True(h.Hides(new HorizontalCoordinates(12, 45)));
        Assert.False(h.Hides(new HorizontalCoordinates(16, 45)));
    }

    [Fact]
    public void Values_are_clamped_and_bad_ones_ignored()
    {
        var alt = Blank();
        alt[0] = 120;
        alt[1] = double.NaN;
        alt[200] = -40;
        var h = new HorizonProfile(alt);
        Assert.Equal(HorizonProfile.MaxAltitudeDeg, h[0]);
        Assert.Null(h[1]);
        Assert.Equal(HorizonProfile.MinAltitudeDeg, h[200]);
        Assert.Throws<ArgumentException>(() => new HorizonProfile(new double?[10]));
    }

    [Fact]
    public void Newer_trace_replaces_only_the_directions_it_covers()
    {
        var a = Blank();
        var b = Blank();
        for (int i = 0; i < 100; i++) a[i] = 10;
        for (int i = 50; i < 150; i++) b[i] = 40;
        var merged = new HorizonProfile(a).MergedWith(new HorizonProfile(b));
        Assert.Equal(10, merged[20]);
        Assert.Equal(40, merged[70]);
        Assert.Equal(40, merged[140]);
        Assert.Null(merged[200]);
    }
}

public class HorizonStoreTests
{
    private static readonly ObserverLocation Garden = new(51.4800, -0.0100);

    private static HorizonProfile Wall(double alt)
    {
        var a = new double?[HorizonProfile.Bins];
        for (int i = 0; i < HorizonProfile.Bins; i++) a[i] = alt;
        return new HorizonProfile(a);
    }

    [Fact]
    public void Skyline_belongs_to_nearby_locations_only()
    {
        var store = HorizonStore.InMemory();
        store.Set(Garden, Wall(15), DateTime.UtcNow);
        Assert.Equal(15, store.Find(new ObserverLocation(51.4810, -0.0100)).AltitudeAt(0)); // about 110 m away
        Assert.True(store.Find(new ObserverLocation(51.52, -0.01)).IsEmpty);                // about 4 km away
    }

    [Fact]
    public void Setting_again_replaces_and_remove_forgets()
    {
        var store = HorizonStore.InMemory();
        store.Set(Garden, Wall(15), DateTime.UtcNow);
        store.Set(new ObserverLocation(51.4801, -0.0100), Wall(25), DateTime.UtcNow);
        Assert.Equal(25, store.Find(Garden).AltitudeAt(0));
        store.Remove(Garden);
        Assert.True(store.Find(Garden).IsEmpty);
        Assert.Null(store.UpdatedUtc(Garden));
    }

    [Fact]
    public void Saved_file_is_read_back()
    {
        string folder = Path.Combine(Path.GetTempPath(), "cm-horizon-" + Guid.NewGuid().ToString("N"));
        string path = Path.Combine(folder, "horizon.json");
        try
        {
            var when = new DateTime(2026, 12, 1, 20, 0, 0, DateTimeKind.Utc);
            HorizonStore.Load(path).Set(Garden, Wall(12.5), when);
            var again = HorizonStore.Load(path);
            Assert.Equal(12.5, again.Find(Garden).AltitudeAt(200));
            Assert.Equal(when, again.UpdatedUtc(Garden));

            File.WriteAllText(path, "not json");
            Assert.True(HorizonStore.Load(path).Find(Garden).IsEmpty);
        }
        finally
        {
            try { Directory.Delete(folder, true); } catch (IOException) { }
        }
    }
}

public class SkylinePlannerTests
{
    private static readonly ObjectCatalog Catalog = ObjectCatalog.LoadEmbedded();
    private static readonly ObserverLocation Site = new(51.48, 0.0);
    private static readonly DateTime When = new(2026, 1, 15, 22, 0, 0, DateTimeKind.Utc);

    private static HorizonProfile WallBetween(int fromAz, int toAz, double alt)
    {
        var a = new double?[HorizonProfile.Bins];
        for (int i = 0; i < HorizonProfile.Bins; i++) a[i] = 0;
        for (int i = fromAz; i <= toAz; i++) a[i] = alt;
        return new HorizonProfile(a);
    }

    [Fact]
    public void Objects_behind_the_skyline_are_left_out_of_tonight()
    {
        var options = new PlannerOptions { MinAltitudeDeg = 10, MagnitudeLimit = 6 };
        var flat = TonightPlanner.GetVisible(Catalog, Site, When, options);
        // A wall 60° high over the eastern half of the sky.
        var east = TonightPlanner.GetVisible(Catalog, Site, When, options with { Horizon = WallBetween(0, 180, 60) });
        Assert.Contains(flat, v => v.Horizontal.AzDeg is > 10 and < 170 && v.Horizontal.AltDeg < 55);
        Assert.DoesNotContain(east, v => v.Horizontal.AzDeg is > 1 and < 179 && v.Horizontal.AltDeg < 59);
        Assert.True(east.Count < flat.Count);
    }

    [Fact]
    public void Behind_skyline_is_reported_and_time_left_ends_at_the_trees()
    {
        var star = Catalog.Find("Betelgeuse")!;
        var flat = TonightPlanner.Evaluate(star, Site, When, 10);
        var hz = flat.Horizontal;
        Assert.InRange(hz.AltDeg, 30, 60);

        var hidden = TonightPlanner.Evaluate(star, Site, When, 10, WallBetween(0, 359, hz.AltDeg + 5));
        Assert.True(hidden.BehindSkyline);
        Assert.Equal(0, hidden.HoursUntilBelowLimit);

        // Trees only where it is going: it is visible now, but for less time than with a flat horizon.
        var low = TonightPlanner.Evaluate(star, Site, When, 10, WallBetween(0, 359, 1));
        Assert.False(low.BehindSkyline);
        Assert.NotNull(flat.HoursUntilBelowLimit);
        Assert.Equal(flat.HoursUntilBelowLimit!.Value, low.HoursUntilBelowLimit!.Value, 0.1);
        var trees = TonightPlanner.Evaluate(star, Site, When, 10, WallBetween(0, 359, 25));
        Assert.True(trees.HoursUntilBelowLimit < flat.HoursUntilBelowLimit);
    }

    [Fact]
    public void Alignment_stars_behind_the_skyline_are_not_offered()
    {
        var all = AlignmentStars.Candidates(Catalog, Site, When);
        var wall = WallBetween(0, 359, 50);
        var clear = AlignmentStars.Candidates(Catalog, Site, When, horizon: wall);
        Assert.True(clear.Count < all.Count);
        Assert.All(clear, c => Assert.True(c.Horizontal.AltDeg >= 50 + AlignmentStars.SkylineClearanceDeg));
    }

    [Fact]
    public void Phone_sky_carries_the_skyline()
    {
        var wall = WallBetween(90, 180, 30);
        var sky = PhoneSkyBuilder.Build(Catalog, Site, When, [], wall);
        Assert.NotNull(sky.Horizon);
        Assert.Equal(30, sky.Horizon![120]);
        Assert.Null(PhoneSkyBuilder.Build(Catalog, Site, When, []).Horizon);
        Assert.Null(sky.Sun); // 22:00 UTC in January: the Sun is down
    }
}
