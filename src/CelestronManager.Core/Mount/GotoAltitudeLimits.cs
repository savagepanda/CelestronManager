namespace CelestronManager.Core.Mount;

/// <summary>
/// The altitude range a GoTo may aim at. The lower limit keeps the tube off the ground and trees;
/// the upper one keeps it from pointing so close to overhead that the back of the tube (diagonal,
/// camera) can hit the mount, and an alt-az mount has to swing round very fast to follow.
/// </summary>
public static class GotoAltitudeLimits
{
    public const double DefaultMinDeg = 5;
    public const double DefaultMaxDeg = 85;

    /// <summary>Why a GoTo to <paramref name="altDeg"/> is not allowed, e.g. "below the GoTo limit of 5°"; null if it is.</summary>
    public static string? Problem(double altDeg, double minDeg, double maxDeg) =>
        altDeg < minDeg ? $"below the GoTo limit of {minDeg:0}°"
        : altDeg > maxDeg ? $"above the GoTo limit of {maxDeg:0}° (too close to overhead)"
        : null;

    /// <summary>Checks a lowest/highest pair entered in Settings; returns an error message, or null if they are usable.</summary>
    public static string? Validate(double minDeg, double maxDeg) =>
        minDeg < -10 || minDeg > 80 ? "The lowest GoTo altitude must be between -10 and 80 degrees."
        : maxDeg < 30 || maxDeg > 90 ? "The highest GoTo altitude must be between 30 and 90 degrees."
        : maxDeg - minDeg < 10 ? "The highest GoTo altitude must be at least 10 degrees above the lowest."
        : null;
}
