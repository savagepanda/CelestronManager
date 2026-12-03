using CelestronManager.Core.Astronomy;

namespace CelestronManager.Core.Tracking;

/// <summary>
/// Where the phone points: a spot the user aimed the phone at, star or not (a boat, a car, a hilltop).
/// While they hold GoTo here the phone keeps sending where it points, and the target moves on at the
/// speed it was seen moving, so the telescope follows it smoothly between updates. When the updates
/// stop it coasts on for a moment, then holds still.
/// </summary>
public sealed class PointedTarget : IMovingTarget
{
    public const string TargetId = "point";

    /// <summary>The updates the speed is worked out from: the last second and a half.</summary>
    private static readonly TimeSpan Window = TimeSpan.FromSeconds(1.5);
    /// <summary>How long it keeps moving after the last update (the follower aims a second ahead).</summary>
    public const double CoastSeconds = 1.5;

    private readonly Lock _gate = new();
    private readonly List<(DateTime Utc, double Alt, double Az)> _samples = []; // azimuth unwrapped, so it never jumps by 360°
    private double _alt, _az, _altRate, _azRate;
    private DateTime _utc;

    public string Id => TargetId;
    public string Name => "where the phone points";
    public bool IsLive => true;

    /// <summary>The speed it is moving at (°/s on each axis), as worked out from the updates.</summary>
    public (double AltDegPerSec, double AzDegPerSec) Rate { get { lock (_gate) return (_altRate, _azRate); } }

    /// <summary>
    /// The phone points here now (true altitude). <paramref name="moving"/>: one of a stream of updates
    /// while GoTo here is held; otherwise the target stays put here.
    /// </summary>
    public void Update(HorizontalCoordinates hz, bool moving, DateTime utc)
    {
        lock (_gate)
        {
            if (!moving)
            {
                _samples.Clear();
                (_alt, _az, _utc, _altRate, _azRate) = (hz.AltDeg, AstroMath.Normalize360(hz.AzDeg), utc, 0, 0);
                return;
            }
            double az = _samples.Count > 0 ? _samples[^1].Az + AstroMath.Normalize180(hz.AzDeg - _samples[^1].Az) : hz.AzDeg;
            _samples.RemoveAll(s => s.Utc >= utc || utc - s.Utc > Window);
            _samples.Add((utc, hz.AltDeg, az));
            (_alt, _az, _altRate, _azRate) = Fit();
            _az = AstroMath.Normalize360(_az);
            _utc = utc;
        }
    }

    /// <summary>
    /// A straight line through the recent updates: where it is now (steadier than the last update alone,
    /// as the phone shakes in the hand) and how fast it moves.
    /// </summary>
    private (double Alt, double Az, double AltRate, double AzRate) Fit()
    {
        var last = _samples[^1];
        if (_samples.Count < 3 || (last.Utc - _samples[0].Utc).TotalSeconds < 0.4) return (last.Alt, last.Az, 0, 0);
        double n = _samples.Count, mt = 0, malt = 0, maz = 0;
        foreach (var s in _samples)
        {
            mt += (s.Utc - last.Utc).TotalSeconds;
            malt += s.Alt;
            maz += s.Az;
        }
        mt /= n; malt /= n; maz /= n;
        double stt = 0, salt = 0, saz = 0;
        foreach (var s in _samples)
        {
            double dt = (s.Utc - last.Utc).TotalSeconds - mt;
            stt += dt * dt;
            salt += dt * (s.Alt - malt);
            saz += dt * (s.Az - maz);
        }
        double altRate = salt / stt, azRate = saz / stt;
        return (malt - altRate * mt, maz - azRate * mt, altRate, azRate);
    }

    public LookAngles? LookAt(DateTime utc)
    {
        lock (_gate)
        {
            double t = Math.Clamp((utc - _utc).TotalSeconds, 0, CoastSeconds);
            double alt = Math.Clamp(_alt + _altRate * t, -90, 90);
            return new LookAngles(alt, AstroMath.Normalize360(_az + _azRate * t), double.NaN);
        }
    }
}
