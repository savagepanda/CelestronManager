using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using OpenGoTo.Core.Aircraft;
using OpenGoTo.Core.Mount;
using OpenGoTo.Core.Tracking;

namespace OpenGoTo.Core.Session;

public enum ConnectionKind
{
    WifiAux,
    HandControllerUsb,
    AuxSerial,
    NexStarTcp,
    SimulatorAux,
    SimulatorHandController,
    // Saved settings store the number, so new kinds go at the end.
    AscomDriver,
    Alpaca,
    SimulatorAlpaca,
}

public sealed record ConnectionOption(ConnectionKind Kind, string Label, string Help)
{
    public bool UsesNetwork => Kind is ConnectionKind.WifiAux or ConnectionKind.NexStarTcp or ConnectionKind.Alpaca;
    public bool UsesSerial => Kind is ConnectionKind.HandControllerUsb or ConnectionKind.AuxSerial;
    public bool IsAux => Kind is ConnectionKind.WifiAux or ConnectionKind.AuxSerial or ConnectionKind.SimulatorAux;
    public bool UsesAscomDriver => Kind is ConnectionKind.AscomDriver;
    public bool UsesAlpaca => Kind is ConnectionKind.Alpaca;

    /// <summary>The usual address for this connection type, or null when it has none.</summary>
    public (string Host, int Port)? DefaultAddress => Kind switch
    {
        ConnectionKind.WifiAux => (AuxMount.DefaultWifiHost, AuxMount.DefaultWifiPort),
        ConnectionKind.NexStarTcp => ("1.2.3.4", 4030),
        ConnectionKind.Alpaca => ("localhost", AscomMount.DefaultAlpacaPort),
        _ => null,
    };

    public static IReadOnlyList<ConnectionOption> All { get; } =
    [
        new(ConnectionKind.WifiAux, "Evolution WiFi (built-in)",
            "Join the telescope's own CELESTRON-xx WiFi network (Direct Connect, host 1.2.3.4). If the mount is on your router instead " +
            "(Celestron's Access Point mode, set up in SkyPortal), use the address the router gave it. " +
            "This app drives the motors itself, so align on 1-3 bright stars before using GoTo. Close SkyPortal first."),
        new(ConnectionKind.HandControllerUsb, "Hand controller USB / serial",
            "USB cable to the NexStar+ hand controller (9600 baud). Align with the hand controller first (e.g. SkyAlign); " +
            "this app then uses the hand controller's own pointing model."),
        new(ConnectionKind.AuxSerial, "AUX / PC port on the mount (serial)",
            "Serial cable to the mount's AUX or PC port (19200 baud). Like WiFi, this app drives the motors and keeps its own alignment."),
        new(ConnectionKind.NexStarTcp, "NexStar protocol over TCP (SkyFi etc.)",
            "A serial-to-WiFi bridge attached to the hand controller, e.g. SkyFi (port 4030)."),
        new(ConnectionKind.AscomDriver, "ASCOM driver (other brands)",
            "Meade, Sky-Watcher, iOptron or any mount with an ASCOM driver installed on this PC (needs the free ASCOM Platform from ascom-standards.org). " +
            "Pick the driver and use its Settings to choose the port and mount model. The mount or its driver keeps the alignment; " +
            "Align here sends it a sync."),
        new(ConnectionKind.Alpaca, "ASCOM Alpaca (network)",
            "A mount or program that serves ASCOM Alpaca on the network, e.g. ASCOM Remote, OnStep or a mount with Alpaca built in. " +
            "Press Find to look for one, or enter its address, port (usually 11111) and device number."),
        new(ConnectionKind.SimulatorAux, "Simulator - Evolution WiFi",
            "Built-in simulated Evolution motors, for trying the app without the telescope."),
        new(ConnectionKind.SimulatorHandController, "Simulator - hand controller",
            "Built-in simulated, already-aligned NexStar+ hand controller."),
        new(ConnectionKind.SimulatorAlpaca, "Simulator - ASCOM equatorial mount",
            "Built-in simulated German equatorial mount, reached through ASCOM Alpaca like a real one. It starts parked."),
    ];
}

/// <summary>The size steps of the Sky view's map, smallest first.</summary>
public enum MiniMapSize
{
    VerySmall,
    Small,
    Large,
}

public sealed class AppSettings
{
    /// <summary>The telescope's name, shown when one server runs several (e.g. "Ann's 8SE").</summary>
    public string Name { get; set; } = "";

    /// <summary>
    /// On a server driving several telescopes: show where this one points to the others that share theirs,
    /// and see them in this one's sky. Off until the owner turns it on.
    /// </summary>
    public bool ShareActivity { get; set; }

    public double LatitudeDeg { get; set; } = 40.0;
    public double LongitudeDeg { get; set; } = -75.0;
    public double ElevationM { get; set; }
    public bool LocationConfirmed { get; set; }

    public ConnectionKind Connection { get; set; } = ConnectionKind.WifiAux;
    public string Host { get; set; } = AuxMount.DefaultWifiHost;
    public int Port { get; set; } = AuxMount.DefaultWifiPort;
    public string SerialPort { get; set; } = "COM3";

    /// <summary>ProgID of the ASCOM driver last used, e.g. "ASCOM.Celestron.Telescope".</summary>
    public string AscomDriver { get; set; } = "";

    /// <summary>Alpaca device number on the server at Host:Port.</summary>
    public int AlpacaDevice { get; set; }

    public int SlewRate { get; set; } = 7;
    public bool ReverseAzimuthButtons { get; set; }
    public bool ReverseAltitudeButtons { get; set; }
    public double MinGotoAltitudeDeg { get; set; } = GotoAltitudeLimits.DefaultMinDeg;
    public double MaxGotoAltitudeDeg { get; set; } = GotoAltitudeLimits.DefaultMaxDeg;

    /// <summary>Safety: stop the arrow buttons, tracking and following at the GoTo altitude limits (direct motor control).</summary>
    public bool StopAtAltitudeLimits { get; set; } = true;

    /// <summary>Safety: refuse an alignment that only fits with a wrong star.</summary>
    public bool CheckAlignmentStars { get; set; } = true;
    public bool NightMode { get; set; }

    /// <summary>The main window's left (telescope) panel is hidden.</summary>
    public bool LeftPanelCollapsed { get; set; }

    /// <summary>The telescope's aperture (mm); an 8-inch SCT until set.</summary>
    public double ApertureMm { get; set; } = 203;

    /// <summary>The telescope's focal length (mm); an 8-inch f/10 SCT until set.</summary>
    public double TelescopeFocalLengthMm { get; set; } = 2032;

    /// <summary>The eyepieces to suggest from; the 25 mm that comes with most Celestron telescopes until set.</summary>
    public List<Optics.Eyepiece> Eyepieces { get; set; } = [new(25, 50)];

    /// <summary>
    /// The site's sky on a dark moonless night (mag/arcsec²), as set by hand or from a star count; null to use
    /// the light-pollution atlas for the location.
    /// </summary>
    public double? SkySqm { get; set; }

    /// <summary>Where <see cref="SkySqm"/> came from (set by hand or a star count).</summary>
    public DarkSky.SkySource SkySqmSource { get; set; } = DarkSky.SkySource.Manual;

    /// <summary>Where <see cref="SkySqm"/> was set: it is only used near there.</summary>
    public double SkySqmLatitudeDeg { get; set; }
    public double SkySqmLongitudeDeg { get; set; }

    /// <summary>Tonight chooses by what the sky and telescope show, not by <see cref="PlannerMagnitudeLimit"/>.</summary>
    public bool PlannerAutoLimit { get; set; } = true;

    public double PlannerMinAltitudeDeg { get; set; } = 20;
    public double PlannerMagnitudeLimit { get; set; } = 10;
    public bool PlannerMessierOnly { get; set; }

    /// <summary>Download the weather forecast for the observing location from Open-Meteo.</summary>
    public bool WeatherEnabled { get; set; } = true;

    /// <summary>Download OpenStreetMap tiles for the Sky view's map.</summary>
    public bool MapTilesEnabled { get; set; } = true;

    /// <summary>Size of the Sky view's map.</summary>
    public MiniMapSize MapSize { get; set; } = MiniMapSize.Small;

    /// <summary>Download satellite orbits (no location is sent).</summary>
    public bool SatellitesEnabled { get; set; } = true;

    /// <summary>Download aircraft positions around the observing location (off until turned on, as it sends the location).</summary>
    public bool AircraftEnabled { get; set; }

    public AircraftSource AircraftSource { get; set; } = AircraftSource.AdsbLol;

    /// <summary>Address of the user's own ADS-B receiver (dump1090 / readsb), for <see cref="AircraftSource.LocalReceiver"/>.</summary>
    public string AircraftReceiverUrl { get; set; } = "";

    /// <summary>Look up each aircraft's model and route at adsbdb.com (sends its address and callsign, not the location).</summary>
    public bool AircraftLookupsEnabled { get; set; } = true;

    /// <summary>How far around the observer aircraft are listed (km).</summary>
    public double AircraftRadiusKm { get; set; } = 80;

    /// <summary>The fastest the mount is asked to turn while following a satellite or aircraft (°/s, per axis).</summary>
    public double FollowMaxRateDegPerSec { get; set; } = FollowLimits.DefaultMaxRateDegPerSec;

    /// <summary>Run the web server for the phone alignment assistant.</summary>
    public bool PhoneEnabled { get; set; }

    /// <summary>HTTPS port for the phone page; the next port up serves it to this PC only, without HTTPS.</summary>
    public int PhonePort { get; set; } = 8743;

    /// <summary>Pairing key in the phone page's address (the QR code), so only phones given it can move the telescope.</summary>
    public string PhoneKey { get; set; } = "";

    /// <summary>When set (screenshot/demo runs), nothing is written to disk.</summary>
    [JsonIgnore]
    public bool ReadOnly { get; set; }

    /// <summary>
    /// Where the desktop app keeps its settings (and the phone page's certificates): the user's
    /// application data folder (%APPDATA% on Windows, ~/.config on Linux).
    /// </summary>
    public static string Folder =>
        AppFolders.Roaming;

    /// <summary>
    /// The folder these settings were loaded from and are saved to, with this telescope's skyline next to them.
    /// Resolved only when used, so a settings object made for another folder never touches (or moves) the user's.
    /// </summary>
    [JsonIgnore]
    public string FolderPath
    {
        get => _folderPath ??= Folder;
        set => _folderPath = value;
    }

    private string? _folderPath;

    private string FilePath => Path.Combine(FolderPath, "settings.json");

    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    /// <param name="folder">The folder holding settings.json; the desktop app's (<see cref="Folder"/>) when null.</param>
    public static AppSettings Load(string? folder = null)
    {
        folder ??= Folder;
        var settings = new AppSettings { FolderPath = folder };
        try
        {
            if (File.Exists(settings.FilePath))
                settings = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(settings.FilePath), JsonOptions) ?? settings;
        }
        catch (Exception)
        {
            // Corrupt or unreadable settings: start from defaults.
        }
        settings.FolderPath = folder;
        return settings;
    }

    public void Save()
    {
        if (ReadOnly) return;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(this, JsonOptions));
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}
