using OpenGoTo.Core.Astronomy;
using OpenGoTo.Core.DarkSky;

namespace OpenGoTo.Tests;

public class CameraSkyMeterTests
{
    private static readonly ObserverLocation Site = new(40.0, -75.0);
    private static readonly DateTime NewMoonNight = new(2025, 1, 29, 5, 0, 0, DateTimeKind.Utc);

    /// <summary>
    /// A phone's picture of the real sky: the catalogue's stars blurred to <paramref name="fwhm"/> pixels on a sky of
    /// <paramref name="sqm"/>, each frame noisy and stored as 8-bit sRGB video, then averaged as the phone page does.
    /// <paramref name="zeroPoint"/> stands for the camera's exposure and sensitivity: the magnitude that gives one unit.
    /// </summary>
    private static SkyCapture Render(double altDeg, double azDeg, double rollDeg, double fovDeg, double sqm, double zeroPoint,
        double noise = 0.004, int frames = 10, double fwhm = 3.0, int width = 1280, int height = 720, int seed = 1)
    {
        var look = SkyVectors.FromHorizontal(new HorizontalCoordinates(altDeg, azDeg));
        var zenith = new Vec3(0, 0, 1);
        var up0 = (zenith - look * look.Dot(zenith)).Normalized();
        var right0 = look.Cross(up0).Normalized();
        double roll = rollDeg * Math.PI / 180;
        var up = (up0 * Math.Cos(roll) + right0 * Math.Sin(roll)).Normalized();
        var right = look.Cross(up).Normalized();
        double f = width / 2.0 / Math.Tan(fovDeg / 2 * Math.PI / 180), cx = (width - 1) / 2.0, cy = (height - 1) / 2.0;

        var signal = new double[width * height];
        double pixelArcsec2 = Math.Pow(1 / f * 180 / Math.PI * 3600, 2);
        Array.Fill(signal, Math.Pow(10, -0.4 * (sqm - zeroPoint)) * pixelArcsec2);
        var toHz = SkyVectors.EquatorialToHorizontal(Site, NewMoonNight);
        double sigma = fwhm / 2.3548;
        foreach (var s in StarField.All)
        {
            var v = toHz.Transform(SkyVectors.FromEquatorial(Transforms.PrecessFromJ2000(s.J2000, NewMoonNight)));
            double d = v.Dot(look);
            if (d < 0.3 || v.Z < 0.02) continue;
            double x = cx + f * v.Dot(right) / d, y = cy - f * v.Dot(up) / d;
            if (x < -10 || y < -10 || x > width + 10 || y > height + 10) continue;
            double alt = SkyVectors.ToHorizontal(v).AltDeg;
            double flux = Math.Pow(10, -0.4 * (s.Magnitude + SkyBrightness.ExtinctionPerAirmass * SkyBrightness.Airmass(alt) - zeroPoint));
            int reach = (int)Math.Ceiling(4 * sigma);
            var weights = new List<(int I, double W)>();
            double total = 0;
            for (int py = (int)y - reach; py <= (int)y + reach; py++)
                for (int px = (int)x - reach; px <= (int)x + reach; px++)
                {
                    double w = Math.Exp(-((px - x) * (px - x) + (py - y) * (py - y)) / (2 * sigma * sigma));
                    total += w;
                    if (px >= 0 && py >= 0 && px < width && py < height) weights.Add((py * width + px, w));
                }
            foreach (var (i, w) in weights) signal[i] += flux * w / total;
        }

        var rng = new Random(seed);
        var sum = new double[signal.Length];
        var saturated = new byte[signal.Length];
        for (int frame = 0; frame < frames; frame++)
            for (int i = 0; i < signal.Length; i++)
            {
                double gauss = Math.Sqrt(-2 * Math.Log(1 - rng.NextDouble())) * Math.Cos(2 * Math.PI * rng.NextDouble());
                double lin = Math.Clamp(signal[i] + noise * gauss, 0, 1);
                int dn = (int)Math.Round(Srgb.Encode(lin) * 255);
                if (dn >= 250) saturated[i]++;
                sum[i] += Srgb.Decode(dn / 255.0);
            }
        var mean = sum.Select(v => (float)(v / frames)).ToArray();
        return new SkyCapture(new SkyCaptureInfo
        {
            Width = width, Height = height, Frames = frames, FovDeg = 64, Utc = NewMoonNight,
            LookAltDeg = altDeg, LookAzDeg = azDeg, RollDeg = rollDeg,
        }, mean, saturated);
    }

    [Fact]
    public void Measures_TheSkyAgainstItsStars_EvenWithTheCompassOff()
    {
        var capture = Render(65, 200, 12, 66, sqm: 19.5, zeroPoint: 3.65);
        // The phone's sensors are off by 15° in azimuth, 4° in height, and think the picture is 60° wide.
        capture = capture.With(capture.Info with { LookAzDeg = 215, LookAltDeg = 61, FovDeg = 60 });

        var r = CameraSkyMeter.Measure(capture, Site);

        Assert.True(r.Ok, r.Problem);
        Assert.InRange(r.SqmThere!.Value, 19.35, 19.65);
        Assert.Equal(r.SqmThere.Value, r.SiteSqm!.Value, 0.05); // no Moon, fully dark
        Assert.False(r.AtLeast);
        Assert.InRange(r.FovDeg!.Value, 65, 67);
        Assert.True(AstroMath.AngularSeparation(200, 65, r.CentreAzDeg!.Value, r.CentreAltDeg!.Value) < 0.5);
        Assert.True(r.Measured >= 5, $"only {r.Measured} stars measured");
        Assert.True(r.Scatter < 0.15, $"the stars disagree by {r.Scatter}");
    }

    [Fact]
    public void Measures_WithoutTheMotionSensors()
    {
        var capture = Render(80, 30, -40, 70, sqm: 18.5, zeroPoint: 3.0, seed: 2);
        capture = capture.With(capture.Info with { LookAltDeg = null, LookAzDeg = null, RollDeg = null });

        var r = CameraSkyMeter.Measure(capture, Site);

        Assert.True(r.Ok, r.Problem);
        Assert.InRange(r.SqmThere!.Value, 18.35, 18.65);
    }

    [Fact]
    public void ADarkSkyLostInTheBlackLevel_IsOnlyALowerBound()
    {
        // A sky below 1.5 on the video's 0-255 scale: the camera can't tell how much darker it is.
        var capture = Render(70, 120, 0, 66, sqm: 21.5, zeroPoint: 1.0, noise: 0.0003, seed: 3);

        var r = CameraSkyMeter.Measure(capture, Site);

        Assert.True(r.Ok, r.Problem);
        Assert.True(r.AtLeast);
        Assert.InRange(r.SqmThere!.Value, 20.0, 21.6);
    }

    [Fact]
    public void AnOvercastSky_SaysWhy()
    {
        var capture = Render(70, 120, 0, 66, sqm: 17.0, zeroPoint: -6, seed: 4); // stars far below the noise

        var r = CameraSkyMeter.Measure(capture, Site);

        Assert.False(r.Ok);
        Assert.Contains("star", r.Problem);
    }

    [Fact]
    public void Capture_RoundTripsThroughThePhoneFormat()
    {
        var info = new SkyCaptureInfo { Width = 64, Height = 64, Frames = 3, LookAltDeg = 50, FovDeg = 70, Utc = NewMoonNight };
        var mean = Enumerable.Range(0, 64 * 64).Select(i => i / 8192f).ToArray();
        var sat = Enumerable.Range(0, 64 * 64).Select(i => (byte)(i % 4)).ToArray();
        var back = SkyCapture.Parse(new SkyCapture(info, mean, sat).ToBytes());

        Assert.Equal(info, back.Info);
        Assert.Equal(mean, back.Mean);
        Assert.Equal(sat, back.Saturated);
        Assert.Throws<InvalidDataException>(() => SkyCapture.Parse(new byte[] { 5, 0, 0, 0, 1 }));
    }
}
