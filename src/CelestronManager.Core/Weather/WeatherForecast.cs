using System.Text.Json;

namespace CelestronManager.Core.Weather;

/// <summary>What is falling, from the WMO weather code.</summary>
public enum Precipitation { None, Drizzle, Rain, Snow, Thunderstorm }

/// <summary>One hour of forecast. Cloud cover is in percent; wind direction is where it blows FROM.</summary>
public sealed record WeatherSample(
    DateTime TimeUtc,
    double TemperatureC,
    double HumidityPct,
    double DewPointC,
    double PrecipitationProbabilityPct,
    double PrecipitationMm,
    int WeatherCode,
    double CloudCoverPct,
    double CloudLowPct,
    double CloudMidPct,
    double CloudHighPct,
    double VisibilityM,
    double WindSpeedKmh,
    double WindDirectionDeg,
    double WindGustKmh)
{
    public Precipitation PrecipitationKind => WeatherCodes.Kind(WeatherCode);

    /// <summary>True when the forecast has something actually falling this hour.</summary>
    public bool IsPrecipitating =>
        PrecipitationKind != Precipitation.None && (PrecipitationMm >= 0.1 || PrecipitationProbabilityPct >= 60);

    public bool IsFoggy => WeatherCode is 45 or 48 || VisibilityM < 1500;

    public string Description => WeatherCodes.Describe(WeatherCode);

    /// <summary>
    /// 0-100: how good this hour is for observing. Clouds dominate (high cloud counts less, it is
    /// thinner); rain, wind (shakes the tube), haze and dew (fogs the optics) take points off.
    /// </summary>
    public int ObservingScore
    {
        get
        {
            double l = Math.Clamp(CloudLowPct / 100, 0, 1), m = Math.Clamp(CloudMidPct / 100, 0, 1), h = Math.Clamp(CloudHighPct / 100, 0, 1);
            double clear = (1 - l) * (1 - m) * (1 - 0.6 * h);
            // The layers can be missing for some models; then the total is all we have.
            clear = Math.Min(clear, 1 - Math.Clamp(CloudCoverPct / 100, 0, 1) * 0.85);
            double score = 100 * clear;
            score *= 1 - Math.Clamp(PrecipitationProbabilityPct / 100, 0, 1) * 0.8;
            if (PrecipitationMm >= 0.1) score *= 0.2;
            if (WindSpeedKmh > 20) score -= Math.Min(25, (WindSpeedKmh - 20) * 1.2);
            if (WindGustKmh > 40) score -= Math.Min(10, (WindGustKmh - 40) * 0.5);
            if (VisibilityM < 10000) score -= (10000 - VisibilityM) / 10000 * 30;
            if (TemperatureC - DewPointC < 2) score -= 8;
            return (int)Math.Round(Math.Clamp(score, 0, 100));
        }
    }

    public string Rating => RatingFor(ObservingScore);

    public static string RatingFor(int score) => score switch
    {
        >= 80 => "Excellent",
        >= 60 => "Good",
        >= 40 => "Fair",
        >= 20 => "Poor",
        _ => "Bad",
    };
}

/// <summary>An hourly forecast for one place.</summary>
public sealed class WeatherForecast
{
    private readonly (double East, double North)[] _drift;

    public WeatherForecast(double latitudeDeg, double longitudeDeg, DateTime fetchedUtc, IReadOnlyList<WeatherSample> hours)
    {
        if (hours.Count == 0) throw new ArgumentException("A forecast needs at least one hour.", nameof(hours));
        LatitudeDeg = latitudeDeg;
        LongitudeDeg = longitudeDeg;
        FetchedUtc = fetchedUtc;
        Hours = hours.OrderBy(h => h.TimeUtc).ToArray();

        // Cumulative wind drift at each hour (km), integrating the wind between samples, so that a
        // cloud field carried along by it moves smoothly even as the wind changes.
        _drift = new (double, double)[Hours.Count];
        for (int i = 1; i < Hours.Count; i++)
        {
            var (e0, n0) = WindVector(Hours[i - 1]);
            var (e1, n1) = WindVector(Hours[i]);
            double hoursBetween = (Hours[i].TimeUtc - Hours[i - 1].TimeUtc).TotalHours;
            _drift[i] = (_drift[i - 1].East + (e0 + e1) / 2 * hoursBetween, _drift[i - 1].North + (n0 + n1) / 2 * hoursBetween);
        }
    }

    public double LatitudeDeg { get; }
    public double LongitudeDeg { get; }
    public DateTime FetchedUtc { get; }
    public IReadOnlyList<WeatherSample> Hours { get; }

    public DateTime StartUtc => Hours[0].TimeUtc;
    public DateTime EndUtc => Hours[^1].TimeUtc;

    /// <summary>The direction the air moves TO, in km/h (east, north).</summary>
    private static (double East, double North) WindVector(WeatherSample s)
    {
        double a = s.WindDirectionDeg * Math.PI / 180;
        return (-s.WindSpeedKmh * Math.Sin(a), -s.WindSpeedKmh * Math.Cos(a));
    }

    /// <summary>
    /// The weather at a moment, interpolated between hours. Null if the time is more than an hour
    /// outside the forecast.
    /// </summary>
    public WeatherSample? At(DateTime utc)
    {
        if (utc < StartUtc.AddHours(-1) || utc > EndUtc.AddHours(1)) return null;
        int i = IndexBefore(utc);
        if (i < 0) return Hours[0] with { TimeUtc = utc };
        if (i >= Hours.Count - 1) return Hours[^1] with { TimeUtc = utc };
        var a = Hours[i];
        var b = Hours[i + 1];
        double t = (utc - a.TimeUtc).TotalHours / (b.TimeUtc - a.TimeUtc).TotalHours;
        double L(double x, double y) => x + (y - x) * t;

        // Wind direction is an angle: interpolate the wind as a vector.
        var (ea, na) = WindVector(a);
        var (eb, nb) = WindVector(b);
        double e = L(ea, eb), n = L(na, nb);
        double dir = e == 0 && n == 0 ? L(a.WindDirectionDeg, b.WindDirectionDeg) : (Math.Atan2(-e, -n) * 180 / Math.PI + 360) % 360;

        return new WeatherSample(utc, L(a.TemperatureC, b.TemperatureC), L(a.HumidityPct, b.HumidityPct), L(a.DewPointC, b.DewPointC),
            L(a.PrecipitationProbabilityPct, b.PrecipitationProbabilityPct), L(a.PrecipitationMm, b.PrecipitationMm),
            t < 0.5 ? a.WeatherCode : b.WeatherCode,
            L(a.CloudCoverPct, b.CloudCoverPct), L(a.CloudLowPct, b.CloudLowPct), L(a.CloudMidPct, b.CloudMidPct), L(a.CloudHighPct, b.CloudHighPct),
            L(a.VisibilityM, b.VisibilityM), L(a.WindSpeedKmh, b.WindSpeedKmh), dir, L(a.WindGustKmh, b.WindGustKmh));
    }

    /// <summary>
    /// How far the surface wind has carried the air since the start of the forecast (km east, km north).
    /// Used to drift the drawn clouds; extrapolated with the end winds outside the forecast.
    /// </summary>
    public (double East, double North) DriftKm(DateTime utc)
    {
        int i = IndexBefore(utc);
        if (i < 0)
        {
            var (e, n) = WindVector(Hours[0]);
            double h = (utc - StartUtc).TotalHours;
            return (e * h, n * h);
        }
        if (i >= Hours.Count - 1)
        {
            var (e, n) = WindVector(Hours[^1]);
            double h = (utc - EndUtc).TotalHours;
            return (_drift[^1].East + e * h, _drift[^1].North + n * h);
        }
        var (e0, n0) = WindVector(Hours[i]);
        var (e1, n1) = WindVector(Hours[i + 1]);
        double span = (Hours[i + 1].TimeUtc - Hours[i].TimeUtc).TotalHours;
        double dt = (utc - Hours[i].TimeUtc).TotalHours;
        double f = dt / span;
        // Exact integral of a wind that changes linearly over the hour.
        double k = dt * (1 - f / 2), k2 = dt * f / 2;
        return (_drift[i].East + e0 * k + e1 * k2, _drift[i].North + n0 * k + n1 * k2);
    }

    /// <summary>Index of the last hour at or before the time; -1 if before the first.</summary>
    private int IndexBefore(DateTime utc)
    {
        int lo = 0, hi = Hours.Count - 1, found = -1;
        while (lo <= hi)
        {
            int mid = (lo + hi) / 2;
            if (Hours[mid].TimeUtc <= utc) { found = mid; lo = mid + 1; }
            else hi = mid - 1;
        }
        return found;
    }

    /// <summary>
    /// Parses an Open-Meteo forecast response requested with timeformat=unixtime and the hourly
    /// variables in <see cref="OpenMeteoClient.HourlyVariables"/>. Missing values become neutral defaults.
    /// </summary>
    public static WeatherForecast ParseOpenMeteo(string json, DateTime fetchedUtc)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        if (root.TryGetProperty("error", out var err) && err.ValueKind == JsonValueKind.True)
            throw new FormatException(root.TryGetProperty("reason", out var r) ? r.GetString() : "The weather service returned an error.");
        double lat = root.GetProperty("latitude").GetDouble();
        double lon = root.GetProperty("longitude").GetDouble();
        var hourly = root.GetProperty("hourly");
        var times = hourly.GetProperty("time");
        int count = times.GetArrayLength();

        double[] Column(string name, double fallback)
        {
            var values = new double[count];
            Array.Fill(values, fallback);
            if (!hourly.TryGetProperty(name, out var arr) || arr.ValueKind != JsonValueKind.Array) return values;
            int i = 0;
            foreach (var v in arr.EnumerateArray())
            {
                if (i >= count) break;
                if (v.ValueKind == JsonValueKind.Number) values[i] = v.GetDouble();
                i++;
            }
            return values;
        }

        var temp = Column("temperature_2m", 10);
        var humidity = Column("relative_humidity_2m", 60);
        var dew = Column("dew_point_2m", double.NaN);
        var precipProb = Column("precipitation_probability", 0);
        var precip = Column("precipitation", 0);
        var code = Column("weather_code", 0);
        var cloud = Column("cloud_cover", 0);
        var low = Column("cloud_cover_low", double.NaN);
        var mid = Column("cloud_cover_mid", double.NaN);
        var high = Column("cloud_cover_high", double.NaN);
        var vis = Column("visibility", 30000);
        var wind = Column("wind_speed_10m", 0);
        var windDir = Column("wind_direction_10m", 0);
        var gust = Column("wind_gusts_10m", 0);

        var hours = new List<WeatherSample>(count);
        int k = 0;
        foreach (var t in times.EnumerateArray())
        {
            var time = DateTime.UnixEpoch.AddSeconds(t.GetInt64());
            // Without a layer breakdown, treat the total as low cloud (the most opaque).
            bool noLayers = double.IsNaN(low[k]) && double.IsNaN(mid[k]) && double.IsNaN(high[k]);
            hours.Add(new WeatherSample(time, temp[k], humidity[k], double.IsNaN(dew[k]) ? temp[k] - 5 : dew[k],
                precipProb[k], precip[k], (int)code[k], cloud[k],
                noLayers ? cloud[k] : Nz(low[k]), Nz(mid[k]), Nz(high[k]),
                vis[k], wind[k], windDir[k], gust[k]));
            k++;
        }
        return new WeatherForecast(lat, lon, fetchedUtc, hours);

        static double Nz(double v) => double.IsNaN(v) ? 0 : v;
    }
}

/// <summary>WMO weather interpretation codes, as used by Open-Meteo.</summary>
public static class WeatherCodes
{
    public static Precipitation Kind(int code) => code switch
    {
        >= 51 and <= 57 => Precipitation.Drizzle,
        >= 61 and <= 67 or >= 80 and <= 82 => Precipitation.Rain,
        >= 71 and <= 77 or 85 or 86 => Precipitation.Snow,
        >= 95 and <= 99 => Precipitation.Thunderstorm,
        _ => Precipitation.None,
    };

    public static string Describe(int code) => code switch
    {
        0 => "Clear",
        1 => "Mainly clear",
        2 => "Partly cloudy",
        3 => "Overcast",
        45 => "Fog",
        48 => "Freezing fog",
        51 => "Light drizzle",
        53 => "Drizzle",
        55 => "Heavy drizzle",
        56 or 57 => "Freezing drizzle",
        61 => "Light rain",
        63 => "Rain",
        65 => "Heavy rain",
        66 or 67 => "Freezing rain",
        71 => "Light snow",
        73 => "Snow",
        75 => "Heavy snow",
        77 => "Snow grains",
        80 => "Light showers",
        81 => "Showers",
        82 => "Heavy showers",
        85 => "Snow showers",
        86 => "Heavy snow showers",
        95 => "Thunderstorm",
        96 or 99 => "Thunderstorm, hail",
        _ => "Unknown",
    };
}
