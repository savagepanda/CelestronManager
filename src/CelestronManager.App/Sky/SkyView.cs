using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Media3D;
using System.Windows.Threading;
using CelestronManager.Core.Astronomy;
using CelestronManager.Core.Catalog;
using CelestronManager.Core.Horizon;
using CelestronManager.Core.Weather;
using static CelestronManager.Core.Astronomy.AstroMath;

namespace CelestronManager.App.Sky;

/// <summary>
/// A 3D planetarium: you stand in a field behind the telescope and look at the sky. The sky
/// (stars, planets, Moon, deep-sky objects, grids) is drawn in true perspective behind a 3D
/// scene holding the ground and a model of the telescope, turned to where the mount points,
/// with a light beam out of the tube. Labels are drawn on top.
/// Drag to look around, wheel to zoom, Ctrl+wheel to move the camera nearer or further,
/// click an object to select it, double-click to look there, right-click for a menu (slew, align).
/// </summary>
public sealed class SkyView : Grid
{
    // --- dependency properties ---------------------------------------------------------------

    public static readonly DependencyProperty CatalogProperty = Register<ObjectCatalog?>(nameof(Catalog), null, (v, _) => v.BuildCache());
    public static readonly DependencyProperty SiteProperty = Register<ObserverLocation?>(nameof(Site), null, (v, _) => v.RebuildGuide());
    public static readonly DependencyProperty SelectedObjectProperty = Register<CelestialObject?>(nameof(SelectedObject), null, (v, _) => v.RebuildGuide());
    public static readonly DependencyProperty TelescopePositionProperty = Register<HorizontalCoordinates?>(nameof(TelescopePosition), null, (v, _) => v.RebuildBeam());
    public static readonly DependencyProperty IsSlewingProperty = Register(nameof(IsSlewing), false, (v, _) => v.RebuildBeam());
    public static readonly DependencyProperty TimeOffsetHoursProperty = Register(nameof(TimeOffsetHours), 0.0, (v, _) => v.RebuildGuide());
    public static readonly DependencyProperty ShowAltAzGridProperty = Register(nameof(ShowAltAzGrid), true);
    public static readonly DependencyProperty ShowEquatorialGridProperty = Register(nameof(ShowEquatorialGrid), false);
    public static readonly DependencyProperty ShowDeepSkyProperty = Register(nameof(ShowDeepSky), true);
    public static readonly DependencyProperty ShowLabelsProperty = Register(nameof(ShowLabels), true);
    public static readonly DependencyProperty ShowConstellationsProperty = Register(nameof(ShowConstellations), true);
    public static readonly DependencyProperty FollowTelescopeProperty = Register(nameof(FollowTelescope), false);
    public static readonly DependencyProperty WeatherProperty = Register<WeatherForecast?>(nameof(Weather), null);
    public static readonly DependencyProperty ShowWeatherProperty = Register(nameof(ShowWeather), true);
    public static readonly DependencyProperty HorizonProperty = Register<HorizonProfile?>(nameof(Horizon), null);

    public ObjectCatalog? Catalog { get => (ObjectCatalog?)GetValue(CatalogProperty); set => SetValue(CatalogProperty, value); }
    public ObserverLocation? Site { get => (ObserverLocation?)GetValue(SiteProperty); set => SetValue(SiteProperty, value); }
    public CelestialObject? SelectedObject { get => (CelestialObject?)GetValue(SelectedObjectProperty); set => SetValue(SelectedObjectProperty, value); }

    /// <summary>Where the telescope points; null when not connected (the model then shows its home position).</summary>
    public HorizontalCoordinates? TelescopePosition { get => (HorizontalCoordinates?)GetValue(TelescopePositionProperty); set => SetValue(TelescopePositionProperty, value); }
    public bool IsSlewing { get => (bool)GetValue(IsSlewingProperty); set => SetValue(IsSlewingProperty, value); }

    /// <summary>Shows the sky this many hours from now (planning).</summary>
    public double TimeOffsetHours { get => (double)GetValue(TimeOffsetHoursProperty); set => SetValue(TimeOffsetHoursProperty, value); }
    public bool ShowAltAzGrid { get => (bool)GetValue(ShowAltAzGridProperty); set => SetValue(ShowAltAzGridProperty, value); }
    public bool ShowEquatorialGrid { get => (bool)GetValue(ShowEquatorialGridProperty); set => SetValue(ShowEquatorialGridProperty, value); }
    public bool ShowDeepSky { get => (bool)GetValue(ShowDeepSkyProperty); set => SetValue(ShowDeepSkyProperty, value); }
    public bool ShowLabels { get => (bool)GetValue(ShowLabelsProperty); set => SetValue(ShowLabelsProperty, value); }

    /// <summary>Constellation stick figures, and their names when labels are on.</summary>
    public bool ShowConstellations { get => (bool)GetValue(ShowConstellationsProperty); set => SetValue(ShowConstellationsProperty, value); }

    /// <summary>Look where the telescope looks. Switched off when the user drags the view.</summary>
    public bool FollowTelescope { get => (bool)GetValue(FollowTelescopeProperty); set => SetValue(FollowTelescopeProperty, value); }

    /// <summary>The forecast; the sky shows the clouds, rain, snow and fog forecast for the time shown.</summary>
    public WeatherForecast? Weather { get => (WeatherForecast?)GetValue(WeatherProperty); set => SetValue(WeatherProperty, value); }
    public bool ShowWeather { get => (bool)GetValue(ShowWeatherProperty); set => SetValue(ShowWeatherProperty, value); }

    /// <summary>The local skyline (trees, roofs), drawn as a dark silhouette in front of the sky.</summary>
    public HorizonProfile? Horizon { get => (HorizonProfile?)GetValue(HorizonProperty); set => SetValue(HorizonProperty, value); }

    /// <summary>Raised when the user clicks on an object.</summary>
    public event EventHandler<CelestialObject>? ObjectClicked;

    /// <summary>Raised when the user right-clicks: on an object, or on empty sky (Object is null).</summary>
    public event EventHandler<SkyContextRequestedEventArgs>? SkyContextRequested;

    private static DependencyProperty Register<T>(string name, T defaultValue, Action<SkyView, T>? changed = null) =>
        DependencyProperty.Register(name, typeof(T), typeof(SkyView), new FrameworkPropertyMetadata(defaultValue,
            // FollowTelescope is switched off by the view itself when the user drags, so it binds two-way.
            name == nameof(FollowTelescope) ? FrameworkPropertyMetadataOptions.BindsTwoWayByDefault : FrameworkPropertyMetadataOptions.None,
            (d, e) =>
            {
                var view = (SkyView)d;
                changed?.Invoke(view, (T)e.NewValue!);
                view.Invalidate();
            }));

    // --- layers and scene ---------------------------------------------------------------------

    private readonly DrawingLayer _back = new();
    private readonly DrawingLayer _front = new();
    private readonly DrawingLayer _precipitation = new();
    private readonly Viewport3D _viewport = new() { IsHitTestVisible = false, ClipToBounds = true };
    private readonly PerspectiveCamera _camera3D = new() { NearPlaneDistance = 0.05 };
    private readonly SkyCamera _cam = new();
    private readonly AxisAngleRotation3D _azRotation = new(new Vector3D(0, 1, 0), 0);
    private readonly AxisAngleRotation3D _altRotation = new(new Vector3D(1, 0, 0), 0);
    private readonly Model3DGroup _beam = new();
    private readonly Model3DGroup _guide = new();
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(2) };

    // --- view state ---------------------------------------------------------------------------

    private double _viewAz = 180, _viewAlt = 6, _fov = 90, _distance = 5;
    private double _shownAz, _shownAlt;
    private bool _dirty = true, _frontDirty = true, _rendering;
    private TimeSpan _lastFrame;
    private Point? _mouse;
    private Point _dragStart;
    private double _dragAz, _dragAlt;
    private bool _dragging;

    private CachedObject[] _fixed = [];
    private SolarSystemObject[] _bodies = [];
    private Vec3[][]? _constellationLines;
    private (string Name, Vec3 At)[] _constellationLabels = [];
    private readonly List<HitItem> _hits = [];
    private readonly List<LabelCandidate> _labels = [];
    private Point? _telescopeScreen, _selectedScreen;
    private WeatherSample? _shownWeather;
    private Color _fogColor;

    private readonly record struct CachedObject(FixedObject Object, Vec3 Equatorial, double Magnitude, bool HasMagnitude, bool IsStar, string? MessierId, string? StarName);
    private readonly record struct HitItem(double X, double Y, double Radius, CelestialObject Object, double Magnitude);
    private readonly record struct LabelCandidate(string Text, double X, double Y, double Offset, Brush Brush, double Size, double Priority, bool Centred = false);

    public SkyView()
    {
        Background = Brushes.Transparent; // receives the mouse; the sky layer paints the background
        ClipToBounds = true;
        Cursor = Cursors.Cross;
        _viewport.Camera = _camera3D;
        _viewport.Children.Add(new ModelVisual3D { Content = BuildScene() });
        Children.Add(_back);
        Children.Add(_viewport);
        Children.Add(_precipitation);
        Children.Add(_front);

        _timer.Tick += (_, _) => { RebuildGuide(); Invalidate(); };
        Loaded += (_, _) => { _timer.Start(); UpdateRenderingHook(); };
        Unloaded += (_, _) => { _timer.Stop(); StopRendering(); };
        IsVisibleChanged += (_, _) => UpdateRenderingHook();
        SizeChanged += (_, _) => Invalidate();
    }

    private DateTime ChartTime => DateTime.UtcNow.AddHours(TimeOffsetHours);
    private WeatherSample? WeatherAt(DateTime utc) => ShowWeather ? Weather?.At(utc) : null;
    private void Invalidate() => _dirty = _frontDirty = true;

    private Model3DGroup BuildScene()
    {
        var world = new Model3DGroup();
        world.Children.Add(new AmbientLight(Color.FromRgb(70, 76, 92)));
        world.Children.Add(new DirectionalLight(Color.FromRgb(215, 218, 230), new Vector3D(-0.45, -1, -0.55)));
        world.Children.Add(new DirectionalLight(Color.FromRgb(80, 90, 115), new Vector3D(0.7, -0.25, 0.6)));
        world.Children.Add(TelescopeModel.BuildGround());
        world.Children.Add(TelescopeModel.BuildTripod());

        // Azimuth turns the fork; altitude tilts the tube about the pivot. Az angle is negated
        // because azimuth runs clockwise seen from above (north -> east).
        var azGroup = new Model3DGroup { Transform = new RotateTransform3D(_azRotation) };
        azGroup.Children.Add(TelescopeModel.BuildFork());
        var altGroup = new Model3DGroup { Transform = new RotateTransform3D(_altRotation, TelescopeModel.Pivot) };
        altGroup.Children.Add(TelescopeModel.BuildTube());
        azGroup.Children.Add(altGroup);
        world.Children.Add(azGroup);

        // Additive (glowing) items last.
        world.Children.Add(_guide);
        var beamHolder = new Model3DGroup
        {
            Transform = new Transform3DGroup { Children = { new RotateTransform3D(_altRotation, TelescopeModel.Pivot), new RotateTransform3D(_azRotation) } },
        };
        beamHolder.Children.Add(_beam);
        world.Children.Add(beamHolder);
        return world;
    }

    private void RebuildBeam()
    {
        _beam.Children.Clear();
        if (TelescopePosition is not null)
            _beam.Children.Add(TelescopeModel.BuildBeam(IsSlewing ? Color.FromRgb(255, 205, 100) : Color.FromRgb(255, 150, 50)));
    }

    /// <summary>A dashed green line from the telescope towards the selected object.</summary>
    private void RebuildGuide()
    {
        _guide.Children.Clear();
        if (SelectedObject is not { } target || Site is not { } site) return;
        var hz = target.GetHorizontal(ChartTime, site);
        if (hz.AltDeg < 0) return;
        var dir = SkyCamera.ToScene(hz);
        var mesh = new MeshBuilder();
        for (double t = 0.4; t < 3.5; t += 0.3)
            mesh.AddCylinder(TelescopeModel.Pivot + dir * t, TelescopeModel.Pivot + dir * (t + 0.15), 0.007, 6, caps: false);
        _guide.Children.Add(MeshBuilder.Model(mesh, MeshBuilder.Unlit(Color.FromRgb(70, 210, 125))));
    }

    // --- caches ---------------------------------------------------------------------------------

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

    /// <summary>
    /// Constellation lines as unit vectors (equator of date), with points every couple of degrees so
    /// that a line that runs behind the camera is cut where it leaves the view rather than dropped.
    /// </summary>
    private void BuildConstellationCache()
    {
        var now = DateTime.UtcNow;
        Vec3 V(EquatorialCoordinates eq) => SkyVectors.FromEquatorial(Transforms.PrecessFromJ2000(eq, now));
        var lines = new List<Vec3[]>();
        foreach (var figure in Constellations.All)
        {
            foreach (var strip in figure.Lines)
            {
                var points = new List<Vec3> { V(strip[0]) };
                for (int i = 1; i < strip.Count; i++)
                {
                    Vec3 a = points[^1], b = V(strip[i]);
                    double angle = Math.Acos(Math.Clamp(a.Dot(b), -1, 1)) * RadToDeg;
                    int steps = Math.Max(1, (int)Math.Ceiling(angle / 2));
                    for (int k = 1; k <= steps; k++)
                        points.Add((a * (1 - (double)k / steps) + b * ((double)k / steps)).Normalized());
                }
                lines.Add([.. points]);
            }
        }
        _constellationLines = [.. lines];
        _constellationLabels = Constellations.All
            .SelectMany(f => f.Labels)
            .Select(l => (l.Name.ToUpperInvariant(), V(l.Position)))
            .ToArray();
    }

    // --- view control -------------------------------------------------------------------------

    public void LookAt(HorizontalCoordinates hz, double? maxFov = null)
    {
        _viewAz = Normalize360(hz.AzDeg);
        _viewAlt = Math.Clamp(hz.AltDeg, -10, 89.5);
        if (maxFov is { } f) _fov = Math.Min(_fov, f);
        Invalidate();
    }

    /// <summary>Looks at an object where it is at the time shown.</summary>
    public void LookAtObject(CelestialObject obj)
    {
        if (Site is { } site) LookAt(obj.GetHorizontal(ChartTime, site), 50);
    }

    public void ResetCamera()
    {
        _fov = 90;
        _distance = 5;
        Invalidate();
    }

    // --- frame loop -------------------------------------------------------------------------------

    private void UpdateRenderingHook()
    {
        if (IsVisible && IsLoaded) StartRendering();
        else StopRendering();
    }

    private void StartRendering()
    {
        if (_rendering) return;
        _rendering = true;
        _lastFrame = default;
        RebuildGuide();
        Invalidate();
        CompositionTarget.Rendering += OnRendering;
    }

    private void StopRendering()
    {
        if (!_rendering) return;
        _rendering = false;
        CompositionTarget.Rendering -= OnRendering;
    }

    private void OnRendering(object? sender, EventArgs e)
    {
        var t = ((RenderingEventArgs)e).RenderingTime;
        if (t == _lastFrame) return;
        double dt = _lastFrame == default ? 10 : Math.Min((t - _lastFrame).TotalSeconds, 1);
        _lastFrame = t;

        // Ease the telescope towards the reported position; the mount is polled once a second.
        var target = TelescopePosition ?? new HorizontalCoordinates(0, 0);
        double k = 1 - Math.Exp(-dt * 3.5);
        double dAz = Normalize180(target.AzDeg - _shownAz), dAlt = target.AltDeg - _shownAlt;
        if (Math.Abs(dAz) > 1e-4 || Math.Abs(dAlt) > 1e-4)
        {
            _shownAz = Normalize360(_shownAz + dAz * k);
            _shownAlt += dAlt * k;
            _azRotation.Angle = -_shownAz;
            _altRotation.Angle = _shownAlt;
            Invalidate();
        }
        if (FollowTelescope && TelescopePosition is not null)
        {
            double alt = FollowAltitude(_shownAlt);
            if (Math.Abs(Normalize180(_viewAz - _shownAz)) > 1e-4 || Math.Abs(_viewAlt - alt) > 1e-4)
            {
                _viewAz = _shownAz;
                _viewAlt = alt;
                Invalidate();
            }
        }

        bool weatherDirty = _dirty;
        if (_dirty)
        {
            _dirty = false;
            UpdateCamera();
            RenderBack();
        }
        if (weatherDirty || WeatherPainter.IsAnimated(_shownWeather))
            RenderPrecipitation(t.TotalSeconds);
        if (_frontDirty)
        {
            _frontDirty = false;
            RenderFront();
        }
    }

    /// <summary>
    /// Viewing altitude when following the telescope: look at its target, but tilt down if that
    /// keeps the telescope itself in the picture too. When zoomed in, the target is centred.
    /// </summary>
    private double FollowAltitude(double targetAlt)
    {
        double aspect = Math.Max(ActualHeight, 1) / Math.Max(ActualWidth, 1);
        double halfVertical = Math.Atan(TanD(_fov / 2) * aspect) * RadToDeg;
        double telescopeAlt = -Math.Atan(0.15) * RadToDeg; // the pivot as seen from the camera (camera height is 0.15 x distance)
        double highest = telescopeAlt + halfVertical - 11; // keeps the telescope inside the bottom edge
        double lowest = targetAlt - halfVertical + 4;     // keeps the target inside the top edge
        double alt = highest >= lowest ? Math.Min(targetAlt, highest) : targetAlt;
        return Math.Clamp(alt, -10, 89.5);
    }

    /// <summary>
    /// Third-person camera: it looks in the view direction from a point behind and a little above
    /// the telescope, so the telescope sits in the lower part of the picture with the sky beyond.
    /// </summary>
    private void UpdateCamera()
    {
        double w = Math.Max(ActualWidth, 1), h = Math.Max(ActualHeight, 1);
        var look = SkyCamera.ToScene(new HorizontalCoordinates(_viewAlt, _viewAz));
        // Stand behind the telescope and a little to one side (a three-quarter view), above the tube,
        // so the telescope stands in the lower part of the picture with the sky beyond it.
        double behindAz = _viewAz + 22;
        var back = new Vector3D(-SinD(behindAz), 0, CosD(behindAz));
        var position = TelescopeModel.Pivot + back * _distance + new Vector3D(0, 0.15 * _distance, 0);

        _cam.Set(position, look, _fov, w, h);
        _camera3D.Position = position;
        _camera3D.LookDirection = look;
        _camera3D.UpDirection = new Vector3D(0, 1, 0);
        _camera3D.FieldOfView = _fov;
    }

    // --- brushes ---------------------------------------------------------------------------------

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

    private static Brush MakeHalo(Color c)
    {
        var b = new RadialGradientBrush(c, Color.FromArgb(0, c.R, c.G, c.B));
        b.Freeze();
        return b;
    }

    private static readonly Pen HorizonPen = P(B(96, 120, 90), 1.4);
    private static readonly Pen AltAzPen = P(B(70, 110, 160, 70), 0.8);
    private static readonly Pen EqPen = P(B(70, 170, 170, 60), 0.8);
    private static readonly Pen EquatorPen = P(B(70, 170, 170, 120), 1.1);
    private static readonly Pen EclipticPen = P(B(220, 180, 80, 110), 1.1, DashStyles.Dash);
    private static readonly Pen ConstellationPen = P(B(120, 150, 215, 95), 1.0);
    private static readonly Brush ConstellationLabelBrush = B(130, 155, 210, 165);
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
    private static readonly Pen TelescopeThinPen = P(B(255, 159, 67), 1);
    private static readonly Brush TelescopeBrush = B(255, 159, 67);
    private static readonly Pen SelectionPen = P(B(80, 230, 140), 2);
    private static readonly Brush SelectionBrush = B(80, 230, 140);
    private static readonly Brush HudBrush = B(200, 210, 225);
    private static readonly Brush HudBackground = B(10, 14, 22, 190);
    private static readonly Pen InfoBorder = P(B(90, 110, 140, 160), 1);
    private static readonly Brush MoonDark = B(45, 48, 55);
    private static readonly Brush MoonLit = B(235, 230, 215);
    private static readonly Brush Halo = MakeHalo(Color.FromArgb(90, 200, 215, 255));
    private static readonly Brush SunHalo = MakeHalo(Color.FromArgb(120, 255, 220, 120));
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

    private double PixelsPerDip => VisualTreeHelper.GetDpi(this).PixelsPerDip;

    private FormattedText Text(string s, double size, Brush brush, bool bold = false) =>
        new(s, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, bold ? UiFontBold : UiFont, size, brush, PixelsPerDip);

    // --- back layer: the sky, behind the 3D ground and telescope ----------------------------------

    private void RenderBack()
    {
        _hits.Clear();
        _labels.Clear();
        _telescopeScreen = _selectedScreen = null;
        double w = ActualWidth, h = ActualHeight;
        using var dc = _back.Open();
        if (w < 20 || h < 20 || Site is not { } site) return;

        var utc = ChartTime;
        var eqToHz = SkyVectors.EquatorialToHorizontal(site, utc);
        double fov = _fov;
        double zoom = Math.Log2(60 / fov);
        double pxPerDeg = _cam.Focal * DegToRad;

        var sunEq = SolarSystem.Compute(SolarSystemBody.Sun, utc, site).EquatorialOfDate;
        var sunHz = eqToHz.Transform(SkyVectors.FromEquatorial(sunEq));
        double sunAlt = AsinD(sunHz.Z);
        var skyColor = SkyColor(sunAlt);
        var wx = _shownWeather = WeatherAt(utc);
        if (wx is not null)
        {
            // An overcast sky is greyer.
            byte grey = (byte)((skyColor.R + skyColor.G + skyColor.B) / 3 + 6);
            skyColor = WeatherPainter.Lerp(skyColor, Color.FromRgb(grey, grey, (byte)Math.Min(255, grey + 6)), WeatherPainter.Cover(wx) * 0.6);
        }
        var bg = new SolidColorBrush(skyColor);
        bg.Freeze();
        dc.DrawRectangle(bg, null, new Rect(0, 0, w, h));
        DrawHorizonGlow(dc, skyColor, w, h);

        // Grids.
        if (ShowEquatorialGrid)
        {
            Vector3D Eq(double raH, double dec) => SkyCamera.ToScene(eqToHz.Transform(SkyVectors.FromEquatorial(new EquatorialCoordinates(raH, dec))));
            for (int dec = -75; dec <= 75; dec += 15)
                DrawCurve(dc, dec == 0 ? EquatorPen : EqPen, Enumerable.Range(0, 145).Select(i => Eq(i / 6.0, dec)));
            for (int ra = 0; ra < 24; ra++)
                DrawCurve(dc, EqPen, Enumerable.Range(0, 69).Select(i => Eq(ra, -85 + i * 2.5)));
            DrawCurve(dc, EclipticPen, Enumerable.Range(0, 181).Select(i => SkyCamera.ToScene(eqToHz.Transform(SkyVectors.EclipticPoint(i * 2)))));
        }
        if (ShowAltAzGrid)
        {
            for (int alt = 15; alt < 90; alt += 15)
                DrawCurve(dc, AltAzPen, Enumerable.Range(0, 145).Select(i => SkyCamera.ToScene(new HorizontalCoordinates(alt, i * 2.5))));
            for (int az = 0; az < 360; az += 30)
                DrawCurve(dc, AltAzPen, Enumerable.Range(0, 31).Select(i => SkyCamera.ToScene(new HorizontalCoordinates(i * 2.9, az))));
        }
        if (ShowConstellations)
        {
            if (_constellationLines is null) BuildConstellationCache();
            foreach (var line in _constellationLines!)
                DrawCurve(dc, ConstellationPen, line.Select(v => SkyCamera.ToScene(eqToHz.Transform(v))));
            if (fov >= 12)
            {
                foreach (var (name, at) in _constellationLabels)
                {
                    var hz = eqToHz.Transform(at);
                    if (hz.Z < 0.03 || !_cam.ProjectDirection(SkyCamera.ToScene(hz), out var p)) continue;
                    if (p.X < 0 || p.Y < 0 || p.X > w || p.Y > h) continue;
                    _labels.Add(new LabelCandidate(name, p.X, p.Y, 0, ConstellationLabelBrush, 10.5, 1, Centred: true));
                }
            }
        }
        DrawCurve(dc, HorizonPen, Enumerable.Range(0, 181).Select(i => SkyCamera.ToScene(new HorizontalCoordinates(0, i * 2))));

        // Stars and deep-sky objects. Fainter objects appear as you zoom in.
        // Haze and thin high cloud make everything fainter.
        double extinction = wx is null ? 0 : WeatherPainter.Extinction(wx);
        double starLimit = 4.8 + 2.2 * zoom - extinction;
        double starLabelLimit = 2.6 + 1.8 * zoom;
        double dsoLimit = 7.0 + 2.6 * zoom - extinction * 1.3;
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
            else if (!ShowDeepSky || !(isMessier || (c.HasMagnitude ? c.Magnitude <= dsoLimit : unknownMagDso)))
            {
                continue;
            }
            var hz = eqToHz.Transform(c.Equatorial);
            if (hz.Z < -0.01) continue; // below the horizon: hidden by the ground anyway
            if (!_cam.ProjectDirection(SkyCamera.ToScene(hz), out var p)) continue;
            if (p.X < -margin || p.Y < -margin || p.X > w + margin || p.Y > h + margin) continue;

            if (c.IsStar)
            {
                double r = Math.Clamp(0.7 + (starLimit - c.Magnitude) * 0.55, 0.6, 6.5);
                if (c.Magnitude < 1.0) dc.DrawEllipse(Halo, null, p, r * 3.2, r * 3.2);
                dc.DrawEllipse(StarBrush, null, p, r, r);
                _hits.Add(new HitItem(p.X, p.Y, r, c.Object, c.Magnitude));
                if (c.StarName is not null && c.Magnitude <= starLabelLimit)
                    _labels.Add(new LabelCandidate(c.StarName, p.X, p.Y, r + 3, StarLabelBrush, 11.5, 10 - c.Magnitude));
            }
            else
            {
                double r = Math.Clamp(4 + zoom * 1.2, 3.5, 9);
                DrawDsoSymbol(dc, c.Object.Kind, p.X, p.Y, r);
                _hits.Add(new HitItem(p.X, p.Y, r, c.Object, c.Magnitude));
                if (isMessier || c.Magnitude <= dsoLabelLimit)
                {
                    string text = isMessier ? c.MessierId! : c.Object.Id;
                    if (isMessier && fov < 30 && c.Object.Name != c.Object.Id && !c.Object.Name.StartsWith("M ", StringComparison.Ordinal))
                        text += " " + c.Object.Name;
                    _labels.Add(new LabelCandidate(text, p.X, p.Y, r + 2, DsoLabelBrush, 10.5, isMessier ? 6 : 2 - c.Magnitude * 0.1));
                }
            }
        }

        // Sun, Moon and planets.
        var sunDir = SkyCamera.ToScene(sunHz);
        double moonLight = 0;
        var glows = new List<(Point At, double Radius, Color Color, double Strength)>();
        foreach (var body in _bodies)
        {
            var pos = SolarSystem.Compute(body.Body, utc, site);
            var hz = eqToHz.Transform(SkyVectors.FromEquatorial(pos.EquatorialOfDate));
            if (body.Body == SolarSystemBody.Moon && hz.Z > 0) moonLight = pos.IlluminatedFraction * Math.Clamp(hz.Z * 4, 0, 1);
            if (hz.Z < -0.02) continue;
            var dir = SkyCamera.ToScene(hz);
            if (!_cam.ProjectDirection(dir, out var p)) continue;
            if (p.X < -80 || p.Y < -80 || p.X > w + 80 || p.Y > h + 80) continue;
            double r;
            switch (body.Body)
            {
                case SolarSystemBody.Sun:
                    r = Math.Max(7, pxPerDeg * 0.2666);
                    dc.DrawEllipse(SunHalo, null, p, r * 3.5, r * 3.5);
                    dc.DrawEllipse(BodyBrushes[body.Body], null, p, r, r);
                    glows.Add((p, Math.Max(60, pxPerDeg * 14), Color.FromRgb(255, 245, 225), 0.75));
                    break;
                case SolarSystemBody.Moon:
                    r = Math.Max(7, pxPerDeg * 0.259);
                    DrawMoon(dc, p, r, pos.IlluminatedFraction, dir, sunDir);
                    glows.Add((p, Math.Max(45, pxPerDeg * 9), Color.FromRgb(225, 228, 235), 0.55 * pos.IlluminatedFraction));
                    break;
                default:
                    r = Math.Clamp(2.6 + (1.5 - pos.Magnitude) * 0.7, 2.6, 6.5);
                    if (pos.Magnitude < -1) dc.DrawEllipse(Halo, null, p, r * 2.6, r * 2.6);
                    dc.DrawEllipse(BodyBrushes[body.Body], null, p, r, r);
                    if (body.Body == SolarSystemBody.Saturn)
                        dc.DrawEllipse(null, P(BodyBrushes[body.Body], 1), p, r * 2.1, r * 0.8);
                    break;
            }
            _hits.Add(new HitItem(p.X, p.Y, r, body, pos.Magnitude - 10)); // planets win ties
            _labels.Add(new LabelCandidate(body.Name, p.X, p.Y, r + 3, PlanetLabelBrush, 12.5, 100));
        }

        // Clouds over the sky. The Sun and Moon light up the clouds in front of them.
        if (wx is not null)
        {
            var light = new WeatherPainter.Lighting(skyColor, sunAlt, moonLight);
            WeatherPainter.DrawClouds(dc, _cam, wx, Weather!.DriftKm(utc), light, w, h);
            double cover = WeatherPainter.Cover(wx);
            foreach (var g in glows)
            {
                if (cover < 0.05) break;
                var halo = MakeHalo(Color.FromArgb((byte)(255 * Math.Min(1, g.Strength * cover)), g.Color.R, g.Color.G, g.Color.B));
                dc.DrawEllipse(halo, null, g.At, g.Radius, g.Radius);
            }
            _fogColor = WeatherPainter.OvercastColor(light, wx);
        }

        if (Horizon is { IsEmpty: false } skyline) DrawSkyline(dc, skyline, skyColor);

        // Selected object.
        if (SelectedObject is { } sel)
        {
            var dir = SkyCamera.ToScene(sel.GetHorizontal(utc, site));
            if (_cam.ProjectDirection(dir, out var p) && p.X > -40 && p.Y > -40 && p.X < w + 40 && p.Y < h + 40)
            {
                double r = 13, l = 5;
                foreach (var (dx, dy) in new[] { (-1, -1), (1, -1), (1, 1), (-1, 1) })
                {
                    var corner = new Point(p.X + dx * r, p.Y + dy * r);
                    dc.DrawLine(SelectionPen, corner, new Point(corner.X - dx * l, corner.Y));
                    dc.DrawLine(SelectionPen, corner, new Point(corner.X, corner.Y - dy * l));
                }
                _selectedScreen = p;
            }
        }

        // Where the telescope points: the end of the beam, at the model's (smoothed) direction.
        if (TelescopePosition is not null)
        {
            var dir = SkyCamera.ToScene(new HorizontalCoordinates(_shownAlt, _shownAz));
            if (_cam.ProjectDirection(dir, out var p) && p.X > -40 && p.Y > -40 && p.X < w + 40 && p.Y < h + 40)
            {
                double r = Math.Max(16, pxPerDeg * 1.0);
                dc.DrawEllipse(null, TelescopePen, p, r, r);
                dc.DrawEllipse(null, TelescopeThinPen, p, r * 0.3, r * 0.3);
                foreach (var (dx, dy) in new[] { (1, 0), (-1, 0), (0, 1), (0, -1) })
                    dc.DrawLine(TelescopePen, new Point(p.X + dx * (r - 5), p.Y + dy * (r - 5)), new Point(p.X + dx * (r + 8), p.Y + dy * (r + 8)));
                _telescopeScreen = new Point(p.X + r, p.Y - r);
            }
        }
    }

    /// <summary>
    /// The skyline as a dark silhouette in front of the sky (and the stars behind it). Each run of
    /// directions in front of the camera becomes one shape: along the top of the skyline, then back
    /// along a line just below the horizon, which the 3D ground covers.
    /// </summary>
    private void DrawSkyline(DrawingContext dc, HorizonProfile skyline, Color sky)
    {
        var fill = new SolidColorBrush(Color.FromRgb((byte)(sky.R * 0.25 + 4), (byte)(sky.G * 0.25 + 7), (byte)(sky.B * 0.22 + 5)));
        fill.Freeze();
        var edge = P(B((byte)Math.Min(255, sky.R * 0.5 + 18), (byte)Math.Min(255, sky.G * 0.5 + 24), (byte)Math.Min(255, sky.B * 0.45 + 20)), 1);
        double limit = (ActualWidth + ActualHeight) * 20;
        bool Project(double alt, double az, out Point p) =>
            _cam.ProjectDirection(SkyCamera.ToScene(new HorizontalCoordinates(alt, az)), out p) && Math.Abs(p.X) < limit && Math.Abs(p.Y) < limit;

        var shape = new StreamGeometry();
        var line = new StreamGeometry();
        using (var shapes = shape.Open())
        using (var lines = line.Open())
        {
            var top = new List<Point>();
            var bottom = new List<Point>();
            void Flush()
            {
                if (top.Count >= 2)
                {
                    shapes.BeginFigure(top[0], true, true);
                    shapes.PolyLineTo(top.Skip(1).Concat(Enumerable.Reverse(bottom)).ToList(), false, true);
                    lines.BeginFigure(top[0], false, false);
                    lines.PolyLineTo(top.Skip(1).ToList(), true, true);
                }
                top.Clear();
                bottom.Clear();
            }
            const double step = 0.5;
            for (double az = 0; az <= 360; az += step)
            {
                double alt = skyline.AltitudeAt(az);
                if (Project(alt, az, out var t) && Project(-2, az, out var b))
                {
                    top.Add(t);
                    bottom.Add(b);
                }
                else
                {
                    Flush();
                }
            }
            Flush();
        }
        shape.Freeze();
        line.Freeze();
        dc.DrawGeometry(fill, null, shape);
        dc.DrawGeometry(null, edge, line);
    }

    /// <summary>A soft glow above the horizon, which is a straight line in a perspective view.</summary>
    private void DrawHorizonGlow(DrawingContext dc, Color sky, double w, double h)
    {
        if (!_cam.ProjectDirection(SkyCamera.ToScene(new HorizontalCoordinates(0, _viewAz)), out var a) ||
            !_cam.ProjectDirection(SkyCamera.ToScene(new HorizontalCoordinates(0, _viewAz + 40)), out var b) ||
            !_cam.ProjectDirection(SkyCamera.ToScene(new HorizontalCoordinates(8, _viewAz)), out var above))
            return;
        var along = b - a;
        if (along.Length < 1e-6) return;
        along.Normalize();
        var normal = new Vector(-along.Y, along.X);
        if (Vector.Multiply(above - a, normal) < 0) normal = -normal;
        double height = Math.Clamp((above - a).Length * 1.3, 40, 400);
        double far = (w + h) * 4;
        var glow = Color.FromArgb(150, (byte)Math.Min(255, sky.R + 30), (byte)Math.Min(255, sky.G + 38), (byte)Math.Min(255, sky.B + 45));
        var brush = new LinearGradientBrush(glow, Color.FromArgb(0, glow.R, glow.G, glow.B), 0)
        {
            MappingMode = BrushMappingMode.Absolute,
            StartPoint = a,
            EndPoint = a + normal * height,
        };
        brush.Freeze();
        var band = new StreamGeometry();
        using (var ctx = band.Open())
        {
            ctx.BeginFigure(a - along * far - normal * 4, true, true);
            ctx.PolyLineTo([a + along * far - normal * 4, a + along * far + normal * height, a - along * far + normal * height], false, false);
        }
        band.Freeze();
        dc.DrawGeometry(brush, null, band);
    }

    /// <summary>Draws a line through sky directions, breaking it where it goes behind the camera.</summary>
    private void DrawCurve(DrawingContext dc, Pen pen, IEnumerable<Vector3D> directions)
    {
        var geo = new StreamGeometry();
        double limit = (ActualWidth + ActualHeight) * 20;
        using (var ctx = geo.Open())
        {
            bool open = false;
            foreach (var d in directions)
            {
                if (!_cam.ProjectDirection(d, out var p) || Math.Abs(p.X) > limit || Math.Abs(p.Y) > limit) { open = false; continue; }
                if (!open) { ctx.BeginFigure(p, false, false); open = true; }
                else ctx.LineTo(p, true, false);
            }
        }
        geo.Freeze();
        dc.DrawGeometry(null, pen, geo);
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
    private void DrawMoon(DrawingContext dc, Point c, double r, double k, Vector3D moon, Vector3D sun)
    {
        dc.DrawEllipse(MoonDark, null, c, r, r);
        // Screen direction towards the Sun: project a point a little way from the Moon towards it.
        var tangent = sun - moon * Vector3D.DotProduct(moon, sun);
        if (tangent.Length < 1e-9) return;
        tangent.Normalize();
        double angle = 0;
        if (_cam.ProjectDirection(moon + tangent * 0.01, out var t)) angle = Math.Atan2(t.Y - c.Y, t.X - c.X) * RadToDeg;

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

    // --- weather layer: rain, snow and fog, over the 3D scene ---------------------------------------

    private void RenderPrecipitation(double seconds)
    {
        using var dc = _precipitation.Open();
        if (_shownWeather is { } wx && ActualWidth >= 20 && ActualHeight >= 20)
            WeatherPainter.DrawPrecipitation(dc, wx, seconds, _fogColor, ActualWidth, ActualHeight);
    }

    // --- front layer: labels and information, over the 3D scene -------------------------------------

    private void RenderFront()
    {
        double w = ActualWidth, h = ActualHeight;
        using var dc = _front.Open();
        if (w < 20 || h < 20 || Site is not { } site) return;
        var utc = ChartTime;

        // Compass points on the horizon.
        string[] names = ["N", "NE", "E", "SE", "S", "SW", "W", "NW"];
        for (int i = 0; i < 8; i++)
        {
            if (!_cam.ProjectDirection(SkyCamera.ToScene(new HorizontalCoordinates(0, i * 45)), out var p)) continue;
            if (p.X < -30 || p.X > w + 30 || p.Y < -30 || p.Y > h + 30) continue;
            bool main = i % 2 == 0;
            var ft = Text(names[i], main ? 17 : 12.5, CardinalBrush, bold: main);
            dc.DrawText(ft, new Point(p.X - ft.Width / 2, p.Y + 4));
        }

        var placed = new List<Rect>();
        if (_selectedScreen is { } sp && SelectedObject is { } sel)
        {
            var ft = Text(sel.Name, 12.5, SelectionBrush, bold: true);
            var rect = new Rect(sp.X - ft.Width / 2, sp.Y + 16, ft.Width, ft.Height);
            placed.Add(rect);
            dc.DrawText(ft, rect.TopLeft);
        }
        if (_telescopeScreen is { } tp)
        {
            var ft = Text("Telescope", 11.5, TelescopeBrush, bold: true);
            var rect = new Rect(Math.Min(tp.X + 4, w - ft.Width - 4), Math.Max(tp.Y - ft.Height, 2), ft.Width, ft.Height);
            placed.Add(rect);
            dc.DrawText(ft, rect.TopLeft);
        }
        if (ShowLabels)
        {
            foreach (var l in _labels.OrderByDescending(l => l.Priority).Take(250))
            {
                var ft = Text(l.Text, l.Size, l.Brush);
                var rect = new Rect(l.Centred ? l.X - ft.Width / 2 : l.X + l.Offset, l.Y - ft.Height / 2 - 1, ft.Width, ft.Height);
                if (rect.Right > w || rect.Bottom > h || rect.Left < 0 || rect.Top < 0) continue;
                if (placed.Any(p => p.IntersectsWith(rect))) continue;
                placed.Add(rect);
                dc.DrawText(ft, rect.TopLeft);
            }
        }

        // Hover info.
        if (_mouse is { } m && !_dragging && FindNearest(m, 10) is { } hit)
        {
            var hz = hit.Object.GetHorizontal(utc, site);
            double? mag = hit.Object.GetMagnitude(utc);
            DrawInfoBox(dc, new Point(hit.X + 14, hit.Y + 10), w, h,
                hit.Object.DisplayName,
                CelestialObject.KindLabel(hit.Object.Kind) + (mag is { } mm && mm < 30 ? $", mag {mm:0.0}" : ""),
                $"Alt {hz.AltDeg:0.0}°  Az {hz.AzDeg:0.0}° {HorizontalCoordinates.CompassPoint(hz.AzDeg)}");
        }

        // HUD: time and field of view (top left), cursor (bottom left), telescope (bottom right).
        bool now = Math.Abs(TimeOffsetHours) < 1e-6;
        string when = utc.ToLocalTime().ToString("ddd d MMM  HH:mm", CultureInfo.CurrentCulture) +
                      (now ? "  (now)" : $"  ({TimeOffsetHours:+0.##;-0.##} h)");
        string sidereal = TimeSpan.FromHours(Transforms.LocalSiderealDeg(utc, site.LongitudeDeg) / 15).ToString(@"hh\:mm");
        string top = $"{when}   Sidereal {sidereal}     Field {_fov:0}°";
        if (ShowWeather && Weather is not null)
            top += Environment.NewLine + (WeatherAt(utc) is { } wx ? WeatherFormat.SkyLine(wx) : "No weather forecast for this time");
        DrawHud(dc, top, new Point(6, 6), alignRight: false, alignBottom: false);
        if (_mouse is { } mp)
        {
            var hz = SkyCamera.ToHorizontal(_cam.Unproject(mp));
            var eq = Transforms.ToEquatorial(hz, site, utc);
            DrawHud(dc, $"Alt {hz.AltDeg:0.0}°  Az {hz.AzDeg:0.0}°   RA {FormatHours(eq.RaHours)}  Dec {FormatDegrees(eq.DecDeg)}",
                new Point(6, h - 6), alignRight: false, alignBottom: true);
        }
        string scope;
        if (TelescopePosition is { } t)
        {
            scope = $"Telescope  Alt {t.AltDeg:0.0}°  Az {t.AzDeg:0.0}° {HorizontalCoordinates.CompassPoint(t.AzDeg)}" + (IsSlewing ? "  - slewing" : "");
            if (SelectedObject is { } target)
            {
                double sep = t.SeparationTo(target.GetHorizontal(DateTime.UtcNow, site));
                scope += Environment.NewLine + (sep < 0.5 ? $"On target: {target.Name}" : $"{target.Name} is {sep:0.0}° away");
            }
        }
        else
        {
            scope = "Not connected - the telescope is shown in its home position";
        }
        DrawHud(dc, scope, new Point(w - 6, h - 6), alignRight: true, alignBottom: true);
    }

    private void DrawHud(DrawingContext dc, string text, Point anchor, bool alignRight, bool alignBottom)
    {
        var ft = Text(text, 12, HudBrush);
        double bw = ft.Width + 14, bh = ft.Height + 8;
        var box = new Rect(alignRight ? anchor.X - bw : anchor.X, alignBottom ? anchor.Y - bh : anchor.Y, bw, bh);
        dc.DrawRoundedRectangle(HudBackground, null, box, 4, 4);
        dc.DrawText(ft, new Point(box.X + 7, box.Y + 4));
    }

    private void DrawInfoBox(DrawingContext dc, Point at, double w, double h, params string[] lines)
    {
        var texts = lines.Select((l, i) => Text(l, i == 0 ? 12.5 : 11.5, HudBrush, bold: i == 0)).ToList();
        double bw = texts.Max(t => t.Width) + 16, bh = texts.Sum(t => t.Height) + 10;
        double x = Math.Min(at.X, w - bw - 4), y = Math.Min(at.Y, h - bh - 4);
        dc.DrawRoundedRectangle(HudBackground, InfoBorder, new Rect(x, y, bw, bh), 5, 5);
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

    // --- mouse ------------------------------------------------------------------------------------------

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        var p = e.GetPosition(this);
        if (e.ClickCount == 2)
        {
            FollowTelescope = false;
            LookAt(SkyCamera.ToHorizontal(_cam.Unproject(p)));
            e.Handled = true;
            return;
        }
        _dragStart = p;
        _dragAz = _viewAz;
        _dragAlt = _viewAlt;
        _dragging = false;
        CaptureMouse();
        e.Handled = true;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        var p = e.GetPosition(this);
        _mouse = p;
        _frontDirty = true;
        if (!IsMouseCaptured) return;
        var d = p - _dragStart;
        if (!_dragging && d.Length > 4) { _dragging = true; FollowTelescope = false; }
        if (!_dragging) return;
        // The sky follows the mouse.
        double degPerPixel = RadToDeg / _cam.Focal;
        _viewAz = Normalize360(_dragAz - d.X * degPerPixel / Math.Max(CosD(_dragAlt), 0.3));
        _viewAlt = Math.Clamp(_dragAlt + d.Y * degPerPixel, -10, 89.5);
        Invalidate();
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        if (!IsMouseCaptured) return;
        ReleaseMouseCapture();
        if (!_dragging && FindNearest(e.GetPosition(this), 12) is { } hit)
            ObjectClicked?.Invoke(this, hit.Object);
        _dragging = false;
        _frontDirty = true;
    }

    protected override void OnMouseRightButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseRightButtonUp(e);
        if (IsMouseCaptured) return; // in the middle of a left-button drag
        if (Site is not { } site) return;
        var p = e.GetPosition(this);
        var sky = SkyCamera.ToHorizontal(_cam.Unproject(p));
        // The point among the stars at the time shown, so a slew there finds the same stars now.
        var eq = Transforms.ToEquatorial(sky, site, ChartTime);
        SkyContextRequested?.Invoke(this, new SkyContextRequestedEventArgs(FindNearest(p, 12)?.Object, sky, eq));
        e.Handled = true;
    }

    protected override void OnMouseLeave(MouseEventArgs e)
    {
        base.OnMouseLeave(e);
        _mouse = null;
        _frontDirty = true;
    }

    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        base.OnMouseWheel(e);
        bool zoomIn = e.Delta > 0;
        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Control))
        {
            _distance = Math.Clamp(_distance * (zoomIn ? 1 / 1.15 : 1.15), 1.5, 15);
        }
        else
        {
            double newFov = Math.Clamp(_fov * (zoomIn ? 1 / 1.2 : 1.2), 1, 120);
            // Zoom towards the cursor (unless following the telescope).
            if (zoomIn && !FollowTelescope)
            {
                var target = SkyCamera.ToHorizontal(_cam.Unproject(e.GetPosition(this)));
                double t = 1 - newFov / _fov;
                _viewAz = Normalize360(_viewAz + Normalize180(target.AzDeg - _viewAz) * t);
                _viewAlt = Math.Clamp(_viewAlt + (target.AltDeg - _viewAlt) * t, -10, 89.5);
            }
            _fov = newFov;
        }
        Invalidate();
        e.Handled = true;
    }

    /// <summary>A lightweight element that shows one DrawingVisual.</summary>
    private sealed class DrawingLayer : FrameworkElement
    {
        private readonly DrawingVisual _visual = new();

        public DrawingLayer()
        {
            AddVisualChild(_visual);
            IsHitTestVisible = false;
        }

        protected override int VisualChildrenCount => 1;
        protected override Visual GetVisualChild(int index) => _visual;
        public DrawingContext Open() => _visual.RenderOpen();
    }
}

/// <summary>
/// A right-click on the sky: the object under the cursor (if any), the sky position there as shown
/// (alt/az at the time on the slider), and the same point as RA/Dec of date.
/// </summary>
public sealed class SkyContextRequestedEventArgs(CelestialObject? obj, HorizontalCoordinates skyPosition, EquatorialCoordinates equatorial) : EventArgs
{
    public CelestialObject? Object { get; } = obj;
    public HorizontalCoordinates SkyPosition { get; } = skyPosition;
    public EquatorialCoordinates Equatorial { get; } = equatorial;
}
