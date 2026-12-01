using System.Windows.Media;
using System.Windows.Media.Media3D;

namespace CelestronManager.App.Sky;

/// <summary>Builds simple triangle meshes (cylinders, boxes, spheres, tubes) for the 3D telescope view.</summary>
public sealed class MeshBuilder
{
    private readonly Point3DCollection _positions = [];
    private readonly Vector3DCollection _normals = [];
    private readonly Int32Collection _indices = [];
    private readonly PointCollection _texture = [];

    public MeshGeometry3D ToMesh()
    {
        var mesh = new MeshGeometry3D { Positions = _positions, Normals = _normals, TriangleIndices = _indices, TextureCoordinates = _texture };
        mesh.Freeze();
        return mesh;
    }

    private int Vertex(Point3D p, Vector3D n, System.Windows.Point texture = default)
    {
        _positions.Add(p);
        _normals.Add(n);
        _texture.Add(texture);
        return _positions.Count - 1;
    }

    /// <summary>Adds a triangle, flipping its winding if needed so its front faces <paramref name="outward"/>.</summary>
    private void Triangle(int a, int b, int c, Vector3D outward)
    {
        var n = Vector3D.CrossProduct(_positions[b] - _positions[a], _positions[c] - _positions[a]);
        if (Vector3D.DotProduct(n, outward) < 0) (b, c) = (c, b);
        _indices.Add(a);
        _indices.Add(b);
        _indices.Add(c);
    }

    private static (Vector3D U, Vector3D V) Perpendiculars(Vector3D axis)
    {
        axis.Normalize();
        var refAxis = Math.Abs(axis.Y) < 0.9 ? new Vector3D(0, 1, 0) : new Vector3D(1, 0, 0);
        var u = Vector3D.CrossProduct(axis, refAxis);
        u.Normalize();
        var v = Vector3D.CrossProduct(axis, u);
        v.Normalize();
        return (u, v);
    }

    public MeshBuilder AddCylinder(Point3D p0, Point3D p1, double radius, int segments = 32, bool caps = true) =>
        AddCone(p0, p1, radius, radius, segments, caps);

    /// <summary>A cylinder or truncated cone from <paramref name="p0"/> (radius r0) to <paramref name="p1"/> (radius r1).</summary>
    public MeshBuilder AddCone(Point3D p0, Point3D p1, double r0, double r1, int segments = 32, bool caps = true)
    {
        var axis = p1 - p0;
        var (u, v) = Perpendiculars(axis);
        var axisN = axis;
        axisN.Normalize();
        int start = _positions.Count;
        for (int i = 0; i <= segments; i++)
        {
            double t = 2 * Math.PI * i / segments;
            var dir = u * Math.Cos(t) + v * Math.Sin(t);
            // Texture v runs from 0 at p0 to 1 at p1 (used for gradients along the axis).
            Vertex(p0 + dir * r0, dir, new System.Windows.Point((double)i / segments, 0));
            Vertex(p1 + dir * r1, dir, new System.Windows.Point((double)i / segments, 1));
        }
        for (int i = 0; i < segments; i++)
        {
            int b0 = start + 2 * i, t0 = b0 + 1, b1 = b0 + 2, t1 = b0 + 3;
            var outward = _normals[b0] + _normals[b1];
            Triangle(b0, b1, t0, outward);
            Triangle(b1, t1, t0, outward);
        }
        if (caps)
        {
            if (r0 > 0) AddDisc(p0, -axisN, r0, segments);
            if (r1 > 0) AddDisc(p1, axisN, r1, segments);
        }
        return this;
    }

    public MeshBuilder AddDisc(Point3D center, Vector3D normal, double radius, int segments = 32)
    {
        var (u, v) = Perpendiculars(normal);
        normal.Normalize();
        int c = Vertex(center, normal);
        int first = _positions.Count;
        for (int i = 0; i <= segments; i++)
        {
            double t = 2 * Math.PI * i / segments;
            Vertex(center + (u * Math.Cos(t) + v * Math.Sin(t)) * radius, normal);
        }
        for (int i = 0; i < segments; i++) Triangle(c, first + i, first + i + 1, normal);
        return this;
    }

    public MeshBuilder AddBox(Point3D min, Point3D max)
    {
        Point3D P(int ix, int iy, int iz) => new(ix == 0 ? min.X : max.X, iy == 0 ? min.Y : max.Y, iz == 0 ? min.Z : max.Z);
        void Face(Vector3D n, Point3D a, Point3D b, Point3D c, Point3D d)
        {
            int i0 = Vertex(a, n), i1 = Vertex(b, n), i2 = Vertex(c, n), i3 = Vertex(d, n);
            Triangle(i0, i1, i2, n);
            Triangle(i0, i2, i3, n);
        }
        Face(new(-1, 0, 0), P(0, 0, 0), P(0, 1, 0), P(0, 1, 1), P(0, 0, 1));
        Face(new(1, 0, 0), P(1, 0, 0), P(1, 1, 0), P(1, 1, 1), P(1, 0, 1));
        Face(new(0, -1, 0), P(0, 0, 0), P(1, 0, 0), P(1, 0, 1), P(0, 0, 1));
        Face(new(0, 1, 0), P(0, 1, 0), P(1, 1, 0), P(1, 1, 1), P(0, 1, 1));
        Face(new(0, 0, -1), P(0, 0, 0), P(1, 0, 0), P(1, 1, 0), P(0, 1, 0));
        Face(new(0, 0, 1), P(0, 0, 1), P(1, 0, 1), P(1, 1, 1), P(0, 1, 1));
        return this;
    }

    public MeshBuilder AddSphere(Point3D center, double radius, int slices = 24, int stacks = 16)
    {
        int start = _positions.Count;
        for (int i = 0; i <= stacks; i++)
        {
            double phi = Math.PI * i / stacks;
            for (int j = 0; j <= slices; j++)
            {
                double theta = 2 * Math.PI * j / slices;
                var n = new Vector3D(Math.Sin(phi) * Math.Cos(theta), Math.Cos(phi), Math.Sin(phi) * Math.Sin(theta));
                Vertex(center + n * radius, n);
            }
        }
        for (int i = 0; i < stacks; i++)
        {
            for (int j = 0; j < slices; j++)
            {
                int a = start + i * (slices + 1) + j, b = a + slices + 1;
                var outward = _normals[a] + _normals[b + 1];
                if (i > 0) Triangle(a, b, a + 1, outward);
                if (i < stacks - 1) Triangle(a + 1, b, b + 1, outward);
            }
        }
        return this;
    }

    /// <summary>
    /// A thin tube along points that lie on a sphere around <paramref name="sphereCenter"/>
    /// (rings and arcs of the celestial sphere). The radial direction gives a stable frame.
    /// </summary>
    public MeshBuilder AddSphericalTube(IReadOnlyList<Point3D> points, Point3D sphereCenter, double radius, int segments = 6)
    {
        int start = _positions.Count;
        for (int i = 0; i < points.Count; i++)
        {
            var tangent = points[Math.Min(i + 1, points.Count - 1)] - points[Math.Max(i - 1, 0)];
            tangent.Normalize();
            var radial = points[i] - sphereCenter;
            radial.Normalize();
            var binormal = Vector3D.CrossProduct(tangent, radial);
            for (int s = 0; s < segments; s++)
            {
                double t = 2 * Math.PI * s / segments;
                var dir = radial * Math.Cos(t) + binormal * Math.Sin(t);
                Vertex(points[i] + dir * radius, dir);
            }
        }
        for (int i = 0; i < points.Count - 1; i++)
        {
            for (int s = 0; s < segments; s++)
            {
                int a = start + i * segments + s, b = start + i * segments + (s + 1) % segments;
                int c = a + segments, d = b + segments;
                var outward = _normals[a] + _normals[b];
                Triangle(a, b, c, outward);
                Triangle(b, d, c, outward);
            }
        }
        return this;
    }

    // --- materials ----------------------------------------------------------------------------

    public static Material Solid(Color color, double specularPower = 0, byte specular = 60)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        Material m = new DiffuseMaterial(brush);
        if (specularPower > 0)
        {
            var spec = new SolidColorBrush(Color.FromRgb(specular, specular, specular));
            spec.Freeze();
            m = new MaterialGroup { Children = { m, new SpecularMaterial(spec, specularPower) } };
        }
        m.Freeze();
        return m;
    }

    /// <summary>Unlit solid colour.</summary>
    public static Material Unlit(Color color)
    {
        var black = new SolidColorBrush(Colors.Black);
        var brush = new SolidColorBrush(color);
        black.Freeze();
        brush.Freeze();
        var m = new MaterialGroup { Children = { new DiffuseMaterial(black), new EmissiveMaterial(brush) } };
        m.Freeze();
        return m;
    }

    /// <summary>Additive glow: brightens whatever is behind it, like light.</summary>
    public static Material Glow(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        var m = new EmissiveMaterial(brush);
        m.Freeze();
        return m;
    }

    public static GeometryModel3D Model(MeshBuilder mesh, Material material) =>
        new(mesh.ToMesh(), material) { BackMaterial = material };
}
