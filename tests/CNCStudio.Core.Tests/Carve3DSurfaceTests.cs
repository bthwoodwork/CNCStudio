using System.Numerics;

namespace CNCStudio.Core.Tests;

/// <summary>3D finishing leaves surfaces level with the material alone (a flat top around a bowl).</summary>
public class Carve3DSurfaceTests
{
    /// <summary>A 80 × 80 block, 18 high, with a round bowl 8 deep in its flat top (like "3D Test").</summary>
    private static DesignShape Bowl()
    {
        var t = new List<(Vector3, Vector3, Vector3)>();
        const int n = 60; const float half = 40, top = 18, radius = 26, deep = 8;
        float H(float x, float y) { float d = MathF.Sqrt(x * x + y * y); return d >= radius ? top : top - deep * (1 - d * d / (radius * radius)); }
        float step = 2 * half / n;
        for (int j = 0; j < n; j++)
            for (int i = 0; i < n; i++)
            {
                float xa = -half + i * step, xb = xa + step, ya = -half + j * step, yb = ya + step;
                var a = new Vector3(xa, ya, H(xa, ya)); var b = new Vector3(xb, ya, H(xb, ya)); var c = new Vector3(xb, yb, H(xb, yb)); var d = new Vector3(xa, yb, H(xa, yb));
                t.Add((a, b, c)); t.Add((a, c, d));
            }
        var model = Model3D.FromStl(Stl.Write(t), "skål", deep);   // only the top: its height is the bowl
        return new DesignShape { Kind = ShapeKind.Rectangle, X = 10, Y = 10, Width = 80, Height = 80, Model = model };
    }

    private static CamOperation Finish(DesignShape s) => CamSecondPass.For(new CamOperation
    {
        ShapeId = s.Id, Kind = CamOperationKind.Carve3D, ToolKind = ToolKind.BallNose, ToolDiameter = 6, TotalDepth = 8, DepthPerPass = 2, StepoverPercent = 40,
        UseTabs = false, SecondToolEnabled = true, SecondToolKind = ToolKind.BallNose, SecondToolDiameter = 6, SecondStepoverMm = 0.6,
    })!;

    private static double Length(IEnumerable<IReadOnlyList<CamPoint>> paths) =>
        paths.Sum(c => Enumerable.Range(1, c.Count - 1).Sum(i => Math.Sqrt(Math.Pow(c[i].X - c[i - 1].X, 2) + Math.Pow(c[i].Y - c[i - 1].Y, 2))));

    [Fact]
    public void Finishing_stays_in_the_bowl_and_leaves_the_flat_top_alone()
    {
        var s = Bowl();
        var p = Carve3DToolpaths.Generate(s, Finish(s), 18);
        Assert.True(p.Centerlines.Count > 1);                       // cut into runs at the flat top
        double cx = s.X + 40, cy = s.Y + 40;
        foreach (var c in p.Centerlines)
            foreach (var q in c)
                Assert.True(Math.Sqrt((q.X - cx) * (q.X - cx) + (q.Y - cy) * (q.Y - cy)) < 26 + 3 + 0.5, $"{q} utanför skålen");   // the rim + the ball's radius
        // Far shorter than a zig-zag over the whole 80 × 80 (≈ 80 · 80 / 0.6 mm).
        Assert.True(Length(p.Centerlines) < 0.45 * 80 * 80 / 0.6, $"{Length(p.Centerlines):0} mm");
        // Every point of the bowl that the ball reaches is still covered.
        var map = Heightmap.Build(s);
        for (double x = cx - 22; x <= cx + 22; x += 3.1)
            for (double y = cy - 22; y <= cy + 22; y += 2.9)
            {
                if (Math.Sqrt((x - cx) * (x - cx) + (y - cy) * (y - cy)) > 22) continue;
                double best = p.Centerlines.Min(c => Enumerable.Range(1, c.Count - 1).Min(i => Dist(x, y, c[i - 1], c[i])));
                Assert.True(best < 0.35, $"({x:0.0}, {y:0.0}) är {best:0.00} mm från närmaste rad");
            }
        // Never below the surface.
        for (int k = 0; k < p.Centerlines.Count; k++)
            for (int i = 0; i < p.Centerlines[k].Count; i++)
                Assert.True(p.PathZ[k][i] >= map.At(p.Centerlines[k][i].X, p.Centerlines[k][i].Y) - 0.02);
    }

    private static double Dist(double x, double y, CamPoint a, CamPoint b)
    {
        double dx = b.X - a.X, dy = b.Y - a.Y, l2 = dx * dx + dy * dy;
        double t = l2 < 1e-12 ? 0 : Math.Clamp(((x - a.X) * dx + (y - a.Y) * dy) / l2, 0, 1);
        return Math.Sqrt(Math.Pow(a.X + t * dx - x, 2) + Math.Pow(a.Y + t * dy - y, 2));
    }

    [Fact]
    public void The_links_between_runs_cross_just_above_the_material_top()
    {
        var s = Bowl();
        var p = Carve3DToolpaths.Generate(s, Finish(s), 18);
        Assert.All(p.LinkStockTop!.Skip(1), l => Assert.True(l is double z && z <= 0 && z > -0.5, $"länk {l}"));
    }

    [Fact]
    public void A_model_that_fills_its_box_is_still_one_zig_zag()
    {
        // The pyramid's tip touches the material top only at one point and along the edge band: ridden over, no lifts.
        var a = new Vector3(0, 0, 0); var b = new Vector3(100, 0, 0); var c = new Vector3(100, 100, 0); var d = new Vector3(0, 100, 0); var top = new Vector3(50, 50, 20);
        var stl = Stl.Write(new[] { (a, b, top), (b, c, top), (c, d, top), (d, a, top), (a, c, b), (a, d, c) });
        var s = new DesignShape { Kind = ShapeKind.Rectangle, X = 20, Y = 20, Width = 60, Height = 60, Model = Model3D.FromStl(stl, "pyramid", 6) };
        var p = Carve3DToolpaths.Generate(s, Finish(s), 18);
        Assert.True(p.Centerlines.Count <= 3, $"{p.Centerlines.Count} banor");
    }
}
