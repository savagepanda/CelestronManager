using OpenGoTo.Core.Astronomy;
using OpenGoTo.Core.Catalog;

namespace OpenGoTo.Core.Session;

/// <summary>One object in a list, with its position at the time the list was built.</summary>
public sealed class ObjectRow
{
    public ObjectRow(VisibleObject v)
    {
        Object = v.Object;
        AltDeg = v.Horizontal.AltDeg;
        AzDeg = v.Horizontal.AzDeg;
        Magnitude = v.Magnitude;
        AltText = $"{v.Horizontal.AltDeg:0}°";
        AzText = $"{v.Horizontal.AzDeg:0}° {HorizontalCoordinates.CompassPoint(v.Horizontal.AzDeg)}";
        Trend = v.Horizontal.AltDeg < 0 ? "Below horizon" : v.BehindSkyline ? "Behind skyline" : v.Rising ? "Rising" : "Setting";
        TransitText = v.TransitUtc.ToLocalTime().ToString("HH:mm");
        Remaining = v.HoursUntilBelowLimit switch
        {
            null => "All night",
            <= 0 => "-",
            { } h => $"{(int)h}h {(int)(h * 60 % 60):00}m",
        };
        RemainingHours = v.HoursUntilBelowLimit ?? 99;
        Rating = v.Rating;
    }

    public CelestialObject Object { get; }
    public string Name => Object.Name;
    public string Id => Object.Id;
    public string DisplayName => Object.DisplayName;
    public string Type => CelestialObject.KindLabel(Object.Kind);
    public string Constellation => Object.Constellation;
    public double? Magnitude { get; }
    public string MagText => Magnitude is { } m ? m.ToString("0.0") : "";
    public double AltDeg { get; }
    public double AzDeg { get; }
    public string AltText { get; }
    public string AzText { get; }
    public string Trend { get; }
    public string TransitText { get; }
    public string Remaining { get; }
    public double RemainingHours { get; }

    /// <summary>How well it will show under the sky there is (light pollution, Moon, twilight); null if not rated.</summary>
    public DarkSky.VisibilityRating? Rating { get; }

    /// <summary>"Easy", "Good", "Challenging" or "Unlikely"; empty when not rated.</summary>
    public string Visibility => Rating?.Label ?? "";

    /// <summary>For sorting by visibility: easiest first, unrated last.</summary>
    public int VisibilityRank => Rating is { } r ? (int)r.Level : 9;

    // Rows are equal when they show the same object, so every list highlights the selected object
    // however it was picked (another list, the sky view, the phone).
    public override bool Equals(object? obj) => obj is ObjectRow other && ReferenceEquals(Object, other.Object);
    public override int GetHashCode() => Object.GetHashCode();
}

public sealed record LogEntry(DateTime Time, string Message, bool IsError)
{
    public string TimeText => Time.ToString("HH:mm:ss");
}
