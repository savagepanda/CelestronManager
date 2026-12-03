using OpenGoTo.Core.Astronomy;
using static OpenGoTo.Core.Astronomy.AstroMath;

namespace OpenGoTo.Core.Landmarks;

/// <summary>
/// Something on the ground that can be seen from the telescope (a mast, a chimney, a church spire, a
/// peak), at a place picked on a map. Its direction, worked out from the two map positions, is an
/// alignment point by day, with no stars and no compass.
/// </summary>
/// <param name="GroundElevationM">Height of the ground at the landmark above sea level.</param>
/// <param name="HeightAboveGroundM">How far above that ground the point centred in the eyepiece is (the top of a 30 m mast: 30).</param>
/// <param name="ObserverGroundM">
/// Height of the ground at the telescope above sea level, looked up from the same elevation model as
/// <paramref name="GroundElevationM"/> (so the two agree); null to use the site's elevation setting.
/// </param>
public sealed record Landmark(
    string Id,
    string Name,
    double LatitudeDeg,
    double LongitudeDeg,
    double GroundElevationM,
    double HeightAboveGroundM,
    double? ObserverGroundM);

/// <summary>Where a landmark is seen from the telescope.</summary>
public static class LandmarkDirection
{
    /// <summary>How high the telescope's eyepiece is above the ground it stands on.</summary>
    public const double EyeHeightM = 1.5;

    /// <summary>
    /// The refraction coefficient near the ground: light along the ground curves with about this fraction
    /// of the Earth's curvature, lifting distant things a little (more on cold, still nights).
    /// </summary>
    public const double RefractionCoefficient = 0.13;

    /// <summary>Closer than this, a few metres' error in where the telescope is turns into degrees.</summary>
    public const double MinDistanceKm = 0.2;

    /// <summary>Closer than this, the direction is less accurate than centring a star (5 m off is 0.3° at 1 km).</summary>
    public const double GoodDistanceKm = 1;

    /// <summary>Further than this is taken for a mistake in the position.</summary>
    public const double MaxDistanceKm = 150;

    private const double EarthRadiusKm = 6371.0;

    /// <summary>
    /// The direction the telescope has to point to see the landmark, as it appears (with the bending of
    /// light along the ground, which is far less than the refraction of starlight near the horizon).
    /// </summary>
    public static LookAngles Apparent(Landmark landmark, ObserverLocation site)
    {
        double observerM = (landmark.ObserverGroundM ?? site.ElevationM) + EyeHeightM;
        double targetM = landmark.GroundElevationM + landmark.HeightAboveGroundM;
        var observer = Geodesy.GeodeticToEcef(site.LatitudeDeg, site.LongitudeDeg, observerM / 1000);
        var target = Geodesy.GeodeticToEcef(landmark.LatitudeDeg, landmark.LongitudeDeg, targetM / 1000);
        var look = Geodesy.LookFromEnu(Geodesy.ToEnu(target - observer, site));
        double lift = RefractionCoefficient * look.RangeKm / (2 * EarthRadiusKm) * RadToDeg;
        return look with { AltDeg = look.AltDeg + lift };
    }

    /// <summary>Distance along the ground from the telescope, km.</summary>
    public static double DistanceKm(Landmark landmark, ObserverLocation site) =>
        Geodesy.GroundDistanceKm(site.LatitudeDeg, site.LongitudeDeg, landmark.LatitudeDeg, landmark.LongitudeDeg);

    /// <summary>Why a landmark at this distance can't be used, or null.</summary>
    public static string? DistanceProblem(double km) =>
        km < MinDistanceKm ? $"it is only {km * 1000:0} m away: a few metres' error in where the telescope is would throw the alignment off by degrees. Pick something at least 1 km away."
        : km > MaxDistanceKm ? $"it is {km:0} km away: check the position."
        : null;
}
