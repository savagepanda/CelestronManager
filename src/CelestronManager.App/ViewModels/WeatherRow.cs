using CelestronManager.Core.Weather;

namespace CelestronManager.App.ViewModels;

/// <summary>One hour in the Weather tab.</summary>
public sealed class WeatherRow(WeatherSample s, bool isDark)
{
    public WeatherSample Sample { get; } = s;
    public string Time { get; } = s.TimeUtc.ToLocalTime().ToString("ddd HH:mm");
    public bool IsDark { get; } = isDark;
    public string Dark => IsDark ? "dark" : "";
    public string Conditions => Sample.VisibilityM < 10000
        ? $"{Sample.Description}, visibility {WeatherFormat.Distance(Sample.VisibilityM)}"
        : Sample.Description;
    public int Score => Sample.ObservingScore;
    public string Rating => Sample.Rating;
    public double Clouds => Sample.CloudCoverPct;
    public string CloudText => $"{Sample.CloudCoverPct:0}%";
    public string Layers => $"{Sample.CloudLowPct:0} / {Sample.CloudMidPct:0} / {Sample.CloudHighPct:0}";
    public string Precipitation => Sample.PrecipitationProbabilityPct < 1 && Sample.PrecipitationMm < 0.05
        ? "-"
        : $"{Sample.PrecipitationProbabilityPct:0}%" + (Sample.PrecipitationMm >= 0.05 ? $"  {Sample.PrecipitationMm:0.#} mm" : "");
    public string TemperatureAndDewPoint => $"{WeatherFormat.Temperature(Sample.TemperatureC)} / {WeatherFormat.Temperature(Sample.DewPointC)}";
    public string Humidity => $"{Sample.HumidityPct:0}%";
    public string Wind => WeatherFormat.Wind(Sample) + (Sample.WindGustKmh > Sample.WindSpeedKmh + 10 ? $", gusts {WeatherFormat.Speed(Sample.WindGustKmh)}" : "");
}
