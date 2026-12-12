using System.Numerics;
using CNCStudio.Core.GCode;

namespace CNCStudio.Core.Tests;

/// <summary>Rest machining: a finer tool after a larger one cuts only where the larger end could not get down.</summary>
public class Carve3DRestTests
{
    private const double GrooveFrom = 28, GrooveTo = 30;

    /// <summary>A 60 × 60 plate 6 high with a groove 2 wide and 4 deep along Y at x 28–30, and a low corner so the depth is 6.</summary>
    private static DesignShape Grooved()
    {
        var t = new List<(Vector3, Vector3, Vector3)>();
        void Plate(float x0, float y0, float x1, float y1, float z)
        {
            var a = new Vector3(x0, y0, z); var b = new Vector3(x1, y0, z); var c = new Vector3(x1, y1, z); var d = new Vector3(x0, y1, z);
            t.Add((a, b, c)); t.Add((a, c, d));
        }
        Plate(0, 0, (float)GrooveFrom, 60, 6); Plate((float)GrooveTo, 0, 60, 60, 6); Plate((float)GrooveFrom, 0, (float)GrooveTo, 60, 2);
        Plate(0, 0, 0.5f, 0.5f, 0);
        return new DesignShape { Kind = ShapeKind.Rectangle, X = 10, Y = 10, Width = 60, Height = 60, Model = Model3D.FromStl(Stl.Write(t), "groove", 6) };
    }

    private static CamOperation Ball(DesignShape s, CamOperationKind kind, double stepover) => new()
    {
        ShapeId = s.Id, Kind = kind, ToolName = "Kula 6", ToolKind = ToolKind.BallNose, ToolDiameter = 6, TotalDepth = 6, DepthPerPass = 2,
        StepoverPercent = stepover, UseTabs = false, ModelOnly = true,
    };

    private static CamOperation Fine(DesignShape s, bool rest) => new()
    {
        ShapeId = s.Id, Kind = CamOperationKind.Carve3DFinish, ToolName = "Konisk", ToolKind = ToolKind.TaperedBallNose, ToolAngleDeg = 11, ToolDiameter = 0.8,
        TotalDepth = 6, DepthPerPass = 1, StepoverPercent = 50, UseTabs = false, ModelOnly = true, RestMachining = rest,
    };

    private static CamReport Review(DesignShape s, params CamOperation[] ops)
    {
        var doc = new CncDocument { Name = "Spår" };
        doc.Motion.StockTopMachineZ = -40;
        doc.Shapes.Add(s);
        doc.CamOperations.AddRange(ops);
        return new CamPlanner(ContourToolpaths.Generate).Review(doc, computeAll: true);
    }

    [Fact]
    public void The_larger_ball_leaves_the_narrow_groove_and_nothing_else()
    {
        var s = Grooved();
        var map = Heightmap.Build(s);
        var left = Carve3DToolpaths.RestLeft(map, new RestTool(ToolKind.BallNose, 6, 0, 0.6), 6);
        double At(float[] z, double x, double y) => z[(int)((y - map.Y0) / map.Cell) * map.Nx + (int)((x - map.X0) / map.Cell)];
        // In the groove a 6 mm ball reaches only about r - sqrt(r² - 1²) = 0.17 mm down into the 4 mm deep slot.
        double centre = s.X + (GrooveFrom + GrooveTo) / 2;
        Assert.InRange(At(left, centre, s.Y + 30) - At(map.Z, centre, s.Y + 30), 3.5, 4.0);
        // On the plate away from it, and in the open: nothing left.
        Assert.Equal(At(map.Z, s.X + 10, s.Y + 30), At(left, s.X + 10, s.Y + 30), 3);
        Assert.Equal(At(map.Z, s.X + 50, s.Y + 30), At(left, s.X + 50, s.Y + 30), 3);
    }

    [Fact]
    public void Rest_machining_cuts_only_along_the_groove_in_steps()
    {
        var s = Grooved();
        var ball = Ball(s, CamOperationKind.Carve3DFinish, 10);
        var report = Review(s, Ball(s, CamOperationKind.Carve3DRough, 40), ball, Fine(s, rest: true));
        var result = report.Operations.Last();
        Assert.DoesNotContain(result.Findings, f => f.Severity == CamSeverity.Critical);
        var rest = result.Preview!;
        Assert.Contains("Restfräsning efter Ø 6 mm", rest.Warning);
        // Every cut is in the groove or at the foot of the plate's outer wall, where the ball's round end leaves a fillet –
        // within the fine tool's radius, a row and a cell or two of them. Nothing on the plate's top.
        bool InGroove(CamPoint q) => q.X - s.X > GrooveFrom - 2 && q.X - s.X < GrooveTo + 2;
        bool AtFoot(CamPoint q) => Math.Min(Math.Min(Math.Abs(q.X - s.X), Math.Abs(q.X - s.X - 60)), Math.Min(Math.Abs(q.Y - s.Y), Math.Abs(q.Y - s.Y - 60))) < 3.5;
        var cuts = Points(rest).Where(c => c.Z < -0.05).ToList();
        Assert.NotEmpty(cuts);
        Assert.All(cuts, c => Assert.True(InGroove(c.P) || AtFoot(c.P), $"cut at ({c.P.X - s.X:0.0}, {c.P.Y - s.Y:0.0}) z {c.Z:0.00}"));
        // The groove (4 mm, of which the larger ball took about 0.2) is taken in steps of at most 1 mm, each run over it no
        // deeper than the step: 1.2, 2.2, 3.2 mm and then its bottom.
        var levels = Enumerable.Range(0, rest.Centerlines.Count)
            .Select(k => Enumerable.Range(0, rest.Centerlines[k].Count).Where(i => InGroove(rest.Centerlines[k][i]) && !AtFoot(rest.Centerlines[k][i]))
                .Select(i => rest.PathZ![k][i]).DefaultIfEmpty(0).Min())
            .Where(z => z < -0.05).Distinct().OrderByDescending(z => z).ToList();
        Assert.Contains(levels, z => z is > -1.4 and < -1.0);
        Assert.Contains(levels, z => z is > -2.4 and < -2.0);
        Assert.Contains(levels, z => z is > -3.4 and < -3.0);
        Assert.Equal(-4, levels.Min(), 1);
    }

    [Fact]
    public void Two_programs_one_per_tool_pass_the_gcode_check_and_the_choice_is_saved()
    {
        var s = Grooved();
        var doc = new CncDocument { Name = "Spår" };
        doc.Motion.StockTopMachineZ = -40;
        doc.Shapes.Add(s);
        doc.CamOperations.AddRange(new[] { Ball(s, CamOperationKind.Carve3DRough, 40), Ball(s, CamOperationKind.Carve3DFinish, 10), Fine(s, rest: true) });
        var (jobs, blocking) = GCodeGenerator.GenerateByTool(doc, new CamPlanner(ContourToolpaths.Generate).Review(doc, computeAll: true));
        Assert.Empty(blocking);
        Assert.Equal(2, jobs.Count);                                      // 6 mm ball (rough + finish), then the 0.8 mm tapered
        Assert.All(jobs, j => Assert.True(j.Result.Success, string.Join("; ", j.Result.BlockingReasons.Concat(j.Result.VerifierIssues))));
        string file = Path.GetTempFileName();
        try
        {
            DocumentStorage.Save(file, doc);
            var loaded = DocumentStorage.Load(file).CamOperations;
            Assert.True(loaded[2].RestMachining);
            Assert.All(loaded, o => Assert.Null(o.RestFrom));            // found again when toolpaths are made, never saved
        }
        finally { File.Delete(file); }
    }

    [Fact]
    public void Rest_machining_needs_a_larger_finish_before_it()
    {
        var s = Grooved();
        var alone = Review(s, Ball(s, CamOperationKind.Carve3DRough, 40), Fine(s, rest: true)).Operations.Last();
        Assert.Contains(alone.Findings, f => f.Code == "RestWithoutFinish" && f.Severity == CamSeverity.Critical);
        Assert.Null(alone.Preview);
        // Deep steps for a thin tool are warned about.
        var deep = Fine(s, rest: true); deep.DepthPerPass = 2;
        var warned = Review(s, Ball(s, CamOperationKind.Carve3DRough, 40), Ball(s, CamOperationKind.Carve3DFinish, 10), deep).Operations.Last();
        Assert.Contains(warned.Findings, f => f.Code == "RestDeepSteps");
    }

    [Fact]
    public void The_finish_it_follows_is_the_finest_larger_one()
    {
        var s = Grooved();
        var six = Ball(s, CamOperationKind.Carve3DFinish, 10);
        var three = Ball(s, CamOperationKind.Carve3DFinish, 10); three.Id = Guid.NewGuid(); three.ToolDiameter = 3;
        var fine = Fine(s, rest: true);
        var otherRest = Fine(s, rest: true); otherRest.Id = Guid.NewGuid(); otherRest.ToolDiameter = 2;
        Assert.Same(three, CamPlanner.RestSource(fine, new[] { six, three, otherRest, fine }));
        Assert.Null(CamPlanner.RestSource(fine, new[] { fine, Fine(s, rest: false) }));       // a same-size or smaller tool is no source
    }

    [Fact]
    public void Finishing_with_the_roughing_tool_at_a_finer_stepover_stays_within_the_roughing()
    {
        var s = Grooved();
        Assert.True(Carve3DToolpaths.FinishWithinRoughing(s, Ball(s, CamOperationKind.Carve3DRough, 40), Ball(s, CamOperationKind.Carve3DFinish, 10)));
        var report = Review(s, Ball(s, CamOperationKind.Carve3DRough, 40), Ball(s, CamOperationKind.Carve3DFinish, 10));
        Assert.DoesNotContain(report.Operations.SelectMany(o => o.Findings), f => f.Code == "FinishOutsideRoughing");
    }

    private static IEnumerable<(CamPoint P, double Z)> Points(ContourPreview p)
    {
        for (int k = 0; k < p.Centerlines.Count; k++)
            for (int i = 0; i < p.Centerlines[k].Count; i++) yield return (p.Centerlines[k][i], p.PathZ![k][i]);
    }
}
