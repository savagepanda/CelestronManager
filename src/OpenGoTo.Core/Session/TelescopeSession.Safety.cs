using OpenGoTo.Core.Astronomy;
using OpenGoTo.Core.Catalog;
using OpenGoTo.Core.Mount;
using OpenGoTo.Core.Tracking;

namespace OpenGoTo.Core.Session;

/// <summary>
/// The Safety settings and what they guard against: the GoTo altitude limits in force, stopping the
/// arrow buttons and tracking at those limits, refusing an alignment on the wrong star, keeping away
/// from the Sun, and making sure a stop really reaches the telescope.
/// </summary>
public partial class TelescopeSession
{
    /// <summary>How close to the Sun (degrees) the telescope may point while Sun protection is on.</summary>
    public const double SunAvoidDeg = 15;

    private double _gotoMin, _gotoMax;
    private bool _sunProtection = true;
    private bool _nearSun;

    /// <summary>The saved GoTo limits, or the defaults if they are unusable.</summary>
    private static (double Min, double Max) UsableGotoLimits(double min, double max) =>
        GotoAltitudeLimits.Validate(min, max) is null ? (min, max) : (GotoAltitudeLimits.DefaultMinDeg, GotoAltitudeLimits.DefaultMaxDeg);

    /// <summary>Called from the constructor, once the Settings limits are set.</summary>
    private void InitSafety()
    {
        _gotoMin = MinGotoAltitude;
        _gotoMax = MaxGotoAltitude;
    }

    /// <summary>Lowest GoTo altitude in force: the last usable value from Settings (a half-typed one doesn't count).</summary>
    public double GotoMinDeg => _gotoMin;

    /// <summary>Highest GoTo altitude in force.</summary>
    public double GotoMaxDeg => _gotoMax;

    partial void OnMinGotoAltitudeChanged(double value) => ApplyGotoLimits();

    partial void OnMaxGotoAltitudeChanged(double value) => ApplyGotoLimits();

    /// <summary>Puts the Settings limits in force, but only a usable pair: the old ones stay until then.</summary>
    private void ApplyGotoLimits()
    {
        if (GotoAltitudeLimits.Validate(MinGotoAltitude, MaxGotoAltitude) is not null) return;
        _gotoMin = MinGotoAltitude;
        _gotoMax = MaxGotoAltitude;
        ApplySafetyToMount();
    }

    private void ApplySafetyToMount()
    {
        if (_mount is not AuxMount aux) return;
        aux.MinGotoAltitudeDeg = _gotoMin;
        aux.MaxGotoAltitudeDeg = _gotoMax;
        aux.StopAtAltitudeLimits = StopAtAltitudeLimits;
        aux.CheckAlignment = CheckAlignmentStars;
        aux.LowestLandmarkAltDeg = LowestLandmarkAltDeg();
    }

    /// <summary>Called when connecting: the limits go to the mount, and Sun protection comes back on.</summary>
    private void ResetSafetyForConnection()
    {
        _nearSun = false;
        if (!_sunProtection)
        {
            _sunProtection = true;
            OnPropertyChanged(nameof(SunProtection));
            AddLog("Sun protection is on again.");
        }
    }

    // --- switches ---------------------------------------------------------------------------------

    /// <summary>
    /// Stop the arrow buttons, tracking and following at the GoTo altitude limits (WiFi/AUX); with a
    /// hand controller or ASCOM driver, turn its tracking off once the telescope is past them.
    /// </summary>
    public bool StopAtAltitudeLimits
    {
        get => _settings.StopAtAltitudeLimits;
        set
        {
            if (value == _settings.StopAtAltitudeLimits) return;
            _settings.StopAtAltitudeLimits = value;
            _settings.Save();
            OnPropertyChanged();
            ApplySafetyToMount();
            AddLog(value
                ? "The arrow buttons, tracking and following stop at the GoTo altitude limits again."
                : "The arrow buttons, tracking and following no longer stop at the GoTo altitude limits (GoTo still keeps to them).");
        }
    }

    /// <summary>Refuse an alignment that only fits with an implausible tripod tilt or large errors (a wrong star).</summary>
    public bool CheckAlignmentStars
    {
        get => _settings.CheckAlignmentStars;
        set
        {
            if (value == _settings.CheckAlignmentStars) return;
            _settings.CheckAlignmentStars = value;
            _settings.Save();
            OnPropertyChanged();
            ApplySafetyToMount();
            AddLog(value ? "Alignments that don't fit are refused again." : "Alignments that don't fit are no longer refused.");
        }
    }

    /// <summary>
    /// Stop the telescope before it points within <see cref="SunAvoidDeg"/> of the Sun, and keep GoTo
    /// and following away from it. Turning it off needs a solar filter confirmed, and it comes back on
    /// at every connection, so a filter taken off at dusk can't leave it off the next day.
    /// </summary>
    public bool SunProtection
    {
        get => _sunProtection;
        set
        {
            if (value == _sunProtection) return;
            if (value)
            {
                _sunProtection = true;
                OnPropertyChanged();
                AddLog("Sun protection is on.");
                return;
            }
            // It stays on until the filter is confirmed: tell the view, so an unticked box is ticked again.
            _context.Post(_ => OnPropertyChanged(nameof(SunProtection)), null);
            _ = ConfirmSunProtectionOffAsync();
        }
    }

    private async Task ConfirmSunProtectionOffAsync()
    {
        bool fitted = await _prompt.ConfirmAsync("Turn Sun protection off?",
            "DANGER: Never look at the Sun through the telescope or finder without a certified full-aperture solar filter. " +
            "Permanent eye damage and damage to the telescope can occur instantly.\n\n" +
            "With Sun protection off, the telescope will GoTo, follow and move near the Sun without stopping. " +
            "It comes back on the next time you connect.\n\n" +
            "Is a proper solar filter securely fitted to the front of the telescope, and the finder covered?",
            PromptStyle.Warning);
        if (fitted) TurnSunProtectionOff("a solar filter is fitted");
    }

    private void TurnSunProtectionOff(string why)
    {
        if (!_sunProtection) return;
        _sunProtection = false;
        OnPropertyChanged(nameof(SunProtection));
        AddLog($"Sun protection is off until you next connect ({why}).");
    }

    /// <summary>Keeps following away from the Sun while Sun protection is on.</summary>
    private SunGuard? FollowSunGuard()
    {
        if (!SunProtection) return null;
        var site = Site;
        return new SunGuard(utc => new SolarSystemObject(SolarSystemBody.Sun).GetHorizontal(utc, site), SunAvoidDeg);
    }

    // --- watching the Sun -------------------------------------------------------------------------

    /// <summary>
    /// Called with every status: when the telescope comes within <see cref="SunAvoidDeg"/> of the Sun,
    /// stops it if it is moving (a slew passing the Sun, the arrow buttons, following) and warns.
    /// </summary>
    private async Task WatchSunAsync(MountStatus status)
    {
        var sun = new SolarSystemObject(SolarSystemBody.Sun).GetHorizontal(DateTime.UtcNow, Site);
        double sep = status.Horizontal.SeparationTo(sun);
        bool near = sun.AltDeg > -1 && sep < SunAvoidDeg;
        bool entered = near && !_nearSun;
        _nearSun = near;
        if (!entered || !SunProtection) return;

        bool moving = status.IsSlewing || _mount?.Follower is { IsRunning: true };
        string text;
        if (moving)
        {
            _movingAxes.Clear();
            await StopReliablyAsync(m => m.AbortAsync(Timeout(5)), null);
            text = $"Stopped the telescope: it came within {sep:0}° of the Sun.";
        }
        else
        {
            text = $"The telescope is pointing {sep:0}° from the Sun.";
        }
        AddLog(text, isError: true);
        _ = AskAboutSolarFilterAsync(text);
    }

    private async Task AskAboutSolarFilterAsync(string text)
    {
        bool fitted = await _prompt.ConfirmAsync("Near the Sun",
            text + "\n\nNever look at the Sun through the telescope or finder without a certified full-aperture solar filter: " +
            "permanent eye damage and damage to the telescope can occur instantly.\n\n" +
            "Is a proper solar filter fitted to the front of the telescope, and the finder covered? " +
            "Yes turns Sun protection off until you next connect.",
            PromptStyle.Warning);
        if (fitted) TurnSunProtectionOff("a solar filter is fitted");
    }

    // --- watching the altitude limits ---------------------------------------------------------------

    /// <summary>How far past a GoTo altitude limit tracking may carry the telescope before it is stopped (GoTo lands a little off).</summary>
    public const double TrackingLimitMarginDeg = 0.5;

    private bool _trackingLimitHit;

    /// <summary>
    /// Called with every status. A hand controller or ASCOM driver tracks on its own and would follow
    /// a setting object down into the ground (or a rising one up into the mount): once the telescope
    /// is past a GoTo altitude limit, turn its tracking off. The WiFi/AUX connection stops at the
    /// limits itself.
    /// </summary>
    private async Task WatchAltitudeLimitsAsync(MountStatus status)
    {
        var mount = _mount;
        if (mount is null or AuxMount || !StopAtAltitudeLimits || !status.IsAligned || !status.IsTracking || status.IsSlewing)
        {
            _trackingLimitHit = false;
            return;
        }
        double alt = status.Horizontal.AltDeg;
        string? where = alt < _gotoMin - TrackingLimitMarginDeg ? $"below the lowest GoTo altitude of {_gotoMin:0}°"
            : alt > _gotoMax + TrackingLimitMarginDeg ? $"above the highest GoTo altitude of {_gotoMax:0}°"
            : null;
        if (where is null)
        {
            _trackingLimitHit = false;
            return;
        }
        if (_trackingLimitHit) return; // already acted; a failure has been reported
        _trackingLimitHit = true;

        try
        {
            await mount.SetTrackingAsync(false, Timeout(5));
            _suppressTrackingSet = true;
            IsTracking = false;
            _suppressTrackingSet = false;
            AddLog($"Tracking turned off: the telescope went {where} (altitude {alt:0.0}°).", isError: true);
        }
        catch (Exception ex) when (ex is TimeoutException or OperationCanceledException or IOException or InvalidOperationException or NotSupportedException)
        {
            string text = $"The telescope went {where} (altitude {alt:0.0}°), but tracking could not be turned off ({ex.Message}). " +
                          "Turn tracking off at the hand controller, or switch the mount off.";
            AddLog(text, isError: true);
            _prompt.Notify("The telescope is past the altitude limit", text, PromptStyle.Warning);
        }
    }

    // --- stopping -----------------------------------------------------------------------------------

    /// <summary>
    /// Stops the telescope, trying again (with a full Stop) if the telescope doesn't answer: a motor
    /// told to move keeps moving until it hears otherwise. Raises the alarm if it never answers.
    /// </summary>
    private async Task<bool> StopReliablyAsync(Func<IMount, Task> stop, string? successMessage)
    {
        var mount = _mount;
        if (mount is null) return true;
        Exception? last = null;
        for (int attempt = 1; attempt <= 3; attempt++)
        {
            try
            {
                await (attempt == 1 ? stop(mount) : mount.AbortAsync(Timeout(5)));
                if (successMessage is not null) AddLog(successMessage);
                return true;
            }
            catch (Exception ex) when (ex is TimeoutException or OperationCanceledException or IOException or InvalidOperationException or ObjectDisposedException)
            {
                last = ex;
                AddLog($"Stopping the telescope failed (try {attempt} of 3): {ex.Message}", isError: true);
            }
        }
        string text = $"The telescope did not confirm that it stopped ({last!.Message}). It may still be moving: " +
                      "press Stop again, or switch the mount off.";
        AddLog(text, isError: true);
        _prompt.Notify("The telescope may still be moving", text, PromptStyle.Warning);
        return false;
    }
}
