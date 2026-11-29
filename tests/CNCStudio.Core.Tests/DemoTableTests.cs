using CNCStudio.Core.Grbl;

namespace CNCStudio.Core.Tests;

/// <summary>The demo machine's table: 70 mm under the Z switch, with the project's material on it.</summary>
public class DemoTableTests
{
    private static async Task<(SimulatedGrbl Sim, GrblClient Client)> Homed(double stock)
    {
        // The demo machine as CNC Studio starts it: an X-Carve 500 with 100 mm Z travel.
        var sim = new SimulatedGrbl(speedFactor: 60, startSettings: SimulatedGrbl.XCarve500Settings) { StockThickness = stock, ProbeToolRadius = 3 };
        var client = new GrblClient(sim);
        await client.ConnectAsync(TimeSpan.FromSeconds(1));
        Assert.True((await client.SendLineAsync("$H", timeout: TimeSpan.FromSeconds(60))).IsOk);
        return (sim, client);
    }

    private static async Task MoveZ(GrblClient c, double z)
    {
        Assert.True((await c.SendLineAsync($"G53 G0 X-250 Y-250 Z{z.ToString(System.Globalization.CultureInfo.InvariantCulture)}")).IsOk);
        Assert.True((await c.SendLineAsync("G4 P0.01", timeout: TimeSpan.FromSeconds(30))).IsOk);
    }

    [Fact]
    public async Task The_table_is_70_mm_under_the_z_switch_and_the_material_lies_on_it()
    {
        var (sim, c) = await Homed(18);
        var s = sim.Snapshot();
        Assert.Equal(-70, s.TableMPosZ);
        Assert.Equal(-52, s.StockTopMPosZ, 9);
        Assert.Equal(-1, s.ToolTipMPosZ, 3);            // after homing: pulled off the switch by $27 = 1 mm
        Assert.Equal(s.MPos[2], s.ToolTipMPosZ, 3);      // physical tip and GRBL's MPos agree after homing
        Assert.False(s.ToolInStock);
        await MoveZ(c, -52);
        Assert.True(sim.Snapshot().ToolInStock);         // the tip touches the material's top
        Assert.False(sim.Snapshot().ToolInTable);
        await MoveZ(c, -75);
        Assert.True(sim.Snapshot().ToolInTable);         // 5 mm down into the table (Z travel is 100)
        c.Dispose();
    }

    [Fact]
    public async Task Without_material_the_surface_is_the_table()
    {
        var (sim, c) = await Homed(0);
        Assert.Equal(sim.TableMPosZ, sim.StockTopMPosZ);
        await MoveZ(c, -70);
        Assert.False(sim.Snapshot().ToolInStock);
        Assert.False(sim.Snapshot().ToolInTable);
        c.Dispose();
    }

    [Fact]
    public async Task Z_probing_with_the_automatic_plate_finds_the_material_on_the_table()
    {
        var (_, c) = await Homed(18);
        await MoveZ(c, -20);
        var r = await new ProbeCycle(c, new ProbeSettings { PlateThicknessMm = 15 }).RunAsync(ProbeKind.Z, 6);
        Assert.True(r.Success, r.Message + "\n" + string.Join("\n", r.Steps));
        Assert.Equal(-52, r.StockTopMPosZ!.Value, 2);    // 70 mm table − 18 mm material
        c.Dispose();
    }
}
