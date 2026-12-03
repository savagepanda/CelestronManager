using System.Globalization;
using System.Net.Http;
using OpenGoTo.Core.Astronomy;
using OpenGoTo.Core.Landmarks;
using OpenGoTo.Core.Mount;
using OpenGoTo.Core.Phone;

namespace OpenGoTo.Core.Session;

/// <summary>
/// Landmarks: things on the ground picked on a map (a mast, a spire, a peak), kept per observing
/// location. With the WiFi (AUX) connection the telescope can be aligned on them by day: their
/// direction comes from the two map positions, so no stars and no compass are needed.
/// </summary>
public partial class TelescopeSession
{
    private LandmarkStore? _landmarkStore;

    private LandmarkStore LandmarkStore => _landmarkStore ??= _settings.ReadOnly
        ? LandmarkStore.InMemory()
        : LandmarkStore.Load(Path.Combine(_settings.FolderPath, "landmarks.json"));

    /// <summary>Looks up the height of the ground at a landmark and at the telescope (replaceable in tests).</summary>
    public ElevationClient Elevations { get; set; } = new();

    /// <summary>The landmarks added at the observing location.</summary>
    public IReadOnlyList<Landmark> Landmarks => LandmarkStore.Find(Site);

    /// <summary>The lowest saved landmark's apparent altitude, or +infinity (see <see cref="AuxMount.LowestLandmarkAltDeg"/>).</summary>
    private double LowestLandmarkAltDeg()
    {
        var site = Site;
        var alts = Landmarks.Select(l => LandmarkDirection.Apparent(l, site).AltDeg).ToList();
        return alts.Count == 0 ? double.PositiveInfinity : alts.Min();
    }

    internal PhoneLandmarks PhoneLandmarks()
    {
        var site = Site;
        string note = _mount switch
        {
            null => "Connect the telescope over WiFi to align on a landmark.",
            not AuxMount => "Aligning on landmarks needs the WiFi (AUX) connection: with a hand controller or driver, it keeps its own alignment.",
            _ => "",
        };
        if (LocationNeedsSetting)
            note = "Set your location first, from the phone's GPS while standing at the telescope (Settings tab): landmark directions are worked out from it. " + note;
        var rows = Landmarks.Select(l =>
        {
            var look = LandmarkDirection.Apparent(l, site);
            double km = LandmarkDirection.DistanceKm(l, site);
            string distance = km < 1 ? $"{km * 1000:0} m" : $"{km:0.0} km";
            string height = l.HeightAboveGroundM > 0 ? $"; {l.HeightAboveGroundM:0.#} m above ground {l.GroundElevationM:0} m" : $"; ground {l.GroundElevationM:0} m";
            string detail = $"{distance} away, {look.AltDeg:0.0}° up, az {look.AzDeg:0.0}° {HorizontalCoordinates.CompassPoint(look.AzDeg)}{height}";
            string? warning = LandmarkDirection.DistanceProblem(km) is { } p ? $"Can't align on it: {p}"
                : km < LandmarkDirection.GoodDistanceKm ? "Close by: a few metres' error in your location shows here. Something over 1 km away aligns better."
                : null;
            return new PhoneLandmark(l.Id, l.Name, l.LatitudeDeg, l.LongitudeDeg, Math.Round(look.AltDeg, 3), Math.Round(look.AzDeg, 3),
                Math.Round(km, 3), detail, warning);
        }).ToList();
        return new PhoneLandmarks(_mount is AuxMount && !LocationNeedsSetting, note.Trim(), site.LatitudeDeg, site.LongitudeDeg, rows,
            ElevationClient.Attribution);
    }

    internal async Task<PhoneResult> PhoneAddLandmarkAsync(PhoneLandmarkRequest r)
    {
        string name = (r.Name ?? "").Trim();
        if (name.Length == 0) return new(false, "Give the landmark a name.");
        if (name.Length > 40) name = name[..40];
        if (LocationNeedsSetting) return new(false, "Set your location first (Settings tab), from the phone's GPS while standing at the telescope.");
        var site = Site;
        double km = Geodesy.GroundDistanceKm(site.LatitudeDeg, site.LongitudeDeg, r.Lat, r.Lon);
        if (LandmarkDirection.DistanceProblem(km) is { } problem) return new(false, $"Can't use that place: {problem}");

        double ground;
        double? observer = null;
        if (r.GroundElevation is { } typed)
        {
            ground = typed;
        }
        else
        {
            try
            {
                var heights = await Elevations.FetchAsync([(r.Lat, r.Lon), (site.LatitudeDeg, site.LongitudeDeg)]);
                ground = heights[0];
                observer = heights[1];
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or FormatException)
            {
                AddLog($"Couldn't look up the landmark's height: {ex.Message}", isError: true);
                return new(false, "Couldn't look up how high the ground is there (is the server online?). " +
                    "Type the height of the ground at the landmark above sea level, from a map, and save again.");
            }
        }

        var landmark = new Landmark(Guid.NewGuid().ToString("N")[..10], name, r.Lat, r.Lon, ground, r.HeightAboveGround, observer);
        LandmarkStore.Add(site, landmark);
        ApplySafetyToMount();
        var look = LandmarkDirection.Apparent(landmark, site);
        AddLog(string.Create(CultureInfo.InvariantCulture,
            $"Landmark added: {name}, {km:0.0} km away, {look.AltDeg:0.0}° up, az {look.AzDeg:0.0}°."));
        return new(true, $"{name} saved: {look.AltDeg:0.0}° up in the {HorizontalCoordinates.CompassPoint(look.AzDeg)}.");
    }

    internal PhoneResult PhoneRemoveLandmark(string id)
    {
        if (!LandmarkStore.Remove(id)) return new(false, "There is no such landmark.");
        ApplySafetyToMount();
        return new(true, "Landmark removed.");
    }

    /// <summary>The user confirmed on the phone that the landmark is centred in the eyepiece.</summary>
    internal async Task<PhoneResult> PhoneAlignOnLandmarkAsync(string id)
    {
        if (_mount is not { } mount) return NotConnected;
        if (mount is not AuxMount aux)
            return new(false, "Aligning on landmarks needs the WiFi (AUX) connection: with a hand controller or driver, it keeps its own alignment.");
        if (LocationNeedsSetting) return new(false, "Set your location first (Settings tab).");
        if (Landmarks.FirstOrDefault(l => l.Id == id) is not { } landmark) return new(false, "There is no such landmark here.");
        var site = Site;
        if (LandmarkDirection.DistanceProblem(LandmarkDirection.DistanceKm(landmark, site)) is { } problem)
            return new(false, $"Can't align on {landmark.Name}: {problem}");
        var look = LandmarkDirection.Apparent(landmark, site);
        try
        {
            await aux.SyncOnLandmarkAsync(look.Horizontal, landmark.Name, Timeout(10));
            AddLog($"Phone: aligned on the landmark {landmark.Name}.");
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

    /// <summary>Points the aligned telescope at a landmark, to see how well it is aligned.</summary>
    internal async Task<PhoneResult> PhoneGotoLandmarkAsync(string id)
    {
        if (Landmarks.FirstOrDefault(l => l.Id == id) is not { } landmark) return new(false, "There is no such landmark here.");
        var look = LandmarkDirection.Apparent(landmark, Site);
        var r = await PhoneAimAsync(look.AltDeg, look.AzDeg, track: false);
        return r.Ok ? new(true, $"Slewing to {landmark.Name}. The telescope stays there until you GoTo something else or press STOP.") : r;
    }
}
