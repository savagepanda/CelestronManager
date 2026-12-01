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
/// towards the selected object. Drag to pan, wheel or +/- to zoom. Dragging the dot (or double-clicking)
/// moves the location marker; Set location raises <see cref="LocationPicked"/> to save it.
/// </summary>
public sealed class MiniMap : FrameworkElement
{
    public static readonly DependencyProperty SiteProperty = DependencyProperty.Register(nameof(Site), typeof(ObserverLocation), typeof(MiniMap),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender, OnSiteChanged));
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

    /// <summary>How big the map is; the size button cycles Small -> Large -> Very small. Binds two-way so it can be remembered.</summary>
    public static readonly DependencyProperty MapSizeProperty = DependencyProperty.Register(nameof(MapSize), typeof(MiniMapSize), typeof(MiniMap),
        new FrameworkPropertyMetadata(MiniMapSize.Small, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault | FrameworkPropertyMetadataOptions.AffectsRender,
            (d, _) => ((MiniMap)d).ApplySize()));

    public MiniMapSize MapSize { get => (MiniMapSize)GetValue(MapSizeProperty); set => SetValue(MapSizeProperty, value); }

    private static DependencyProperty Register<T>(string name, T defaultValue) =>
        DependencyProperty.Register(name, typeof(T), typeof(MiniMap), new FrameworkPropertyMetadata(defaultValue, FrameworkPropertyMetadataOptions.AffectsRender));

    /// <summary>Raised when the user asks to make the marker's position their observing location.</summary>
    public event EventHandler<MapLocationEventArgs>? LocationPicked;

    public const int MinZoom = 2, MaxZoom = 19;
    private static readonly Size VerySmallSize = new(180, 135), SmallSize = new(240, 180), LargeSize = new(560, 420);
    private int _zoom = 15;
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(30) }; // the selected object moves

    private (double Lat, double Lon)? _view;    // map centre once the user pans; null: centred on the site
    private (double Lat, double Lon)? _pending; // where the user has put the location marker, not saved yet
    private enum DragMode { None, Pan, Marker }
    private DragMode _drag;
    private Point _dragStart;
    private (double X, double Y) _dragCentre;
    private Rect _zoomInButton, _zoomOutButton, _sizeButton, _recentreButton, _setButton, _cancelButton;

    public MiniMap()
    {
        ClipToBounds = true;
        Cursor = Cursors.Arrow;
        Width = SmallSize.Width;
        Height = SmallSize.Height;
        ToolTip = "Your location. Orange: where the telescope points (shorter when it points higher). Green: the selected object.\n" +
                  "Drag to move the map, wheel to zoom. Drag the blue dot, or double-click, to correct your location.";
        _timer.Tick += (_, _) => InvalidateVisual();
        Loaded += (_, _) => { TileCache.Shared.TileLoaded += OnTileLoaded; _timer.Start(); ApplySize(); };
        Unloaded += (_, _) => { TileCache.Shared.TileLoaded -= OnTileLoaded; _timer.Stop(); };
    }

    private static void OnSiteChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        // A new location (e.g. just set from this map): show it, centred.
        var map = (MiniMap)d;
        map._pending = null;
        map._view = null;
    }

    public int Zoom
    {
        get => _zoom;
        set { _zoom = Math.Clamp(value, MinZoom, MaxZoom); InvalidateVisual(); }
    }

    /// <summary>The size after this one, for the size button: Small -> Large -> Very small -> Small.</summary>
    private MiniMapSize NextSize => MapSize switch
    {
        MiniMapSize.Small => MiniMapSize.Large,
        MiniMapSize.Large => MiniMapSize.VerySmall,
        _ => MiniMapSize.Small,
    };

    private void ApplySize()
    {
        var size = MapSize switch
        {
            MiniMapSize.VerySmall => VerySmallSize,
            MiniMapSize.Large => LargeSize,
            _ => SmallSize,
        };
        // Large stays inside the sky view, between the time/weather read-out at the top and the cursor read-out below.
        if (MapSize == MiniMapSize.Large && Parent is FrameworkElement host && host.ActualWidth > 0)
            size = new Size(Math.Max(SmallSize.Width, Math.Min(size.Width, host.ActualWidth - 12)),
                            Math.Max(SmallSize.Height, Math.Min(size.Height, host.ActualHeight - 110)));
        Width = size.Width;
        Height = size.Height;
    }

    /// <summary>Puts the location marker at a place, as if the user had dragged it there (not saved).</summary>
    public void ShowPendingLocation(double latitudeDeg, double longitudeDeg)
    {
        _pending = Wrap((latitudeDeg, longitudeDeg));
        InvalidateVisual();
    }

    // --- map geometry ---------------------------------------------------------------------------

    private Point ScreenCentre => new(Math.Round(ActualWidth / 2), Math.Round(ActualHeight / 2));

    /// <summary>The global pixel position (at the current zoom) shown at the middle of the map.</summary>
    private (double X, double Y) CentrePixel(ObserverLocation site)
    {
        var (lat, lon) = _view ?? (site.LatitudeDeg, site.LongitudeDeg);
        return WebMercator.ToPixel(lat, lon, _zoom);
    }

    private Point ToScreen(double lat, double lon, ObserverLocation site)
    {
        var (cx, cy) = CentrePixel(site);
        var (x, y) = WebMercator.ToPixel(lat, lon, _zoom);
        double world = WebMercator.WorldSize(_zoom), dx = x - cx;
        if (dx > world / 2) dx -= world; else if (dx < -world / 2) dx += world; // nearest copy of the world
        return new Point(ScreenCentre.X + dx, ScreenCentre.Y + y - cy);
    }

    private (double Lat, double Lon) FromScreen(Point p, ObserverLocation site)
    {
        var (cx, cy) = CentrePixel(site);
        return Wrap(WebMercator.FromPixel(cx + p.X - ScreenCentre.X, cy + p.Y - ScreenCentre.Y, _zoom));
    }

    private static (double Lat, double Lon) Wrap((double Lat, double Lon) g) =>
        (Math.Clamp(g.Lat, -WebMercator.MaxLatitudeDeg, WebMercator.MaxLatitudeDeg), Normalize180(g.Lon));

    /// <summary>Distance along the ground (haversine), in metres.</summary>
    public static double DistanceM(double lat1, double lon1, double lat2, double lon2)
    {
        double dLat = (lat2 - lat1) * DegToRad, dLon = (lon2 - lon1) * DegToRad;
        double a = Math.Pow(Math.Sin(dLat / 2), 2) + CosD(lat1) * CosD(lat2) * Math.Pow(Math.Sin(dLon / 2), 2);
        return 2 * 6371008.8 * Math.Asin(Math.Min(1, Math.Sqrt(a)));
    }

    public static string FormatDistance(double metres) => metres >= 1000 ? $"{metres / 1000:0.0} km" : $"{metres:0} m";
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
    private static readonly Pen DotDragPen = P(Brushes.White, 2.5);
    private static readonly Pen SavedPen = P(B(255, 255, 255, 170), 1.5, new DashStyle([2, 2], 0));
    private static readonly Pen PendingBorder = P(B(76, 141, 255), 1.5);
    private static readonly Brush SetBrush = B(76, 141, 255);
    private static readonly Pen IconPen = P(B(220, 226, 236), 1.4);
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

        DrawTiles(dc, site, w, h);
        dc.DrawRectangle(Shade, null, bounds);

        // The location: the saved site, or where the user has just put the marker.
        var saved = ToScreen(site.LatitudeDeg, site.LongitudeDeg, site);
        var here = _pending is { } pending ? ToScreen(pending.Lat, pending.Lon, site) : saved;
        double reach = Math.Min(w, h) / 2 - 8;
        dc.DrawEllipse(null, RingPen, here, reach, reach);

        // Towards the selected object (where it is at the time shown in the sky view).
        if (SelectedObject is { } target)
        {
            var hz = target.GetHorizontal(DateTime.UtcNow.AddHours(TimeOffsetHours), site);
            if (hz.AltDeg > -2)
                dc.DrawLine(TargetPen, here + Direction(hz.AzDeg) * 10, here + Direction(hz.AzDeg) * (w + h));
        }

        // The telescope's heading: a cone like a phone map's, shorter the higher the telescope points.
        if (TelescopePosition is { } scope)
            DrawCone(dc, here, scope, reach);

        if (_pending is not null)
            dc.DrawEllipse(null, SavedPen, saved, 6, 6); // where the saved location was
        dc.DrawEllipse(DotHalo, null, here, 16, 16);
        dc.DrawEllipse(DotBrush, _drag == DragMode.Marker ? DotDragPen : DotPen, here, _drag == DragMode.Marker ? 7.5 : 6, _drag == DragMode.Marker ? 7.5 : 6);

        DrawNorth(dc);
        DrawButtons(dc, w);
        DrawScaleBar(dc, (_view ?? (site.LatitudeDeg, site.LongitudeDeg)).Item1, h);
        var credit = Text(w < 220 ? TileCache.ShortAttribution : TileCache.Attribution, 9, SubtleText);
        dc.DrawText(credit, new Point(w - credit.Width - 5, h - credit.Height - 3));
        DrawPendingLocation(dc, site, w, h);

        dc.Pop();
        dc.DrawRoundedRectangle(null, _pending is null ? Border : PendingBorder, new Rect(0.5, 0.5, w - 1, h - 1), 8, 8);
    }

    private void DrawTiles(DrawingContext dc, ObserverLocation site, double w, double h)
    {
        var cache = TileCache.Shared;
        int z = _zoom, n = 1 << z, size = WebMercator.TileSize;
        var (px, py) = CentrePixel(site);
        var centre = ScreenCentre;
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

    /// <summary>While the marker has been moved: its coordinates, and Set / Cancel buttons.</summary>
    private void DrawPendingLocation(DrawingContext dc, ObserverLocation site, double w, double h)
    {
        _setButton = _cancelButton = Rect.Empty;
        if (_pending is not { } p) return;

        // Between the north chip and the buttons; on a narrow map latitude and longitude go on separate lines.
        bool narrow = w < 220;
        string coords = $"{Math.Abs(p.Lat):0.000000}° {(p.Lat >= 0 ? "N" : "S")}{(narrow ? "\n" : "  ")}{Math.Abs(p.Lon):0.000000}° {(p.Lon >= 0 ? "E" : "W")}";
        string distance = FormatDistance(DistanceM(site.LatitudeDeg, site.LongitudeDeg, p.Lat, p.Lon));
        string moved = narrow ? distance + " moved" : distance + " from the saved location";
        var t1 = Text(coords, 10.5, TextBrush, bold: true);
        var t2 = Text(moved, 9.5, SubtleText);
        double bw = Math.Max(t1.Width, t2.Width) + 12;
        var info = new Rect(Math.Max(32, (w - bw) / 2), 6, bw, t1.Height + t2.Height + 6);
        dc.DrawRoundedRectangle(ChipBrush, ChipPen, info, 4, 4);
        dc.DrawText(t1, new Point(info.X + 6, info.Y + 3));
        dc.DrawText(t2, new Point(info.X + 6, info.Y + 3 + t1.Height));

        var set = Text("Set location", 11, Brushes.White, bold: true);
        var cancel = Text("Cancel", 11, TextBrush);
        double bh = 24, gap = 6, total = set.Width + 20 + gap + cancel.Width + 20;
        double x = (w - total) / 2, y = h - bh - 26;
        _setButton = new Rect(x, y, set.Width + 20, bh);
        _cancelButton = new Rect(_setButton.Right + gap, y, cancel.Width + 20, bh);
        dc.DrawRoundedRectangle(SetBrush, null, _setButton, 5, 5);
        dc.DrawText(set, new Point(_setButton.X + 10, y + (bh - set.Height) / 2));
        dc.DrawRoundedRectangle(ChipBrush, ChipPen, _cancelButton, 5, 5);
        dc.DrawText(cancel, new Point(_cancelButton.X + 10, y + (bh - cancel.Height) / 2));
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

    /// <summary>Right column: zoom in, zoom out, map size, and back to the site (after panning).</summary>
    private void DrawButtons(DrawingContext dc, double w)
    {
        _zoomInButton = new Rect(w - 28, 6, 22, 22);
        _zoomOutButton = new Rect(w - 28, 30, 22, 22);
        _sizeButton = new Rect(w - 28, 58, 22, 22);
        _recentreButton = _view is null ? Rect.Empty : new Rect(w - 28, 82, 22, 22);

        foreach (var (rect, sign, enabled) in new[] { (_zoomInButton, "+", _zoom < MaxZoom), (_zoomOutButton, "−", _zoom > MinZoom) })
        {
            dc.DrawRoundedRectangle(ChipBrush, ChipPen, rect, 4, 4);
            var t = Text(sign, 15, enabled ? TextBrush : SubtleText, bold: true);
            dc.DrawText(t, new Point(rect.X + (rect.Width - t.Width) / 2, rect.Y + (rect.Height - t.Height) / 2 - 1));
        }

        // Size: corner marks pointing out when the next size is bigger, in when it is smaller.
        dc.DrawRoundedRectangle(ChipBrush, ChipPen, _sizeButton, 4, 4);
        var c = new Point(_sizeButton.X + 11, _sizeButton.Y + 11);
        foreach (var (dx, dy) in new[] { (-1, -1), (1, -1), (1, 1), (-1, 1) })
        {
            bool shrink = NextSize < MapSize;
            var corner = shrink ? new Point(c.X + dx * 2, c.Y + dy * 2) : new Point(c.X + dx * 6, c.Y + dy * 6);
            double l = shrink ? 4 : -4;
            dc.DrawLine(IconPen, corner, new Point(corner.X + dx * l, corner.Y));
            dc.DrawLine(IconPen, corner, new Point(corner.X, corner.Y + dy * l));
        }

        // Re-centre: a target.
        if (!_recentreButton.IsEmpty)
        {
            dc.DrawRoundedRectangle(ChipBrush, ChipPen, _recentreButton, 4, 4);
            var rc = new Point(_recentreButton.X + 11, _recentreButton.Y + 11);
            dc.DrawEllipse(null, IconPen, rc, 5.5, 5.5);
            dc.DrawEllipse(TextBrush, null, rc, 2, 2);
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

    // --- mouse: drag to pan, drag the dot (or double-click) to move the location -----------------

    private Point MarkerScreen(ObserverLocation site) =>
        _pending is { } p ? ToScreen(p.Lat, p.Lon, site) : ToScreen(site.LatitudeDeg, site.LongitudeDeg, site);

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        e.Handled = true; // the map is not part of the sky: no dragging the sky view from here
        var p = e.GetPosition(this);
        if (_zoomInButton.Contains(p)) { ZoomAround(ScreenCentre, +1); return; }
        if (_zoomOutButton.Contains(p)) { ZoomAround(ScreenCentre, -1); return; }
        if (_sizeButton.Contains(p)) { MapSize = NextSize; return; }
        if (_recentreButton.Contains(p)) { _view = null; InvalidateVisual(); return; }
        if (_setButton.Contains(p))
        {
            if (_pending is { } pick) LocationPicked?.Invoke(this, new MapLocationEventArgs(pick.Lat, pick.Lon));
            return;
        }
        if (_cancelButton.Contains(p)) { _pending = null; InvalidateVisual(); return; }
        if (Site is not { } site) return;

        if (e.ClickCount == 2)
        {
            _pending = FromScreen(p, site);
            InvalidateVisual();
            return;
        }
        _drag = (p - MarkerScreen(site)).Length <= 14 ? DragMode.Marker : DragMode.Pan;
        _dragStart = p;
        _dragCentre = CentrePixel(site);
        CaptureMouse();
        InvalidateVisual();
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (Site is not { } site) return;
        var p = e.GetPosition(this);
        switch (_drag)
        {
            case DragMode.Pan:
                var d = p - _dragStart;
                _view = Wrap(WebMercator.FromPixel(_dragCentre.X - d.X, _dragCentre.Y - d.Y, _zoom));
                InvalidateVisual();
                break;
            case DragMode.Marker:
                _pending = FromScreen(p, site);
                InvalidateVisual();
                break;
            default:
                Cursor = (p - MarkerScreen(site)).Length <= 14 ? Cursors.Hand : Cursors.Arrow;
                break;
        }
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        if (_drag == DragMode.None) return;
        _drag = DragMode.None;
        ReleaseMouseCapture();
        InvalidateVisual();
        e.Handled = true;
    }

    protected override void OnLostMouseCapture(MouseEventArgs e)
    {
        base.OnLostMouseCapture(e);
        _drag = DragMode.None;
    }

    protected override void OnMouseRightButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseRightButtonUp(e);
        e.Handled = true;
    }

    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        base.OnMouseWheel(e);
        ZoomAround(e.GetPosition(this), e.Delta > 0 ? 1 : -1);
        e.Handled = true;
    }

    /// <summary>Zooms one step, keeping the place under the given point where it is (as map apps do).</summary>
    private void ZoomAround(Point p, int step)
    {
        int zoom = Math.Clamp(_zoom + step, MinZoom, MaxZoom);
        if (zoom == _zoom || Site is not { } site) return;
        bool onCentre = (p - ScreenCentre).Length < 1;
        var anchor = FromScreen(p, site);
        _zoom = zoom;
        if (!onCentre)
        {
            var (ax, ay) = WebMercator.ToPixel(anchor.Lat, anchor.Lon, _zoom);
            _view = Wrap(WebMercator.FromPixel(ax - (p.X - ScreenCentre.X), ay - (p.Y - ScreenCentre.Y), _zoom));
        }
        InvalidateVisual();
    }
}

/// <summary>A place picked on the map.</summary>
public sealed class MapLocationEventArgs(double latitudeDeg, double longitudeDeg) : EventArgs
{
    public double LatitudeDeg { get; } = latitudeDeg;
    public double LongitudeDeg { get; } = longitudeDeg;
}

/// <summary>The map's size steps, smallest first.</summary>
public enum MiniMapSize
{
    VerySmall,
    Small,
    Large,
}
