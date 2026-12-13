using CNCStudio.Core.GCode;

namespace CNCStudio.Core.Tests;

/// <summary>The program's path is drawn with fewer corners: a 3D finishing row is one line from above, but no detail is lost.</summary>
public class PathDisplayTests
{
    private static List<ProgramMove> Chain(IEnumerable<(double X, double Y, double Z)> pts, bool rapid = false)
    {
        var list = new List<ProgramMove>(); (double X, double Y, double Z)? prev = null;
        foreach (var p in pts)
        {
            if (prev is { } a) list.Add(new ProgramMove(list.Count, a.X, a.Y, a.Z, p.X, p.Y, p.Z, rapid));
            prev = p;
        }
        return list;
    }

    [Fact]
    public void A_row_that_follows_the_surface_is_one_line_from_above_and_keeps_its_shape_in_3D()
    {
        var row = Chain(Enumerable.Range(0, 1001).Select(i => (i * 0.2, 10.0, -2 - Math.Sin(i * 0.05))));
        var flat = PathDisplay.Simplify(row, 0.05, withZ: false);
        Assert.Single(flat);
        Assert.Equal(2, flat[0].Points.Count);
        Assert.Equal(1000, flat[0].Points[^1].Moves);
        var deep = PathDisplay.Simplify(row, 0.05, withZ: true).Single();
        Assert.InRange(deep.Points.Count, 10, 200);
        AllWithin(row, deep, 0.05, withZ: true);
    }

    [Fact]
    public void Every_move_stays_within_the_tolerance_of_the_simplified_path()
    {
        var rnd = new Random(7);
        double x = 0, y = 0, z = 0, a = 0;
        var pts = new List<(double, double, double)>();
        for (int i = 0; i < 5000; i++)
        {
            a += (rnd.NextDouble() - 0.5) * (i % 300 < 150 ? 0.02 : 0.8);
            double step = 0.1 + rnd.NextDouble() * 0.5;
            x += Math.Cos(a) * step; y += Math.Sin(a) * step; z = -1 - Math.Sin(i * 0.01) - (i % 700 == 0 ? 3 : 0);
            pts.Add((x, y, z));
        }
        var moves = Chain(pts);
        foreach (bool withZ in new[] { false, true })
        {
            var lines = PathDisplay.Simplify(moves, 0.05, withZ);
            Assert.True(lines.Sum(l => l.Points.Count) < moves.Count, "fewer corners");
            AllWithin(moves, lines.Single(), 0.05, withZ);
        }
    }

    [Fact]
    public void Rapids_and_cuts_are_separate_lines_and_a_plunge_stays_a_corner_in_3D()
    {
        var moves = new List<ProgramMove>
        {
            new(0, 0, 0, 5, 10, 0, 5, true),         // rapid over
            new(1, 10, 0, 5, 10, 0, -2, false),      // plunge
            new(2, 10, 0, -2, 20, 0, -2, false),
            new(3, 20, 0, -2, 30, 0, -2, false),
        };
        var flat = PathDisplay.Simplify(moves, 0.05, withZ: false);
        Assert.Equal(2, flat.Count);
        Assert.True(flat[0].Rapid);
        Assert.Equal(new[] { 1, 4 }, flat[1].Points.Select(p => p.Moves));
        var deep = PathDisplay.Simplify(moves, 0.05, withZ: true)[1];
        Assert.Equal(new[] { 1, 2, 4 }, deep.Points.Select(p => p.Moves));      // top of plunge, bottom, end of row
    }

    /// <summary>Each original corner is within the tolerance of the simplified segment that covers it.</summary>
    private static void AllWithin(List<ProgramMove> moves, DisplayPolyline line, double tol, bool withZ)
    {
        int k = 0;
        for (int i = 0; i < moves.Count; i++)
        {
            var m = moves[i];
            while (line.Points[k + 1].Moves < i + 1) k++;
            var a = line.Points[k]; var b = line.Points[k + 1];
            double vx = b.X - a.X, vy = b.Y - a.Y, vz = withZ ? b.Z - a.Z : 0;
            double len2 = vx * vx + vy * vy + vz * vz;
            double px = m.X1 - a.X, py = m.Y1 - a.Y, pz = withZ ? m.Z1 - a.Z : 0;
            double t = len2 < 1e-12 ? 0 : Math.Clamp((px * vx + py * vy + pz * vz) / len2, 0, 1);
            double dx = px - vx * t, dy = py - vy * t, dz = pz - vz * t;
            Assert.True(Math.Sqrt(dx * dx + dy * dy + dz * dz) <= tol * 1.5 + 1e-9, $"move {i} is {Math.Sqrt(dx * dx + dy * dy + dz * dz):0.000} mm off");
        }
    }
}
