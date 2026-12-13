using System;
using System.Collections.Generic;

namespace CNCStudio.Core.GCode;

/// <summary>A corner of a simplified path: where the tool is after <see cref="Moves"/> moves of the program.</summary>
public readonly record struct DisplayVertex(double X, double Y, double Z, int Moves);

/// <summary>One unbroken stretch of the simplified path: cutting moves, or rapids.</summary>
public sealed class DisplayPolyline
{
    public DisplayPolyline(bool rapid) { Rapid = rapid; }
    public bool Rapid { get; }
    public List<DisplayVertex> Points { get; } = new();
}

/// <summary>
/// A program's path with fewer corners, for drawing. A 3D finishing program has hundreds of thousands of short moves –
/// seen from above a whole row is one straight line – and drawing every move made the window slow to answer while a
/// program was loaded. Consecutive moves are joined while every point between stays within <c>tolerance</c> of the
/// joined line (in XY, and in Z too with <c>withZ</c>). Each corner keeps how many moves lie before it, so the run/remaining
/// split can still be drawn at the right place.
/// </summary>
public static class PathDisplay
{
    public static List<DisplayPolyline> Simplify(IReadOnlyList<ProgramMove> moves, double tolerance, bool withZ)
    {
        var result = new List<DisplayPolyline>();
        DisplayPolyline? line = null;
        var points = new List<DisplayVertex>();
        for (int i = 0; i < moves.Count; i++)
        {
            var m = moves[i];
            bool joins = line is not null && line.Rapid == m.Rapid && points.Count > 0 &&
                         Near(points[^1], m.X0, m.Y0, m.Z0, withZ);
            if (!joins)
            {
                Flush();
                line = new DisplayPolyline(m.Rapid);
                points.Add(new DisplayVertex(m.X0, m.Y0, m.Z0, i));
            }
            points.Add(new DisplayVertex(m.X1, m.Y1, m.Z1, i + 1));
        }
        Flush();
        return result;

        void Flush()
        {
            if (line is null || points.Count < 2) { points.Clear(); return; }
            Sleeve(points, tolerance, withZ, line.Points);
            if (line.Points.Count >= 2) result.Add(line);
            points.Clear();
        }
    }

    private static bool Near(DisplayVertex a, double x, double y, double z, bool withZ) =>
        Math.Abs(a.X - x) < 1e-6 && Math.Abs(a.Y - y) < 1e-6 && (!withZ || Math.Abs(a.Z - z) < 1e-6);

    /// <summary>
    /// The sleeve method: from a kept corner, the directions that stay within the tolerance of every point so far form a
    /// narrowing wedge (and, with Z, a narrowing range of slopes); a point outside it ends the straight stretch.
    /// </summary>
    private static void Sleeve(List<DisplayVertex> p, double tol, bool withZ, List<DisplayVertex> output)
    {
        output.Add(p[0]);
        int start = 0;
        while (start < p.Count - 1)
        {
            var s = p[start];
            double refAngle = double.NaN, lo = double.NegativeInfinity, hi = double.PositiveInfinity;
            double zLo = double.NegativeInfinity, zHi = double.PositiveInfinity;
            int last = start;
            for (int j = start + 1; j < p.Count; j++)
            {
                double dx = p[j].X - s.X, dy = p[j].Y - s.Y, dz = p[j].Z - s.Z, d = Math.Sqrt(dx * dx + dy * dy);
                bool inside;
                if (d <= tol)
                {
                    // Still at the start in XY: fine unless it climbs or dives (a plunge must stay a corner in 3D).
                    inside = !withZ || Math.Abs(dz) <= tol;
                    if (inside) { last = j; continue; }
                }
                else
                {
                    double angle = Math.Atan2(dy, dx);
                    if (double.IsNaN(refAngle)) refAngle = angle;
                    double rel = Wrap(angle - refAngle);
                    double slope = dz / d;
                    inside = rel >= lo && rel <= hi && (!withZ || slope >= zLo && slope <= zHi);
                    if (inside)
                    {
                        double half = Math.Asin(Math.Min(1, tol / d));
                        lo = Math.Max(lo, rel - half); hi = Math.Min(hi, rel + half);
                        if (withZ) { zLo = Math.Max(zLo, (dz - tol) / d); zHi = Math.Min(zHi, (dz + tol) / d); }
                        last = j;
                        continue;
                    }
                }
                break;
            }
            if (last == start) last = start + 1;              // the next point is a corner of its own
            output.Add(p[last]);
            start = last;
        }
    }

    private static double Wrap(double a)
    {
        while (a > Math.PI) a -= 2 * Math.PI;
        while (a <= -Math.PI) a += 2 * Math.PI;
        return a;
    }
}
