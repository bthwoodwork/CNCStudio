using CNCStudio.Core.Grbl;

namespace CNCStudio.Core.Tests;

/// <summary>Going to a point on the table in mm from the home corner, as the rulers and Material på bordet measure.</summary>
public class TablePointTests
{
    /// <summary>X-Carve as in the first test: $23=3 (X and Y home towards minus, front-left), 500 × 500.</summary>
    private static readonly Dictionary<int, double> FrontLeft = new() { [23] = 3, [130] = 500, [131] = 500, [132] = 100 };
    /// <summary>Homing towards plus on X and Y (back-right).</summary>
    private static readonly Dictionary<int, double> BackRight = new() { [23] = 0, [130] = 750, [131] = 750, [132] = 65 };

    [Fact]
    public void Front_left_home_counts_up_from_minus_travel()
    {
        Assert.Equal((-450.0, -450.0), TablePoint.ToMachine(50, 50, FrontLeft));
        Assert.Equal((50.0, 50.0), TablePoint.FromMachine(-450, -450, FrontLeft));
    }

    [Fact]
    public void Back_right_home_counts_down_from_zero()
    {
        Assert.Equal((-100.0, -200.0), TablePoint.ToMachine(100, 200, BackRight));
        Assert.Equal((100.0, 200.0), TablePoint.FromMachine(-100, -200, BackRight));
    }

    [Theory]
    [InlineData(0.0, 0.0)]
    [InlineData(123.4, 377.7)]
    [InlineData(500.0, 500.0)]
    public void Both_ways_round_trip(double x, double y)
    {
        var (mx, my) = TablePoint.ToMachine(x, y, FrontLeft);
        var (bx, by) = TablePoint.FromMachine(mx, my, FrontLeft);
        Assert.Equal(x, bx, 9); Assert.Equal(y, by, 9);
    }

    [Fact]
    public void The_way_there_lifts_z_first_then_moves_in_machine_coordinates()
    {
        Assert.Equal(new[] { "G53 G0 Z-3", "G53 G0 X-450 Y-130" }, TablePoint.GoTo(50, 370, FrontLeft, 3));
    }

    [Theory]
    [InlineData(2.0, 100.0)]        // closer than the margin to the switch
    [InlineData(100.0, 498.0)]      // closer than the margin to the far end
    [InlineData(-5.0, 100.0)]       // negative: someone typed machine coordinates
    public void Points_the_machine_cannot_reach_are_refused_in_table_measure(double x, double y)
    {
        var problem = TablePoint.Check(x, y, FrontLeft, 3);
        Assert.NotNull(problem);
        Assert.Contains("3 … 497 mm från hemhörnet", problem);
        Assert.Throws<ArgumentException>(() => TablePoint.GoTo(x, y, FrontLeft, 3));
    }

    [Fact]
    public void The_profile_gives_the_same_settings_when_not_connected()
    {
        var s = TablePoint.SettingsOf(new MachineProfile { HomingDirInvertMask = 3, WorkWidthMm = 500, WorkLengthMm = 500, ZTravelMm = 100 });
        Assert.Equal(TablePoint.ToMachine(50, 50, FrontLeft), TablePoint.ToMachine(50, 50, s));
    }

    [Fact]
    public void The_material_zero_from_the_placement_is_reached_where_gcode_X0_Y0_will_be()
    {
        // 300 × 370 material with its front-left corner 50 / 50 from the home corner (front-left).
        var doc = new CncDocument { MaterialWidth = 300, MaterialHeight = 370, MaterialThickness = 18,
            Machine = new MachineProfile { WorkWidthMm = 500, WorkLengthMm = 500, HomingDirInvertMask = 3 } };
        doc.Stock = new StockPlacement { X = 50, Y = 500 - 50 - 370 };   // table canvas: from the back-left, Y towards the front
        var corner = WorkZeroPlacement.PointFromHome(doc);
        Assert.Equal((50.0, 50.0), corner);
        Assert.Equal((-450.0, -450.0), TablePoint.ToMachine(corner.X, corner.Y, FrontLeft));
    }
}
