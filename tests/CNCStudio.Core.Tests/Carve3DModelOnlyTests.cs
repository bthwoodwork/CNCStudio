using System.Numerics;
using CNCStudio.Core.GCode;

namespace CNCStudio.Core.Tests;

/// <summary>"Bara modellen": 3D carving takes the model and a margin round its outline, not the whole box.</summary>
public class Carve3DModelOnlyTests
{
    /// <summary>An L, 100 × 100, 5 high with straight walls and a low point so its depth is 5: the box's back right part is empty.</summary>
    private static DesignShape Ell()
    {
        var t = new List<(Vector3, Vector3, Vector3)>();
        void Plate(float x0, float y0, float x1, float y1, float z)
        {
            var a = new Vector3(x0, y0, z); var b = new Vector3(x1, y0, z); var c = new Vector3(x1, y1, z); var d = new Vector3(x0, y1, z);
            t.Add((a, b, c)); t.Add((a, c, d));
        }
        Plate(0, 0, 100, 40, 3); Plate(0, 0, 40, 100, 3); Plate(10, 10, 30, 30, 5); Plate(0, 0, 40, 40, 0);
        return new DesignShape { Kind = ShapeKind.Rectangle, X = 40, Y = 40, Width = 100, Height = 100, Model = Model3D.FromStl(Stl.Write(t), "ell", 5) };
    }

    private static CamOperation Rough(DesignShape s, bool only, double angle = 0) => new()
    {
        ShapeId = s.Id, Kind = CamOperationKind.Carve3DRough, ToolName = "6 mm", ToolDiameter = 6, TotalDepth = 5, DepthPerPass = 2.5,
        StepoverPercent = 40, RasterAngleDeg = angle, UseTabs = false, ModelOnly = only,
    };

    private static CamOperation Finish(DesignShape s, bool only, double angle = 0, double d = 0.8) => new()
    {
        ShapeId = s.Id, Kind = CamOperationKind.Carve3DFinish, ToolName = "Konisk", ToolKind = ToolKind.TaperedBallNose, ToolAngleDeg = 11, ToolDiameter = d,
        TotalDepth = 5, DepthPerPass = 5, StepoverPercent = 50, RasterAngleDeg = angle, UseTabs = false, ModelOnly = only,
    };

    private static CamReport Review(DesignShape s, params CamOperation[] ops)
    {
        var doc = Document(s, ops);
        return new CamPlanner(ContourToolpaths.Generate).Review(doc, computeAll: true);
    }

    private static CncDocument Document(DesignShape s, params CamOperation[] ops)
    {
        var doc = new CncDocument { Name = "L" };
        doc.Motion.StockTopMachineZ = -40;
        doc.Shapes.Add(s);
        doc.CamOperations.AddRange(ops);
        return doc;
    }

    /// <summary>Distance from the L's outline (design coordinates, Y down: the L's corner is bottom left); 0 inside it.</summary>
    private static double Outside(CamPoint p)
    {
        static double Box(CamPoint p, double x0, double y0, double x1, double y1) =>
            Math.Sqrt(Math.Pow(Math.Max(0, Math.Max(x0 - p.X, p.X - x1)), 2) + Math.Pow(Math.Max(0, Math.Max(y0 - p.Y, p.Y - y1)), 2));
        return Math.Min(Box(p, 40, 100, 140, 140), Box(p, 40, 40, 80, 140));
    }

    /// <summary>The tool's positions in the material, every half millimetre along the paths (straight rows have points only at their ends).</summary>
    private static IEnumerable<(CamPoint P, double Z)> Cuts(ContourPreview p)
    {
        for (int k = 0; k < p.Centerlines.Count; k++)
            for (int i = 1; i < p.Centerlines[k].Count; i++)
            {
                var (a, b, za, zb) = (p.Centerlines[k][i - 1], p.Centerlines[k][i], p.PathZ[k][i - 1], p.PathZ[k][i]);
                int n = Math.Max(1, (int)Math.Ceiling(PathMath.Distance(a, b) / 0.5));
                for (int j = 0; j <= n; j++)
                {
                    double f = (double)j / n, z = za + (zb - za) * f;
                    if (z < -0.02) yield return (new CamPoint(a.X + (b.X - a.X) * f, a.Y + (b.Y - a.Y) * f), z);
                }
            }
    }

    [Theory]
    [InlineData(0)]
    [InlineData(45)]
    public void The_tool_stays_within_the_margin_and_reaches_the_base_all_round_the_model(double angle)
    {
        var s = Ell();
        foreach (var op in new[] { Rough(s, true, angle), Finish(s, true, angle) })
        {
            var cuts = Cuts(ContourToolpaths.Generate(s, op, 18)).ToList();
            double margin = Carve3DToolpaths.OutlineMargin(s, op), r = op.ToolDiameter / 2, floor = op.Kind == CamOperationKind.Carve3DRough ? -4.5 : -5;
            // No part of the tool's edge reaches the material left standing (it may round that material's corners), within the height map's cells.
            foreach (var c in cuts)
                for (int a = 0; a < 32; a++)
                {
                    var edge = new CamPoint(c.P.X + (r - 0.35) * Math.Cos(a * Math.PI / 16), c.P.Y + (r - 0.35) * Math.Sin(a * Math.PI / 16));
                    Assert.True(Outside(edge) <= margin + 1.5 * Heightmap.CellFor(s), $"{c.P}: the edge is {Outside(edge):0.##} mm outside, margin {margin:0.##}");
                }
            // Down at the base just outside every side – also where the model reaches the edge of its box.
            foreach (var (x, y) in new[] { (40.0, 90.0), (90.0, 140.0), (140.0, 120.0), (60.0, 40.0), (80.0, 70.0), (110.0, 100.0) })
                Assert.Contains(cuts, c => c.Z < floor + 0.05 && Outside(c.P) >= r - 0.2 && Math.Sqrt(Math.Pow(c.P.X - x, 2) + Math.Pow(c.P.Y - y, 2)) < margin);
        }
    }

    [Fact]
    public void Nothing_is_cut_in_the_empty_part_of_the_box_and_it_takes_less_time()
    {
        var s = Ell();
        double Length(bool only) { var p = ContourToolpaths.Generate(s, Finish(s, only), 18); return p.Centerlines.Sum(c => c.Zip(c.Skip(1), PathMath.Distance).Sum()); }
        Assert.DoesNotContain(Cuts(ContourToolpaths.Generate(s, Rough(s, true), 18)), c => c.P.X > 100 && c.P.Y < 80);
        Assert.Contains(Cuts(ContourToolpaths.Generate(s, Rough(s, false), 18)), c => c.P.X > 100 && c.P.Y < 80);
        Assert.True(Length(true) < Length(false));
    }

    [Fact]
    public void Roughing_and_finishing_must_take_the_same_area()
    {
        var s = Ell();
        bool Stopped(bool rough, bool finish, double d = 0.8) => Review(s, Rough(s, rough), Finish(s, finish, d: d)).AllFindings.Any(f => f.Code == "FinishOutsideRoughing" && f.Severity == CamSeverity.Critical);
        Assert.False(Stopped(false, false));
        Assert.False(Stopped(true, true));
        Assert.True(Stopped(true, false));
        Assert.True(Stopped(false, true));
        Assert.True(Stopped(true, true, d: 10));         // a finishing tool that does not fit in what the roughing cleared
        Assert.False(Stopped(false, false, d: 10));
    }

    [Fact]
    public void The_programs_pass_the_gcode_check_and_the_choice_is_saved()
    {
        var s = Ell();
        var doc = Document(s, Rough(s, true), Finish(s, true));
        var (jobs, blocking) = GCodeGenerator.GenerateByTool(doc, new CamPlanner(ContourToolpaths.Generate).Review(doc, computeAll: true));
        Assert.Empty(blocking);
        Assert.Equal(2, jobs.Count);
        Assert.All(jobs, j => Assert.True(j.Result.Success, string.Join("; ", j.Result.BlockingReasons.Concat(j.Result.VerifierIssues))));
        string file = Path.GetTempFileName();
        try { DocumentStorage.Save(file, doc); Assert.All(DocumentStorage.Load(file).CamOperations, o => Assert.True(o.ModelOnly)); }
        finally { File.Delete(file); }
    }

    /// <summary>A plate with a raised middle: at the deeper levels only a strip along each side is left to rough.</summary>
    private static DesignShape Ridge()
    {
        var t = new List<(Vector3, Vector3, Vector3)>();
        void Plate(float x0, float x1, float z) { var a = new Vector3(x0, 0, z); var b = new Vector3(x1, 0, z); var c = new Vector3(x1, 100, z); var d = new Vector3(x0, 100, z); t.Add((a, b, c)); t.Add((a, c, d)); }
        Plate(0, 20, 0); Plate(20, 80, 5); Plate(80, 100, 0);
        return new DesignShape { Kind = ShapeKind.Rectangle, X = 40, Y = 40, Width = 100, Height = 100, Model = Model3D.FromStl(Stl.Write(t), "ridge", 5) };
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Roughing_finishes_one_side_before_the_other(bool only)
    {
        var s = Ridge();
        var p = ContourToolpaths.Generate(s, Rough(s, only), 18);
        double between = p.Centerlines.Zip(p.Centerlines.Skip(1), (a, b) => PathMath.Distance(a[^1], b[0])).Sum();
        // Two levels and two sides: a few crossings, not one for each of the 40 rows.
        Assert.True(between < 600, $"{between:0} mm between the paths");
        Assert.True(p.Centerlines.Count <= 8, $"{p.Centerlines.Count} paths");
    }

    [Theory]
    [InlineData(0)]
    [InlineData(45)]
    public void Finishing_covers_the_whole_model_without_gouging_or_climbing_the_material_around_it(double angle)
    {
        var s = Ell();
        var op = Finish(s, true, angle);
        var p = ContourToolpaths.Generate(s, op, 18);
        var map = Heightmap.Build(s);
        var cuts = Cuts(p).ToList();
        // Near the outline the model is at most 2 below the top and the base 5: nothing outside the model is at the top.
        Assert.All(cuts, c => Assert.True(c.Z >= map.At(c.P.X, c.P.Y) - 0.05 || Outside(c.P) > 0));
        Assert.DoesNotContain(cuts, c => Outside(c.P) > 1.5 && c.Z > -4.5);
        var seen = cuts.Select(c => ((int)Math.Floor(c.P.X), (int)Math.Floor(c.P.Y))).ToHashSet();
        for (int x = 41; x < 139; x++)
            for (int y = 41; y < 139; y++)
            {
                var q = new CamPoint(x + 0.5, y + 0.5);
                if (Outside(q) > 0 || x is >= 48 and <= 72 && y is >= 108 and <= 132) continue;      // the raised square is level with the material
                Assert.True(seen.Contains((x, y)), $"({x}, {y}) is not finished");
            }
    }

    [Fact]
    public void Changing_the_choice_recomputes_the_path()
    {
        var s = Ell();
        Assert.NotEqual(CamPlanner.Fingerprint(s, Rough(s, true), 18), CamPlanner.Fingerprint(s, Rough(s, false), 18));
    }
}
