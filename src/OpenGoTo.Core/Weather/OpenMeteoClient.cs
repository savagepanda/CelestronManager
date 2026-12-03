using System.Globalization;
using System.Net.Http;

namespace OpenGoTo.Core.Weather;

/// <summary>
/// Downloads hourly forecasts from Open-Meteo (https://open-meteo.com): free, no API key, CC BY 4.0.
/// The location is rounded to 0.01° (about 1 km), which is finer than the weather models anyway.
/// </summary>
public sealed class OpenMeteoClient
{
    public const string Attribution = "Weather data by Open-Meteo.com (CC BY 4.0)";

    public const string HourlyVariables =
        "temperature_2m,relative_humidity_2m,dew_point_2m,precipitation_probability,precipitation,weather_code," +
        "cloud_cover,cloud_cover_low,cloud_cover_mid,cloud_cover_high,visibility,wind_speed_10m,wind_direction_10m,wind_gusts_10m";

    private static readonly HttpClient SharedClient = CreateClient();
    private readonly HttpClient _http;

    public OpenMeteoClient(HttpClient? http = null) => _http = http ?? SharedClient;

    private static HttpClient CreateClient()
    {
        var c = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
        c.DefaultRequestHeaders.UserAgent.ParseAdd(OpenGoTo.Core.AppInfo.UserAgent);
        return c;
    }

    public static Uri BuildUri(double latitudeDeg, double longitudeDeg) => new(string.Create(CultureInfo.InvariantCulture,
        $"https://api.open-meteo.com/v1/forecast?latitude={Math.Round(latitudeDeg, 2):0.00}&longitude={Math.Round(longitudeDeg, 2):0.00}" +
        $"&hourly={HourlyVariables}&timezone=GMT&timeformat=unixtime&past_days=1&forecast_days=3&wind_speed_unit=kmh"));

    public async Task<WeatherForecast> FetchAsync(double latitudeDeg, double longitudeDeg, CancellationToken ct = default)
    {
        using var response = await _http.GetAsync(BuildUri(latitudeDeg, longitudeDeg), ct).ConfigureAwait(false);
        string body = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
            throw new HttpRequestException($"The weather service answered {(int)response.StatusCode} {response.ReasonPhrase}.");
        return WeatherForecast.ParseOpenMeteo(body, DateTime.UtcNow);
    }
}
