using System.Windows.Media;
using System.Windows.Media.Media3D;
using static CelestronManager.Core.Astronomy.AstroMath;

namespace CelestronManager.App.Sky;

/// <summary>
/// 3D models for the sky view: the ground and a single-arm alt-az telescope on a tripod.
/// Scene axes: +X east, +Y up, -Z north; units are roughly metres.
/// </summary>
public static class TelescopeModel
{
    /// <summary>Height of the altitude axis; the tube pivots about the horizontal line through this point.</summary>
    public const double PivotY = 1.45;
    public static readonly Point3D Pivot = new(0, PivotY, 0);

    private static Color Rgb(byte r, byte g, byte b) => Color.FromRgb(r, g, b);

    /// <summary>A wide field with range rings and spokes around the tripod to give depth.</summary>
    public static Model3DGroup BuildGround()
    {
        var g = new Model3DGroup();
        g.Children.Add(MeshBuilder.Model(new MeshBuilder().AddDisc(new Point3D(0, 0, 0), new Vector3D(0, 1, 0), 3000, 128),
            MeshBuilder.Solid(Rgb(24, 33, 27))));
        var lines = new MeshBuilder();
        foreach (double r in new[] { 1.5, 3, 6, 12, 24 })
        {
            var ring = Enumerable.Range(0, 145).Select(i => new Point3D(r * Math.Sin(i * Math.PI / 72), 0.004, -r * Math.Cos(i * Math.PI / 72))).ToList();
            lines.AddSphericalTube(ring, new Point3D(0, 0.004, 0), 0.006 * Math.Max(1, r / 3));
        }
        var north = new MeshBuilder();
        for (int az = 0; az < 360; az += 30)
        {
            var from = new Point3D(0.8 * SinD(az), 0.004, -0.8 * CosD(az));
            var to = new Point3D(24 * SinD(az), 0.004, -24 * CosD(az));
            (az == 0 ? north : lines).AddCylinder(from, to, az % 90 == 0 ? 0.012 : 0.007, 6, caps: false);
        }
        g.Children.Add(MeshBuilder.Model(lines, MeshBuilder.Unlit(Rgb(48, 66, 56))));
        g.Children.Add(MeshBuilder.Model(north, MeshBuilder.Unlit(Rgb(170, 60, 50))));
        return g;
    }

    public static Model3DGroup BuildTripod()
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

    /// <summary>The part that turns in azimuth: turntable and fork arm.</summary>
    public static Model3DGroup BuildFork()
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

    /// <summary>The optical tube. At altitude 0 / azimuth 0 it points north (-Z); the front is at -Z.</summary>
    public static Model3DGroup BuildTube()
    {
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
            .AddCylinder(new Point3D(0, y, -0.27), new Point3D(0, y, -0.285), 0.036, 24)            // secondary mirror holder
            .AddCylinder(new Point3D(0, y, 0.255), new Point3D(0, y, 0.30), 0.032, 20)              // visual back
            .AddBox(new Point3D(-0.03, y - 0.03, 0.30), new Point3D(0.03, y + 0.03, 0.36))           // star diagonal
            .AddCylinder(new Point3D(0, y + 0.03, 0.33), new Point3D(0, y + 0.11, 0.33), 0.022, 20)  // eyepiece
            .AddCylinder(new Point3D(-0.07, y + 0.145, 0.06), new Point3D(-0.07, y + 0.145, -0.12), 0.022, 20) // finder
            .AddBox(new Point3D(-0.08, y + 0.105, -0.04), new Point3D(-0.06, y + 0.13, 0.0)), black));
        g.Children.Add(MeshBuilder.Model(new MeshBuilder()
            .AddBox(new Point3D(0.105, y - 0.035, -0.19), new Point3D(0.128, y + 0.035, 0.19)), MeshBuilder.Solid(Rgb(120, 125, 135), 30, 90)));
        return g;
    }

    /// <summary>A light beam out of the front of the tube, bright at the telescope and fading with distance.</summary>
    public static GeometryModel3D BuildBeam(Color color)
    {
        var mesh = new MeshBuilder().AddCone(new Point3D(0, PivotY, -0.29), new Point3D(0, PivotY, -120), 0.04, 0.35, 20, caps: false);
        var brush = new LinearGradientBrush
        {
            StartPoint = new System.Windows.Point(0, 0),
            EndPoint = new System.Windows.Point(0, 1),
            GradientStops =
            {
                new GradientStop(Color.FromRgb((byte)(color.R * 0.45), (byte)(color.G * 0.45), (byte)(color.B * 0.45)), 0),
                new GradientStop(Color.FromRgb((byte)(color.R * 0.18), (byte)(color.G * 0.18), (byte)(color.B * 0.18)), 0.1),
                new GradientStop(Colors.Black, 1),
            },
        };
        brush.Freeze();
        var material = new EmissiveMaterial(brush);
        material.Freeze();
        return new GeometryModel3D(mesh.ToMesh(), material) { BackMaterial = material };
    }
}
