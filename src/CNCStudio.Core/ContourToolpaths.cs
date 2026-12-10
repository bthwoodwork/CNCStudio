using System;
using System.Collections.Generic;
using System.Linq;

namespace CNCStudio.Core;

/// <summary>Non-machine-executable XY centerline preview for elementary closed contours.</summary>
public sealed record CamPoint(double X, double Y);
public sealed record ContourPreview(IReadOnlyList<CamPoint> Centerline, IReadOnlyList<double> PassDepths,
    string Warning)
{
    // An imported or Boolean shape can contain several separate contours and holes.
    // Keep Centerline for existing elementary shapes and expose all contours for rendering.
    public IReadOnlyList<IReadOnlyList<CamPoint>> Centerlines { get; init; } =
        Array.Empty<IReadOnlyList<CamPoint>>();

    /// <summary>True for facing: Centerline is one open zigzag over the area, starting and ending outside it.</summary>
    public bool IsFace { get; init; }
    /// <summary>True for drilling: Centerline is the single hole centre and PassDepths are the pecks.</summary>
    public bool IsDrill { get; init; }
    /// <summary>
    /// Spiral drilling (a hole larger than the tool): Centerlines are closed circles, innermost first; each is cut as a
    /// spiral down through <see cref="PassDepths"/> (one turn per depth), then once flat at the bottom.
    /// </summary>
    public bool IsHelix { get; init; }
    /// <summary>Spiral drilling: the hole's centre (the tool goes there at the bottom before lifting).</summary>
    public CamPoint? HelixCentre { get; init; }
    /// <summary>Spiral drilling: the finished hole's diameter.</summary>
    public double HelixHoleDiameter { get; init; }
    /// <summary>True for a pocket: Centerlines are loops in cutting order (inside out).</summary>
    public bool IsPocket { get; init; }
    /// <summary>Pocket only: where the tool centre may go (the pocket shrunk by the tool radius).</summary>
    public IReadOnlyList<IReadOnlyList<CamPoint>> PocketCenterRegion { get; init; } =
        Array.Empty<IReadOnlyList<CamPoint>>();
    /// <summary>
    /// True for V-carving: Centerlines are closed loops in cutting order, each cut at its own depth
    /// (<see cref="LoopDepths"/>), already cut down to <see cref="LoopClearedDepths"/> before.
    /// </summary>
    public bool IsVCarve { get; init; }
    /// <summary>3D carving: each path has a Z per point in <see cref="PathZ"/> (work Z, 0 = stock top) and is cut whole.</summary>
    public bool Is3D { get; init; }
    public IReadOnlyList<IReadOnlyList<double>> PathZ { get; init; } = Array.Empty<IReadOnlyList<double>>();
    /// <summary>
    /// 3D carving: per path, the highest the material can be (work Z) anywhere the tool passes on a straight line from the
    /// previous path's end to this path's start – so the tool can cross just above it instead of lifting to travel height.
    /// Null (or missing) = no short link; travel as usual.
    /// </summary>
    public IReadOnlyList<double?> LinkStockTop { get; init; } = Array.Empty<double?>();
    public IReadOnlyList<double> LoopDepths { get; init; } = Array.Empty<double>();
    public IReadOnlyList<double> LoopClearedDepths { get; init; } = Array.Empty<double>();
    /// <summary>V-carving: true for a loop's last pass (its full depth); earlier passes of the same loop are false.</summary>
    public IReadOnlyList<bool> LoopFinal { get; init; } = Array.Empty<bool>();
    /// <summary>V-carving: true when the tool goes straight on from the previous loop at its depth (no lift).</summary>
    public IReadOnlyList<bool> LoopLinkAtDepth { get; init; } = Array.Empty<bool>();
    /// <summary>V-carving: the deepest cut (limited by the total depth and the bit's width).</summary>
    public double VCarveMaxDepth { get; init; }
    /// <summary>V-carving: wide parts were cleared flat at the deepest cut.</summary>
    public bool VCarveHasFloor { get; init; }
    /// <summary>Pocket only: uncut area left between the loops (mm²) – should be ~0.</summary>
    public double PocketRestArea { get; init; }
    /// <summary>Pocket only: area in inside corners the round tool cannot reach (mm²).</summary>
    public double PocketCornerArea { get; init; }
}

public static class ContourToolpaths
{
    public static ContourPreview Generate(DesignShape shape, CamOperation operation, double materialThickness)
    {
        var problem = CamValidation.GetError(operation, materialThickness);
        if (problem != null) throw new ArgumentException(problem);
        if (operation.Kind == CamOperationKind.Chamfer)
            return ChamferToolpaths.Generate(shape, operation);
        if (operation.Kind == CamOperationKind.Pocket)
            return PocketToolpaths.Generate(shape, operation, materialThickness);
        if (operation.Kind is CamOperationKind.Carve3D or CamOperationKind.Carve3DRough or CamOperationKind.Carve3DFinish)
            return Carve3DToolpaths.Generate(shape, operation, materialThickness);
        if (operation.Kind is CamOperationKind.PocketRest or CamOperationKind.VCarveClear)
            return CamSecondPass.Generate(shape, operation, materialThickness);
        if (operation.Kind is CamOperationKind.VCarve or CamOperationKind.VCarvePlug)
            return VCarveToolpaths.Generate(shape, operation, materialThickness);
        if (operation.Kind == CamOperationKind.Drill)
            return DrillToolpaths.Generate(shape, operation);
        if (operation.Kind == CamOperationKind.Face)
            return FaceToolpaths.Generate(shape, operation);
        if (shape.Kind == ShapeKind.VectorPath)
            throw new NotSupportedException("Konturer med importerade/Boolean-former kräver en robust polygon-offsetmotor. Ej implementerat ännu.");
        if (!double.IsFinite(shape.X) || !double.IsFinite(shape.Y) ||
            !double.IsFinite(shape.Width) || !double.IsFinite(shape.Height) ||
            shape.Width <= 0 || shape.Height <= 0)
            throw new ArgumentException("Ogiltig objektgeometri.");
        double r = operation.ToolDiameter / 2;
        double sign = operation.Kind == CamOperationKind.Outside ? 1 : -1;
        List<CamPoint> points;
        IReadOnlyList<IReadOnlyList<CamPoint>>? modelPaths = null;
        if (shape.Model is not null)
        {
            // The model's own outline, not its box.
            modelPaths = ModelOutline.Offset(shape, sign * r);
            if (modelPaths.Count == 0) throw new ArgumentException("Fräsen är för stor för invändig konturfräsning.");
            points = modelPaths[0].ToList();
        }
        else if (shape.Kind == ShapeKind.Rectangle)
        {
            double x0 = shape.X - sign * r, y0 = shape.Y - sign * r;
            double x1 = shape.X + shape.Width + sign * r;
            double y1 = shape.Y + shape.Height + sign * r;
            if (x1 <= x0 || y1 <= y0)
                throw new ArgumentException("Fräsen är för stor för invändig konturfräsning.");
            points = new List<CamPoint> { new(x0,y0),new(x1,y0),new(x1,y1),new(x0,y1),new(x0,y0) };
        }
        else if (shape.Kind == ShapeKind.Ellipse)
        {
            double a = shape.Width / 2, b = shape.Height / 2;
            // The minimum radius of curvature is min(a,b)^2 / max(a,b).
            double minCurvatureRadius = Math.Min(a,b) * Math.Min(a,b) / Math.Max(a,b);
            if (sign < 0 && r >= minCurvatureRadius)
                throw new ArgumentException("Fräsen är för stor för en korrekt invändig ellipsoffset.");
            double cx = shape.X+a, cy = shape.Y+b;
            int count = Math.Clamp((int)Math.Ceiling(Math.PI * (3*(a+b)-Math.Sqrt((3*a+b)*(a+3*b))) / 0.6), 96, 4096);
            points = new List<CamPoint>(count+1);
            for (int i=0; i<=count; i++)
            {
                double angle = 2*Math.PI*i/count;
                double cosine = Math.Cos(angle), sine = Math.Sin(angle);
                double nx = cosine/a, ny = sine/b;
                double length = Math.Sqrt(nx*nx+ny*ny);
                points.Add(new CamPoint(cx+a*cosine+sign*r*nx/length,
                                        cy+b*sine+sign*r*ny/length));
            }
        }
        else throw new NotSupportedException("Objekttypen saknar konturstrategi.");
        if (points.Any(p => !double.IsFinite(p.X) || !double.IsFinite(p.Y)))
            throw new ArgumentException("Ogiltiga beräknade koordinater.");
        var depths = new List<double>();
        for (double d=operation.DepthPerPass; d<operation.TotalDepth-1e-8; d+=operation.DepthPerPass)
            depths.Add(Math.Round(d,6));
        depths.Add(operation.TotalDepth);
        return new ContourPreview(points, depths,
            operation.UseTabs
            ? "Hållflikar är aktiverade men visas INTE i denna geometriförhandsvisning. Ej körbart fräsprogram."
            : "Endast XY-centrumlinje och planerade djupsteg. Inga säkra Z-rörelser eller G-code finns.")
        { Centerlines = modelPaths ?? new IReadOnlyList<CamPoint>[] { points } };
    }
}
