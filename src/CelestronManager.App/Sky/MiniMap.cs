using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using CelestronManager.Core.Astronomy;
using CelestronManager.Core.Catalog;
using CelestronManager.Core.Map;
using static CelestronManager.Core.Astronomy.AstroMath;

namespace CelestronManager.App.Sky;

/// <summary>
/// A small north-up map of where you are, like a phone map: a dot for the observing site, an orange
/// cone in the direction the telescope points (shorter the higher it looks), and a dashed green line
/// towards the selected object. Wheel or the +/- buttons zoom.
/// </summary>
public sealed class MiniMap : FrameworkElement
{
    public static readonly DependencyProperty SiteProperty = Register<ObserverLocation?>(nameof(Site), null);
    public static readonly DependencyProperty TelescopePositionProperty = Register<HorizontalCoordinates?>(nameof(TelescopePosition), null);
    public static readonly DependencyProperty IsSlewingProperty = Register(nameof(IsSlewing), false);
    public static readonly DependencyProperty SelectedObjectProperty = Register<CelestialObject?>(nameof(SelectedObject), null);
    public static readonly DependencyProperty TimeOffsetHoursProperty = Register(nameof(TimeOffsetHours), 0.0);
    public static readonly DependencyProperty DownloadTilesProperty = DependencyProperty.Register(nameof(DownloadTiles), typeof(bool), typeof(MiniMap),
        new FrameworkPropertyMetadata(true, FrameworkPropertyMetadataOptions.AffectsRender, (_, e) => TileCache.Shared.DownloadEnabled = (bool)e.NewValue));

    public ObserverLocation? Site { get => (ObserverLocation?)GetValue(SiteProperty); set => SetValue(SiteProperty, value); }
    public HorizontalCoordinates? TelescopePosition { get => (HorizontalCoordinates?)GetValue(TelescopePositionProperty); set => SetValue(TelescopePositionProperty, value); }
    public bool IsSlewing { get => (bool)GetValue(IsSlewingProperty); set => SetValue(IsSlewingProperty, value); }
    public CelestialObject? SelectedObject { get => (CelestialObject?)GetValue(SelectedObjectProperty); set => SetValue(SelectedObjectProperty, value); }

    /// <summary>The selected object's direction is shown for this many hours from now, as in the sky view.</summary>
    public double TimeOffsetHours { get => (double)GetValue(TimeOffsetHoursProperty); set => SetValue(TimeOffsetHoursProperty, value); }

    /// <summary>Download map tiles from OpenStreetMap; when off only tiles already on disk are shown.</summary>
    public bool DownloadTiles { get => (bool)GetValue(DownloadTilesProperty); set => SetValue(DownloadTilesProperty, value); }

    private static DependencyProperty Register<T>(string name, T defaultValue) =>
        DependencyProperty.Register(name, typeof(T), typeof(MiniMap), new FrameworkPropertyMetadata(defaultValue, FrameworkPropertyMetadataOptions.AffectsRender));

    public const int MinZoom = 2, MaxZoom = 18;
    private int _zoom = 15;
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(30) }; // the selected object moves
    private Rect _zoomInButton, _zoomOutButton;

    public MiniMap()
    {
        ClipToBounds = true;
        Cursor = Cursors.Arrow;
        ToolTip = "Your location. Orange: where the telescope points (shorter when it points higher). Green: the selected object. Wheel or +/- to zoom.";
        _timer.Tick += (_, _) => InvalidateVisual();
        Loaded += (_, _) => { TileCache.Shared.TileLoaded += OnTileLoaded; _timer.Start(); };
        Unloaded += (_, _) => { TileCache.Shared.TileLoaded -= OnTileLoaded; _timer.Stop(); };
    }

    public int Zoom
    {
        get => _zoom;
        set { _zoom = Math.Clamp(value, MinZoom, MaxZoom); InvalidateVisual(); }
    }

    private void OnTileLoaded(object? sender, EventArgs e) => InvalidateVisual();

    // --- drawing ------------------------------------------------------------------------------

    private static SolidColorBrush B(byte r, byte g, byte b, byte a = 255)
    {
        var brush = new SolidColorBrush(Color.FromArgb(a, r, g, b));
        brush.Freeze();
        return brush;
    }

    private static Pen P(Brush b, double thickness, DashStyle? dash = null)
    {
        var pen = new Pen(b, thickness) { DashStyle = dash ?? DashStyles.Solid, StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
        pen.Freeze();
        return pen;
    }

    private static readonly Brush Background = B(18, 24, 34);
    private static readonly Brush Shade = B(6, 10, 18, 150);              // darkens the bright map for the night
    private static readonly Pen Border = P(B(90, 110, 140, 200), 1);
    private static readonly Brush ScopeColor = B(255, 159, 67);
    private static readonly Pen ScopePen = P(ScopeColor, 1.6);
    private static readonly Color Scope = Color.FromRgb(255, 159, 67);
    private static readonly Color ScopeSlewing = Color.FromRgb(255, 205, 100);
    private static readonly Pen TargetPen = P(B(80, 230, 140), 2, new DashStyle([2, 2.5], 0));
    private static readonly Brush DotBrush = B(76, 141, 255);
    private static readonly Pen DotPen = P(Brushes.White, 2);
    private static readonly Brush DotHalo = MakeHalo(Color.FromArgb(110, 76, 141, 255));
    private static readonly Brush TextBrush = B(220, 226, 236);
    private static readonly Brush SubtleText = B(170, 180, 196);
    private static readonly Brush ChipBrush = B(10, 14, 22, 200);
    private static readonly Pen ChipPen = P(B(90, 110, 140, 160), 1);
    private static readonly Pen ScalePen = P(B(220, 226, 236), 1.5);
    private static readonly Pen RingPen = P(B(150, 170, 200, 60), 1);
    private static readonly Typeface Font = new("Segoe UI");
    private static readonly Typeface FontBold = new(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);

    private static Brush MakeHalo(Color c)
    {
        var b = new RadialGradientBrush(c, Color.FromArgb(0, c.R, c.G, c.B));
        b.Freeze();
        return b;
    }

    private FormattedText Text(string s, double size, Brush brush, bool bold = false) =>
        new(s, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, bold ? FontBold : Font, size, brush,
            VisualTreeHelper.GetDpi(this).PixelsPerDip);

    /// <summary>Screen direction of an azimuth on a north-up map (y down).</summary>
    private static Vector Direction(double azDeg) => new(SinD(azDeg), -CosD(azDeg));

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight;
        if (w < 40 || h < 40) return;
        var bounds = new Rect(0, 0, w, h);
        dc.PushClip(new RectangleGeometry(bounds, 8, 8));
        dc.DrawRectangle(Background, null, bounds);

        if (Site is not { } site)
        {
            var none = Text("No location set", 12, SubtleText);
            dc.DrawText(none, new Point((w - none.Width) / 2, (h - none.Height) / 2));
            dc.Pop();
            dc.DrawRoundedRectangle(null, Border, new Rect(0.5, 0.5, w - 1, h - 1), 8, 8);
            return;
        }

        var centre = new Point(Math.Round(w / 2), Math.Round(h / 2));
        DrawTiles(dc, site, centre, w, h);
        dc.DrawRectangle(Shade, null, bounds);

        double reach = Math.Min(w, h) / 2 - 8;
        dc.DrawEllipse(null, RingPen, centre, reach, reach);

        // Towards the selected object (where it is at the time shown in the sky view).
        if (SelectedObject is { } target)
        {
            var hz = target.GetHorizontal(DateTime.UtcNow.AddHours(TimeOffsetHours), site);
            if (hz.AltDeg > -2)
                dc.DrawLine(TargetPen, centre + Direction(hz.AzDeg) * 10, centre + Direction(hz.AzDeg) * Math.Max(w, h));
        }

        // The telescope's heading: a cone like a phone map's, shorter the higher the telescope points.
        if (TelescopePosition is { } scope)
            DrawCone(dc, centre, scope, reach);

        dc.DrawEllipse(DotHalo, null, centre, 16, 16);
        dc.DrawEllipse(DotBrush, DotPen, centre, 6, 6);

        DrawNorth(dc);
        DrawZoomButtons(dc, w);
        DrawScaleBar(dc, site.LatitudeDeg, h);
        var credit = Text(TileCache.Attribution, 9, SubtleText);
        dc.DrawText(credit, new Point(w - credit.Width - 5, h - credit.Height - 3));

        dc.Pop();
        dc.DrawRoundedRectangle(null, Border, new Rect(0.5, 0.5, w - 1, h - 1), 8, 8);
    }

    private void DrawTiles(DrawingContext dc, ObserverLocation site, Point centre, double w, double h)
    {
        var cache = TileCache.Shared;
        int z = _zoom, n = 1 << z, size = WebMercator.TileSize;
        var (px, py) = WebMercator.ToPixel(site.LatitudeDeg, site.LongitudeDeg, z);
        double ox = Math.Round(px - centre.X), oy = Math.Round(py - centre.Y); // whole pixels: no seams
        int tx0 = (int)Math.Floor(ox / size), tx1 = (int)Math.Floor((ox + w) / size);
        int ty0 = (int)Math.Floor(oy / size), ty1 = (int)Math.Floor((oy + h) / size);
        for (int ty = Math.Max(ty0, 0); ty <= Math.Min(ty1, n - 1); ty++)
        {
            for (int tx = tx0; tx <= tx1; tx++)
            {
                int wx = ((tx % n) + n) % n; // the world repeats east-west
                var rect = new Rect(tx * size - ox, ty * size - oy, size, size);
                if (cache.Get(z, wx, ty) is { } tile)
                {
                    dc.DrawImage(tile, rect);
                    continue;
                }
                // While it loads, show the enlarged part of a coarser tile if one is in memory.
                for (int d = 1; d <= 6 && z - d >= 0; d++)
                {
                    if (cache.Peek(z - d, wx >> d, ty >> d) is not { } parent) continue;
                    int mask = (1 << d) - 1;
                    var big = new Rect(rect.X - (wx & mask) * size, rect.Y - (ty & mask) * size, size << d, size << d);
                    dc.PushClip(new RectangleGeometry(rect));
                    dc.DrawImage(parent, big);
                    dc.Pop();
                    break;
                }
            }
        }
    }

    private void DrawCone(DrawingContext dc, Point centre, HorizontalCoordinates scope, double reach)
    {
        double length = reach * (0.3 + 0.7 * Math.Max(CosD(scope.AltDeg), 0));
        const double halfAngle = 22;
        var colour = IsSlewing ? ScopeSlewing : Scope;
        var brush = new RadialGradientBrush
        {
            MappingMode = BrushMappingMode.Absolute,
            Center = centre,
            GradientOrigin = centre,
            RadiusX = length,
            RadiusY = length,
            GradientStops =
            {
                new GradientStop(Color.FromArgb(215, colour.R, colour.G, colour.B), 0),
                new GradientStop(Color.FromArgb(120, colour.R, colour.G, colour.B), 0.6),
                new GradientStop(Color.FromArgb(0, colour.R, colour.G, colour.B), 1),
            },
        };
        brush.Freeze();
        var cone = new StreamGeometry();
        using (var ctx = cone.Open())
        {
            ctx.BeginFigure(centre, true, true);
            ctx.LineTo(centre + Direction(scope.AzDeg - halfAngle) * length, false, false);
            ctx.ArcTo(centre + Direction(scope.AzDeg + halfAngle) * length, new Size(length, length), 0, false,
                SweepDirection.Clockwise, false, false);
        }
        cone.Freeze();
        dc.DrawGeometry(brush, null, cone);
        dc.DrawLine(ScopePen, centre + Direction(scope.AzDeg) * 8, centre + Direction(scope.AzDeg) * length);

        var label = Text($"{scope.AltDeg:0}° up", 10.5, ScopeColor, bold: true);
        var tip = centre + Direction(scope.AzDeg) * (length + 10);
        dc.DrawText(label, new Point(
            Math.Clamp(tip.X - label.Width / 2, 4, ActualWidth - label.Width - 4),
            Math.Clamp(tip.Y - label.Height / 2, 4, ActualHeight - label.Height - 16)));
    }

    private void DrawNorth(DrawingContext dc)
    {
        var chip = new Rect(6, 6, 22, 30);
        dc.DrawRoundedRectangle(ChipBrush, ChipPen, chip, 4, 4);
        var arrow = new StreamGeometry();
        using (var ctx = arrow.Open())
        {
            ctx.BeginFigure(new Point(17, 10), true, true);
            ctx.PolyLineTo([new Point(22, 20), new Point(17, 17.5), new Point(12, 20)], false, false);
        }
        arrow.Freeze();
        dc.DrawGeometry(TextBrush, null, arrow);
        var n = Text("N", 10, TextBrush, bold: true);
        dc.DrawText(n, new Point(17 - n.Width / 2, 20));
    }

    private void DrawZoomButtons(DrawingContext dc, double w)
    {
        _zoomInButton = new Rect(w - 28, 6, 22, 22);
        _zoomOutButton = new Rect(w - 28, 30, 22, 22);
        foreach (var (rect, sign, enabled) in new[] { (_zoomInButton, "+", _zoom < MaxZoom), (_zoomOutButton, "−", _zoom > MinZoom) })
        {
            dc.DrawRoundedRectangle(ChipBrush, ChipPen, rect, 4, 4);
            var t = Text(sign, 15, enabled ? TextBrush : SubtleText, bold: true);
            dc.DrawText(t, new Point(rect.X + (rect.Width - t.Width) / 2, rect.Y + (rect.Height - t.Height) / 2 - 1));
        }
    }

    /// <summary>A scale bar of a round length (1, 2 or 5 x 10^n metres) at most 70 pixels long.</summary>
    private void DrawScaleBar(DrawingContext dc, double latitudeDeg, double h)
    {
        double mpp = WebMercator.MetresPerPixel(latitudeDeg, _zoom);
        double metres = Math.Pow(10, Math.Floor(Math.Log10(70 * mpp)));
        foreach (double m in new[] { 5, 2, 1 })
            if (metres * m / mpp <= 70) { metres *= m; break; }
        double px = metres / mpp;
        string label = metres >= 1000 ? $"{metres / 1000:0.#} km" : $"{metres:0} m";
        double y = h - 8;
        dc.DrawLine(ScalePen, new Point(8, y), new Point(8 + px, y));
        dc.DrawLine(ScalePen, new Point(8, y - 4), new Point(8, y));
        dc.DrawLine(ScalePen, new Point(8 + px, y - 4), new Point(8 + px, y));
        var t = Text(label, 9.5, TextBrush);
        dc.DrawText(t, new Point(10, y - t.Height - 2));
    }

    // --- mouse --------------------------------------------------------------------------------

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        var p = e.GetPosition(this);
        if (_zoomInButton.Contains(p)) Zoom++;
        else if (_zoomOutButton.Contains(p)) Zoom--;
        e.Handled = true; // the map is not part of the sky: no dragging the view from here
    }

    protected override void OnMouseRightButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseRightButtonUp(e);
        e.Handled = true;
    }

    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        base.OnMouseWheel(e);
        Zoom += e.Delta > 0 ? 1 : -1;
        e.Handled = true;
    }
}
