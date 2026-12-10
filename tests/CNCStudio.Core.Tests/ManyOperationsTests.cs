using System.Numerics;
using CNCStudio.Core.GCode;

namespace CNCStudio.Core.Tests;

/// <summary>Any number of operations on one shape, each with its own tool and all its own settings.</summary>
public class ManyOperationsTests
{
    private static readonly DateTime Now = new(2026, 1, 2, 3, 4, 5);

    private static (CncDocument Doc, DesignShape Shape) Rect()
    {
        var doc = new CncDocument { Name = "Flera", MaterialWidth = 160, MaterialHeight = 140, MaterialThickness = 12 };
        doc.Machine.Spindle = SpindleControl.Grbl;
        doc.Motion.StockTopMachineZ = -40;
        var s = new DesignShape { Kind = ShapeKind.Rectangle, X = 40, Y = 40, Width = 60, Height = 50 };
        doc.Shapes.Add(s);
        return (doc, s);
    }

    private static (CncDocument Doc, DesignShape Shape) Pyramid()
    {
        var (doc, s) = Rect();
        var a = new Vector3(0, 0, 0); var b = new Vector3(100, 0, 0); var c = new Vector3(100, 100, 0); var d = new Vector3(0, 100, 0); var top = new Vector3(50, 50, 20);
        s.Model = Model3D.FromStl(Stl.Write(new[] { (a, b, top), (b, c, top), (c, d, top), (d, a, top), (a, c, b), (a, d, c) }), "pyramid", 5);
        return (doc, s);
    }

    private static CamOperation Op(DesignShape s, CamOperationKind kind, string tool, double diameter, double depth = 4, double feed = 1000) => new()
    { ShapeId = s.Id, Kind = kind, ToolName = tool, ToolDiameter = diameter, TotalDepth = depth, DepthPerPass = 2, UseTabs = false, FeedRate = feed };

    private static CamReport Review(CncDocument doc) => new CamPlanner(ContourToolpaths.Generate).Review(doc, computeAll: true);

    private static IReadOnlyList<GCodeJob> Jobs(CncDocument doc)
    {
        var (jobs, reasons) = GCodeGenerator.GenerateByTool(doc, Review(doc), Now);
        Assert.True(reasons.Count == 0, string.Join("\n", reasons));
        Assert.All(jobs, j => Assert.True(j.Result.Success, string.Join("\n", j.Result.BlockingReasons.Concat(j.Result.VerifierIssues))));
        return jobs;
    }

    [Fact]
    public void Four_tools_on_one_shape_give_four_programs_each_with_its_own_settings()
    {
        var (doc, s) = Rect();
        doc.CamOperations.Add(Op(s, CamOperationKind.Pocket, "8 mm", 8, feed: 1800));
        doc.CamOperations.Add(Op(s, CamOperationKind.PocketRest, "3 mm", 3, feed: 900));
        doc.CamOperations.Add(Op(s, CamOperationKind.PocketRest, "1 mm", 1, feed: 400));
        doc.CamOperations.Add(Op(s, CamOperationKind.Outside, "6 mm", 6, feed: 1500));
        var jobs = Jobs(doc);
        Assert.Equal(new[] { "8 mm", "3 mm", "1 mm", "6 mm" }, jobs.Select(j => j.ToolLabel));
        foreach (var (job, feed) in jobs.Zip(new[] { "F1800", "F900", "F400", "F1500" }))
            Assert.Contains(job.Result.Lines, l => l.Split(' ').Contains(feed));
    }

    [Fact]
    public void Each_operation_keeps_its_own_toolpath_in_the_cache()
    {
        var (doc, s) = Rect();
        doc.CamOperations.Add(Op(s, CamOperationKind.Inside, "6 mm", 6));
        doc.CamOperations.Add(Op(s, CamOperationKind.Inside, "3 mm", 3));
        var planner = new CamPlanner(ContourToolpaths.Generate);
        var first = planner.Review(doc, computeAll: true);
        Assert.Equal(43, first.Operations[0].Preview!.Centerline.Min(p => p.X), 6);
        Assert.Equal(41.5, first.Operations[1].Preview!.Centerline.Min(p => p.X), 6);
        planner.Review(doc, computeAll: true);
        Assert.Equal(2, planner.GenerationCount);                       // the same kind on the same shape: still two slots
        doc.CamOperations[1].ToolDiameter = 4;
        planner.Review(doc, computeAll: true);
        Assert.Equal(3, planner.GenerationCount);                       // only the changed one
    }

    [Fact]
    public void A_shapes_operations_run_in_their_order_even_when_a_tool_comes_back()
    {
        var (doc, s) = Rect();
        doc.CamOperations.Add(Op(s, CamOperationKind.Pocket, "6 mm", 6, depth: 2));
        doc.CamOperations.Add(Op(s, CamOperationKind.Pocket, "3 mm", 3, depth: 3));
        doc.CamOperations.Add(Op(s, CamOperationKind.Pocket, "6 mm", 6, depth: 4));
        Assert.Equal(new[] { "6 mm", "3 mm", "6 mm" }, Jobs(doc).Select(j => j.ToolLabel));
        var report = Review(doc);
        var tree = CamTree.Build(doc, report);
        Assert.Equal(new[] { 2.0, 3, 4 }, tree.Programs.Select(p => Assert.Single(p.Operations).Operation.TotalDepth));   // the tree shows the same programs
    }

    [Fact]
    public void Shapes_with_the_same_tools_still_share_programs()
    {
        var (doc, s) = Rect();
        s.Width = 40;
        var t = new DesignShape { Kind = ShapeKind.Rectangle, X = 100, Y = 40, Width = 40, Height = 50 };
        doc.Shapes.Add(t);
        foreach (var shape in new[] { s, t })
        {
            doc.CamOperations.Add(Op(shape, CamOperationKind.Pocket, "6 mm", 6));
            doc.CamOperations.Add(Op(shape, CamOperationKind.PocketRest, "2 mm", 2));
        }
        var jobs = Jobs(doc);
        Assert.Equal(new[] { "6 mm", "2 mm" }, jobs.Select(j => j.ToolLabel));
        Assert.All(jobs, j => Assert.Equal(2, j.Operations.Count));
    }

    [Fact]
    public void Each_smaller_rest_cutter_takes_only_what_the_one_before_left()
    {
        var (doc, s) = Rect();
        var big = Op(s, CamOperationKind.Pocket, "12 mm", 12);
        var mid = Op(s, CamOperationKind.PocketRest, "6 mm", 6);
        var small = Op(s, CamOperationKind.PocketRest, "2 mm", 2);
        double Length(params CamOperation[] ops)
        {
            doc.CamOperations = ops.ToList();
            var r = Review(doc).ForOperation(small.Id)!;
            Assert.True(r.Analyzed, string.Join("; ", r.Findings.Select(f => f.Message)));
            return r.Preview!.Centerlines.Sum(c => c.Zip(c.Skip(1), (p, q) => Math.Sqrt((p.X - q.X) * (p.X - q.X) + (p.Y - q.Y) * (p.Y - q.Y))).Sum());
        }
        Assert.True(Length(big, mid, small) < 0.6 * Length(big, small));
    }

    [Theory]
    [InlineData(8, 3)]
    [InlineData(6, 3.175)]
    [InlineData(6, 1)]
    public void Details_after_a_pocket_reach_into_every_corner_and_stay_inside_the_pocket(double big, double small)
    {
        var (doc, s) = Rect();
        doc.CamOperations.Add(Op(s, CamOperationKind.Pocket, "Stor", big));
        doc.CamOperations.Add(Op(s, CamOperationKind.PocketRest, "Liten", small));
        var r = Review(doc).Operations[1];
        Assert.True(r.Analyzed, string.Join("; ", r.Findings.Select(f => f.Message)));
        var points = r.Preview!.Centerlines.SelectMany(c => c).ToList();
        double e = small / 2;
        foreach (var (x, y) in new[] { (40 + e, 40 + e), (100 - e, 40 + e), (40 + e, 90 - e), (100 - e, 90 - e) })
            Assert.True(points.Min(p => Math.Sqrt((p.X - x) * (p.X - x) + (p.Y - y) * (p.Y - y))) < 0.05);
        Assert.All(points, p => Assert.True(p.X > 40 + e - 0.02 && p.X < 100 - e + 0.02 && p.Y > 40 + e - 0.02 && p.Y < 90 - e + 0.02));
        Assert.DoesNotContain(points, p => Math.Abs(p.X - 70) < 10 && Math.Abs(p.Y - 65) < 10);     // not the whole pocket again
    }

    [Fact]
    public void A_rest_operation_without_a_larger_cutter_before_it_is_refused_with_the_reason()
    {
        var (doc, s) = Rect();
        var rest = Op(s, CamOperationKind.PocketRest, "3 mm", 3);
        foreach (var ops in new[]
                 {
                     new[] { rest }, new[] { rest, Op(s, CamOperationKind.Pocket, "6 mm", 6) },                  // none, or after it
                     new[] { Op(s, CamOperationKind.Pocket, "2 mm", 2), rest },                                  // smaller
                     new[] { Op(s, CamOperationKind.Pocket, "6 mm", 6, depth: 2), rest }                         // not as deep
                 })
        {
            doc.CamOperations = ops.ToList();
            var r = Review(doc).ForOperation(rest.Id)!;
            Assert.False(r.Analyzed);
            Assert.Contains(r.Findings, f => f.Severity == CamSeverity.Critical && f.Message.Contains("före den i listan"));
        }
    }

    [Fact]
    public void A_3d_model_can_be_roughed_once_and_finished_twice()
    {
        var (doc, s) = Pyramid();
        var rough = Op(s, CamOperationKind.Carve3DRough, "6 mm", 6, depth: 5);
        var fine = Op(s, CamOperationKind.Carve3DFinish, "3 mm kula", 3, depth: 5); fine.ToolKind = ToolKind.BallNose; fine.StepoverPercent = 20;
        var finer = Op(s, CamOperationKind.Carve3DFinish, "1 mm kula", 1, depth: 5); finer.ToolKind = ToolKind.BallNose; finer.StepoverPercent = 50; finer.RasterAngleDeg = 90;
        doc.CamOperations.AddRange(new[] { rough, fine, finer });
        Assert.Equal(new[] { "6 mm", "3 mm kula", "1 mm kula" }, Jobs(doc).Select(j => j.ToolLabel));
        var report = Review(doc);
        Assert.DoesNotContain(report.AllFindings, f => f.Code == "FinishWithoutRoughing");
        doc.CamOperations.Remove(rough);
        Assert.Contains(Review(doc).AllFindings, f => f.Code == "FinishWithoutRoughing" && f.Severity == CamSeverity.Warning);
    }

    public static TheoryData<string> Old => new() { "pocket", "vcarve", "3d", "chamfer", "both" };

    private static (CncDocument Doc, CamOperation Op) OldProject(string which)
    {
        var (doc, s) = which == "3d" ? Pyramid() : Rect();
        var op = Op(s, which switch { "vcarve" => CamOperationKind.VCarve, "3d" => CamOperationKind.Carve3D, "chamfer" => CamOperationKind.Outside, _ => CamOperationKind.Pocket },
            "Stora", 8, depth: which == "3d" ? 5 : 4, feed: 1700);
        op.Plunge = which == "pocket" ? PlungeMode.Ramp : PlungeMode.Vertical;
        if (which == "vcarve") { op.ToolKind = ToolKind.VBit; op.ToolDiameter = 12.7; }
        if (which != "chamfer")
        {
            op.SecondToolEnabled = true; op.SecondToolName = "Lilla"; op.SecondToolDiameter = 3; op.SecondDepthPerPass = 1.5;
            op.SecondFeedRate = 610; op.SecondPlungeRate = 120; op.SecondSpindleRpm = 21000;
            op.SecondToolKind = which == "3d" ? ToolKind.BallNose : ToolKind.FlatEndMill;
            if (which == "3d") { op.SecondStepoverMm = 0.5; op.RasterAngleDeg = 30; op.RoughAllowanceMm = 0.7; }
        }
        if (which is "chamfer" or "both")
        { op.ChamferEnabled = true; op.ChamferToolName = "V 90"; op.ChamferWidthMm = 1.2; op.ChamferFeedRate = 710; op.ChamferPlungeRate = 140; op.ChamferSpindleRpm = 12000; }
        doc.CamOperations.Add(op);
        return (doc, op);
    }

    [Theory, MemberData(nameof(Old))]
    public void An_older_project_with_a_second_tool_opens_as_separate_operations_with_the_same_gcode(string which)
    {
        var (doc, op) = OldProject(which);
        var before = Jobs(doc).Select(j => j.Result.Text).ToList();
        string path = Path.Combine(Path.GetTempPath(), $"cnc-ops-{Guid.NewGuid():N}.json");
        try
        {
            DocumentStorage.Save(path, doc);
            var opened = DocumentStorage.Load(path);
            Assert.Equal(which == "both" ? 3 : 2, opened.CamOperations.Count);
            Assert.All(opened.CamOperations, o => Assert.False(o.SecondToolEnabled || o.ChamferEnabled));
            Assert.Contains(opened.CamOperations, o => o.Id == op.Id);
            Assert.Equal(before, Jobs(opened).Select(j => j.Result.Text));
            DocumentStorage.Save(path, opened);                          // and again, as it is saved now
            var again = DocumentStorage.Load(path);
            Assert.Equal(opened.CamOperations.Select(o => o.Id), again.CamOperations.Select(o => o.Id));
            Assert.Equal(before, Jobs(again).Select(j => j.Result.Text));
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void Operations_without_or_with_the_same_identity_get_their_own_when_opened()
    {
        var (doc, s) = Rect();
        doc.CamOperations.Add(Op(s, CamOperationKind.Pocket, "6 mm", 6));
        doc.CamOperations.Add(Op(s, CamOperationKind.Outside, "6 mm", 6));
        doc.CamOperations[1].Id = doc.CamOperations[0].Id;
        string path = Path.Combine(Path.GetTempPath(), $"cnc-ops-{Guid.NewGuid():N}.json");
        try
        {
            DocumentStorage.Save(path, doc);
            Assert.Equal(2, DocumentStorage.Load(path).CamOperations.Select(o => o.Id).Distinct().Count());
        }
        finally { File.Delete(path); }
        Assert.NotEqual(doc.CamOperations[0].Id, doc.CamOperations[0].CopyFor(s.Id).Id);
        Assert.Equal(doc.CamOperations[0].Id, doc.CamOperations[0].Clone().Id);
    }

    [Fact]
    public void A_new_operation_goes_where_it_belongs()
    {
        var (_, s) = Rect();
        var ops = new List<CamOperation> { Op(s, CamOperationKind.PocketRest, "2 mm", 2), Op(s, CamOperationKind.Inside, "6 mm", 6) };
        CamSecondPass.Insert(ops, Op(s, CamOperationKind.Pocket, "6 mm", 6));
        CamSecondPass.Insert(ops, Op(s, CamOperationKind.Chamfer, "V", 12.7));
        CamSecondPass.Insert(ops, Op(s, CamOperationKind.Drill, "3 mm", 3));
        Assert.Equal(new[] { CamOperationKind.Chamfer, CamOperationKind.Pocket, CamOperationKind.PocketRest, CamOperationKind.Inside, CamOperationKind.Drill }, ops.Select(o => o.Kind));
        Assert.Equal(CamOperationKind.Inside, CamSecondPass.MainOperation(ops, s.Id)!.Kind);
    }
}
