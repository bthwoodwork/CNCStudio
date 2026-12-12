using CNCStudio.Core.GCode;

namespace CNCStudio.Core.Tests;

/// <summary>Time left of a running program: from the program's estimate, corrected by how the run has gone.</summary>
public class JobClockTests
{
    /// <summary>Ten lines that each feed 100 mm at 1000 mm/min (6 s each, 60 s in all), after a setup line.</summary>
    private static (JobClock Clock, int Lines) Program(int startLine = 0, double prior = 1)
    {
        var lines = new List<string> { "G21 G90 F1000" };
        for (int i = 1; i <= 10; i++) lines.Add($"G1 X{i * 100}");
        var playback = new GCodePlayback(GCodePath.Parse(lines), 3000, 500);
        return (new JobClock(playback, lines.Count, startLine, prior), lines.Count);
    }

    [Fact]
    public void The_estimate_splits_over_the_lines()
    {
        var (clock, lines) = Program();
        Assert.Equal(60, clock.TotalSeconds, 6);
        Assert.Equal(0, clock.SecondsBefore(1), 6);           // the setup line moves nothing
        Assert.Equal(30, clock.SecondsBefore(6), 6);
        Assert.Equal(60, clock.SecondsBefore(lines), 6);
        Assert.Equal(1, clock.RemainingMinutes(0, 0), 6);
        Assert.Equal(0, clock.RemainingMinutes(lines, 2), 6);
    }

    [Fact]
    public void Before_enough_has_run_the_learned_factor_is_used()
    {
        var (clock, _) = Program(prior: 1.5);
        // 2 lines (12 s) done: too little to trust the run's own pace.
        Assert.Equal(48.0 / 60 * 1.5, clock.RemainingMinutes(3, 5), 6);
    }

    [Fact]
    public void The_run_s_own_pace_takes_over()
    {
        var clock = Program().Clock;
        // Half done (30 s estimated) in 1 minute: twice as slow so far, weighted 30/300 against the prior 1.
        double w = 30 / JobClock.TrustAfterSeconds;
        Assert.Equal(0.5 * (1 * (1 - w) + 2 * w), clock.RemainingMinutes(6, 1), 6);
        // Wildly off pace is clamped like the learning.
        Assert.Equal(RunTimeLearning.MaxRatio, clock.Pace(1000, 1000), 6);
        Assert.Equal(2, clock.Pace(600, 20), 6);              // fully trusted after enough estimated time
    }

    [Fact]
    public void A_run_started_partway_counts_its_pace_from_there()
    {
        var clock = Program(startLine: 6).Clock;
        // From line 6 (30 s in) to line 11 (the end of line 10 at 54 s): 24 s done in 0.4 min = as estimated.
        Assert.Equal(1, clock.Pace(24, 0.4), 6);
        Assert.Equal(6.0 / 60, clock.RemainingMinutes(10, 0.4), 6);
    }
}
