using System.Numerics;

namespace CNCStudio.Core.Tests;

/// <summary>Contours around a 3D model follow the model seen from above, not its box.</summary>
public class ModelOutlineTests
{
    /// <summary>Flat plates (fans), one corner of each lower so the model has a depth.</summary>
    private static DesignShape Shape(double w, double h, params (float X, float Y)[][] plates)
    {
        var tris = new List<(Vector3, Vector3, Vector3)>();
        foreach (var p in plates)
            for (int i = 1; i + 1 < p.Length; i++)
                tris.Add((new(p[0].X, p[0].Y, 0), new(p[i].X, p[i].Y, 5), new(p[i + 1].X, p[i + 1].Y, 5)));
        return new DesignShape { Kind = ShapeKind.Rectangle, X = 20, Y = 30, Width = w, Height = h, Model = Model3D.FromStl(Stl.Write(tris), "modell", 5) };
    }

    private static CamOperation Op(DesignShape s, CamOperationKind kind = CamOperationKind.Outside) => new()
    { ShapeId = s.Id, Kind = kind, ToolDiameter = 6, TotalDepth = 18, DepthPerPass = 3, UseTabs = false };

    private static (float, float)[] Plate(float x0, float y0, float x1, float y1) => new[] { (x0, y0), (x1, y0), (x1, y1), (x0, y1) };
    private static DesignShape Ell() => Shape(100, 100, Plate(0, 0, 100, 40), Plate(0, 0, 40, 100));

    [Fact]
    public void A_round_model_gets_round_contours()
    {
        var disc = Enumerable.Range(0, 180).Select(i => (50 + 50 * MathF.Cos(i * MathF.PI / 90), 50 + 50 * MathF.Sin(i * MathF.PI / 90))).ToArray();
        var s = Shape(80, 80, disc);
        void Round(IEnumerable<CamPoint> path, double radius) =>
            Assert.All(path, p => Assert.InRange(Math.Sqrt(Math.Pow(p.X - 60, 2) + Math.Pow(p.Y - 70, 2)), radius - 0.1, radius + 0.1));
        Round(Assert.Single(ContourToolpaths.Generate(s, Op(s), 18).Centerlines), 43);
        Round(Assert.Single(ContourToolpaths.Generate(s, Op(s, CamOperationKind.Inside), 18).Centerlines), 37);
        Round(Assert.Single(ChamferToolpaths.Outline(s)), 40);
    }

    [Fact]
    public void An_L_is_followed_into_its_corner_the_right_way_up()
    {
        // The L's corner is at the model's origin: front left, which is bottom left in the drawing (Y down).
        var s = Ell();
        var path = Assert.Single(ContourToolpaths.Generate(s, Op(s), 18).Centerlines);
        Assert.Contains(path, p => Math.Abs(p.X - 63) < 0.1 && Math.Abs(p.Y - 87) < 0.1);       // the inner corner
        Assert.DoesNotContain(path, p => p.X > 70 && p.Y < 80);                                  // not round the empty corner
        // A quarter turn counter-clockwise puts the L's corner at the front right.
        s.Model = s.Model!.Turned(1);
        Assert.DoesNotContain(ContourToolpaths.Generate(s, Op(s), 18).Centerlines[0], p => p.X < 70 && p.Y < 80);
    }

    [Theory]
    [InlineData(MillingDirection.Climb)]
    [InlineData(MillingDirection.Conventional)]
    public void The_milling_direction_is_right_round_a_model(MillingDirection direction)
    {
        var s = Ell();
        var op = Op(s);
        op.Direction = direction;
        var p = CamDirection.Apply(ContourToolpaths.Generate(s, op, 18), s, op);
        // Climb: the part on the right, so clockwise round it seen from above.
        Assert.Equal(direction == MillingDirection.Climb, CamDirection.MachineArea(p.Centerlines[0]) < 0);
    }

    [Fact]
    public void A_model_that_fills_its_box_gets_the_contour_of_the_box()
    {
        var s = Shape(100, 60, Plate(0, 0, 100, 60));
        var path = Assert.Single(ContourToolpaths.Generate(s, Op(s), 18).Centerlines);
        Assert.Equal(17, path.Min(p => p.X), 2); Assert.Equal(123, path.Max(p => p.X), 2);
        Assert.Equal(27, path.Min(p => p.Y), 2); Assert.Equal(93, path.Max(p => p.Y), 2);
    }

    [Fact]
    public void Holes_through_the_model_are_cut_before_its_outline()
    {
        var s = Shape(100, 100, Plate(0, 0, 100, 30), Plate(0, 70, 100, 100), Plate(0, 0, 30, 100), Plate(70, 0, 100, 100));
        var paths = ContourToolpaths.Generate(s, Op(s), 18).Centerlines;
        Assert.Equal(2, paths.Count);
        Assert.Equal(34, paths[0].Max(p => p.X) - paths[0].Min(p => p.X), 0.2);
        Assert.Equal(106, paths[1].Max(p => p.X) - paths[1].Min(p => p.X), 0.2);
    }
}
