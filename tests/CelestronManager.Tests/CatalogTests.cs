using CelestronManager.Core.Astronomy;
using CelestronManager.Core.Catalog;

namespace CelestronManager.Tests;

public class CatalogTests
{
    private static readonly ObjectCatalog Catalog = ObjectCatalog.LoadEmbedded();

    [Fact]
    public void ContainsAllMessierObjects()
    {
        for (int i = 1; i <= 110; i++)
            Assert.NotNull(Catalog.Find($"M {i}"));
    }

    [Theory]
    [InlineData("m31", "M 31")]
    [InlineData("M031", "M 31")]
    [InlineData("ngc 224", "M 31")]
    [InlineData("Andromeda Galaxy", "M 31")]
    [InlineData("sirius", "HR 2491")]
    [InlineData("Polaris", "HR 424")]
    [InlineData("jupiter", "Jupiter")]
    [InlineData("NGC 7000", "NGC 7000")]
    public void Find(string query, string expectedId)
    {
        Assert.Equal(expectedId, Catalog.Find(query)?.Id);
    }

    [Fact]
    public void Search_ExactMatchFirst()
    {
        Assert.Equal("M 1", Catalog.Search("M1")[0].Id);
        Assert.Equal("M 13", Catalog.Search("m 13")[0].Id);
        Assert.Contains(Catalog.Search("orion"), o => o.Id == "M 42");
    }

    [Fact]
    public void SiriusCoordinates()
    {
        var sirius = (FixedObject)Catalog.Find("Sirius")!;
        Assert.Equal(6.7525, sirius.J2000.RaHours, 3);
        Assert.Equal(-16.716, sirius.J2000.DecDeg, 2);
        Assert.Equal(-1.46, sirius.Magnitude!.Value, 2);
    }

    [Fact]
    public void Planner_ReturnsOnlyObjectsAboveLimit_SortedByAltitude()
    {
        var site = new ObserverLocation(40, -75);
        var utc = new DateTime(2026, 12, 2, 3, 0, 0, DateTimeKind.Utc); // evening in the eastern US
        var list = TonightPlanner.GetVisible(Catalog, site, utc, new PlannerOptions { MinAltitudeDeg = 25, MagnitudeLimit = 9 });

        Assert.NotEmpty(list);
        Assert.All(list, v => Assert.True(v.Horizontal.AltDeg >= 25));
        Assert.All(list, v => Assert.True(v.Magnitude <= 9));
        for (int i = 1; i < list.Count; i++)
            Assert.True(list[i - 1].Horizontal.AltDeg >= list[i].Horizontal.AltDeg);

        // Polaris is circumpolar at latitude 40.
        var polaris = list.Single(v => v.Object.Name == "Polaris");
        Assert.Null(polaris.HoursUntilBelowLimit);
        // M 31 is high in the early evening in December.
        Assert.Contains(list, v => v.Object.Id == "M 31");
    }

    [Fact]
    public void Planner_MessierOnlyFilter()
    {
        var list = TonightPlanner.GetVisible(Catalog, new ObserverLocation(40, -75),
            new DateTime(2026, 12, 2, 3, 0, 0, DateTimeKind.Utc),
            new PlannerOptions { MinAltitudeDeg = 0, MagnitudeLimit = 20, MessierOnly = true });
        Assert.All(list, v => Assert.True(v.Object.IsMessier));
        Assert.InRange(list.Count, 20, 110);
    }

    [Fact]
    public void Constellations_AllEightyEightWithFigures()
    {
        var all = Constellations.All;
        // 88 constellations; Serpens is one constellation with two labels (Caput and Cauda).
        Assert.Equal(88, all.Count);
        Assert.Equal(2, all.Single(c => c.Abbreviation == "Ser").Labels.Count);
        Assert.All(all, c => Assert.NotEmpty(c.Lines));

        // Orion's figure runs through Betelgeuse (RA 5h55m, Dec +7.4).
        var orion = all.Single(c => c.Abbreviation == "Ori");
        Assert.Equal("Orion", orion.Name);
        Assert.Contains(orion.Lines.SelectMany(l => l),
            p => Math.Abs(p.RaHours - 5.919) < 0.01 && Math.Abs(p.DecDeg - 7.407) < 0.05);
        Assert.All(all.SelectMany(c => c.Lines).SelectMany(l => l), p =>
        {
            Assert.InRange(p.RaHours, 0, 24);
            Assert.InRange(p.DecDeg, -90, 90);
        });
    }
}
