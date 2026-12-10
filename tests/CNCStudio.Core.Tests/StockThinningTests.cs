namespace CNCStudio.Core.Tests;

/// <summary>The 3D view shows the simulated material with fewer points: narrow grooves and narrow ridges must both stay.</summary>
public class StockThinningTests
{
    /// <summary>12 × 12 cells at the given height everywhere, then <paramref name="set"/> changes some.</summary>
    private static StockHeightMap Map(float height, Action<StockHeightMap> set)
    {
        var m = new StockHeightMap(12, 12, 0.5, 6, 6, 18);
        Array.Fill(m.Heights, height);
        set(m);
        return m;
    }

    private static void Column(StockHeightMap m, int i, float z) { for (int j = 0; j < m.Ny; j++) m.Heights[j * m.Nx + i] = z; }

    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    public void A_thin_letter_standing_up_from_a_deep_background_is_kept(int step)
    {
        // A one-cell wide stroke at 3.3 mm above a background 6.6 mm down, as the text in a relief.
        var h = Map(-6.6f, m => Column(m, 4, -3.3f)).Thinned(step);
        Assert.All(Enumerable.Range(0, h.GetLength(1)), j => Assert.Equal(-3.3, h[4 / step, j], 3));
        Assert.Equal(-6.6, h[h.GetLength(0) - 1, 0], 3);                 // the background beside it
    }

    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    public void A_narrow_groove_and_a_through_cut_are_kept(int step)
    {
        var groove = Map(0, m => Column(m, 7, -2)).Thinned(step);
        Assert.All(Enumerable.Range(0, groove.GetLength(1)), j => Assert.Equal(-2, groove[7 / step, j], 3));
        var through = Map(0, m => Column(m, 7, -18)).Thinned(step);
        Assert.All(Enumerable.Range(0, through.GetLength(1)), j => Assert.Equal(-18, through[7 / step, j], 3));
    }

    [Fact]
    public void Even_material_and_small_maps_are_unchanged()
    {
        var h = Map(-1.5f, _ => { }).Thinned(3);
        Assert.Equal(4, h.GetLength(0));
        Assert.All(h.Cast<double>(), v => Assert.Equal(-1.5, v, 3));
        var m = Map(0, x => x.Heights[5] = -4);
        Assert.Equal(1, m.ThinningStep(1000));
        Assert.Equal(-4, m.Thinned(1)[5, 0], 3);
        Assert.Equal(2, m.ThinningStep(36));
    }
}
