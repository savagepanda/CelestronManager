using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using CelestronManager.Core.Astronomy;
using CelestronManager.Core.Catalog;
using static CelestronManager.Core.Astronomy.AstroMath;

namespace CelestronManager.App.Sky;

/// <summary>
/// Planetarium-style sky chart: stars, planets, the Moon and deep-sky objects drawn in a
/// stereographic projection of the observer's sky, with the telescope's pointing marked.
/// Drag to pan, mouse wheel to zoom, click an object to select it, double-click to centre.
/// </summary>
public sealed class SkyChart : FrameworkElement
{
    // --- dependency properties ---------------------------------------------------------------

    public static readonly DependencyProperty CatalogProperty = Register<ObjectCatalog?>(nameof(Catalog), null, Redraw.All, (c, _) => c.BuildCache());
    public static readonly DependencyProperty SiteProperty = Register<ObserverLocation?>(nameof(Site), null, Redraw.All);
    public static readonly DependencyProperty SelectedObjectProperty = Register<CelestialObject?>(nameof(SelectedObject), null, Redraw.Overlay);
    public static readonly DependencyProperty TelescopePositionProperty = Register<HorizontalCoordinates?>(nameof(TelescopePosition), null, Redraw.Overlay,
        (c, _) => c.OnTelescopeMoved());
    public static readonly DependencyProperty TimeOffsetHoursProperty = Register(nameof(TimeOffsetHours), 0.0, Redraw.All);
    public static readonly DependencyProperty ShowAltAzGridProperty = Register(nameof(ShowAltAzGrid), true, Redraw.All);
    public static readonly DependencyProperty ShowEquatorialGridProperty = Register(nameof(ShowEquatorialGrid), false, Redraw.All);
    public static readonly DependencyProperty ShowDeepSkyProperty = Register(nameof(ShowDeepSky), true, Redraw.All);
    public static readonly DependencyProperty ShowLabelsProperty = Register(nameof(ShowLabels), true, Redraw.All);
    public static readonly DependencyProperty FollowTelescopeProperty = Register(nameof(FollowTelescope), false, Redraw.All,
        (c, _) => c.OnTelescopeMoved());

    public ObjectCatalog? Catalog { get => (ObjectCatalog?)GetValue(CatalogProperty); set => SetValue(CatalogProperty, value); }
    public ObserverLocation? Site { get => (ObserverLocation?)GetValue(SiteProperty); set => SetValue(SiteProperty, value); }
    public CelestialObject? SelectedObject { get => (CelestialObject?)GetValue(SelectedObjectProperty); set => SetValue(SelectedObjectProperty, value); }
    public HorizontalCoordinates? TelescopePosition { get => (HorizontalCoordinates?)GetValue(TelescopePositionProperty); set => SetValue(TelescopePositionProperty, value); }

    /// <summary>Shows the sky this many hours from now (planning). The telescope marker is hidden unless 0.</summary>
    public double TimeOffsetHours { get => (double)GetValue(TimeOffsetHoursProperty); set => SetValue(TimeOffsetHoursProperty, value); }
    public bool ShowAltAzGrid { get => (bool)GetValue(ShowAltAzGridProperty); set => SetValue(ShowAltAzGridProperty, value); }
    public bool ShowEquatorialGrid { get => (bool)GetValue(ShowEquatorialGridProperty); set => SetValue(ShowEquatorialGridProperty, value); }
    public bool ShowDeepSky { get => (bool)GetValue(ShowDeepSkyProperty); set => SetValue(ShowDeepSkyProperty, value); }
    public bool ShowLabels { get => (bool)GetValue(ShowLabelsProperty); set => SetValue(ShowLabelsProperty, value); }
    public bool FollowTelescope { get => (bool)GetValue(FollowTelescopeProperty); set => SetValue(FollowTelescopeProperty, value); }

    /// <summary>Raised when the user clicks on an object.</summary>
    public event EventHandler<CelestialObject>? ObjectClicked;

    private enum Redraw { Overlay, All }

    private static DependencyProperty Register<T>(string name, T defaultValue, Redraw redraw, Action<SkyChart, T>? changed = null) =>
        DependencyProperty.Register(name, typeof(T), typeof(SkyChart), new FrameworkPropertyMetadata(defaultValue,
            // FollowTelescope is switched off by the chart itself when the user pans, so it binds two-way.
            name == nameof(FollowTelescope) ? FrameworkPropertyMetadataOptions.BindsTwoWayByDefault : FrameworkPropertyMetadataOptions.None,
            (d, e) =>
            {
                var chart = (SkyChart)d;
                changed?.Invoke(chart, (T)e.NewValue!);
                if (redraw == Redraw.All) chart.RenderSky();
                chart.RenderOverlay();
            }));

    // --- state --------------------------------------------------------------------------------

    private readonly VisualCollection _visuals;
    private readonly DrawingVisual _sky = new();
    private readonly DrawingVisual _overlay = new();
    private readonly StereographicView _view = new() { CenterAzDeg = 180, CenterAltDeg = 40, FovDeg = 120 };
    private readonly List<HitItem> _hits = [];
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(2) };
    private CachedObject[] _fixed = [];
    private SolarSystemObject[] _bodies = [];
    private Point? _mouse;
    private Point _dragStart;
    private double _dragAz, _dragAlt;
    private bool _dragging;

    private readonly record struct CachedObject(FixedObject Object, Vec3 Equatorial, double Magnitude, bool HasMagnitude, bool IsStar, string? MessierId, string? StarName);
    private readonly record struct HitItem(double X, double Y, double Radius, CelestialObject Object, double Magnitude);
    private readonly record struct LabelCandidate(string Text, double X, double Y, double Offset, Brush Brush, double Size, double Priority);

    public SkyChart()
    {
        _visuals = new VisualCollection(this) { _sky, _overlay };
        ClipToBounds = true;
        Focusable = false;
        Cursor = Cursors.Cross;
        _timer.Tick += (_, _) =>
        {
            if (!IsVisible) return;
            OnTelescopeMoved();
            RenderSky();
            RenderOverlay();
        };
        Loaded += (_, _) => _timer.Start();
        Unloaded += (_, _) => _timer.Stop();
        IsVisibleChanged += (_, _) => { if (IsVisible) { RenderSky(); RenderOverlay(); } };
    }

    protected override int VisualChildrenCount => _visuals.Count;
    protected override Visual GetVisualChild(int index) => _visuals[index];
    protected override HitTestResult HitTestCore(PointHitTestParameters p) => new PointHitTestResult(this, p.HitPoint);

    protected override void OnRenderSizeChanged(SizeChangedInfo sizeInfo)
    {
        base.OnRenderSizeChanged(sizeInfo);
        RenderSky();
        RenderOverlay();
    }

    private DateTime ChartTime => DateTime.UtcNow.AddHours(TimeOffsetHours);
    private bool ShowsNow => Math.Abs(TimeOffsetHours) < 1e-6;
    public double FieldOfViewDeg => _view.FovDeg;

    // --- view control -------------------------------------------------------------------------

    public void CenterOn(HorizontalCoordinates hz, double? fovDeg = null)
    {
        _view.CenterAzDeg = hz.AzDeg;
        _view.CenterAltDeg = Math.Clamp(hz.AltDeg, -30, 90);
        if (fovDeg is { } f) _view.FovDeg = f;
        RenderSky();
        RenderOverlay();
    }

    public void CenterOnSelected()
    {
        if (SelectedObject is { } o && Site is { } site)
            CenterOn(o.GetHorizontal(ChartTime, site), Math.Min(_view.FovDeg, 60));
    }

    public void CenterOnTelescope()
    {
        if (TelescopePosition is { } t) CenterOn(t, Math.Min(_view.FovDeg, 60));
    }

    public void ShowWholeSky() => CenterOn(new HorizontalCoordinates(90, 180), 200);

    public void ShowHorizon() => CenterOn(new HorizontalCoordinates(25, _view.CenterAltDeg > 80 ? 180 : _view.CenterAzDeg), 120);

    private void OnTelescopeMoved()
    {
        if (FollowTelescope && TelescopePosition is { } t && ShowsNow)
        {
            _view.CenterAzDeg = t.AzDeg;
            _view.CenterAltDeg = Math.Clamp(t.AltDeg, -30, 90);
            RenderSky();
        }
    }

    // --- caches -------------------------------------------------------------------------------

    private void BuildCache()
    {
        if (Catalog is null) { _fixed = []; _bodies = []; return; }
        var now = DateTime.UtcNow;
        _fixed = Catalog.Objects.OfType<FixedObject>().Select(o =>
        {
            bool isStar = o.Kind is ObjectKind.Star or ObjectKind.DoubleStar;
            string? messier = o.Aliases.FirstOrDefault(a => a.StartsWith("M ", StringComparison.Ordinal));
            string? starName = isStar && o.Name != o.Id && !o.Name.StartsWith("HR", StringComparison.Ordinal) ? o.Name : null;
            return new CachedObject(o, SkyVectors.FromEquatorial(Transforms.PrecessFromJ2000(o.J2000, now)),
                o.Magnitude ?? 99, o.Magnitude.HasValue, isStar, messier, starName);
        }).OrderByDescending(c => c.Magnitude).ToArray(); // faint first, so bright objects are drawn on top
        _bodies = Catalog.Objects.OfType<SolarSystemObject>().ToArray();
    }

    // --- brushes -------------------------------------------------------------------------------

    private static SolidColorBrush B(byte r, byte g, byte b, byte a = 255)
    {
        var brush = new SolidColorBrush(Color.FromArgb(a, r, g, b));
        brush.Freeze();
        return brush;
    }

    private static Pen P(Brush b, double thickness, DashStyle? dash = null)
    {
        var pen = new Pen(b, thickness) { DashStyle = dash ?? DashStyles.Solid };
        pen.Freeze();
        return pen;
    }

    private static readonly Brush GroundBrush = B(14, 20, 16, 235);
    private static readonly Pen HorizonPen = P(B(96, 120, 90), 1.6);
    private static readonly Pen AltAzPen = P(B(70, 110, 160, 70), 0.8);
    private static readonly Pen EqPen = P(B(70, 170, 170, 60), 0.8);
    private static readonly Pen EquatorPen = P(B(70, 170, 170, 120), 1.1);
    private static readonly Pen EclipticPen = P(B(220, 180, 80, 110), 1.1, DashStyles.Dash);
    private static readonly Brush CardinalBrush = B(230, 180, 90);
    private static readonly Brush StarBrush = B(235, 240, 255);
    private static readonly Brush StarLabelBrush = B(170, 185, 210);
    private static readonly Brush DsoLabelBrush = B(150, 170, 150);
    private static readonly Brush PlanetLabelBrush = B(240, 210, 150);
    private static readonly Pen GalaxyPen = P(B(235, 120, 110, 220), 1.1);
    private static readonly Pen ClusterPen = P(B(235, 215, 110, 220), 1.1, DashStyles.Dot);
    private static readonly Pen GlobularPen = P(B(235, 215, 110, 220), 1.1);
    private static readonly Pen NebulaPen = P(B(110, 220, 150, 220), 1.1);
    private static readonly Pen OtherPen = P(B(170, 170, 190, 180), 1.0);
    private static readonly Pen TelescopePen = P(B(255, 159, 67), 2);
    private static readonly Brush TelescopeBrush = B(255, 159, 67);
    private static readonly Pen SelectionPen = P(B(80, 230, 140), 2);
    private static readonly Brush SelectionBrush = B(80, 230, 140);
    private static readonly Brush HudBrush = B(200, 210, 225);
    private static readonly Brush HudBackground = B(10, 14, 22, 190);
    private static readonly Brush MoonDark = B(45, 48, 55);
    private static readonly Brush MoonLit = B(235, 230, 215);
    private static readonly Typeface UiFont = new("Segoe UI");
    private static readonly Typeface UiFontBold = new(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);

    private static readonly Dictionary<SolarSystemBody, Brush> BodyBrushes = new()
    {
        [SolarSystemBody.Sun] = B(255, 230, 120),
        [SolarSystemBody.Moon] = B(235, 230, 215),
        [SolarSystemBody.Mercury] = B(190, 175, 160),
        [SolarSystemBody.Venus] = B(255, 245, 210),
        [SolarSystemBody.Mars] = B(255, 120, 80),
        [SolarSystemBody.Jupiter] = B(240, 215, 170),
        [SolarSystemBody.Saturn] = B(235, 210, 140),
        [SolarSystemBody.Uranus] = B(160, 230, 235),
        [SolarSystemBody.Neptune] = B(130, 160, 255),
    };

    private static Color SkyColor(double sunAlt)
    {
        // Night -> astronomical -> nautical -> civil twilight -> (dimmed) daylight.
        (double alt, Color c)[] stops =
        [
            (-18, Color.FromRgb(4, 6, 13)),
            (-12, Color.FromRgb(8, 13, 30)),
            (-6, Color.FromRgb(16, 30, 62)),
            (0, Color.FromRgb(34, 58, 102)),
            (10, Color.FromRgb(46, 84, 140)),
        ];
        if (sunAlt <= stops[0].alt) return stops[0].c;
        for (int i = 1; i < stops.Length; i++)
        {
            if (sunAlt > stops[i].alt) continue;
            double t = (sunAlt - stops[i - 1].alt) / (stops[i].alt - stops[i - 1].alt);
            var a = stops[i - 1].c;
            var b = stops[i].c;
            return Color.FromRgb((byte)(a.R + (b.R - a.R) * t), (byte)(a.G + (b.G - a.G) * t), (byte)(a.B + (b.B - a.B) * t));
        }
        return stops[^1].c;
    }

    // --- rendering ----------------------------------------------------------------------------

    private double PixelsPerDip => VisualTreeHelper.GetDpi(this).PixelsPerDip;

    private FormattedText Text(string s, double size, Brush brush, bool bold = false) =>
        new(s, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, bold ? UiFontBold : UiFont, size, brush, PixelsPerDip);

    private void RenderSky()
    {
        _hits.Clear();
        double w = ActualWidth, h = ActualHeight;
        using var dc = _sky.RenderOpen();
        if (w < 20 || h < 20 || Site is not { } site || !IsVisible) return;

        _view.Width = w;
        _view.Height = h;
        _view.Update();
        var utc = ChartTime;
        var eqToHz = SkyVectors.EquatorialToHorizontal(site, utc);
        var cam = _view.Camera;
        var eqToCam = cam * eqToHz;
        double fov = _view.FovDeg;
        var labels = new List<LabelCandidate>();

        var sunEq = SolarSystem.Compute(SolarSystemBody.Sun, utc, site).EquatorialOfDate;
        double sunAlt = SkyVectors.ToHorizontal(eqToHz.Transform(SkyVectors.FromEquatorial(sunEq))).AltDeg;
        var bg = new SolidColorBrush(SkyColor(sunAlt));
        bg.Freeze();
        dc.DrawRectangle(bg, null, new Rect(0, 0, w, h));

        // Grids.
        if (ShowEquatorialGrid)
        {
            for (int dec = -75; dec <= 75; dec += 15)
                DrawCurve(dc, dec == 0 ? EquatorPen : EqPen, Enumerable.Range(0, 121).Select(i =>
                    eqToCam.Transform(SkyVectors.FromEquatorial(new EquatorialCoordinates(i * 0.2, dec)))));
            for (int ra = 0; ra < 24; ra++)
                DrawCurve(dc, EqPen, Enumerable.Range(0, 69).Select(i =>
                    eqToCam.Transform(SkyVectors.FromEquatorial(new EquatorialCoordinates(ra, -85 + i * 2.5)))));
            DrawCurve(dc, EclipticPen, Enumerable.Range(0, 181).Select(i => eqToCam.Transform(SkyVectors.EclipticPoint(i * 2))));
        }
        if (ShowAltAzGrid)
        {
            for (int alt = 15; alt < 90; alt += 15)
                DrawCurve(dc, AltAzPen, Enumerable.Range(0, 121).Select(i =>
                    cam.Transform(SkyVectors.FromHorizontal(new HorizontalCoordinates(alt, i * 3)))));
            for (int az = 0; az < 360; az += 30)
                DrawCurve(dc, AltAzPen, Enumerable.Range(0, 31).Select(i =>
                    cam.Transform(SkyVectors.FromHorizontal(new HorizontalCoordinates(i * 2.9, az)))));
        }

        // Fixed objects. Limits grow as you zoom in.
        double zoom = Math.Log2(90 / fov);
        double starLimit = 4.5 + 2.2 * zoom;
        double starLabelLimit = 1.6 + 1.8 * zoom;
        double dsoLimit = fov >= 90 ? -99 : 6.5 + 2.6 * zoom;
        double dsoLabelLimit = 4 + 2.6 * zoom;
        bool unknownMagDso = fov < 8;
        double margin = 20;
        foreach (var c in _fixed)
        {
            bool isMessier = c.MessierId is not null;
            if (c.IsStar)
            {
                if (!c.HasMagnitude || c.Magnitude > starLimit) continue;
            }
            else
            {
                if (!ShowDeepSky) continue;
                bool show = isMessier || (c.HasMagnitude ? c.Magnitude <= dsoLimit : unknownMagDso);
                if (!show) continue;
            }
            var v = eqToCam.Transform(c.Equatorial);
            if (!_view.ProjectCamera(v, out double x, out double y)) continue;
            if (x < -margin || y < -margin || x > w + margin || y > h + margin) continue;
            bool aboveHorizon = eqToHz.Transform(c.Equatorial).Z > 0;

            if (c.IsStar)
            {
                double r = Math.Clamp(0.7 + (starLimit - c.Magnitude) * 0.55, 0.6, 6.5);
                if (c.Magnitude < 1.0) dc.DrawEllipse(Halo, null, new Point(x, y), r * 3.2, r * 3.2);
                dc.DrawEllipse(StarBrush, null, new Point(x, y), r, r);
                _hits.Add(new HitItem(x, y, r, c.Object, c.Magnitude));
                if (aboveHorizon && c.StarName is not null && c.Magnitude <= starLabelLimit)
                    labels.Add(new LabelCandidate(c.StarName, x, y, r + 3, StarLabelBrush, 11.5, 10 - c.Magnitude));
            }
            else
            {
                double r = Math.Clamp(4 + zoom * 1.2, 3.5, 9);
                DrawDsoSymbol(dc, c.Object.Kind, x, y, r);
                _hits.Add(new HitItem(x, y, r, c.Object, c.Magnitude));
                if (aboveHorizon && (isMessier || c.Magnitude <= dsoLabelLimit))
                {
                    string text = isMessier ? c.MessierId! : c.Object.Id;
                    if (isMessier && fov < 40 && c.Object.Name != c.Object.Id && !c.Object.Name.StartsWith("M ", StringComparison.Ordinal))
                        text += " " + c.Object.Name;
                    labels.Add(new LabelCandidate(text, x, y, r + 2, DsoLabelBrush, 10.5, isMessier ? 6 : 2 - c.Magnitude * 0.1));
                }
            }
        }

        // Sun, Moon and planets.
        Point? sunScreen = null;
        Vec3 sunCam = eqToCam.Transform(SkyVectors.FromEquatorial(sunEq));
        if (_view.ProjectCamera(sunCam, out double sx, out double sy)) sunScreen = new Point(sx, sy);
        foreach (var body in _bodies)
        {
            var pos = SolarSystem.Compute(body.Body, utc, site);
            var v = eqToCam.Transform(SkyVectors.FromEquatorial(pos.EquatorialOfDate));
            if (!_view.ProjectCamera(v, out double x, out double y)) continue;
            if (x < -60 || y < -60 || x > w + 60 || y > h + 60) continue;
            double r;
            switch (body.Body)
            {
                case SolarSystemBody.Sun:
                    r = Math.Max(7, _view.Scale * 0.2666 * DegToRad);
                    dc.DrawEllipse(SunHalo, null, new Point(x, y), r * 3, r * 3);
                    dc.DrawEllipse(BodyBrushes[body.Body], null, new Point(x, y), r, r);
                    break;
                case SolarSystemBody.Moon:
                    r = Math.Max(7, _view.Scale * 0.259 * DegToRad);
                    DrawMoon(dc, new Point(x, y), r, pos.IlluminatedFraction, v, sunCam);
                    break;
                default:
                    r = Math.Clamp(2.6 + (1.5 - pos.Magnitude) * 0.7, 2.6, 6.5);
                    dc.DrawEllipse(BodyBrushes[body.Body], null, new Point(x, y), r, r);
                    if (body.Body == SolarSystemBody.Saturn)
                        dc.DrawEllipse(null, P(BodyBrushes[body.Body], 1), new Point(x, y), r * 2.1, r * 0.8);
                    break;
            }
            _hits.Add(new HitItem(x, y, r, body, pos.Magnitude - 10)); // planets win ties
            labels.Add(new LabelCandidate(body.Name, x, y, r + 3, PlanetLabelBrush, 12.5, 100));
        }

        DrawGround(dc, w, h);
        DrawCardinals(dc);
        if (ShowLabels) PlaceLabels(dc, labels, w, h);
    }

    private static readonly Brush Halo = MakeHalo(Color.FromArgb(90, 200, 215, 255));
    private static readonly Brush SunHalo = MakeHalo(Color.FromArgb(120, 255, 220, 120));

    private static Brush MakeHalo(Color c)
    {
        var b = new RadialGradientBrush(c, Color.FromArgb(0, c.R, c.G, c.B));
        b.Freeze();
        return b;
    }

    /// <summary>Draws a polyline through camera-space points, breaking it where it leaves the projection.</summary>
    private void DrawCurve(DrawingContext dc, Pen pen, IEnumerable<Vec3> points)
    {
        var geo = new StreamGeometry();
        double maxJump = Math.Max(_view.Width, _view.Height);
        using (var ctx = geo.Open())
        {
            bool open = false;
            Point last = default;
            foreach (var p in points)
            {
                if (!_view.ProjectCamera(p, out double x, out double y)) { open = false; continue; }
                var pt = new Point(x, y);
                if (open && (pt - last).Length > maxJump) open = false;
                if (!open) { ctx.BeginFigure(pt, false, false); open = true; }
                else ctx.LineTo(pt, true, false);
                last = pt;
            }
        }
        geo.Freeze();
        dc.DrawGeometry(null, pen, geo);
    }

    private void DrawGround(DrawingContext dc, double w, double h)
    {
        var screen = new RectangleGeometry(new Rect(-10, -10, w + 20, h + 20));
        Geometry ground;
        Geometry? horizonOutline;
        if (_view.HorizonCircle(out double lineY) is { } c)
        {
            var circle = new EllipseGeometry(new Point(c.Cx, c.Cy), c.Radius, c.Radius);
            ground = _view.CenterAltDeg > 0
                ? new CombinedGeometry(GeometryCombineMode.Exclude, screen, circle)
                : new CombinedGeometry(GeometryCombineMode.Intersect, screen, circle);
            horizonOutline = circle;
        }
        else
        {
            ground = new RectangleGeometry(new Rect(-10, lineY, w + 20, Math.Max(0, h - lineY + 10)));
            horizonOutline = new LineGeometry(new Point(-10, lineY), new Point(w + 10, lineY));
        }
        dc.DrawGeometry(GroundBrush, null, ground);
        dc.DrawGeometry(null, HorizonPen, horizonOutline);
    }

    private void DrawCardinals(DrawingContext dc)
    {
        string[] names = ["N", "NE", "E", "SE", "S", "SW", "W", "NW"];
        for (int i = 0; i < 8; i++)
        {
            if (!_view.Project(new HorizontalCoordinates(0, i * 45), out double x, out double y)) continue;
            bool main = i % 2 == 0;
            var ft = Text(names[i], main ? 17 : 12.5, CardinalBrush, bold: main);
            dc.DrawText(ft, new Point(x - ft.Width / 2, y + 4));
            dc.DrawLine(HorizonPen, new Point(x, y - 5), new Point(x, y + 3));
        }
    }

    private static void DrawDsoSymbol(DrawingContext dc, ObjectKind kind, double x, double y, double r)
    {
        var c = new Point(x, y);
        switch (kind)
        {
            case ObjectKind.Galaxy:
                dc.PushTransform(new RotateTransform(-30, x, y));
                dc.DrawEllipse(null, GalaxyPen, c, r * 1.25, r * 0.6);
                dc.Pop();
                break;
            case ObjectKind.OpenCluster:
            case ObjectKind.StarCloud:
                dc.DrawEllipse(null, ClusterPen, c, r, r);
                break;
            case ObjectKind.GlobularCluster:
                dc.DrawEllipse(null, GlobularPen, c, r, r);
                dc.DrawLine(GlobularPen, new Point(x - r, y), new Point(x + r, y));
                dc.DrawLine(GlobularPen, new Point(x, y - r), new Point(x, y + r));
                break;
            case ObjectKind.PlanetaryNebula:
                dc.DrawEllipse(null, NebulaPen, c, r * 0.6, r * 0.6);
                dc.DrawLine(NebulaPen, new Point(x - r, y), new Point(x - r * 0.6, y));
                dc.DrawLine(NebulaPen, new Point(x + r * 0.6, y), new Point(x + r, y));
                dc.DrawLine(NebulaPen, new Point(x, y - r), new Point(x, y - r * 0.6));
                dc.DrawLine(NebulaPen, new Point(x, y + r * 0.6), new Point(x, y + r));
                break;
            case ObjectKind.Nebula:
            case ObjectKind.SupernovaRemnant:
            case ObjectKind.DarkNebula:
                dc.DrawRectangle(null, NebulaPen, new Rect(x - r * 0.85, y - r * 0.85, r * 1.7, r * 1.7));
                break;
            case ObjectKind.ClusterNebula:
                dc.DrawRectangle(null, NebulaPen, new Rect(x - r * 0.85, y - r * 0.85, r * 1.7, r * 1.7));
                dc.DrawEllipse(null, ClusterPen, c, r * 0.6, r * 0.6);
                break;
            default:
                var g = new StreamGeometry();
                using (var ctx = g.Open())
                {
                    ctx.BeginFigure(new Point(x, y - r * 0.7), false, true);
                    ctx.PolyLineTo([new Point(x + r * 0.7, y), new Point(x, y + r * 0.7), new Point(x - r * 0.7, y)], true, false);
                }
                g.Freeze();
                dc.DrawGeometry(null, OtherPen, g);
                break;
        }
    }

    /// <summary>Draws the Moon's phase with the lit side facing the Sun.</summary>
    private void DrawMoon(DrawingContext dc, Point c, double r, double k, Vec3 moonCam, Vec3 sunCam)
    {
        dc.DrawEllipse(MoonDark, null, c, r, r);
        // Screen direction towards the Sun: project a point a little way from the Moon towards it.
        var toward = (moonCam + (sunCam - moonCam * moonCam.Dot(sunCam)).Normalized() * 0.01).Normalized();
        double angle = 0;
        if (_view.ProjectCamera(toward, out double tx, out double ty)) angle = Math.Atan2(ty - c.Y, tx - c.X) * RadToDeg;

        var half = new StreamGeometry();
        using (var ctx = half.Open())
        {
            ctx.BeginFigure(new Point(0, -r), true, true);
            ctx.ArcTo(new Point(0, r), new Size(r, r), 0, false, SweepDirection.Clockwise, true, false);
        }
        var terminator = new EllipseGeometry(new Point(0, 0), r * Math.Abs(2 * k - 1), r);
        var lit = new CombinedGeometry(k >= 0.5 ? GeometryCombineMode.Union : GeometryCombineMode.Exclude, half, terminator)
        {
            Transform = new TransformGroup { Children = { new RotateTransform(angle), new TranslateTransform(c.X, c.Y) } },
        };
        dc.DrawGeometry(MoonLit, null, lit);
    }

    private void PlaceLabels(DrawingContext dc, List<LabelCandidate> labels, double w, double h)
    {
        var placed = new List<Rect>();
        foreach (var l in labels.OrderByDescending(l => l.Priority).Take(250))
        {
            var ft = Text(l.Text, l.Size, l.Brush);
            var rect = new Rect(l.X + l.Offset, l.Y - ft.Height / 2 - 1, ft.Width, ft.Height);
            if (rect.Right > w || rect.Bottom > h || rect.Left < 0 || rect.Top < 0) continue;
            if (placed.Any(p => p.IntersectsWith(rect))) continue;
            placed.Add(rect);
            dc.DrawText(ft, rect.TopLeft);
        }
    }

    // --- overlay: telescope, selection, hover, HUD -----------------------------------------------

    private void RenderOverlay()
    {
        double w = ActualWidth, h = ActualHeight;
        using var dc = _overlay.RenderOpen();
        if (w < 20 || h < 20 || Site is not { } site || !IsVisible) return;
        var utc = ChartTime;

        if (SelectedObject is { } sel)
        {
            var hz = sel.GetHorizontal(utc, site);
            if (_view.Project(hz, out double x, out double y) && x > -40 && y > -40 && x < w + 40 && y < h + 40)
            {
                double r = 13, l = 5;
                foreach (var (dx, dy) in new[] { (-1, -1), (1, -1), (1, 1), (-1, 1) })
                {
                    var corner = new Point(x + dx * r, y + dy * r);
                    dc.DrawLine(SelectionPen, corner, new Point(corner.X - dx * l, corner.Y));
                    dc.DrawLine(SelectionPen, corner, new Point(corner.X, corner.Y - dy * l));
                }
                var ft = Text(sel.Name, 12.5, SelectionBrush, bold: true);
                dc.DrawText(ft, new Point(x - ft.Width / 2, y + r + 3));
            }
        }

        if (TelescopePosition is { } scope && ShowsNow) DrawTelescopeMarker(dc, scope, w, h);

        // Hover info.
        if (_mouse is { } m && !_dragging)
        {
            if (FindNearest(m, 10) is { } hit)
            {
                var hz = hit.Object.GetHorizontal(utc, site);
                double? mag = hit.Object.GetMagnitude(utc);
                string line2 = CelestialObject.KindLabel(hit.Object.Kind) + (mag is { } mm && mm < 30 ? $", mag {mm:0.0}" : "");
                string line3 = $"Alt {hz.AltDeg:0.0}°  Az {hz.AzDeg:0.0}° {HorizontalCoordinates.CompassPoint(hz.AzDeg)}";
                DrawInfoBox(dc, new Point(hit.X + 14, hit.Y + 10), w, h, hit.Object.DisplayName, line2, line3);
            }
        }

        // HUD: chart time, field of view, cursor position.
        var local = utc.ToLocalTime();
        string when = local.ToString("ddd d MMM  HH:mm", CultureInfo.CurrentCulture) +
                      (ShowsNow ? "  (now)" : $"  ({TimeOffsetHours:+0.##;-0.##} h)");
        var hud = Text($"{when}     Field {_view.FovDeg:0}°", 12, HudBrush);
        dc.DrawRoundedRectangle(HudBackground, null, new Rect(6, 6, hud.Width + 14, hud.Height + 8), 4, 4);
        dc.DrawText(hud, new Point(13, 10));
        if (_mouse is { } mp)
        {
            var hz = _view.Unproject(mp.X, mp.Y);
            var eq = Transforms.ToEquatorial(hz, site, utc);
            var cur = Text($"Alt {hz.AltDeg:0.0}°  Az {hz.AzDeg:0.0}°   RA {AstroMath.FormatHours(eq.RaHours)}  Dec {AstroMath.FormatDegrees(eq.DecDeg)}", 11.5, HudBrush);
            dc.DrawRoundedRectangle(HudBackground, null, new Rect(6, h - cur.Height - 14, cur.Width + 14, cur.Height + 8), 4, 4);
            dc.DrawText(cur, new Point(13, h - cur.Height - 10));
        }
    }

    private void DrawTelescopeMarker(DrawingContext dc, HorizontalCoordinates scope, double w, double h)
    {
        var camVec = _view.Camera.Transform(SkyVectors.FromHorizontal(scope));
        bool projected = _view.ProjectCamera(camVec, out double x, out double y);
        if (projected && x >= 0 && y >= 0 && x <= w && y <= h)
        {
            double r = 16;
            var c = new Point(x, y);
            dc.DrawEllipse(null, TelescopePen, c, r, r);
            dc.DrawEllipse(null, P(TelescopeBrush, 1), c, r * 0.35, r * 0.35);
            dc.DrawLine(TelescopePen, new Point(x - r - 8, y), new Point(x - r + 5, y));
            dc.DrawLine(TelescopePen, new Point(x + r - 5, y), new Point(x + r + 8, y));
            dc.DrawLine(TelescopePen, new Point(x, y - r - 8), new Point(x, y - r + 5));
            dc.DrawLine(TelescopePen, new Point(x, y + r - 5), new Point(x, y + r + 8));
            var ft = Text("Telescope", 11.5, TelescopeBrush, bold: true);
            dc.DrawText(ft, new Point(x + r + 4, y - r - ft.Height + 2));
            return;
        }
        // Off screen: an arrow at the edge pointing towards it.
        double dx = projected ? x - w / 2 : camVec.X, dy = projected ? y - h / 2 : -camVec.Y;
        double len = Math.Sqrt(dx * dx + dy * dy);
        if (len < 1e-9) return;
        dx /= len;
        dy /= len;
        double t = Math.Min((w / 2 - 22) / Math.Max(Math.Abs(dx), 1e-9), (h / 2 - 22) / Math.Max(Math.Abs(dy), 1e-9));
        var tip = new Point(w / 2 + dx * t, h / 2 + dy * t);
        var nx = -dy;
        var ny = dx;
        var arrow = new StreamGeometry();
        using (var ctx = arrow.Open())
        {
            ctx.BeginFigure(new Point(tip.X + dx * 10, tip.Y + dy * 10), true, true);
            ctx.PolyLineTo([new Point(tip.X - dx * 6 + nx * 8, tip.Y - dy * 6 + ny * 8), new Point(tip.X - dx * 6 - nx * 8, tip.Y - dy * 6 - ny * 8)], true, false);
        }
        arrow.Freeze();
        dc.DrawGeometry(TelescopeBrush, null, arrow);
        var label = Text("Telescope", 11, TelescopeBrush, bold: true);
        dc.DrawText(label, new Point(Math.Clamp(tip.X - label.Width / 2 - dx * 30, 4, w - label.Width - 4),
            Math.Clamp(tip.Y - label.Height / 2 - dy * 26, 4, h - label.Height - 4)));
    }

    private void DrawInfoBox(DrawingContext dc, Point at, double w, double h, params string[] lines)
    {
        var texts = lines.Select((l, i) => Text(l, i == 0 ? 12.5 : 11.5, HudBrush, bold: i == 0)).ToList();
        double bw = texts.Max(t => t.Width) + 16, bh = texts.Sum(t => t.Height) + 10;
        double x = Math.Min(at.X, w - bw - 4), y = Math.Min(at.Y, h - bh - 4);
        dc.DrawRoundedRectangle(HudBackground, P(B(90, 110, 140, 160), 1), new Rect(x, y, bw, bh), 5, 5);
        double ty = y + 5;
        foreach (var t in texts)
        {
            dc.DrawText(t, new Point(x + 8, ty));
            ty += t.Height;
        }
    }

    private HitItem? FindNearest(Point p, double tolerance)
    {
        HitItem? best = null;
        double bestScore = double.MaxValue;
        foreach (var hit in _hits)
        {
            double d = Math.Sqrt((hit.X - p.X) * (hit.X - p.X) + (hit.Y - p.Y) * (hit.Y - p.Y)) - hit.Radius;
            if (d > tolerance) continue;
            double score = Math.Max(d, 0) + hit.Magnitude * 0.4; // prefer brighter objects when close
            if (score < bestScore) { bestScore = score; best = hit; }
        }
        return best;
    }

    // --- mouse -----------------------------------------------------------------------------------

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        var p = e.GetPosition(this);
        if (e.ClickCount == 2)
        {
            FollowTelescope = false;
            CenterOn(_view.Unproject(p.X, p.Y));
            e.Handled = true;
            return;
        }
        _dragStart = p;
        _dragAz = _view.CenterAzDeg;
        _dragAlt = _view.CenterAltDeg;
        _dragging = false;
        CaptureMouse();
        e.Handled = true;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        var p = e.GetPosition(this);
        _mouse = p;
        if (IsMouseCaptured)
        {
            var d = p - _dragStart;
            if (!_dragging && d.Length > 4) { _dragging = true; FollowTelescope = false; }
            if (_dragging)
            {
                double degPerPixel = RadToDeg / _view.Scale;
                double cosAlt = Math.Max(CosD(_dragAlt), 0.25);
                _view.CenterAzDeg = Normalize360(_dragAz - d.X * degPerPixel / cosAlt);
                _view.CenterAltDeg = Math.Clamp(_dragAlt + d.Y * degPerPixel, -30, 90);
                RenderSky();
            }
        }
        RenderOverlay();
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        if (!IsMouseCaptured) return;
        ReleaseMouseCapture();
        if (!_dragging && FindNearest(e.GetPosition(this), 12) is { } hit)
            ObjectClicked?.Invoke(this, hit.Object);
        _dragging = false;
        RenderOverlay();
    }

    protected override void OnMouseLeave(MouseEventArgs e)
    {
        base.OnMouseLeave(e);
        _mouse = null;
        RenderOverlay();
    }

    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        base.OnMouseWheel(e);
        double oldFov = _view.FovDeg;
        double newFov = Math.Clamp(oldFov * (e.Delta > 0 ? 1 / 1.2 : 1.2), 1, 200);
        // Zoom towards the cursor (unless following the telescope).
        if (!FollowTelescope && e.Delta > 0)
        {
            var p = e.GetPosition(this);
            var target = _view.Unproject(p.X, p.Y);
            double t = 1 - newFov / oldFov;
            _view.CenterAzDeg = Normalize360(_view.CenterAzDeg + Normalize180(target.AzDeg - _view.CenterAzDeg) * t);
            _view.CenterAltDeg = Math.Clamp(_view.CenterAltDeg + (target.AltDeg - _view.CenterAltDeg) * t, -30, 90);
        }
        _view.FovDeg = newFov;
        RenderSky();
        RenderOverlay();
        e.Handled = true;
    }
}
