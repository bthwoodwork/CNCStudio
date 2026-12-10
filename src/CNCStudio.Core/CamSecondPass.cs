using System;
using System.Collections.Generic;
using System.Linq;
using Clipper2Lib;

namespace CNCStudio.Core;

/// <summary>
/// Operations that work together on a shape: grov- och finbearbetning med flera fräsar.
/// Each is an operation of its own with its own tool and settings – and its own program, as every tool is:
/// <list type="bullet">
/// <item>Pocket: the big cutter clears the pocket; a smaller cutter (PocketRest) then cuts only the rest –
/// the corners and narrow parts the big one could not reach (rest machining).</item>
/// <item>V-carving: a straight cutter (VCarveClear) first clears the wide flat bottoms at full depth; the V-bit then only
/// carves the sloping edges and a narrow band of the bottom along them – much faster than clearing with the V-bit.</item>
/// </list>
/// </summary>
public static class CamSecondPass
{
    private const int Precision = 4;
    private static readonly double DefaultAngleDeg = new CamOperation().ToolAngleDeg;

    /// <summary>
    /// The operations as they run. An operation that builds on another one of the same shape gets it as its
    /// <see cref="CamOperation.Parent"/> (<see cref="Link"/>); one with a second tool or a chamfer as settings
    /// (templates and projects from before operations could be added freely) is expanded into its passes.
    /// </summary>
    public static IEnumerable<CamOperation> Expand(IEnumerable<CamOperation> ops)
    {
        var all = ops as IReadOnlyList<CamOperation> ?? ops.ToList();
        for (int n = 0; n < all.Count; n++)
        {
            var op = all[n];
            if (Link(all, n) is { } linked) { yield return linked; continue; }
            var second = For(op);
            if (ChamferFor(op) is { } chamfer) yield return chamfer;                                  // the edge while the part is held
            if (second is not null && second.Kind == CamOperationKind.VCarveClear) yield return second;   // flat bottoms first
            yield return op;
            if (second is not null && second.Kind is CamOperationKind.PocketRest or CamOperationKind.Carve3DFinish) yield return second;   // details / finishing after
        }
    }

    /// <summary>
    /// An operation that depends on others of its shape, as it runs – or null when it stands on its own:
    /// <list type="bullet">
    /// <item>PocketRest: cuts what the pocket operations before it left. The smallest cutter so far decides, so several
    /// rest operations with smaller and smaller cutters each take only what is new to them.</item>
    /// <item>VCarveClear: the bottoms of the shape's V-carving, at its depth.</item>
    /// <item>V-carving with a VCarveClear on the same shape: only the edges and a band of the bottom along them.</item>
    /// </list>
    /// </summary>
    private static CamOperation? Link(IReadOnlyList<CamOperation> all, int index)
    {
        var op = all[index];
        if (op.Parent is not null) return null;
        switch (op.Kind)
        {
            case CamOperationKind.PocketRest:
            {
                var rest = op.Clone();
                rest.Parent = all.Take(index).Where(o => o.ShapeId == op.ShapeId && o.Kind is CamOperationKind.Pocket or CamOperationKind.PocketRest &&
                        o.ToolDiameter > op.ToolDiameter + 1e-9 && o.TotalDepth >= op.TotalDepth - 1e-6)
                    .OrderBy(o => o.ToolDiameter).FirstOrDefault();
                return rest;
            }
            case CamOperationKind.VCarveClear:
            {
                var clear = op.Clone();
                clear.Parent = all.FirstOrDefault(o => o.ShapeId == op.ShapeId && IsVCarve(o));
                if (clear.Parent is not null) clear.TotalDepth = VCarveToolpaths.MaxDepth(clear.Parent);
                return clear;
            }
            case CamOperationKind.VCarve or CamOperationKind.VCarvePlug when !op.SecondToolEnabled:
            {
                var clears = all.Where(o => o.ShapeId == op.ShapeId && o.Kind == CamOperationKind.VCarveClear).ToList();
                if (clears.Count == 0) return null;
                var v = op.Clone();
                v.SecondToolEnabled = true;
                v.SecondToolDiameter = clears.Max(o => o.ToolDiameter);      // the widest cutter leaves the widest band
                return v;
            }
            default: return null;
        }
    }

    private static bool IsVCarve(CamOperation o) => o.Kind is CamOperationKind.VCarve or CamOperationKind.VCarvePlug;

    /// <summary>
    /// An operation as operations that each have one tool and all their own settings, in run order: a second tool and
    /// a chamfer become operations of their own. They cut exactly what the passes of <see cref="Expand"/> do.
    /// The main operation keeps its identity.
    /// </summary>
    public static IReadOnlyList<CamOperation> Split(CamOperation op)
    {
        var chamfer = ChamferFor(op);
        var second = For(op);
        if (chamfer is null && second is null && !op.SecondToolEnabled && !op.ChamferEnabled) return new[] { op };
        var main = op.Clone();
        main.SecondToolEnabled = main.ChamferEnabled = false;
        if (second?.Kind == CamOperationKind.Carve3DFinish) main.Kind = CamOperationKind.Carve3DRough;
        foreach (var extra in new[] { chamfer, second })
            if (extra is not null) { extra.Parent = null; extra.Id = Guid.NewGuid(); }
        var list = new List<CamOperation>();
        if (chamfer is not null) list.Add(chamfer);
        if (second?.Kind == CamOperationKind.VCarveClear) { list.Add(second); second = null; }
        list.Add(main);
        if (second is not null) list.Add(second);
        return list;
    }

    /// <summary>
    /// The operation that says what a shape is (cut out, a hole, a pocket …) among all of its operations, or null without any:
    /// its outline cut, else the first one that is not just a detail of another.
    /// </summary>
    public static CamOperation? MainOperation(IEnumerable<CamOperation> ops, Guid shapeId)
    {
        var own = ops.Where(o => o.ShapeId == shapeId).ToList();
        return own.FirstOrDefault(o => o.Kind == CamOperationKind.Outside) ?? own.FirstOrDefault(o => o.Kind == CamOperationKind.Inside)
            ?? own.FirstOrDefault(o => o.Kind is not (CamOperationKind.Chamfer or CamOperationKind.PocketRest or CamOperationKind.VCarveClear or CamOperationKind.Carve3DFinish))
            ?? own.FirstOrDefault();
    }

    /// <summary>The place in the run order that does not depend on the list: facing first, outside contours last.</summary>
    public static int RunClass(CamOperationKind kind) => kind == CamOperationKind.Face ? -1 : kind == CamOperationKind.Outside ? 1 : 0;

    /// <summary>A shape's operations in the order they run.</summary>
    public static IReadOnlyList<CamOperation> RunOrder(IEnumerable<CamOperation> ops, Guid shapeId) =>
        ops.Where(o => o.ShapeId == shapeId).OrderBy(o => RunClass(o.Kind)).ToList();

    /// <summary>
    /// Adds a new operation where it belongs among its shape's: a chamfer before the cut that frees the edge, roughing before
    /// finishing, a pocket before its details, V-carving's bottoms before the V-bit – otherwise last.
    /// </summary>
    public static void Insert(List<CamOperation> ops, CamOperation op)
    {
        bool Before(CamOperation o) => o.ShapeId == op.ShapeId && op.Kind switch
        {
            CamOperationKind.Chamfer => o.Kind is CamOperationKind.Outside or CamOperationKind.Inside or CamOperationKind.Pocket,
            CamOperationKind.Carve3DRough or CamOperationKind.Carve3D => o.Kind == CamOperationKind.Carve3DFinish,
            CamOperationKind.Pocket => o.Kind == CamOperationKind.PocketRest,
            CamOperationKind.VCarveClear => IsVCarve(o),
            _ => false
        };
        int at = ops.FindIndex(Before);
        if (at < 0) ops.Add(op); else ops.Insert(at, op);
    }

    /// <summary>The identity of a pass made from an operation's settings: the same every time, so its toolpath stays cached.</summary>
    private static Guid PassId(CamOperation op, CamOperationKind kind)
    {
        var b = op.Id.ToByteArray();
        b[15] ^= (byte)(0x5A + (int)kind);
        return new Guid(b);
    }

    /// <summary>The chamfer pass (V-bit along the top edge) of a contour or pocket, or null without one.</summary>
    public static CamOperation? ChamferFor(CamOperation op)
    {
        if (!op.ChamferEnabled || op.Parent is not null || op.Kind is not (CamOperationKind.Outside or CamOperationKind.Inside or CamOperationKind.Pocket)) return null;
        double depth = ChamferToolpaths.Depth(op.ChamferWidthMm, op.ChamferAngleDeg);
        return new CamOperation
        {
            Id = PassId(op, CamOperationKind.Chamfer), ShapeId = op.ShapeId, Kind = CamOperationKind.Chamfer, Parent = op,
            ToolName = op.ChamferToolName, ToolKind = ToolKind.VBit, ToolDiameter = op.ChamferToolDiameter, ToolAngleDeg = op.ChamferAngleDeg,
            ChamferWidthMm = op.ChamferWidthMm, TotalDepth = Math.Round(depth, 4), DepthPerPass = Math.Round(depth, 4), UseTabs = false,
            FeedRate = op.ChamferFeedRate, PlungeRate = op.ChamferPlungeRate, SpindleRpm = op.ChamferSpindleRpm, Direction = op.Direction,
        };
    }

    /// <summary>The second tool's pass of <paramref name="op"/>, or null without one.</summary>
    public static CamOperation? For(CamOperation op)
    {
        if (!op.SecondToolEnabled || op.Parent is not null) return null;
        CamOperationKind kind;
        double depth;
        switch (op.Kind)
        {
            case CamOperationKind.Pocket: kind = CamOperationKind.PocketRest; depth = op.TotalDepth; break;
            case CamOperationKind.Carve3D: kind = CamOperationKind.Carve3DFinish; depth = op.TotalDepth; break;
            case CamOperationKind.VCarve or CamOperationKind.VCarvePlug:
                kind = CamOperationKind.VCarveClear;
                depth = VCarveToolpaths.MaxDepth(op);
                break;
            default: return null;
        }
        return new CamOperation
        {
            Id = PassId(op, kind), ShapeId = op.ShapeId, Kind = kind, Parent = op,
            ToolName = op.SecondToolName, ToolKind = kind == CamOperationKind.Carve3DFinish ? op.SecondToolKind : ToolKind.FlatEndMill, ToolDiameter = op.SecondToolDiameter,
            ToolAngleDeg = kind == CamOperationKind.Carve3DFinish ? op.SecondToolAngleDeg : DefaultAngleDeg,
            TotalDepth = depth, DepthPerPass = op.SecondDepthPerPass, UseTabs = false,
            FeedRate = op.SecondFeedRate, PlungeRate = op.SecondPlungeRate, SpindleRpm = op.SecondSpindleRpm,
            StepoverPercent = op.Kind == CamOperationKind.Pocket ? op.StepoverPercent
                : op.Kind == CamOperationKind.Carve3D ? FinishStepoverMm(op) / op.SecondToolDiameter * 100 : 40,
            Plunge = op.Plunge, RampAngleDeg = op.RampAngleDeg, RampFeedPercent = op.RampFeedPercent, Direction = op.Direction,
            RasterAngleDeg = kind == CamOperationKind.Carve3DFinish ? op.RasterAngleDeg : 0,
            ModelOnly = kind == CamOperationKind.Carve3DFinish && op.ModelOnly,
        };
    }

    /// <summary>3D finishing's default stepover: this share of the finishing tool's diameter.</summary>
    public const double DefaultFinishStepoverPercent = 10;

    /// <summary>3D finishing's default distance between rows for a tool of <paramref name="diameter"/> mm.</summary>
    public static double DefaultFinishStepoverMm(double diameter) => diameter * DefaultFinishStepoverPercent / 100;

    /// <summary>3D finishing's distance between rows: the operation's own, or the default for its second tool.</summary>
    public static double FinishStepoverMm(CamOperation op) =>
        op.SecondStepoverMm is double mm && mm > 0 ? mm : DefaultFinishStepoverMm(op.SecondToolDiameter);

    /// <summary>The second pass's toolpath: a pocket, but only where it is needed.</summary>
    public static ContourPreview Generate(DesignShape shape, CamOperation op, double materialThickness)
    {
        var parent = op.Parent ?? throw new ArgumentException(op.Kind == CamOperationKind.PocketRest
            ? "Detaljfräsningen tar det en större fräs inte nådde. Den behöver en fickfräsning på samma form, före den i listan, med större fräs och minst samma djup."
            : "Bottenrensningen hör till en V-carving – lägg till en V-carving på samma form.");
        if (CamValidation.GetError(op, materialThickness) is string problem) throw new ArgumentException(problem);
        PathsD area = op.Kind == CamOperationKind.PocketRest ? RestArea(shape, parent, op) : FloorArea(shape, parent);
        var pocketShape = ShapeOf(area) ?? throw new ArgumentException(op.Kind == CamOperationKind.PocketRest
            ? "Den stora fräsen når hela fickan – detaljfräsen behövs inte här."
            : "Formen har inga breda bottnar – den raka fräsen behövs inte här (V-fräsen gör allt).");
        var pocket = new CamOperation
        {
            ShapeId = op.ShapeId, Kind = CamOperationKind.Pocket, ToolDiameter = op.ToolDiameter, TotalDepth = op.TotalDepth,
            DepthPerPass = op.DepthPerPass, UseTabs = false, StepoverPercent = op.StepoverPercent, FeedRate = op.FeedRate, PlungeRate = op.PlungeRate,
            SpindleRpm = op.SpindleRpm, Plunge = op.Plunge, RampAngleDeg = op.RampAngleDeg, RampFeedPercent = op.RampFeedPercent,
        };
        try { return PocketToolpaths.Generate(pocketShape, pocket, materialThickness); }
        catch (ArgumentException ex) when (ex.Message.Contains("ryms inte"))
        {
            // Cutters close in size (8 then 3 mm): the corners left are small, and the cutter needs its whole width into the cleared part.
            if (op.Kind == CamOperationKind.PocketRest && ShapeOf(RestArea(shape, parent, op, op.ToolDiameter + 0.2)) is { } wider)
                try { return PocketToolpaths.Generate(wider, pocket, materialThickness); }
                catch (ArgumentException again) when (again.Message.Contains("ryms inte")) { }
            throw new ArgumentException(op.Kind == CamOperationKind.PocketRest
                ? $"Detaljfräsen (Ø {op.ToolDiameter:0.###} mm) ryms inte heller i det som är kvar – välj en ännu mindre."
                : $"Den raka fräsen (Ø {op.ToolDiameter:0.###} mm) ryms inte i bottnarna – välj en mindre.");
        }
    }

    /// <summary>
    /// What the big cutter left (the pocket minus everything its edge reached), grown by the small cutter's radius
    /// into the cleared part so the small cutter's loops cover all of it.
    /// </summary>
    public static PathsD RestArea(DesignShape shape, CamOperation big, CamOperation small, double? grow = null)
    {
        var region = PocketToolpaths.Region(shape);
        double R = big.ToolDiameter / 2, r = small.ToolDiameter / 2;
        var centres = Inflate(region, -R);
        var reached = centres.Count == 0 ? new PathsD() : Inflate(centres, R);
        var rest = Clipper.Difference(region, reached, FillRule.NonZero, Precision);
        // What the small cutter cannot reach either (corners tighter than r) is not worth a pass of its own.
        var smallCentres = Inflate(region, -r);
        var smallReach = smallCentres.Count == 0 ? new PathsD() : Inflate(smallCentres, r);
        var useful = Clipper.Intersect(rest, smallReach, FillRule.NonZero, Precision);
        useful = new PathsD(useful.Where(p => Math.Abs(Clipper.Area(p)) > 0.05 * r * r));
        if (Math.Abs(Clipper.Area(useful)) < Math.Max(0.2, 0.1 * r * r)) return new PathsD();
        return Clipper.Intersect(Inflate(useful, grow ?? r + 0.2), region, FillRule.NonZero, Precision);
    }

    /// <summary>
    /// V-carving's flat bottom (where the carving is at full depth), less a band along its edge that the V-bit
    /// still cuts – so the straight cutter's wall never touches the V's slope.
    /// </summary>
    public static PathsD FloorArea(DesignShape shape, CamOperation v)
    {
        double tan = Math.Tan(v.ToolAngleDeg * Math.PI / 360);
        double maxDepth = VCarveToolpaths.MaxDepth(v);
        double start = v.Kind == CamOperationKind.VCarvePlug ? v.InlayStartDepthMm : 0;
        var region = v.Kind == CamOperationKind.VCarvePlug ? VCarveToolpaths.PlugRegion(shape, v, maxDepth, tan) : PocketToolpaths.Region(shape);
        return Inflate(region, -(maxDepth - start) * tan);
    }

    /// <summary>How far into the bottom (beyond the full-depth line) the V-bit still cuts when a straight cutter clears the rest.</summary>
    public static double VBandMm(CamOperation v) => v.SecondToolDiameter / 2 + 0.5;

    private static PathsD Inflate(PathsD p, double d) =>
        new(Clipper.SimplifyPaths(Clipper.InflatePaths(p, d, JoinType.Round, EndType.Polygon, 2.0, Precision, 0.01), 0.005, true).Where(q => q.Count >= 3));

    private static DesignShape? ShapeOf(PathsD area)
    {
        if (area.Count == 0 || Math.Abs(Clipper.Area(area)) < 1e-3) return null;
        double x0 = area.Min(p => p.Min(v => v.x)), x1 = area.Max(p => p.Max(v => v.x));
        double y0 = area.Min(p => p.Min(v => v.y)), y1 = area.Max(p => p.Max(v => v.y));
        double w = Math.Max(x1 - x0, 1e-6), h = Math.Max(y1 - y0, 1e-6);
        return new DesignShape
        {
            Kind = ShapeKind.VectorPath, X = x0, Y = y0, Width = w, Height = h,
            Contours = area.Select(p => new VectorContour { Closed = true, Points = p.Select(v => new VectorPoint((v.x - x0) / w, (v.y - y0) / h)).ToList() }).ToList(),
        };
    }
}
