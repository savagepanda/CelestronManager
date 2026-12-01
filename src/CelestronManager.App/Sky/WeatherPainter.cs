using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Media3D;
using CelestronManager.Core.Weather;

namespace CelestronManager.App.Sky;

/// <summary>
/// Draws the forecast weather into the sky view: three cloud decks (low, mid, high) whose cover
/// follows the forecast, drifting with the wind; rain, snow and fog over the scene.
/// The clouds are an illustration of how much of the sky is covered, not a map of real clouds.
/// </summary>
internal static class WeatherPainter
{
    /// <summary>A puff of cloud on a flat deck. Positions are in units of the deck's height (east, north).</summary>
    private readonly record struct Puff(double East, double North, double Radius, double Threshold, int Shade, double Angle, double Stretch);

    private sealed record Deck(double HeightKm, double WindFactor, double Opacity, double Thickness, Puff[] Puffs);

    /// <summary>The cloud pattern repeats every Tile x Tile deck heights, centred on the observer (out to ~2° altitude).</summary>
    private const double Tile = 64;

    private static readonly Deck High = new(9, 3.0, 0.42, 0.0, BuildPuffs(seed: 31, clusters: 42, perCluster: (3, 6), spread: 3.5, radius: (1.4, 3.0), stretch: (2.5, 4.5), streaky: true));
    private static readonly Deck Mid = new(4, 2.2, 0.72, 0.25, BuildPuffs(seed: 17, clusters: 62, perCluster: (3, 7), spread: 2.0, radius: (0.9, 1.9), stretch: (1.0, 1.4), streaky: false));
    private static readonly Deck Low = new(1.5, 1.6, 0.9, 0.5, BuildPuffs(seed: 5, clusters: 60, perCluster: (4, 8), spread: 2.4, radius: (1.1, 2.5), stretch: (1.0, 1.3), streaky: false));

    private static Puff[] BuildPuffs(int seed, int clusters, (int Min, int Max) perCluster, double spread,
        (double Min, double Max) radius, (double Min, double Max) stretch, bool streaky)
    {
        var rnd = new Random(seed);
        var puffs = new List<Puff>();
        for (int c = 0; c < clusters; c++)
        {
            // A whole cluster appears together as the cover rises, so clouds come and go as clumps.
            double cx = rnd.NextDouble() * Tile, cy = rnd.NextDouble() * Tile;
            double threshold = rnd.NextDouble();
            double angle = rnd.NextDouble() * Math.PI;
            int n = rnd.Next(perCluster.Min, perCluster.Max + 1);
            for (int i = 0; i < n; i++)
            {
                double dx, dy;
                if (streaky)
                {
                    // Cirrus: puffs strung out along the streak.
                    double along = (rnd.NextDouble() - 0.5) * spread * 2.5, across = (rnd.NextDouble() - 0.5) * spread * 0.4;
                    dx = along * Math.Cos(angle) - across * Math.Sin(angle);
                    dy = along * Math.Sin(angle) + across * Math.Cos(angle);
                }
                else
                {
                    double a = rnd.NextDouble() * 2 * Math.PI, d = Math.Sqrt(rnd.NextDouble()) * spread;
                    dx = d * Math.Cos(a);
                    dy = d * Math.Sin(a);
                }
                puffs.Add(new Puff(cx + dx, cy + dy,
                    radius.Min + rnd.NextDouble() * (radius.Max - radius.Min),
                    Math.Clamp(threshold + (rnd.NextDouble() - 0.5) * 0.1, 0.005, 0.995),
                    rnd.Next(3),
                    angle + (rnd.NextDouble() - 0.5) * 0.3,
                    stretch.Min + rnd.NextDouble() * (stretch.Max - stretch.Min)));
            }
        }
        // Largest first: small puffs on top give the clouds some texture.
        return puffs.OrderByDescending(p => p.Radius).ToArray();
    }

    // --- clouds ---------------------------------------------------------------------------------

    /// <summary>How the clouds are lit.</summary>
    public readonly record struct Lighting(Color Sky, double SunAltDeg, double MoonLight);

    /// <summary>
    /// Cloud colour: at night a little brighter than the sky (light pollution), grey-white in
    /// moonlight, white-grey by day, and pink-orange from below around sunset for the higher decks.
    /// </summary>
    private static Color CloudColor(Lighting light, Deck deck)
    {
        // At night clouds reflect light pollution from below: dull grey, clearly lighter than the sky.
        var c = Add(light.Sky, 32, 33, 36);
        c = Lerp(c, Color.FromRgb(118, 122, 132), Math.Clamp(light.MoonLight, 0, 1) * 0.55);
        double day = SmoothStep(-12, 6, light.SunAltDeg);
        c = Lerp(c, Color.FromRgb(178, 184, 196), day);
        if (!ReferenceEquals(deck, Low))
        {
            double sunset = Math.Max(0, 1 - Math.Abs(light.SunAltDeg + 1) / 7);
            c = Lerp(c, Color.FromRgb(225, 140, 115), sunset * (ReferenceEquals(deck, High) ? 0.75 : 0.5));
        }
        if (ReferenceEquals(deck, Low)) c = Scale(c, 1 - 0.18 * day); // by day: thick, its underside in shadow
        return c;
    }

    public static Color OvercastColor(Lighting light, WeatherSample wx) => CloudColor(light, wx.CloudLowPct >= wx.CloudMidPct ? Low : Mid);

    /// <summary>
    /// Draws the cloud decks over the sky. <paramref name="driftKm"/> is how far the wind has moved
    /// the air (east, north).
    /// </summary>
    public static void DrawClouds(DrawingContext dc, SkyCamera cam, WeatherSample wx, (double East, double North) driftKm,
        Lighting light, double width, double height)
    {
        DrawDeck(dc, cam, High, wx.CloudHighPct / 100, driftKm, light, width, height);
        DrawDeck(dc, cam, Mid, wx.CloudMidPct / 100, driftKm, light, width, height);
        DrawDeck(dc, cam, Low, wx.CloudLowPct / 100, driftKm, light, width, height);
    }

    private static void DrawDeck(DrawingContext dc, SkyCamera cam, Deck deck, double cover, (double East, double North) driftKm,
        Lighting light, double width, double height)
    {
        if (cover < 0.02) return;
        cover = Math.Min(cover, 1);
        var color = CloudColor(light, deck);

        // Near-full cover: a continuous sheet behind the puffs, so overcast really is overcast.
        double sheet = SmoothStep(0.55, 1.0, cover) * deck.Opacity * 0.88;
        if (sheet > 0.01) dc.DrawRectangle(Solid(color, sheet), null, new Rect(0, 0, width, height));

        Brush[] brushes = [PuffBrush(color, deck.Opacity * 0.62), PuffBrush(color, deck.Opacity * 0.8), PuffBrush(color, deck.Opacity)];
        double offE = driftKm.East * deck.WindFactor / deck.HeightKm, offN = driftKm.North * deck.WindFactor / deck.HeightKm;
        var unit = new EllipseGeometry(new Point(0, 0), 1, 1);
        unit.Freeze();
        double margin = Math.Max(width, height);

        foreach (var p in deck.Puffs)
        {
            if (p.Threshold > cover) continue;
            double e = Wrap(p.East + offE), n = Wrap(p.North + offN);
            // Scene axes: +X east, +Y up, -Z north. The deck is at height 1 in its own units.
            var centre = new Vector3D(e, 1, -n);
            if (!cam.ProjectDirection(centre, out var c)) continue;
            if (c.X < -margin || c.Y < -margin || c.X > width + margin || c.Y > height + margin) continue;

            // Puff axes on the deck: round puffs use the radial/tangential axes so their vertical
            // thickness can be added along the radial one; cirrus streaks use their own angle.
            double dist = Math.Sqrt(e * e + n * n);
            double angle = ReferenceEquals(deck, High) || dist < 1e-6 ? p.Angle : Math.Atan2(n, e);
            var along = new Vector3D(Math.Cos(angle), 0, -Math.Sin(angle)) * (p.Radius * p.Stretch);
            var across = new Vector3D(-Math.Sin(angle), 0, -Math.Cos(angle)) * p.Radius;
            if (!cam.ProjectDirection(centre + along, out var a) || !cam.ProjectDirection(centre + across, out var b)) continue;
            Vector a1 = a - c, a2 = b - c;
            if (deck.Thickness > 0 && cam.ProjectDirection(centre + new Vector3D(0, p.Radius * deck.Thickness, 0), out var u))
            {
                // The deck recedes downwards on screen and "up" goes up: add their lengths.
                var v = u - c;
                a2 = Vector.Multiply(a2, v) > 0 ? a2 + v : a2 - v;
            }
            double reach = a1.Length + a2.Length;
            if (reach < 0.4 || reach > margin * 4) continue;
            if (c.X + reach < 0 || c.Y + reach < 0 || c.X - reach > width || c.Y - reach > height) continue;

            dc.PushTransform(new MatrixTransform(a1.X, a1.Y, a2.X, a2.Y, c.X, c.Y));
            dc.DrawGeometry(brushes[p.Shade], null, unit);
            dc.Pop();
        }
    }

    private static double Wrap(double x)
    {
        x %= Tile;
        if (x < 0) x += Tile;
        return x - Tile / 2;
    }

    /// <summary>
    /// How many magnitudes fainter things look: thin high cloud and haze dim everything
    /// (thick cloud is drawn and hides objects itself).
    /// </summary>
    public static double Extinction(WeatherSample wx)
    {
        double ext = Math.Clamp(wx.CloudHighPct / 100, 0, 1) * 1.2;
        if (wx.VisibilityM < 20000) ext += (20000 - Math.Max(wx.VisibilityM, 0)) / 20000 * 2.5;
        if (wx.HumidityPct > 85) ext += (wx.HumidityPct - 85) / 15 * 0.6;
        return ext;
    }

    /// <summary>Total cloud cover as a fraction, for glows and the sky tint.</summary>
    public static double Cover(WeatherSample wx) => Math.Clamp(Math.Max(wx.CloudCoverPct, Math.Max(wx.CloudLowPct, wx.CloudMidPct)) / 100, 0, 1);

    // --- precipitation and fog, over the 3D scene -----------------------------------------------

    public static bool IsAnimated(WeatherSample? wx) => wx is { IsPrecipitating: true };

    public static void DrawPrecipitation(DrawingContext dc, WeatherSample wx, double seconds, Color fogColor, double width, double height)
    {
        // Fog and mist: a veil over everything, thicker towards the bottom.
        double fog = wx.IsFoggy ? 0.55 : wx.VisibilityM < 8000 ? (8000 - wx.VisibilityM) / 8000 * 0.4 : 0;
        if (fog > 0.01)
        {
            var veil = new LinearGradientBrush(
                Color.FromArgb((byte)(fog * 170), fogColor.R, fogColor.G, fogColor.B),
                Color.FromArgb((byte)(fog * 255), fogColor.R, fogColor.G, fogColor.B), 90);
            veil.Freeze();
            dc.DrawRectangle(veil, null, new Rect(0, 0, width, height));
        }
        if (!wx.IsPrecipitating) return;

        double intensity = Math.Clamp(Math.Max(wx.PrecipitationMm / 3, wx.PrecipitationProbabilityPct / 300), 0.12, 1);
        // Slant with the wind (easterly component, as if looking north; a simplification).
        double slant = Math.Clamp(-Math.Sin(wx.WindDirectionDeg * Math.PI / 180) * wx.WindSpeedKmh / 60, -0.6, 0.6);
        var kind = wx.PrecipitationKind;
        var rnd = new Random(7);

        if (kind == Precipitation.Snow)
        {
            int n = (int)(70 + 260 * intensity);
            var flake = Solid(Color.FromRgb(235, 240, 250), 0.8);
            for (int i = 0; i < n; i++)
            {
                double fx = rnd.NextDouble(), fy = rnd.NextDouble(), speed = 0.05 + rnd.NextDouble() * 0.05, r = 1 + rnd.NextDouble() * 1.8;
                double y = Frac(fy + seconds * speed) * (height + 10) - 5;
                double x = Frac(fx + slant * y / Math.Max(width, 1) * 0.6) * width + Math.Sin(seconds * 1.3 + i) * 6;
                dc.DrawEllipse(flake, null, new Point(x, y), r, r);
            }
            return;
        }

        bool drizzle = kind == Precipitation.Drizzle;
        int count = (int)((drizzle ? 120 : 80) + (drizzle ? 160 : 320) * intensity);
        var pen = new Pen(Solid(Color.FromRgb(175, 190, 215), drizzle ? 0.35 : 0.5), drizzle ? 0.8 : 1.1);
        pen.Freeze();
        for (int i = 0; i < count; i++)
        {
            double fx = rnd.NextDouble(), fy = rnd.NextDouble(), speed = 0.9 + rnd.NextDouble() * 0.6;
            double len = (drizzle ? 6 : 14) + rnd.NextDouble() * (drizzle ? 5 : 12);
            double y = Frac(fy + seconds * speed * (drizzle ? 0.5 : 1)) * (height + len) - len;
            double x = Frac(fx + slant * y / Math.Max(width, 1)) * width;
            dc.DrawLine(pen, new Point(x, y), new Point(x - slant * len, y + len));
        }

        // Lightning: an occasional flash.
        if (kind == Precipitation.Thunderstorm)
        {
            const double period = 6.5;
            long beat = (long)Math.Floor(seconds / period);
            double phase = seconds - beat * period;
            if (new Random((int)(beat & 0x7fffffff)).NextDouble() > 0.35 && (phase < 0.08 || phase is > 0.16 and < 0.22))
                dc.DrawRectangle(Solid(Color.FromRgb(225, 230, 255), 0.28), null, new Rect(0, 0, width, height));
        }
    }

    // --- helpers ----------------------------------------------------------------------------------

    private static double Frac(double x) => x - Math.Floor(x);

    public static double SmoothStep(double edge0, double edge1, double x)
    {
        double t = Math.Clamp((x - edge0) / (edge1 - edge0), 0, 1);
        return t * t * (3 - 2 * t);
    }

    public static Color Lerp(Color a, Color b, double t)
    {
        t = Math.Clamp(t, 0, 1);
        return Color.FromArgb((byte)(a.A + (b.A - a.A) * t), (byte)(a.R + (b.R - a.R) * t), (byte)(a.G + (b.G - a.G) * t), (byte)(a.B + (b.B - a.B) * t));
    }

    private static Color Add(Color c, int r, int g, int b) =>
        Color.FromRgb((byte)Math.Min(255, c.R + r), (byte)Math.Min(255, c.G + g), (byte)Math.Min(255, c.B + b));

    private static Color Scale(Color c, double k) => Color.FromRgb((byte)(c.R * k), (byte)(c.G * k), (byte)(c.B * k));

    public static SolidColorBrush Solid(Color c, double opacity)
    {
        var b = new SolidColorBrush(Color.FromArgb((byte)Math.Clamp(opacity * 255, 0, 255), c.R, c.G, c.B));
        b.Freeze();
        return b;
    }

    private static Brush PuffBrush(Color c, double opacity)
    {
        byte A(double k) => (byte)Math.Clamp(opacity * k * 255, 0, 255);
        var b = new RadialGradientBrush
        {
            GradientStops =
            {
                new GradientStop(Color.FromArgb(A(1), c.R, c.G, c.B), 0),
                new GradientStop(Color.FromArgb(A(0.85), c.R, c.G, c.B), 0.45),
                new GradientStop(Color.FromArgb(A(0.35), c.R, c.G, c.B), 0.8),
                new GradientStop(Color.FromArgb(0, c.R, c.G, c.B), 1),
            },
        };
        b.Freeze();
        return b;
    }
}
