using CNCStudio.Core.GCode;

namespace CNCStudio.Core.Tests;

public class GCodePlaybackTests
{
    private static IReadOnlyList<ProgramMove> Moves(params string[] lines) => GCodePath.Parse(lines);

    [Fact]
    public void The_parser_keeps_the_modal_feed_also_from_a_line_of_its_own_and_in_inches()
    {
        var m = Moves("G21 G90", "G0 X0 Y0 Z5", "F600", "G1 Z-1", "G1 X10 F1200", "G1 Y10", "G20", "G1 X1 F10");
        Assert.True(m[0].Rapid);
        Assert.Equal(600, m[1].Feed);
        Assert.Equal(1200, m[2].Feed);
        Assert.Equal(1200, m[3].Feed);              // modal
        Assert.Equal(254, m[4].Feed, 9);            // 10 inch/min
    }

    [Fact]
    public void Each_move_takes_its_length_at_its_feed_and_rapids_their_slowest_axis()
    {
        // Rapid 100 mm in X at 3000 mm/min = 2 s, and 10 mm down in Z at 500 mm/min = 1.2 s (the slower axis decides).
        // Then 60 mm at 600 mm/min = 6 s.
        var m = Moves("G0 X100 Y0 Z0", "G0 Z-10", "G1 X40 F600");
        var p = new GCodePlayback(m, 3000, 500);
        Assert.Equal(2 + 1.2 + 6, p.TotalSeconds, 6);
        Assert.False(p.FeedAssumed);
        var mid = p.At(2 + 1.2 + 3);               // halfway along the cut
        Assert.Equal(2, mid.Index);
        Assert.Equal(0.5, mid.Fraction, 6);
        Assert.Equal(70, mid.X, 6);
        Assert.Equal(-10, mid.Z, 6);
        Assert.Equal(2, mid.LineIndex);
    }

    [Fact]
    public void Start_and_end_are_clamped_and_time_and_position_are_inverse()
    {
        var m = Moves("G0 X0 Y0 Z5", "G1 Z-2 F300", "G1 X50 F1000", "G1 Y50", "G0 Z5");
        var p = new GCodePlayback(m, 3000, 500);
        Assert.Equal(new PlaybackPoint(0, 0, m[0].X0, m[0].Y0, m[0].Z0, m[0].LineIndex), p.At(-1));
        var end = p.At(p.TotalSeconds + 10);
        Assert.Equal(m.Count, end.Index);
        Assert.Equal(5, end.Z);
        foreach (double t in new[] { 0.3, 1.0, 2.5, p.TotalSeconds * 0.7 })
        {
            var at = p.At(t);
            Assert.Equal(t, p.TimeAt(at.Index, at.Fraction), 6);
        }
        Assert.Equal(p.TimeAt(2), p.TimeAtLine(2), 9);
    }

    [Fact]
    public void A_feed_move_before_any_F_uses_the_assumed_feed_and_says_so()
    {
        var p = new GCodePlayback(Moves("G1 X100"), 3000, 500);
        Assert.True(p.FeedAssumed);
        Assert.Equal(100 / GCodePlayback.AssumedFeed * 60, p.TotalSeconds, 6);
    }

    [Fact]
    public void A_generated_program_plays_in_about_its_estimated_time()
    {
        // A pocket from the CAM: the playback of its own G-code takes about as long as the run-time estimate.
        var s = new DesignShape { Kind = ShapeKind.Rectangle, X = 20, Y = 20, Width = 60, Height = 40 };
        var doc = new CncDocument { Name = "Ficka" };
        doc.Motion.StockTopMachineZ = -40;
        doc.Shapes.Add(s);
        doc.CamOperations.Add(new CamOperation { ShapeId = s.Id, Kind = CamOperationKind.Pocket, ToolDiameter = 6, TotalDepth = 4, DepthPerPass = 2,
            StepoverPercent = 40, UseTabs = false, FeedRate = 1200, PlungeRate = 300 });
        var report = new CamPlanner(ContourToolpaths.Generate).Review(doc, computeAll: true);
        var (jobs, blocking) = GCodeGenerator.GenerateByTool(doc, report);
        Assert.Empty(blocking);
        var moves = GCodePath.Parse(jobs[0].Result.Lines);
        var p = new GCodePlayback(moves, RunTimeEstimator.AssumedRapidXY, RunTimeEstimator.AssumedRapidZ);
        var est = RunTimeEstimator.Estimate(doc, report);
        double estimateSeconds = (est.CuttingMinutes + est.RapidMinutes) * 60;
        // The G-code also has the lift from the unknown start and the move to the end position, which the plan's estimate leaves out.
        Assert.InRange(p.TotalSeconds, estimateSeconds * 0.95, estimateSeconds * 1.2);
        Assert.False(p.FeedAssumed);
    }
}
