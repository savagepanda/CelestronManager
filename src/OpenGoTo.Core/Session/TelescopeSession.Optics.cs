using OpenGoTo.Core.Aircraft;
using OpenGoTo.Core.Catalog;
using OpenGoTo.Core.Optics;
using OpenGoTo.Core.Satellites;
using OpenGoTo.Core.Tracking;

namespace OpenGoTo.Core.Session;

/// <summary>The telescope's optics and eyepieces, and which eyepiece to use for what is selected or followed.</summary>
public partial class TelescopeSession
{
    /// <summary>The telescope's aperture in mm (20-2000).</summary>
    public double ApertureMm
    {
        get => _settings.ApertureMm;
        set => SetOptics(() => _settings.ApertureMm = Math.Round(Math.Clamp(value, 20, 2000), 1));
    }

    /// <summary>The telescope's focal length in mm (100-20000).</summary>
    public double TelescopeFocalLengthMm
    {
        get => _settings.TelescopeFocalLengthMm;
        set => SetOptics(() => _settings.TelescopeFocalLengthMm = Math.Round(Math.Clamp(value, 100, 20000), 1));
    }

    /// <summary>
    /// The eyepieces as typed: "25 mm 50° Plössl, 9 mm 52°, 6 mm 82°" (focal length, apparent field, name).
    /// Entries that can't be read are left out, and the log says which.
    /// </summary>
    public string EyepiecesText
    {
        get => Eyepiece.FormatList(_settings.Eyepieces);
        set
        {
            var list = Eyepiece.ParseList(value ?? "", out var problems);
            if (problems.Count > 0)
                AddLog($"Eyepieces not understood (type the focal length in mm, then the apparent field in degrees): {string.Join(", ", problems)}", isError: true);
            SetOptics(() => _settings.Eyepieces = list);
        }
    }

    public TelescopeOptics Optics => new(_settings.ApertureMm, _settings.TelescopeFocalLengthMm, _settings.Eyepieces);

    /// <summary>"203 mm f/10.0, useful up to 350×. 25 mm: 81×, 0.62° field, exit pupil 2.5 mm".</summary>
    public string OpticsSummary
    {
        get
        {
            var o = Optics;
            var lines = new List<string> { $"{o.ApertureMm:0} mm f/{o.FocalLengthMm / o.ApertureMm:0.0}, useful up to about {o.MaxUsefulMagnification:0}×." };
            foreach (var v in o.Views())
                lines.Add($"{v.Eyepiece.Label}: {v.Magnification:0}×, {EyepieceView.FieldText(v.TrueFieldDeg)} field, exit pupil {v.ExitPupilMm:0.0} mm" +
                          (v.ExitPupilMm > TelescopeOptics.EyePupilMm ? " (wider than the eye's pupil: some light is lost)" :
                           v.Magnification > o.MaxUsefulMagnification * 1.05 ? " (more than this telescope can show)" : ""));
            if (o.Eyepieces.Count == 0) lines.Add(EyepieceAdvisor.NoEyepieces);
            return string.Join(Environment.NewLine, lines);
        }
    }

    private void SetOptics(Action change)
    {
        change();
        _settings.Save();
        OnPropertyChanged(nameof(ApertureMm));
        OnPropertyChanged(nameof(TelescopeFocalLengthMm));
        OnPropertyChanged(nameof(EyepiecesText));
        OnPropertyChanged(nameof(OpticsSummary));
        OnPropertyChanged(nameof(SkyQualityText)); // the telescope's limit
        UpdateSelectedDetails();
        RefreshTonight(); // what the aperture shows
    }

    /// <summary>"Eyepiece: 25 mm (81×, 0.62° field): medium power darkens the sky around it. It is 3.2′ across..."</summary>
    private string EyepieceLine(CelestialObject obj, DateTime utc) =>
        "Eyepiece: " + EyepieceAdvisor.ForObject(Optics, obj.Kind, obj.GetSizeArcmin(utc)).Text;

    private string? SatelliteEyepiece(SatelliteTarget sat, DateTime utc, double skyRateDegPerSec) =>
        sat.LookAt(utc) is { } look
            ? EyepieceAdvisor.ForMover(Optics, SatelliteMagnitudes.Shared.SizeFor(sat.Orbit.Elements), look.RangeKm, skyRateDegPerSec, aircraft: false).Text
            : null;

    private string AircraftEyepiece(AircraftReport r, double rangeKm, double skyRateDegPerSec) =>
        EyepieceAdvisor.ForMover(Optics, AircraftSizes.WingspanM(r.Type), rangeKm, skyRateDegPerSec, aircraft: true).Text;
}
