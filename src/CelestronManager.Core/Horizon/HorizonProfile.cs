using CelestronManager.Core.Astronomy;

namespace CelestronManager.Core.Horizon;

/// <summary>
/// The local skyline: the lowest altitude you can see in each direction, past trees, roofs and hills.
/// Kept as one altitude per degree of azimuth (index 0 = north, 90 = east). Directions nobody has
/// traced are unknown and count as a flat horizon (altitude 0).
/// </summary>
public sealed class HorizonProfile
{
    public const int Bins = 360;
    public const double MinAltitudeDeg = -10;
    public const double MaxAltitudeDeg = 89;

    /// <summary>Gaps up to this wide (in degrees) between traced directions are filled in by interpolation.</summary>
    public const int MaxFilledGapDeg = 10;

    private readonly double?[] _alt;

    public static HorizonProfile Empty { get; } = new(new double?[Bins]);

    /// <summary>Altitude per degree of azimuth (<see cref="Bins"/> values, null where unknown), clamped to a sensible range.</summary>
    public HorizonProfile(IReadOnlyList<double?> altitudes)
    {
        if (altitudes.Count != Bins) throw new ArgumentException($"A horizon profile needs {Bins} values, one per degree of azimuth.", nameof(altitudes));
        _alt = new double?[Bins];
        for (int i = 0; i < Bins; i++)
        {
            if (altitudes[i] is { } a && double.IsFinite(a))
                _alt[i] = Math.Round(Math.Clamp(a, MinAltitudeDeg, MaxAltitudeDeg), 2);
        }
        FillGaps(_alt, MaxFilledGapDeg);
        KnownDegrees = _alt.Count(a => a is not null);
        MaxAltitude = _alt.Max() ?? 0;
    }

    /// <summary>
    /// Builds a profile from traced points, e.g. from sweeping the phone along the skyline. Points in
    /// the same degree of azimuth are averaged.
    /// </summary>
    public static HorizonProfile FromPoints(IEnumerable<HorizontalCoordinates> points)
    {
        var sum = new double[Bins];
        var count = new int[Bins];
        foreach (var p in points)
        {
            if (!double.IsFinite(p.AltDeg) || !double.IsFinite(p.AzDeg)) continue;
            int bin = BinOf(p.AzDeg);
            sum[bin] += p.AltDeg;
            count[bin]++;
        }
        return new HorizonProfile(Enumerable.Range(0, Bins).Select(i => count[i] > 0 ? sum[i] / count[i] : (double?)null).ToArray());
    }

    /// <summary>True when no direction has been traced.</summary>
    public bool IsEmpty => KnownDegrees == 0;

    /// <summary>How many degrees of azimuth are known (traced or filled in).</summary>
    public int KnownDegrees { get; }

    /// <summary>The highest point of the skyline (0 when nothing is known).</summary>
    public double MaxAltitude { get; }

    /// <summary>The altitude at a whole degree of azimuth; null where unknown.</summary>
    public double? this[int azDeg] => _alt[((azDeg % Bins) + Bins) % Bins];

    /// <summary>All values, one per degree of azimuth, null where unknown.</summary>
    public IReadOnlyList<double?> Altitudes => _alt;

    /// <summary>The skyline's altitude in this direction, interpolated between whole degrees; 0 where unknown.</summary>
    public double AltitudeAt(double azDeg)
    {
        if (IsEmpty || !double.IsFinite(azDeg)) return 0;
        double az = AstroMath.Normalize360(azDeg);
        int i = (int)Math.Floor(az) % Bins;
        int j = (i + 1) % Bins;
        double t = az - Math.Floor(az);
        return (_alt[i], _alt[j]) switch
        {
            ({ } a, { } b) => a + (b - a) * t,
            ({ } a, null) => t < 0.5 ? a : 0,
            (null, { } b) => t >= 0.5 ? b : 0,
            _ => 0,
        };
    }

    /// <summary>True when something in the skyline is in front of this direction.</summary>
    public bool Hides(HorizontalCoordinates hz) => hz.AltDeg < AltitudeAt(hz.AzDeg);

    /// <summary>
    /// The lowest altitude worth pointing at in this direction: the higher of a fixed limit and the
    /// skyline, so objects behind trees and roofs count as too low.
    /// </summary>
    public double LimitAt(double azDeg, double minAltitudeDeg) => Math.Max(minAltitudeDeg, AltitudeAt(azDeg));

    /// <summary>A copy with the traced directions of <paramref name="newer"/> replacing those directions here.</summary>
    public HorizonProfile MergedWith(HorizonProfile newer)
    {
        var merged = new double?[Bins];
        for (int i = 0; i < Bins; i++) merged[i] = newer._alt[i] ?? _alt[i];
        return new HorizonProfile(merged);
    }

    private static int BinOf(double azDeg) => (int)Math.Round(AstroMath.Normalize360(azDeg)) % Bins;

    /// <summary>Fills short runs of unknown directions by interpolating between the known ends (around north too).</summary>
    private static void FillGaps(double?[] alt, int maxGap)
    {
        int known = alt.Count(a => a is not null);
        if (known == 0 || known == Bins) return;
        int start = Array.FindIndex(alt, a => a is not null);
        int i = start;
        do
        {
            // Find the next known bin after i.
            int gap = 0, j = (i + 1) % Bins;
            while (alt[j] is null) { j = (j + 1) % Bins; gap++; }
            if (gap > 0 && gap <= maxGap)
            {
                double a = alt[i]!.Value, b = alt[j]!.Value;
                for (int k = 1; k <= gap; k++) alt[(i + k) % Bins] = Math.Round(a + (b - a) * k / (gap + 1), 2);
            }
            i = j;
        } while (i != start);
    }
}
