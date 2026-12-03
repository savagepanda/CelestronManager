using CelestronManager.Core.Astronomy;
using CelestronManager.Core.Horizon;
using CelestronManager.Core.Phone;
using CommunityToolkit.Mvvm.Input;

namespace CelestronManager.Core.Session;

/// <summary>
/// The local skyline (trees, roofs, hills), traced with the phone and kept per observing location.
/// Objects behind it are left out of Tonight and the alignment stars, and GoTo asks before slewing there.
/// </summary>
public partial class TelescopeSession
{
    private HorizonStore? _horizonStore;
    private HorizonProfile? _horizon;

    private HorizonStore HorizonStore => _horizonStore ??= _settings.ReadOnly
        ? HorizonStore.InMemory()
        : HorizonStore.Load(Path.Combine(_settings.FolderPath, "horizon.json"));

    /// <summary>The skyline at the observing location; empty (a flat horizon) until one is traced.</summary>
    public HorizonProfile Horizon => _horizon ??= HorizonStore.Find(Site);

    public bool HasHorizon => !Horizon.IsEmpty;

    /// <summary>Goes up every time the skyline (or the location, and with it the skyline) changes.</summary>
    public int HorizonSeq { get; private set; }

    public string HorizonStatus
    {
        get
        {
            var h = Horizon;
            if (h.IsEmpty)
                return "No skyline for this location yet. On the phone, tap Skyline and sweep the phone along the treetops and roofs " +
                       "to show what blocks your view. The app then leaves out objects behind them.";
            int highest = Enumerable.Range(0, HorizonProfile.Bins).MaxBy(i => h[i] ?? double.MinValue);
            string when = HorizonStore.UpdatedUtc(Site) is { } u ? $", traced {u.ToLocalTime():d MMM HH:mm}" : "";
            return $"Skyline covers {h.KnownDegrees}° of 360°{when}. Highest {h.MaxAltitude:0}° in the {HorizontalCoordinates.CompassPoint(highest)}. " +
                   "Objects behind it are left out of Tonight and the alignment stars.";
        }
    }

    /// <summary>Re-reads the skyline (after the location or the skyline changed) and updates everything that uses it.</summary>
    private void OnHorizonChanged()
    {
        _horizon = null;
        HorizonSeq++;
        OnPropertyChanged(nameof(Horizon));
        OnPropertyChanged(nameof(HasHorizon));
        OnPropertyChanged(nameof(HorizonStatus));
        if (_satelliteTimer is not null) _ = RefreshSatellitesAsync(); // which passes clear the skyline
    }

    private void RefreshAfterHorizonChange()
    {
        OnHorizonChanged();
        RefreshTonight();
        RefreshAlignmentStars();
        UpdateSearchResults();
        UpdateSelectedDetails();
    }

    [RelayCommand]
    private async Task ClearHorizonAsync()
    {
        if (Horizon.IsEmpty) return;
        if (!await _prompt.ConfirmAsync("Skyline", "Forget the skyline traced for this location?", PromptStyle.Question)) return;
        HorizonStore.Remove(Site);
        AddLog("Skyline cleared for this location.");
        RefreshAfterHorizonChange();
    }

    /// <summary>" - behind your skyline (...)" when something in the skyline is in front of this direction, else "".</summary>
    private string SkylineNote(HorizontalCoordinates hz) =>
        hz.AltDeg >= 0 && Horizon.Hides(hz)
            ? $"behind your skyline, which is {Horizon.AltitudeAt(hz.AzDeg):0}° high in the {HorizontalCoordinates.CompassPoint(hz.AzDeg)}"
            : "";

    /// <summary>Asks before slewing to a point behind the trees or roofs (it may still be worth it if the object is rising).</summary>
    private Task<bool> ConfirmClearOfSkylineAsync(HorizontalCoordinates hz, string name)
    {
        string note = SkylineNote(hz);
        if (note.Length == 0) return Task.FromResult(true);
        return _prompt.ConfirmAsync("Behind the skyline", $"{name} is {note}, so you probably can't see it from here.\n\nSlew anyway?",
            PromptStyle.Question);
    }

    /// <summary>A made-up skyline (a row of trees, a roof and a gap) for screenshot runs.</summary>
    public void LoadSkylineForDemo()
    {
        var alt = new double?[HorizonProfile.Bins];
        for (int az = 0; az < HorizonProfile.Bins; az++)
        {
            double trees = 9 + 5 * Math.Sin(az * 0.21) + 3 * Math.Sin(az * 0.77) + 2 * Math.Sin(az * 1.9);
            double roof = az is >= 120 and <= 165 ? 24 - Math.Abs(az - 142) * 0.25 : 0;
            alt[az] = az is >= 200 and <= 235 ? 2 : Math.Max(trees, roof);
        }
        HorizonStore.Set(Site, new HorizonProfile(alt), DateTime.UtcNow);
        RefreshAfterHorizonChange();
    }

    /// <summary>The phone traced the skyline: save it for this location.</summary>
    internal PhoneResult PhoneSetHorizon(IReadOnlyList<double?> altitudes)
    {
        var profile = new HorizonProfile(altitudes);
        if (profile.IsEmpty)
        {
            HorizonStore.Remove(Site);
            AddLog("Phone: skyline cleared.");
            RefreshAfterHorizonChange();
            return new(true, "Skyline cleared.");
        }
        HorizonStore.Set(Site, profile, DateTime.UtcNow);
        AddLog($"Phone: skyline saved ({profile.KnownDegrees}° of 360° traced, highest {profile.MaxAltitude:0}°).");
        RefreshAfterHorizonChange();
        return new(true, profile.KnownDegrees >= 350
            ? "Skyline saved on the laptop."
            : $"Saved. {profile.KnownDegrees}° of 360° traced; the rest counts as a clear horizon.");
    }
}
