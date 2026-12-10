using CNCStudio.Core.GCode;

namespace CNCStudio.Core.Tests;

/// <summary>An operation with two tools: each has its own feed, plunge and speed, all the way to its program.</summary>
public class TwoToolSpeedsTests
{
    private static CncDocument Doc(Action<CamOperation> set)
    {
        var doc = new CncDocument { Name = "Två fräsar", MaterialWidth = 120, MaterialHeight = 100, MaterialThickness = 12 };
        doc.Machine.Spindle = SpindleControl.Grbl;
        doc.Motion.StockTopMachineZ = -40;
        var s = new DesignShape { Kind = ShapeKind.Rectangle, X = 30, Y = 20, Width = 50, Height = 40 };
        doc.Shapes.Add(s);
        var op = new CamOperation { ShapeId = s.Id, Kind = CamOperationKind.Pocket, ToolName = "6 mm", ToolDiameter = 6, TotalDepth = 4, DepthPerPass = 2,
            UseTabs = false, FeedRate = 1500, PlungeRate = 400, SpindleRpm = 18000 };
        set(op);
        doc.CamOperations.Add(op);
        return doc;
    }

    private static void Details(CamOperation op)
    {
        op.SecondToolEnabled = true; op.SecondToolName = "2 mm"; op.SecondToolDiameter = 2; op.SecondDepthPerPass = 1;
        op.SecondFeedRate = 620; op.SecondPlungeRate = 130; op.SecondSpindleRpm = 23000;
    }

    private static void Chamfer(CamOperation op)
    {
        op.ChamferEnabled = true; op.ChamferToolName = "V 90"; op.ChamferToolDiameter = 12.7; op.ChamferAngleDeg = 90;
        op.ChamferFeedRate = 710; op.ChamferPlungeRate = 140; op.ChamferSpindleRpm = 12000;
    }

    /// <summary>Every F and S word in the program of the tool with this diameter.</summary>
    private static (HashSet<string> Feeds, HashSet<string> Speeds) Words(IReadOnlyList<GCodeJob> jobs, double diameter)
    {
        var job = Assert.Single(jobs, j => Math.Abs(j.ToolDiameter - diameter) < 1e-9);
        Assert.True(job.Result.Success, string.Join("\n", job.Result.BlockingReasons.Concat(job.Result.VerifierIssues)));
        var words = job.Result.Lines.Where(l => !l.StartsWith("(")).SelectMany(l => l.Split(' ')).ToList();
        return (words.Where(w => w.StartsWith('F')).ToHashSet(), words.Where(w => w.StartsWith('S')).ToHashSet());
    }

    [Fact]
    public void Each_program_runs_with_its_own_tools_feed_plunge_and_speed()
    {
        var doc = Doc(op => { Details(op); Chamfer(op); });
        var report = new CamPlanner(ContourToolpaths.Generate).Review(doc, computeAll: true);
        var (jobs, reasons) = GCodeGenerator.GenerateByTool(doc, report);
        Assert.True(jobs.Count == 3, string.Join("\n", reasons));
        foreach (var (diameter, feeds, speed) in new[] { (6.0, new[] { "F1500", "F400" }, "S18000"), (2.0, new[] { "F620", "F130" }, "S23000"), (12.7, new[] { "F710", "F140" }, "S12000") })
        {
            var (f, s) = Words(jobs, diameter);
            Assert.Equal(feeds.Order(), f.Order());
            Assert.Equal(new[] { speed }, s);
        }
    }

    [Fact]
    public void Changing_only_the_second_tools_feed_reaches_its_program_without_new_toolpaths()
    {
        var doc = Doc(Details);
        var planner = new CamPlanner(ContourToolpaths.Generate);
        planner.Review(doc, computeAll: true);
        int generated = planner.GenerationCount;
        doc.CamOperations[0].SecondFeedRate = 555;
        var (jobs, _) = GCodeGenerator.GenerateByTool(doc, planner.Review(doc, computeAll: true));
        Assert.Equal(generated, planner.GenerationCount);
        Assert.Contains("F555", Words(jobs, 2).Feeds);
        Assert.DoesNotContain("F555", Words(jobs, 6).Feeds);
    }

    [Theory]
    [InlineData(0, 130, 23000)]
    [InlineData(620, 0, 23000)]
    [InlineData(620, 130, -1)]
    [InlineData(620, 130, 60001)]
    public void Impossible_values_for_the_other_tool_are_refused(double feed, double plunge, double rpm)
    {
        var second = Doc(Details).CamOperations[0];
        Assert.Null(CamValidation.GetError(second, 12));
        (second.SecondFeedRate, second.SecondPlungeRate, second.SecondSpindleRpm) = (feed, plunge, rpm);
        Assert.StartsWith("Andra fräsens", CamValidation.GetError(second, 12));

        var chamfer = Doc(Chamfer).CamOperations[0];
        Assert.Null(CamValidation.GetError(chamfer, 12));
        (chamfer.ChamferFeedRate, chamfer.ChamferPlungeRate, chamfer.ChamferSpindleRpm) = (feed, plunge, rpm);
        Assert.StartsWith("Fasfräsens", CamValidation.GetError(chamfer, 12));
        chamfer.ChamferEnabled = false;                                    // not used: not checked
        Assert.Null(CamValidation.GetError(chamfer, 12));
    }

    private static ToolDefinition Tool(string name, double diameter, Guid oak, double feed, double plunge, double pass, double rpm) => new()
    {
        Name = name, Diameter = diameter, FeedRate = 2000, PlungeRate = 500, DepthPerPass = 3, SpindleRpm = 20000,
        CuttingData = { new MaterialCuttingData { MaterialId = oak, MaterialName = "Ek", FeedRate = feed, PlungeRate = plunge, DepthPerPass = pass, SpindleRpm = rpm } }
    };

    [Fact]
    public void A_new_material_gives_every_library_tool_its_own_cutting_data()
    {
        var oak = Guid.NewGuid();
        var lib = new ToolLibrary { Tools = { Tool("6 mm", 6, oak, 1100, 310, 1.5, 17000), Tool("2 mm", 2, oak, 480, 90, 0.5, 24000), Tool("V 90", 12.7, oak, 650, 120, 1, 11000) } };
        var op = Doc(o => { Details(o); Chamfer(o); }).CamOperations[0];
        Assert.True(lib.HasToolFor(op));
        lib.ApplyCuttingData(op, oak);
        Assert.Equal((1100.0, 310.0, 1.5, 17000.0), (op.FeedRate, op.PlungeRate, op.DepthPerPass, op.SpindleRpm));
        Assert.Equal((480.0, 90.0, 0.5, 24000.0), (op.SecondFeedRate, op.SecondPlungeRate, op.SecondDepthPerPass, op.SecondSpindleRpm));
        Assert.Equal((650.0, 120.0, 11000.0), (op.ChamferFeedRate, op.ChamferPlungeRate, op.ChamferSpindleRpm));
    }

    [Fact]
    public void A_tool_outside_the_library_keeps_its_values_and_3D_finishing_keeps_its_single_pass()
    {
        var oak = Guid.NewGuid();
        var lib = new ToolLibrary { Tools = { Tool("2 mm", 2, oak, 480, 90, 0.5, 24000) } };
        var op = Doc(o => { Details(o); o.Kind = CamOperationKind.Carve3D; o.SecondDepthPerPass = 8; }).CamOperations[0];
        Assert.True(lib.HasToolFor(op));                                   // by its second tool
        lib.ApplyCuttingData(op, oak);
        Assert.Equal((1500.0, 400.0, 18000.0), (op.FeedRate, op.PlungeRate, op.SpindleRpm));
        Assert.Equal((480.0, 8.0), (op.SecondFeedRate, op.SecondDepthPerPass));
        op.SecondToolEnabled = false;
        Assert.False(lib.HasToolFor(op));
    }
}
