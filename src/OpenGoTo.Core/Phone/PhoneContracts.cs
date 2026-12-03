using OpenGoTo.Core.Astronomy;
using OpenGoTo.Core.Catalog;
using OpenGoTo.Core.Horizon;
using OpenGoTo.Core.Mount;

namespace OpenGoTo.Core.Phone;

/// <summary>What the phone page shows about the telescope (sent as JSON every second).</summary>
public sealed record PhoneState(
    bool Connected,
    /// "aux" when this app keeps the alignment (WiFi / AUX), "handController" when the hand controller does; null when not connected.
    string? MountKind,
    bool Aligned,
    string AlignmentInfo,
    int SyncCount,
    /// Where the telescope points; null when not connected or not aligned (the motors alone do not know).
    PhonePoint? Scope,
    bool Slewing,
    int Rate,
    string Message,
    /// The object selected on the PC, with its position now; null when nothing is selected.
    PhoneSkyObject? Selected,
    /// Goes up every time the selection on the PC changes, so the phone can follow it.
    int SelectionSeq,
    /// The rest of the server's telescope panel, for the phone remote.
    PhoneRemoteState? Remote = null,
    /// Questions and messages waiting for an answer in the browser (a headless host has no screen to show them on).
    IReadOnlyList<PhonePrompt>? Prompts = null,
    /// True when the Sun is down at the observing location: the page turns red to keep night vision.
    bool Dark = true);

/// <summary>A question (yes/no) or a message (OK) for whoever is using the telescope in a browser.</summary>
/// <param name="Style">"question", "warning" or "information".</param>
/// <param name="Question">True for a yes/no question; false for a message that only needs dismissing.</param>
public sealed record PhonePrompt(int Id, string Title, string Message, string Style, bool Question);

public sealed record PhonePoint(double Alt, double Az);

/// <param name="Kind">"star", "planet", "moon", "sun" or "deepsky".</param>
/// <param name="Candidate">True for the stars and planets offered for alignment.</param>
/// <param name="Type">What it is, in words: "Galaxy", "Open cluster", "Planet"...</param>
public sealed record PhoneSkyObject(string Id, string Name, string Kind, double? Mag, double Alt, double Az, string Constellation, bool Candidate,
    string? Type = null);

/// <param name="Horizon">The saved skyline, one altitude per degree of azimuth from north (null where not traced).</param>
/// <param name="Sun">Where the Sun is (to line the compass up on it when tracing the skyline); null when it is down.</param>
public sealed record PhoneSky(DateTime Utc, IReadOnlyList<PhoneSkyObject> Objects, string? SuggestedId,
    IReadOnlyList<double?>? Horizon = null, PhonePoint? Sun = null);

public sealed record PhoneResult(bool Ok, string Message);

/// <summary>A landmark saved for the observing location, with where it is seen from the telescope.</summary>
/// <param name="Alt">Apparent altitude, degrees.</param>
/// <param name="Detail">Distance, direction and height, in words.</param>
/// <param name="Warning">Why it may align less well (too close, say), or null.</param>
public sealed record PhoneLandmark(string Id, string Name, double Lat, double Lon, double Alt, double Az, double DistanceKm, string Detail, string? Warning);

/// <summary>The landmarks for the observing location, and whether the telescope can be aligned on them.</summary>
/// <param name="CanAlign">True with the WiFi (AUX) connection, where this app keeps the alignment.</param>
/// <param name="Note">What stands in the way of aligning on a landmark (not connected, a hand controller, the location not set), or "".</param>
public sealed record PhoneLandmarks(bool CanAlign, string Note, double SiteLat, double SiteLon, IReadOnlyList<PhoneLandmark> Landmarks, string Attribution);

/// <summary>A landmark picked on the map.</summary>
/// <param name="GroundElevation">Height of the ground there above sea level, metres; null to look it up.</param>
public sealed record PhoneLandmarkRequest(string? Name, double Lat, double Lon, double HeightAboveGround, double? GroundElevation);

/// <summary>The app side of the phone page: everything the page can see and do.</summary>
public interface IPhoneBridge
{
    Task<PhoneState> GetStateAsync();
    Task<PhoneSky> GetSkyAsync();

    /// <summary>Starts moving an axis at the current speed (direction -1 or 1, replacing any motion on that axis), or stops it (0).</summary>
    Task MoveAsync(MountAxis axis, int direction);

    Task SetRateAsync(int rate);
    Task<PhoneResult> GotoAsync(string id);

    /// <summary>The phone picked this object: select it on the PC too.</summary>
    Task<PhoneResult> SelectAsync(string id);

    /// <summary>The object is centred in the eyepiece: sync the telescope on it.</summary>
    Task<PhoneResult> SyncAsync(string id);

    /// <summary>
    /// GoTo where the phone points (apparent altitude and azimuth, degrees), whether or not anything is
    /// there. <paramref name="track"/>: one of a stream of updates while GoTo here is held, to follow
    /// something moving; false sends the telescope there to stay.
    /// </summary>
    Task<PhoneResult> AimAsync(double altDeg, double azDeg, bool track) =>
        Task.FromResult(new PhoneResult(false, "This telescope can't GoTo where the phone points."));

    /// <summary>
    /// The skyline traced with the phone: one altitude per degree of azimuth from north, null where not
    /// traced. It replaces the saved skyline for the observing location.
    /// </summary>
    Task<PhoneResult> SetHorizonAsync(IReadOnlyList<double?> altitudes);

    Task AbortAsync();

    /// <summary>The Info button: more about an object (a catalogue id, "sat:25544" or "ac:a1b2c3") from the web.</summary>
    Task<OpenGoTo.Core.Info.ObjectInfo> GetObjectInfoAsync(string id) =>
        Task.FromResult(OpenGoTo.Core.Info.ObjectInfo.Nothing("This telescope can't look things up."));

    // --- the phone remote: the server's other tabs ---------------------------------------------

    /// <summary>Find object: matches for <paramref name="query"/> (planets and the Messier list when empty).</summary>
    Task<IReadOnlyList<PhoneObjectRow>> SearchAsync(string query);

    /// <summary>The Tonight list; <paramref name="refresh"/> rebuilds it, with <paramref name="filters"/> when given.</summary>
    Task<PhoneTonight> GetTonightAsync(bool refresh, PhoneTonightFilters? filters);

    /// <summary>The sky darkness test's chart, and the sky as the app takes it now.</summary>
    Task<PhoneDarkness?> GetDarknessAsync() => Task.FromResult<PhoneDarkness?>(null);

    /// <summary>Records a star count: the faintest chart that matched the sky, for the field at that altitude and azimuth.</summary>
    Task<PhoneResult> StarCountAsync(double faintestSeen, double altDeg, double azDeg) =>
        Task.FromResult(new PhoneResult(false, "This app can't take a star count."));

    /// <summary>Measures the sky's darkness from a picture of it taken with the phone's camera.</summary>
    Task<PhoneCameraSky> CameraSkyAsync(DarkSky.SkyCapture capture) =>
        Task.FromResult(new PhoneCameraSky(false, "This app can't measure the sky with a camera.", null, null, false, ""));

    /// <summary>Takes the last camera reading as the site's sky.</summary>
    Task<PhoneResult> UseCameraSkyAsync() => Task.FromResult(new PhoneResult(false, "This app can't measure the sky with a camera."));

    /// <summary>Goes back to the light-pollution atlas for the sky's darkness.</summary>
    Task<PhoneResult> UseAtlasSkyAsync() => Task.FromResult(new PhoneResult(false, "This app has no light-pollution atlas."));

    /// <summary>The forecast; <paramref name="refresh"/> downloads it again first.</summary>
    Task<PhoneWeather> GetWeatherAsync(bool refresh);

    /// <summary>The satellite passes that can be seen in the next 24 hours.</summary>
    Task<PhoneSatellites> GetSatellitesAsync();

    Task<PhoneAlignment> GetAlignmentAsync();
    Task<PhoneResult> ClearAlignmentAsync();

    /// <summary>Forgets the skyline for the observing location (the phone has asked).</summary>
    Task<PhoneResult> ClearHorizonAsync();

    // --- landmarks: aligning by day on things on the ground -------------------------------------

    Task<PhoneLandmarks> GetLandmarksAsync() =>
        Task.FromResult(new PhoneLandmarks(false, "This app can't align on landmarks.", 0, 0, [], ""));

    /// <summary>Saves a landmark picked on the map for the observing location (looking up the ground's height if not given).</summary>
    Task<PhoneResult> AddLandmarkAsync(PhoneLandmarkRequest request) =>
        Task.FromResult(new PhoneResult(false, "This app can't align on landmarks."));

    Task<PhoneResult> RemoveLandmarkAsync(string id) =>
        Task.FromResult(new PhoneResult(false, "This app can't align on landmarks."));

    /// <summary>The landmark is centred in the eyepiece: sync the telescope on it.</summary>
    Task<PhoneResult> AlignOnLandmarkAsync(string id) =>
        Task.FromResult(new PhoneResult(false, "This app can't align on landmarks."));

    /// <summary>Points the (aligned) telescope at the landmark and keeps it there, to check the alignment.</summary>
    Task<PhoneResult> GotoLandmarkAsync(string id) =>
        Task.FromResult(new PhoneResult(false, "This app can't align on landmarks."));

    Task<PhoneSettings> GetSettingsAsync();
    Task<PhoneResult> SaveSettingsAsync(PhoneSettingsUpdate update);

    Task<PhoneResult> SetTrackingAsync(bool on);
    Task<PhoneResult> ConnectAsync(PhoneConnectRequest request);
    Task<PhoneResult> DisconnectAsync();

    /// <summary>The newest log lines first.</summary>
    Task<IReadOnlyList<PhoneLogEntry>> GetLogAsync();

    /// <summary>Answers one of the <see cref="PhoneState.Prompts"/> (yes/no, or dismisses a message).</summary>
    Task<PhoneResult> AnswerPromptAsync(int id, bool yes) => Task.FromResult(new PhoneResult(false, "There is no question to answer."));
}

/// <summary>
/// Builds the star chart the phone draws: bright stars, the planets and the Moon, with the alignment
/// candidates marked, and the well-known deep-sky objects for finding them by pointing the phone.
/// </summary>
public static class PhoneSkyBuilder
{
    /// <summary>Stars down to this magnitude are drawn so the user can match the pattern to the real sky.</summary>
    public const double StarMagnitudeLimit = 4.5;

    /// <summary>Deep-sky objects down to this magnitude are on the chart, as well as every Messier object.</summary>
    public const double DeepSkyMagnitudeLimit = 9;

    /// <summary>Named deep-sky objects (the Horsehead, the Veil...) are on the chart down to this magnitude, or with none known.</summary>
    public const double NamedDeepSkyMagnitudeLimit = 11;

    public static PhoneSky Build(ObjectCatalog catalog, ObserverLocation site, DateTime utc, IReadOnlyList<HorizontalCoordinates> synced,
        HorizonProfile? horizon = null)
    {
        var candidates = AlignmentStars.Candidates(catalog, site, utc, horizon: horizon);
        var candidateSet = candidates.Select(c => c.Object).ToHashSet();
        var objects = new List<PhoneSkyObject>();
        foreach (var obj in catalog.Objects)
        {
            string? kind = obj switch
            {
                FixedObject { Kind: ObjectKind.Star or ObjectKind.DoubleStar, Magnitude: <= StarMagnitudeLimit } => "star",
                FixedObject f when IsWellKnownDeepSky(f) => "deepsky",
                SolarSystemObject { Body: SolarSystemBody.Moon } => "moon",
                SolarSystemObject { Body: not SolarSystemBody.Sun } => "planet",
                _ => null,
            };
            if (kind is null) continue;
            var hz = obj.GetHorizontal(utc, site);
            if (hz.AltDeg < -5) continue;
            objects.Add(new PhoneSkyObject(obj.Id, ShortName(obj), kind, obj.GetMagnitude(utc), Math.Round(hz.AltDeg, 2), Math.Round(hz.AzDeg, 2),
                obj.Constellation, candidateSet.Contains(obj), CelestialObject.KindLabel(obj.Kind)));
        }
        var suggested = AlignmentStars.Suggest(candidates, synced);
        var sun = new SolarSystemObject(SolarSystemBody.Sun).GetHorizontal(utc, site);
        return new PhoneSky(utc, objects, suggested?.Object.Id,
            horizon is { IsEmpty: false } ? horizon.Altitudes : null,
            sun.AltDeg > -1 ? new PhonePoint(Math.Round(sun.AltDeg, 2), Math.Round(sun.AzDeg, 2)) : null);
    }

    /// <summary>One object as the phone sees it, e.g. the one selected on the PC (which may not be on the chart).</summary>
    public static PhoneSkyObject Describe(CelestialObject obj, ObserverLocation site, DateTime utc, bool candidate = false)
    {
        var hz = obj.GetHorizontal(utc, site);
        string kind = obj.Kind switch
        {
            ObjectKind.Star or ObjectKind.DoubleStar => "star",
            ObjectKind.Planet => "planet",
            ObjectKind.Moon => "moon",
            ObjectKind.Sun => "sun",
            _ => "deepsky",
        };
        return new PhoneSkyObject(obj.Id, ShortName(obj), kind, obj.GetMagnitude(utc), Math.Round(hz.AltDeg, 2), Math.Round(hz.AzDeg, 2),
            obj.Constellation, candidate, CelestialObject.KindLabel(obj.Kind));
    }

    /// <summary>
    /// The deep-sky objects worth finding by pointing the phone: Messier, bright, or well-known by name.
    /// Fainter stars are left out, except for the odd one on the Messier list (M 40).
    /// </summary>
    private static bool IsWellKnownDeepSky(FixedObject obj) =>
        obj.IsMessier || obj.Kind is not (ObjectKind.Star or ObjectKind.DoubleStar or ObjectKind.Other)
            && (obj.Magnitude <= DeepSkyMagnitudeLimit
                || obj.Name != obj.Id && obj.Name.Length > 0 && (obj.Magnitude is null || obj.Magnitude <= NamedDeepSkyMagnitudeLimit));

    /// <summary>"Vega" rather than "Vega (HR 7001)"; unnamed stars keep their designation.</summary>
    private static string ShortName(CelestialObject obj) => obj.Name.Length > 0 ? obj.Name : obj.Id;
}
