using CelestronManager.Core.Astronomy;
using CelestronManager.Core.Catalog;
using CelestronManager.Core.Mount;

namespace CelestronManager.Core.Phone;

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
    int SelectionSeq);

public sealed record PhonePoint(double Alt, double Az);

/// <param name="Kind">"star", "planet", "moon", "sun" or "deepsky".</param>
/// <param name="Candidate">True for the stars and planets offered for alignment.</param>
public sealed record PhoneSkyObject(string Id, string Name, string Kind, double? Mag, double Alt, double Az, string Constellation, bool Candidate);

public sealed record PhoneSky(DateTime Utc, IReadOnlyList<PhoneSkyObject> Objects, string? SuggestedId);

public sealed record PhoneResult(bool Ok, string Message);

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

    Task AbortAsync();
}

/// <summary>Builds the star chart the phone draws: bright stars, the planets and the Moon, with the alignment candidates marked.</summary>
public static class PhoneSkyBuilder
{
    /// <summary>Stars down to this magnitude are drawn so the user can match the pattern to the real sky.</summary>
    public const double StarMagnitudeLimit = 4.5;

    public static PhoneSky Build(ObjectCatalog catalog, ObserverLocation site, DateTime utc, IReadOnlyList<HorizontalCoordinates> synced)
    {
        var candidates = AlignmentStars.Candidates(catalog, site, utc);
        var candidateSet = candidates.Select(c => c.Object).ToHashSet();
        var objects = new List<PhoneSkyObject>();
        foreach (var obj in catalog.Objects)
        {
            string? kind = obj switch
            {
                FixedObject { Kind: ObjectKind.Star or ObjectKind.DoubleStar, Magnitude: <= StarMagnitudeLimit } => "star",
                SolarSystemObject { Body: SolarSystemBody.Moon } => "moon",
                SolarSystemObject { Body: not SolarSystemBody.Sun } => "planet",
                _ => null,
            };
            if (kind is null) continue;
            var hz = obj.GetHorizontal(utc, site);
            if (hz.AltDeg < -5) continue;
            objects.Add(new PhoneSkyObject(obj.Id, ShortName(obj), kind, obj.GetMagnitude(utc), Math.Round(hz.AltDeg, 2), Math.Round(hz.AzDeg, 2),
                obj.Constellation, candidateSet.Contains(obj)));
        }
        var suggested = AlignmentStars.Suggest(candidates, synced);
        return new PhoneSky(utc, objects, suggested?.Object.Id);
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
            obj.Constellation, candidate);
    }

    /// <summary>"Vega" rather than "Vega (HR 7001)"; unnamed stars keep their designation.</summary>
    private static string ShortName(CelestialObject obj) => obj.Name.Length > 0 ? obj.Name : obj.Id;
}
