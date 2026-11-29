using CNCStudio.Core.GCode;

namespace CNCStudio.Core.Tests;

public class GCodeHintsTests
{
    private static SimulationStock? StockOf(params string[] lines) => GCodeHints.Stock(lines, GCodePath.Parse(lines));

    [Fact]
    public void The_files_own_stock_is_used_when_the_program_lies_on_it()
    {
        var s = StockOf("(STOCK/BLOCK,170,145,21,0, 0, 0)", "G0 X40 Y57 Z15", "G1 Z-3 F400", "G1 X120 Y100 F1200", "G0 Z15")!;
        Assert.Equal((170.0, 145.0, 21.0, WorkZero.FrontLeft), (s.Width, s.Length, s.Thickness, s.WorkZero));
        Assert.Contains("STOCK", s.Source);
    }

    [Fact]
    public void A_program_around_zero_gets_material_with_the_zero_in_the_middle()
    {
        var s = StockOf("G0 X-30 Y-20 Z5", "G1 Z-4 F300", "G1 X30 F1000", "G1 Y20", "G1 X-30")!;
        Assert.Equal(WorkZero.Center, s.WorkZero);
        Assert.Equal(2 * (30 + GCodeHints.MarginMm), s.Width);
        Assert.Equal(2 * (20 + GCodeHints.MarginMm), s.Length);
        Assert.Equal(6, s.Thickness);          // 4 mm deep + 2 mm
    }

    [Fact]
    public void A_program_on_positive_coordinates_gets_the_zero_at_the_front_left()
    {
        var s = StockOf("G0 X10 Y10 Z5", "G1 Z-12.3 F300", "G1 X80 Y50 F1000")!;
        Assert.Equal(WorkZero.FrontLeft, s.WorkZero);
        Assert.Equal((85.0, 55.0, 15.0), (s.Width, s.Length, s.Thickness));
        // A STOCK/BLOCK the program does not fit is not trusted.
        var t = StockOf("(STOCK/BLOCK,40,40,10,0,0,0)", "G0 X10 Y10 Z5", "G1 Z-2 F300", "G1 X80 Y50 F1000")!;
        Assert.Equal("programmets utbredning", t.Source);
    }

    [Fact]
    public void The_tool_comment_gives_diameter_and_shape()
    {
        Assert.Equal(new ToolSpec(ToolKind.FlatEndMill, 6, 0), GCodeHints.Tool(new[] { "(TOOL/MILL,6,0,25,0)" }));
        Assert.Equal(new ToolSpec(ToolKind.BallNose, 6, 0), GCodeHints.Tool(new[] { "(TOOL/MILL,6,3,25,0)" }));
        Assert.Null(GCodeHints.Tool(new[] { "G0 X0" }));
        Assert.Null(StockOf("G0 X10 Y10 Z5"));   // no feed moves at all
    }
}
