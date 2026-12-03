namespace OpenGoTo.Core.Phone;

// What the phone remote shows of the server's tabs (Find object, Tonight, Weather, Alignment, Settings, Log),
// as plain text ready to show, so the page does not need to know how the server formats things.

/// <summary>The server's telescope panel and clocks, sent with <see cref="PhoneState"/> every second.</summary>
/// <param name="ConnectionKind">The connection type picked on the server (a <c>ConnectionKind</c> name).</param>
/// <param name="LogSeq">Goes up with every log line, so the phone knows when to reload the log.</param>
public sealed record PhoneRemoteState(
    string ConnectionStatus,
    bool Busy,
    string ConnectionKind,
    string MountState,
    bool Tracking,
    string Ra,
    string Dec,
    string Alt,
    string Az,
    string SelectedTitle,
    string SelectedDetails,
    string LocalTime,
    string SiderealTime,
    string SkyCondition,
    string WeatherSummary,
    bool LocationNeedsSetting,
    int LogSeq);

/// <summary>One object in a list (Find object, Tonight, alignment stars).</summary>
public sealed record PhoneObjectRow(
    string Id,
    string Name,
    string Type,
    double? Mag,
    string Constellation,
    double Alt,
    double Az,
    string AltText,
    string AzText,
    string Trend,
    string Highest,
    string TimeLeft,
    // "Easy", "Good", "Challenging" or "Unlikely" under the sky now; empty when not rated.
    string Visibility = "");

public sealed record PhoneTonightFilters(
    bool SolarSystem,
    bool Stars,
    bool Galaxies,
    bool Clusters,
    bool Nebulae,
    bool MessierOnly,
    double MinAltitude,
    double MagnitudeLimit,
    // List what the sky and telescope show instead of using MagnitudeLimit; left as it is when not given.
    bool? AutoLimit = null);

public sealed record PhoneTonight(PhoneTonightFilters Filters, string Summary, IReadOnlyList<PhoneObjectRow> Rows);

/// <summary>
/// The sky darkness test: how dark the site's sky is taken to be (<paramref name="Sky"/>; <paramref name="SetHere"/>
/// when set by hand or a star count rather than the atlas) and the chart to count stars on.
/// </summary>
public sealed record PhoneDarkness(string Sky, bool SetHere, DarkSky.DarknessChart Chart);

/// <summary>
/// What the phone's camera measured: <paramref name="Message"/> says it (or why it couldn't), <paramref name="Detail"/>
/// how well; <paramref name="CanUse"/> when it can be taken as the site's sky.
/// </summary>
public sealed record PhoneCameraSky(bool Ok, string Message, double? Sqm, int? Bortle, bool CanUse, string Detail);

/// <summary>A satellite pass that can be seen (sunlit against a dark sky), for the Tonight tab. Times are UTC.</summary>
public sealed record PhoneSatellitePass(
    string Id, string Name, string What,
    DateTime StartUtc, DateTime PeakUtc, DateTime EndUtc,
    double StartAzDeg, double PeakAltDeg, double PeakAzDeg, double EndAzDeg,
    DateTime VisibleFromUtc, DateTime VisibleToUtc,
    double? PeakMagnitude, bool MagnitudeEstimated, string? Eyepiece);

/// <summary>The visible satellite passes of the next 24 hours, soonest first, and the status line.</summary>
public sealed record PhoneSatellites(bool Enabled, string Status, IReadOnlyList<PhoneSatellitePass> Passes);

public sealed record PhoneWeatherHour(
    string Time,
    bool Dark,
    string Conditions,
    int Score,
    string Rating,
    string Cloud,
    string Layers,
    string Precipitation,
    string TemperatureAndDewPoint,
    string Humidity,
    string Wind);

public sealed record PhoneWeather(bool Enabled, bool Fetching, string Summary, string Outlook, string Status, IReadOnlyList<PhoneWeatherHour> Hours);

/// <param name="Points">The alignment points, as the server lists them.</param>
/// <param name="Stars">Bright stars and planets well placed for aligning now.</param>
public sealed record PhoneAlignment(
    bool Connected,
    bool IsAux,
    string Info,
    IReadOnlyList<string> Points,
    IReadOnlyList<PhoneObjectRow> Stars,
    string HorizonStatus,
    bool HasHorizon);

public sealed record PhoneConnectionOption(string Kind, string Label, string Help, bool UsesNetwork, bool UsesSerial);

public sealed record PhoneSettings(
    string Latitude,
    string Longitude,
    string Elevation,
    bool LocationConfirmed,
    double MinGotoAltitude,
    double MaxGotoAltitude,
    bool ReverseAzimuthButtons,
    bool ReverseAltitudeButtons,
    bool WeatherEnabled,
    bool NightMode,
    string Connection,
    IReadOnlyList<PhoneConnectionOption> ConnectionOptions,
    string Host,
    string Port,
    string SerialPort,
    IReadOnlyList<string> SerialPorts);

/// <summary>Settings changed on the phone; null leaves a setting as it is.</summary>
public sealed record PhoneSettingsUpdate(
    string? Latitude = null,
    string? Longitude = null,
    string? Elevation = null,
    double? MinGotoAltitude = null,
    double? MaxGotoAltitude = null,
    bool? ReverseAzimuthButtons = null,
    bool? ReverseAltitudeButtons = null,
    bool? WeatherEnabled = null,
    bool? NightMode = null);

/// <summary>Connect with these connection settings; null keeps what the server has.</summary>
public sealed record PhoneConnectRequest(string? Kind = null, string? Host = null, string? Port = null, string? SerialPort = null);

public sealed record PhoneLogEntry(string Time, string Message, bool IsError);
