using System;
using System.Collections.Generic;
using System.Linq;

namespace CNCStudio.Core;

/// <summary>
/// 3D-fräsning från STL: raster passes along X (or at <see cref="CamOperation.RasterAngleDeg"/> to it) over the model's height map, the tool's
/// tip always at the height where its flat or round end just touches the surface (no gouging). Material outside the
/// shape counts as untouched, so the tool never cuts outside it (its edge gets the tool's radius). With
/// <see cref="CamOperation.ModelOnly"/> the area is the model's outline and a margin instead of the shape's box.
/// <list type="bullet">
/// <item>Roughing (Carve3DRough): level by level, depth per pass deep, leaving
/// <see cref="CamOperation.RoughAllowanceMm"/> on the surface (default <see cref="DefaultRoughAllowanceMm"/>); only where there is material left on that level, one area at a time (lifting between areas).</item>
/// <item>Finishing (Carve3DFinish, usually a ball nose, or the only tool): one zig-zag over the whole model following
/// the surface, small stepover – only where the model goes below the material's top (surfaces level with it are not cut).</item>
/// </list>
/// Paths have a Z per point (<see cref="ContourPreview.PathZ"/>).
/// </summary>
public static class Carve3DToolpaths
{
    public const double DefaultRoughAllowanceMm = 0.5;
    private const int MaxPoints = 3_000_000;

    /// <summary>
    /// <see cref="CamOperation.ModelOnly"/>: how far outside the model's outline the material is cleared. The tool must fit
    /// between the model and the material left standing, as wide as it is at the model's base, with room for at least one row there.
    /// Roughing clears one row more, so that finishing with the same tool and a finer stepover stays within it.
    /// </summary>
    public static double OutlineMargin(DesignShape shape, CamOperation op) =>
        2 * Widest(op, shape.Model?.DepthMm ?? 0) + (IsRough(op) ? 2 : 1) * Step(op) + 2 * Heightmap.CellFor(shape);

    private static bool IsRough(CamOperation op) => op.Kind == CamOperationKind.Carve3DRough || (op.Kind == CamOperationKind.Carve3D && op.SecondToolEnabled);

    /// <summary>
    /// True when finishing meets only material the roughing has been over: both take the whole box, or both only the model
    /// and the finishing tool stays within what the roughing cleared (its outermost row can be one step inside its margin).
    /// </summary>
    public static bool FinishWithinRoughing(DesignShape shape, CamOperation rough, CamOperation finish) =>
        rough.ModelOnly == finish.ModelOnly &&
        (!finish.ModelOnly || OutlineMargin(shape, finish) <= OutlineMargin(shape, rough) - Step(rough) + 1e-9);

    private static double Step(CamOperation op) => Math.Max(op.ToolDiameter * op.StepoverPercent / 100, 0.05);

    /// <summary>The tool's radius where it meets the material's top at the model's base (a tapered ball nose widens upwards).</summary>
    private static double Widest(CamOperation op, double depth) => op.ToolKind == ToolKind.TaperedBallNose
        ? ToolShape.RadiusAt(op.ToolKind, op.ToolDiameter / 2, op.ToolAngleDeg, depth + 1) : op.ToolDiameter / 2;

    public static ContourPreview Generate(DesignShape shape, CamOperation op, double thickness)
    {
        var model = shape.Model ?? throw new ArgumentException("3D-fräsning kräver en 3D-modell (Rita → 3D-modell från STL…).");
        if (op.ToolKind == ToolKind.VBit) throw new ArgumentException("3D-fräsning görs med rak fräs, kulfräs eller konisk kulfräs, inte V-fräs.");
        if (model.DepthMm > thickness + 1e-9) throw new ArgumentException($"Modellens djup ({model.DepthMm:0.##} mm) är större än materialet ({thickness:0.##} mm).");
        double margin = op.ModelOnly ? OutlineMargin(shape, op) : 0;
        var map = op.ModelOnly ? Heightmap.BuildWithin(shape, margin) : Heightmap.Build(shape);
        double r = op.ToolDiameter / 2;
        bool ball = op.ToolKind is ToolKind.BallNose or ToolKind.TaperedBallNose;
        bool finish = op.Kind == CamOperationKind.Carve3DFinish || (op.Kind == CamOperationKind.Carve3D && !op.SecondToolEnabled);
        bool rough = op.Kind == CamOperationKind.Carve3DRough || (op.Kind == CamOperationKind.Carve3D && op.SecondToolEnabled);
        double allowance = rough ? Math.Max(0, op.RoughAllowanceMm) : 0;
        double step = Step(op);
        double sample = Math.Max(map.Cell, 0.1);

        // The tool's tip height at (x, y) over a surface: the highest point under its end, lowered by the end's shape.
        // A tapered ball nose widens upwards: as far out as its cone reaches over the model's whole depth (and a little more).
        double outer = op.ToolKind == ToolKind.TaperedBallNose
            ? ToolShape.RadiusAt(op.ToolKind, r, op.ToolAngleDeg, model.DepthMm + allowance + 1)
            : r;
        int reach = (int)Math.Ceiling(outer / map.Cell);
        var kernel = new List<(int Di, int Dj, double Drop)>();
        for (int dj = -reach; dj <= reach; dj++)
            for (int di = -reach; di <= reach; di++)
            {
                double d = Math.Sqrt(di * di + dj * dj) * map.Cell;
                if (d > outer + 1e-9) continue;
                double drop = ToolShape.Height(op.ToolKind, r, op.ToolAngleDeg, d);
                if (double.IsFinite(drop)) kernel.Add((di, dj, drop));
            }
        double TipOver(float[] surface, double x, double y)
        {
            int ci = (int)Math.Floor((x - map.X0) / map.Cell), cj = (int)Math.Floor((y - map.Y0) / map.Cell);
            double best = double.MinValue;
            foreach (var (di, dj, drop) in kernel)
            {
                int i = ci + di, j = cj + dj;
                double h = i < 0 || j < 0 || i >= map.Nx || j >= map.Ny ? 0 : surface[j * map.Nx + i];
                if (h - drop > best) best = h - drop;
            }
            return Math.Min(best, 0);
        }
        double Tip(double x, double y) => TipOver(map.Z, x, y);

        double x0 = shape.X - margin, x1 = shape.X + shape.Width + margin, y0 = shape.Y - margin, y1 = shape.Y + shape.Height + margin;
        // The rows' direction: (c, s) from X. The grid is in the turned frame – u along the rows, v across them – and covers
        // the shape's rectangle; at 0° u = x and v = y. Grid points outside the rectangle meet untouched material (never cut).
        double angle = ((op.RasterAngleDeg % 180) + 180) % 180;
        if (angle < 1e-6 || angle > 180 - 1e-6) angle = 0;
        double c = angle == 0 ? 1 : Math.Cos(angle * Math.PI / 180), s = angle == 0 ? 0 : Math.Sin(angle * Math.PI / 180);
        var corners = new[] { (X: x0, Y: y0), (X: x1, Y: y0), (X: x0, Y: y1), (X: x1, Y: y1) };
        double u0 = corners.Min(p => c * p.X + s * p.Y), u1 = corners.Max(p => c * p.X + s * p.Y);
        double v0 = corners.Min(p => -s * p.X + c * p.Y), v1 = corners.Max(p => -s * p.X + c * p.Y);
        (double X, double Y) At(double u, double v) => angle == 0 ? (u, v) : (c * u - s * v, s * u + c * v);
        var rows = new List<double>();
        for (double v = v0; v < v1 + 1e-9; v += step) rows.Add(Math.Min(v, v1));
        if (rows[^1] < v1 - 1e-6) rows.Add(v1);
        var xs = new List<double>();
        for (double u = u0; u < u1 + 1e-9; u += sample) xs.Add(Math.Min(u, u1));
        if (xs[^1] < u1 - 1e-6) xs.Add(u1);
        var tips = rows.Select(v => xs.Select(u => { var q = At(u, v); return Tip(q.X, q.Y); }).ToArray()).ToList();

        var paths = new List<IReadOnlyList<CamPoint>>();
        var zs = new List<IReadOnlyList<double>>();
        var links = new List<double?>();
        int total = 0;

        // Short links between roughing runs: the material is never higher than its bound (below), so the tool can cross
        // just above it instead of lifting to travel height. Only when the rows overlap (no uncut strips between them).
        bool linksPossible = step < 2 * r - 1e-9;
        // A ball (or tapered) end leaves a scallop between rows above the tips it cut at.
        double scallop = ball ? r - Math.Sqrt(Math.Max(r * r - step * step / 4, 0)) : 0;
        double[][]? bound = null;
        void BoundFor(double previousDepth)
        {
            // After the levels down to previousDepth the material at a tool position is at most
            // min(0, max(-previousDepth, tip + allowance)). Material the moving tool can touch lies within its reach of the
            // crossing, and was cut from a row point within its reach of that material: widen by twice the reach (+ one step).
            var b = tips.Select(row => row.Select(t => Math.Min(0, Math.Max(-previousDepth, t + allowance))).ToArray()).ToList();
            int wx = (int)Math.Ceiling((2 * outer + sample) / sample), wy = (int)Math.Ceiling((2 * outer + step) / step);
            var across = b.Select(row => Enumerable.Range(0, row.Length)
                .Select(i => { double best = double.MinValue; for (int d = Math.Max(0, i - wx); d <= Math.Min(row.Length - 1, i + wx); d++) best = Math.Max(best, row[d]); return best; })
                .ToArray()).ToList();
            bound = Enumerable.Range(0, across.Count)
                .Select(k => Enumerable.Range(0, xs.Count)
                    .Select(i => { double best = double.MinValue; for (int d = Math.Max(0, k - wy); d <= Math.Min(across.Count - 1, k + wy); d++) best = Math.Max(best, across[d][i]); return best; })
                    .ToArray()).ToArray();
        }
        double? LinkTop((double X, double Y) a, (double X, double Y) b)
        {
            if (bound is null) return null;
            double len = Math.Sqrt((b.X - a.X) * (b.X - a.X) + (b.Y - a.Y) * (b.Y - a.Y));
            int n = Math.Max(1, (int)Math.Ceiling(len / sample));
            double top = double.MinValue;
            for (int t = 0; t <= n; t++)
            {
                double x = a.X + (b.X - a.X) * t / n, y = a.Y + (b.Y - a.Y) * t / n;
                int i = Math.Clamp((int)Math.Round((c * x + s * y - u0) / sample), 0, xs.Count - 1);
                int k = Math.Clamp((int)Math.Round((-s * x + c * y - v0) / step), 0, rows.Count - 1);
                top = Math.Max(top, bound[k][i]);
            }
            return Math.Min(0, top + scallop);
        }

        void Add(List<(double X, double Y, double Z)> pts, bool link = false)
        {
            var s = Simplify(pts);
            if (s.Count < 2) return;
            total += s.Count;
            if (total > MaxPoints) throw new NotSupportedException("För många punkter – öka stegningen eller minska modellen.");
            double? linkTop = link && linksPossible && paths.Count > 0
                ? LinkTop((paths[^1][^1].X, paths[^1][^1].Y), (s[0].X, s[0].Y)) : null;
            paths.Add(s.Select(p => new CamPoint(p.X, p.Y)).ToList());
            zs.Add(s.Select(p => p.Z).ToList());
            links.Add(linkTop);
        }

        // Finishing: only where the tool goes below the material's top. Surfaces level with the material (a flat top
        // around a bowl, the top of a relief) are left alone – to face the material first, plane it before (Planfräsning).
        // The zig-zag is cut into runs there; between runs the tool crosses just above the material top (never higher than 0).
        // A stretch level with the material is skipped only when that wins time: a link costs a lift and a plunge
        // (about 15 mm of feed at the usual plunge rate), so the stretch along the surface must be that much longer than
        // the straight way across. Short stretches – the band along the shape's edge, a narrow ridge – are ridden over
        // at the surface as before, without lifting.
        const double SurfaceEps = 0.01, LiftWorthMm = 15;
        static double Length(List<(double X, double Y, double Z)> p, int from, int to)
        {
            double len = 0;
            for (int i = from + 1; i <= to; i++) len += Math.Sqrt((p[i].X - p[i - 1].X) * (p[i].X - p[i - 1].X) + (p[i].Y - p[i - 1].Y) * (p[i].Y - p[i - 1].Y));
            return len;
        }
        void AddBelowSurface(List<(double X, double Y, double Z)> pts)
        {
            if (linksPossible) BoundFor(0);                 // nothing is higher than the material's top
            var run = new List<(double X, double Y, double Z)>();
            int i = 0;
            while (i < pts.Count)
            {
                if (pts[i].Z < -SurfaceEps) { run.Add(pts[i]); i++; continue; }
                // A stretch at the surface from i to j-1.
                int j = i;
                while (j < pts.Count && pts[j].Z >= -SurfaceEps) j++;
                bool leading = run.Count == 0, trailing = j >= pts.Count;
                if (leading || trailing)
                {
                    if (!leading) run.Add(pts[i]);                      // end on the surface where the cut ends
                    else if (!trailing) run.Add(pts[j - 1]);            // start on the surface where the cut begins
                }
                else
                {
                    double along = Length(pts, i - 1, j), straight = Math.Sqrt((pts[j].X - pts[i - 1].X) * (pts[j].X - pts[i - 1].X) + (pts[j].Y - pts[i - 1].Y) * (pts[j].Y - pts[i - 1].Y));
                    if (along - straight < LiftWorthMm) run.AddRange(pts.GetRange(i, j - i));   // ride over it
                    else { run.Add(pts[i]); Add(run, link: true); run = new() { pts[j - 1] }; }
                }
                i = j;
            }
            Add(run, link: true);
        }

        // Roughing: the material left, cell by cell, so that a step between rows never meets more than one level of it
        // (between the rows' ends there are points left standing from the levels above).
        float[]? stock = null;
        string restNote = "";
        void Cut(double x, double y, double z)
        {
            if (stock is null) return;
            int ci = (int)Math.Floor((x - map.X0) / map.Cell), cj = (int)Math.Floor((y - map.Y0) / map.Cell);
            foreach (var (di, dj, drop) in kernel)
            {
                int i = ci + di, j = cj + dj;
                if (i >= 0 && j >= 0 && i < map.Nx && j < map.Ny && z + drop < stock[j * map.Nx + i]) stock[j * map.Nx + i] = (float)(z + drop);
            }
        }
        double Bite(double x, double y, double z)
        {
            if (stock is null) return 0;
            int ci = (int)Math.Floor((x - map.X0) / map.Cell), cj = (int)Math.Floor((y - map.Y0) / map.Cell);
            double most = 0;
            foreach (var (di, dj, drop) in kernel)
            {
                int i = ci + di, j = cj + dj;
                most = Math.Max(most, (i < 0 || j < 0 || i >= map.Nx || j >= map.Ny ? 0 : stock[j * map.Nx + i]) - z - drop);
            }
            return most;
        }

        // Runs (parts of rows) in an order that finishes one area before the next: always on to the nearest run left, from
        // whichever end is nearer. Next to each other they are joined along the surface, without lifting. Between areas the
        // tool crosses above the material as it was before this level, so the order does not matter for what it can meet.
        void AddRuns(List<(int Row, int From, int To)> runs, double floor, double previous, bool surface, Func<double, double, double>? lowest = null, double[][]? rowLowest = null)
        {
            if (runs.Count == 0) return;
            double maxJoin = surface ? LiftWorthMm : 2 * op.ToolDiameter;
            double Dist((double X, double Y) a, (double X, double Y) b) => Math.Sqrt((b.X - a.X) * (b.X - a.X) + (b.Y - a.Y) * (b.Y - a.Y));
            (double X, double Y) Grid(int row, int i) => At(xs[i], rows[row]);
            // lowest: rest machining in steps – no deeper than this level under the larger tool's surface.
            double Z(double x, double y) => Math.Max(Math.Max(floor, Tip(x, y) + allowance), lowest?.Invoke(x, y) ?? double.MinValue);
            (double X, double Y)? start = paths.Count > 0 ? (paths[^1][^1].X, paths[^1][^1].Y) : null;

            // Row by row as they come, every other row backwards; kept when the nearest-first order is no shorter.
            var plain = runs.GroupBy(q => q.Row).SelectMany(g => g.Key % 2 == 0 ? g.Select(q => (Run: q, Back: false)) : g.Reverse().Select(q => (Run: q, Back: true))).ToList();
            var left = runs.GroupBy(q => q.Row).ToDictionary(g => g.Key, g => g.ToList());
            var nearest = new List<((int Row, int From, int To) Run, bool Back)>();
            var at = start ?? Grid(runs[0].Row, runs[0].From);
            int atRow = Math.Clamp((int)Math.Round((-s * at.X + c * at.Y - v0) / step), 0, rows.Count - 1);
            while (nearest.Count < runs.Count)
            {
                double best = double.MaxValue;
                ((int Row, int From, int To) Run, bool Back) pick = default;
                for (int d = 0; d < rows.Count && (d - 1) * step < best; d++)
                    foreach (int row in d == 0 ? new[] { atRow } : new[] { atRow + d, atRow - d })
                        if (left.TryGetValue(row, out var here))
                            foreach (var q in here)
                            {
                                double a = Dist(at, Grid(row, q.From)), b = Dist(at, Grid(row, q.To));
                                if (Math.Min(a, b) < best - 1e-9) { best = Math.Min(a, b); pick = (q, b < a); }
                            }
                nearest.Add(pick);
                if (left[pick.Run.Row].Count == 1) left.Remove(pick.Run.Row); else left[pick.Run.Row].Remove(pick.Run);
                atRow = pick.Run.Row;
                at = Grid(atRow, pick.Back ? pick.Run.From : pick.Run.To);
            }
            double Between(List<((int Row, int From, int To) Run, bool Back)> order)
            {
                double sum = 0;
                var p = start;
                foreach (var (q, back) in order)
                {
                    if (p is { } from) { double d = Dist(from, Grid(q.Row, back ? q.To : q.From)); sum += d + (d > maxJoin ? LiftWorthMm : 0); }
                    p = Grid(q.Row, back ? q.From : q.To);
                }
                return sum;
            }

            // The way to the next run along the surface, or null when the tool should lift instead.
            List<(double X, double Y, double Z)>? Join((double X, double Y, double Z) a, (double X, double Y, double Z) b)
            {
                double len = Dist((a.X, a.Y), (b.X, b.Y));
                if (!linksPossible || len > maxJoin) return null;
                int n = Math.Max(1, (int)Math.Ceiling(len / sample));
                var way = new List<(double X, double Y, double Z)>();
                double climb = 0, z = a.Z;
                for (int i = 1; i <= n; i++)
                {
                    double x = a.X + (b.X - a.X) * i / n, y = a.Y + (b.Y - a.Y) * i / n, next = i == n ? b.Z : Z(x, y);
                    // Roughing: only through what this level takes. Higher up there is a part of the model in the way.
                    if (!surface && (next > -previous + 0.5 || Bite(x, y, next) > -previous - floor + 0.1)) return null;
                    climb += Math.Abs(next - z);
                    z = next;
                    if (i < n) way.Add((x, y, next));
                }
                return climb > LiftWorthMm ? null : way;
            }

            var pts = new List<(double X, double Y, double Z)>();
            int inset = (int)Math.Ceiling((r - Math.Sqrt(Math.Max(r * r - step * step / 4, 0)) + map.Cell) / sample), lastRun = 0;
            foreach (var (q, reversed) in Between(nearest) < Between(plain) ? nearest : plain)
            {
                var run = new List<(double X, double Y, double Z)>();
                for (int i = q.From; i <= q.To; i++) { var g = Grid(q.Row, i); run.Add((g.X, g.Y, Math.Max(Math.Max(floor, tips[q.Row][i] + allowance), rowLowest?[q.Row][i] ?? double.MinValue))); }
                if (reversed) run.Reverse();
                if (pts.Count > 0)
                {
                    // Straight between the ends, or else a little way in on the rows, where no points are left standing.
                    bool joined = false;
                    foreach (int back in surface ? new[] { 0 } : new[] { 0, inset, 2 * inset })
                    {
                        if (back >= lastRun || back >= run.Count || Join(pts[^(1 + back)], run[back]) is not { } way) continue;
                        for (int i = 0, end = pts.Count - 1; i < back; i++) pts.Add(pts[end - 1 - i]);
                        pts.AddRange(way);
                        for (int i = back; i > 0; i--) pts.Add(run[i]);
                        foreach (var w in way) Cut(w.X, w.Y, w.Z);
                        joined = true;
                        break;
                    }
                    if (!joined) { Add(pts, link: true); pts = new(); }
                }
                pts.AddRange(run);
                lastRun = run.Count;
                foreach (var w in run) Cut(w.X, w.Y, w.Z);
            }
            Add(pts, link: true);
        }

        var levels = new List<double>();
        if (finish && op.Kind == CamOperationKind.Carve3DFinish) levels.Add(model.DepthMm);
        else { for (double d = op.DepthPerPass; d < model.DepthMm - 1e-9; d += op.DepthPerPass) levels.Add(d); levels.Add(model.DepthMm); }

        if (finish && levels.Count == 1 && op.Kind == CamOperationKind.Carve3DFinish && op.RestMachining)
        {
            // Only where the finishing before (a larger tool) left material: its surface, minus the model, is the rest.
            var before = op.RestFrom ?? throw new ArgumentException("Restfräsningen behöver en finfräsning med en större fräs före sig på samma modell.");
            var left = RestLeft(map, before, model.DepthMm);
            // Rows go over every point within reach of the rest (the tool's widest at the rest's depth, plus a row).
            int nx = map.Nx, ny = map.Ny;
            var rest = new bool[nx * ny];
            int restCells = 0;
            // The larger tool's own scallops between its rows are not rest.
            double br = before.Diameter / 2, scallopBefore = before.Kind == ToolKind.FlatEndMill ? 0 : br - Math.Sqrt(Math.Max(br * br - before.StepoverMm * before.StepoverMm / 4, 0));
            double tolerance = Math.Max(RestToleranceMm, scallopBefore + 0.02);
            for (int k = 0; k < rest.Length; k++) if (left[k] - map.Z[k] > tolerance) { rest[k] = true; restCells++; }
            if (restCells == 0) throw new ArgumentException($"Den förra finfräsen (Ø {before.Diameter:0.##} mm) kommer åt hela ytan – restfräsningen har inget att fräsa.");
            // The rest is where the larger tool's end did not fit: corners and grooves the finer end reaches with its tip.
            int grow = (int)Math.Ceiling((r + step + map.Cell) / map.Cell);
            var near = Grow(rest, nx, ny, grow);
            bool Near(double x, double y)
            {
                int i = (int)Math.Floor((x - map.X0) / map.Cell), j = (int)Math.Floor((y - map.Y0) / map.Cell);
                return i >= 0 && j >= 0 && i < nx && j < ny && near[j * nx + i];
            }
            int ride = (int)(RestRideMm / sample);
            if (linksPossible) BoundFor(0);
            // Deep rest (a groove the larger end could not get into) is taken in steps of the depth per pass, each over only
            // what is still there: never more than one step under what the step before (or the larger tool) left.
            double perPass = Math.Max(0.1, op.DepthPerPass);
            var above = rows.Select(v => xs.Select(u => { var q = At(u, v); return TipOver(left, q.X, q.Y); }).ToArray()).ToArray();
            double deepest = 0;
            for (int k = 0; k < rows.Count; k++) for (int i = 0; i < xs.Count; i++) deepest = Math.Max(deepest, above[k][i] - tips[k][i]);
            int steps = Math.Max(1, (int)Math.Ceiling(deepest / perPass - 1e-9));
            for (int p = 1; p < steps; p++)
            {
                double down = p * perPass;
                var level = above.Select((row, k) => row.Select((a, i) => Math.Max(tips[k][i], a - down)).ToArray()).ToArray();
                var stepRuns = new List<(int Row, int From, int To)>();
                for (int k = 0; k < rows.Count; k++)
                {
                    int from = -1, last = -1;
                    for (int i = 0; i < xs.Count; i++)
                    {
                        // Only where this step takes something: below what the step before left.
                        if (level[k][i] >= Math.Max(tips[k][i], above[k][i] - (down - perPass)) - SurfaceEps || tips[k][i] >= -SurfaceEps) continue;
                        if (from >= 0 && i - last > ride) { if (last > from) stepRuns.Add((k, from, last)); from = -1; }
                        if (from < 0) from = i;
                        last = i;
                    }
                    if (from >= 0 && last > from) stepRuns.Add((k, from, last));
                }
                AddRuns(stepRuns, -model.DepthMm, 0, surface: true, (x, y) => TipOver(left, x, y) - down, level);
            }
            var runs = new List<(int Row, int From, int To)>();
            for (int k = 0; k < rows.Count; k++)
            {
                int from = -1, last = -1;
                for (int i = 0; i < xs.Count; i++)
                {
                    if (tips[k][i] >= -SurfaceEps) continue;
                    var q = At(xs[i], rows[k]);
                    if (!Near(q.X, q.Y)) continue;
                    if (from >= 0 && i - last > ride) { runs.Add((k, from, last)); from = -1; }
                    if (from < 0) from = i;
                    last = i;
                }
                if (from >= 0) runs.Add((k, from, last));
            }
            AddRuns(runs, -model.DepthMm, 0, surface: true);
            restNote = $" Restfräsning efter Ø {before.Diameter:0.##} mm: {100.0 * restCells / rest.Length:0.#} % av ytan har mer än {tolerance:0.##} mm kvar" +
                       (steps > 1 ? $", som mest {deepest:0.#} mm – tas i {steps} steg à högst {perPass:0.##} mm." : ".");
        }
        else if (finish && levels.Count == 1 && op.ModelOnly)
        {
            // Only the model and as far out as the tool needs to reach down beside it – not up the material left standing.
            var area = ModelOutline.Grown(shape, Widest(op, model.DepthMm) + step + map.Cell)
                .Select(p => p.Select(q => (U: c * q.x + s * q.y, V: -s * q.x + c * q.y)).ToArray()).ToList();
            var runs = new List<(int Row, int From, int To)>();
            int ride = (int)(LiftWorthMm / sample);
            for (int k = 0; k < rows.Count; k++)
            {
                var cuts = new List<double>();
                foreach (var p in area)
                    for (int i = 0, j = p.Length - 1; i < p.Length; j = i++)
                        if ((p[i].V > rows[k]) != (p[j].V > rows[k])) cuts.Add(p[i].U + (p[j].U - p[i].U) * (rows[k] - p[i].V) / (p[j].V - p[i].V));
                cuts.Sort();
                for (int q = 0; q + 1 < cuts.Count; q += 2)
                {
                    int from = -1, last = -1;
                    for (int i = Math.Max(0, (int)Math.Ceiling((cuts[q] - u0) / sample)); i < xs.Count && xs[i] <= cuts[q + 1]; i++)
                    {
                        if (tips[k][i] >= -SurfaceEps) continue;
                        // Short stretches level with the material are ridden over, long ones skipped.
                        if (from >= 0 && i - last > ride) { runs.Add((k, from, last)); from = -1; }
                        if (from < 0) from = i;
                        last = i;
                    }
                    if (from >= 0) runs.Add((k, from, last));
                }
            }
            if (linksPossible) BoundFor(0);
            AddRuns(runs, -model.DepthMm, 0, surface: true);
        }
        else if (finish && levels.Count == 1 && angle != 0)
        {
            // A zig-zag over everything with the rows at an angle to X: rows across the rectangle, each clipped to it,
            // the step between rows along its edge following the surface.
            double vMin = v0, vMax = v1;
            var pts = new List<(double, double, double)>();
            (double X, double Y)? last = null;
            int row = 0;
            for (double v = vMin + step / 2; v < vMax; v += step)
            {
                // The row's points are v·(−s, c) + t·(c, s); clip t to the rectangle.
                double tMin = double.MinValue, tMax = double.MaxValue;
                void Slab(double origin, double dir, double lo, double hi)
                {
                    if (Math.Abs(dir) < 1e-12) { if (origin < lo - 1e-9 || origin > hi + 1e-9) { tMin = 1; tMax = 0; } return; }
                    double t1 = (lo - origin) / dir, t2 = (hi - origin) / dir;
                    tMin = Math.Max(tMin, Math.Min(t1, t2)); tMax = Math.Min(tMax, Math.Max(t1, t2));
                }
                Slab(-s * v, c, x0, x1);
                Slab(c * v, s, y0, y1);
                if (tMax - tMin < 1e-6) continue;
                var ts = new List<double>();
                for (double t = tMin; t < tMax - 1e-9; t += sample) ts.Add(t);
                ts.Add(tMax);
                if (row++ % 2 == 1) ts.Reverse();
                (double X, double Y) P(double t) => (Math.Clamp(-s * v + c * t, x0, x1), Math.Clamp(c * v + s * t, y0, y1));
                if (last is { } l)
                {
                    var b = P(ts[0]);
                    double len = Math.Sqrt((b.X - l.X) * (b.X - l.X) + (b.Y - l.Y) * (b.Y - l.Y));
                    int n = (int)Math.Ceiling(len / sample);
                    for (int i = 1; i < n; i++) { double x = l.X + (b.X - l.X) * i / n, y = l.Y + (b.Y - l.Y) * i / n; pts.Add((x, y, Tip(x, y) + allowance)); }
                }
                foreach (double t in ts) { var p = P(t); pts.Add((p.X, p.Y, Tip(p.X, p.Y) + allowance)); }
                last = P(ts[^1]);
            }
            AddBelowSurface(pts);
        }
        else if (finish && levels.Count == 1)
        {
            // A zig-zag over everything, the step between rows following the surface too.
            var pts = new List<(double, double, double)>();
            for (int k = 0; k < rows.Count; k++)
            {
                var order = k % 2 == 0 ? Enumerable.Range(0, xs.Count) : Enumerable.Range(0, xs.Count).Reverse();
                foreach (int i in order) pts.Add((xs[i], rows[k], tips[k][i] + allowance));
                if (k + 1 < rows.Count)
                {
                    double xe = k % 2 == 0 ? xs[^1] : xs[0];
                    for (double y = rows[k] + sample; y < rows[k + 1] - 1e-9; y += sample) pts.Add((xe, y, Tip(xe, y) + allowance));
                }
            }
            AddBelowSurface(pts);
        }
        else
        {
            double previous = 0;
            stock = new float[map.Nx * map.Ny];
            foreach (double depth in levels)
            {
                double floor = -depth;
                if (linksPossible) BoundFor(previous);
                var runs = new List<(int Row, int From, int To)>();
                for (int k = 0; k < rows.Count; k++)
                {
                    int from = -1;
                    for (int i = 0; i <= xs.Count; i++)
                    {
                        bool cut = i < xs.Count && Math.Max(floor, tips[k][i] + allowance) < -previous - 1e-6;
                        if (cut && from < 0) from = i;
                        if (!cut && from >= 0) { if (i - from > 1) runs.Add((k, from, i - 1)); from = -1; }
                    }
                }
                AddRuns(runs, floor, previous, surface: false);
                previous = depth;
            }
        }
        if (paths.Count == 0) throw new ArgumentException("Inget att fräsa – modellen är platt eller djupet 0.");
        string warn = rough
            ? $"Grovfräsning lämnar {allowance:0.##} mm till finfräsningen."
            : finish && !ball ? "Rak fräs för finfräsning ger trappsteg i sluttningar – en kulfräs ger jämnare yta." : "";
        warn = (warn + restNote).Trim();
        return new ContourPreview(paths[0], levels, warn) { Centerlines = paths, PathZ = zs, Is3D = true, LinkStockTop = links };
    }

    /// <summary>Rest machining cuts where the finishing before it left more than this above the model (mm).</summary>
    public const double RestToleranceMm = 0.05;
    /// <summary>Rest machining: gaps shorter than this along a row are ridden over at the surface instead of lifted (mm).</summary>
    private const double RestRideMm = 4;

    /// <summary>
    /// The surface the finishing tool <paramref name="before"/> leaves on <paramref name="map"/>: per cell, the lowest the tool's end
    /// reaches there from any position it takes (it follows the model from above). Never below the model; where its end does not
    /// fit, higher – that is the rest. The scallops between its rows are not in it (the caller allows for them).
    /// </summary>
    public static float[] RestLeft(Heightmap map, RestTool before, double depth)
    {
        int nx = map.Nx, ny = map.Ny;
        double r = before.Diameter / 2;
        double outer = before.Kind == ToolKind.TaperedBallNose ? ToolShape.RadiusAt(before.Kind, r, before.AngleDeg, depth + 1) : r;
        int reach = (int)Math.Ceiling(outer / map.Cell);
        var kernel = new List<(int Di, int Dj, float Drop)>();
        for (int dj = -reach; dj <= reach; dj++)
            for (int di = -reach; di <= reach; di++)
            {
                double d = Math.Sqrt(di * di + dj * dj) * map.Cell;
                if (d > outer + 1e-9) continue;
                double drop = ToolShape.Height(before.Kind, r, before.AngleDeg, d);
                if (double.IsFinite(drop)) kernel.Add((di, dj, (float)drop));
            }
        float H(int i, int j) => i < 0 || j < 0 || i >= nx || j >= ny ? 0 : map.Z[j * nx + i];
        // The tool's tip over each cell: as low as the model lets it.
        var tip = new float[nx * ny];
        System.Threading.Tasks.Parallel.For(0, ny, j =>
        {
            for (int i = 0; i < nx; i++)
            {
                float best = float.MinValue;
                foreach (var (di, dj, drop) in kernel) { float h = H(i + di, j + dj) - drop; if (h > best) best = h; }
                tip[j * nx + i] = Math.Min(best, 0);
            }
        });
        // What its end sweeps: the lowest of the end's surface over every tip position that covers the cell.
        var left = new float[nx * ny];
        System.Threading.Tasks.Parallel.For(0, ny, j =>
        {
            for (int i = 0; i < nx; i++)
            {
                float best = float.MaxValue;
                foreach (var (di, dj, drop) in kernel)
                {
                    int a = i + di, b = j + dj;
                    if (a < 0 || b < 0 || a >= nx || b >= ny) continue;
                    float h = tip[b * nx + a] + drop;
                    if (h < best) best = h;
                }
                left[j * nx + i] = Math.Max(best == float.MaxValue ? 0 : best, map.Z[j * nx + i]);
            }
        });
        return left;
    }

    /// <summary>The cells within <paramref name="cells"/> of a set cell along both axes (a square around each).</summary>
    private static bool[] Grow(bool[] set, int nx, int ny, int cells)
    {
        // Separable square dilation: along rows, then along columns.
        var rowsDone = new bool[set.Length];
        for (int j = 0; j < ny; j++)
        {
            int lastSet = int.MinValue / 2;
            for (int i = 0; i < nx; i++) { if (set[j * nx + i]) lastSet = i; if (i - lastSet <= cells) rowsDone[j * nx + i] = true; }
            lastSet = int.MaxValue / 2;
            for (int i = nx - 1; i >= 0; i--) { if (set[j * nx + i]) lastSet = i; if (lastSet - i <= cells) rowsDone[j * nx + i] = true; }
        }
        var result = new bool[set.Length];
        for (int i = 0; i < nx; i++)
        {
            int lastSet = int.MinValue / 2;
            for (int j = 0; j < ny; j++) { if (rowsDone[j * nx + i]) lastSet = j; if (j - lastSet <= cells) result[j * nx + i] = true; }
            lastSet = int.MaxValue / 2;
            for (int j = ny - 1; j >= 0; j--) { if (rowsDone[j * nx + i]) lastSet = j; if (lastSet - j <= cells) result[j * nx + i] = true; }
        }
        return result;
    }

    /// <summary>Removes points on a straight 3D line (within 0.01 mm), keeping every corner of the surface.</summary>
    private static List<(double X, double Y, double Z)> Simplify(List<(double X, double Y, double Z)> p)
    {
        if (p.Count < 3) return p;
        var res = new List<(double, double, double)> { p[0] };
        for (int i = 1; i < p.Count - 1; i++)
        {
            var a = res[^1]; var b = p[i]; var c = p[i + 1];
            double dx = c.X - a.Item1, dy = c.Y - a.Item2, dz = c.Z - a.Item3, len2 = dx * dx + dy * dy + dz * dz;
            if (len2 < 1e-12) continue;
            double t = ((b.X - a.Item1) * dx + (b.Y - a.Item2) * dy + (b.Z - a.Item3) * dz) / len2;
            double ex = a.Item1 + t * dx - b.X, ey = a.Item2 + t * dy - b.Y, ez = a.Item3 + t * dz - b.Z;
            if (ex * ex + ey * ey + ez * ez > 1e-4 || t < 0 || t > 1) res.Add(b);
        }
        res.Add(p[^1]);
        return res;
    }
}
