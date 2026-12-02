using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using CelestronManager.App.Phone;
using CelestronManager.Core.Astronomy;
using CelestronManager.Core.Catalog;
using CelestronManager.Core.Mount;
using CelestronManager.Core.Phone;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using QRCoder;

namespace CelestronManager.App.ViewModels;

/// <summary>The phone remote: its web server, and what the phone page can see and do (see also MainViewModel.Remote).</summary>
public partial class MainViewModel
{
    private PhoneServer? _phoneServer;
    private bool _phoneStarting;
    private MountStatus? _lastStatus;
    private int _selectionSeq;
    /// <summary>Where the phone synced, for hand-controller connections (AUX keeps its own list of sync points).</summary>
    private readonly List<HorizontalCoordinates> _phoneSyncs = [];

    [ObservableProperty] private bool _phoneEnabled;
    [ObservableProperty] private bool _phoneRunning;
    [ObservableProperty] private string _phoneStatus = "";
    [ObservableProperty] private string _phoneUrl = "";
    [ObservableProperty] private ImageSource? _phoneQr;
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
                var ca = PhoneCertificates.LoadOrCreateAuthority(AppSettings.Folder);
                return (ca, PhoneCertificates.LoadOrCreateServerCertificate(AppSettings.Folder, ca, addresses));
            });
            var server = new PhoneServer(new PhoneBridge(this, Application.Current.Dispatcher), _settings.PhoneKey,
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
                  "tap Advanced (Show details on iPhone) and continue to the page. If the page does not open, allow Celestron Manager " +
                  "through Windows Firewall.";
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
        PhoneQr = null;
        PhoneUrl = "";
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

    [RelayCommand]
    private void OpenPhonePageHere()
    {
        if (_phoneServer is null) return;
        try
        {
            Process.Start(new ProcessStartInfo($"http://localhost:{_phoneServer.HttpPort}/#k={_settings.PhoneKey}") { UseShellExecute = true });
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            AddLog($"Could not open the browser: {ex.Message}", isError: true);
        }
    }

    private string PhoneUrlWithoutKey() => _phoneServer is null || SelectedPhoneAddress is null
        ? "" : $"https://{SelectedPhoneAddress}:{_phoneServer.HttpsPort}/";

    private void UpdatePhoneUrl()
    {
        if (_phoneServer is null || SelectedPhoneAddress is null)
        {
            PhoneUrl = "";
            PhoneQr = null;
            return;
        }
        PhoneUrl = $"{PhoneUrlWithoutKey()}#k={_settings.PhoneKey}";
        PhoneQr = MakeQrCode(PhoneUrl);
    }

    private static BitmapImage MakeQrCode(string text)
    {
        using var generator = new QRCodeGenerator();
        using var data = generator.CreateQrCode(text, QRCodeGenerator.ECCLevel.M);
        byte[] png = new PngByteQRCode(data).GetGraphic(8);
        var image = new BitmapImage();
        image.BeginInit();
        image.CacheOption = BitmapCacheOption.OnLoad;
        image.StreamSource = new MemoryStream(png);
        image.EndInit();
        image.Freeze();
        return image;
    }

    // --- what the phone page uses (called on the UI thread by PhoneBridge) ---------------------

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
            GetPhoneRemoteState());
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
