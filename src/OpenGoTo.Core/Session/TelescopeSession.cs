using System.Collections.ObjectModel;
using System.Globalization;
using OpenGoTo.Core.Astronomy;
using OpenGoTo.Core.Catalog;
using OpenGoTo.Core.Mount;
using OpenGoTo.Core.Simulation;
using OpenGoTo.Core.Weather;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace OpenGoTo.Core.Session;

/// <summary>
/// Everything the app does, without a user interface: the telescope connection, the selected object,
/// search, Tonight, alignment, the skyline, weather, settings, the log and the phone remote. The server runs
/// one per telescope and serves it to the browser UI and the phone page.
/// <para>
/// All members are used on one thread: the synchronization context passed in (a UI thread, or
/// a <see cref="SessionContext"/>). Timers and mount events come back to it, so there are no locks.
/// Questions for the user go through <see cref="IUserPrompt"/>.
/// </para>
/// </summary>
public partial class TelescopeSession : ObservableObject
{
    private readonly AppSettings _settings;
    private readonly SynchronizationContext _context;
    private readonly IUserPrompt _prompt;
    private readonly SessionTimer _statusTimer;
    private readonly SessionTimer _clockTimer;
    private readonly SessionTimer _weatherTimer;
    private readonly OpenMeteoClient _weatherClient = new();
    private CancellationTokenSource? _weatherFetch;
    private IMount? _mount;
    private IAsyncDisposable? _simulator;
    private bool _polling;
    private int _pollFailures;
    private readonly HashSet<MountAxis> _movingAxes = [];

    /// <param name="context">The thread everything runs on; the current one when null (it must have a synchronization context).</param>
    public TelescopeSession(AppSettings settings, IUserPrompt prompt, SynchronizationContext? context = null)
    {
        _settings = settings;
        _prompt = prompt;
        _context = context ?? SynchronizationContext.Current
            ?? throw new InvalidOperationException("TelescopeSession needs a synchronization context: create it on a UI thread or inside a SessionContext.");
        Catalog = ObjectCatalog.LoadEmbedded();

        _selectedConnection = ConnectionOptions.First(o => o.Kind == settings.Connection);
        _host = settings.Host;
        _port = settings.Port.ToString(CultureInfo.InvariantCulture);
        _serialPort = settings.SerialPort;
        _alpacaDevice = settings.AlpacaDevice.ToString(CultureInfo.InvariantCulture);
        _slewRate = settings.SlewRate;
        _latitudeText = settings.LatitudeDeg.ToString("0.000000", CultureInfo.InvariantCulture);
        _longitudeText = settings.LongitudeDeg.ToString("0.000000", CultureInfo.InvariantCulture);
        _elevationText = settings.ElevationM.ToString("0", CultureInfo.InvariantCulture);
        (_minGotoAltitude, _maxGotoAltitude) = UsableGotoLimits(settings.MinGotoAltitudeDeg, settings.MaxGotoAltitudeDeg);
        InitSafety();
        _reverseAzimuthButtons = settings.ReverseAzimuthButtons;
        _reverseAltitudeButtons = settings.ReverseAltitudeButtons;
        _nightMode = settings.NightMode;
        _plannerMinAltitude = settings.PlannerMinAltitudeDeg;
        _plannerMagnitudeLimit = settings.PlannerMagnitudeLimit;
        _plannerMessierOnly = settings.PlannerMessierOnly;
        _plannerAutoLimit = settings.PlannerAutoLimit;
        _weatherEnabled = settings.WeatherEnabled;
        _mapTilesEnabled = settings.MapTilesEnabled;
        _mapSize = settings.MapSize;
        RefreshSerialPorts();
        RefreshAscomDrivers();

        _statusTimer = new SessionTimer(_context, TimeSpan.FromSeconds(1), PollStatusAsync);
        _clockTimer = new SessionTimer(_context, TimeSpan.FromSeconds(1), UpdateClock);
        _clockTimer.Start();
        UpdateClock();
        _weatherTimer = new SessionTimer(_context, TimeSpan.FromMinutes(30), RefreshWeatherAsync);

        RefreshTonight();
        RefreshAlignmentStars();
        UpdateSearchResults();
        AddLog($"Loaded {Catalog.Objects.Count:N0} objects.");
        if (!settings.LocationConfirmed)
            AddLog("Set your observing location on the Settings tab - positions depend on it.", isError: true);
        if (WeatherEnabled)
        {
            _weatherTimer.Start();
            _ = RefreshWeatherAsync();
        }
        else
        {
            WeatherStatus = "Weather download is off (Settings).";
        }
        InitMovers();
    }

    /// <summary>The settings this session reads and saves (also the UI's own preferences).</summary>
    public AppSettings Settings => _settings;

    /// <summary>How the session asks the user things.</summary>
    public IUserPrompt Prompt => _prompt;

    /// <summary>The thread the session runs on; post to it to use the session from elsewhere.</summary>
    public SynchronizationContext Context => _context;

    public ObjectCatalog Catalog { get; }
    public ObserverLocation Site => new(_settings.LatitudeDeg, _settings.LongitudeDeg, _settings.ElevationM);
    public bool LocationNeedsSetting => !_settings.LocationConfirmed;

    // --- connection ---------------------------------------------------------------------

    public IReadOnlyList<ConnectionOption> ConnectionOptions => ConnectionOption.All;
    public ObservableCollection<string> SerialPorts { get; } = [];

    [ObservableProperty] private ConnectionOption _selectedConnection;
    [ObservableProperty] private string _host;
    [ObservableProperty] private string _port;
    [ObservableProperty] private string _serialPort;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanConnect), nameof(IsAuxConnection), nameof(PadUpHint), nameof(PadDownHint), nameof(PadLeftHint), nameof(PadRightHint))]
    private bool _isConnected;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanConnect))]
    private bool _isBusy;

    [ObservableProperty] private string _connectionStatus = "Not connected";

    public bool CanConnect => !IsConnected && !IsBusy;
    public bool IsAuxConnection => _mount is AuxMount;

    // The arrow pad turns RA/Dec on an equatorial mount.
    private bool IsEquatorialMount => _mount?.IsEquatorial == true;

    /// <summary>The connected mount is equatorial (the arrow pad turns RA and Dec).</summary>
    public bool IsEquatorial => IsEquatorialMount;
    public string PadUpHint => IsEquatorialMount ? "Up (declination axis +)" : "Up (altitude +)";
    public string PadDownHint => IsEquatorialMount ? "Down (declination axis -)" : "Down (altitude -)";
    public string PadLeftHint => IsEquatorialMount ? "Left (RA axis -)" : "Left (azimuth -)";
    public string PadRightHint => IsEquatorialMount ? "Right (RA axis +)" : "Right (azimuth +)";

    partial void OnSelectedConnectionChanged(ConnectionOption value)
    {
        // Moving between network connections, swap in the new one's usual address if the old one's is showing.
        if (value.DefaultAddress is not { } address) return;
        bool showingOtherDefault = ConnectionOptions.Any(o => o.Kind != value.Kind && o.DefaultAddress is { } d &&
            d.Port.ToString(CultureInfo.InvariantCulture) == Port && string.Equals(d.Host, Host.Trim(), StringComparison.OrdinalIgnoreCase));
        if (!showingOtherDefault) return;
        Host = address.Host;
        Port = address.Port.ToString(CultureInfo.InvariantCulture);
    }

    // --- ASCOM -------------------------------------------------------------------------------

    public ObservableCollection<AscomDriverInfo> AscomDrivers { get; } = [];
    public ObservableCollection<AlpacaTelescopeInfo> AlpacaFound { get; } = [];
    [ObservableProperty] private AscomDriverInfo? _selectedAscomDriver;
    [ObservableProperty] private AlpacaTelescopeInfo? _selectedAlpacaFound;
    [ObservableProperty] private bool _hasAlpacaFound;
    [ObservableProperty] private string _alpacaDevice;
    [ObservableProperty] private string _ascomNote = "";
    [ObservableProperty] private string _alpacaNote = "";
    [ObservableProperty] private bool _isFindingAlpaca;

    [RelayCommand]
    private void RefreshAscomDrivers()
    {
        string wanted = SelectedAscomDriver?.ProgId ?? _settings.AscomDriver;
        AscomDrivers.Clear();
        foreach (var d in AscomMount.InstalledDrivers()) AscomDrivers.Add(d);
        SelectedAscomDriver = AscomDrivers.FirstOrDefault(d => d.ProgId == wanted) ?? AscomDrivers.FirstOrDefault();
        AscomNote = AscomDrivers.Count == 0
            ? "No ASCOM telescope drivers found. Install the ASCOM Platform (ascom-standards.org) and your mount's driver, then press ↻."
            : "";
    }

    [RelayCommand]
    private async Task AscomSetupAsync()
    {
        if (SelectedAscomDriver is not { } driver) return;
        try
        {
            await AscomMount.ShowSetupDialogAsync(driver.ProgId);
        }
        catch (Exception ex)
        {
            AddLog($"Couldn't open {driver.Name}'s settings: {ex.Message}", isError: true);
        }
    }

    [RelayCommand]
    private async Task FindAlpacaAsync()
    {
        IsFindingAlpaca = true;
        AlpacaNote = "Looking for Alpaca telescopes...";
        try
        {
            var found = await AscomMount.DiscoverAlpacaAsync(Timeout(10));
            AlpacaFound.Clear();
            foreach (var f in found) AlpacaFound.Add(f);
            HasAlpacaFound = AlpacaFound.Count > 0;
            SelectedAlpacaFound = AlpacaFound.FirstOrDefault();
            AlpacaNote = found.Count switch
            {
                0 => "No Alpaca telescopes answered. Check it is on and on this network, or enter its address.",
                1 => "Found 1 telescope.",
                _ => $"Found {found.Count} telescopes; pick one.",
            };
        }
        catch (Exception ex)
        {
            AlpacaNote = $"Search failed: {ex.Message}";
        }
        finally
        {
            IsFindingAlpaca = false;
        }
    }

    partial void OnSelectedAlpacaFoundChanged(AlpacaTelescopeInfo? value)
    {
        if (value is null) return;
        Host = value.Host;
        Port = value.Port.ToString(CultureInfo.InvariantCulture);
        AlpacaDevice = value.DeviceNumber.ToString(CultureInfo.InvariantCulture);
    }

    // --- Evolution mounts on the router ---------------------------------------------------------

    public ObservableCollection<FoundMount> MountsFound { get; } = [];
    [ObservableProperty] private FoundMount? _selectedMountFound;
    [ObservableProperty] private string _mountsNote = "";
    [ObservableProperty] private bool _isFindingMounts;

    /// <summary>
    /// Looks for Evolution mounts on this computer's networks, so a mount whose address the router
    /// changed can be found again. Mounts other telescopes here are connected to are left out.
    /// </summary>
    [RelayCommand]
    private async Task FindMountsAsync()
    {
        IsFindingMounts = true;
        MountsNote = "Looking for mounts on this network...";
        try
        {
            var inUse = TcpTransport.OpenHosts(AuxMount.DefaultWifiPort);
            var found = await EvolutionFinder.FindAsync(inUse, Timeout(60));
            MountsFound.Clear();
            foreach (var f in found) MountsFound.Add(f);
            string current = Host.Trim();
            SelectedMountFound = MountsFound.FirstOrDefault(m => m.Host == current) ?? (MountsFound.Count == 1 ? MountsFound[0] : null);
            string others = inUse.Count switch
            {
                0 => "",
                1 => " The mount another telescope here is connected to isn't listed.",
                _ => $" The {inUse.Count} mounts other telescopes here are connected to aren't listed.",
            };
            MountsNote = found.Count switch
            {
                0 => "No mounts answered. Check the mount is on, its WiFi switch is DOWN, and this computer is on the same router." + others,
                _ when found.Any(m => m.Host == current) => $"Found {Plural(found.Count, "mount")}. This telescope's address, {current}, is one of them." + others,
                1 => "Found 1 mount." + others,
                _ => $"Found {found.Count} mounts; pick yours. Not sure which? Turn the others off, or check the router's list of devices." + others,
            };
        }
        catch (Exception ex)
        {
            MountsNote = $"Search failed: {ex.Message}";
        }
        finally
        {
            IsFindingMounts = false;
        }
    }

    private static string Plural(int n, string what) => n == 1 ? $"1 {what}" : $"{n} {what}s";

    partial void OnSelectedMountFoundChanged(FoundMount? value)
    {
        if (value is null) return;
        Host = value.Host;
        Port = AuxMount.DefaultWifiPort.ToString(CultureInfo.InvariantCulture);
    }

    [RelayCommand]
    private void RefreshSerialPorts()
    {
        SerialPorts.Clear();
        foreach (var p in SerialTransport.AvailablePorts()) SerialPorts.Add(p);
        if (SerialPorts.Count > 0 && !SerialPorts.Contains(SerialPort)) SerialPort = SerialPorts[0];
    }

    [RelayCommand]
    private async Task ConnectAsync()
    {
        if (IsConnected) return;
        IsBusy = true;
        ConnectionStatus = "Connecting...";
        ResetSafetyForConnection();
        try
        {
            _mount = await CreateMountAsync();
            _mount.ConnectionLost += OnConnectionLost;
            ApplySafetyToMount();
            if (_mount is AuxMount aux)
            {
                aux.Log += (_, msg) => _context.Post(_ => AddLog(msg, msg.Contains("failed")), null);
            }
            if (_mount is AscomMount ascom)
                ascom.Log += (_, msg) => _context.Post(_ => AddLog(msg), null);
            // ASCOM drivers may open a serial port and talk to the mount, or show their own window first.
            await _mount.ConnectAsync(Timeout(_mount is AscomMount ? 60 : 15));
            IsConnected = true;
            ConnectionStatus = "Connected";
            AddLog($"Connected: {_mount.Description}");
            if (_mount is AuxMount)
                AddLog("WiFi/AUX mode: centre a bright star, select it and press Align on selected (Alignment, in the header) before using GoTo.");
            SaveConnectionSettings();
            _pollFailures = 0;
            _statusTimer.Start();
            await PollStatusAsync();
            OnPropertyChanged(nameof(IsAuxConnection));
            RefreshSyncPoints();
        }
        catch (Exception ex)
        {
            AddLog($"Connection failed: {ex.Message}", isError: true);
            ConnectionStatus = "Not connected";
            await CleanupMountAsync();
        }
        finally
        {
            IsBusy = false;
        }
    }

    private async Task<IMount> CreateMountAsync()
    {
        Func<ObserverLocation> site = () => Site;
        int port = int.TryParse(Port, out int p) ? p : AuxMount.DefaultWifiPort;
        switch (SelectedConnection.Kind)
        {
            case ConnectionKind.WifiAux:
                return new AuxMount(new TcpTransport(Host.Trim(), port), site);
            case ConnectionKind.NexStarTcp:
                return new NexStarMount(new TcpTransport(Host.Trim(), port), site);
            case ConnectionKind.HandControllerUsb:
                return new NexStarMount(new SerialTransport(SerialPort, NexStarMount.DefaultBaudRate), site);
            case ConnectionKind.AuxSerial:
                return new AuxMount(new SerialTransport(SerialPort, AuxMount.DefaultSerialBaudRate), site);
            case ConnectionKind.SimulatorAux:
            {
                var sim = new AuxSimulator();
                sim.Start();
                _simulator = sim;
                await Task.Yield();
                return new AuxMount(new TcpTransport("127.0.0.1", sim.Port), site);
            }
            case ConnectionKind.AscomDriver:
                if (SelectedAscomDriver is not { } driver)
                    throw new InvalidOperationException(AscomDrivers.Count == 0
                        ? "No ASCOM telescope drivers are installed. Install the ASCOM Platform and your mount's driver."
                        : "Pick an ASCOM driver first.");
                return AscomMount.ForDriver(driver.ProgId, site);
            case ConnectionKind.Alpaca:
            {
                int device = int.TryParse(AlpacaDevice, out int d) ? d : 0;
                return AscomMount.ForAlpaca(Host.Trim(), int.TryParse(Port, out int ap) ? ap : AscomMount.DefaultAlpacaPort, device, site);
            }
            case ConnectionKind.SimulatorAlpaca:
            {
                var sim = new AlpacaSimulator { SiteLatitude = Site.LatitudeDeg, SiteLongitude = Site.LongitudeDeg };
                await sim.StartAsync();
                _simulator = sim;
                return AscomMount.ForAlpaca("127.0.0.1", sim.Port, 0, site);
            }
            case ConnectionKind.SimulatorHandController:
            {
                var sim = new NexStarSimulator();
                sim.Start();
                _simulator = sim;
                return new NexStarMount(new TcpTransport("127.0.0.1", sim.Port), site);
            }
            default:
                throw new InvalidOperationException("Unknown connection type.");
        }
    }

    [RelayCommand]
    private async Task DisconnectAsync()
    {
        IsBusy = true;
        await CleanupMountAsync();
        AddLog("Disconnected.");
        IsBusy = false;
    }

    private void OnConnectionLost(object? sender, Exception ex)
    {
        _context.Post(async _ =>
        {
            if (!ReferenceEquals(sender, _mount)) return;
            AddLog($"Connection lost: {ex.Message}", isError: true);
            await CleanupMountAsync();
        }, null);
    }

    private async Task CleanupMountAsync()
    {
        _statusTimer.Stop();
        _movingAxes.Clear(); // or an arrow held when the connection went would never move again
        var mount = _mount;
        _mount = null;
        if (mount is not null)
        {
            mount.ConnectionLost -= OnConnectionLost;
            try { await mount.DisposeAsync(); } catch (Exception) { }
        }
        if (_simulator is not null)
        {
            await _simulator.DisposeAsync();
            _simulator = null;
        }
        IsConnected = false;
        ConnectionStatus = "Not connected";
        MountState = "-";
        MountRa = MountDec = MountAlt = MountAz = "-";
        TelescopePosition = null;
        IsSlewing = false;
        AlignmentInfo = "";
        IsFollowing = false;
        FollowText = "";
        FollowTargetId = null;
        _lastStatus = null;
        _phoneSyncs.Clear();
        OnPropertyChanged(nameof(IsAuxConnection));
        SyncPoints.Clear();
    }

    /// <summary>Developer aid used by the --screenshot option ("--sim-ascom"): connect to the simulated ASCOM mount and GoTo a star that is up.</summary>
    public async Task ConnectToAscomSimulatorForDemoAsync()
    {
        SelectedConnection = ConnectionOptions.First(o => o.Kind == ConnectionKind.SimulatorAlpaca);
        await ConnectAsync();
        SelectedObject = AlignmentStars.FirstOrDefault();
        await GotoAsync();
        await Task.Delay(2500);
        await PollStatusAsync();
    }

    /// <summary>Developer aid used by the --screenshot option: connect to the simulator and show some activity.</summary>
    public async Task ConnectToSimulatorForDemoAsync()
    {
        SelectedConnection = ConnectionOptions.First(o => o.Kind == ConnectionKind.SimulatorAux);
        await ConnectAsync();
        if (AlignmentStars.Count > 0)
        {
            SelectedObject = AlignmentStars[0];
            await SyncOnSelectedAsync(); // no question in screenshot runs
        }
        SelectedObject = SearchResults.FirstOrDefault(r => r.Id == "M 31") ?? SearchResults.FirstOrDefault();
    }

    public async Task ShutdownAsync()
    {
        _clockTimer.Stop();
        _weatherTimer.Stop();
        _statusTimer.Stop();
        _weatherFetch?.Cancel();
        StopMovers();
        await CleanupMountAsync();
    }

    private void SaveConnectionSettings()
    {
        _settings.Connection = SelectedConnection.Kind;
        _settings.Host = Host.Trim();
        if (int.TryParse(Port, out int p)) _settings.Port = p;
        _settings.SerialPort = SerialPort;
        if (SelectedAscomDriver is { } driver) _settings.AscomDriver = driver.ProgId;
        if (int.TryParse(AlpacaDevice, out int device)) _settings.AlpacaDevice = device;
        _settings.Save();
    }

    private static CancellationToken Timeout(int seconds) => new CancellationTokenSource(TimeSpan.FromSeconds(seconds)).Token;

    // --- status -------------------------------------------------------------------------

    [ObservableProperty] private string _mountRa = "-";
    [ObservableProperty] private string _mountDec = "-";
    [ObservableProperty] private string _mountAlt = "-";
    [ObservableProperty] private string _mountAz = "-";
    [ObservableProperty] private string _mountState = "-";
    [ObservableProperty] private string _alignmentInfo = "";
    [ObservableProperty] private bool _isTracking;
    /// <summary>Where the telescope is pointing (for the sky and 3D views); null when not connected.</summary>
    [ObservableProperty] private HorizontalCoordinates? _telescopePosition;
    [ObservableProperty] private bool _isSlewing;
    [ObservableProperty] private string _localTime = "";
    [ObservableProperty] private string _siderealTime = "";
    [ObservableProperty] private string _skyCondition = "";
    private bool _suppressTrackingSet;

    private void UpdateClock()
    {
        var now = DateTime.UtcNow;
        LocalTime = now.ToLocalTime().ToString("HH:mm:ss");
        SiderealTime = TimeSpan.FromHours(Transforms.LocalSiderealDeg(now, Site.LongitudeDeg) / 15).ToString(@"hh\:mm\:ss");
        if (now.Second % 30 == 0 || SkyCondition.Length == 0)
        {
            SkyCondition = TonightPlanner.GetSkyCondition(Site, now) switch
            {
                Core.Catalog.SkyCondition.Daylight => "Daylight",
                Core.Catalog.SkyCondition.CivilTwilight => "Civil twilight",
                Core.Catalog.SkyCondition.NauticalTwilight => "Nautical twilight",
                Core.Catalog.SkyCondition.AstronomicalTwilight => "Astronomical twilight",
                _ => "Dark sky",
            };
        }
    }

    private async Task PollStatusAsync()
    {
        if (_polling || _mount is null) return;
        _polling = true;
        try
        {
            var s = await _mount.GetStatusAsync(Timeout(8));
            _pollFailures = 0;
            _lastStatus = s;
            MountRa = AstroMath.FormatHours(s.Position.RaHours);
            MountDec = AstroMath.FormatDegrees(s.Position.DecDeg);
            MountAlt = AstroMath.FormatDegrees(s.Horizontal.AltDeg);
            MountAz = $"{AstroMath.FormatDegrees(s.Horizontal.AzDeg, signed: false)} {HorizontalCoordinates.CompassPoint(s.Horizontal.AzDeg)}";
            MountState = s.IsSlewing ? "Slewing" : s.IsTracking ? "Tracking" : "Stopped";
            TelescopePosition = s.Horizontal;
            IsSlewing = s.IsSlewing;
            AlignmentInfo = s.AlignmentInfo;
            _suppressTrackingSet = true;
            IsTracking = s.IsTracking || (s.IsSlewing && IsTracking);
            _suppressTrackingSet = false;
            ConnectionStatus = "Connected";
            UpdateFollowState();
            await WatchSunAsync(s);
            await WatchAltitudeLimitsAsync(s);
        }
        catch (Exception ex) when (ex is TimeoutException or OperationCanceledException or IOException or InvalidOperationException or FormatException)
        {
            if (++_pollFailures == 3) AddLog($"Telescope is not responding: {ex.Message}", isError: true);
            ConnectionStatus = "Not responding...";
        }
        finally
        {
            _polling = false;
        }
    }

    partial void OnIsTrackingChanged(bool value)
    {
        if (_suppressTrackingSet || _mount is null) return;
        _ = RunMountActionAsync(m => m.SetTrackingAsync(value, Timeout(5)), value ? "Tracking on." : "Tracking off.");
    }

    // --- manual slewing -------------------------------------------------------------------

    [ObservableProperty] private int _slewRate;
    [ObservableProperty] private bool _reverseAzimuthButtons;
    [ObservableProperty] private bool _reverseAltitudeButtons;

    partial void OnSlewRateChanged(int value) { _settings.SlewRate = value; _settings.Save(); }

    /// <summary>Called by the arrow buttons/keys. direction: +1 up/right, -1 down/left.</summary>
    public async Task StartMoveAsync(MountAxis axis, int direction)
    {
        if (_mount is null || !_movingAxes.Add(axis)) return;
        bool reverse = axis == MountAxis.Azimuth ? ReverseAzimuthButtons : ReverseAltitudeButtons;
        if (NudgeFollower(axis, direction * (reverse ? -1 : 1))) return;
        int rate = direction * SlewRate * (reverse ? -1 : 1);
        await RunMountActionAsync(m => m.MoveAxisAsync(axis, rate, Timeout(5)), null);
    }

    public async Task StopMoveAsync(MountAxis axis)
    {
        if (_mount is null || !_movingAxes.Remove(axis)) return;
        if (NudgeFollower(axis, 0)) return;
        await StopReliablyAsync(m => m.MoveAxisAsync(axis, 0, Timeout(5)), null);
    }

    [RelayCommand]
    private async Task AbortAsync()
    {
        _movingAxes.Clear();
        await StopReliablyAsync(m => m.AbortAsync(Timeout(5)), "Stopped.");
    }

    // --- selected object / GoTo / Sync ------------------------------------------------------

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelection))]
    private ObjectRow? _selectedObject;

    [ObservableProperty] private string _selectedTitle = "Nothing selected";
    [ObservableProperty] private string _selectedDetails = "Pick an object from Search, Tonight or Alignment.";

    public bool HasSelection => SelectedObject is not null;

    /// <summary>Selects an object picked outside the lists (e.g. clicked on the sky chart).</summary>
    public void SelectObject(CelestialObject obj)
    {
        if (SelectedObject?.Object == obj) return;
        var now = DateTime.UtcNow;
        SelectedObject = new ObjectRow(TonightPlanner.Evaluate(obj, Site, now, MinGotoAltitude, Horizon, SkyNow(now), ApertureMm));
    }

    partial void OnSelectedObjectChanged(ObjectRow? value)
    {
        UpdateSelectedDetails();
        _selectionSeq++; // the phone assistant follows the selection
    }

    private void UpdateSelectedDetails()
    {
        if (SelectedObject is null)
        {
            SelectedTitle = "Nothing selected";
            SelectedDetails = "Pick an object from Search, Tonight or Alignment.";
            return;
        }
        var obj = SelectedObject.Object;
        var now = DateTime.UtcNow;
        var v = TonightPlanner.Evaluate(obj, Site, now, MinGotoAltitude, Horizon, SkyNow(now), ApertureMm);
        var eqNow = obj.GetPositionOfDate(now, Site);
        var lines = new List<string>
        {
            $"{CelestialObject.KindLabel(obj.Kind)}{(obj.Constellation.Length > 0 ? " in " + obj.Constellation : "")}" +
            (v.Magnitude is { } m ? $", magnitude {m:0.0}" : ""),
        };
        if (obj is FixedObject f) lines.Add($"J2000  RA {AstroMath.FormatHours(f.J2000.RaHours)}   Dec {AstroMath.FormatDegrees(f.J2000.DecDeg)}");
        lines.Add($"Now    RA {AstroMath.FormatHours(eqNow.RaHours)}   Dec {AstroMath.FormatDegrees(eqNow.DecDeg)}");
        lines.Add($"Altitude {v.Horizontal.AltDeg:0.0}°, azimuth {v.Horizontal.AzDeg:0.0}° ({HorizontalCoordinates.CompassPoint(v.Horizontal.AzDeg)})" +
                  (v.Horizontal.AltDeg < 0 ? "  - below the horizon" : v.Rising ? ", rising" : ", setting") +
                  (SkylineNote(v.Horizontal) is { Length: > 0 } skyline ? $"  - {skyline}" : "") +
                  (v.Horizontal.AltDeg > MaxGotoAltitude ? $"  - above the GoTo limit of {MaxGotoAltitude:0}°" : ""));
        lines.Add($"Highest at {v.TransitUtc.ToLocalTime():HH:mm} (altitude {v.TransitAltitudeDeg:0}°)");
        if (obj is SolarSystemObject ss && ss.Body != SolarSystemBody.Sun)
            lines.Add($"{SolarSystem.Compute(ss.Body, now, Site).IlluminatedFraction * 100:0}% illuminated");
        if (VisibilityLine(v) is { } visibility) lines.Add(visibility);
        lines.Add(EyepieceLine(obj, now));
        var aliases = obj.Aliases.Where(a => a != obj.Id && a != obj.Name).Take(5).ToList();
        if (aliases.Count > 0) lines.Add("Also: " + string.Join(", ", aliases));
        SelectedTitle = obj.DisplayName;
        SelectedDetails = string.Join(Environment.NewLine, lines);
    }

    [RelayCommand]
    private async Task GotoAsync()
    {
        if (SelectedObject is null) return;
        if (_mount is null) { AddLog("Connect to the telescope first.", isError: true); return; }
        var obj = SelectedObject.Object;
        var now = DateTime.UtcNow;
        var hz = obj.GetHorizontal(now, Site);
        if (!CheckGotoAltitude(hz, obj.DisplayName)) return;
        if (!await ConfirmClearOfSkylineAsync(hz, obj.DisplayName)) return;
        if (!await ConfirmSunSafetyAsync(obj, now)) return;
        if (_mount is null) return; // disconnected while the question was up

        var target = obj.GetPositionOfDate(now, Site);
        await RunMountActionAsync(m => m.GotoAsync(target, Timeout(10)), $"Slewing to {obj.DisplayName}...");
    }

    /// <summary>Why a GoTo to this altitude is not allowed (outside the Settings limits), or null if it is.</summary>
    public string? GotoAltitudeProblem(double altDeg) => GotoAltitudeLimits.Problem(altDeg, GotoMinDeg, GotoMaxDeg);

    /// <summary>Tells the user and returns false if the target is outside the GoTo altitude limits.</summary>
    private bool CheckGotoAltitude(HorizontalCoordinates hz, string name)
    {
        if (GotoAltitudeProblem(hz.AltDeg) is not { } problem) return true;
        _prompt.Notify(hz.AltDeg < GotoMinDeg ? "Too low" : "Too high",
            $"{name} is at altitude {hz.AltDeg:0.0}°, {problem}.\n\nThe limits can be changed in Settings.", PromptStyle.Warning);
        return false;
    }

    private async Task<bool> ConfirmSunSafetyAsync(CelestialObject obj, DateTime utc)
    {
        if (obj.Kind == ObjectKind.Sun)
        {
            bool fitted = await _prompt.ConfirmAsync("Solar safety",
                "DANGER: Never look at the Sun through the telescope or finder without a certified full-aperture solar filter. " +
                "Permanent eye damage and damage to the telescope can occur instantly.\n\n" +
                "Is a proper solar filter securely fitted to the front of the telescope, and the finder covered?",
                PromptStyle.Warning);
            if (fitted) TurnSunProtectionOff("a solar filter is fitted");
            return fitted;
        }
        return await ConfirmNotNearSunAsync(obj.GetHorizontal(utc, Site), obj.DisplayName, utc);
    }

    /// <summary>
    /// Asks before slewing within 20° of the Sun while it is up (unless Sun protection is already off,
    /// a filter confirmed). Yes means a filter is fitted, so it turns Sun protection off.
    /// </summary>
    private async Task<bool> ConfirmNotNearSunAsync(HorizontalCoordinates target, string name, DateTime utc)
    {
        if (!SunProtection) return true;
        var sunHz = new SolarSystemObject(SolarSystemBody.Sun).GetHorizontal(utc, Site);
        double sep = target.SeparationTo(sunHz);
        if (sunHz.AltDeg > -1 && sep < 20)
        {
            bool fitted = await _prompt.ConfirmAsync("Near the Sun",
                $"{name} is only {sep:0}° from the Sun, which is above the horizon. The telescope could swing across " +
                "or near the Sun on the way.\n\nContinue only if the telescope has a solar filter fitted. Continue?",
                PromptStyle.Warning);
            if (fitted) TurnSunProtectionOff("a solar filter is fitted");
            return fitted;
        }
        return true;
    }

    /// <summary>The Align buttons: asks first, since aligning on the wrong object throws GoTo off.</summary>
    [RelayCommand]
    private async Task SyncAsync()
    {
        if (SelectedObject is null || _mount is null) return;
        if (!await ConfirmSyncAsync(SelectedObject.Object)) return;
        await SyncOnSelectedAsync();
    }

    /// <summary>
    /// Asks whether <paramref name="obj"/> really is centred in the eyepiece. Once aligned, also says how
    /// far away the telescope thinks it is pointing, which gives away a wrong star.
    /// </summary>
    private Task<bool> ConfirmSyncAsync(CelestialObject obj)
    {
        string message = $"Align on {obj.DisplayName}?\n\nOnly do this if {obj.Name} is centred in the eyepiece right now. " +
                         "The telescope's pointing will be corrected to match it; aligning on the wrong object will throw GoTo off.";
        if (TelescopePosition is { } scope && (_lastStatus?.IsAligned ?? false))
        {
            double sep = scope.SeparationTo(obj.GetHorizontal(DateTime.UtcNow, Site));
            if (sep >= 1)
                message += $"\n\nThe telescope thinks it is pointing {sep:0.#}° away from {obj.Name}.";
        }
        return _prompt.ConfirmAsync("Align", message, PromptStyle.Question);
    }

    private async Task SyncOnSelectedAsync()
    {
        if (SelectedObject is null || _mount is null) return;
        var obj = SelectedObject.Object;
        var target = obj.GetPositionOfDate(DateTime.UtcNow, Site);
        await RunMountActionAsync(async m =>
        {
            await m.SyncAsync(target, Timeout(10));
            if (m is AuxMount aux) aux.Alignment.LabelLastPoint(obj.DisplayName);
        }, $"Aligned on {obj.DisplayName}.");
        RefreshSyncPoints();
        await PollStatusAsync();
    }

    /// <summary>Selects an object and slews to it (sky view right-click menu).</summary>
    public async Task SlewToAsync(CelestialObject obj)
    {
        SelectObject(obj);
        await GotoAsync();
    }

    /// <summary>Slews to a point on the sky (RA/Dec of date), e.g. empty sky right-clicked in the sky view.</summary>
    public async Task SlewToPositionAsync(EquatorialCoordinates target)
    {
        if (_mount is null) { AddLog("Connect to the telescope first.", isError: true); return; }
        var now = DateTime.UtcNow;
        var hz = Transforms.ToHorizontal(target, Site, now);
        string name = $"RA {AstroMath.FormatHours(target.RaHours)}  Dec {AstroMath.FormatDegrees(target.DecDeg)}";
        if (!CheckGotoAltitude(hz, "That point")) return;
        if (!await ConfirmClearOfSkylineAsync(hz, "That point")) return;
        if (!await ConfirmNotNearSunAsync(hz, "That point", now)) return;
        await RunMountActionAsync(m => m.GotoAsync(target, Timeout(10)), $"Slewing to {name}...");
    }

    /// <summary>Selects an object the user has centred in the eyepiece and syncs on it (sky view right-click menu).</summary>
    public async Task AlignOnAsync(CelestialObject obj)
    {
        if (_mount is null || !await ConfirmSyncAsync(obj)) return;
        SelectObject(obj);
        await SyncOnSelectedAsync();
    }

    private async Task RunMountActionAsync(Func<IMount, Task> action, string? successMessage)
    {
        var mount = _mount;
        if (mount is null) return;
        try
        {
            await action(mount);
            if (successMessage is not null) AddLog(successMessage);
        }
        catch (InvalidOperationException ex)
        {
            AddLog(ex.Message, isError: true);
            _prompt.Notify("OpenGoTo", ex.Message, PromptStyle.Information);
        }
        catch (Exception ex) when (ex is TimeoutException or OperationCanceledException or IOException)
        {
            AddLog($"The telescope did not respond: {ex.Message}", isError: true);
        }
    }

    // --- search ---------------------------------------------------------------------------

    [ObservableProperty] private string _searchText = "";
    public ObservableCollection<ObjectRow> SearchResults { get; } = [];

    partial void OnSearchTextChanged(string value) => UpdateSearchResults();

    private void UpdateSearchResults() => ReplaceRows(SearchResults, FindObjects(SearchText));

    /// <summary>Objects matching <paramref name="text"/>; the planets and the Messier list when it is empty.</summary>
    private List<ObjectRow> FindObjects(string text)
    {
        var now = DateTime.UtcNow;
        IEnumerable<CelestialObject> found = string.IsNullOrWhiteSpace(text)
            ? Catalog.Objects.Where(o => o is SolarSystemObject { Body: not SolarSystemBody.Sun })
                .Concat(Catalog.Objects.Where(o => o.Id.StartsWith("M ", StringComparison.Ordinal)).OrderBy(o => int.Parse(o.Id[2..])))
            : Catalog.Search(text, 150);
        var sky = SkyNow(now);
        return found.Select(o => new ObjectRow(TonightPlanner.Evaluate(o, Site, now, MinGotoAltitude, Horizon, sky, ApertureMm))).ToList();
    }

    /// <summary>
    /// Refills a list without losing the selection: a list drops its selected row when its rows are
    /// replaced, which would otherwise clear the selected object every time positions are refreshed.
    /// </summary>
    private void ReplaceRows(ObservableCollection<ObjectRow> list, IEnumerable<ObjectRow> rows)
    {
        var keep = SelectedObject;
        list.Clear();
        foreach (var r in rows) list.Add(r);
        if (keep is not null && SelectedObject is null) SelectedObject = keep;
    }

    // --- tonight ----------------------------------------------------------------------------

    [ObservableProperty] private double _plannerMinAltitude;
    [ObservableProperty] private double _plannerMagnitudeLimit;
    [ObservableProperty] private bool _plannerMessierOnly;
    [ObservableProperty] private bool _showSolarSystem = true;
    [ObservableProperty] private bool _showStars;
    [ObservableProperty] private bool _showGalaxies = true;
    [ObservableProperty] private bool _showClusters = true;
    [ObservableProperty] private bool _showNebulae = true;
    [ObservableProperty] private string _tonightSummary = "";
    public ObservableCollection<ObjectRow> Tonight { get; } = [];

    [RelayCommand]
    private void RefreshTonight()
    {
        var cats = ObjectCategory.None;
        if (ShowSolarSystem) cats |= ObjectCategory.SolarSystem;
        if (ShowStars) cats |= ObjectCategory.Stars;
        if (ShowGalaxies) cats |= ObjectCategory.Galaxies;
        if (ShowClusters) cats |= ObjectCategory.Clusters | ObjectCategory.Other;
        if (ShowNebulae) cats |= ObjectCategory.Nebulae;
        var options = new PlannerOptions
        {
            MinAltitudeDeg = PlannerMinAltitude,
            MagnitudeLimit = PlannerMagnitudeLimit,
            MessierOnly = PlannerMessierOnly,
            Categories = cats,
            MaxResults = 400,
            Horizon = Horizon,
            ApertureMm = ApertureMm,
            AutoLimit = PlannerAutoLimit,
            Sky = SkyNow(DateTime.UtcNow),
        };
        var now = DateTime.UtcNow;
        var list = TonightPlanner.GetVisible(Catalog, Site, now, options);
        ReplaceRows(Tonight, list.Select(v => new ObjectRow(v)));
        string where = $"above {PlannerMinAltitude:0}°{(HasHorizon ? ", clear of your skyline," : "")}";
        TonightSummary = (PlannerAutoLimit
                             ? $"{list.Count} objects {where} that your {ApertureMm:0} mm telescope should show at {now.ToLocalTime():HH:mm}, easiest first. "
                             : $"{list.Count} objects {where} and brighter than magnitude {PlannerMagnitudeLimit:0.#} at {now.ToLocalTime():HH:mm}. ")
                         + SkyNowText(options.Sky!);

        _settings.PlannerMinAltitudeDeg = PlannerMinAltitude;
        _settings.PlannerMagnitudeLimit = PlannerMagnitudeLimit;
        _settings.PlannerMessierOnly = PlannerMessierOnly;
        _settings.Save();
    }

    // --- alignment -------------------------------------------------------------------------

    public ObservableCollection<ObjectRow> AlignmentStars { get; } = [];
    public ObservableCollection<string> SyncPoints { get; } = [];

    [RelayCommand]
    private void RefreshAlignmentStars()
    {
        ReplaceRows(AlignmentStars, Core.Catalog.AlignmentStars.Candidates(Catalog, Site, DateTime.UtcNow, horizon: Horizon).Select(s => new ObjectRow(s)));
    }

    /// <summary>The fitted alignment's numbers, as name / value rows for the Alignment page.</summary>
    public ObservableCollection<AlignmentValue> AlignmentValues { get; } = [];

    /// <summary>Fine-tuning is possible on a WiFi / AUX connection once aligned on at least one star.</summary>
    [ObservableProperty] private bool _canFineTune;
    [ObservableProperty] private string _altCorrectionText = "0′";
    [ObservableProperty] private string _azCorrectionText = "0′";

    /// <summary>Fine-tuning step sizes in arcminutes; <see cref="CorrectionStepIndex"/> picks one.</summary>
    public static IReadOnlyList<string> CorrectionStepLabels { get; } = ["1′", "5′", "15′", "1°"];
    private static readonly double[] CorrectionSteps = [1, 5, 15, 60];
    [ObservableProperty] private int _correctionStepIndex = 1;

    /// <summary>
    /// Refreshes everything the Alignment page shows: the points aligned on (with how far the fitted
    /// model misses each, once there are 3+), the model's numbers and the manual correction.
    /// </summary>
    private void RefreshSyncPoints()
    {
        SyncPoints.Clear();
        AlignmentValues.Clear();
        if (_mount is not AuxMount aux)
        {
            CanFineTune = false;
            AltCorrectionText = AzCorrectionText = "0′";
            if (_mount is not null)
                AlignmentValues.Add(new("Pointing model", _mount is AscomMount ? "kept by the mount's driver" : "kept in the hand controller"));
            return;
        }

        var model = aux.Alignment;
        int i = 1;
        foreach (var p in model.Points)
        {
            string name = p.Label.Length > 0 ? p.Label : "Alignment point";
            string fit = model.Points.Count >= 3 ? $"   fit error {model.ErrorArcmin(p):0.0}′" : "";
            SyncPoints.Add($"{i++}.  {name}   Alt {p.SkyAltDeg:0.0}°  Az {p.SkyAzDeg:0.0}° {HorizontalCoordinates.CompassPoint(p.SkyAzDeg)}{fit}");
        }

        int n = model.Points.Count;
        if (n > 0)
        {
            AlignmentValues.Add(new("Model", n switch
            {
                1 => "1 star: assumes a level mount",
                2 => "2 stars: exact fit, measures the tilt",
                _ => $"{n} stars: best fit",
            }));
            AlignmentValues.Add(new("Azimuth zero", $"{model.AzimuthZeroDeg:0.00}°  (where the azimuth motor's zero points)"));
            AlignmentValues.Add(new("Altitude index", $"{model.AltitudeIndexDeg:+0.00;-0.00;0.00}°"));
            AlignmentValues.Add(new("Mount tilt", n >= 2
                ? $"{model.TiltDeg:0.00}° towards {HorizontalCoordinates.CompassPoint(model.TiltTowardsDeg)} ({model.TiltTowardsDeg:0}°)"
                : "not measured (needs 2 stars)"));
            AlignmentValues.Add(new("Azimuth motor", n >= 3 ? (model.AzimuthSign > 0 ? "normal direction" : "reversed") : "assumed normal (3 stars check it)"));
            AlignmentValues.Add(new("Fit error (RMS)", n >= 3 ? $"{model.RmsArcmin:0.0}′" : "needs 3 stars"));
            AlignmentValues.Add(new("Fine-tuning", model.HasCorrection
                ? $"alt {model.AltCorrectionArcmin:+0.#;-0.#;0}′, az {model.AzCorrectionArcmin:+0.#;-0.#;0}′"
                : "none"));
        }
        CanFineTune = model.IsAligned;
        AltCorrectionText = $"{model.AltCorrectionArcmin:+0.#;-0.#;0}′";
        AzCorrectionText = $"{model.AzCorrectionArcmin:+0.#;-0.#;0}′";
    }

    /// <summary>
    /// Fine-tunes the alignment by one step in a direction (as on the slew pad: Up, Down, Left, Right,
    /// following the reverse-buttons settings). The telescope moves with the correction, so nudge until
    /// the star is centred; later GoTos use it too. A new alignment point resets it.
    /// </summary>
    [RelayCommand]
    private void NudgeAlignment(string direction)
    {
        if (_mount is not AuxMount { Alignment.IsAligned: true } aux) return;
        double step = CorrectionSteps[Math.Clamp(CorrectionStepIndex, 0, CorrectionSteps.Length - 1)];
        double alt = aux.Alignment.AltCorrectionArcmin, az = aux.Alignment.AzCorrectionArcmin;
        double altSign = ReverseAltitudeButtons ? -1 : 1, azSign = ReverseAzimuthButtons ? -1 : 1;
        switch (direction)
        {
            case "Up": alt += step * altSign; break;
            case "Down": alt -= step * altSign; break;
            case "Left": az -= step * azSign; break;
            case "Right": az += step * azSign; break;
            default: return;
        }
        _ = ApplyCorrectionAsync(aux, alt, az, null);
    }

    [RelayCommand]
    private void ResetCorrection()
    {
        if (_mount is AuxMount { Alignment.HasCorrection: true } aux)
            _ = ApplyCorrectionAsync(aux, 0, 0, "Alignment fine-tuning reset.");
    }

    private async Task ApplyCorrectionAsync(AuxMount aux, double altArcmin, double azArcmin, string? message)
    {
        // The model takes the new values at once (before the first await), so quick repeated
        // nudges add up; the telescope then follows.
        var task = RunMountActionAsync(_ => aux.SetPointingCorrectionAsync(altArcmin, azArcmin, Timeout(5)), message);
        RefreshSyncPoints();
        await task;
    }

    [RelayCommand]
    private void ClearAlignment()
    {
        if (_mount is null) return;
        _mount.ClearAlignment();
        _phoneSyncs.Clear();
        RefreshSyncPoints();
        AddLog(_mount is AuxMount ? "Alignment cleared."
            : _mount is AscomMount ? "Alignment is kept by the mount's driver; nothing to clear here."
            : "Alignment is kept in the hand controller; nothing to clear here.");
    }

    // --- settings ----------------------------------------------------------------------------

    [ObservableProperty] private string _latitudeText;
    [ObservableProperty] private string _longitudeText;
    [ObservableProperty] private string _elevationText;
    [ObservableProperty] private double _minGotoAltitude;
    [ObservableProperty] private double _maxGotoAltitude;
    [ObservableProperty] private bool _nightMode;

    partial void OnNightModeChanged(bool value)
    {
        _settings.NightMode = value;
        _settings.Save();
    }

    /// <summary>Download OpenStreetMap tiles for the Sky view's map (tiles already downloaded are always shown).</summary>
    [ObservableProperty] private bool _mapTilesEnabled;

    /// <summary>Size of the Sky view's map (remembered between runs).</summary>
    [ObservableProperty] private MiniMapSize _mapSize;

    partial void OnMapSizeChanged(MiniMapSize value)
    {
        _settings.MapSize = value;
        _settings.Save();
    }

    partial void OnMapTilesEnabledChanged(bool value)
    {
        _settings.MapTilesEnabled = value;
        _settings.Save();
    }

    [RelayCommand]
    private void SaveSettings()
    {
        if (CheckSettings(LatitudeText, LongitudeText, MinGotoAltitude, MaxGotoAltitude, out double lat, out double lon) is { } error)
        {
            _prompt.Notify("Settings", error, PromptStyle.Warning);
            return;
        }
        ApplySettings(lat, lon);
    }

    /// <summary>Why these settings can't be saved, or null (with the location parsed) if they can.</summary>
    private static string? CheckSettings(string latText, string lonText, double minGoto, double maxGoto, out double lat, out double lon)
    {
        lon = 0;
        if (!AstroMath.TryParseSexagesimal(latText, out lat) || Math.Abs(lat) > 90)
            return "Latitude must be between -90 and 90 (north positive), e.g. 51.4769 or 51 28 37.";
        if (!AstroMath.TryParseSexagesimal(lonText, out lon) || Math.Abs(lon) > 180)
            return "Longitude must be between -180 and 180 (EAST positive, west negative), e.g. -0.0005 or -74 0 21.";
        return GotoAltitudeLimits.Validate(minGoto, maxGoto);
    }

    /// <summary>Saves the Settings tab (already checked) and updates everything that depends on it.</summary>
    private void ApplySettings(double lat, double lon)
    {
        double.TryParse(ElevationText, NumberStyles.Float, CultureInfo.InvariantCulture, out double elev);
        _settings.LatitudeDeg = lat;
        _settings.LongitudeDeg = lon;
        _settings.ElevationM = elev;
        _settings.LocationConfirmed = true;
        _settings.MinGotoAltitudeDeg = MinGotoAltitude;
        _settings.MaxGotoAltitudeDeg = MaxGotoAltitude;
        _settings.ReverseAzimuthButtons = ReverseAzimuthButtons;
        _settings.ReverseAltitudeButtons = ReverseAltitudeButtons;
        _settings.Save();
        AddLog($"Settings saved. Location {lat:0.0000}, {lon:0.0000}.");
        OnLocationChanged(lat, lon);
    }

    /// <summary>Sets the observing location (picked on the map) and saves it. Other settings are left as saved.</summary>
    public void SetLocation(double lat, double lon)
    {
        _settings.LatitudeDeg = lat;
        _settings.LongitudeDeg = lon;
        _settings.LocationConfirmed = true;
        _settings.Save();
        LatitudeText = lat.ToString("0.000000", CultureInfo.InvariantCulture);
        LongitudeText = lon.ToString("0.000000", CultureInfo.InvariantCulture);
        AddLog($"Location set from the map: {lat:0.000000}, {lon:0.000000}.");
        OnLocationChanged(lat, lon);
    }

    /// <summary>Updates everything that depends on where you are.</summary>
    private void OnLocationChanged(double lat, double lon)
    {
        OnPropertyChanged(nameof(LocationNeedsSetting));
        OnPropertyChanged(nameof(Site));
        OnPropertyChanged(nameof(SiteSky)); // the atlas, or a sky set by hand near here
        OnPropertyChanged(nameof(SkyQualityText));
        OnPropertyChanged(nameof(SkyInputText));
        OnHorizonChanged(); // each location has its own skyline
        ApplySafetyToMount(); // ...and its own landmarks
        RefreshTonight();
        RefreshAlignmentStars();
        UpdateSearchResults();
        UpdateClock();
        if (WeatherEnabled && (Weather is null || Math.Abs(Weather.LatitudeDeg - lat) > 0.05 || Math.Abs(Weather.LongitudeDeg - lon) > 0.05))
            _ = RefreshWeatherAsync();
        _aircraft.Clear();
        _ = RefreshSatellitesAsync();
    }

    // --- weather -----------------------------------------------------------------------------

    /// <summary>The forecast for the observing location; null until downloaded (or when switched off).</summary>
    [ObservableProperty] private WeatherForecast? _weather;
    [ObservableProperty] private string _weatherSummary = "";
    [ObservableProperty] private string _weatherStatus = "";
    [ObservableProperty] private string _weatherOutlook = "";
    [ObservableProperty] private bool _weatherEnabled;
    [ObservableProperty] private bool _isFetchingWeather;
    public ObservableCollection<WeatherRow> WeatherHours { get; } = [];
    public string WeatherAttribution => OpenMeteoClient.Attribution;

    partial void OnWeatherEnabledChanged(bool value)
    {
        _settings.WeatherEnabled = value;
        _settings.Save();
        if (value)
        {
            _weatherTimer.Start();
            _ = RefreshWeatherAsync();
        }
        else
        {
            _weatherTimer.Stop();
            _weatherFetch?.Cancel();
            Weather = null;
            WeatherHours.Clear();
            WeatherSummary = WeatherOutlook = "";
            WeatherStatus = "Weather download is off (Settings).";
        }
    }

    [RelayCommand]
    private async Task RefreshWeatherAsync()
    {
        if (!WeatherEnabled) return;
        _weatherFetch?.Cancel();
        var cts = _weatherFetch = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var site = Site;
        IsFetchingWeather = true;
        WeatherStatus = "Downloading the forecast...";
        try
        {
            var forecast = await _weatherClient.FetchAsync(site.LatitudeDeg, site.LongitudeDeg, cts.Token);
            if (cts.IsCancellationRequested) return;
            Weather = forecast;
            UpdateWeatherViews();
        }
        catch (Exception ex) when (ex is System.Net.Http.HttpRequestException or OperationCanceledException or FormatException or System.Text.Json.JsonException or KeyNotFoundException or InvalidOperationException)
        {
            if (cts.IsCancellationRequested && !ReferenceEquals(_weatherFetch, cts)) return; // superseded
            string why = ex is OperationCanceledException ? "timed out" : ex.Message;
            WeatherStatus = Weather is null
                ? $"Could not download the forecast: {why}"
                : $"Could not update the forecast ({why}); showing the one from {Weather.FetchedUtc.ToLocalTime():HH:mm}.";
            AddLog($"Weather: could not download the forecast: {why}", isError: true);
        }
        finally
        {
            if (ReferenceEquals(_weatherFetch, cts)) IsFetchingWeather = false;
        }
    }

    /// <summary>Developer aid used by the --screenshot option: show a saved forecast instead of downloading one.</summary>
    public void LoadWeatherForDemo(string openMeteoJson)
    {
        _weatherTimer.Stop();
        _weatherFetch?.Cancel();
        IsFetchingWeather = false;
        Weather = WeatherForecast.ParseOpenMeteo(openMeteoJson, DateTime.UtcNow);
        UpdateWeatherViews();
    }

    /// <summary>Refreshes the header summary, the hourly table and the outlook from the current forecast.</summary>
    private void UpdateWeatherViews()
    {
        if (Weather is not { } f) return;
        var now = DateTime.UtcNow;
        WeatherSummary = f.At(now) is { } current ? WeatherFormat.Short(current) : "";
        WeatherStatus = $"Forecast for {f.LatitudeDeg:0.00}, {f.LongitudeDeg:0.00}, downloaded {f.FetchedUtc.ToLocalTime():HH:mm}. {OpenMeteoClient.Attribution}.";

        var hourStart = new DateTime(now.Year, now.Month, now.Day, now.Hour, 0, 0, DateTimeKind.Utc);
        var rows = f.Hours.Where(h => h.TimeUtc >= hourStart && h.TimeUtc < hourStart.AddHours(48))
            .Select(h => new WeatherRow(h, IsDark(h.TimeUtc)))
            .ToList();
        WeatherHours.Clear();
        foreach (var r in rows) WeatherHours.Add(r);
        WeatherOutlook = DescribeOutlook(rows.Where(r => r.Sample.TimeUtc < now.AddHours(24)).ToList());
    }

    private bool IsDark(DateTime utc) =>
        TonightPlanner.GetSkyCondition(Site, utc) is Core.Catalog.SkyCondition.Dark or Core.Catalog.SkyCondition.AstronomicalTwilight;

    /// <summary>The longest run of dark hours rated Good or better in the next 24 hours.</summary>
    private static string DescribeOutlook(IReadOnlyList<WeatherRow> rows)
    {
        var dark = rows.Where(r => r.IsDark).ToList();
        if (dark.Count == 0) return "No dark hours in the next 24 hours.";
        (int start, int length) best = (-1, 0);
        for (int i = 0; i < rows.Count; i++)
        {
            int j = i;
            while (j < rows.Count && rows[j].IsDark && rows[j].Score >= 60) j++;
            if (j - i > best.length) best = (i, j - i);
        }
        if (best.length == 0)
        {
            var top = dark.MaxBy(r => r.Score)!;
            return $"No clear dark hours forecast in the next 24 hours. Best: {top.Time} ({top.Rating}, cloud {top.CloudText}).";
        }
        var run = rows.Skip(best.start).Take(best.length).ToList();
        var end = run[^1].Sample.TimeUtc.AddHours(1).ToLocalTime();
        return $"Best dark window: {run[0].Sample.TimeUtc.ToLocalTime():ddd HH:mm} - {end:HH:mm} " +
               $"({best.length} h, cloud {run.Average(r => r.Clouds):0}% on average, {WeatherSample.RatingFor((int)run.Average(r => r.Score))}).";
    }

    // --- log ---------------------------------------------------------------------------------

    public ObservableCollection<LogEntry> Log { get; } = [];
    private int _logSeq;

    /// <summary>Goes up with every log line (so a browser knows when to reload the log).</summary>
    public int LogSeq => _logSeq;

    /// <summary>Goes up every time the selection changes (so a browser can follow it).</summary>
    public int SelectionSeq => _selectionSeq;
    [ObservableProperty] private string _lastMessage = "";

    public void AddLog(string message, bool isError = false)
    {
        Log.Insert(0, new LogEntry(DateTime.Now, message, isError));
        _logSeq++;
        while (Log.Count > 300) Log.RemoveAt(Log.Count - 1);
        LastMessage = message;
    }

    /// <summary>Refreshes positions in the visible lists (called every minute by the window).</summary>
    public void RefreshPositions()
    {
        UpdateSelectedDetails();
        RefreshAlignmentStars();
        UpdateWeatherViews();
    }
}
