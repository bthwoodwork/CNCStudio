using System;
using System.Collections.Generic;
using System.Globalization;

namespace CNCStudio.Core.Grbl;

/// <summary>
/// Points on the table in the same measure as the rulers in Maskin, <i>Material på bordet</i> and the tool marker:
/// mm from the home corner, always positive (0 … the machine's travel). GRBL's machine coordinates (MPos) are
/// −$13x … 0 after homing, whichever corner the switches are in, which is hard to think in; this converts both ways
/// with the machine's own $23 (homing direction) and $130/$131 (travel), and writes the way there in machine
/// coordinates (G53 G0, Z lifted first, as Gå till X0 Y0 and the saved places).
/// </summary>
public static class TablePoint
{
    /// <summary>Machine coordinates → mm from the home corner (as the tool marker shows them).</summary>
    public static (double X, double Y) FromMachine(double machineX, double machineY, IReadOnlyDictionary<int, double> s) =>
        Commissioning.DistanceFromSwitches(new[] { machineX, machineY }, s);

    /// <summary>mm from the home corner → machine coordinates (MPos).</summary>
    public static (double X, double Y) ToMachine(double fromHomeX, double fromHomeY, IReadOnlyDictionary<int, double> s) =>
        WorkZeroPlacement.MachinePosition(fromHomeX, fromHomeY, s);

    /// <summary>The machine's $23/$130/$131 from its profile, for when the machine is not connected (the profile is synced from $$).</summary>
    public static IReadOnlyDictionary<int, double> SettingsOf(MachineProfile m) => new Dictionary<int, double>
    {
        [23] = m.HomingDirInvertMask, [130] = m.WorkWidthMm, [131] = m.WorkLengthMm, [132] = m.ZTravelMm,
    };

    /// <summary>
    /// Null when (x, y) from the home corner can be reached: inside the travel, at least <paramref name="marginMm"/>
    /// from the switches and the far ends. Otherwise what is wrong, in the same measure.
    /// </summary>
    public static string? Check(double x, double y, IReadOnlyDictionary<int, double> s, double marginMm)
    {
        if (!double.IsFinite(x) || !double.IsFinite(y)) return "X och Y måste vara tal (mm från hemhörnet).";
        if (!s.TryGetValue(130, out var tx) || !s.TryGetValue(131, out var ty) || tx <= 0 || ty <= 0)
            return "Maskinens arbetsområde ($130/$131) är okänt.";
        string? Axis(string a, double v, double travel) =>
            v < marginMm - 1e-9 || v > travel - marginMm + 1e-9
                ? $"{a} {N(v)} mm ligger utanför det maskinen når: {N(marginMm)} … {N(travel - marginMm)} mm från hemhörnet ({N(marginMm)} mm marginal till gränslägena)."
                : null;
        return Axis("X", x, tx) ?? Axis("Y", y, ty);
    }

    /// <summary>The way to (x, y) from the home corner: Z up near the switch, then across – both in machine coordinates.</summary>
    public static IReadOnlyList<string> GoTo(double x, double y, IReadOnlyDictionary<int, double> s, double marginMm)
    {
        if (Check(x, y, s, marginMm) is string problem) throw new ArgumentException(problem);
        var (mx, my) = ToMachine(x, y, s);
        return new[] { $"G53 G0 Z{N(-marginMm)}", $"G53 G0 X{N(mx)} Y{N(my)}" };
    }

    private static string N(double v)
    {
        var r = Math.Round(v, 3, MidpointRounding.AwayFromZero);
        if (r == 0) r = 0;
        return r.ToString("0.###", CultureInfo.InvariantCulture);
    }
}
