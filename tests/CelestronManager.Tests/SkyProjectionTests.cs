using CelestronManager.Core.Astronomy;

namespace CelestronManager.Tests;

public class SkyProjectionTests
{
    [Theory]
    [InlineData(10.0, 3.0, 45.0)]
    [InlineData(18.5, -30.0, 52.3)]
    [InlineData(0.2, 80.0, -33.9)]
    public void EquatorialToHorizontalMatrix_MatchesTransforms(double raHours, double decDeg, double latDeg)
    {
        var site = new ObserverLocation(latDeg, -75.2);
        var utc = new DateTime(2026, 12, 1, 3, 30, 0, DateTimeKind.Utc);
        var eq = new EquatorialCoordinates(raHours, decDeg);
        var expected = Transforms.ToHorizontal(eq, site, utc);
        var actual = SkyVectors.ToHorizontal(SkyVectors.EquatorialToHorizontal(site, utc).Transform(SkyVectors.FromEquatorial(eq)));
        Assert.Equal(expected.AltDeg, actual.AltDeg, 6);
        Assert.Equal(0, AstroMath.Normalize180(expected.AzDeg - actual.AzDeg), 6);
    }

    [Theory]
    [InlineData(180.0, 40.0, 120.0)]
    [InlineData(10.0, 90.0, 200.0)]
    [InlineData(300.0, -10.0, 20.0)]
    public void ProjectThenUnproject_RoundTrips(double centerAz, double centerAlt, double fov)
    {
        var view = new StereographicView { CenterAzDeg = centerAz, CenterAltDeg = centerAlt, FovDeg = fov, Width = 900, Height = 600 };
        view.Update();
        foreach (var hz in new[] { new HorizontalCoordinates(centerAlt, centerAz), new HorizontalCoordinates(20, 135), new HorizontalCoordinates(55, 250) })
        {
            if (!view.Project(hz, out double x, out double y)) continue;
            var back = view.Unproject(x, y);
            Assert.Equal(hz.AltDeg, back.AltDeg, 6);
            if (Math.Abs(hz.AltDeg) < 89.9) Assert.Equal(0, AstroMath.Normalize180(hz.AzDeg - back.AzDeg), 6);
        }
    }

    [Fact]
    public void ViewCentre_IsScreenCentre_EastIsRightWhenFacingNorth()
    {
        var view = new StereographicView { CenterAzDeg = 0, CenterAltDeg = 20, FovDeg = 90, Width = 800, Height = 600 };
        view.Update();
        Assert.True(view.Project(new HorizontalCoordinates(20, 0), out double cx, out double cy));
        Assert.Equal(400, cx, 6);
        Assert.Equal(300, cy, 6);
        Assert.True(view.Project(new HorizontalCoordinates(20, 30), out double ex, out _));
        Assert.True(ex > 400);
        Assert.True(view.Project(new HorizontalCoordinates(50, 0), out _, out double uy));
        Assert.True(uy < 300);
    }

    [Fact]
    public void FieldOfView_SpansScreenWidth()
    {
        var view = new StereographicView { CenterAzDeg = 180, CenterAltDeg = 0, FovDeg = 60, Width = 1000, Height = 500 };
        view.Update();
        Assert.True(view.Project(new HorizontalCoordinates(0, 210), out double x, out _));
        Assert.Equal(1000, x, 6);
    }

    [Theory]
    [InlineData(45.0)]
    [InlineData(-20.0)]
    [InlineData(80.0)]
    public void HorizonCircle_PassesThroughProjectedHorizon(double centerAlt)
    {
        var view = new StereographicView { CenterAzDeg = 90, CenterAltDeg = centerAlt, FovDeg = 120, Width = 800, Height = 600 };
        view.Update();
        var circle = view.HorizonCircle(out _);
        Assert.NotNull(circle);
        foreach (double az in new[] { 30.0, 90.0, 150.0 })
        {
            Assert.True(view.Project(new HorizontalCoordinates(0, az), out double x, out double y));
            double r = Math.Sqrt((x - circle.Value.Cx) * (x - circle.Value.Cx) + (y - circle.Value.Cy) * (y - circle.Value.Cy));
            Assert.Equal(circle.Value.Radius, r, 4);
        }
    }
}
