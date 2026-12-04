using OpenGoTo.Core.Phone;

namespace OpenGoTo.Server;

// What the browser UI (desk.html) shows: its panels, as JSON.

public sealed record DeskState(
    string Name,
    DeskTelescope Telescope,
    DeskConnection Connection,
    DeskSelected? Selected,
    int SelectionSeq,
    DeskAlignment Alignment,
    DeskSettings Settings,
    DeskSite Site,
    DeskClock Clock,
    DeskWeatherLine Weather,
    string HorizonStatus,
    bool HasHorizon,
    int HorizonSeq,
    DeskMovers Movers,
    string LastMessage,
    int LogSeq,
    IReadOnlyList<PhonePrompt> Prompts);

public sealed record DeskTelescope(
    bool Connected, bool Busy, bool CanConnect, string ConnectionStatus, string State, bool Tracking, bool Slewing,
    string Ra, string Dec, string Alt, string Az, double? AltDeg, double? AzDeg, string AlignmentInfo, int Rate,
    bool IsAux, bool Equatorial, string PadUp, string PadDown, string PadLeft, string PadRight,
    bool Following, string FollowText, string? FollowTargetId, string? FollowUnsupported);

public sealed record DeskConnectionOption(string Kind, string Label, string Help, bool UsesNetwork, bool UsesSerial, bool UsesAscomDriver, bool UsesAlpaca, bool Available);

public sealed record DeskConnection(
    string Kind, IReadOnlyList<DeskConnectionOption> Options, string Host, string Port, string SerialPort, IReadOnlyList<string> SerialPorts,
    IReadOnlyList<AscomDriverRow> AscomDrivers, string? AscomDriver, string AscomNote,
    IReadOnlyList<string> AlpacaFound, int AlpacaFoundIndex, string AlpacaDevice, string AlpacaNote, bool FindingAlpaca,
    IReadOnlyList<string> MountsFound, int MountsFoundIndex, string MountsNote, bool FindingMounts);

public sealed record AscomDriverRow(string ProgId, string Name);

public sealed record DeskSelected(string Id, string Title, string Details, double AltDeg, double AzDeg, double RaHours, double DecDeg, string? GotoProblem);

public sealed record DeskAlignment(
    string Info, IReadOnlyList<string> Points, IReadOnlyList<DeskNameValue> Values, bool CanFineTune,
    string AltCorrection, string AzCorrection, IReadOnlyList<string> StepLabels, int StepIndex);

public sealed record DeskNameValue(string Name, string Value);

public sealed record DeskSettings(
    string Latitude, string Longitude, string Elevation, bool LocationConfirmed, double MinGotoAltitude, double MaxGotoAltitude,
    bool ReverseAzimuthButtons, bool ReverseAltitudeButtons, bool NightMode, bool WeatherEnabled, bool MapTilesEnabled, string MapSize,
    bool ShareActivity,
    bool SunProtection, bool StopAtAltitudeLimits, bool CheckAlignmentStars,
    double ApertureMm, double FocalLengthMm, string Eyepieces, string OpticsSummary,
    string SkyQuality, string SkyInput);

public sealed record DeskSite(double LatitudeDeg, double LongitudeDeg, double ElevationM);

public sealed record DeskClock(string LocalTime, string SiderealTime, string SkyCondition);

public sealed record DeskWeatherLine(bool Enabled, bool Fetching, string Summary, string Status, string Outlook);

/// <summary>Satellites, aircraft and following: the settings and status lines (the lists come separately).</summary>
public sealed record DeskMovers(
    bool SatellitesEnabled, string SatelliteStatus, int SatellitePassesSeq, bool AircraftEnabled, string AircraftStatus,
    string AircraftSource, string AircraftReceiverUrl, double AircraftRadiusKm, double FollowMaxRate, bool AircraftLookupsEnabled);
