using System.Globalization;
using CelestronManager.Core.Astronomy;
using CelestronManager.Core.Weather;

namespace CelestronManager.Core.Weather;

/// <summary>Weather text in the units of the PC's region (metric, or °F / mph / miles in the US etc.).</summary>
public static class WeatherFormat
{
    public static bool Metric { get; set; } = RegionInfo.CurrentRegion.IsMetric;

    // Adding +0.0 turns a rounded -0 into 0, so -0.3° shows as "0°", not "-0°".
    public static string Temperature(double c) => Metric ? $"{Math.Round(c) + 0.0:0}°C" : $"{Math.Round(c * 9 / 5 + 32) + 0.0:0}°F";
    public static string Speed(double kmh) => Metric ? $"{kmh:0} km/h" : $"{kmh / 1.609344:0} mph";

    public static string Distance(double m) => Metric
        ? m >= 10000 ? $"{m / 1000:0} km" : $"{m / 1000:0.#} km"
        : m >= 16093 ? $"{m / 1609.344:0} mi" : $"{m / 1609.344:0.#} mi";

    public static string Wind(WeatherSample s) =>
        s.WindSpeedKmh < 1 ? "calm" : $"{Speed(s.WindSpeedKmh)} {HorizontalCoordinates.CompassPoint(s.WindDirectionDeg)}";

    public static string Clouds(WeatherSample s) =>
        $"{s.CloudCoverPct:0}% (low {s.CloudLowPct:0}, mid {s.CloudMidPct:0}, high {s.CloudHighPct:0})";

    /// <summary>The weather line in the sky view.</summary>
    public static string SkyLine(WeatherSample s) =>
        $"{s.Description}, cloud {Clouds(s)}" +
        (s.PrecipitationProbabilityPct >= 10 ? $", precipitation {s.PrecipitationProbabilityPct:0}%" : "") +
        $"{Environment.NewLine}{Temperature(s.TemperatureC)}, dew point {Temperature(s.DewPointC)}, wind {Wind(s)}" +
        $"     Observing: {s.Rating}";

    /// <summary>The short summary in the window header.</summary>
    public static string Short(WeatherSample s) =>
        $"{s.Description} · cloud {s.CloudCoverPct:0}% · {Temperature(s.TemperatureC)} · {Rating(s)}";

    public static string Rating(WeatherSample s) => $"{s.Rating} for observing";
}
