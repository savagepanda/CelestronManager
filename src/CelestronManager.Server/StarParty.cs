using CelestronManager.Core.Astronomy;
using CelestronManager.Core.Catalog;
using CelestronManager.Core.Session;

namespace CelestronManager.Server;

/// <summary>
/// Several telescopes on one server (a star party): each one that shares its activity sees where the
/// others that share theirs point, and what they are looking at. A telescope that doesn't share is
/// neither shown to the others nor shown them. Only where they point is shared, never their keys.
/// </summary>
public static class StarParty
{
    /// <summary>How close the telescope must point to an object to be "on" it, and to be "near" it (degrees).</summary>
    private const double OnDeg = 0.5, NearDeg = 1.5;

    public static void Map(RouteGroupBuilder desk, RigRegistry rigs)
    {
        desk.MapGet("/sky/others", async (HttpContext c) =>
        {
            var me = DeskApi.Of(c);
            var all = rigs.All;
            int others = all.Count(r => r.Id != me.Id);
            if (!await me.Context.InvokeAsync(() => me.Session.Settings.ShareActivity))
                return Results.Ok(new OthersReply(false, others, []));
            var list = new List<RigActivity>();
            foreach (var rig in all.Where(r => r.Id != me.Id))
            {
                try
                {
                    if (await rig.Context.InvokeAsync(() => Describe(rig)).WaitAsync(TimeSpan.FromSeconds(2)) is { } a) list.Add(a);
                }
                catch (Exception ex) when (ex is TimeoutException or ObjectDisposedException or OperationCanceledException)
                {
                    // Busy, or being removed: leave it out this time.
                }
            }
            return Results.Ok(new OthersReply(true, others, list));
        });
    }

    /// <summary>What a telescope is doing, if it shares its activity. Runs on its session's thread.</summary>
    public static RigActivity? Describe(Rig rig)
    {
        var s = rig.Session;
        if (!s.Settings.ShareActivity) return null;
        var status = s.LastMountStatus;
        if (!s.IsConnected || status is null)
            return new RigActivity(rig.Id, rig.Name, false, false, null, null, false, false, "Not connected", null, null, null);

        var now = DateTime.UtcNow;
        var at = status.Position;
        string? onId = null, onName = null, doing = null;
        if (s.IsFollowing && s.FollowTargetName is { } following)
        {
            onId = s.FollowTargetId is { } id && id.Contains(':') ? id : null; // a satellite or aircraft the others may see too
            onName = following;
            doing = $"Following {following}";
        }
        else if (s.SelectedObject?.Object is { } sel && (status.IsSlewing || sel.GetPositionOfDate(now, s.Site).SeparationTo(at) <= NearDeg))
        {
            (onId, onName) = (sel.Id, ShortName(sel));
            doing = status.IsSlewing ? $"Slewing to {onName}" : $"On {onName}";
        }
        else if (!status.IsSlewing && Nearest(s, at, now) is { } near)
        {
            (onId, onName) = (near.Obj.Id, ShortName(near.Obj));
            doing = near.Sep <= OnDeg ? $"On {onName}" : $"Near {onName}";
        }
        else if (status.IsSlewing) doing = "Slewing";

        return new RigActivity(rig.Id, rig.Name, true, status.IsAligned, Math.Round(at.RaHours, 5), Math.Round(at.DecDeg, 4),
            status.IsSlewing, status.IsTracking, s.MountState, onId, onName, doing);
    }

    /// <summary>"M 31" for Messier objects, the name for named stars and planets, else the catalogue number.</summary>
    private static string ShortName(CelestialObject o)
    {
        if (o.Aliases.FirstOrDefault(a => a.StartsWith("M ", StringComparison.Ordinal)) is not { } m) return o.Name;
        return o.Name == o.Id || o.Name.StartsWith("M ", StringComparison.Ordinal) ? m : $"{m} ({o.Name})";
    }

    /// <summary>The brightest-looking object within <see cref="NearDeg"/> of where the telescope points, by distance weighed with brightness.</summary>
    private static (CelestialObject Obj, double Sep)? Nearest(TelescopeSession s, EquatorialCoordinates at, DateTime now)
    {
        var p = Vector(at);
        double cosNear = Math.Cos(NearDeg * Math.PI / 180);
        (CelestialObject Obj, double Sep, double Score)? best = null;
        void Consider(CelestialObject o, double[] v, double? mag)
        {
            double d = p[0] * v[0] + p[1] * v[1] + p[2] * v[2];
            if (d < cosNear) return;
            double sep = Math.Acos(Math.Clamp(d, -1, 1)) * 180 / Math.PI;
            double score = sep + 0.08 * (mag ?? 12); // a degree is worth about 12 magnitudes
            if (best is null || score < best.Value.Score) best = (o, sep, score);
        }
        foreach (var (o, v, mag) in Fixed(s.Catalog)) Consider(o, v, mag);
        foreach (var o in s.Catalog.Objects.OfType<SolarSystemObject>())
        {
            if (o.Body == SolarSystemBody.Sun) continue;
            Consider(o, Vector(o.GetPositionOfDate(now, s.Site)), o.GetMagnitude(now) - 10); // planets win
        }
        return best is { } b ? (b.Obj, b.Sep) : null;
    }

    private static List<(CelestialObject Obj, double[] V, double? Mag)>? _fixed;
    private static readonly Lock Gate = new();

    /// <summary>
    /// The objects worth naming (stars, Messier objects and deep-sky objects to magnitude 10), with their
    /// directions of date, worked out once: precession moves them by far less than "near" over a night.
    /// </summary>
    private static List<(CelestialObject Obj, double[] V, double? Mag)> Fixed(ObjectCatalog catalog)
    {
        lock (Gate)
        {
            if (_fixed is not null) return _fixed;
            var now = DateTime.UtcNow;
            return _fixed = catalog.Objects.OfType<FixedObject>()
                .Where(o => o.Kind is ObjectKind.Star or ObjectKind.DoubleStar || o.IsMessier || o.Magnitude <= 10)
                .Select(o => ((CelestialObject)o, Vector(Transforms.PrecessFromJ2000(o.J2000, now)), o.Magnitude))
                .ToList();
        }
    }

    private static double[] Vector(EquatorialCoordinates e)
    {
        double ra = e.RaHours * 15 * Math.PI / 180, dec = e.DecDeg * Math.PI / 180;
        return [Math.Cos(dec) * Math.Cos(ra), Math.Cos(dec) * Math.Sin(ra), Math.Sin(dec)];
    }

    private sealed record OthersReply(bool Sharing, int Others, IReadOnlyList<RigActivity> Telescopes);
}

/// <summary>
/// Another telescope on the server, for the sky view: where it points (RA/Dec of date, so each sky turns
/// it to its own horizon) and what it is on.
/// </summary>
public sealed record RigActivity(
    string Id, string Name, bool Connected, bool Aligned, double? RaHours, double? DecDeg, bool Slewing, bool Tracking,
    string State, string? OnId, string? OnName, string? Doing);
