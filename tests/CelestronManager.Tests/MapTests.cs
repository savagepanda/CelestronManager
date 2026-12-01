using CelestronManager.Core.Map;
using Xunit;

namespace CelestronManager.Tests;

public class MapTests
{
    [Fact]
    public void OriginIsTheWorldCentre()
    {
        var (x, y) = WebMercator.ToPixel(0, 0, 0);
        Assert.Equal(128, x, 6);
        Assert.Equal(128, y, 6);
    }

    [Fact]
    public void KnownTile()
    {
        // Greenwich Observatory is in OSM tile 16/32767/21801.
        var (x, y) = WebMercator.ToPixel(51.4769, -0.0005, 16);
        Assert.Equal(32767, (int)(x / WebMercator.TileSize));
        Assert.Equal(21801, (int)(y / WebMercator.TileSize));
    }

    [Theory]
    [InlineData(40.0, -75.0, 15)]
    [InlineData(-33.86, 151.21, 10)]
    [InlineData(64.1, -21.9, 3)]
    public void FromPixelInvertsToPixel(double lat, double lon, int zoom)
    {
        var (x, y) = WebMercator.ToPixel(lat, lon, zoom);
        var back = WebMercator.FromPixel(x, y, zoom);
        Assert.Equal(lat, back.LatitudeDeg, 9);
        Assert.Equal(lon, back.LongitudeDeg, 9);
    }

    [Fact]
    public void MetresPerPixelAtEquator()
    {
        Assert.Equal(156543.03, WebMercator.MetresPerPixel(0, 0), 1);
        Assert.Equal(156543.03 / 2 / 1024, WebMercator.MetresPerPixel(60, 10), 2);
    }
}
