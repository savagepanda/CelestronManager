namespace CelestronManager.Core.Map;

/// <summary>
/// The Web Mercator projection used by slippy-map tiles (OpenStreetMap, Google Maps): at zoom z the
/// world is a square of 256 x 2^z pixels, x east from longitude -180, y south from latitude ~85.05.
/// </summary>
public static class WebMercator
{
    public const int TileSize = 256;
    public const double MaxLatitudeDeg = 85.05112878;
    private const double EarthCircumferenceM = 40075016.686;

    /// <summary>The world's size in pixels at a zoom level.</summary>
    public static double WorldSize(int zoom) => TileSize * Math.Pow(2, zoom);

    /// <summary>Global pixel position of a point at a zoom level.</summary>
    public static (double X, double Y) ToPixel(double latitudeDeg, double longitudeDeg, int zoom)
    {
        double size = WorldSize(zoom);
        double lat = Math.Clamp(latitudeDeg, -MaxLatitudeDeg, MaxLatitudeDeg) * Math.PI / 180;
        double x = (longitudeDeg + 180) / 360 * size;
        double y = (1 - Math.Log(Math.Tan(lat) + 1 / Math.Cos(lat)) / Math.PI) / 2 * size;
        return (x, y);
    }

    /// <summary>The latitude and longitude at a global pixel position (the inverse of <see cref="ToPixel"/>).</summary>
    public static (double LatitudeDeg, double LongitudeDeg) FromPixel(double x, double y, int zoom)
    {
        double size = WorldSize(zoom);
        double lon = x / size * 360 - 180;
        double lat = Math.Atan(Math.Sinh(Math.PI * (1 - 2 * y / size))) * 180 / Math.PI;
        return (lat, lon);
    }

    /// <summary>Ground distance covered by one pixel at a latitude and zoom level.</summary>
    public static double MetresPerPixel(double latitudeDeg, int zoom) =>
        EarthCircumferenceM * Math.Cos(latitudeDeg * Math.PI / 180) / WorldSize(zoom);

    /// <summary>The OpenStreetMap standard tile URL.</summary>
    public static Uri OsmTileUri(int zoom, int x, int y) => new($"https://tile.openstreetmap.org/{zoom}/{x}/{y}.png");
}
