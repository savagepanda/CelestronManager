using CelestronManager.Core.Weather;

namespace CelestronManager.Tests;

public class WeatherTests
{
    // 2026-12-01 00:00, 01:00, 02:00 UTC. Hour 1 has nulls, as Open-Meteo sends for missing data.
    private const string Sample = """
        {"latitude":40.0,"longitude":-75.0,"hourly_units":{"time":"unixtime"},
         "hourly":{
           "time":[1796083200,1796086800,1796090400],
           "temperature_2m":[4.0,6.0,8.0],
           "relative_humidity_2m":[80,70,60],
           "dew_point_2m":[1.0,null,2.0],
           "precipitation_probability":[0,20,40],
           "precipitation":[0.0,0.0,0.5],
           "weather_code":[0,2,61],
           "cloud_cover":[0,50,100],
           "cloud_cover_low":[0,20,90],
           "cloud_cover_mid":[0,30,40],
           "cloud_cover_high":[0,10,0],
           "visibility":[30000,24000,8000],
           "wind_speed_10m":[10,10,20],
           "wind_direction_10m":[270,270,0],
           "wind_gusts_10m":[15,18,35]}}
        """;

    private static readonly DateTime T0 = new(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void Parse_ReadsHoursAndToleratesNulls()
    {
        var f = WeatherForecast.ParseOpenMeteo(Sample, T0);
        Assert.Equal(3, f.Hours.Count);
        Assert.Equal(T0, f.StartUtc);
        Assert.Equal(T0.AddHours(2), f.EndUtc);
        Assert.Equal(1.0, f.Hours[0].DewPointC);
        Assert.Equal(1.0, f.Hours[1].DewPointC); // null -> temperature - 5
        Assert.Equal(Precipitation.Rain, f.Hours[2].PrecipitationKind);
        Assert.True(f.Hours[2].IsPrecipitating);
        Assert.False(f.Hours[0].IsPrecipitating);
    }

    [Fact]
    public void At_InterpolatesBetweenHours()
    {
        var f = WeatherForecast.ParseOpenMeteo(Sample, T0);
        var s = f.At(T0.AddMinutes(30))!;
        Assert.Equal(5.0, s.TemperatureC, 6);
        Assert.Equal(25.0, s.CloudCoverPct, 6);
        Assert.Equal(270.0, s.WindDirectionDeg, 6);
        Assert.Equal(0, f.At(T0.AddMinutes(20))!.WeatherCode);
        Assert.Equal(2, f.At(T0.AddMinutes(45))!.WeatherCode);
        Assert.Null(f.At(T0.AddHours(-2)));
        Assert.Null(f.At(T0.AddHours(4)));
        Assert.NotNull(f.At(T0.AddHours(2.5)));
    }

    [Fact]
    public void At_InterpolatesWindDirectionAsAVector()
    {
        // West wind (270) to north wind (0): halfway is north-west, not south (135).
        var f = WeatherForecast.ParseOpenMeteo(Sample, T0);
        var s = f.At(T0.AddHours(1.5))!;
        Assert.InRange(s.WindDirectionDeg, 290, 340);
    }

    [Fact]
    public void Drift_FollowsTheWind()
    {
        var f = WeatherForecast.ParseOpenMeteo(Sample, T0);
        // A west wind (from 270) of 10 km/h carries the air east 10 km per hour.
        var (e, n) = f.DriftKm(T0.AddHours(1));
        Assert.Equal(10, e, 6);
        Assert.Equal(0, n, 6);
        var (eh, _) = f.DriftKm(T0.AddMinutes(30));
        Assert.Equal(5, eh, 6);
        // Before the forecast: extrapolated backwards.
        var (eb, _) = f.DriftKm(T0.AddHours(-1));
        Assert.Equal(-10, eb, 6);
        // Continuous across an hour boundary.
        var (a, _) = f.DriftKm(T0.AddHours(1).AddSeconds(-1));
        var (b, _) = f.DriftKm(T0.AddHours(1).AddSeconds(1));
        Assert.True(Math.Abs(a - b) < 0.01);
    }

    [Fact]
    public void ObservingScore_ClearBeatsCloudyBeatsRain()
    {
        var f = WeatherForecast.ParseOpenMeteo(Sample, T0);
        int clear = f.Hours[0].ObservingScore, cloudy = f.Hours[1].ObservingScore, rain = f.Hours[2].ObservingScore;
        Assert.True(clear >= 80, $"clear {clear}");
        Assert.True(cloudy < clear && cloudy > rain, $"cloudy {cloudy}, rain {rain}");
        Assert.True(rain < 10, $"rain {rain}");
        Assert.Equal("Excellent", f.Hours[0].Rating);
    }

    [Fact]
    public void BuildUri_RoundsTheLocation()
    {
        var uri = OpenMeteoClient.BuildUri(40.123456, -75.98765).ToString();
        Assert.Contains("latitude=40.12&", uri);
        Assert.Contains("longitude=-75.99&", uri);
        Assert.Contains("timeformat=unixtime", uri);
    }

    [Fact]
    public void Parse_ReportsServiceErrors()
    {
        Assert.Throws<FormatException>(() => WeatherForecast.ParseOpenMeteo("""{"error":true,"reason":"Latitude must be in range"}""", T0));
    }
}
