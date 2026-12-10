using System;
using System.Collections.Generic;
using System.Linq;
using Clipper2Lib;

namespace CNCStudio.Core;

/// <summary>
/// A 3D model's outline seen from above: what its triangles cover of the shape's box, with holes right through the
/// model. Contours and chamfers follow it – the box is only how the model is placed. The model is drawn on a fine grid
/// (<see cref="GridSide"/> cells along its longer side) and the edge traced, so gaps and overlaps in the STL do no harm.
/// </summary>
public static class ModelOutline
{
    /// <summary>Cells along the longer side: 0.1 mm for a 300 mm model.</summary>
    public const int GridSide = 3000;
    private const int MinAreaCells = 100;              // specks and pinholes in the mesh
    private const int MaxCached = 16;

    private static readonly object Gate = new();
    private static readonly Dictionary<string, PathsD> Cache = new();

    /// <summary>The outline in mm (design coordinates); holes are separate paths (even-odd).</summary>
    public static PathsD Region(DesignShape s)
    {
        var model = s.Model ?? throw new ArgumentException("Formen är ingen 3D-modell.");
        return new PathsD(Unit(model).Select(p => new PathD(p.Select(v => new PointD(s.X + v.x * s.Width, s.Y + v.y * s.Height)))));
    }

    /// <summary>The outline in the model's box, 0–1 both ways (Y down, as in the drawing). Kept per model: only the first call takes time.</summary>
    public static PathsD Unit(Model3D model)
    {
        string key = model.Hash + "/" + model.Quarter;
        lock (Gate)
        {
            if (model.Hash.Length > 0 && Cache.TryGetValue(key, out var known)) return known;
            var made = Build(model);
            if (Cache.Count >= MaxCached) Cache.Clear();
            if (model.Hash.Length > 0) Cache[key] = made;
            return made;
        }
    }

    private static PathsD Build(Model3D model)
    {
        var tris = model.Triangles();
        double minX = double.MaxValue, maxX = double.MinValue, minY = double.MaxValue, maxY = double.MinValue;
        var pts = new (double X, double Y)[tris.Count * 3];
        int n = 0;
        foreach (var (a, b, c) in tris)
            foreach (var v in new[] { a, b, c })
            {
                var q = Model3D.Turn(v, model.Quarter);
                pts[n++] = (q.X, q.Y);
                minX = Math.Min(minX, q.X); maxX = Math.Max(maxX, q.X); minY = Math.Min(minY, q.Y); maxY = Math.Max(maxY, q.Y);
            }
        double w = Math.Max(maxX - minX, 1e-6), h = Math.Max(maxY - minY, 1e-6), cell = Math.Max(w, h) / GridSide;
        int nx = Math.Max(1, (int)Math.Round(w / cell)), ny = Math.Max(1, (int)Math.Round(h / cell));
        for (int i = 0; i < n; i++) pts[i] = ((pts[i].X - minX) / w * nx, (maxY - pts[i].Y) / h * ny);

        var gray = new byte[nx * ny];
        Array.Fill(gray, (byte)255);
        for (int t = 0; t < n; t += 3)
        {
            double top = Math.Min(pts[t].Y, Math.Min(pts[t + 1].Y, pts[t + 2].Y)), bottom = Math.Max(pts[t].Y, Math.Max(pts[t + 1].Y, pts[t + 2].Y));
            int j0 = Math.Max(0, (int)Math.Ceiling(top - 0.5 - 1e-6)), j1 = Math.Min(ny - 1, (int)Math.Floor(bottom - 0.5 + 1e-6));
            for (int j = j0; j <= j1; j++)
            {
                // Where the row through the cells' centres crosses the triangle.
                double y = Math.Clamp(j + 0.5, top, bottom), from = double.MaxValue, to = double.MinValue;
                for (int e = 0; e < 3; e++)
                {
                    var p = pts[t + e]; var q = pts[t + (e + 1) % 3];
                    if (y < Math.Min(p.Y, q.Y) || y > Math.Max(p.Y, q.Y)) continue;
                    bool level = Math.Abs(q.Y - p.Y) < 1e-12;
                    double x = level ? p.X : p.X + (q.X - p.X) * (y - p.Y) / (q.Y - p.Y), x2 = level ? q.X : x;
                    from = Math.Min(from, Math.Min(x, x2)); to = Math.Max(to, Math.Max(x, x2));
                }
                if (from > to) continue;
                int i0 = Math.Max(0, (int)Math.Ceiling(from - 0.5 - 1e-6)), i1 = Math.Min(nx - 1, (int)Math.Floor(to - 0.5 + 1e-6));
                if (i1 >= i0) Array.Fill(gray, (byte)0, j * nx + i0, i1 - i0 + 1);
            }
        }
        var traced = ImageTrace.Trace(gray, nx, ny, new TraceOptions { Threshold = 128, MinAreaPx = MinAreaCells, SmoothPx = 0.8 });
        return traced.Count == 0
            ? new PathsD { new PathD { new(0, 0), new(1, 0), new(1, 1), new(0, 1) } }      // seen edge-on: nothing to follow but the box
            : new PathsD(traced.Select(p => new PathD(p.Select(v => new PointD(v.x / nx, v.y / ny)))));
    }

    /// <summary>The outline and everything within <paramref name="margin"/> mm of it (even-odd).</summary>
    public static PathsD Grown(DesignShape s, double margin) =>
        Clipper.InflatePaths(Clipper.Union(Region(s), new PathsD(), FillRule.EvenOdd, 4), margin, JoinType.Round, EndType.Polygon, 2.0, 4, 0.05);

    /// <summary>The tool's centre lines along the outline: <paramref name="offset"/> mm outside it (negative = inside).</summary>
    public static IReadOnlyList<IReadOnlyList<CamPoint>> Offset(DesignShape s, double offset)
    {
        var region = Clipper.Union(Region(s), new PathsD(), FillRule.EvenOdd, 4);
        var moved = Clipper.InflatePaths(region, offset, JoinType.Round, EndType.Polygon, 2.0, 4, 0.01);
        // Holes first: the part is held by the material around it until its outline is cut.
        return Clipper.SimplifyPaths(moved, 0.02, true).Where(p => p.Count >= 3 && Math.Abs(Clipper.Area(p)) > 0.01)
            .OrderBy(p => Clipper.Area(p) > 0 ? 1 : 0)
            .Select(p => (IReadOnlyList<CamPoint>)p.Append(p[0]).Select(v => new CamPoint(v.x, v.y)).ToList()).ToList();
    }
}
