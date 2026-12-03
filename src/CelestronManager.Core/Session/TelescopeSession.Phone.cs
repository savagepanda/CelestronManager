using System.Collections.ObjectModel;
using CelestronManager.Core.Astronomy;
using CelestronManager.Core.Catalog;
using CelestronManager.Core.Mount;
using CelestronManager.Core.Phone;
using CelestronManager.Core.Tracking;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace CelestronManager.Core.Session;

/// <summary>The phone remote: its web server, and what the phone page can see and do (see also MainViewModel.Remote).</summary>
public partial class TelescopeSession
{
    private PhoneServer? _phoneServer;
    private bool _phoneStarting;
    private MountStatus? _lastStatus;

    /// <summary>The mount's last status (where it points, equinox of date, and whether it is aligned); null when not connected.</summary>
    public MountStatus? LastMountStatus => _lastStatus;

    /// <summary>What the telescope is following (a satellite, an aircraft, where the phone points), or null.</summary>
    public string? FollowTargetName => _mount?.Follower is { IsRunning: true } f ? f.Target.Name : null;
    private int _selectionSeq;
    /// <summary>Where the phone synced, for hand-controller connections (AUX keeps its own list of sync points).</summary>
    private readonly List<HorizontalCoordinates> _phoneSyncs = [];

    [ObservableProperty] private bool _phoneEnabled;
    [ObservableProperty] private bool _phoneRunning;
    [ObservableProperty] private string _phoneStatus = "";
    [ObservableProperty] private string _phoneUrl = "";
    /// <summary>The phone page on this computer (plain HTTP, loopback only, with the key), or "" when it is off.</summary>
    [ObservableProperty] private string _phoneLocalUrl = "";
    [ObservableProperty] private string? _selectedPhoneAddress;
    public ObservableCollection<string> PhoneAddresses { get; } = [];

    private void InitPhone()
    {
        PhoneStatus = PhoneOffText;
        if (PhoneEnabled && !_settings.ReadOnly) _ = StartPhoneServerAsync();
    }

    private const string PhoneOffText =
        "Control everything from your phone at the telescope: find objects, GoTo, move, align (the phone shows which star is which " +
        "as you point it at the sky), Tonight, weather, settings and the log. The phone must be on the same WiFi as this PC.";

    partial void OnPhoneEnabledChanged(bool value)
    {
        _settings.PhoneEnabled = value;
        _settings.Save();
        _ = value ? StartPhoneServerAsync() : StopPhoneServerAsync();
    }

    partial void OnSelectedPhoneAddressChanged(string? value) => UpdatePhoneUrl();

    private async Task StartPhoneServerAsync()
    {
        if (_phoneServer is not null || _phoneStarting) return;
        _phoneStarting = true;
        PhoneStatus = "Starting...";
        try
        {
            if (string.IsNullOrEmpty(_settings.PhoneKey))
            {
                _settings.PhoneKey = PhoneServer.NewKey();
                _settings.Save();
            }
            var addresses = PhoneCertificates.LocalAddresses();
            var (authority, certificate) = await Task.Run(() =>
            {
                var ca = PhoneCertificates.LoadOrCreateAuthority(_settings.FolderPath);
                return (ca, PhoneCertificates.LoadOrCreateServerCertificate(_settings.FolderPath, ca, addresses));
            });
            var server = new PhoneServer(new SessionPhoneBridge(this, _context), _settings.PhoneKey,
                certificate, authority, _settings.PhonePort, _settings.PhonePort + 1);
            await server.StartAsync();
            if (!PhoneEnabled)
            {
                await server.DisposeAsync(); // switched off while starting
                return;
            }
            _phoneServer = server;
            PhoneRunning = true;
            PhoneAddresses.Clear();
            foreach (var a in addresses) PhoneAddresses.Add(a.ToString());
            SelectedPhoneAddress = PhoneAddresses.FirstOrDefault();
            UpdatePhoneUrl();
            PhoneStatus = addresses.Count == 0
                ? "This PC has no network connection the phone can reach. Join the WiFi the phone uses, then press Refresh."
                : "Scan the code with the phone's camera. The first time, the phone warns that the connection is not private: " +
                  "tap Advanced (Show details on iPhone) and continue to the page. If the page does not open, " +
                  (OperatingSystem.IsWindows()
                      ? "allow Celestron Manager through Windows Firewall."
                      : $"open TCP port {_settings.PhonePort} in this computer's firewall.");
            AddLog($"Phone remote on at {PhoneUrlWithoutKey()}.");
        }
        catch (Exception ex)
        {
            PhoneStatus = ex is IOException
                ? $"Could not start the phone remote on port {_settings.PhonePort}: {ex.Message} Is Celestron Manager already running?"
                : $"Could not start the phone remote: {ex.Message}";
            AddLog(PhoneStatus, isError: true);
        }
        finally
        {
            _phoneStarting = false;
        }
    }

    private async Task StopPhoneServerAsync()
    {
        var server = _phoneServer;
        _phoneServer = null;
        PhoneRunning = false;
        PhoneUrl = "";
        PhoneLocalUrl = "";
        PhoneStatus = PhoneOffText;
        if (server is not null)
        {
            await server.DisposeAsync();
            AddLog("Phone remote off.");
        }
    }

    /// <summary>Restarts the server, e.g. after this PC joined another network (new address, new certificate).</summary>
    [RelayCommand]
    private async Task RestartPhoneServerAsync()
    {
        await StopPhoneServerAsync();
        if (PhoneEnabled) await StartPhoneServerAsync();
    }

    private string PhoneUrlWithoutKey() => _phoneServer is null || SelectedPhoneAddress is null
        ? "" : $"https://{SelectedPhoneAddress}:{_phoneServer.HttpsPort}/";

    private void UpdatePhoneUrl()
    {
        PhoneLocalUrl = _phoneServer is { HttpPort: > 0 } server ? $"http://localhost:{server.HttpPort}/#k={_settings.PhoneKey}" : "";
        PhoneUrl = _phoneServer is null || SelectedPhoneAddress is null ? "" : $"{PhoneUrlWithoutKey()}#k={_settings.PhoneKey}";
    }

    // --- what the phone page uses (called on the session thread by SessionPhoneBridge) ---------------------

    internal PhoneState GetPhoneState()
    {
        bool aligned = _lastStatus?.IsAligned ?? false;
        return new PhoneState(
            IsConnected,
            _mount switch { null => null, AuxMount => "aux", _ => "handController" },
            aligned,
            AlignmentInfo,
            _mount is AuxMount aux ? aux.Alignment.Points.Count : _phoneSyncs.Count,
            aligned && TelescopePosition is { } p ? new PhonePoint(Math.Round(p.AltDeg, 3), Math.Round(p.AzDeg, 3)) : null,
            IsSlewing,
            SlewRate,
            LastMessage,
            SelectedObject is { } row ? PhoneSkyBuilder.Describe(row.Object, Site, DateTime.UtcNow) : null,
            _selectionSeq,
            GetPhoneRemoteState(),
            _prompt is WebPrompt web ? web.Pending : null);
    }

    /// <summary>The phone picked an object to align on: show it on the PC too.</summary>
    internal PhoneResult PhoneSelect(string id)
    {
        if (Catalog.Find(id) is not { } obj) return new(false, "Unknown object.");
        SelectObject(obj);
        return new(true, "");
    }

    /// <summary>Where the telescope has been synced, so the phone can suggest a star far from them.</summary>
    internal IReadOnlyList<HorizontalCoordinates> SyncedPositions() =>
        _mount is AuxMount aux
            ? aux.Alignment.Points.Select(p => new HorizontalCoordinates(p.SkyAltDeg, p.SkyAzDeg)).ToList()
            : [.. _phoneSyncs];

    internal async Task PhoneMoveAsync(MountAxis axis, int direction)
    {
        if (direction == 0)
        {
            await StopMoveAsync(axis);
            return;
        }
        if (_movingAxes.Contains(axis)) await StopMoveAsync(axis);
        await StartMoveAsync(axis, direction);
    }

    internal void PhoneSetRate(int rate) => SlewRate = Math.Clamp(rate, 1, 9);

    internal Task PhoneAbortAsync() => AbortCommand.ExecuteAsync(null);

    /// <summary>GoTo from the phone. Never asks on the PC (nobody may be there): anything that would ask is refused instead.</summary>
    internal async Task<PhoneResult> PhoneGotoAsync(string id)
    {
        if (_mount is not { } mount) return new(false, "The laptop isn't connected to the telescope.");
        if (Catalog.Find(id) is not { } obj) return new(false, "Unknown object.");
        if (obj.Kind == ObjectKind.Sun) return new(false, "GoTo to the Sun is only possible from the laptop.");
        var now = DateTime.UtcNow;
        var hz = obj.GetHorizontal(now, Site);
        if (GotoAltitudeProblem(hz.AltDeg) is { } problem) return new(false, $"{obj.Name} is {problem}.");
        var sun = new SolarSystemObject(SolarSystemBody.Sun).GetHorizontal(now, Site);
        if (sun.AltDeg > -1 && hz.SeparationTo(sun) < 20) return new(false, $"{obj.Name} is close to the Sun. Use the laptop for this.");
        if (mount is AuxMount { Alignment.IsAligned: false }) return new(false, "Align on one star first.");
        try
        {
            SelectObject(obj);
            await mount.GotoAsync(obj.GetPositionOfDate(now, Site), Timeout(10));
            AddLog($"Phone: slewing to {obj.DisplayName}...");
            string skyline = SkylineNote(hz);
            return new(true, skyline.Length > 0 ? $"Slewing to {obj.Name}. It is {skyline}." : $"Slewing to {obj.Name}...");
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
    }

    // --- GoTo where the phone points ---------------------------------------------------------------

    /// <summary>
    /// The lowest the phone can send the telescope. The user can see what they point at, so the skyline
    /// and the lowest GoTo altitude (there to keep the tube off trees and roofs) don't apply; and a boat
    /// or a car seen from higher up is a little below the horizon.
    /// </summary>
    public const double PointedMinAltDeg = -10;

    private PointedTarget? _pointed;
    private DateTime _pointedGotoUtc;
    private HorizontalCoordinates? _pointedGoto;

    /// <summary>
    /// GoTo where the phone points, whether or not anything is catalogued there. <paramref name="track"/>:
    /// one of a stream of updates while GoTo here is held, so the telescope follows something moving
    /// (with direct motor control) or is sent to it again as it moves (with a hand controller).
    /// </summary>
    internal async Task<PhoneResult> PhoneAimAsync(double altDeg, double azDeg, bool track)
    {
        if (_mount is not { } mount) return new(false, "The laptop isn't connected to the telescope.");
        bool aligned = mount is AuxMount aux ? aux.Alignment.IsAligned : _lastStatus?.IsAligned ?? false;
        if (!aligned) return new(false, "Align the telescope on a star first (Align tab), so it knows where it points.");
        var now = DateTime.UtcNow;
        var apparent = new HorizontalCoordinates(altDeg, AstroMath.Normalize360(azDeg));
        if (apparent.AltDeg < PointedMinAltDeg) return new(false, $"That is {-apparent.AltDeg:0}° below the horizon: too low to point the telescope at.");
        if (apparent.AltDeg > MaxGotoAltitude) return new(false, $"That is above the GoTo limit of {MaxGotoAltitude:0}° (too close to overhead).");
        bool followingPoint = mount.Follower is { IsRunning: true } f && _pointed is not null && ReferenceEquals(f.Target, _pointed);
        var sun = new SolarSystemObject(SolarSystemBody.Sun).GetHorizontal(now, Site);
        if (sun.AltDeg > -1 && apparent.SeparationTo(sun) < 20)
        {
            if (followingPoint) await StopFollowingAsync();
            return new(false, "That is too close to the Sun: the telescope won't point there.");
        }
        var hz = apparent with { AltDeg = Transforms.TrueAltitudeDeg(apparent.AltDeg) };

        try
        {
            if (mount.FollowUnsupportedReason is null)
            {
                // Move the spot being followed, unless it is a tap far from it (then a fast slew gets there sooner).
                if (followingPoint && (track || _pointed!.LookAt(now) is { } was && was.Horizontal.SeparationTo(hz) < 5))
                {
                    _pointed!.Update(hz, track, now);
                    return new(true, track ? "" : "The telescope stays there.");
                }
                var target = new PointedTarget();
                target.Update(hz, track, now);
                var limits = FollowLimits with { MinAltDeg = PointedMinAltDeg, Skyline = null, BelowHorizonOk = true };
                await mount.StartFollowingAsync(target, limits);
                _pointed = target;
                UpdateFollowState();
                AddLog($"Phone: slewing to where the phone points (alt {apparent.AltDeg:0.0}°, az {apparent.AzDeg:0.0}°).");
                return new(true, track
                    ? "Slewing there, then following where you point. Let go to stop."
                    : "Slewing there. The telescope stays on that spot until you GoTo something else or press STOP.");
            }

            // A hand controller can't be driven smoothly: GoTo the spot, and again as it moves (at most every 1.5 s).
            if (track && _pointedGoto is { } last && (now - _pointedGotoUtc < TimeSpan.FromSeconds(1.5) || last.SeparationTo(hz) < 0.2))
                return new(true, "");
            await mount.GotoAsync(Transforms.ToEquatorial(hz, Site, now), Timeout(10));
            bool first = !track || _pointedGoto is null;
            _pointedGoto = track ? hz : null;
            _pointedGotoUtc = now;
            if (!first) return new(true, "");
            AddLog($"Phone: slewing to where the phone points (alt {apparent.AltDeg:0.0}°, az {apparent.AzDeg:0.0}°).");
            return new(true, (track ? "Slewing there, and again each time you point somewhere new. " : "Slewing there. ") +
                "The telescope then tracks the stars, so something on the ground slowly drifts away: turn tracking off on the Scope tab to stay on it.");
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
    }

    /// <summary>Sync from the phone: the user confirmed on the phone that the object is centred in the eyepiece.</summary>
    internal async Task<PhoneResult> PhoneSyncAsync(string id)
    {
        if (_mount is not { } mount) return new(false, "The laptop isn't connected to the telescope.");
        if (Catalog.Find(id) is not { } obj) return new(false, "Unknown object.");
        var now = DateTime.UtcNow;
        var hz = obj.GetHorizontal(now, Site);
        if (hz.AltDeg <= 0) return new(false, $"{obj.Name} is below the horizon.");
        try
        {
            SelectObject(obj);
            await mount.SyncAsync(obj.GetPositionOfDate(now, Site), Timeout(10));
            if (mount is AuxMount aux) aux.Alignment.LabelLastPoint(obj.DisplayName);
            else
            {
                _phoneSyncs.RemoveAll(p => p.SeparationTo(hz) < 3);
                _phoneSyncs.Add(hz);
            }
            AddLog($"Phone: aligned on {obj.DisplayName}.");
            RefreshSyncPoints();
            await PollStatusAsync();
            return new(true, AlignmentInfo);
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
    }
}
