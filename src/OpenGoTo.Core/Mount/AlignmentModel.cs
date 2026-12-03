using OpenGoTo.Core.Astronomy;
using static OpenGoTo.Core.Astronomy.AstroMath;

namespace OpenGoTo.Core.Mount;

/// <summary>
/// Pointing model for driving the motors directly (AUX / WiFi mode), built from sync points.
/// <para>
/// The motor axes define a "mount frame": azimuth = sign * azimuth-motor angle,
/// altitude = altitude-motor angle + index offset. A rotation maps the mount frame onto the real
/// horizon frame, which absorbs the unknown azimuth zero point and any tilt of the tripod.
/// </para>
/// <list type="bullet">
/// <item>1 point: azimuth and altitude zero points only (assumes a level mount).</item>
/// <item>2 points: adds the tilt of the mount (exact fit).</item>
/// <item>3+ points: least-squares fit, also detects the azimuth motor direction; RMS shows the fit quality.</item>
/// </list>
/// <para>
/// On top of the fit, a manual correction (<see cref="AltCorrectionArcmin"/>, <see cref="AzCorrectionArcmin"/>)
/// fine-tunes the pointing: it shifts the altitude zero point and turns the azimuth about the true
/// vertical. A positive altitude correction points the telescope higher; a positive azimuth
/// correction turns it clockwise (north to east). A new alignment point resets the correction,
/// since the points are measured directly.
/// </para>
/// </summary>
public sealed class AlignmentModel
{
    /// <param name="IsLandmark">Something on the ground (its direction from a map) rather than a star.</param>
    public sealed record Point(double MotorAzDeg, double MotorAltDeg, double SkyAzDeg, double SkyAltDeg, string Label, bool IsLandmark = false);

    private const int MaxPoints = 12;
    private readonly List<Point> _points = [];
    private double[,] _rotation = Identity();

    public IReadOnlyList<Point> Points => _points;
    public bool IsAligned => _points.Count > 0;
    public double AzimuthSign { get; private set; } = 1;
    public double AltitudeIndexDeg { get; private set; }
    /// <summary>Tilt of the mount's azimuth axis from vertical.</summary>
    public double TiltDeg => AcosD(_rotation[2, 2]);
    public double RmsArcmin { get; private set; }

    /// <summary>Sky azimuth the azimuth motor's zero position points to (on a level mount).</summary>
    public double AzimuthZeroDeg => Normalize360(Atan2D(_rotation[1, 0], _rotation[0, 0]));

    /// <summary>Compass direction the mount's azimuth axis leans towards (meaningful once <see cref="TiltDeg"/> is not zero).</summary>
    public double TiltTowardsDeg => Normalize360(Atan2D(_rotation[1, 2], _rotation[0, 2]));

    /// <summary>Manual altitude correction in arcminutes; positive points the telescope higher.</summary>
    public double AltCorrectionArcmin { get; set; }

    /// <summary>Manual azimuth correction in arcminutes; positive turns the telescope clockwise (north to east).</summary>
    public double AzCorrectionArcmin { get; set; }

    public bool HasCorrection => AltCorrectionArcmin != 0 || AzCorrectionArcmin != 0;

    public string Describe()
    {
        // Stars, landmarks, or some of each.
        string kind = _points.All(p => p.IsLandmark) ? "landmark" : _points.Any(p => p.IsLandmark) ? "point" : "star";
        string text = (_points.Count, kind) switch
        {
            (0, _) => "Not aligned - centre a bright star and press Align on selected",
            (1, "star") => "Aligned on 1 star (assumes a level mount) - align on a 2nd star far from the first to improve",
            (1, _) => "Aligned on 1 landmark (assumes a level mount) - a 2nd landmark or a star far from the first improves it",
            (2, "star") => $"2-star model, mount tilt {TiltDeg:0.0}° - a 3rd star adds a fit check",
            (2, _) => $"2-{kind} model, mount tilt {TiltDeg:0.0}° - a 3rd landmark or star adds a fit check",
            _ => $"{_points.Count}-{kind} model, tilt {TiltDeg:0.0}°, RMS {RmsArcmin:0.0}'",
        };
        return HasCorrection && _points.Count > 0
            ? $"{text}; fine-tuned by alt {AltCorrectionArcmin:+0.#;-0.#;0}', az {AzCorrectionArcmin:+0.#;-0.#;0}'"
            : text;
    }

    public void Clear()
    {
        _points.Clear();
        AltCorrectionArcmin = AzCorrectionArcmin = 0;
        Solve();
    }

    public void AddPoint(Point p)
    {
        // A re-sync on (nearly) the same spot replaces the old point instead of piling up.
        _points.RemoveAll(q => AngularSeparation(q.SkyAzDeg, q.SkyAltDeg, p.SkyAzDeg, p.SkyAltDeg) < 3.0);
        _points.Add(p);
        if (_points.Count > MaxPoints) _points.RemoveAt(0);
        AltCorrectionArcmin = AzCorrectionArcmin = 0;
        Solve();
    }

    /// <summary>Tripod tilt beyond which an alignment is taken to include a wrong star.</summary>
    public const double MaxPlausibleTiltDeg = 10;

    /// <summary>RMS error beyond which an alignment is taken to include a wrong star.</summary>
    public const double MaxPlausibleRmsArcmin = 60;

    /// <summary>
    /// Why the model is not believable (an object aligned on was probably not the one centred), or null.
    /// A wrong star bends the model: the fit needs a tripod tilted further than any real one, or misses
    /// the points by degrees. GoTo with such a model can send the tube below the horizon.
    /// </summary>
    public string? Implausibility()
    {
        if (_points.Count < 2) return null;
        if (TiltDeg > MaxPlausibleTiltDeg)
            return $"it would mean the tripod is tilted {TiltDeg:0}°";
        if (RmsArcmin > MaxPlausibleRmsArcmin)
            return $"the aligned objects would then be missed by {RmsArcmin / 60:0.#}° on average";
        return null;
    }

    /// <summary>The points and the manual correction, to put back with <see cref="Restore"/>.</summary>
    public (IReadOnlyList<Point> Points, double AltCorrectionArcmin, double AzCorrectionArcmin) Snapshot() =>
        ([.. _points], AltCorrectionArcmin, AzCorrectionArcmin);

    public void Restore((IReadOnlyList<Point> Points, double AltCorrectionArcmin, double AzCorrectionArcmin) snapshot)
    {
        _points.Clear();
        _points.AddRange(snapshot.Points);
        Solve();
        AltCorrectionArcmin = snapshot.AltCorrectionArcmin;
        AzCorrectionArcmin = snapshot.AzCorrectionArcmin;
    }

    /// <summary>Names the most recent point (the object aligned on).</summary>
    public void LabelLastPoint(string label)
    {
        if (_points.Count > 0) _points[^1] = _points[^1] with { Label = label };
    }

    /// <summary>How far the fitted model (without the manual correction) misses a point, in arcminutes.</summary>
    public double ErrorArcmin(Point p)
    {
        var fitted = MotorToSky(p.MotorAzDeg, p.MotorAltDeg, withCorrection: false);
        return AngularSeparation(fitted.AzDeg, fitted.AltDeg, p.SkyAzDeg, p.SkyAltDeg) * 60;
    }

    public HorizontalCoordinates MotorToSky(double motorAzDeg, double motorAltDeg) => MotorToSky(motorAzDeg, motorAltDeg, withCorrection: true);

    private HorizontalCoordinates MotorToSky(double motorAzDeg, double motorAltDeg, bool withCorrection)
    {
        double altCorr = withCorrection ? AltCorrectionArcmin / 60 : 0, azCorr = withCorrection ? AzCorrectionArcmin / 60 : 0;
        var u = ToVector(AzimuthSign * motorAzDeg, motorAltDeg + AltitudeIndexDeg - altCorr);
        var v = Multiply(RotationZ(-azCorr), Multiply(_rotation, u, transpose: false), transpose: false);
        var (az, alt) = ToAngles(v);
        return new HorizontalCoordinates(alt, az);
    }

    public (double MotorAzDeg, double MotorAltDeg) SkyToMotor(HorizontalCoordinates sky)
    {
        var v = Multiply(RotationZ(AzCorrectionArcmin / 60), ToVector(sky.AzDeg, sky.AltDeg), transpose: false);
        var u = Multiply(_rotation, v, transpose: true);
        var (az, alt) = ToAngles(u);
        return (Normalize360(AzimuthSign * az), alt - AltitudeIndexDeg + AltCorrectionArcmin / 60);
    }

    // --- fitting ------------------------------------------------------------------------

    private void Solve()
    {
        RmsArcmin = 0;
        switch (_points.Count)
        {
            case 0:
                AzimuthSign = 1;
                AltitudeIndexDeg = 0;
                _rotation = Identity();
                return;
            case 1:
                var p = _points[0];
                AzimuthSign = 1;
                AltitudeIndexDeg = p.SkyAltDeg - p.MotorAltDeg;
                _rotation = RotationZ(p.SkyAzDeg - p.MotorAzDeg);
                return;
        }

        // The azimuth direction can only be told apart from a mirror image with 3+ points.
        double[] signs = _points.Count >= 3 ? [1, -1] : [1];
        (double rms, double sign, double index, double[,] rot) best = (double.MaxValue, 1, 0, Identity());
        foreach (double sign in signs)
        {
            var fit = FitForSign(sign);
            if (fit.rms < best.rms) best = (fit.rms, sign, fit.index, fit.rot);
        }
        AzimuthSign = best.sign;
        AltitudeIndexDeg = best.index;
        _rotation = best.rot;
        RmsArcmin = best.rms * 60;
    }

    private (double rms, double index, double[,] rot) FitForSign(double sign)
    {
        // Search the altitude index around the level-mount estimate, then refine (golden section).
        double guess = _points[0].SkyAltDeg - _points[0].MotorAltDeg;
        double bestIdx = guess, bestRms = double.MaxValue;
        for (double idx = guess - 30; idx <= guess + 30; idx += 0.5)
        {
            double r = Residual(sign, idx, out _);
            if (r < bestRms) { bestRms = r; bestIdx = idx; }
        }
        double a = bestIdx - 0.5, b = bestIdx + 0.5;
        double g = (Math.Sqrt(5) - 1) / 2;
        double c = b - g * (b - a), d = a + g * (b - a);
        double fc = Residual(sign, c, out _), fd = Residual(sign, d, out _);
        for (int i = 0; i < 60 && b - a > 1e-7; i++)
        {
            if (fc < fd) { b = d; d = c; fd = fc; c = b - g * (b - a); fc = Residual(sign, c, out _); }
            else { a = c; c = d; fc = fd; d = a + g * (b - a); fd = Residual(sign, d, out _); }
        }
        double index = (a + b) / 2;
        double rms = Residual(sign, index, out var rot);
        return (rms, index, rot);
    }

    /// <summary>RMS angular error (degrees) of the best rotation for a given sign and altitude index.</summary>
    private double Residual(double sign, double index, out double[,] rotation)
    {
        var from = _points.Select(p => ToVector(sign * p.MotorAzDeg, p.MotorAltDeg + index)).ToArray();
        var to = _points.Select(p => ToVector(p.SkyAzDeg, p.SkyAltDeg)).ToArray();
        rotation = BestRotation(from, to);
        double sum = 0;
        for (int i = 0; i < from.Length; i++)
        {
            var m = Multiply(rotation, from[i], transpose: false);
            double dot = Math.Clamp(m[0] * to[i][0] + m[1] * to[i][1] + m[2] * to[i][2], -1, 1);
            double err = Math.Acos(dot) * RadToDeg;
            sum += err * err;
        }
        return Math.Sqrt(sum / from.Length);
    }

    /// <summary>Horn's quaternion method: rotation R minimising sum |R*from - to|^2.</summary>
    private static double[,] BestRotation(double[][] from, double[][] to)
    {
        var s = new double[3, 3];
        for (int k = 0; k < from.Length; k++)
            for (int i = 0; i < 3; i++)
                for (int j = 0; j < 3; j++)
                    s[i, j] += from[k][i] * to[k][j];

        double sxx = s[0, 0], sxy = s[0, 1], sxz = s[0, 2];
        double syx = s[1, 0], syy = s[1, 1], syz = s[1, 2];
        double szx = s[2, 0], szy = s[2, 1], szz = s[2, 2];
        var n = new double[4, 4]
        {
            { sxx + syy + szz, syz - szy, szx - sxz, sxy - syx },
            { syz - szy, sxx - syy - szz, sxy + syx, szx + sxz },
            { szx - sxz, sxy + syx, -sxx + syy - szz, syz + szy },
            { sxy - syx, szx + sxz, syz + szy, -sxx - syy + szz },
        };
        var q = LargestEigenvector(n);
        double w = q[0], x = q[1], y = q[2], z = q[3];
        return new double[3, 3]
        {
            { w * w + x * x - y * y - z * z, 2 * (x * y - w * z), 2 * (x * z + w * y) },
            { 2 * (x * y + w * z), w * w - x * x + y * y - z * z, 2 * (y * z - w * x) },
            { 2 * (x * z - w * y), 2 * (y * z + w * x), w * w - x * x - y * y + z * z },
        };
    }

    /// <summary>Cyclic Jacobi eigen-decomposition of a symmetric 4x4 matrix.</summary>
    private static double[] LargestEigenvector(double[,] input)
    {
        const int size = 4;
        var a = (double[,])input.Clone();
        var v = new double[size, size];
        for (int i = 0; i < size; i++) v[i, i] = 1;

        for (int sweep = 0; sweep < 100; sweep++)
        {
            double off = 0;
            for (int p = 0; p < size; p++)
                for (int q = p + 1; q < size; q++)
                    off += a[p, q] * a[p, q];
            if (off < 1e-22) break;

            for (int p = 0; p < size; p++)
            {
                for (int q = p + 1; q < size; q++)
                {
                    if (Math.Abs(a[p, q]) < 1e-300) continue;
                    double theta = (a[q, q] - a[p, p]) / (2 * a[p, q]);
                    double t = Math.Sign(theta) / (Math.Abs(theta) + Math.Sqrt(theta * theta + 1));
                    if (theta == 0) t = 1;
                    double c = 1 / Math.Sqrt(t * t + 1), s = t * c;
                    for (int k = 0; k < size; k++)
                    {
                        double akp = a[k, p], akq = a[k, q];
                        a[k, p] = c * akp - s * akq;
                        a[k, q] = s * akp + c * akq;
                    }
                    for (int k = 0; k < size; k++)
                    {
                        double apk = a[p, k], aqk = a[q, k];
                        a[p, k] = c * apk - s * aqk;
                        a[q, k] = s * apk + c * aqk;
                    }
                    for (int k = 0; k < size; k++)
                    {
                        double vkp = v[k, p], vkq = v[k, q];
                        v[k, p] = c * vkp - s * vkq;
                        v[k, q] = s * vkp + c * vkq;
                    }
                }
            }
        }

        int best = 0;
        for (int i = 1; i < size; i++)
            if (a[i, i] > a[best, best]) best = i;
        return [v[0, best], v[1, best], v[2, best], v[3, best]];
    }

    // --- vector helpers (x = north, y = east, z = up) -----------------------------------

    private static double[] ToVector(double azDeg, double altDeg) =>
        [CosD(altDeg) * CosD(azDeg), CosD(altDeg) * SinD(azDeg), SinD(altDeg)];

    private static (double az, double alt) ToAngles(double[] v) =>
        (Normalize360(Atan2D(v[1], v[0])), AsinD(v[2] / Math.Sqrt(v[0] * v[0] + v[1] * v[1] + v[2] * v[2])));

    private static double[] Multiply(double[,] m, double[] v, bool transpose)
    {
        var r = new double[3];
        for (int i = 0; i < 3; i++)
            for (int j = 0; j < 3; j++)
                r[i] += (transpose ? m[j, i] : m[i, j]) * v[j];
        return r;
    }

    private static double[,] Identity() => new double[3, 3] { { 1, 0, 0 }, { 0, 1, 0 }, { 0, 0, 1 } };

    private static double[,] RotationZ(double deg)
    {
        double c = CosD(deg), s = SinD(deg);
        return new double[3, 3] { { c, -s, 0 }, { s, c, 0 }, { 0, 0, 1 } };
    }
}
