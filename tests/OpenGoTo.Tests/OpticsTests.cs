using OpenGoTo.Core.Aircraft;
using OpenGoTo.Core.Catalog;
using OpenGoTo.Core.Optics;
using OpenGoTo.Core.Satellites;

namespace OpenGoTo.Tests;

public class OpticsTests
{
    // An 8-inch f/10 SCT with a typical set of eyepieces.
    private static readonly TelescopeOptics C8 = new(203, 2032,
        [new(32, 52), new(25, 50), new(12, 60), new(6, 82, "Nagler")]);

    [Fact]
    public void ParseList_ReadsFocalLengthFieldAndName()
    {
        var list = Eyepiece.ParseList("25 mm 50° Plössl, 9 52\n6mm 82deg; junk, 200", out var problems);
        Assert.Equal([new Eyepiece(25, 50, "Plössl"), new Eyepiece(9, 52), new Eyepiece(6, 82)], list);
        Assert.Equal(["junk", "200"], problems);
        Assert.Equal(new Eyepiece(40, Eyepiece.DefaultApparentFieldDeg), Eyepiece.ParseList("40", out _).Single());
        Assert.Equal("25 mm 50° Plössl, 9 mm 52°", Eyepiece.FormatList(list.Take(2)));
    }

    [Fact]
    public void View_GivesMagnificationFieldAndExitPupil()
    {
        var v = C8.View(new Eyepiece(25, 50));
        Assert.Equal(81.28, v.Magnification, 0.01);
        Assert.Equal(50 / 81.28, v.TrueFieldDeg, 1e-3);
        Assert.Equal(2.5, v.ExitPupilMm, 0.01);
        Assert.Equal(350, C8.MaxUsefulMagnification);
    }

    [Fact]
    public void ForObject_FitsTheObjectAndSuitsItsKind()
    {
        // The Ring Nebula is small and bright: the 12 mm (169×, exit pupil 1.2 mm).
        Assert.Equal(12, EyepieceAdvisor.ForObject(C8, ObjectKind.PlanetaryNebula, 1.27).Best!.Eyepiece.FocalLengthMm);
        // Jupiter: as much power as is useful, the 6 mm (339×).
        Assert.Equal(6, EyepieceAdvisor.ForObject(C8, ObjectKind.Planet, 0.75).Best!.Eyepiece.FocalLengthMm);
        // A star: the lowest power, to centre it.
        Assert.Equal(32, EyepieceAdvisor.ForObject(C8, ObjectKind.Star, null).Best!.Eyepiece.FocalLengthMm);
        // A 40′ open cluster only fits the 32 mm's 49′ field.
        Assert.Equal(32, EyepieceAdvisor.ForObject(C8, ObjectKind.OpenCluster, 38).Best!.Eyepiece.FocalLengthMm);
        // M 31 is bigger than any field: the widest, and say so.
        var m31 = EyepieceAdvisor.ForObject(C8, ObjectKind.Galaxy, 177.8);
        Assert.Equal(32, m31.Best!.Eyepiece.FocalLengthMm);
        Assert.Contains("wider than this field", m31.Text);
    }

    [Fact]
    public void ForObject_WarnsAboutTheSunAndAsksForEyepieces()
    {
        var sun = EyepieceAdvisor.ForObject(C8, ObjectKind.Sun, 32);
        Assert.Null(sun.Best);
        Assert.Contains("solar filter", sun.Text);
        Assert.Equal(EyepieceAdvisor.NoEyepieces, EyepieceAdvisor.ForObject(C8 with { Eyepieces = [] }, ObjectKind.Galaxy, 3).Text);
    }

    [Fact]
    public void ForMover_FindsWideThenGoesAsHighAsTheFieldAllows()
    {
        // The ISS 420 km up, moving 0.9°/s: it needs about 0.5° of field, so the 25 mm (0.62°), not the 12 mm (0.35°).
        var iss = EyepieceAdvisor.ForMover(C8, 109, 420, 0.9, aircraft: false);
        Assert.Equal(25, iss.Best!.Eyepiece.FocalLengthMm);
        Assert.StartsWith("Find it with the 32 mm", iss.Text);
        Assert.Contains("54″ across", iss.Text);

        // An airliner 10 km away at 0.5°/s needs more than the widest field.
        var plane = EyepieceAdvisor.ForMover(C8, 35.8, 10, 0.5, aircraft: true);
        Assert.Equal(32, plane.Best!.Eyepiece.FocalLengthMm);
        Assert.StartsWith("Hard to keep in view", plane.Text);
    }

    [Fact]
    public void Sizes_ComeFromTheCatalogueAndTheSolarSystem()
    {
        var catalog = ObjectCatalog.LoadEmbedded();
        Assert.Equal(177.83, catalog.Find("M 31")!.GetSizeArcmin(DateTime.UtcNow)!.Value, 0.01);
        Assert.Null(catalog.Find("Vega")!.GetSizeArcmin(DateTime.UtcNow));
        var when = new DateTime(2025, 1, 10, 0, 0, 0, DateTimeKind.Utc); // Jupiter near opposition
        Assert.InRange(catalog.Find("Moon")!.GetSizeArcmin(when)!.Value, 29, 34);
        Assert.InRange(catalog.Find("Jupiter")!.GetSizeArcmin(when)!.Value * 60, 44, 48);
    }

    [Fact]
    public void Sizes_OfSatellitesAndAircraft()
    {
        Assert.Equal(109, SatelliteMagnitudes.SizeFor(null, 25544, "ISS (ZARYA)"));
        Assert.Null(SatelliteMagnitudes.SizeFor(null, 1, "SOMESAT"));
        Assert.Equal(35.8, AircraftSizes.WingspanM("A320"));
        Assert.Equal(35.9, AircraftSizes.WingspanM("B38M"));
        Assert.Equal(64.8, AircraftSizes.WingspanM("b77w"));
        Assert.Equal(11.0, AircraftSizes.WingspanM("C172")); // not the C-17
        Assert.Null(AircraftSizes.WingspanM("ZZZZ"));
        Assert.Null(AircraftSizes.WingspanM(null));
    }
}
