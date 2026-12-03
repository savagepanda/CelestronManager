using CelestronManager.Core.Astronomy;
using CelestronManager.Core.Tracking;

namespace CelestronManager.Core.Aircraft;

/// <summary>One aircraft's last reported position (ADS-B), with what it is doing.</summary>
public sealed record AircraftReport(
    string Hex,
    string? Callsign,
    string? Registration,
    string? Type,
    double LatDeg,
    double LonDeg,
    /// <summary>Height above the WGS84 ellipsoid (GPS), or pressure altitude when that is all there is; metres.</summary>
    double HeightM,
    bool HeightIsGps,
    double GroundSpeedMps,
    double TrackDeg,
    double VerticalRateMps,
    /// <summary>When the position was measured.</summary>
    DateTime PositionUtc)
{
    public const double FeetToMetres = 0.3048;
    public const double KnotsToMps = 0.514444;

    /// <summary>The callsign if it sends one, else the registration, else its ICAO address.</summary>
    public string Name => Callsign is { Length: > 0 } c ? c : Registration is { Length: > 0 } r ? r : Hex.ToUpperInvariant();
}

/// <summary>
/// An aircraft seen from the observer, flying on in a straight line from its last report (dead
/// reckoning). Reports arrive every few seconds, so the straight line only has to hold for moments.
/// </summary>
public sealed class AircraftTarget : IMovingTarget
{
    /// <summary>After this long without a report the aircraft is lost (it landed, turned away or the feed stopped).</summary>
    public static readonly TimeSpan MaxReportAge = TimeSpan.FromSeconds(30);

    private readonly Vec3 _observer;
    private volatile State _state;

    private sealed record State(AircraftReport Report, Vec3 Ecef, Vec3 VelocityEcef);

    public AircraftTarget(AircraftReport report, ObserverLocation site)
    {
        Site = site;
        _observer = Geodesy.ObserverEcef(site);
        _state = Make(report);
    }

    public ObserverLocation Site { get; }
    public AircraftReport Report => _state.Report;
    public string Id => IdFor(Report.Hex);
    public string Name => Report.Name;

    public static string IdFor(string hex) => $"ac:{hex.ToLowerInvariant()}";

    /// <summary>Takes a newer report (from the feed) for this aircraft.</summary>
    public void Update(AircraftReport report)
    {
        if (report.PositionUtc >= _state.Report.PositionUtc) _state = Make(report);
    }

    private static State Make(AircraftReport r)
    {
        var ecef = Geodesy.GeodeticToEcef(r.LatDeg, r.LonDeg, r.HeightM / 1000);
        var enu = new Vec3(r.GroundSpeedMps * AstroMath.SinD(r.TrackDeg), r.GroundSpeedMps * AstroMath.CosD(r.TrackDeg), r.VerticalRateMps) * 0.001;
        return new State(r, ecef, Geodesy.FromEnu(enu, r.LatDeg, r.LonDeg));
    }

    public LookAngles? LookAt(DateTime utc)
    {
        var s = _state;
        double dt = (utc - s.Report.PositionUtc).TotalSeconds;
        if (dt > MaxReportAge.TotalSeconds + 180 || dt < -600) return null; // far outside what dead reckoning can say
        var where = s.Ecef + s.VelocityEcef * dt;
        return Geodesy.LookFromEnu(Geodesy.ToEnu(where - _observer, Site));
    }

    /// <summary>The report is too old to follow on (see <see cref="MaxReportAge"/>).</summary>
    public bool IsStale(DateTime utc) => utc - Report.PositionUtc > MaxReportAge;
}
