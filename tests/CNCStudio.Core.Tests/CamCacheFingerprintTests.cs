using System.Numerics;

namespace CNCStudio.Core.Tests;

/// <summary>The toolpath cache recomputes when a setting that shapes the path changes – every time, not only the first.</summary>
public class CamCacheFingerprintTests
{
    private static (CncDocument Doc, CamOperation Op) Relief()
    {
        var a = new Vector3(0, 0, 0); var b = new Vector3(100, 0, 0); var c = new Vector3(100, 100, 0); var d = new Vector3(0, 100, 0); var top = new Vector3(50, 50, 20);
        var stl = Stl.Write(new[] { (a, b, top), (b, c, top), (c, d, top), (d, a, top), (a, c, b), (a, d, c) });
        var shape = new DesignShape { Kind = ShapeKind.Rectangle, X = 20, Y = 20, Width = 40, Height = 40, Model = Model3D.FromStl(stl, "pyramid", 5) };
        var doc = new CncDocument { Name = "Cache", MaterialWidth = 100, MaterialHeight = 100, MaterialThickness = 18 };
        doc.Shapes.Add(shape);
        var op = new CamOperation
        {
            ShapeId = shape.Id, Kind = CamOperationKind.Carve3D, ToolName = "6 mm", ToolKind = ToolKind.FlatEndMill, ToolDiameter = 6, TotalDepth = 5, DepthPerPass = 2.5,
            StepoverPercent = 40, UseTabs = false, FeedRate = 1500, PlungeRate = 400, SecondToolEnabled = true, SecondToolName = "Kula", SecondToolKind = ToolKind.BallNose,
            SecondToolDiameter = 3.175, SecondDepthPerPass = 5, SecondStepoverMm = 1, SecondFeedRate = 1500, SecondPlungeRate = 400,
        };
        doc.CamOperations.Add(op);
        return (doc, op);
    }

    private static string Paths(CamReport report) =>
        string.Join(";", report.Operations.Select(o => string.Join(",", o.Preview!.Centerlines.SelectMany(c => c).Take(40).Select(p => $"{p.X:0.###}/{p.Y:0.###}"))));

    private static double LowestRoughZ(CamReport report) => report.Operations[0].Preview!.PathZ!.SelectMany(z => z).Min();

    [Fact]
    public void Changing_the_rows_angle_again_and_again_recomputes_each_time()
    {
        var (doc, op) = Relief();
        var planner = new CamPlanner(ContourToolpaths.Generate);   // one planner, as in the app: its cache lives on
        var seen = new List<string>();
        foreach (double angle in new[] { 0.0, 45, 30, 45, 90, 0 })
        {
            op.RasterAngleDeg = angle;
            seen.Add(Paths(planner.Review(doc, computeAll: true)));
        }
        var fresh = new[] { 0.0, 45, 30, 45, 90, 0 }.Select(angle => { op.RasterAngleDeg = angle; return Paths(new CamPlanner(ContourToolpaths.Generate).Review(doc, computeAll: true)); }).ToList();
        Assert.Equal(fresh, seen);                                  // the cached planner gives what a fresh one gives
        Assert.Equal(5, seen.Distinct().Count() + 1);              // 0 and 45 twice: four different paths
        Assert.NotEqual(seen[1], seen[2]);                          // the second change (45 → 30) is drawn too
    }

    [Fact]
    public void Changing_what_the_roughing_leaves_recomputes()
    {
        var (doc, op) = Relief();
        var planner = new CamPlanner(ContourToolpaths.Generate);
        op.RoughAllowanceMm = 0.5;
        double first = LowestRoughZ(planner.Review(doc, computeAll: true));
        op.RoughAllowanceMm = 1.5;
        double second = LowestRoughZ(planner.Review(doc, computeAll: true));
        Assert.Equal(1, second - first, 2);
    }

    [Fact]
    public void Changing_the_facing_rows_recomputes()
    {
        var doc = new CncDocument { Name = "Plan", MaterialWidth = 100, MaterialHeight = 80, MaterialThickness = 18 };
        var rect = new DesignShape { Kind = ShapeKind.Rectangle, X = 0, Y = 0, Width = 100, Height = 80 };
        doc.Shapes.Add(rect);
        var op = new CamOperation { ShapeId = rect.Id, Kind = CamOperationKind.Face, ToolName = "Plan", ToolKind = ToolKind.FlatEndMill, ToolDiameter = 20,
            TotalDepth = 0.5, DepthPerPass = 0.5, StepoverPercent = 60, UseTabs = false, FeedRate = 2000, PlungeRate = 400 };
        doc.CamOperations.Add(op);
        var planner = new CamPlanner(ContourToolpaths.Generate);
        string Run() => Paths(planner.Review(doc, computeAll: true));
        string alongX = Run();
        op.FaceAlongY = true; string alongY = Run();
        op.FaceOverhangMm = 8; string wider = Run();
        Assert.NotEqual(alongX, alongY);
        Assert.NotEqual(alongY, wider);
        op.FaceAlongY = false; op.FaceOverhangMm = 2;
        Assert.Equal(alongX, Run());
    }
}
