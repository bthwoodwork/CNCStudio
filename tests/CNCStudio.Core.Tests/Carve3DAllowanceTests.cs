using System.Numerics;

namespace CNCStudio.Core.Tests;

/// <summary>3D roughing before a finishing tool leaves an adjustable allowance on the surface (0.5 mm by default).</summary>
public class Carve3DAllowanceTests
{
    private static DesignShape Shape()
    {
        var a = new Vector3(0, 0, 0); var b = new Vector3(100, 0, 0); var c = new Vector3(100, 100, 0); var d = new Vector3(0, 100, 0); var top = new Vector3(50, 50, 20);
        var stl = Stl.Write(new[] { (a, b, top), (b, c, top), (c, d, top), (d, a, top), (a, c, b), (a, d, c) });
        return new DesignShape { Kind = ShapeKind.Rectangle, X = 20, Y = 20, Width = 60, Height = 60, Model = Model3D.FromStl(stl, "pyramid", 6) };
    }

    private static CamOperation Rough(DesignShape s, double? allowance = null)
    {
        var op = new CamOperation
        {
            ShapeId = s.Id, Kind = CamOperationKind.Carve3D, ToolKind = ToolKind.FlatEndMill, ToolDiameter = 6, TotalDepth = 6, DepthPerPass = 2, StepoverPercent = 40,
            UseTabs = false, SecondToolEnabled = true, SecondToolKind = ToolKind.BallNose, SecondToolDiameter = 3.175,
        };
        if (allowance is double a) op.RoughAllowanceMm = a;
        return op;
    }

    /// <summary>How close the roughing comes to the surface: the smallest height above it over all its points.</summary>
    private static double Closest(DesignShape s, ContourPreview p)
    {
        var map = Heightmap.Build(s);
        double closest = double.MaxValue;
        for (int k = 0; k < p.Centerlines.Count; k++)
            for (int i = 0; i < p.Centerlines[k].Count; i++)
            {
                var q = p.Centerlines[k][i];
                double z = map.At(q.X, q.Y);
                if (z > -6 + 1e-6) closest = Math.Min(closest, p.PathZ[k][i] - z);   // not at the model's floor (the last level)
            }
        return closest;
    }

    [Fact]
    public void The_default_is_half_a_millimetre()
    {
        Assert.Equal(0.5, new CamOperation().RoughAllowanceMm);
        Assert.Equal(0.5, Carve3DToolpaths.DefaultRoughAllowanceMm);
        var s = Shape();
        double none = Closest(s, Carve3DToolpaths.Generate(s, Rough(s, 0), 18));   // a flat tool stands above a slope at its centre anyway
        Assert.InRange(Closest(s, Carve3DToolpaths.Generate(s, Rough(s), 18)) - none, 0.47, 0.53);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(0.2)]
    [InlineData(1.5)]
    public void Roughing_leaves_the_allowance_that_is_set(double allowance)
    {
        var s = Shape();
        var p = Carve3DToolpaths.Generate(s, Rough(s, allowance), 18);
        double none = Closest(s, Carve3DToolpaths.Generate(s, Rough(s, 0), 18));
        Assert.InRange(Closest(s, p) - none, allowance - 0.03, allowance + 0.03);   // the height map is in single precision
        Assert.True(none >= -0.02);                                    // never below the surface
        Assert.Contains($"{allowance:0.##} mm", p.Warning);
    }

    [Fact]
    public void The_finishing_pass_still_cuts_to_the_surface()
    {
        var s = Shape();
        var finish = CamSecondPass.For(Rough(s, 1.5))!;
        Assert.InRange(Closest(s, Carve3DToolpaths.Generate(s, finish, 18)), -0.02, 0.02);
    }

    [Fact]
    public void A_project_saved_without_it_gets_the_default()
    {
        var s = Shape();
        var doc = new CncDocument { Name = "Gammal" };
        doc.Shapes.Add(s); doc.CamOperations.Add(Rough(s, 1.2));
        var path = Path.Combine(Path.GetTempPath(), $"allowance-{Guid.NewGuid():N}.json");
        try
        {
            DocumentStorage.Save(path, doc);
            Assert.Equal(1.2, DocumentStorage.Load(path).CamOperations[0].RoughAllowanceMm);
            File.WriteAllText(path, File.ReadAllText(path).Replace("\"RoughAllowanceMm\": 1.2,", "").Replace("\"RoughAllowanceMm\":1.2,", ""));
            Assert.Equal(0.5, DocumentStorage.Load(path).CamOperations[0].RoughAllowanceMm);
        }
        finally { File.Delete(path); }
    }

    [Theory]
    [InlineData(-0.1)]
    [InlineData(5.5)]
    [InlineData(double.NaN)]
    public void An_allowance_outside_0_to_5_mm_is_refused(double allowance)
    {
        var s = Shape();
        Assert.Contains("0–5 mm", CamValidation.GetError(Rough(s, allowance), 18) ?? "");
    }
}
