using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Media3D;
using System.Windows.Threading;
using CelestronManager.Core.Astronomy;
using CelestronManager.Core.Catalog;
using static CelestronManager.Core.Astronomy.AstroMath;

namespace CelestronManager.App.Sky;

/// <summary>
/// Third-person 3D view of an alt-az telescope on its tripod, turned to the mount's current
/// altitude and azimuth, inside a wire-frame celestial sphere showing the horizon, the Sun, Moon,
/// planets, bright stars and the selected target. Drag to orbit, wheel to zoom, double-click to reset.
/// </summary>
/// <remarks>
/// Scene axes: +X east, +Y up, -Z north. The celestial sphere is centred on the telescope's
/// altitude axis so the pointing beam and the sky markers line up exactly.
/// </remarks>
public sealed class TelescopeScene : Grid
{
    public static readonly DependencyProperty TelescopePositionProperty = DependencyProperty.Register(nameof(TelescopePosition),
        typeof(HorizontalCoordinates?), typeof(TelescopeScene), new PropertyMetadata(null, (d, _) => ((TelescopeScene)d).OnTelescopeChanged()));
    public static readonly DependencyProperty IsSlewingProperty = DependencyProperty.Register(nameof(IsSlewing),
        typeof(bool), typeof(TelescopeScene), new PropertyMetadata(false, (d, _) => ((TelescopeScene)d).OnTelescopeChanged()));
    public static readonly DependencyProperty TargetProperty = DependencyProperty.Register(nameof(Target),
        typeof(CelestialObject), typeof(TelescopeScene), new PropertyMetadata(null, (d, _) => ((TelescopeScene)d).RebuildSky()));
    public static readonly DependencyProperty CatalogProperty = DependencyProperty.Register(nameof(Catalog),
        typeof(ObjectCatalog), typeof(TelescopeScene), new PropertyMetadata(null, (d, _) => ((TelescopeScene)d).RebuildSky()));
    public static readonly DependencyProperty SiteProperty = DependencyProperty.Register(nameof(Site),
        typeof(ObserverLocation), typeof(TelescopeScene), new PropertyMetadata(null, (d, _) => ((TelescopeScene)d).RebuildSky()));
    public static readonly DependencyProperty FollowTelescopeProperty = DependencyProperty.Register(nameof(FollowTelescope),
        typeof(bool), typeof(TelescopeScene), new PropertyMetadata(true, (d, _) => ((TelescopeScene)d).OnFollowChanged()));

    public HorizontalCoordinates? TelescopePosition { get => (HorizontalCoordinates?)GetValue(TelescopePositionProperty); set => SetValue(TelescopePositionProperty, value); }
    public bool IsSlewing { get => (bool)GetValue(IsSlewingProperty); set => SetValue(IsSlewingProperty, value); }
    public CelestialObject? Target { get => (CelestialObject?)GetValue(TargetProperty); set => SetValue(TargetProperty, value); }
    public ObjectCatalog? Catalog { get => (ObjectCatalog?)GetValue(CatalogProperty); set => SetValue(CatalogProperty, value); }
    public ObserverLocation? Site { get => (ObserverLocation?)GetValue(SiteProperty); set => SetValue(SiteProperty, value); }

    /// <summary>Keep the camera behind the telescope as it turns.</summary>
    public bool FollowTelescope { get => (bool)GetValue(FollowTelescopeProperty); set => SetValue(FollowTelescopeProperty, value); }

    private const double PivotY = 1.45;
    private const double SkyRadius = 6;
    private static readonly Point3D Pivot = new(0, PivotY, 0);
    private static readonly Point3D LookAt = new(0, 1.25, 0);

    private readonly Viewport3D _viewport = new() { ClipToBounds = true, IsHitTestVisible = false };
    private readonly PerspectiveCamera _camera = new() { FieldOfView = 60, NearPlaneDistance = 0.05, FarPlaneDistance = 100 };
    private readonly ModelVisual3D _root = new();
    private readonly Model3DGroup _sky = new();
    private readonly Model3DGroup _beam = new();
    private readonly AxisAngleRotation3D _azRotation = new(new Vector3D(0, 1, 0), 0);
    private readonly AxisAngleRotation3D _altRotation = new(new Vector3D(1, 0, 0), 0);
    private readonly Canvas _labels = new() { IsHitTestVisible = false };
    private readonly TextBlock _hud = new()
    {
        Margin = new Thickness(10, 8, 10, 8), FontSize = 12, Foreground = new SolidColorBrush(Color.FromRgb(200, 210, 225)),
        TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Bottom, IsHitTestVisible = false,
    };
    private readonly DispatcherTimer _skyTimer = new() { Interval = TimeSpan.FromSeconds(10) };
    private readonly List<(Point3D Position, TextBlock Text)> _skyLabels = [];
    private readonly List<(Point3D Position, TextBlock Text)> _fixedLabels = [];

    private double _shownAz, _shownAlt;
    private double _yaw = 210, _pitch = 10, _distance = 3.4; // _yaw is relative to the telescope when following
    private TimeSpan _lastFrame;
    private bool _rendering;
    private Point _dragStart;
    private double _dragYaw, _dragPitch;
    private DateTime _lastHud;

    public TelescopeScene()
    {
        Background = new LinearGradientBrush(Color.FromRgb(16, 24, 44), Color.FromRgb(3, 5, 10), 90);
        ClipToBounds = true;
        _viewport.Camera = _camera;
        _viewport.Children.Add(_root);
        BuildScene();
        Children.Add(_viewport);
        Children.Add(_labels);
        Children.Add(_hud);

        _skyTimer.Tick += (_, _) => RebuildSky();
        Loaded += (_, _) => { _skyTimer.Start(); UpdateRenderingHook(); };
        Unloaded += (_, _) => { _skyTimer.Stop(); StopRendering(); };
        IsVisibleChanged += (_, _) => UpdateRenderingHook();
    }

    // --- scene construction -----------------------------------------------------------------------

    private static Color Rgb(byte r, byte g, byte b, byte a = 255) => Color.FromArgb(a, r, g, b);

    private void BuildScene()
    {
        var lights = new Model3DGroup();
        lights.Children.Add(new AmbientLight(Rgb(70, 76, 92)));
        lights.Children.Add(new DirectionalLight(Rgb(215, 218, 230), new Vector3D(-0.45, -1, -0.55)));
        lights.Children.Add(new DirectionalLight(Rgb(80, 90, 115), new Vector3D(0.7, -0.25, 0.6)));

        var world = new Model3DGroup();
        world.Children.Add(lights);
        world.Children.Add(BuildGround());
        world.Children.Add(BuildTripod());

        // Azimuth: everything above the tripod turns about the vertical axis.
        var azGroup = new Model3DGroup { Transform = new RotateTransform3D(_azRotation) };
        azGroup.Children.Add(BuildFork());
        // Altitude: the tube tilts about the horizontal axis through the pivot.
        var altGroup = new Model3DGroup { Transform = new RotateTransform3D(_altRotation, Pivot) };
        altGroup.Children.Add(BuildTube());
        azGroup.Children.Add(altGroup);
        world.Children.Add(azGroup);

        // Translucent (additive) items last so they blend over the solid ones.
        world.Children.Add(BuildCelestialSphere());
        world.Children.Add(_sky);
        var beamHolder = new Model3DGroup { Transform = new Transform3DGroup { Children = { new RotateTransform3D(_altRotation, Pivot), new RotateTransform3D(_azRotation) } } };
        beamHolder.Children.Add(_beam);
        world.Children.Add(beamHolder);

        _root.Content = world;

        foreach (var (name, az) in new[] { ("N", 0.0), ("E", 90.0), ("S", 180.0), ("W", 270.0) })
        {
            var p = SkyPoint(0, az, SkyRadius + 0.35);
            _fixedLabels.Add((new Point3D(p.X, 0.02, p.Z), MakeLabel(name, Rgb(230, 180, 90), 15, bold: true)));
        }
        foreach (var (_, tb) in _fixedLabels) _labels.Children.Add(tb);
    }

    private static Model3DGroup BuildGround()
    {
        var g = new Model3DGroup();
        g.Children.Add(MeshBuilder.Model(new MeshBuilder().AddDisc(new Point3D(0, 0, 0), new Vector3D(0, 1, 0), SkyRadius, 96),
            MeshBuilder.Solid(Rgb(26, 36, 30))));
        // Compass cross on the ground; the north arm is red.
        var north = new MeshBuilder().AddBox(new Point3D(-0.015, 0.002, -SkyRadius + 0.2), new Point3D(0.015, 0.006, -0.7));
        var rest = new MeshBuilder()
            .AddBox(new Point3D(-0.01, 0.002, 0.7), new Point3D(0.01, 0.005, SkyRadius - 0.2))
            .AddBox(new Point3D(0.7, 0.002, -0.01), new Point3D(SkyRadius - 0.2, 0.005, 0.01))
            .AddBox(new Point3D(-SkyRadius + 0.2, 0.002, -0.01), new Point3D(-0.7, 0.005, 0.01));
        g.Children.Add(MeshBuilder.Model(north, MeshBuilder.Unlit(Rgb(170, 60, 50))));
        g.Children.Add(MeshBuilder.Model(rest, MeshBuilder.Unlit(Rgb(70, 90, 80))));
        var edge = Enumerable.Range(0, 129).Select(i => new Point3D(SkyRadius * Math.Sin(i * Math.PI / 64), 0.004, -SkyRadius * Math.Cos(i * Math.PI / 64))).ToList();
        g.Children.Add(MeshBuilder.Model(new MeshBuilder().AddSphericalTube(edge, new Point3D(0, 0.004, 0), 0.012), MeshBuilder.Unlit(Rgb(70, 90, 80))));
        return g;
    }

    private static Model3DGroup BuildTripod()
    {
        var metal = MeshBuilder.Solid(Rgb(170, 175, 185), 40, 120);
        var dark = MeshBuilder.Solid(Rgb(40, 42, 48), 20);
        var legs = new MeshBuilder();
        var tray = new MeshBuilder();
        for (int i = 0; i < 3; i++)
        {
            double a = (i * 120 + 30) * DegToRad;
            var top = new Point3D(0.12 * Math.Sin(a), 0.97, -0.12 * Math.Cos(a));
            var foot = new Point3D(0.68 * Math.Sin(a), 0, -0.68 * Math.Cos(a));
            legs.AddCylinder(top, foot, 0.022, 12);
            var mid = new Point3D(top.X + (foot.X - top.X) * 0.55, top.Y + (foot.Y - top.Y) * 0.55, top.Z + (foot.Z - top.Z) * 0.55);
            tray.AddCylinder(new Point3D(0, mid.Y, 0), mid, 0.008, 6);
        }
        tray.AddCylinder(new Point3D(0, 0.40, 0), new Point3D(0, 0.43, 0), 0.16, 24);
        var g = new Model3DGroup();
        g.Children.Add(MeshBuilder.Model(legs, metal));
        g.Children.Add(MeshBuilder.Model(tray, dark));
        g.Children.Add(MeshBuilder.Model(new MeshBuilder().AddCylinder(new Point3D(0, 0.94, 0), new Point3D(0, 1.0, 0), 0.19, 32), dark));
        return g;
    }

    private static Model3DGroup BuildFork()
    {
        var body = MeshBuilder.Solid(Rgb(48, 52, 60), 30, 70);
        var trim = MeshBuilder.Solid(Rgb(150, 155, 165), 40, 120);
        var g = new Model3DGroup();
        g.Children.Add(MeshBuilder.Model(new MeshBuilder()
            .AddCylinder(new Point3D(0, 1.0, 0), new Point3D(0, 1.11, 0), 0.17, 40)
            .AddBox(new Point3D(0.14, 1.08, -0.09), new Point3D(0.235, 1.52, 0.09))
            .AddCylinder(new Point3D(0.14, PivotY, 0), new Point3D(0.235, PivotY, 0), 0.09, 32), body));
        g.Children.Add(MeshBuilder.Model(new MeshBuilder()
            .AddCylinder(new Point3D(0, 1.11, 0), new Point3D(0, 1.125, 0), 0.165, 40)
            .AddCylinder(new Point3D(0.235, PivotY, 0), new Point3D(0.25, PivotY, 0), 0.05, 24)
            .AddCylinder(new Point3D(0.125, PivotY, 0), new Point3D(0.14, PivotY, 0), 0.065, 24), trim));
        return g;
    }

    private static Model3DGroup BuildTube()
    {
        // At altitude 0 / azimuth 0 the tube points north (-Z); the front is at -Z.
        double y = PivotY;
        var g = new Model3DGroup();
        g.Children.Add(MeshBuilder.Model(new MeshBuilder().AddCylinder(new Point3D(0, y, 0.22), new Point3D(0, y, -0.22), 0.115, 48),
            MeshBuilder.Solid(Rgb(38, 56, 92), 60, 110)));
        g.Children.Add(MeshBuilder.Model(new MeshBuilder()
            .AddCylinder(new Point3D(0, y, -0.22), new Point3D(0, y, -0.27), 0.122, 48)
            .AddCylinder(new Point3D(0, y, 0.22), new Point3D(0, y, 0.255), 0.108, 40), MeshBuilder.Solid(Rgb(175, 180, 190), 50, 150)));
        g.Children.Add(MeshBuilder.Model(new MeshBuilder().AddDisc(new Point3D(0, y, -0.2705), new Vector3D(0, 0, -1), 0.108, 48),
            MeshBuilder.Solid(Rgb(14, 24, 44), 90, 220)));
        var black = MeshBuilder.Solid(Rgb(22, 22, 26), 30, 60);
        g.Children.Add(MeshBuilder.Model(new MeshBuilder()
            .AddCylinder(new Point3D(0, y, -0.27), new Point3D(0, y, -0.285), 0.036, 24)          // secondary mirror holder
            .AddCylinder(new Point3D(0, y, 0.255), new Point3D(0, y, 0.30), 0.032, 20)           // visual back
            .AddBox(new Point3D(-0.03, y - 0.03, 0.30), new Point3D(0.03, y + 0.03, 0.36))        // star diagonal
            .AddCylinder(new Point3D(0, y + 0.03, 0.33), new Point3D(0, y + 0.11, 0.33), 0.022, 20) // eyepiece
            .AddCylinder(new Point3D(-0.07, y + 0.145, 0.06), new Point3D(-0.07, y + 0.145, -0.12), 0.022, 20) // finder
            .AddBox(new Point3D(-0.08, y + 0.105, -0.04), new Point3D(-0.06, y + 0.13, 0.0)), black));
        g.Children.Add(MeshBuilder.Model(new MeshBuilder()
            .AddBox(new Point3D(0.105, y - 0.035, -0.19), new Point3D(0.128, y + 0.035, 0.19)), MeshBuilder.Solid(Rgb(120, 125, 135), 30, 90)));
        return g;
    }

    private static Model3DGroup BuildCelestialSphere()
    {
        var g = new Model3DGroup();
        var horizon = MeshBuilder.Glow(Rgb(80, 110, 95));
        var grid = MeshBuilder.Glow(Rgb(34, 50, 78));
        g.Children.Add(MeshBuilder.Model(new MeshBuilder().AddSphericalTube(Circle(0), Pivot, 0.018), horizon));
        var lines = new MeshBuilder();
        foreach (double alt in new[] { 30.0, 60.0 }) lines.AddSphericalTube(Circle(alt), Pivot, 0.012);
        foreach (double az in new[] { 0.0, 90.0 })
            lines.AddSphericalTube(Enumerable.Range(0, 91).Select(i => SkyPoint(i * 2, az)).ToList(), Pivot, 0.012);
        g.Children.Add(MeshBuilder.Model(lines, grid));
        return g;

        static List<Point3D> Circle(double alt) => Enumerable.Range(0, 145).Select(i => SkyPoint(alt, i * 2.5)).ToList();
    }

    /// <summary>A point on the celestial sphere (centred on the altitude axis) for a horizontal direction.</summary>
    private static Point3D SkyPoint(double altDeg, double azDeg, double radius = SkyRadius) =>
        new(radius * CosD(altDeg) * SinD(azDeg), PivotY + radius * SinD(altDeg), -radius * CosD(altDeg) * CosD(azDeg));

    private static TextBlock MakeLabel(string text, Color color, double size = 12, bool bold = false) => new()
    {
        Text = text,
        FontSize = size,
        FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal,
        Foreground = new SolidColorBrush(color),
        Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 4, ShadowDepth = 0, Opacity = 0.9, Color = Colors.Black },
    };

    // --- sky contents ---------------------------------------------------------------------------

    private static readonly Dictionary<SolarSystemBody, (Color Color, double Size)> BodyLooks = new()
    {
        [SolarSystemBody.Sun] = (Rgb(255, 225, 110), 0.30),
        [SolarSystemBody.Moon] = (Rgb(230, 228, 215), 0.26),
        [SolarSystemBody.Mercury] = (Rgb(190, 175, 160), 0.07),
        [SolarSystemBody.Venus] = (Rgb(255, 245, 210), 0.11),
        [SolarSystemBody.Mars] = (Rgb(255, 120, 80), 0.09),
        [SolarSystemBody.Jupiter] = (Rgb(240, 215, 170), 0.13),
        [SolarSystemBody.Saturn] = (Rgb(235, 210, 140), 0.12),
        [SolarSystemBody.Uranus] = (Rgb(160, 230, 235), 0.07),
        [SolarSystemBody.Neptune] = (Rgb(130, 160, 255), 0.07),
    };

    private void RebuildSky()
    {
        _sky.Children.Clear();
        foreach (var (_, tb) in _skyLabels) _labels.Children.Remove(tb);
        _skyLabels.Clear();
        if (Site is not { } site) return;
        var now = DateTime.UtcNow;

        if (Catalog is { } catalog)
        {
            var stars = new MeshBuilder();
            foreach (var star in catalog.Objects.OfType<FixedObject>())
            {
                if (star.Kind != ObjectKind.Star || star.Magnitude is not < 2.6) continue;
                var hz = star.GetHorizontal(now, site);
                if (hz.AltDeg < 0) continue;
                stars.AddSphere(SkyPoint(hz.AltDeg, hz.AzDeg), 0.018 + (2.6 - star.Magnitude.Value) * 0.012, 8, 5);
                if (star.Magnitude < 0.6 && star.Name != star.Id)
                    AddSkyLabel(SkyPoint(hz.AltDeg, hz.AzDeg), star.Name, Rgb(170, 185, 210), 11);
            }
            _sky.Children.Add(MeshBuilder.Model(stars, MeshBuilder.Glow(Rgb(220, 228, 255))));

            foreach (var body in catalog.Objects.OfType<SolarSystemObject>())
            {
                var hz = body.GetHorizontal(now, site);
                if (hz.AltDeg < 0) continue;
                var (color, size) = BodyLooks[body.Body];
                var p = SkyPoint(hz.AltDeg, hz.AzDeg);
                _sky.Children.Add(MeshBuilder.Model(new MeshBuilder().AddSphere(p, size, 20, 12), MeshBuilder.Unlit(color)));
                AddSkyLabel(p, body.Name, Rgb(240, 210, 150), 12);
            }
        }

        if (Target is { } target)
        {
            var hz = target.GetHorizontal(now, site);
            var p = SkyPoint(hz.AltDeg, hz.AzDeg);
            var green = Rgb(80, 230, 140);
            var ring = Enumerable.Range(0, 41).Select(i =>
            {
                // A small circle of 2.5° radius around the target, drawn on the sphere.
                double t = i * 2 * Math.PI / 40;
                return SkyPoint(hz.AltDeg + 2.5 * Math.Sin(t), hz.AzDeg + 2.5 * Math.Cos(t) / Math.Max(CosD(hz.AltDeg), 0.15));
            }).ToList();
            var marker = new MeshBuilder().AddSphericalTube(ring, Pivot, 0.02, 6);
            _sky.Children.Add(MeshBuilder.Model(marker, MeshBuilder.Glow(green)));
            // Dashed-looking guide line from the telescope to the target.
            var guide = new MeshBuilder();
            var dir = p - Pivot;
            for (double t = 0.06; t < 0.97; t += 0.05)
                guide.AddCylinder(Pivot + dir * t, Pivot + dir * (t + 0.03), 0.008, 6, caps: false);
            _sky.Children.Add(MeshBuilder.Model(guide, MeshBuilder.Glow(Rgb(40, 140, 80))));
            AddSkyLabel(p, target.Name + (hz.AltDeg < 0 ? " (below horizon)" : ""), green, 12.5, bold: true);
        }
    }

    private void AddSkyLabel(Point3D p, string text, Color color, double size, bool bold = false)
    {
        var tb = MakeLabel(text, color, size, bold);
        _skyLabels.Add((p, tb));
        _labels.Children.Add(tb);
    }

    // --- telescope state ----------------------------------------------------------------------------

    private void OnTelescopeChanged()
    {
        _beam.Children.Clear();
        if (TelescopePosition is not null)
        {
            var color = IsSlewing ? Rgb(255, 200, 90) : Rgb(255, 150, 50);
            var beam = new MeshBuilder()
                .AddCone(new Point3D(0, PivotY, -0.29), new Point3D(0, PivotY, -SkyRadius), 0.06, 0.012, 16, caps: false);
            _beam.Children.Add(MeshBuilder.Model(beam, MeshBuilder.Glow(Color.FromArgb(255, (byte)(color.R / 3), (byte)(color.G / 3), (byte)(color.B / 3)))));
            var ring = Enumerable.Range(0, 41).Select(i =>
            {
                double t = i * 2 * Math.PI / 40;
                return new Point3D(1.6 * DegToRad * SkyRadius * Math.Cos(t), PivotY + 1.6 * DegToRad * SkyRadius * Math.Sin(t), -SkyRadius);
            }).ToList();
            _beam.Children.Add(MeshBuilder.Model(new MeshBuilder().AddSphericalTube(ring, Pivot, 0.022), MeshBuilder.Glow(color)));
        }
        _lastHud = default;
        if (!_rendering) Frame(snap: true);
    }

    private void OnFollowChanged()
    {
        // Keep the camera where it is when switching between following and free orbit.
        _yaw = FollowTelescope ? Normalize360(_yaw - _shownAz) : Normalize360(_yaw + _shownAz);
        if (!_rendering) Frame(snap: true);
    }

    // --- per-frame update ------------------------------------------------------------------------------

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
        RebuildSky();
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
        double dt = _lastFrame == default ? 1 : (t - _lastFrame).TotalSeconds;
        _lastFrame = t;
        Frame(snap: false, dt);
    }

    private void Frame(bool snap, double dt = 1)
    {
        // Ease the model towards the reported position; the mount is polled once a second.
        var target = TelescopePosition ?? new HorizontalCoordinates(0, 0);
        double k = snap ? 1 : 1 - Math.Exp(-dt * 3.5);
        _shownAz = Normalize360(_shownAz + Normalize180(target.AzDeg - _shownAz) * k);
        _shownAlt += (target.AltDeg - _shownAlt) * k;
        _azRotation.Angle = -_shownAz;
        _altRotation.Angle = _shownAlt;

        double yaw = FollowTelescope ? _yaw + _shownAz : _yaw;
        var eye = new Point3D(
            LookAt.X + _distance * CosD(_pitch) * SinD(yaw),
            LookAt.Y + _distance * SinD(_pitch),
            LookAt.Z - _distance * CosD(_pitch) * CosD(yaw));
        _camera.Position = eye;
        _camera.LookDirection = LookAt - eye;
        _camera.UpDirection = new Vector3D(0, 1, 0);

        UpdateLabels(eye);
        if (DateTime.UtcNow - _lastHud > TimeSpan.FromSeconds(0.5)) UpdateHud();
    }

    private void UpdateLabels(Point3D eye)
    {
        if (ActualWidth < 1 || _viewport.ActualWidth < 1) return;
        var toScreen = _root.TransformToAncestor(_viewport);
        var look = _camera.LookDirection;
        look.Normalize();
        void Place(Point3D p, TextBlock tb, double dy)
        {
            bool inFront = Vector3D.DotProduct(p - eye, look) > 0.1;
            if (!inFront || toScreen is null || !toScreen.TryTransform(p, out var s) ||
                s.X < -50 || s.Y < -50 || s.X > ActualWidth + 50 || s.Y > ActualHeight + 50)
            {
                tb.Visibility = Visibility.Hidden;
                return;
            }
            tb.Visibility = Visibility.Visible;
            tb.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            Canvas.SetLeft(tb, s.X - tb.DesiredSize.Width / 2);
            Canvas.SetTop(tb, s.Y + dy - tb.DesiredSize.Height / 2);
        }
        foreach (var (p, tb) in _fixedLabels) Place(p, tb, 0);
        foreach (var (p, tb) in _skyLabels) Place(p, tb, -16);
    }

    private void UpdateHud()
    {
        _lastHud = DateTime.UtcNow;
        if (TelescopePosition is not { } scope)
        {
            _hud.Text = "Not connected - the telescope is shown in its home position (level, pointing north).";
            return;
        }
        string text = $"Pointing  Alt {scope.AltDeg:0.0}°  Az {scope.AzDeg:0.0}° {HorizontalCoordinates.CompassPoint(scope.AzDeg)}" +
                      (IsSlewing ? "  - slewing" : "");
        if (Target is { } target && Site is { } site)
        {
            double sep = scope.SeparationTo(target.GetHorizontal(DateTime.UtcNow, site));
            text += Environment.NewLine + (sep < 0.5 ? $"On target: {target.Name}" : $"{target.Name} is {sep:0.0}° away");
        }
        _hud.Text = text;
    }

    // --- camera control ----------------------------------------------------------------------------------

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        if (e.ClickCount == 2)
        {
            _yaw = FollowTelescope ? 210 : Normalize360(210 + _shownAz);
            _pitch = 10;
            _distance = 3.4;
        }
        else
        {
            _dragStart = e.GetPosition(this);
            _dragYaw = _yaw;
            _dragPitch = _pitch;
            CaptureMouse();
        }
        if (!_rendering) Frame(snap: true);
        e.Handled = true;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (!IsMouseCaptured) return;
        var d = e.GetPosition(this) - _dragStart;
        _yaw = Normalize360(_dragYaw + d.X * 0.4);
        _pitch = Math.Clamp(_dragPitch + d.Y * 0.3, -5, 89);
        if (!_rendering) Frame(snap: true);
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        ReleaseMouseCapture();
    }

    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        base.OnMouseWheel(e);
        _distance = Math.Clamp(_distance * (e.Delta > 0 ? 1 / 1.15 : 1.15), 1.2, 16);
        if (!_rendering) Frame(snap: true);
        e.Handled = true;
    }
}
