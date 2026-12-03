using OpenGoTo.Core.Aircraft;
using OpenGoTo.Core.Astronomy;
using OpenGoTo.Core.Catalog;
using OpenGoTo.Core.Mount;
using OpenGoTo.Core.Satellites;
using OpenGoTo.Core.Tracking;
using CommunityToolkit.Mvvm.ComponentModel;

namespace OpenGoTo.Core.Session;

/// <summary>A satellite pass, as listed.</summary>
public sealed record SatellitePassRow(
    string Id, string Name, int CatalogNumber,
    DateTime StartUtc, DateTime PeakUtc, DateTime EndUtc,
    double StartAzDeg, double PeakAltDeg, double PeakAzDeg, double EndAzDeg,
    bool Visible, DateTime? VisibleFromUtc, DateTime? VisibleToUtc,
    bool FullyFollowable, bool Followable, double PeakRateDegPerSec, string FollowText, SatelliteInfo Info,
    double? PeakMagnitude = null, bool MagnitudeEstimated = false, string? Eyepiece = null);

/// <summary>An aircraft near the observer, as listed: where it is and whether the telescope can follow it.</summary>
public sealed record AircraftRow(
    string Id, string Name, string? Type, string? Registration,
    double RangeKm, double GroundDistanceKm, double HeightM, bool HeightIsGps, double SpeedKmh, double TrackDeg,
    double AltDeg, double AzDeg, double RateNowDegPerSec, FollowIssue IssueNow, bool CanFollowNow, string FollowText, double AgeSeconds,
    AircraftAbout? About, string? Eyepiece = null);

/// <summary>A point on a moving thing's path for the sky view: Unix milliseconds, altitude, azimuth.</summary>
public sealed record SkyPathPoint(long Ms, double Alt, double Az);

/// <summary>
/// A satellite or aircraft to draw on the sky, with its path a little either side of now, and what it is if known;
/// for a lit satellite, how bright it looks now.
/// </summary>
public sealed record SkyMover(string Id, string Name, string Kind, bool Lit, FollowIssue Issue, IReadOnlyList<SkyPathPoint> Path,
    SatelliteInfo? Info = null, AircraftAbout? About = null, double? Magnitude = null, bool MagnitudeEstimated = false,
    string? Eyepiece = null);

/// <summary>Satellites and aircraft: the lists, and following them with the telescope.</summary>
public partial class TelescopeSession
{
    private static readonly TimeSpan PassWindow = TimeSpan.FromHours(24);
    private SessionTimer? _satelliteTimer;
    private SessionTimer? _aircraftTimer;
    private IReadOnlyList<Tle> _elements = [];
    private IReadOnlyList<SatellitePass> _passes = [];
    private string _passesKey = "";
    private DateTime _passesUtc = DateTime.MinValue;
    private bool _computingPasses;
    private readonly AdsbClient _adsb = new();
    private readonly Dictionary<string, AircraftTarget> _aircraft = [];
    private DateTime _aircraftWantedUntil = DateTime.MinValue;
    private DateTime _aircraftFetchedUtc = DateTime.MinValue;
    private TimeSpan _aircraftBackOff = TimeSpan.Zero;
    private bool _fetchingAircraft;

    [ObservableProperty] private string _satelliteStatus = "";
    [ObservableProperty] private string _aircraftStatus = "";

    /// <summary>What the telescope is following, e.g. "Following ISS (ZARYA): alt 34°, ..."; empty when it isn't.</summary>
    [ObservableProperty] private string _followText = "";
    [ObservableProperty] private bool _isFollowing;
    [ObservableProperty] private string? _followTargetId;

    public bool SatellitesEnabled
    {
        get => _settings.SatellitesEnabled;
        set
        {
            if (_settings.SatellitesEnabled == value) return;
            _settings.SatellitesEnabled = value;
            _settings.Save();
            OnPropertyChanged();
            if (value) _ = RefreshSatellitesAsync();
        }
    }

    public bool AircraftEnabled
    {
        get => _settings.AircraftEnabled;
        set
        {
            if (_settings.AircraftEnabled == value) return;
            _settings.AircraftEnabled = value;
            _settings.Save();
            OnPropertyChanged();
            if (!value)
            {
                _aircraft.Clear();
                AircraftStatus = "Aircraft are off.";
            }
            else
            {
                WantAircraft();
            }
        }
    }

    public AircraftSource AircraftSource
    {
        get => _settings.AircraftSource;
        set { _settings.AircraftSource = value; _settings.Save(); _aircraft.Clear(); OnPropertyChanged(); }
    }

    public string AircraftReceiverUrl
    {
        get => _settings.AircraftReceiverUrl;
        set { _settings.AircraftReceiverUrl = value.Trim(); _settings.Save(); OnPropertyChanged(); }
    }

    public bool AircraftLookupsEnabled
    {
        get => _settings.AircraftLookupsEnabled;
        set { _settings.AircraftLookupsEnabled = value; _settings.Save(); OnPropertyChanged(); }
    }

    /// <summary>What an aircraft is and where it flies, if looked up (and lookups are on); asks for it if not yet.</summary>
    private AircraftAbout? AboutAircraft(AircraftReport r) =>
        AircraftLookupsEnabled ? AircraftAbout.From(AircraftLookup.Shared.Get(r.Hex, r.Callsign), r.LatDeg, r.LonDeg) : null;

    public double AircraftRadiusKm
    {
        get => _settings.AircraftRadiusKm;
        set { _settings.AircraftRadiusKm = Math.Clamp(value, 5, 400); _settings.Save(); OnPropertyChanged(); }
    }

    public double FollowMaxRate
    {
        get => _settings.FollowMaxRateDegPerSec;
        set
        {
            _settings.FollowMaxRateDegPerSec = Math.Clamp(value, 0.5, 4.4);
            _settings.Save();
            OnPropertyChanged();
            _ = RefreshSatellitesAsync(); // the passes' "can follow" depends on it
        }
    }

    /// <summary>What limits following now: the speed setting, the GoTo altitude limits, the skyline and Sun protection.</summary>
    public FollowLimits FollowLimits => new(FollowMaxRate, GotoMinDeg, GotoMaxDeg, HasHorizon ? Horizon : null, Sun: FollowSunGuard());

    /// <summary>Why the connected telescope can't follow satellites and aircraft, or null if it can (or isn't connected).</summary>
    public string? FollowUnsupportedReason => _mount?.FollowUnsupportedReason;

    private void InitMovers()
    {
        _satelliteTimer = new SessionTimer(_context, TimeSpan.FromMinutes(10), () => RefreshSatellitesAsync());
        _aircraftTimer = new SessionTimer(_context, TimeSpan.FromSeconds(2), PollAircraftAsync);
        _aircraftTimer.Start();
        AircraftStatus = AircraftEnabled ? "" : "Aircraft are off.";
        if (SatellitesEnabled)
        {
            _satelliteTimer.Start();
            _ = RefreshSatellitesAsync();
        }
        else
        {
            SatelliteStatus = "Satellite downloads are off (Settings).";
        }
    }

    private void StopMovers()
    {
        _satelliteTimer?.Stop();
        _aircraftTimer?.Stop();
    }

    // --- satellites ------------------------------------------------------------------------------

    /// <summary>
    /// Gets the orbits (downloading them if old) and works out the passes for the next day, on a
    /// background thread. Does nothing if the passes are recent and nothing they depend on changed.
    /// </summary>
    public async Task RefreshSatellitesAsync(bool force = false)
    {
        if (_computingPasses) return;
        if (!SatellitesEnabled && _elements.Count == 0)
        {
            SatelliteStatus = "Satellite downloads are off (Settings).";
            return;
        }
        _satelliteTimer?.Start();
        var site = Site;
        var limits = FollowLimits;
        string key = $"{site.LatitudeDeg:0.0000},{site.LongitudeDeg:0.0000},{site.ElevationM:0},{limits.MaxRateDegPerSec},{limits.MinAltDeg},{limits.MaxAltDeg},{HorizonSeq}";
        _computingPasses = true;
        try
        {
            if (_elements.Count == 0) SatelliteStatus = "Getting satellite orbits...";
            // Read-only sessions (tests, screenshots) write nothing, so they only use orbits already on disk.
            bool download = SatellitesEnabled && !_settings.ReadOnly;
            var (elements, error) = await SatelliteCatalog.Shared.GetAsync(download, CancellationToken.None);
            bool elementsChanged = !ReferenceEquals(elements, _elements);
            bool hadMagnitudes = SatelliteMagnitudes.Shared.HasList;
            string? magError = await SatelliteMagnitudes.Shared.EnsureAsync(download, CancellationToken.None);
            if (SatelliteMagnitudes.Shared.HasList != hadMagnitudes) elementsChanged = true;
            _elements = elements;
            if (elements.Count == 0)
            {
                _passes = [];
                SatelliteStatus = error ?? "No satellite orbits yet.";
                return;
            }
            var now = DateTime.UtcNow;
            if (!force && !elementsChanged && key == _passesKey && now - _passesUtc < TimeSpan.FromMinutes(30)) return;

            var passes = await Task.Run(() => ComputePasses(elements, site, limits, now));
            _passes = passes;
            _passesKey = key;
            _passesUtc = now;
            var downloaded = SatelliteCatalog.Shared.DownloadedUtc;
            int sats = elements.Count(e => e.PeriodMinutes < 225);
            SatelliteStatus = (error is not null ? error + " " : "") +
                $"{passes.Count} passes of {sats} bright satellites in the next 24 hours" +
                (downloaded is { } d ? $"; orbits from {d.ToLocalTime():ddd HH:mm}" : "") + $". {SatelliteCatalog.Attribution}." +
                (SatelliteMagnitudes.Shared.HasList ? $" {SatelliteMagnitudes.Attribution}." : " Magnitudes are rough guesses until the magnitude list downloads.") +
                (magError is not null ? " " + magError : "");
            OnPropertyChanged(nameof(SatellitePassesSeq));
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or OperationCanceledException)
        {
            SatelliteStatus = $"Satellites: {ex.Message}";
        }
        finally
        {
            _computingPasses = false;
        }
    }

    /// <summary>Goes up when the pass list changes.</summary>
    public int SatellitePassesSeq => _passesUtc.GetHashCode();

    private static List<SatellitePass> ComputePasses(IReadOnlyList<Tle> elements, ObserverLocation site, FollowLimits limits, DateTime now)
    {
        var all = new List<SatellitePass>();
        foreach (var tle in elements)
        {
            var orbit = new Sgp4(tle);
            if (!orbit.IsSupported) continue;
            // Elements a month old (a satellite that has re-entered, say) no longer say much.
            if (Math.Abs((now - tle.EpochUtc).TotalDays) > 30) continue;
            all.AddRange(SatellitePasses.Find(new SatelliteTarget(orbit, site), now, now + PassWindow, limits, SatelliteMagnitudes.Shared.For(tle)));
        }
        all.Sort((a, b) => a.StartUtc.CompareTo(b.StartUtc));
        return all;
    }

    /// <summary>Passes that haven't ended, soonest first.</summary>
    public IReadOnlyList<SatellitePassRow> SatellitePassRows()
    {
        var now = DateTime.UtcNow;
        var limits = FollowLimits;
        return _passes.Where(p => p.EndUtc > now).Select(p =>
        {
            var f = p.Follow;
            return new SatellitePassRow(p.Satellite.Id, p.Satellite.Name, p.Satellite.CatalogNumber,
                p.StartUtc, p.PeakUtc, p.EndUtc, p.StartAzDeg, p.PeakAltDeg, p.PeakAzDeg, p.EndAzDeg,
                p.IsVisible, p.VisibleFromUtc, p.VisibleToUtc, f.FullyFollowable, f.Followable > TimeSpan.Zero, f.PeakRateDegPerSec,
                FollowPlanner.Describe(f), SatelliteInfo.For(p.Satellite.Orbit.Elements), p.PeakMagnitude, p.MagnitudeEstimated,
                SatelliteEyepiece(p.Satellite, p.PeakUtc, FollowPlanner.PointAt(p.Satellite, p.PeakUtc, limits)?.SkyRateDegPerSec ?? f.PeakRateDegPerSec));
        }).ToList();
    }

    private SatelliteTarget? FindSatellite(int catalogNumber) =>
        _elements.FirstOrDefault(e => e.CatalogNumber == catalogNumber) is { } tle && new Sgp4(tle) is { IsSupported: true } orbit
            ? new SatelliteTarget(orbit, Site)
            : null;

    // --- aircraft -------------------------------------------------------------------------------

    /// <summary>Someone is looking at aircraft: keep the positions coming for the next half minute.</summary>
    public void WantAircraft() => _aircraftWantedUntil = DateTime.UtcNow.AddSeconds(30);

    private bool FollowingAircraft => _mount?.Follower is { IsRunning: true, Target: AircraftTarget };

    private async Task PollAircraftAsync()
    {
        if (!AircraftEnabled || _fetchingAircraft) return;
        var now = DateTime.UtcNow;
        bool wanted = now < _aircraftWantedUntil || FollowingAircraft;
        if (!wanted) return;
        // Every 5 s while listed; every 3 s while following one, so the prediction stays fresh (it flies on
        // as last reported in between). adsb.lol is free and shared: slow down when it asks.
        var every = TimeSpan.FromSeconds(FollowingAircraft ? 2.8 : 4.8);
        if (now - _aircraftFetchedUtc < (_aircraftBackOff > every ? _aircraftBackOff : every)) return;
        _fetchingAircraft = true;
        _aircraftFetchedUtc = now;
        var site = Site;
        try
        {
            var reports = await _adsb.FetchAsync(AircraftSource, AircraftReceiverUrl, site.LatitudeDeg, site.LongitudeDeg, AircraftRadiusKm, Timeout(10));
            _aircraftBackOff = TimeSpan.Zero;
            var seen = new HashSet<string>();
            foreach (var r in reports)
            {
                string id = AircraftTarget.IdFor(r.Hex);
                seen.Add(id);
                if (_aircraft.TryGetValue(id, out var known) && known.Site == site) known.Update(r);
                else _aircraft[id] = new AircraftTarget(r, site);
            }
            // Forget aircraft no longer reported, unless being followed (it may come back in the next report).
            foreach (var id in _aircraft.Keys.Where(k => !seen.Contains(k) && k != FollowTargetId && _aircraft[k].IsStale(now)).ToList())
                _aircraft.Remove(id);
            AircraftStatus = AircraftSource == AircraftSource.AdsbLol
                ? $"{reports.Count} aircraft within {AircraftRadiusKm:0} km, updated {DateTime.Now:HH:mm:ss}. {AdsbClient.Attribution}."
                : $"{reports.Count} aircraft within {AircraftRadiusKm:0} km from your receiver, updated {DateTime.Now:HH:mm:ss}.";
            if (AircraftLookupsEnabled)
            {
                foreach (var a in _aircraft.Values) AboutAircraft(a.Report); // asks for the ones not looked up yet
                AircraftStatus += $" {AircraftLookup.Attribution}.";
            }
        }
        catch (System.Net.Http.HttpRequestException ex) when (ex.StatusCode is System.Net.HttpStatusCode.TooManyRequests or System.Net.HttpStatusCode.ServiceUnavailable)
        {
            // Back off 10, 20, then 25 s at most (a followed aircraft is dropped after 30 s without news).
            _aircraftBackOff = TimeSpan.FromSeconds(Math.Min(25, Math.Max(10, _aircraftBackOff.TotalSeconds * 2)));
            AircraftStatus = $"The aircraft server is busy: asking again in {_aircraftBackOff.TotalSeconds:0} s.";
        }
        catch (Exception ex) when (ex is System.Net.Http.HttpRequestException or OperationCanceledException or System.Text.Json.JsonException or InvalidOperationException or UriFormatException)
        {
            string why = ex is OperationCanceledException ? "timed out" : ex.Message;
            AircraftStatus = $"Could not get aircraft positions: {why}";
        }
        finally
        {
            _fetchingAircraft = false;
        }
    }

    /// <summary>The aircraft around, those that can be followed now first, then the nearest.</summary>
    public IReadOnlyList<AircraftRow> AircraftRows()
    {
        var now = DateTime.UtcNow;
        var limits = FollowLimits;
        var site = Site;
        var rows = new List<AircraftRow>();
        foreach (var a in _aircraft.Values)
        {
            if (a.LookAt(now) is not { } look) continue;
            var r = a.Report;
            var assessment = FollowPlanner.Assess(a, now, now.AddSeconds(120), TimeSpan.FromSeconds(1), limits);
            var point = assessment.Path.Count > 0 ? assessment.Path[0] : null;
            var issue = point?.Issue ?? FollowIssue.Unknown;
            rows.Add(new AircraftRow(a.Id, a.Name, r.Type, r.Registration,
                look.RangeKm, Geodesy.GroundDistanceKm(site.LatitudeDeg, site.LongitudeDeg, r.LatDeg, r.LonDeg),
                r.HeightM, r.HeightIsGps, r.GroundSpeedMps * 3.6, r.TrackDeg, look.AltDeg, look.AzDeg,
                point?.RateDegPerSec ?? 0, issue, issue == FollowIssue.None, DescribeAircraft(assessment, look), (now - r.PositionUtc).TotalSeconds,
                AboutAircraft(r), AircraftEyepiece(r, look.RangeKm, point?.SkyRateDegPerSec ?? 0)));
        }
        return rows.OrderByDescending(r => r.CanFollowNow).ThenBy(r => r.IssueNow).ThenBy(r => r.RangeKm).ToList();
    }

    /// <summary>Whether an aircraft can be followed now and over the next two minutes, flying on as it is.</summary>
    private static string DescribeAircraft(FollowAssessment a, LookAngles look)
    {
        var now = a.Path.Count > 0 ? a.Path[0] : null;
        if (now is null) return "No position.";
        string rate = $"{now.RateDegPerSec:0.0}°/s";
        string later = a.FirstFollowableUtc is { } t && t > now.Utc ? $"; can follow in {FollowPlanner.Duration(t - now.Utc)}" : "";
        switch (now.Issue)
        {
            case FollowIssue.None:
                if (a.FullyFollowable) return $"Can follow ({rate}).";
                int i = a.Path.ToList().FindIndex(p => p.Issue != FollowIssue.None);
                var next = a.Path[i];
                string why = next.Issue == FollowIssue.TooFast ? $"then too fast (needs {a.PeakRateDegPerSec:0.0}°/s)" : $"then {FollowPlanner.Label(next.Issue).ToLowerInvariant()}";
                return $"Can follow for {FollowPlanner.Duration(next.Utc - now.Utc)} ({rate}), {why}.";
            case FollowIssue.TooFast:
                return $"Too fast now: needs {rate}, the limit is {a.MaxRateDegPerSec:0.#}°/s (too close){later}.";
            case FollowIssue.TooHigh:
                return $"Above the highest GoTo altitude{later}.";
            case FollowIssue.BehindSkyline:
                return $"Behind your skyline{later}.";
            case FollowIssue.TooLow:
                return $"Too low ({look.AltDeg:0.0}°){later}.";
            case FollowIssue.BelowHorizon:
                return $"Below the horizon{later}.";
            default:
                return "No position.";
        }
    }

    // --- the sky view ------------------------------------------------------------------------------

    /// <summary>Satellites above the horizon and the aircraft around, with their paths from 20 s ago to 60 s ahead.</summary>
    public IReadOnlyList<SkyMover> SkyMovers()
    {
        var now = DateTime.UtcNow;
        var site = Site;
        var limits = FollowLimits;
        bool dark = SatellitePasses.IsDarkEnough(site, now);
        var list = new List<SkyMover>();
        foreach (var tle in _elements)
        {
            var orbit = new Sgp4(tle);
            if (!orbit.IsSupported) continue;
            var sat = new SatelliteTarget(orbit, site);
            if (sat.LookAt(now) is not { AltDeg: > 0 }) continue;
            list.Add(Mover(sat, "satellite", dark && sat.IsSunlit(now), now, 10, limits));
        }
        if (AircraftEnabled)
        {
            foreach (var a in _aircraft.Values)
                if (a.LookAt(now) is { AltDeg: > -1 } && !a.IsStale(now)) list.Add(Mover(a, "aircraft", true, now, 5, limits));
        }
        return list;
    }

    private SkyMover Mover(IMovingTarget t, string kind, bool lit, DateTime now, int stepSeconds, FollowLimits limits)
    {
        var path = new List<SkyPathPoint>();
        for (int s = -20; s <= 60; s += stepSeconds)
        {
            var when = now.AddSeconds(s);
            if (t.LookAt(when) is { } l) path.Add(new SkyPathPoint(new DateTimeOffset(when).ToUnixTimeMilliseconds(), Math.Round(l.AltDeg, 4), Math.Round(l.AzDeg, 4)));
        }
        var point = FollowPlanner.PointAt(t, now, limits);
        var issue = point?.Issue ?? FollowIssue.Unknown;
        double rate = point?.SkyRateDegPerSec ?? 0;
        return t switch
        {
            SatelliteTarget sat => SatelliteMover(sat, kind, lit, issue, path, now) with { Eyepiece = SatelliteEyepiece(sat, now, rate) },
            AircraftTarget plane => new SkyMover(t.Id, t.Name, kind, lit, issue, path, About: AboutAircraft(plane.Report),
                Eyepiece: point is null ? null : AircraftEyepiece(plane.Report, point.Look.RangeKm, rate)),
            _ => new SkyMover(t.Id, t.Name, kind, lit, issue, path),
        };
    }

    private static SkyMover SatelliteMover(SatelliteTarget sat, string kind, bool lit, FollowIssue issue, List<SkyPathPoint> path, DateTime now)
    {
        var standard = SatelliteMagnitudes.Shared.For(sat.Orbit.Elements);
        double? mag = lit ? SatelliteBrightness.MagnitudeAt(sat, standard.Value, now) : null;
        return new SkyMover(sat.Id, sat.Name, kind, lit, issue, path, Info: SatelliteInfo.For(sat.Orbit.Elements),
            Magnitude: mag is { } m ? Math.Round(m, 1) : null, MagnitudeEstimated: standard.Estimated);
    }

    // --- following ------------------------------------------------------------------------------------

    /// <summary>Points the telescope at a satellite ("sat:NNNNN") or aircraft ("ac:hex") and follows it.</summary>
    public async Task FollowAsync(string id)
    {
        if (_mount is null) { AddLog("Connect to the telescope first.", isError: true); return; }
        if (_mount.FollowUnsupportedReason is { } reason)
        {
            AddLog(reason, isError: true);
            _prompt.Notify("Following", reason, PromptStyle.Information);
            return;
        }
        IMovingTarget? target = id.StartsWith("sat:", StringComparison.Ordinal) && int.TryParse(id[4..], out int number)
            ? FindSatellite(number)
            : _aircraft.GetValueOrDefault(id);
        if (target is null) { AddLog("That satellite or aircraft is no longer listed.", isError: true); return; }

        var limits = FollowLimits;
        var now = DateTime.UtcNow;
        // Check the next few minutes (the rest of a pass, or the aircraft's path) against the Sun.
        var span = target is SatelliteTarget ? TimeSpan.FromMinutes(15) : TimeSpan.FromMinutes(2);
        var sun = new SolarSystemObject(SolarSystemBody.Sun);
        double closest = double.MaxValue;
        HorizontalCoordinates? nearSun = null;
        for (var t = now; t <= now + span; t += TimeSpan.FromSeconds(5))
        {
            if (target.LookAt(t) is not { AltDeg: > 0 } look) continue;
            var sunHz = sun.GetHorizontal(t, Site);
            if (sunHz.AltDeg <= -1) continue;
            double sep = look.Horizontal.SeparationTo(sunHz);
            if (sep < closest) { closest = sep; nearSun = look.Horizontal; }
        }
        if (nearSun is { } near && closest < 20 && !await ConfirmNotNearSunAsync(near, target.Name, now)) return;
        if (_mount is not { } mount) return; // disconnected while the question was up
        limits = FollowLimits; // a yes to the Sun question turned Sun protection off

        await RunMountActionAsync(m => m.StartFollowingAsync(target, limits), $"Following {target.Name}: slewing to meet it...");
        FollowTargetId = mount.Follower?.Target.Id;
        UpdateFollowState();
    }

    /// <summary>Stops following and goes back to tracking the sky.</summary>
    public async Task StopFollowingAsync()
    {
        if (_mount?.Follower is not { IsRunning: true }) return;
        await RunMountActionAsync(m => m.StopFollowingAsync(), null);
        UpdateFollowState();
    }

    /// <summary>Called every second with the mount status.</summary>
    private void UpdateFollowState()
    {
        var f = _mount?.Follower;
        bool running = f is { IsRunning: true };
        if (running && f!.Target is AircraftTarget plane && plane.IsStale(DateTime.UtcNow))
        {
            AddLog($"No news of {plane.Name} for {AircraftTarget.MaxReportAge.TotalSeconds:0} seconds: stopped following it.", isError: true);
            _ = StopFollowingAsync();
        }
        IsFollowing = running;
        FollowTargetId = running ? f!.Target.Id : null;
        FollowText = running ? f!.Status.Text : "";
        if (running) MountState = f!.Status.Phase switch
        {
            FollowPhase.Following => "Following",
            FollowPhase.Waiting => "Waiting for target",
            _ => "Slewing to meet target",
        };
    }

    /// <summary>The arrow buttons while following: move the aim instead of the telescope.</summary>
    private bool NudgeFollower(MountAxis axis, int direction)
    {
        if (_mount?.Follower is not { IsRunning: true } f) return false;
        _nudge[(int)axis] = direction;
        double speed = AscomMount.SpeedDegPerSec[Math.Clamp(SlewRate, 1, 9)];
        f.Nudge(_nudge[0], _nudge[1], speed);
        return true;
    }

    private readonly int[] _nudge = new int[2];
}
