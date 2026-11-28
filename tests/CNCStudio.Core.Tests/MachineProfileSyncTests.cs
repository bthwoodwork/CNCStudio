using System.Text.Json;
using CNCStudio.Core.Grbl;

namespace CNCStudio.Core.Tests;

/// <summary>
/// A project follows its machine's saved profile (so connecting does not ask again about settled differences),
/// and the demo machine is an X-Carve 500 like the real one.
/// </summary>
public class MachineProfileSyncTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "cncstudio-sync-" + Guid.NewGuid().ToString("N"));

    public void Dispose() { try { Directory.Delete(_folder, true); } catch (IOException) { } }

    [Fact]
    public void An_older_copy_in_the_project_is_replaced_by_the_machines_saved_profile()
    {
        var lib = new MachineLibrary(_folder);
        var machine = lib.All().First(p => !MachineLibrary.IsDemo(p));
        var oldCopy = MachineLibrary.Clone(machine);                       // saved with a project …
        machine.ZTravelMm = 100; machine.WorkWidthMm = 500; machine.WorkLengthMm = 500;
        lib.Save(machine);                                                 // … then the machine's values were taken from $$
        var newer = lib.NewerProfileFor(oldCopy);
        Assert.NotNull(newer);
        Assert.Equal((500.0, 500.0, 100.0), (newer!.WorkWidthMm, newer.WorkLengthMm, newer.ZTravelMm));
        Assert.Equal(machine.Id, newer.Id);
        Assert.NotSame(machine, newer);
    }

    [Fact]
    public void A_current_copy_or_an_unknown_machine_is_left_alone()
    {
        var lib = new MachineLibrary(_folder);
        var machine = lib.All().First(p => !MachineLibrary.IsDemo(p));
        Assert.Null(lib.NewerProfileFor(MachineLibrary.Clone(machine)));
        Assert.Null(lib.NewerProfileFor(new MachineProfile { Id = "finns-inte", WorkWidthMm = 123 }));
        Assert.Null(lib.NewerProfileFor(new MachineProfile { Id = null }));   // a project from before the library
    }

    [Fact]
    public void A_new_demo_machine_is_500_by_500_with_100_mm_z()
    {
        var sim = new SimulatedGrbl(stateFile: Path.Combine(_folder, "demomaskin.json"), startSettings: SimulatedGrbl.XCarve500Settings);
        Assert.Equal((500.0, 500.0, 100.0), (sim.Settings[130], sim.Settings[131], sim.Settings[132]));
        var frame = sim.Snapshot().PhysicalTravel;
        Assert.Equal(new[] { 500.0, 500.0, 100.0 }, frame);
        Assert.False(sim.UpgradedTravel);
    }

    private string OldStateFile(double x, double y, double z)
    {
        Directory.CreateDirectory(_folder);
        var settings = SimulatedGrbl.DefaultSettings.ToDictionary(kv => kv.Key, kv => kv.Value);
        settings[130] = x; settings[131] = y; settings[132] = z;
        var path = Path.Combine(_folder, "demomaskin.json");
        // As 0.9.82 and earlier wrote it: no version, G54 for the old frame.
        File.WriteAllText(path, JsonSerializer.Serialize(new { Settings = settings, Wcs = new[] { new[] { -700.0, -450, -31 }, new double[3], new double[3], new double[3], new double[3], new double[3] } }));
        return path;
    }

    [Fact]
    public async Task An_old_demo_at_the_former_default_750_is_moved_to_500_once_with_its_offsets_cleared()
    {
        var path = OldStateFile(750, 750, 65);
        var sim = new SimulatedGrbl(speedFactor: 60, stateFile: path, startSettings: SimulatedGrbl.XCarve500Settings);
        Assert.True(sim.UpgradedTravel);
        Assert.Equal((500.0, 500.0, 100.0), (sim.Settings[130], sim.Settings[131], sim.Settings[132]));
        Assert.Equal(new[] { 500.0, 500.0, 100.0 }, sim.Snapshot().PhysicalTravel);
        using (var c = new GrblClient(sim))
        {
            await c.ConnectAsync(TimeSpan.FromSeconds(1));
            Assert.Equal(new double[3], (await c.ReadParametersAsync())["G54"]);   // −700 would be outside a 500 table
            // Set by hand to 750 again afterwards: that is kept (the upgrade happens only once).
            Assert.True((await c.WriteSettingsAsync(new[] { (130, 750.0), (131, 750.0), (132, 65.0) })).Success);
        }
        var again = new SimulatedGrbl(stateFile: path, startSettings: SimulatedGrbl.XCarve500Settings);
        Assert.False(again.UpgradedTravel);
        Assert.Equal(750, again.Settings[130]);
    }

    [Fact]
    public void An_old_demo_with_a_travel_set_by_hand_is_kept()
    {
        var path = OldStateFile(600, 400, 80);
        var sim = new SimulatedGrbl(stateFile: path, startSettings: SimulatedGrbl.XCarve500Settings);
        Assert.False(sim.UpgradedTravel);
        Assert.Equal((600.0, 400.0, 80.0), (sim.Settings[130], sim.Settings[131], sim.Settings[132]));
        Assert.Equal(new[] { 600.0, 400.0, 80.0 }, sim.Snapshot().PhysicalTravel);
    }

    [Fact]
    public async Task The_500_demo_homes_to_minus_499_like_the_real_machine()
    {
        var sim = new SimulatedGrbl(speedFactor: 60, startSettings: SimulatedGrbl.XCarve500Settings);
        using var c = new GrblClient(sim);
        await c.ConnectAsync(TimeSpan.FromSeconds(1));
        Assert.True((await c.SendLineAsync("$H", timeout: TimeSpan.FromSeconds(60))).IsOk);
        var st = await c.RequestStatusAsync(TimeSpan.FromSeconds(2));
        Assert.Equal(-499, st!.MPos![0], 3);
        Assert.Equal(-499, st.MPos[1], 3);
    }
}
