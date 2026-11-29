using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;

namespace CNCStudio.Core.GCode;

/// <summary>Material for simulating a G-code file in a project without material: its size and where X0 Y0 is on it.</summary>
public sealed record SimulationStock(double Width, double Length, double Thickness, WorkZero WorkZero, string Source);

/// <summary>
/// What a G-code file says about itself, for simulating it: the material from a <c>(STOCK/BLOCK,w,l,h,…)</c> comment
/// or from the program's extent, and the tool from a <c>(TOOL/MILL,d,r,…)</c> comment (r = corner radius:
/// half the diameter = ball nose). Z0 is taken to be the material's top, as CNC Studio's own programs have it.
/// </summary>
public static class GCodeHints
{
    private static readonly Regex StockBlock = new(@"\(\s*STOCK/BLOCK\s*,\s*([0-9.]+)\s*,\s*([0-9.]+)\s*,\s*([0-9.]+)", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex ToolMill = new(@"\(\s*TOOL/MILL\s*,\s*([0-9.]+)\s*,\s*([0-9.]+)", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    /// <summary>Margin around the program's extent when the material is guessed from it (mm).</summary>
    public const double MarginMm = 5;

    public static SimulationStock? Stock(IReadOnlyList<string> lines, IReadOnlyList<ProgramMove> moves)
    {
        // Where the program cuts (below Z0); without cuts, everything it feeds through.
        var cuts = moves.Where(m => !m.Rapid && Math.Min(m.Z0, m.Z1) < 0).ToList();
        var used = cuts.Count > 0 ? cuts : moves.Where(m => !m.Rapid).ToList();
        if (used.Count == 0) return null;
        double minX = used.Min(m => Math.Min(m.X0, m.X1)), maxX = used.Max(m => Math.Max(m.X0, m.X1));
        double minY = used.Min(m => Math.Min(m.Y0, m.Y1)), maxY = used.Max(m => Math.Max(m.Y0, m.Y1));
        double minZ = used.Min(m => Math.Min(m.Z0, m.Z1));
        double depth = Math.Max(0, -minZ);
        bool positive = minX >= -0.5 && minY >= -0.5;

        if (lines.Select(l => StockBlock.Match(l)).FirstOrDefault(m => m.Success) is { } sb &&
            Num(sb.Groups[1]) is double w && Num(sb.Groups[2]) is double l && Num(sb.Groups[3]) is double t && w > 0 && l > 0 && t > 0)
        {
            // The file's own material: the program must lie on it, with X0 Y0 at the front-left corner or the centre.
            if (positive && maxX <= w + 0.5 && maxY <= l + 0.5)
                return new SimulationStock(w, l, Math.Max(t, depth), WorkZero.FrontLeft, "materialet i filen (STOCK/BLOCK)");
            if (minX >= -w / 2 - 0.5 && maxX <= w / 2 + 0.5 && minY >= -l / 2 - 0.5 && maxY <= l / 2 + 0.5)
                return new SimulationStock(w, l, Math.Max(t, depth), WorkZero.Center, "materialet i filen (STOCK/BLOCK)");
        }
        double thickness = Math.Max(3, Math.Ceiling(depth + 2));
        if (positive)
            return new SimulationStock(Math.Ceiling(maxX + MarginMm), Math.Ceiling(maxY + MarginMm), thickness, WorkZero.FrontLeft, "programmets utbredning");
        double halfX = Math.Max(Math.Abs(minX), Math.Abs(maxX)) + MarginMm, halfY = Math.Max(Math.Abs(minY), Math.Abs(maxY)) + MarginMm;
        return new SimulationStock(Math.Ceiling(2 * halfX), Math.Ceiling(2 * halfY), thickness, WorkZero.Center, "programmets utbredning");
    }

    /// <summary>The tool from a <c>(TOOL/MILL,diameter,corner radius,…)</c> comment, or null.</summary>
    public static ToolSpec? Tool(IReadOnlyList<string> lines)
    {
        if (lines.Select(l => ToolMill.Match(l)).FirstOrDefault(m => m.Success) is not { } tm) return null;
        if (Num(tm.Groups[1]) is not double d || d <= 0) return null;
        double r = Num(tm.Groups[2]) ?? 0;
        var kind = Math.Abs(r - d / 2) < 1e-3 ? ToolKind.BallNose : ToolKind.FlatEndMill;
        return new ToolSpec(kind, d, 0);
    }

    private static double? Num(Group g) =>
        double.TryParse(g.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : null;
}
