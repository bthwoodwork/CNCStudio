using System.Diagnostics;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using CNCStudio.Core;
using CNCStudio.Core.GCode;
using CNCStudio.Core.Grbl;
using WpfPath = System.Windows.Shapes.Path;

namespace CNCStudio.Desktop;

/// <summary>
/// The loaded program drawn in the machine view: what is still to run in bright blue, what has run in
/// orange, so it is clear where the machine is in the program. The split point follows the tool's real
/// position (status reports), not the lines sent – GRBL accepts lines well before it runs them.
/// </summary>
public partial class MainWindow
{
    private static readonly Brush JobTodoBrush = FrozenBrush(0x4F, 0xB3, 0xFF), JobDoneBrush = FrozenBrush(0xFF, 0x9F, 0x3A),
        JobRapidBrush = FrozenBrush(0x8C, 0xA3, 0xBA);

    private static Brush FrozenBrush(byte r, byte g, byte b) { var s = new SolidColorBrush(Color.FromRgb(r, g, b)); s.Freeze(); return s; }

    private IReadOnlyList<string>? _jobPathSource;
    private IReadOnlyList<ProgramMove> _jobPath = Array.Empty<ProgramMove>();
    /// <summary>Segments before this index have run; the one at it has run up to <see cref="_jobPathFraction"/>.</summary>
    private int _jobPathIndex;
    private double _jobPathFraction;
    private WpfPath? _jobDonePath, _jobTodoPath, _jobRapidPath;

    /// <summary>The program shown: the loaded one (null when none is loaded).</summary>
    private IReadOnlyList<ProgramMove> JobPath
    {
        get
        {
            if (!ReferenceEquals(_jobPathSource, _jobLines))
            {
                _jobPathSource = _jobLines;
                _jobPath = _jobLines is null ? Array.Empty<ProgramMove>() : GCodePath.Parse(_jobLines);
                _jobPathIndex = 0; _jobPathFraction = 0;
            }
            return _jobPath;
        }
    }

    private bool HasJobPath => JobPath.Count > 0;

    /// <summary>Adds the program's path to the machine view (called from RenderMachine).</summary>
    private void AddJobPath()
    {
        _jobDonePath = new WpfPath { Stroke = JobDoneBrush, StrokeThickness = 1.6 / _zoom, IsHitTestVisible = false,
            StrokeLineJoin = PenLineJoin.Round, ToolTip = "Körd del av programmet" };
        _jobTodoPath = new WpfPath { Stroke = JobTodoBrush, StrokeThickness = 1.2 / _zoom, IsHitTestVisible = false,
            StrokeLineJoin = PenLineJoin.Round, ToolTip = "Återstår" };
        _jobRapidPath = new WpfPath { Stroke = JobRapidBrush, StrokeThickness = 0.8 / _zoom, IsHitTestVisible = false,
            StrokeDashArray = new DoubleCollection { 3, 3 }, Opacity = 0.7 };
        MachineCanvas.Children.Add(_jobRapidPath);
        MachineCanvas.Children.Add(_jobTodoPath);
        MachineCanvas.Children.Add(_jobDonePath);
        UpdateJobPathGeometry();
        AddSimMarker();
    }

    /// <summary>Work coordinates → machine view (stock-local design coordinates moved onto the table).</summary>
    private Point WorkToMachineView(double x, double y)
    {
        var (dx, dy) = _document.FromWork(x, y);
        return new Point(dx + _document.Stock.X, dy + _document.Stock.Y);
    }

    // The path drawn with fewer corners (PathDisplay): a 3D finishing program has hundreds of thousands of moves, and
    // drawing each one made the window slow to answer buttons while the program was loaded. Made once per program.
    // From above 0.05 mm is far below a pixel; in 3D the rows follow the relief, and 0.2 mm keeps its shape with a quarter of the lines.
    private const double DisplayTolerance = 0.05, DisplayTolerance3D = 0.2;
    private IReadOnlyList<ProgramMove>? _displayFor;
    private List<DisplayPolyline>? _display2D, _display3D;

    private List<DisplayPolyline> Display(bool withZ)
    {
        var path = JobPath;
        if (!ReferenceEquals(_displayFor, path)) { _displayFor = path; _display2D = null; _display3D = null; }
        return withZ ? _display3D ??= PathDisplay.Simplify(path, DisplayTolerance3D, true)
                     : _display2D ??= PathDisplay.Simplify(path, DisplayTolerance, false);
    }

    /// <summary>Where the tool is on the path (work coordinates): on move <see cref="_jobPathIndex"/>, part <see cref="_jobPathFraction"/>.</summary>
    private (double X, double Y, double Z)? JobPathPoint()
    {
        var path = JobPath;
        if (_jobPathIndex >= path.Count) return null;
        var m = path[_jobPathIndex]; double f = _jobPathFraction;
        return (m.X0 + (m.X1 - m.X0) * f, m.Y0 + (m.Y1 - m.Y0) * f, m.Z0 + (m.Z1 - m.Z0) * f);
    }

    private void UpdateJobPathGeometry()
    {
        if (_jobDonePath is null || _jobTodoPath is null || _jobRapidPath is null) return;
        var done = new StreamGeometry(); var todo = new StreamGeometry(); var rapid = new StreamGeometry();
        var at = JobPathPoint();
        Point? split = at is { } p ? WorkToMachineView(p.X, p.Y) : null;
        using (var d = done.Open())
        using (var t = todo.Open())
        using (var r = rapid.Open())
        {
            foreach (var line in Display(withZ: false))
            {
                var pts = line.Points;
                if (line.Rapid) { Figure(r, pts, 0, pts.Count, null, null); continue; }
                // Corners with at most _jobPathIndex moves before them have run; the tool is between the last of those and the next.
                int k = SplitAt(pts, _jobPathIndex);
                if (k >= pts.Count || split is null) Figure(d, pts, 0, pts.Count, null, null);
                else if (k == 0) Figure(t, pts, 0, pts.Count, null, null);
                else { Figure(d, pts, 0, k, null, split); Figure(t, pts, k, pts.Count, split, null); }
            }
        }
        done.Freeze(); todo.Freeze(); rapid.Freeze();
        _jobDonePath.Data = done; _jobTodoPath.Data = todo; _jobRapidPath.Data = rapid;
        Update3DJob();
    }

    /// <summary>The first corner with more than <paramref name="movesDone"/> moves before it (binary search: the counts rise).</summary>
    private static int SplitAt(List<DisplayVertex> pts, int movesDone)
    {
        int lo = 0, hi = pts.Count;
        while (lo < hi) { int mid = (lo + hi) / 2; if (pts[mid].Moves <= movesDone) lo = mid + 1; else hi = mid; }
        return lo;
    }

    private void Figure(StreamGeometryContext g, List<DisplayVertex> pts, int from, int to, Point? first, Point? last)
    {
        var list = new List<Point>(to - from + 2);
        if (first is { } f) list.Add(f);
        for (int i = from; i < to; i++) list.Add(WorkToMachineView(pts[i].X, pts[i].Y));
        if (last is { } l) list.Add(l);
        if (list.Count < 2) return;
        g.BeginFigure(list[0], false, false);
        list.RemoveAt(0);
        g.PolyLineTo(list, true, false);
    }

    /// <summary>The tool tip in work coordinates from the last status report during a run.</summary>
    private double[]? _jobToolWork;

    /// <summary>The same progress in the 3D view (when it is open).</summary>
    private void Update3DJob()
    {
        if (!_show3D || View3DPanel is null) return;
        if (!HasJobPath) { View3DPanel.ClearJob(); View3DPanel.ShowLiveStock(null, false); _liveStock = null; return; }
        View3DPanel.ShowJob(Display(withZ: true), _jobPathIndex, JobPathPoint(), WorkTo3D, _jobToolWork);
        UpdateLiveStock();
    }

    /// <summary>Only the tool moved: its mark and the material in the 3D view, not the whole program's path.</summary>
    private void Update3DJobTool()
    {
        if (!_show3D || View3DPanel is null || !HasJobPath) return;
        View3DPanel.ShowJobTool(WorkTo3D, _jobToolWork);
        UpdateLiveStock();
    }

    private Point WorkTo3D(double x, double y)
    {
        var (dx, dy) = _document.FromWork(x, y);
        return new Point(dx, _document.MaterialHeight - dy);
    }

    // ---- Redrawing the run/remaining split during a run ----

    // A finishing program can have hundreds of thousands of moves, and drawing them all takes the window a good part of
    // a second. During a run the split is therefore redrawn only so often that drawing takes at most a tenth of the time.
    private readonly Stopwatch _pathRedrawClock = Stopwatch.StartNew();
    private TimeSpan _pathRedrawAt;
    private DispatcherTimer? _pathRedrawTimer;
    private static readonly TimeSpan MinPathRedrawInterval = TimeSpan.FromMilliseconds(500);

    private void RequestJobPathRedraw()
    {
        var now = _pathRedrawClock.Elapsed;
        if (now >= _pathRedrawAt) { RedrawJobPathNow(); return; }
        Update3DJobTool();
        if (_pathRedrawTimer is null)
        {
            _pathRedrawTimer = new DispatcherTimer(DispatcherPriority.Background);
            _pathRedrawTimer.Tick += (_, _) => { _pathRedrawTimer!.Stop(); RedrawJobPathNow(); };
        }
        if (!_pathRedrawTimer.IsEnabled) { _pathRedrawTimer.Interval = _pathRedrawAt - now; _pathRedrawTimer.Start(); }
    }

    private void RedrawJobPathNow()
    {
        _pathRedrawTimer?.Stop();
        var start = _pathRedrawClock.Elapsed;
        UpdateJobPathGeometry();
        var cost = _pathRedrawClock.Elapsed - start;
        _pathRedrawAt = _pathRedrawClock.Elapsed + TimeSpan.FromTicks(Math.Max(MinPathRedrawInterval.Ticks, cost.Ticks * 10));
    }

    // ---- The material during a run ----

    private LiveStockSimulator? _liveStock;
    private IReadOnlyList<ProgramMove>? _liveStockFor;
    private string? _liveStockNote;
    /// <summary>All programs of the loaded job (several with several tools): the earlier ones' cuts are already in the material.</summary>
    private IReadOnlyList<GCodeJob>? _loadedJobs;

    /// <summary>
    /// Once the program has started (or partly run) the 3D material shows what has been cut so far, following the
    /// machine's position; before that, and when no program is loaded, it shows the planned result.
    /// </summary>
    private void UpdateLiveStock()
    {
        var path = JobPath;
        // A simulation shows the material from the start (uncut), as a run does once it has started.
        bool live = path.Count > 0 && _document.HasMaterial && (_runner is not null || _sim is not null || _jobPathIndex > 0);
        if (!live) { View3DPanel.ShowLiveStock(null, false); return; }
        if (_liveStock is null || !ReferenceEquals(_liveStockFor, path))
        {
            try { _liveStock = new LiveStockSimulator(StartStock(), _document.WorkZero, LiveTool(out _liveStockNote)); }
            catch (Exception ex) { App.LogError(ex); View3DPanel.ShowLiveStock(null, false); return; }
            _liveStockFor = path;
        }
        bool changed = _liveStock.Advance(path, _jobPathIndex, _jobPathFraction);
        View3DPanel.ShowLiveStock(_liveStock.Map, changed, _liveStockNote);
    }

    /// <summary>The material before the loaded program: uncut, or with the earlier programs of the same job cut.</summary>
    private StockHeightMap StartStock()
    {
        var map = StockSimulator.NewMap(_document);
        if (_loadedJob is GCodeJob job && _loadedJobs is { } jobs)
            foreach (var earlier in jobs.Where(j => j.Number < job.Number))
                StockSimulator.Apply(map, _document, earlier.Operations, earlier.Motion.Moves);
        return map;
    }

    /// <summary>The loaded program's tool; for a G-code file (tool unknown) the selected tool or a 3.175 mm end mill.</summary>
    private ToolSpec LiveTool(out string? note)
    {
        note = null;
        if (_loadedJob?.Operations.FirstOrDefault(o => o.Analyzed)?.Operation is CamOperation op) return ToolSpec.Of(op);
        if (_jobLines is { } lines && GCodeHints.Tool(lines) is ToolSpec fromFile) return fromFile;   // (TOOL/MILL,…) in the file
        var t = SelectedTool is { } s && s.Diameter > 0 ? new ToolSpec(s.Kind, s.Diameter, s.AngleDeg) : new ToolSpec(ToolKind.FlatEndMill, 3.175, 0);
        note = $"fräsen antas vara Ø {t.Diameter.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture)} mm (filen säger inte vilken)";
        return t;
    }

    /// <summary>
    /// Moves the run/remaining split to where the tool is: the first segment from the current one onwards
    /// (not past the lines GRBL has accepted) that passes through the tool position.
    /// </summary>
    private void UpdateJobPathPosition(double[] wpos)
    {
        var path = JobPath;
        if (path.Count == 0 || _runner is not JobRunner runner || wpos.Length < 3) return;
        _jobToolWork = (double[])wpos.Clone();
        int acked = runner.AckedLines;
        int bestIndex = -1; double bestDist = double.MaxValue, bestT = 0;
        for (int i = _jobPathIndex; i < path.Count && path[i].LineIndex <= acked; i++)
        {
            var (dist, t) = Distance(path[i], wpos);
            if (dist < bestDist - 1e-6) { bestDist = dist; bestIndex = i; bestT = t; }
            if (dist < 0.05) break;                                 // on this segment: earliest match wins
        }
        if (bestIndex < 0 || bestDist > 2 || bestIndex == _jobPathIndex && Math.Abs(bestT - _jobPathFraction) < 0.01)
        { Update3DJobTool(); return; }                                 // only the tool moved (or not on the path)
        _jobPathIndex = bestIndex; _jobPathFraction = bestT;
        RequestJobPathRedraw();
    }

    /// <summary>When a program has finished: all of it has run.</summary>
    private void MarkJobPathDone()
    {
        _jobPathIndex = JobPath.Count; _jobPathFraction = 0;
        RedrawJobPathNow();
    }

    private static (double Dist, double T) Distance(ProgramMove s, double[] p)
    {
        double vx = s.X1 - s.X0, vy = s.Y1 - s.Y0, vz = s.Z1 - s.Z0;
        double len2 = vx * vx + vy * vy + vz * vz;
        double t = len2 < 1e-12 ? 0 : Math.Clamp(((p[0] - s.X0) * vx + (p[1] - s.Y0) * vy + (p[2] - s.Z0) * vz) / len2, 0, 1);
        double dx = s.X0 + vx * t - p[0], dy = s.Y0 + vy * t - p[1], dz = s.Z0 + vz * t - p[2];
        return (Math.Sqrt(dx * dx + dy * dy + dz * dz), t);
    }
}
