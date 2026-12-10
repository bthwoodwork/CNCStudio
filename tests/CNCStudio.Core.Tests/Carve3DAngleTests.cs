using System.Numerics;

namespace CNCStudio.Core.Tests;

/// <summary>3D carving with its rows at an angle to X (e.g. 45°): roughing and finishing alike.</summary>
public class Carve3DAngleTests
{
    private static DesignShape Shape()
    {
        var a = new Vector3(0, 0, 0); var b = new Vector3(100, 0, 0); var c = new Vector3(100, 100, 0); var d = new Vector3(0, 100, 0); var top = new Vector3(50, 50, 20);
        var stl = Stl.Write(new[] { (a, b, top), (b, c, top), (c, d, top), (d, a, top), (a, c, b), (a, d, c) });
        return new DesignShape { Kind = ShapeKind.Rectangle, X = 20, Y = 20, Width = 60, Height = 40, Model = Model3D.FromStl(stl, "pyramid", 6) };
    }

    private static CamOperation Finish(DesignShape s, double angle) => CamSecondPass.For(new CamOperation
    {
        ShapeId = s.Id, Kind = CamOperationKind.Carve3D, ToolKind = ToolKind.FlatEndMill, ToolDiameter = 6, TotalDepth = 6, DepthPerPass = 2, StepoverPercent = 40,
        UseTabs = false, SecondToolEnabled = true, SecondToolKind = ToolKind.BallNose, SecondToolDiameter = 3.175, SecondStepoverMm = 0.5, RasterAngleDeg = angle,
    })!;

    [Theory]
    [InlineData(45)]
    [InlineData(90)]
    [InlineData(135)]
    [InlineData(-45)]
    public void Angled_finishing_stays_on_the_surface_and_inside_the_shape(double angle)
    {
        var s = Shape();
        var op = Finish(s, angle);
        Assert.Equal(angle, op.RasterAngleDeg);
        var p = Carve3DToolpaths.Generate(s, op, 18);
        Assert.Single(p.Centerlines);                                // still one zig-zag over everything
        var map = Heightmap.Build(s);
        var path = p.Centerlines[0]; var z = p.PathZ[0];
        for (int i = 0; i < path.Count; i++)
        {
            Assert.InRange(path[i].X, s.X - 1e-6, s.X + s.Width + 1e-6);
            Assert.InRange(path[i].Y, s.Y - 1e-6, s.Y + s.Height + 1e-6);
            Assert.True(z[i] >= map.At(path[i].X, path[i].Y) - 0.02, $"{path[i]} z {z[i]} below the surface");
            Assert.True(z[i] <= 1e-9);
        }
    }

    [Fact]
    public void At_45_degrees_the_long_runs_go_diagonally()
    {
        var s = Shape();
        var path = Carve3DToolpaths.Generate(s, Finish(s, 45), 18).Centerlines[0];
        double diagonal = 0, total = 0;
        for (int i = 1; i < path.Count; i++)
        {
            double dx = path[i].X - path[i - 1].X, dy = path[i].Y - path[i - 1].Y, len = Math.Sqrt(dx * dx + dy * dy);
            total += len;
            if (Math.Abs(Math.Abs(dx) - Math.Abs(dy)) < 0.05 * len && dx * dy > 0) diagonal += len;   // along (1, 1) either way
        }
        Assert.True(diagonal > 0.8 * total, $"bara {diagonal / total:P0} diagonalt");
    }

    [Fact]
    public void The_rows_cover_the_whole_shape()
    {
        // Every point of the rectangle is within half a stepover (plus the sampling) of a row point.
        var s = Shape();
        var path = Carve3DToolpaths.Generate(s, Finish(s, 45), 18).Centerlines[0];
        for (double x = s.X + 1; x < s.X + s.Width; x += 3.7)
            for (double y = s.Y + 1; y < s.Y + s.Height; y += 3.3)
            {
                double best = double.MaxValue;
                for (int i = 1; i < path.Count; i++) best = Math.Min(best, Distance(x, y, path[i - 1], path[i]));
                Assert.True(best < 0.5, $"({x:0.0}, {y:0.0}) är {best:0.00} mm från närmaste rad");
            }
    }

    [Fact]
    public void Zero_degrees_is_unchanged()
    {
        var s = Shape();
        var a = Carve3DToolpaths.Generate(s, Finish(s, 0), 18).Centerlines;
        var b = Carve3DToolpaths.Generate(s, Finish(s, 180), 18).Centerlines;
        Assert.Equal(a.SelectMany(x => x), b.SelectMany(x => x));
        // The rows run along X (the steps between them along the edge are short and in Y).
        double alongX = 0, total = 0;
        foreach (var c in a)
            for (int i = 1; i < c.Count; i++)
            {
                double dx = c[i].X - c[i - 1].X, dy = c[i].Y - c[i - 1].Y, len = Math.Sqrt(dx * dx + dy * dy);
                total += len; if (Math.Abs(dy) < 1e-9) alongX += len;
            }
        Assert.True(alongX > 0.9 * total);
    }

    private static CamOperation Rough(DesignShape s, double angle) => new()
    {
        ShapeId = s.Id, Kind = CamOperationKind.Carve3D, ToolKind = ToolKind.FlatEndMill, ToolDiameter = 6, TotalDepth = 6, DepthPerPass = 2, StepoverPercent = 40,
        UseTabs = false, SecondToolEnabled = true, SecondToolKind = ToolKind.BallNose, SecondToolDiameter = 3.175, RasterAngleDeg = angle,
    };

    [Theory]
    [InlineData(45)]
    [InlineData(90)]
    [InlineData(30)]
    public void Angled_roughing_leaves_the_allowance_stays_inside_and_runs_at_the_angle(double angle)
    {
        var s = Shape();
        var p = Carve3DToolpaths.Generate(s, Rough(s, angle), 18);
        Assert.Equal(new[] { 2.0, 4.0, 6.0 }, p.PassDepths);
        var map = Heightmap.Build(s);
        double a = angle * Math.PI / 180, along = 0, total = 0;
        for (int k = 0; k < p.Centerlines.Count; k++)
            for (int i = 0; i < p.Centerlines[k].Count; i++)
            {
                var q = p.Centerlines[k][i];
                Assert.InRange(q.X, s.X - 1e-6, s.X + s.Width + 1e-6);
                Assert.InRange(q.Y, s.Y - 1e-6, s.Y + s.Height + 1e-6);
                Assert.True(p.PathZ[k][i] >= map.At(q.X, q.Y) + Carve3DToolpaths.DefaultRoughAllowanceMm - 0.02, $"{q} z {p.PathZ[k][i]}");
                if (i == 0) continue;
                var o = p.Centerlines[k][i - 1];
                double dx = q.X - o.X, dy = q.Y - o.Y, len = Math.Sqrt(dx * dx + dy * dy);
                total += len;
                if (Math.Abs(dx * Math.Sin(a) - dy * Math.Cos(a)) < 0.02 * len + 1e-9) along += len;   // parallel to (cos a, sin a)
            }
        Assert.True(along > 0.8 * total, $"bara {along / total:P0} i {angle}°");
        // Reaches about as deep as along X (the deepest spots are at the edge, where the rows land differently).
        double deepest0 = Carve3DToolpaths.Generate(s, Rough(s, 0), 18).PathZ.SelectMany(z => z).Min();
        Assert.InRange(p.PathZ.SelectMany(z => z).Min(), deepest0 - 1, deepest0 + 1);
    }

    [Fact]
    public void Roughing_at_zero_degrees_runs_along_x()
    {
        var s = Shape();
        var a = Carve3DToolpaths.Generate(s, Rough(s, 0), 18);
        var b = Carve3DToolpaths.Generate(s, Rough(s, 180), 18);
        Assert.Equal(a.Centerlines.SelectMany(x => x), b.Centerlines.SelectMany(x => x));
        // Runs along X; only the short steps to the next row go another way.
        Assert.All(a.Centerlines.SelectMany(x => x.Zip(x.Skip(1))).Where(seg => Math.Abs(seg.First.Y - seg.Second.Y) > 1e-9), seg => Assert.True(PathMath.Distance(seg.First, seg.Second) <= 12 + 1e-9));
    }

    private static double Distance(double x, double y, CamPoint a, CamPoint b)
    {
        double dx = b.X - a.X, dy = b.Y - a.Y, l2 = dx * dx + dy * dy;
        double t = l2 < 1e-12 ? 0 : Math.Clamp(((x - a.X) * dx + (y - a.Y) * dy) / l2, 0, 1);
        double px = a.X + t * dx - x, py = a.Y + t * dy - y;
        return Math.Sqrt(px * px + py * py);
    }
}
