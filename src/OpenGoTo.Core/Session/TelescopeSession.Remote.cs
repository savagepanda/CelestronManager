using OpenGoTo.Core.DarkSky;
using System.Globalization;
using OpenGoTo.Core.Astronomy;
using OpenGoTo.Core.Mount;
using OpenGoTo.Core.Phone;

namespace OpenGoTo.Core.Session;

/// <summary>
/// The phone remote: the server's tabs (Find object, Tonight, Weather, Alignment, Settings, Log) and
/// telescope panel as the phone sees them. Called on the UI thread by PhoneBridge.
/// <para>
/// Nobody may be at the server, so nothing here asks a question in the browser UI: the phone asks instead,
/// or anything that would need the PC to ask is refused (see <see cref="PhoneGotoAsync"/>).
/// </para>
/// </summary>
public partial class TelescopeSession
{
    private static readonly PhoneResult NotConnected = new(false, "The server isn't connected to the telescope.");

    internal PhoneRemoteState GetPhoneRemoteState() => new(
        ConnectionStatus,
        IsBusy,
        SelectedConnection.Kind.ToString(),
        MountState,
        IsTracking,
        MountRa,
        MountDec,
        MountAlt,
        MountAz,
        SelectedTitle,
        SelectedDetails,
        LocalTime,
        SiderealTime,
        SkyCondition,
        WeatherSummary,
        LocationNeedsSetting,
        _logSeq);

    private static PhoneObjectRow ToPhoneRow(ObjectRow r) => new(
        r.Id, r.Name.Length > 0 ? r.Name : r.Id, r.Type, r.Magnitude is { } m ? Math.Round(m, 2) : null, r.Constellation,
        Math.Round(r.AltDeg, 2), Math.Round(r.AzDeg, 2), r.AltText, r.AzText, r.Trend, r.TransitText, r.Remaining, r.Visibility);

    // --- Find object / Tonight ------------------------------------------------------------------

    /// <summary>Searches without touching the browser UI's own search box.</summary>
    internal IReadOnlyList<PhoneObjectRow> PhoneSearch(string query) => FindObjects(query).Select(ToPhoneRow).ToList();

    internal PhoneTonight PhoneTonight(bool refresh, PhoneTonightFilters? filters)
    {
        if (filters is not null)
        {
            ShowSolarSystem = filters.SolarSystem;
            ShowStars = filters.Stars;
            ShowGalaxies = filters.Galaxies;
            ShowClusters = filters.Clusters;
            ShowNebulae = filters.Nebulae;
            PlannerMessierOnly = filters.MessierOnly;
            PlannerMinAltitude = filters.MinAltitude;
            PlannerMagnitudeLimit = filters.MagnitudeLimit;
            if (filters.AutoLimit is { } auto) PlannerAutoLimit = auto;
        }
        if (refresh) RefreshTonight();
        return new PhoneTonight(
            new PhoneTonightFilters(ShowSolarSystem, ShowStars, ShowGalaxies, ShowClusters, ShowNebulae, PlannerMessierOnly,
                PlannerMinAltitude, PlannerMagnitudeLimit, PlannerAutoLimit),
            TonightSummary,
            Tonight.Select(ToPhoneRow).ToList());
    }

    // --- Sky darkness ---------------------------------------------------------------------------

    internal PhoneDarkness PhoneDarkness() => new(SkyQualityText, SkyInputText.Length > 0, DarknessChart());

    /// <summary>A star count: the faintest chart that matched, for the field at <paramref name="altDeg"/>, <paramref name="azDeg"/>.</summary>
    internal PhoneResult PhoneStarCount(double faintestSeen, double altDeg, double azDeg)
    {
        if (!double.IsFinite(faintestSeen) || faintestSeen is < 1 or > 8 || !double.IsFinite(altDeg) || altDeg is < 0 or > 90 || !double.IsFinite(azDeg))
            return new PhoneResult(false, "That count could not be used.");
        var sky = ApplyStarCount(faintestSeen, new HorizontalCoordinates(altDeg, AstroMath.Normalize360(azDeg)));
        return new PhoneResult(true, $"Your sky: Bortle {sky.Bortle} ({DarkSky.SkyBrightness.BortleName(sky.Bortle)}), SQM {sky.Sqm:0.0}. Tonight now uses it.");
    }

    /// <summary>What the camera measured, for the phone; keeps a usable reading for <see cref="PhoneUseCameraSky"/>.</summary>
    internal PhoneCameraSky PhoneCameraSky(CameraSkyReading r, string? savedAs)
    {
        string kept = savedAs is null ? "" : $" (picture kept as {savedAs}.bin)";
        if (!r.Ok || r.SiteSqm is not { } sqm)
        {
            _cameraReading = null;
            AddLog($"Sky darkness from the phone's camera: {r.Problem}{kept}");
            string seen = r.Spots > 0 ? $"{r.Spots} stars found in the picture" + (r.Matched > 0 ? $", {r.Matched} recognised." : ".") : "";
            return new PhoneCameraSky(false, r.Problem, null, null, false, seen);
        }
        _cameraReading = r.AtLeast ? null : r;
        int bortle = SkyBrightness.BortleFromSqm(sqm);
        string message = r.AtLeast
            ? $"Darker than the camera can measure: at least SQM {sqm:0.0} (Bortle {bortle} or darker). Counting stars can tell how much darker."
            : $"Your sky: Bortle {bortle} ({SkyBrightness.BortleName(bortle)}), SQM {sqm:0.0}.";
        var detail = new List<string>
        {
            $"Measured against {r.Measured} stars, which agree to ±{r.Scatter:0.00} mag; the picture's centre was " +
            $"{r.CentreAltDeg:0}° up, {HorizontalCoordinates.CompassPoint(r.CentreAzDeg ?? 0)}, and it spans {r.FovDeg:0}°.",
        };
        if (r.SqmThere is { } there && Math.Abs(there - sqm) >= 0.05)
            detail.Add($"Moonlight and twilight taken out (it read SQM {there:0.0} as it was).");
        if (r.CentreAltDeg < 40) detail.Add("It was pointed low, where haze adds glow; straight up gives a truer reading.");
        if (r.Scatter > 0.3) detail.Add("The stars disagree a lot, so take it as rough.");
        AddLog($"Sky darkness from the phone's camera: {message} {string.Join(" ", detail)}{kept}");
        return new PhoneCameraSky(true, message, sqm, bortle, !r.AtLeast, string.Join(" ", detail));
    }

    internal PhoneResult PhoneUseCameraSky()
    {
        if (_cameraReading?.SiteSqm is not { } sqm) return new PhoneResult(false, "There's no camera reading to use.");
        _cameraReading = null;
        SetSkyOverride(sqm, SkySource.Camera);
        return new PhoneResult(true, $"Using your camera reading: {SiteSky.Describe()}. Tonight now uses it.");
    }

    internal PhoneResult PhoneUseAtlasSky()
    {
        UseAtlasSky();
        return new PhoneResult(true, $"Using the light-pollution atlas: {SiteSky.Describe()}.");
    }

    // --- Satellites -----------------------------------------------------------------------------

    /// <summary>The visible passes (at most 100), soonest first, with how bright each gets and which eyepiece to use.</summary>
    internal PhoneSatellites PhoneSatellites() => new(
        SatellitesEnabled,
        SatelliteStatus,
        SatellitePassRows().Where(p => p.Visible).Take(100).Select(p => new PhoneSatellitePass(
            p.Id, p.Name, p.Info.What, p.StartUtc, p.PeakUtc, p.EndUtc,
            Math.Round(p.StartAzDeg, 1), Math.Round(p.PeakAltDeg, 1), Math.Round(p.PeakAzDeg, 1), Math.Round(p.EndAzDeg, 1),
            p.VisibleFromUtc!.Value, p.VisibleToUtc!.Value,
            p.PeakMagnitude is { } m ? Math.Round(m, 1) : null, p.MagnitudeEstimated, p.Eyepiece)).ToList());

    // --- Weather --------------------------------------------------------------------------------

    internal async Task<PhoneWeather> PhoneWeatherAsync(bool refresh)
    {
        if (refresh && WeatherEnabled) await RefreshWeatherCommand.ExecuteAsync(null);
        return new PhoneWeather(WeatherEnabled, IsFetchingWeather, WeatherSummary, WeatherOutlook, WeatherStatus,
            WeatherHours.Select(h => new PhoneWeatherHour(h.Time, h.IsDark, h.Conditions, h.Score, h.Rating, h.CloudText, h.Layers,
                h.Precipitation, h.TemperatureAndDewPoint, h.Humidity, h.Wind)).ToList());
    }

    // --- Alignment and skyline ------------------------------------------------------------------

    internal PhoneAlignment PhoneAlignment()
    {
        RefreshAlignmentStars();
        return new PhoneAlignment(IsConnected, IsAuxConnection, AlignmentInfo, [.. SyncPoints],
            AlignmentStars.Select(ToPhoneRow).ToList(), HorizonStatus, HasHorizon);
    }

    internal PhoneResult PhoneClearAlignment()
    {
        if (_mount is null) return NotConnected;
        bool aux = _mount is AuxMount;
        ClearAlignment();
        return new(aux, LastMessage);
    }

    /// <summary>The phone has already asked, so unlike Clear skyline in the browser UI this doesn't.</summary>
    internal PhoneResult PhoneClearHorizon()
    {
        if (Horizon.IsEmpty) return new(true, "There is no skyline to clear.");
        HorizonStore.Remove(Site);
        AddLog("Phone: skyline cleared for this location.");
        RefreshAfterHorizonChange();
        return new(true, "Skyline cleared.");
    }

    // --- Settings -------------------------------------------------------------------------------

    internal PhoneSettings PhoneSettings() => new(
        LatitudeText, LongitudeText, ElevationText, !LocationNeedsSetting,
        MinGotoAltitude, MaxGotoAltitude, ReverseAzimuthButtons, ReverseAltitudeButtons,
        WeatherEnabled, NightMode,
        SelectedConnection.Kind.ToString(),
        ConnectionOptions.Select(o => new PhoneConnectionOption(o.Kind.ToString(), o.Label,
            o.UsesAscomDriver ? $"Uses the ASCOM driver picked on the server: {SelectedAscomDriver?.Name ?? "none yet"}." : o.Help,
            o.UsesNetwork, o.UsesSerial)).ToList(),
        Host, Port, SerialPort, [.. SerialPorts]);

    /// <summary>Saves what the phone changed, checked like the browser UI's Save settings button.</summary>
    internal PhoneResult PhoneSaveSettings(PhoneSettingsUpdate u)
    {
        if (u.WeatherEnabled is { } weather) WeatherEnabled = weather;
        if (u.NightMode is { } night) NightMode = night;
        bool form = u.Latitude is not null || u.Longitude is not null || u.Elevation is not null ||
                    u.MinGotoAltitude is not null || u.MaxGotoAltitude is not null ||
                    u.ReverseAzimuthButtons is not null || u.ReverseAltitudeButtons is not null;
        if (!form) return new(true, "Saved.");

        string latText = u.Latitude?.Trim() ?? LatitudeText;
        string lonText = u.Longitude?.Trim() ?? LongitudeText;
        string elevText = u.Elevation?.Trim() ?? ElevationText;
        double minGoto = u.MinGotoAltitude ?? MinGotoAltitude;
        double maxGoto = u.MaxGotoAltitude ?? MaxGotoAltitude;
        if (CheckSettings(latText, lonText, minGoto, maxGoto, out double lat, out double lon) is { } error) return new(false, error);
        if (elevText.Length > 0 && !double.TryParse(elevText, NumberStyles.Float, CultureInfo.InvariantCulture, out _))
            return new(false, "Elevation must be a number of metres, e.g. 120.");

        LatitudeText = latText;
        LongitudeText = lonText;
        ElevationText = elevText;
        MinGotoAltitude = minGoto;
        MaxGotoAltitude = maxGoto;
        if (u.ReverseAzimuthButtons is { } revAz) ReverseAzimuthButtons = revAz;
        if (u.ReverseAltitudeButtons is { } revAlt) ReverseAltitudeButtons = revAlt;
        ApplySettings(lat, lon);
        return new(true, $"Saved on the server. Location {lat:0.00000}, {lon:0.00000}.");
    }

    // --- Telescope ------------------------------------------------------------------------------

    internal async Task<PhoneResult> PhoneSetTrackingAsync(bool on)
    {
        if (_mount is not { } mount) return NotConnected;
        try
        {
            await mount.SetTrackingAsync(on, Timeout(5));
        }
        catch (InvalidOperationException ex)
        {
            AddLog(ex.Message, isError: true);
            return new(false, ex.Message);
        }
        catch (Exception ex) when (ex is TimeoutException or OperationCanceledException or IOException)
        {
            AddLog($"The telescope did not respond: {ex.Message}", isError: true);
            return new(false, "The telescope did not respond.");
        }
        _suppressTrackingSet = true;
        IsTracking = on;
        _suppressTrackingSet = false;
        AddLog(on ? "Phone: tracking on." : "Phone: tracking off.");
        return new(true, on ? "Tracking on." : "Tracking off.");
    }

    internal async Task<PhoneResult> PhoneConnectAsync(PhoneConnectRequest r)
    {
        if (IsConnected) return new(true, "Already connected.");
        if (IsBusy) return new(false, "Already connecting...");
        if (r.Kind is { Length: > 0 } k)
        {
            if (!Enum.TryParse<ConnectionKind>(k, out var kind) || !Enum.IsDefined(kind)) return new(false, "Unknown connection type.");
            SelectedConnection = ConnectionOptions.First(o => o.Kind == kind);
        }
        if (r.Host is { } host && host.Trim().Length > 0) Host = host.Trim();
        if (r.Port is { Length: > 0 } portText)
        {
            if (!int.TryParse(portText.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out int port) || port is < 1 or > 65535)
                return new(false, "The port must be a number from 1 to 65535.");
            Port = port.ToString(CultureInfo.InvariantCulture);
        }
        if (r.SerialPort is { Length: > 0 } serial) SerialPort = serial;
        AddLog($"Phone: connecting ({SelectedConnection.Label})...");
        await ConnectAsync();
        return IsConnected ? new(true, $"Connected: {_mount?.Description}") : new(false, LastMessage);
    }

    internal async Task<PhoneResult> PhoneDisconnectAsync()
    {
        if (!IsConnected) return new(true, "Not connected.");
        await DisconnectAsync();
        return new(true, "Disconnected.");
    }

    // --- Log ------------------------------------------------------------------------------------

    internal IReadOnlyList<PhoneLogEntry> PhoneLog() =>
        Log.Take(200).Select(e => new PhoneLogEntry(e.TimeText, e.Message, e.IsError)).ToList();
}
