using System;
using System.Collections.Generic;

namespace CNCStudio.Core.GCode;

/// <summary>
/// Time left of a running program. The program's own estimate (moves at their feeds, rapids at the machine's rates)
/// says how much is done and how much is left; how the run has actually gone so far corrects it, so feed override,
/// acceleration and slow corners are taken into account once enough of the program has run.
/// </summary>
public sealed class JobClock
{
    /// <summary>Estimated program time done before the run's own pace is trusted fully (seconds).</summary>
    public const double TrustAfterSeconds = 300;
    /// <summary>Before this much estimated time is done (seconds) the run's pace is not used at all.</summary>
    public const double MinDoneSeconds = 30;

    private readonly double[] _lineStart;   // estimated seconds at the start of each line; [Count] = the end
    private readonly double _startSeconds;
    private readonly double _prior;

    /// <param name="lines">Number of program lines.</param>
    /// <param name="startLine">The line the run starts from (0 = the start).</param>
    /// <param name="prior">What runs on this machine usually take compared with the estimate (1 = as estimated).</param>
    public JobClock(GCodePlayback playback, int lines, int startLine = 0, double prior = 1)
    {
        _lineStart = new double[lines + 1];
        int k = 0;
        for (int line = 0; line <= lines; line++)
        {
            while (k < playback.Moves.Count && playback.Moves[k].LineIndex < line) k++;
            _lineStart[line] = playback.TimeAt(k);
        }
        _startSeconds = _lineStart[Math.Clamp(startLine, 0, lines)];
        _prior = double.IsFinite(prior) && prior > 0 ? prior : 1;
    }

    public double TotalSeconds => _lineStart[^1];

    /// <summary>Estimated seconds of the program before line <paramref name="line"/>.</summary>
    public double SecondsBefore(int line) => _lineStart[Math.Clamp(line, 0, _lineStart.Length - 1)];

    /// <summary>
    /// Minutes left when <paramref name="doneLines"/> lines are done after <paramref name="runningMinutes"/> of running
    /// (pauses not counted).
    /// </summary>
    public double RemainingMinutes(int doneLines, double runningMinutes)
    {
        double left = TotalSeconds - SecondsBefore(doneLines), done = SecondsBefore(doneLines) - _startSeconds;
        return left * Pace(done, runningMinutes) / 60;
    }

    /// <summary>Actual time per estimated time: the prior at first, then more and more the run's own pace.</summary>
    public double Pace(double doneSeconds, double runningMinutes)
    {
        if (doneSeconds < MinDoneSeconds || !(runningMinutes > 0)) return _prior;
        double own = Math.Clamp(runningMinutes * 60 / doneSeconds, RunTimeLearning.MinRatio, RunTimeLearning.MaxRatio);
        double w = Math.Min(1, doneSeconds / TrustAfterSeconds);
        return _prior * (1 - w) + own * w;
    }
}
