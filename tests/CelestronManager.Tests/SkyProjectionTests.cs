using CelestronManager.Core.Astronomy;

namespace CelestronManager.Tests;

public class SkyProjectionTests
{
    [Theory]
    [InlineData(10.0, 3.0, 45.0)]
    [InlineData(18.5, -30.0, 52.3)]
    [InlineData(0.2, 80.0, -33.9)]
    public void EquatorialToHorizontalMatrix_MatchesTransforms(double raHours, double decDeg, double latDeg)
    {
        var site = new ObserverLocation(latDeg, -75.2);
        var utc = new DateTime(2026, 12, 1, 3, 30, 0, DateTimeKind.Utc);
        var eq = new EquatorialCoordinates(raHours, decDeg);
        var expected = Transforms.ToHorizontal(eq, site, utc);
        var actual = SkyVectors.ToHorizontal(SkyVectors.EquatorialToHorizontal(site, utc).Transform(SkyVectors.FromEquatorial(eq)));
        Assert.Equal(expected.AltDeg, actual.AltDeg, 6);
        Assert.Equal(0, AstroMath.Normalize180(expected.AzDeg - actual.AzDeg), 6);
    }

    [Fact]
    public void HorizontalVectors_RoundTrip_AzimuthFromNorthThroughEast()
    {
        var east = SkyVectors.FromHorizontal(new HorizontalCoordinates(0, 90));
        Assert.Equal(1, east.X, 9);
        var hz = SkyVectors.ToHorizontal(SkyVectors.FromHorizontal(new HorizontalCoordinates(33.3, 251.7)));
        Assert.Equal(33.3, hz.AltDeg, 9);
        Assert.Equal(251.7, hz.AzDeg, 9);
    }
}
