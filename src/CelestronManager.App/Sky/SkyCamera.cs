using System.Windows;
using System.Windows.Media.Media3D;
using CelestronManager.Core.Astronomy;
using static CelestronManager.Core.Astronomy.AstroMath;

namespace CelestronManager.App.Sky;

/// <summary>
/// The same pinhole projection as the WPF <see cref="PerspectiveCamera"/> used for the 3D scene,
/// so the 2D sky layers line up exactly with the 3D ground and telescope.
/// Sky objects are directions (at infinity); scene points are positions.
/// </summary>
public sealed class SkyCamera
{
    public Point3D Position { get; private set; }
    public Vector3D Forward { get; private set; } = new(0, 0, -1);
    public Vector3D Right { get; private set; } = new(1, 0, 0);
    public Vector3D Up { get; private set; } = new(0, 1, 0);

    /// <summary>Horizontal field of view in degrees (as PerspectiveCamera.FieldOfView).</summary>
    public double FovDeg { get; private set; } = 60;
    public double Width { get; private set; } = 800;
    public double Height { get; private set; } = 600;

    /// <summary>Pixels per unit of tangent: also pixels per radian at the centre of the view.</summary>
    public double Focal => Width / 2 / TanD(FovDeg / 2);

    public void Set(Point3D position, Vector3D forward, double fovDeg, double width, double height)
    {
        forward.Normalize();
        var right = Vector3D.CrossProduct(forward, new Vector3D(0, 1, 0));
        if (right.Length < 1e-6) right = new Vector3D(1, 0, 0);
        right.Normalize();
        Position = position;
        Forward = forward;
        Right = right;
        Up = Vector3D.CrossProduct(right, forward);
        FovDeg = fovDeg;
        Width = width;
        Height = height;
    }

    /// <summary>Projects a direction (a point at infinity). False if it is behind the camera.</summary>
    public bool ProjectDirection(Vector3D d, out Point p)
    {
        double z = Vector3D.DotProduct(d, Forward);
        if (z < 1e-3 * d.Length) { p = default; return false; }
        double f = Focal;
        p = new Point(Width / 2 + f * Vector3D.DotProduct(d, Right) / z, Height / 2 - f * Vector3D.DotProduct(d, Up) / z);
        return true;
    }

    public bool ProjectPoint(Point3D point, out Point p) => ProjectDirection(point - Position, out p);

    /// <summary>The direction seen through a screen point.</summary>
    public Vector3D Unproject(Point p)
    {
        double f = Focal;
        var d = Forward + Right * ((p.X - Width / 2) / f) + Up * ((Height / 2 - p.Y) / f);
        d.Normalize();
        return d;
    }

    // Scene axes: +X east, +Y up, -Z north. Horizontal vectors: (east, north, up).
    public static Vector3D ToScene(Vec3 horizontal) => new(horizontal.X, horizontal.Z, -horizontal.Y);
    public static Vec3 ToHorizontalVector(Vector3D scene) => new(scene.X, -scene.Z, scene.Y);
    public static Vector3D ToScene(HorizontalCoordinates hz) => ToScene(SkyVectors.FromHorizontal(hz));
    public static HorizontalCoordinates ToHorizontal(Vector3D scene) => SkyVectors.ToHorizontal(ToHorizontalVector(scene));
}
