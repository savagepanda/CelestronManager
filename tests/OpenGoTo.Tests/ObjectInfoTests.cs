using OpenGoTo.Core.Catalog;
using OpenGoTo.Core.Info;

namespace OpenGoTo.Tests;

public class ObjectInfoTests
{
    private static readonly ObjectCatalog Catalog = ObjectCatalog.LoadEmbedded();

    private static InfoQuery For(string name) => InfoQuery.ForObject(Catalog.Find(name)!);

    [Fact]
    public void NamedStarTriesTheStarArticleThenItsDesignations()
    {
        var q = For("Castor");
        Assert.Equal(InfoSubject.Star, q.Subject);
        Assert.Equal("HR 2891", q.SimbadId);
        Assert.Equal(["Castor (star)", "Alpha Geminorum", "66 Geminorum", "Castor", "HR 2891"], q.Titles);
    }

    [Fact]
    public void UnnamedStarUsesItsBayerNameWithItsNumber()
    {
        var q = For("HR 1543"); // π3 Ori
        Assert.Equal("Pi3 Orionis", q.Titles[0]);
        Assert.Contains("1 Orionis", q.Titles);
    }

    [Fact]
    public void MessierObjectTriesMessierThenNgcThenName()
    {
        var q = For("M 42");
        Assert.Equal(InfoSubject.DeepSky, q.Subject);
        Assert.NotNull(q.Kind);
        Assert.Equal("Messier 42", q.Titles[0]);
        Assert.Contains("Orion Nebula", q.Titles);
    }

    [Fact]
    public void PlanetsAvoidDisambiguationPages()
    {
        Assert.Equal(["Mercury (planet)"], For("Mercury").Titles);
        Assert.Equal(["Moon"], For("Moon").Titles);
        Assert.Equal(InfoSubject.SolarSystem, For("Saturn").Subject);
    }

    [Theory]
    [InlineData("STARLINK-1234", "Starlink")]
    [InlineData("SL-16 R/B", "Zenit-2")]
    [InlineData("COSMOS 2251", "Kosmos 2251")]
    [InlineData("ISS (ZARYA)", "Zarya")]
    [InlineData("CSS (TIANHE)", "Tianhe")]
    [InlineData("NOAA 19", "NOAA 19")]
    public void SatelliteTitles(string name, string expected)
    {
        Assert.Contains(expected, InfoTitles.ForSatellite(name));
    }

    [Fact]
    public void DebrisHasNoArticle() => Assert.Empty(InfoTitles.ForSatellite("FENGYUN 1C DEB"));

    [Theory]
    [InlineData("Boeing 737-8H4", "Boeing 737-800")]
    [InlineData("Boeing 777-36N", "Boeing 777-300")]
    [InlineData("Airbus A320 214", "Airbus A320 214")]
    public void AircraftSearchDropsBoeingCustomerCodes(string model, string expected)
    {
        Assert.Equal(expected, InfoTitles.AircraftSearch(model));
    }

    [Fact]
    public void AircraftArticlePrefersMakerAndNumber()
    {
        Assert.Equal("Gulfstream G650/G700/G800",
            InfoTitles.PickAircraftArticle("Gulfstream Aerospace G650ER", ["Gulfstream V", "Gulfstream G650/G700/G800", "Gulfstream Peregrine"]));
        Assert.Equal("Embraer E-Jet family",
            InfoTitles.PickAircraftArticle("Embraer ERJ 175LR", ["Embraer E-Jet family", "Republic Airways"]));
        Assert.Null(InfoTitles.PickAircraftArticle("Boeing 737-8H4", ["List of Boeing customer codes"]));
        Assert.Null(InfoTitles.PickAircraftArticle("Boeing 777 323ER", ["Boeing 767", "List of Boeing customer codes"]));
        Assert.Equal("Airbus A320 family",
            InfoTitles.PickAircraftArticle("Airbus A320 214", ["List of accidents and incidents involving the Airbus A320 family", "Airbus A320 family"]));
    }

    [Theory]
    [InlineData("Boeing 777 323ER", "Boeing 777")]
    [InlineData("Bombardier CRJ 900 LR NG", "CRJ900")]
    [InlineData("Bombardier DHC-8 402 NG", "DHC-8")]
    [InlineData("Boeing 737NG 8CT/W", "Boeing 737")]
    [InlineData("Piper PA-28-140", "Piper PA-28")]
    [InlineData("Embraer EMB-175 SU", "Embraer EMB-175")]
    public void AircraftModelTitles(string model, string expected)
    {
        Assert.Contains(expected, InfoTitles.ForAircraftModel(model));
    }

    [Theory]
    [InlineData("A0V", "White main-sequence star")]
    [InlineData("G2V", "Yellow main-sequence star (like the Sun)")]
    [InlineData("M1-2Ia-ab", "Red supergiant")]
    [InlineData("M1-M2Ia-Iab", "Red supergiant")]
    [InlineData("A1.5IV+", "White subgiant")]
    [InlineData("K1.5III", "Orange giant")]
    [InlineData("B8IVn", "Blue-white subgiant")]
    [InlineData("DA2", null)]
    public void SpectralClassInWords(string spType, string? expected)
    {
        Assert.Equal(expected, InfoWords.SpectralClass(spType));
    }

    [Fact]
    public void DistanceFromParallax()
    {
        Assert.Equal("25 light-years", InfoWords.DistanceFromParallax(130.23, 0.36));
        Assert.Equal("4.4 light-years", InfoWords.DistanceFromParallax(742, 1.4));
        Assert.Null(InfoWords.DistanceFromParallax(1.0, 0.5)); // too uncertain
        Assert.Equal("550 light-years", InfoWords.DistanceFromParallax(5.95, 0.6));
    }

    [Fact]
    public void GalaxyDistanceFromRedshift()
    {
        var (motion, distance) = InfoWords.Velocity(-300, galaxy: true);
        Assert.Equal("Coming towards us at 300 km/s", motion);
        Assert.Null(distance);
        (motion, distance) = InfoWords.Velocity(1100 * 1.1 * 1.5, galaxy: true);
        Assert.Equal("Moving away at 1,815 km/s", motion);
        Assert.StartsWith("Roughly 85 million light-years", distance);
    }

    [Fact]
    public void ReadsSesame()
    {
        const string xml = """
            <?xml version="1.0" encoding="UTF-8"?>
            <Sesame><Target option="S"><name>HR 7001</name>
              <Resolver name="Sca=Simbad"><otype>dS*</otype><jradeg>279.23</jradeg>
                <Vel><v>-13.5</v><e>0.4</e></Vel><plx><v>130.23</v><e>0.36</e></plx>
                <spType>A0V</spType><oname>* alf Lyr</oname></Resolver></Target></Sesame>
            """;
        var s = ObjectInfoLookup.ParseSesame(xml)!.Value;
        Assert.Equal("* alf Lyr", s.MainId);
        Assert.Equal("A0V", s.SpType);
        Assert.Equal(130.23, s.Parallax);
        Assert.Equal(-13.5, s.Velocity);
        Assert.Null(ObjectInfoLookup.ParseSesame("""<Sesame><Target><name>nothing</name><INFO>*** Nothing found ***</INFO></Target></Sesame>"""));
    }

    [Fact]
    public void CleansPronunciationLeftovers()
    {
        Assert.Equal("Betelgeuse is a red supergiant.", ObjectInfoLookup.CleanExtract("Betelgeuse ( ; ) is a red supergiant."));
        Assert.Equal("Vega (α Lyrae) is bright.", ObjectInfoLookup.CleanExtract("Vega (; α Lyrae) is bright."));
        Assert.Equal("also named Tabit, is a star.", ObjectInfoLookup.CleanExtract("also named Tabit , is a star."));
    }
}
