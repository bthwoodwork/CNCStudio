using System;
using System.Collections.Generic;

namespace CNCStudio.Core.GCode;

/// <summary>Where a played-back program is: moves before <see cref="Index"/> have run, the one at it up to <see cref="Fraction"/>.</summary>
public readonly record struct PlaybackPoint(int Index, double Fraction, double X, double Y, double Z, int LineIndex);

/// <summary>
/// Simulering: a program's moves on a clock, without a machine. Each move takes its time like the run-time estimate –
/// a rapid as long as its slowest axis needs at the machine's max rate ($110–$112), a feed move its 3D length at the
/// F in force (or <see cref="AssumedFeed"/> before any F). <see cref="At"/> gives where the tool is at a time, and
/// <see cref="TimeAt"/> the time at a point, so the views can follow the clock exactly as they follow the real machine.
/// Acceleration is ignored, so the real run is usually somewhat longer.
/// </summary>
public sealed class GCodePlayback
{
    /// <summary>Used for feed moves before the program has given any F.</summary>
    public const double AssumedFeed = 1000;

    private readonly double[] _end;   // seconds at the end of each move

    public GCodePlayback(IReadOnlyList<ProgramMove> moves, double rapidXY, double rapidZ)
    {
        Moves = moves;
        if (!(rapidXY > 0)) rapidXY = RunTimeEstimator.AssumedRapidXY;
        if (!(rapidZ > 0)) rapidZ = RunTimeEstimator.AssumedRapidZ;
        _end = new double[moves.Count];
        double t = 0;
        for (int i = 0; i < moves.Count; i++)
        {
            var m = moves[i];
            double dx = m.X1 - m.X0, dy = m.Y1 - m.Y0, dz = m.Z1 - m.Z0;
            double xy = Math.Sqrt(dx * dx + dy * dy);
            double minutes;
            if (m.Rapid) minutes = Math.Max(xy / rapidXY, Math.Abs(dz) / rapidZ);
            else
            {
                double feed = m.Feed;
                if (!(feed > 0)) { feed = AssumedFeed; FeedAssumed = true; }
                minutes = Math.Sqrt(xy * xy + dz * dz) / feed;
            }
            t += minutes * 60;
            _end[i] = t;
        }
        TotalSeconds = t;
    }

    public IReadOnlyList<ProgramMove> Moves { get; }
    public double TotalSeconds { get; }
    /// <summary>Some feed moves came before any F, so <see cref="AssumedFeed"/> was used for them.</summary>
    public bool FeedAssumed { get; }

    /// <summary>Where the tool is <paramref name="seconds"/> into the program (clamped to the start and the end).</summary>
    public PlaybackPoint At(double seconds)
    {
        if (Moves.Count == 0) return new PlaybackPoint(0, 0, 0, 0, 0, -1);
        if (!(seconds > 0)) { var f = Moves[0]; return new PlaybackPoint(0, 0, f.X0, f.Y0, f.Z0, f.LineIndex); }
        if (seconds >= TotalSeconds) { var l = Moves[^1]; return new PlaybackPoint(Moves.Count, 0, l.X1, l.Y1, l.Z1, l.LineIndex); }
        int i = Array.BinarySearch(_end, seconds);
        if (i < 0) i = ~i;                       // the first move that ends after the time
        else i++;                                // exactly at a move's end: the next one starts
        if (i >= Moves.Count) { var l = Moves[^1]; return new PlaybackPoint(Moves.Count, 0, l.X1, l.Y1, l.Z1, l.LineIndex); }
        double start = i == 0 ? 0 : _end[i - 1], length = _end[i] - start;
        double fraction = length > 0 ? Math.Clamp((seconds - start) / length, 0, 1) : 0;
        var m = Moves[i];
        return new PlaybackPoint(i, fraction,
            m.X0 + (m.X1 - m.X0) * fraction, m.Y0 + (m.Y1 - m.Y0) * fraction, m.Z0 + (m.Z1 - m.Z0) * fraction, m.LineIndex);
    }

    /// <summary>The time at move <paramref name="index"/>, part <paramref name="fraction"/> of it.</summary>
    public double TimeAt(int index, double fraction = 0)
    {
        if (index <= 0 && fraction <= 0 || Moves.Count == 0) return 0;
        if (index >= Moves.Count) return TotalSeconds;
        double start = index == 0 ? 0 : _end[index - 1];
        return start + (_end[index] - start) * Math.Clamp(fraction, 0, 1);
    }

    /// <summary>The time when the first move of program line <paramref name="lineIndex"/> (0-based) or a later one starts.</summary>
    public double TimeAtLine(int lineIndex)
    {
        for (int i = 0; i < Moves.Count; i++)
            if (Moves[i].LineIndex >= lineIndex) return TimeAt(i);
        return TotalSeconds;
    }
}
