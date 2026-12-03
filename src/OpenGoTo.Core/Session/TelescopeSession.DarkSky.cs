using System.Globalization;
using OpenGoTo.Core.Astronomy;
using OpenGoTo.Core.Catalog;
using OpenGoTo.Core.DarkSky;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace OpenGoTo.Core.Session;

/// <summary>
/// How dark the site's sky is (the light-pollution atlas, a Bortle class or SQM reading typed in, or a star
/// count from the phone), and the sky now with the Moon and twilight, which Tonight uses to rate what will show.
/// </summary>
public partial class TelescopeSession
{
    /// <summary>A sky set by hand or counted applies within this distance of where it was set; elsewhere the atlas does.</summary>
    private const double SkyOverrideRadiusKm = 10;

    [ObservableProperty] private bool _plannerAutoLimit;

    /// <summary>The last reading from the phone's camera that can be taken as the site's sky, until it is.</summary>
    private CameraSkyReading? _cameraReading;

    /// <summary>Where pictures from the phone's camera are kept (next to this telescope's settings); null when nothing may be written.</summary>
    internal string? SkyCaptureFolder => _settings.ReadOnly ? null : Path.Combine(_settings.FolderPath, "sky-captures");

    partial void OnPlannerAutoLimitChanged(bool value)
    {
        _settings.PlannerAutoLimit = value;
        _settings.Save();
        RefreshTonight();
    }

    /// <summary>The site's sky on a dark, moonless night.</summary>
    public SiteSky SiteSky => SiteSky.For(Site, SkyOverrideHere, _settings.SkySqmSource);

    /// <summary>The sky set by hand or counted, if it was set near the current location.</summary>
    private double? SkyOverrideHere =>
        _settings.SkySqm is { } sqm && Geodesy.GroundDistanceKm(_settings.SkySqmLatitudeDeg, _settings.SkySqmLongitudeDeg,
            _settings.LatitudeDeg, _settings.LongitudeDeg) <= SkyOverrideRadiusKm ? sqm : null;

    /// <summary>The sky now: the site's darkness plus the Moon and twilight.</summary>
    public SkyConditions SkyNow(DateTime utc) => SkyConditions.At(SiteSky, Site, utc);

    /// <summary>"Bortle 5 (suburban sky), SQM 19.9, from the light-pollution atlas. Faintest star: 5.5 by eye, 13.3 in the telescope."</summary>
    public string SkyQualityText
    {
        get
        {
            var sky = SiteSky;
            return $"{sky.Describe()}. On a dark, moonless night the faintest stars are about magnitude {sky.NakedEyeLimit:0.0} " +
                   $"by eye and {SkyBrightness.TelescopeLimit(sky.Sqm, ApertureMm):0.0} in the telescope.";
        }
    }

    /// <summary>
    /// The sky as typed in Settings: a Bortle class (1-9) or an SQM reading (15-22); empty for the atlas.
    /// Shows the value set, or empty when the atlas is used.
    /// </summary>
    public string SkyInputText
    {
        get => SkyOverrideHere is { } sqm ? sqm.ToString("0.0#", CultureInfo.InvariantCulture) : "";
        set
        {
            string text = (value ?? "").Trim().Replace(',', '.');
            if (text.Length == 0) { UseAtlasSky(); return; }
            if (!double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double v)
                || v is < 1 or > 22.5 || v is > 9.5 and < 15)
            {
                AddLog("Sky darkness: type a Bortle class (1 to 9) or a Sky Quality Meter reading (15 to 22), or leave it empty for the atlas.", isError: true);
                OnPropertyChanged(nameof(SkyInputText));
                return;
            }
            double sqm = v <= 9.5 ? SkyBrightness.SqmForBortle((int)Math.Round(v)) : v;
            SetSkyOverride(sqm, SkySource.Manual);
        }
    }

    /// <summary>Goes back to the light-pollution atlas for the site's sky.</summary>
    [RelayCommand]
    private void UseAtlasSky()
    {
        if (_settings.SkySqm is null) { OnSkyChanged(); return; }
        _settings.SkySqm = null;
        _settings.Save();
        AddLog($"Sky darkness: using the light-pollution atlas ({SiteSky.Describe()}).");
        OnSkyChanged();
    }

    private void SetSkyOverride(double sqm, SkySource source)
    {
        _settings.SkySqm = Math.Round(Math.Clamp(sqm, 15, SkyBrightness.NaturalSqm), 2);
        _settings.SkySqmSource = source;
        _settings.SkySqmLatitudeDeg = _settings.LatitudeDeg;
        _settings.SkySqmLongitudeDeg = _settings.LongitudeDeg;
        _settings.Save();
        AddLog($"Sky darkness set: {SiteSky.Describe()}.");
        OnSkyChanged();
    }

    /// <summary>The chart to estimate the sky's darkness by counting stars (the phone's darkness test).</summary>
    public DarknessChart DarknessChart() => DarknessTest.Build(Site, DateTime.UtcNow);

    /// <summary>
    /// Records a star count: <paramref name="faintestSeen"/> is the faintest chart that matched the sky,
    /// for the field at <paramref name="field"/>. Returns the site's sky it gives.
    /// </summary>
    public SiteSky ApplyStarCount(double faintestSeen, HorizontalCoordinates field)
    {
        double sqm = DarknessTest.SqmFromCount(faintestSeen, field, Site, DateTime.UtcNow);
        SetSkyOverride(sqm, SkySource.StarCount);
        return SiteSky;
    }

    private void OnSkyChanged()
    {
        OnPropertyChanged(nameof(SiteSky));
        OnPropertyChanged(nameof(SkyQualityText));
        OnPropertyChanged(nameof(SkyInputText));
        RefreshTonight();
        UpdateSearchResults();
        UpdateSelectedDetails();
    }

    /// <summary>"Visibility: Good. Surface brightness 21.8 mag/arcsec² against a sky of 19.6 here." Null when not rated.</summary>
    private static string? VisibilityLine(VisibleObject v) =>
        v.Rating is { } r ? $"Visibility: {r.Label}. {r.Detail}" : null;

    /// <summary>"Sky now: SQM 19.4 overhead (Bortle 5 site, brightened by the Moon (64% lit))."</summary>
    private string SkyNowText(SkyConditions sky)
    {
        if (sky.RatedForDarkness)
            return $"Sky: {(sky.SunAltDeg > -0.8 ? "daylight" : "twilight")} - ratings are for when it is dark and the Moon is down " +
                   $"(Bortle {sky.Site.Bortle}, SQM {sky.Site.Sqm:0.0}).";
        string brighter = sky.Brighteners();
        return $"Sky: SQM {sky.ZenithSqm:0.0} overhead (Bortle {sky.Site.Bortle} site" + (brighter.Length > 0 ? $", brightened by {brighter}" : "") + ").";
    }
}
