using CelestronManager.Core.Astronomy;
using CelestronManager.Core.Tracking;

namespace CelestronManager.Core.Mount;

public enum MountAxis { Azimuth, Altitude }

public sealed record MountStatus(
    /// Where the telescope is pointing, equinox of date.
    EquatorialCoordinates Position,
    HorizontalCoordinates Horizontal,
    bool IsSlewing,
    bool IsTracking,
    bool IsAligned,
    /// Human-readable alignment state, e.g. "Aligned by hand controller" or "2-star model, RMS 4.1'".
    string AlignmentInfo);

/// <summary>
/// A telescope mount. Coordinates passed in and out are apparent coordinates referred to the
/// equinox of date ("JNow"), which is what the Celestron hand controller uses.
/// </summary>
public interface IMount : IAsyncDisposable
{
    /// <summary>E.g. "NexStar+ HC v5.35 via COM3".</summary>
    string Description { get; }

    bool IsConnected { get; }

    /// <summary>The mount turns on RA/Dec axes rather than azimuth/altitude (known once connected).</summary>
    bool IsEquatorial => false;

    /// <summary>Raised from a background thread when the connection drops unexpectedly.</summary>
    event EventHandler<Exception>? ConnectionLost;

    Task ConnectAsync(CancellationToken ct);
    Task<MountStatus> GetStatusAsync(CancellationToken ct);
    Task GotoAsync(EquatorialCoordinates target, CancellationToken ct);

    /// <summary>Tells the mount it is now centred on <paramref name="actual"/> (alignment / pointing correction).</summary>
    Task SyncAsync(EquatorialCoordinates actual, CancellationToken ct);

    /// <summary>Starts moving an axis at a fixed rate (-9..9, sign = direction, 0 = stop).</summary>
    Task MoveAxisAsync(MountAxis axis, int rate, CancellationToken ct);

    /// <summary>Stops all motion, including a GoTo in progress.</summary>
    Task AbortAsync(CancellationToken ct);

    Task SetTrackingAsync(bool enabled, CancellationToken ct);

    /// <summary>Removes alignment / sync points kept by this app (no effect on hand-controller alignment).</summary>
    void ClearAlignment();

    /// <summary>Why this connection can't follow satellites and aircraft, or null if it can.</summary>
    string? FollowUnsupportedReason =>
        "Following satellites and aircraft needs the Evolution WiFi or AUX connection, which drives the motors directly.";

    /// <summary>What the telescope is following, while it is (also after it ended, until the next command).</summary>
    TargetFollower? Follower => null;

    /// <summary>
    /// Starts following something moving fast (a satellite or an aircraft): stops any GoTo and
    /// tracking and drives the axes itself. GoTo, the arrow buttons, Stop, Align and tracking all stop it.
    /// </summary>
    Task StartFollowingAsync(IMovingTarget target, FollowLimits limits) =>
        throw new InvalidOperationException(FollowUnsupportedReason);

    /// <summary>Stops following (if it is) and goes back to tracking the sky where the telescope points.</summary>
    Task StopFollowingAsync() => Task.CompletedTask;
}
