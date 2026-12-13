using System.Globalization;
using System.Numerics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Media3D;
using System.Windows.Threading;
using CNCStudio.Core;
using HelixToolkit;
using HelixToolkit.Maths;
using HelixToolkit.Wpf.SharpDX;
using Color = System.Windows.Media.Color;
using DefaultEffectsManager = HelixToolkit.SharpDX.DefaultEffectsManager;
using HxMesh = HelixToolkit.SharpDX.MeshGeometry3D;
using HxLines = HelixToolkit.SharpDX.LineGeometry3D;
using HxText = HelixToolkit.SharpDX.BillboardText3D;
using HxTextInfo = HelixToolkit.SharpDX.TextInfo;
using HxCamera = HelixToolkit.Wpf.SharpDX.PerspectiveCamera;
using HxProjectionCamera = HelixToolkit.Wpf.SharpDX.ProjectionCamera;
using HxGroup = HelixToolkit.Wpf.SharpDX.GroupModel3D;
using HxElement = HelixToolkit.Wpf.SharpDX.Element3D;

namespace CNCStudio.Desktop;

/// <summary>
/// 3D view in work coordinates (X right, Y towards the back, Z up; origin at the material's
/// front-left top corner): simulated material and toolpaths.
/// The material simulation runs in the background and only when the CAM report changes.
/// <para>Drawn with DirectX 11 (HelixToolkit SharpDX) on the graphics card. WPF's own 3D engine (HelixToolkit.Wpf) gave
/// ~27 frames/s for a small job and 3–4 for a large relief in a wide window: its screen-space lines are rebuilt by the
/// processor on every frame, and large surfaces were slow to compose.</para>
/// </summary>
public partial class View3DPanel : UserControl
{
    /// <summary>Vertices in the displayed surface; the simulation grid is thinned to this.</summary>
    private const int MaxDisplayVertices = 250_000;

    // The layers: each is always in the scene and shown or hidden with Visibility.
    private readonly HxGroup _stock = new();
    private readonly LineGeometryModel3D _cuts = Lines(Color.FromRgb(46, 155, 255), 1.4);
    private readonly LineGeometryModel3D _plunges = Lines(Color.FromRgb(255, 176, 0), 1.4);
    private readonly LineGeometryModel3D _rapids = Lines(Color.FromRgb(255, 77, 77), 1.0);
    /// <summary>Feed moves above the material (short lifts between runs, the start of a plunge): moving, not cutting.</summary>
    private readonly LineGeometryModel3D _airFeed = Lines(Color.FromRgb(190, 160, 255), 1.0);
    private readonly HxGroup _fixtures = new();
    private readonly HxGroup _zero = new();
    private readonly HxGroup _table = new();
    private readonly HxGroup _tableRuler = new();
    private readonly HxGroup _stockRuler = new();
    private readonly HxGroup _tool = new();
    private bool _toolShown;

    /// <summary>The tool in the view's frame; <paramref name="Z"/> = the tip's work Z (null = unknown).</summary>
    public readonly record struct ToolPosition(double X, double Y, double? Z);
    // The running program: what has run (orange), what is left (blue) and where the tool is.
    private readonly LineGeometryModel3D _jobDone = Lines(Color.FromRgb(255, 159, 58), 2.0);
    private readonly LineGeometryModel3D _jobTodo = Lines(Color.FromRgb(79, 179, 255), 1.4);
    private readonly LineGeometryModel3D _jobTool = Lines(Color.FromRgb(255, 77, 77), 4);
    private bool _jobActive;
    private CancellationTokenSource? _simulation;
    private bool _fitted;

    // ---- Dragging the material on the table (left mouse button; right rotates, middle pans) ----

    /// <summary>The material was dragged to a new place on the table: the new <see cref="CncDocument.Stock"/> X/Y.</summary>
    public event Action<double, double>? StockMoved;
    /// <summary>A left click: true on the material (select it), false elsewhere (deselect it).</summary>
    public event Action<bool>? StockClicked;
    /// <summary>Whether the material may be selected and dragged here (Design only, not in the Maskin workspace).</summary>
    public bool CanMoveStock { get; set; } = true;
    private bool _stockSelected, _stockLocked;
    private StockAnchor _anchor;
    private readonly HxGroup _selectionMark = new();

    /// <summary>The material selected (in 2D or here): a frame round its top and the point X/Y is given for.</summary>
    public void SetStockSelection(bool selected, StockAnchor anchor, bool locked)
    {
        _stockSelected = selected; _anchor = anchor; _stockLocked = locked;
        BuildSelectionMark();
    }

    private void BuildSelectionMark()
    {
        _selectionMark.Children.Clear();
        if (_stockSelected && _stockW > 0)
        {
            double w = _stockW, l = _stockL, z = 0.4;
            var c = Color.FromRgb(0x3D, 0xD6, 0xF5);
            _selectionMark.Children.Add(LineModel(c, 2.5, new[]
            {
                (new Point3D(0, 0, z), new Point3D(w, 0, z)), (new Point3D(w, 0, z), new Point3D(w, l, z)),
                (new Point3D(w, l, z), new Point3D(0, l, z)), (new Point3D(0, l, z), new Point3D(0, 0, z)),
            }));
            var (ax, ay) = _anchor.OnMaterial(w, l);
            var mb = new HelixToolkit.Geometry.MeshBuilder();
            mb.AddSphere(V(ax, l - ay, z + 1), (float)Math.Max(2, Math.Min(w, l) / 40), 24, 12);
            _selectionMark.Children.Add(MeshModel(mb, c));
        }
        SetVisible(_selectionMark, _stockSelected && _stockW > 0);
    }
    private CncDocument? _doc;
    private Point3D? _dragFrom;
    private Vector3D _dragDelta;

    /// <summary>Where the pointer meets the material's top plane (z = 0), in the view's frame.</summary>
    private Point3D? TopPlanePoint(Point screen) =>
        Scene.UnProjectOnPlane(screen, new Point3D(0, 0, 0), new Vector3D(0, 0, 1)) is Point3D p ? p : null;

    private bool OverMaterial(Point screen) => _doc is { HasMaterial: true } d && _stockW > 0 &&
        TopPlanePoint(screen) is Point3D p && p.X >= 0 && p.X <= d.MaterialWidth && p.Y >= 0 && p.Y <= d.MaterialHeight;

    // The scene is drawn in the material's frame, so moving the material really moves the table the other way.
    // During the drag the table (and what sits on it) is shifted by −delta and the camera by −delta too: on screen the
    // table stays still and the material follows the pointer – and that is exactly the picture the rebuilt scene
    // gives when the button is released, so nothing jumps.
    private Point3D _dragCamera;

    private HxElement[] TableFixed => new HxElement[] { _table, _tableRuler, _fixtures, _tool };

    private void Scene_LeftDown(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if (!CanMoveStock) return;
        var pos = e.GetPosition(Scene);
        bool over = OverMaterial(pos);
        if (!over || !_stockSelected)
        {
            // First click selects the material (or deselects it outside); dragging needs it selected.
            StockClicked?.Invoke(over);
            if (over) e.Handled = true;
            return;
        }
        if (_stockLocked) { InfoText.Text = "Materialet är låst – lås upp det under Material på bordet för att flytta det."; e.Handled = true; return; }
        if (Scene.Camera is not HxProjectionCamera camera || TopPlanePoint(pos) is not Point3D start) return;
        _dragFrom = start; _dragDelta = new Vector3D(); _dragCamera = camera.Position;
        Scene.CaptureMouse(); e.Handled = true;
    }

    private void Scene_Move(object sender, System.Windows.Input.MouseEventArgs e)
    {
        var pos = e.GetPosition(Scene);
        if (_dragFrom is not Point3D from || _doc is not { } d)
        {
            Scene.Cursor = CanMoveStock && OverMaterial(pos) ? (_stockSelected ? (_stockLocked ? System.Windows.Input.Cursors.No : System.Windows.Input.Cursors.SizeAll) : System.Windows.Input.Cursors.Hand) : null;
            return;
        }
        e.Handled = true;
        if (Scene.Camera is not HxProjectionCamera camera || TopPlanePoint(pos) is not Point3D seen) return;
        // The camera has been moved by −delta: the same screen point seen from where it started is +delta further.
        var now = seen + _dragDelta;
        // Keep the material on the work area: Stock.X grows with view X, Stock.Y (towards the front) with −view Y.
        double maxX = Math.Max(0, d.Machine.WorkWidthMm - d.MaterialWidth), maxY = Math.Max(0, d.Machine.WorkLengthMm - d.MaterialHeight);
        double dx = Math.Clamp(now.X - from.X, -d.Stock.X, Math.Max(-d.Stock.X, maxX - d.Stock.X));
        double dy = Math.Clamp(now.Y - from.Y, Math.Min(d.Stock.Y, -(maxY - d.Stock.Y)), d.Stock.Y);
        _dragDelta = new Vector3D(dx, dy, 0);
        var shift = new TranslateTransform3D(-_dragDelta);
        foreach (var v in TableFixed) v.Transform = shift;
        camera.Position = _dragCamera - _dragDelta;
        InfoText.Text = $"Material på bordet: X {F(d.Stock.X + dx)} · Y {F(d.Stock.Y - dy)} mm";
    }

    private void Scene_LeftUp(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if (_dragFrom is null) return;
        _dragFrom = null;
        Scene.ReleaseMouseCapture(); e.Handled = true;
        foreach (var v in TableFixed) v.Transform = Transform3D.Identity;
        if (_doc is not { } d || _dragDelta.Length < 0.001)
        {
            if (Scene.Camera is HxProjectionCamera camera) camera.Position = _dragCamera;
            return;
        }
        StockMoved?.Invoke(d.Stock.X + _dragDelta.X, d.Stock.Y - _dragDelta.Y);   // rebuilds the table at −delta
    }

    public View3DPanel()
    {
        InitializeComponent();
        Scene.EffectsManager = SharedEffects;
        Scene.Camera = new HxCamera { Position = new Point3D(0, -300, 300), LookDirection = new Vector3D(0, 300, -300), UpDirection = new Vector3D(0, 0, 1), FieldOfView = 45, NearPlaneDistance = 1, FarPlaneDistance = 100_000 };
        // Every layer is in the scene from the start; Layer_Changed shows and hides them.
        foreach (var e in new HxElement[] { _table, _tableRuler, _stockRuler, _fixtures, _zero, _cuts, _plunges, _rapids, _airFeed, _jobDone, _jobTodo, _jobTool, _tool, _selectionMark, _stock })
            Scene.Items.Add(e);
        Scene.PreviewMouseLeftButtonDown += Scene_LeftDown;
        Scene.PreviewMouseMove += Scene_Move;
        Scene.PreviewMouseLeftButtonUp += Scene_LeftUp;
        Scene.SizeChanged += Scene_SizeChanged;
        // A head light: the main light shines along the view, as before.
        Scene.CameraChanged += (_, _) => { if (Scene.Camera is HxProjectionCamera c) HeadLight.Direction = c.LookDirection; };
        Layer_Changed(this, new RoutedEventArgs());
    }

    /// <summary>One set of shaders and states for the whole program (the view can be created more than once).</summary>
    private static readonly DefaultEffectsManager SharedEffects = new();

    /// <summary>
    /// Rebuilds the scene only when what it shows changed. The CAM report object is recreated on every
    /// redraw, so compare a fingerprint of its content instead of the reference.
    /// </summary>
    public void Show(CncDocument doc, CamReport report)
    {
        _doc = doc;
        var key = SceneKey(doc, report);
        if (key == _shownKey && _fitted) return;
        _shownKey = key;
        double w = doc.MaterialWidth, l = doc.MaterialHeight, t = doc.MaterialThickness;
        _stockW = w; _stockL = l; _stockT = t;
        BuildPaths(doc, report);
        BuildFixtures(doc);
        BuildZero(doc);
        BuildTable(doc);
        BuildStockRuler(doc);
        BuildSelectionMark();
        Layer_Changed(this, new RoutedEventArgs());
        if (!_fitted) { SetCamera(w, l, t); _fitted = true; }
        _ = SimulateAsync(doc, report, w, l, t);
    }

    public void ResetView() { _fitted = false; _shownKey = null; }

    /// <summary>
    /// Shows the loaded program with its progress: moves before <paramref name="index"/> (and the part of that
    /// one up to <paramref name="fraction"/>) have run. <paramref name="toView"/> maps work X/Y to the view.
    /// Rapids are left to the rapids layer. <paramref name="tool"/> is the tool tip in work coordinates.
    /// </summary>
    /// <summary>
    /// The loaded program's cutting path, simplified for drawing (<paramref name="lines"/>): the part with at most
    /// <paramref name="movesDone"/> moves before it as run, split at <paramref name="at"/> (where the tool is on the path).
    /// </summary>
    public void ShowJob(IReadOnlyList<CNCStudio.Core.GCode.DisplayPolyline> lines, int movesDone, (double X, double Y, double Z)? at,
        Func<double, double, Point> toView, double[]? tool)
    {
        var done = new List<(Point3D, Point3D)>(); var todo = new List<(Point3D, Point3D)>();
        Point3D P(double x, double y, double z) { var p = toView(x, y); return new Point3D(p.X, p.Y, z); }
        Point3D? split = at is { } s ? P(s.X, s.Y, s.Z) : null;
        foreach (var line in lines)
        {
            if (line.Rapid) continue;
            var pts = line.Points;
            for (int i = 1; i < pts.Count; i++)
            {
                var a = P(pts[i - 1].X, pts[i - 1].Y, pts[i - 1].Z); var b = P(pts[i].X, pts[i].Y, pts[i].Z);
                if (pts[i].Moves <= movesDone || split is null) done.Add((a, b));
                else if (pts[i - 1].Moves > movesDone) todo.Add((a, b));
                else { done.Add((a, split.Value)); todo.Add((split.Value, b)); }
            }
        }
        _jobDone.Geometry = LineGeometry(done); _jobTodo.Geometry = LineGeometry(todo);
        _jobTool.Geometry = LineGeometry(tool is { Length: >= 3 } t
            ? new[] { (P(t[0], t[1], t[2]), P(t[0], t[1], t[2] + 25)) }
            : Array.Empty<(Point3D, Point3D)>());
        if (!_jobActive) { _jobActive = true; Layer_Changed(this, new RoutedEventArgs()); }
    }

    /// <summary>Moves only the tool's mark (cheap, every status report); the path is redrawn by <see cref="ShowJob"/>.</summary>
    public void ShowJobTool(Func<double, double, Point> toView, double[]? tool)
    {
        if (!_jobActive) return;
        Point3D P(double x, double y, double z) { var p = toView(x, y); return new Point3D(p.X, p.Y, z); }
        _jobTool.Geometry = LineGeometry(tool is { Length: >= 3 } t
            ? new[] { (P(t[0], t[1], t[2]), P(t[0], t[1], t[2] + 25)) }
            : Array.Empty<(Point3D, Point3D)>());
    }

    /// <summary>No program loaded: back to the planned cuts.</summary>
    public void ClearJob()
    {
        if (!_jobActive) return;
        _jobActive = false;
        _jobDone.Geometry = null; _jobTodo.Geometry = null; _jobTool.Geometry = null;
        Layer_Changed(this, new RoutedEventArgs());
    }

    /// <summary>A project without material: no stock, paths, fixtures or work zero – only the machine table.</summary>
    public void ShowEmpty(CncDocument doc)
    {
        _doc = doc;
        var key = $"empty:{doc.Machine.WorkWidthMm}:{doc.Machine.WorkLengthMm}:{doc.Machine.HomeCorner}";
        if (_shownKey == key) return;
        _simulation?.Cancel();
        _stock.Children.Clear(); _fixtures.Children.Clear(); _zero.Children.Clear();
        _cuts.Geometry = null; _plunges.Geometry = null; _rapids.Geometry = null; _airFeed.Geometry = null;
        _stockW = _stockL = _stockT = 0; _stockRuler.Children.Clear(); BuildSelectionMark();
        BuildTable(doc);
        Layer_Changed(this, new RoutedEventArgs());
        var a = MachineTable3D.For(doc);
        SetCamera(a.Width, a.Length, 0, a.Left, a.Front, fitAll: true);
        _fitted = false;     // the first project with material gets its own view
        _shownKey = key;
    }

    private string? _shownKey;

    private static string SceneKey(CncDocument doc, CamReport report)
    {
        var h = new HashCode();
        h.Add(doc.MaterialWidth); h.Add(doc.MaterialHeight); h.Add(doc.MaterialThickness); h.Add(doc.WorkZero);
        h.Add(doc.Stock.X); h.Add(doc.Stock.Y);
        h.Add(doc.Machine.WorkWidthMm); h.Add(doc.Machine.WorkLengthMm); h.Add(doc.Machine.HomeCorner);
        foreach (var f in doc.Fixtures) { h.Add(f.X); h.Add(f.Y); h.Add(f.Width); h.Add(f.Length); h.Add(f.HeightAboveStockMm); }
        foreach (var o in report.Operations) { h.Add(o.Operation.ToolDiameter); h.Add(o.Operation.ToolKind); h.Add(o.Operation.ToolAngleDeg); }
        foreach (var m in report.Motion.Moves)
        {
            h.Add(m.Kind); h.Add(m.X0); h.Add(m.Y0); h.Add(m.Z0); h.Add(m.X1); h.Add(m.Y1); h.Add(m.Z1);
            h.Add(m.OperationIndex); h.Add(m.PathIndex); h.Add(m.S0); h.Add(m.S1);
        }
        return $"{report.Motion.Moves.Count}:{h.ToHashCode()}";
    }

    private async Task SimulateAsync(CncDocument doc, CamReport report, double w, double l, double t)
    {
        _simulation?.Cancel();
        var cts = new CancellationTokenSource();
        _simulation = cts;
        InfoText.Text = "Simulerar material …";
        var started = DateTime.Now;
        StockHeightMap map;
        try { map = await Task.Run(() => StockSimulator.Simulate(doc, report), cts.Token); }
        catch (Exception ex) { InfoText.Text = "Simuleringen misslyckades: " + ex.Message; return; }
        if (cts.IsCancellationRequested) return;
        _lastMap = map;
        if (_liveMap is not null) return;           // a program is running: the material follows it instead
        ShowStockModel(map, MaxDisplayVertices);
        var ms = (DateTime.Now - started).TotalMilliseconds;
        InfoText.Text = $"Material {F(w)} × {F(l)} × {F(t)} mm · rutnät {F(map.Cell, 2)} mm · " +
                        $"djupast {F(-map.MinHeight, 2)} mm · bortfräst {F(map.RemovedVolume / 1000, 1)} cm³ · {ms:0} ms. " +
                        "Visuell uppskattning – inte en kontroll av G-coden.";
    }

    // ---- Material ----

    private StockHeightMap? _lastMap;

    /// <summary>Massivt = 1, Genomskinligt = see-through so the paths inside the material show.</summary>
    private double StockOpacity => StockMode?.SelectedIndex == 1 ? 0.35 : 1.0;

    private void StockMode_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_liveMap is not null) ShowStockModel(_liveMap, MaxLiveVertices);
        else if (_lastMap is not null) ShowStockModel(_lastMap, MaxDisplayVertices);
        Layer_Changed(sender, e);
    }

    private void ShowStockModel(StockHeightMap map, int maxVertices)
    {
        _stock.Children.Clear();
        foreach (var m in BuildStockModel(map, StockOpacity, maxVertices)) _stock.Children.Add(m);
    }

    // ---- Material during a run ----

    /// <summary>The material while a program runs (rebuilt often, so a coarser display grid than the plan's).</summary>
    private const int MaxLiveVertices = 80_000;
    /// <summary>At most this often the material is rebuilt during a run.</summary>
    private static readonly TimeSpan LiveRebuildInterval = TimeSpan.FromMilliseconds(400);
    private StockHeightMap? _liveMap;
    private string? _liveNote;
    private bool _liveDirty;
    private DispatcherTimer? _liveTimer;

    /// <summary>
    /// While a program runs: shows <paramref name="map"/> – the material cut so far – instead of the planned result,
    /// rebuilt at most every 0.4 s. <paramref name="changed"/> = the map has new cuts. Null: back to the planned result.
    /// </summary>
    public void ShowLiveStock(StockHeightMap? map, bool changed, string? note = null)
    {
        if (map is null)
        {
            if (_liveMap is null) return;
            _liveMap = null; _liveNote = null; _liveDirty = false; _liveTimer?.Stop();
            if (_lastMap is not null) ShowStockModel(_lastMap, MaxDisplayVertices);
            return;
        }
        bool first = !ReferenceEquals(map, _liveMap);
        _liveMap = map; _liveNote = note;
        if (first) { RebuildLive(); return; }
        if (!changed) return;
        _liveDirty = true;
        _liveTimer ??= CreateLiveTimer();
        if (!_liveTimer.IsEnabled) _liveTimer.Start();
    }

    private DispatcherTimer CreateLiveTimer()
    {
        var t = new DispatcherTimer { Interval = LiveRebuildInterval };
        t.Tick += (_, _) =>
        {
            if (!_liveDirty) { t.Stop(); return; }
            // A big material takes long to rebuild: then rebuild less often, so it takes at most a fifth of the window's time.
            var start = DateTime.UtcNow;
            RebuildLive();
            var cost = DateTime.UtcNow - start;
            t.Interval = TimeSpan.FromTicks(Math.Max(LiveRebuildInterval.Ticks, cost.Ticks * 5));
        };
        return t;
    }

    private void RebuildLive()
    {
        if (_liveMap is not StockHeightMap map) return;
        _liveDirty = false;
        ShowStockModel(map, MaxLiveVertices);
        InfoText.Text = $"Under körning: materialet fräses bort där programmet har gått · djupast {F(-map.MinHeight, 2)} mm · " +
                        $"bortfräst {F(map.RemovedVolume / 1000, 1)} cm³" + (_liveNote is null ? "" : " · " + _liveNote) +
                        ". Visuell uppskattning från programmets bana.";
    }

    // Depth colouring: light wood at the surface, darker deeper, grey spoilboard where cut through.
    private static readonly (double At, Color Color)[] DepthColors =
    {
        (0.0, Color.FromRgb(231, 202, 158)), (0.35, Color.FromRgb(196, 160, 112)), (0.985, Color.FromRgb(140, 104, 66)), (1.0, Color.FromRgb(62, 68, 76)),
    };

    private static Color4 DepthColor(double depth01, float alpha)
    {
        depth01 = Math.Clamp(depth01, 0, 1);
        for (int k = 1; k < DepthColors.Length; k++)
            if (depth01 <= DepthColors[k].At)
            {
                var (a0, c0) = DepthColors[k - 1]; var (a1, c1) = DepthColors[k];
                double f = a1 > a0 ? (depth01 - a0) / (a1 - a0) : 0;
                return new Color4((float)((c0.R + (c1.R - c0.R) * f) / 255), (float)((c0.G + (c1.G - c0.G) * f) / 255), (float)((c0.B + (c1.B - c0.B) * f) / 255), alpha);
            }
        var last = DepthColors[^1].Color;
        return new Color4(last.R / 255f, last.G / 255f, last.B / 255f, alpha);
    }

    private static List<MeshGeometryModel3D> BuildStockModel(StockHeightMap map, double opacity, int maxVertices)
    {
        // Thin the grid for display: narrow grooves and narrow ridges (thin letters) both stay visible.
        var h = map.Thinned(map.ThinningStep(maxVertices));
        int nx = h.GetLength(0), ny = h.GetLength(1);
        double cx = map.Width / nx, cy = map.Length / ny, t = map.Thickness;

        float alpha = (float)opacity;
        var pos = new Vector3Collection(nx * ny);
        var colors = new Color4Collection(nx * ny);
        for (int j = 0; j < ny; j++)
            for (int i = 0; i < nx; i++)
            {
                pos.Add(V((i + 0.5) * cx, (j + 0.5) * cy, h[i, j]));
                colors.Add(DepthColor(t > 0 ? -h[i, j] / t : 0, alpha));      // colour by depth
            }
        var idx = new IntCollection((nx - 1) * (ny - 1) * 6);
        for (int j = 0; j + 1 < ny; j++)
            for (int i = 0; i + 1 < nx; i++)
            {
                int a = j * nx + i, b = a + 1, c = a + nx, d = c + 1;
                idx.Add(a); idx.Add(b); idx.Add(d);
                idx.Add(a); idx.Add(d); idx.Add(c);
            }
        var top = new HxMesh { Positions = pos, TriangleIndices = idx, Colors = colors };
        top.Normals = Normals(pos, idx);

        bool transparent = opacity < 1;
        var list = new List<MeshGeometryModel3D>
        {
            new() { Geometry = top, Material = new PhongMaterial { DiffuseColor = new Color4(1, 1, 1, alpha), VertexColorBlendingFactor = 1, SpecularShininess = 1, SpecularColor = new Color4(0, 0, 0, 1) },
                    CullMode = SharpDX.Direct3D11.CullMode.None, IsTransparent = transparent },
            Solid(Sides(h, nx, ny, cx, cy, t), Color.FromRgb(201, 165, 116), alpha),
            // The underside, so the stock looks solid when the view is turned to look from below. Cells cut
            // through are left open, so a through-cut is still visible from underneath.
            Solid(Bottom(h, nx, ny, cx, cy, t), Color.FromRgb(176, 140, 96), alpha),
        };
        return list;
    }

    private static MeshGeometryModel3D Solid(HxMesh mesh, Color color, float alpha) => new()
    {
        Geometry = mesh, CullMode = SharpDX.Direct3D11.CullMode.None, IsTransparent = alpha < 1,
        Material = new PhongMaterial { DiffuseColor = new Color4(color.R / 255f, color.G / 255f, color.B / 255f, alpha), SpecularShininess = 1, SpecularColor = new Color4(0, 0, 0, 1) },
    };

    /// <summary>Smooth vertex normals (area-weighted), facing up for the top grid.</summary>
    private static Vector3Collection Normals(Vector3Collection pos, IntCollection idx)
    {
        var n = new Vector3[pos.Count];
        for (int k = 0; k + 2 < idx.Count; k += 3)
        {
            int a = idx[k], b = idx[k + 1], c = idx[k + 2];
            var f = Vector3.Cross(pos[b] - pos[a], pos[c] - pos[a]);
            n[a] += f; n[b] += f; n[c] += f;
        }
        var res = new Vector3Collection(pos.Count);
        foreach (var v in n) res.Add(v.LengthSquared() > 0 ? Vector3.Normalize(v) : Vector3.UnitZ);
        return res;
    }

    /// <summary>The bottom face at −t on the same grid as the top, without the cells that are cut through.</summary>
    private static HxMesh Bottom(double[,] h, int nx, int ny, double cx, double cy, double t)
    {
        var pos = new Vector3Collection(nx * ny); var idx = new IntCollection();
        for (int j = 0; j < ny; j++)
            for (int i = 0; i < nx; i++)
                pos.Add(V((i + 0.5) * cx, (j + 0.5) * cy, -t));
        bool Through(int i, int j) => h[i, j] <= -t + 1e-4;
        for (int j = 0; j + 1 < ny; j++)
            for (int i = 0; i + 1 < nx; i++)
            {
                if (Through(i, j) || Through(i + 1, j) || Through(i, j + 1) || Through(i + 1, j + 1)) continue;
                int a = j * nx + i, b = a + 1, c = a + nx, d = c + 1;
                // Wound the other way than the top, so the face points down.
                idx.Add(a); idx.Add(d); idx.Add(b);
                idx.Add(a); idx.Add(c); idx.Add(d);
            }
        var normals = new Vector3Collection(pos.Count);
        for (int k = 0; k < pos.Count; k++) normals.Add(-Vector3.UnitZ);
        return new HxMesh { Positions = pos, TriangleIndices = idx, Normals = normals };
    }

    /// <summary>The four outer walls from the bottom up to the (possibly cut) edge of the surface.</summary>
    private static HxMesh Sides(double[,] h, int nx, int ny, double cx, double cy, double t)
    {
        var pos = new Vector3Collection(); var idx = new IntCollection(); var normals = new Vector3Collection();
        void Wall(Func<int, Vector3> top, int count, Vector3 normal)
        {
            for (int k = 0; k + 1 < count; k++)
            {
                var p0 = top(k); var p1 = top(k + 1);
                int n = pos.Count;
                pos.Add(new Vector3(p0.X, p0.Y, (float)-t)); pos.Add(new Vector3(p1.X, p1.Y, (float)-t));
                pos.Add(p1); pos.Add(p0);
                for (int q = 0; q < 4; q++) normals.Add(normal);
                idx.Add(n); idx.Add(n + 1); idx.Add(n + 2);
                idx.Add(n); idx.Add(n + 2); idx.Add(n + 3);
            }
        }
        Wall(i => V((i + 0.5) * cx, 0.5 * cy, h[i, 0]), nx, -Vector3.UnitY);                  // front
        Wall(i => V((i + 0.5) * cx, (ny - 0.5) * cy, h[i, ny - 1]), nx, Vector3.UnitY);       // back
        Wall(j => V(0.5 * cx, (j + 0.5) * cy, h[0, j]), ny, -Vector3.UnitX);                  // left
        Wall(j => V((nx - 0.5) * cx, (j + 0.5) * cy, h[nx - 1, j]), ny, Vector3.UnitX);       // right
        return new HxMesh { Positions = pos, TriangleIndices = idx, Normals = normals };
    }

    // ---- Toolpaths ----

    private void BuildPaths(CncDocument doc, CamReport report)
    {
        double l = doc.MaterialHeight;
        Point3D P(double x, double y, double z) => new(x, l - y, z);
        var cuts = new List<(Point3D, Point3D)>(); var plunges = new List<(Point3D, Point3D)>(); var rapids = new List<(Point3D, Point3D)>(); var air = new List<(Point3D, Point3D)>();
        foreach (var m in report.Motion.Moves)
        {
            if (m.Kind == MoveKind.Rapid) { rapids.Add((P(m.X0, m.Y0, m.Z0), P(m.X1, m.Y1, m.Z1))); continue; }
            if (!m.FollowsPath)
            {
                // A feed move between the cuts: the part above the material surface (Z 0) only moves the tool – drawn in
                // its own colour, so a short lift does not look like a cut; the part below cuts (a plunge or a link in a pocket).
                var a = (X: m.X0, Y: m.Y0, Z: m.Z0); var b = (X: m.X1, Y: m.Y1, Z: m.Z1);
                var inMaterial = m.MovesXY ? cuts : plunges;
                if (Math.Min(a.Z, b.Z) >= 0) air.Add((P(a.X, a.Y, a.Z), P(b.X, b.Y, b.Z)));
                else if (Math.Max(a.Z, b.Z) <= 0) inMaterial.Add((P(a.X, a.Y, a.Z), P(b.X, b.Y, b.Z)));
                else
                {
                    double t = a.Z / (a.Z - b.Z);
                    var s = (X: a.X + (b.X - a.X) * t, Y: a.Y + (b.Y - a.Y) * t);
                    var high = a.Z > 0 ? a : b; var low = a.Z > 0 ? b : a;
                    air.Add((P(high.X, high.Y, high.Z), P(s.X, s.Y, 0)));
                    inMaterial.Add((P(s.X, s.Y, 0), P(low.X, low.Y, low.Z)));
                }
                continue;
            }
            var r = report.Operations[m.OperationIndex];
            if (r.Preview!.Is3D)
            {
                var p3 = r.Preview.Centerlines[m.PathIndex]; var pz = r.Preview.PathZ[m.PathIndex];
                for (int i = 1; i < p3.Count; i++) cuts.Add((P(p3[i - 1].X, p3[i - 1].Y, pz[i - 1]), P(p3[i].X, p3[i].Y, pz[i])));
                continue;
            }
            var path = r.Preview!.Centerlines.Count > 0 ? r.Preview.Centerlines[m.PathIndex] : r.Preview.Centerline;
            var slice = PathMath.Slice(path, m.S0, m.S1);
            double total = PathMath.Length(slice), run = 0;
            for (int i = 1; i < slice.Count; i++)
            {
                double z0 = total > 0 ? m.Z0 + (m.Z1 - m.Z0) * run / total : m.Z1;
                run += PathMath.Distance(slice[i - 1], slice[i]);
                double z1 = total > 0 ? m.Z0 + (m.Z1 - m.Z0) * run / total : m.Z1;
                cuts.Add((P(slice[i - 1].X, slice[i - 1].Y, z0), P(slice[i].X, slice[i].Y, z1)));
            }
        }
        _cuts.Geometry = LineGeometry(cuts); _plunges.Geometry = LineGeometry(plunges); _rapids.Geometry = LineGeometry(rapids); _airFeed.Geometry = LineGeometry(air);
        _pathBounds = Bounds(cuts.Concat(plunges).Concat(air));
    }

    private Rect3D _pathBounds = Rect3D.Empty;

    private void BuildFixtures(CncDocument doc)
    {
        _fixtures.Children.Clear();
        double l = doc.MaterialHeight;
        foreach (var f in doc.Fixtures)
        {
            double x = f.X - doc.Stock.X, y = f.Y - doc.Stock.Y; // stock-local design coordinates
            var mb = new HelixToolkit.Geometry.MeshBuilder();
            mb.AddBox(V(x + f.Width / 2, l - (y + f.Length / 2), f.HeightAboveStockMm / 2), (float)f.Width, (float)f.Length, (float)Math.Max(0.5, f.HeightAboveStockMm));
            _fixtures.Children.Add(MeshModel(mb, Color.FromArgb(200, 214, 110, 60)));
        }
    }

    private void BuildZero(CncDocument doc)
    {
        _zero.Children.Clear();
        var (ox, oy) = doc.WorkZero == WorkZero.Center ? (doc.MaterialWidth / 2, doc.MaterialHeight / 2) : (0.0, 0.0);
        double len = Math.Max(15, Math.Min(doc.MaterialWidth, doc.MaterialHeight) * 0.08);
        var o = new Point3D(ox, oy, 0.2);
        _zero.Children.Add(LineModel(Colors.Red, 3, new[] { (o, new Point3D(ox + len, oy, 0.2)) }));
        _zero.Children.Add(LineModel(Colors.LimeGreen, 3, new[] { (o, new Point3D(ox, oy + len, 0.2)) }));
        _zero.Children.Add(LineModel(Color.FromRgb(70, 150, 255), 3, new[] { (o, new Point3D(ox, oy, len)) }));
    }

    // ---- Machine table ----

    private double _tableTopZ, _stockW, _stockL, _stockT;
    private MachineTable3D.Area _tableArea;

    private static readonly Color TableTop = Color.FromRgb(0x2A, 0x3B, 0x4D), TableEdge = Color.FromRgb(0x8C, 0xA3, 0xBA),
        TableGrid = Color.FromRgb(0x3E, 0x55, 0x6D), Home = Color.FromRgb(0x7C, 0xD9, 0x9C);

    /// <summary>The machine's work area under the material: a table top, grid lines from the home corner, its edge and HEM.</summary>
    private void BuildTable(CncDocument doc)
    {
        _table.Children.Clear();
        var a = MachineTable3D.For(doc);
        _tableArea = a;
        _tableTopZ = a.TopZ;
        if (!(a.Width > 0 && a.Length > 0)) return;
        // Just under the material's underside, so the two never fight over the same depth.
        double z = a.TopZ - 0.3;
        var box = new HelixToolkit.Geometry.MeshBuilder();
        box.AddBox(V(a.Left + a.Width / 2, a.Front + a.Length / 2, z - 3), (float)a.Width, (float)a.Length, 6);
        _table.Children.Add(MeshModel(box, TableTop));
        // The same grid as the 2D views: 10 mm faint, 50 mm medium, 100 mm strong, from the table's back-left corner.
        var (major, medium, minor) = MachineTable3D.TableGrid(a);
        void AddGrid(List<(double X0, double Y0, double X1, double Y1)> lines, byte alpha, double thickness, double lift) =>
            _table.Children.Add(LineModel(Blend(Color.FromRgb(0x7F, 0xA3, 0xC6), TableTop, alpha / 255.0), thickness,
                lines.Select(g => (new Point3D(g.X0, g.Y0, z + lift), new Point3D(g.X1, g.Y1, z + lift)))));
        AddGrid(minor, 40, 0.6, 0.03);
        AddGrid(medium, 90, 0.9, 0.05);
        AddGrid(major, 150, 1.2, 0.07);
        _table.Children.Add(LineModel(TableEdge, 1.5, new[]
        {
            (new Point3D(a.Left, a.Front, z + 0.1), new Point3D(a.Right, a.Front, z + 0.1)), (new Point3D(a.Right, a.Front, z + 0.1), new Point3D(a.Right, a.Back, z + 0.1)),
            (new Point3D(a.Right, a.Back, z + 0.1), new Point3D(a.Left, a.Back, z + 0.1)), (new Point3D(a.Left, a.Back, z + 0.1), new Point3D(a.Left, a.Front, z + 0.1)),
        }));
        var (hx, hy) = MachineTable3D.HomePoint(a, doc.Machine.HomeCorner);
        var sphere = new HelixToolkit.Geometry.MeshBuilder();
        sphere.AddSphere(V(hx, hy, z + 2), 5, 24, 12);
        _table.Children.Add(MeshModel(sphere, Home));
        _table.Children.Add(TextModel(new[] { (new Point3D(hx, hy, z + 18), "HEM", Home) }, 0.8f));
        InfoText.Text = $"Maskinbord {F(a.Width)} × {F(a.Length)} mm, rutor 10/50/100 mm som i 2D.";
        BuildTableRuler(doc, a, z);
    }

    /// <summary>A grid colour mixed over the table's colour (the lines are opaque here; the old ones were see-through).</summary>
    private static Color Blend(Color line, Color under, double amount) => Color.FromRgb(
        (byte)(under.R + (line.R - under.R) * amount), (byte)(under.G + (line.G - under.G) * amount), (byte)(under.B + (line.B - under.B) * amount));

    // ---- Live tool position ----

    private static readonly Color ToolRed = Color.FromRgb(0xFF, 0x5A, 0x5A);

    /// <summary>
    /// The tool where the machine says it is (null = unknown: not connected, not homed or in alarm), like the
    /// cross in the 2D machine view: a cross on the table under the tool, a line up to the tip and the tool
    /// itself above it. With an unknown height only the cross on the table is drawn.
    /// </summary>
    public void ShowTool(ToolPosition? tool)
    {
        _tool.Children.Clear();
        _toolShown = tool is not null;
        if (tool is { } t)
        {
            // On the material's top when the tool is over it, otherwise on the table – where the 2D cross would be seen.
            bool overStock = t.X >= 0 && t.X <= _stockW && t.Y >= 0 && t.Y <= _stockL;
            double table = (overStock ? 0 : _tableTopZ) + 0.3, arm = 14;
            _tool.Children.Add(LineModel(ToolRed, 2, new[]
            {
                (new Point3D(t.X - arm, t.Y, table), new Point3D(t.X + arm, t.Y, table)), (new Point3D(t.X, t.Y - arm, table), new Point3D(t.X, t.Y + arm, table)),
            }));
            if (t.Z is double z)
            {
                // A thin line from the table up to the tip, so the height can be read against the material.
                _tool.Children.Add(LineModel(Color.FromRgb(0xC0, 0x50, 0x50), 1, new[] { (new Point3D(t.X, t.Y, table), new Point3D(t.X, t.Y, z)) }));
                var cone = new HelixToolkit.Geometry.MeshBuilder();
                cone.AddCone(V(t.X, t.Y, z), Vector3.UnitZ, 0.5f, 3.2f, 8, true, true, 24);
                _tool.Children.Add(MeshModel(cone, ToolRed));
                var shank = new HelixToolkit.Geometry.MeshBuilder();
                shank.AddCylinder(V(t.X, t.Y, z + 8), V(t.X, t.Y, z + 40), 3.2f, 24, true, true);
                _tool.Children.Add(MeshModel(shank, Color.FromRgb(0xC8, 0xC8, 0xC8)));
            }
        }
        Layer_Changed(this, new RoutedEventArgs());
    }

    // ---- Rulers ----

    /// <summary>A ruler box was ticked here: (material, table). The main window keeps the setting and the 2D rulers in step.</summary>
    public event Action<bool, bool>? RulersChanged;
    private bool _settingRulers;

    /// <summary>Shows or hides the material's and the table's rulers (from the setting or the Visa menu).</summary>
    public void SetRulers(bool stock, bool table)
    {
        _settingRulers = true;
        ShowStockRulerBox.IsChecked = stock; ShowTableRulerBox.IsChecked = table;
        _settingRulers = false;
        Layer_Changed(this, new RoutedEventArgs());
    }

    private void Ruler_Changed(object sender, RoutedEventArgs e)
    {
        Layer_Changed(sender, e);
        if (!_settingRulers && ShowStockRulerBox is not null && ShowTableRulerBox is not null)
            RulersChanged?.Invoke(ShowStockRulerBox.IsChecked == true, ShowTableRulerBox.IsChecked == true);
    }

    private static readonly Color TableRulerColor = Color.FromRgb(0x9E, 0xB7, 0xD1), StockRulerColor = Color.FromRgb(0xE0, 0xB8, 0x84),
        RulerZero = Color.FromRgb(0x6F, 0xB6, 0xFF);

    /// <summary>
    /// The table's rulers, outside its front and left edges: mm from the home corner, as in Maskin's 2D rulers and
    /// the fields under Material på bordet.
    /// </summary>
    private void BuildTableRuler(CncDocument doc, MachineTable3D.Area a, double z)
    {
        _tableRuler.Children.Clear();
        bool left = doc.Machine.HomeCorner is HomeCorner.BackLeft or HomeCorner.FrontLeft;
        bool front = doc.Machine.HomeCorner is HomeCorner.FrontLeft or HomeCorner.FrontRight;
        // value = sign·position + offset along each edge
        double sx = left ? 1 : -1, ox = left ? -a.Left : a.Right;
        double sy = front ? 1 : -1, oy = front ? -a.Front : a.Back;
        AddRuler(_tableRuler, TableRulerColor, z + 0.1, alongX: true, edge: a.Front, outward: -1, from: a.Left, to: a.Right, sign: sx, offset: ox, size: 1.4);
        AddRuler(_tableRuler, TableRulerColor, z + 0.1, alongX: false, edge: a.Left, outward: -1, from: a.Front, to: a.Back, sign: sy, offset: oy, size: 1.4);
    }

    /// <summary>The material's rulers, just outside its front and left edges at the top: work coordinates (0 = X0 Y0).</summary>
    private void BuildStockRuler(CncDocument doc)
    {
        _stockRuler.Children.Clear();
        if (!doc.HasMaterial) return;
        double w = doc.MaterialWidth, l = doc.MaterialHeight;
        double ox = doc.WorkZero == WorkZero.Center ? -w / 2 : 0, oy = doc.WorkZero == WorkZero.Center ? -l / 2 : 0;
        AddRuler(_stockRuler, StockRulerColor, 0.2, alongX: true, edge: 0, outward: -1, from: 0, to: w, sign: 1, offset: ox, size: 1);
        AddRuler(_stockRuler, StockRulerColor, 0.2, alongX: false, edge: 0, outward: -1, from: 0, to: l, sign: 1, offset: oy, size: 1);
    }

    /// <summary>
    /// One ruler along an edge (alongX: the edge y = <paramref name="edge"/> from x = from to to; otherwise the edge
    /// x = edge from y = from to to). Ticks point outwards; the value at a position p is sign·p + offset.
    /// </summary>
    private static void AddRuler(HxGroup target, Color color, double z, bool alongX, double edge, int outward,
        double from, double to, double sign, double offset, double size)
    {
        double length = Math.Abs(to - from);
        double step = RulerTicks.LabelStep(length);
        double gap = 2 * size, minorLen = 3 * size, mediumLen = 5 * size, majorLen = 8 * size;
        var line = new List<(Point3D, Point3D)>(); var zero = new List<(Point3D, Point3D)>();
        var labels = new List<(Point3D, string, Color)>();
        Point3D P(double along, double across) => alongX ? new Point3D(along, edge + outward * across, z) : new Point3D(edge + outward * across, along, z);
        line.Add((P(from, gap), P(to, gap)));
        foreach (var t in RulerTicks.Between(sign * from + offset, sign * to + offset, step))
        {
            double p = (t.Value - offset) / sign;
            double len = t.Labelled ? majorLen : t.Medium ? mediumLen : minorLen;
            (t.Value == 0 ? zero : line).Add((P(p, gap), P(p, gap + len)));
            if (t.Labelled)
                labels.Add((P(p, gap + majorLen + 5 * size), t.Value.ToString("0.##", CultureInfo.CurrentCulture), t.Value == 0 ? RulerZero : color));
        }
        target.Children.Add(LineModel(color, 1, line));
        if (zero.Count > 0) target.Children.Add(LineModel(RulerZero, 2, zero));
        if (labels.Count > 0) target.Children.Add(TextModel(labels, 0.55f));
    }

    // ---- Building blocks ----

    private static Vector3 V(double x, double y, double z) => new((float)x, (float)y, (float)z);
    private static Vector3 V(Point3D p) => new((float)p.X, (float)p.Y, (float)p.Z);

    private static LineGeometryModel3D Lines(Color color, double thickness) => new() { Color = color, Thickness = thickness, Smoothness = 0.5 };

    /// <summary>Line segments as one GPU line geometry (null when there are none).</summary>
    private static HxLines? LineGeometry(IEnumerable<(Point3D A, Point3D B)> segments)
    {
        var pos = new Vector3Collection(); var idx = new IntCollection();
        foreach (var (a, b) in segments) { idx.Add(pos.Count); pos.Add(V(a)); idx.Add(pos.Count); pos.Add(V(b)); }
        return pos.Count == 0 ? null : new HxLines { Positions = pos, Indices = idx };
    }

    private static LineGeometryModel3D LineModel(Color color, double thickness, IEnumerable<(Point3D, Point3D)> segments)
    {
        var m = Lines(color, thickness);
        m.Geometry = LineGeometry(segments);
        return m;
    }

    private static MeshGeometryModel3D MeshModel(HelixToolkit.Geometry.MeshBuilder builder, Color color)
    {
        var src = builder.ToMesh();
        var mesh = new HxMesh { Positions = src.Positions, TriangleIndices = src.TriangleIndices, Normals = src.Normals };
        return new MeshGeometryModel3D
        {
            Geometry = mesh, CullMode = SharpDX.Direct3D11.CullMode.None, IsTransparent = color.A < 255,
            Material = new PhongMaterial { DiffuseColor = new Color4(color.R / 255f, color.G / 255f, color.B / 255f, color.A / 255f), SpecularShininess = 20, SpecularColor = new Color4(0.15f, 0.15f, 0.15f, 1) },
        };
    }

    /// <summary>Labels that always face the viewer and keep their size on screen (one geometry for all of them).</summary>
    private static BillboardTextModel3D TextModel(IEnumerable<(Point3D At, string Text, Color Color)> labels, float scale)
    {
        var text = new HxText();
        foreach (var (at, s, c) in labels)
            text.TextInfo.Add(new HxTextInfo(s, V(at)) { Foreground = new Color4(c.R / 255f, c.G / 255f, c.B / 255f, 1), Background = new Color4(0, 0, 0, 0), Scale = scale });
        return new BillboardTextModel3D { Geometry = text, FixedSize = true, IsTransparent = true };
    }

    private static Rect3D Bounds(IEnumerable<(Point3D A, Point3D B)> segments)
    {
        var r = Rect3D.Empty;
        foreach (var (a, b) in segments) { r.Union(a); r.Union(b); }
        return r;
    }

    // ---- View ----

    private void SetCamera(double w, double l, double t, double x0 = 0, double y0 = 0, bool fitAll = false)
    {
        var target = new Point3D(x0 + w / 2, y0 + l / 2, -t / 2);
        double d = Math.Max(w, l) * 1.4;
        var position = new Point3D(target.X - d * 0.35, y0 - d * 0.75, d * 0.75);
        Scene.Camera = new HxCamera { Position = position, LookDirection = target - position, UpDirection = new Vector3D(0, 0, 1), FieldOfView = 45, NearPlaneDistance = 1, FarPlaneDistance = 100_000 };
        HeadLight.Direction = target - position;
        Fit(0, includeTable: fitAll);
    }

    /// <summary>Zooms to the material and the paths; the table only when asked, so the material stays the focus.</summary>
    private void Fit(double ms, bool includeTable)
    {
        // Zooming before the view has a size (it was just switched on from hidden) gives a NaN camera and nothing is
        // drawn at all – not even the view cube. Wait for the first real size instead.
        if (Scene.ActualWidth < 1 || Scene.ActualHeight < 1) { _pendingFit = includeTable; return; }
        _pendingFit = null;
        var r = Rect3D.Empty;
        if (_stockW > 0) r.Union(new Rect3D(0, 0, -_stockT, _stockW, _stockL, Math.Max(_stockT, 0.1)));
        if (!_pathBounds.IsEmpty && _stockW > 0) r.Union(_pathBounds);
        if (includeTable || r.IsEmpty)
        {
            var a = _tableArea;
            if (a.Width > 0) r.Union(new Rect3D(a.Left, a.Front, a.TopZ - 6, a.Width, a.Length, 6));
        }
        if (r.IsEmpty || Scene.Camera is not HxCamera camera) return;
        // Keep the viewing direction and move back until a sphere round the box fits the narrower of the two angles of view.
        var center = new Point3D(r.X + r.SizeX / 2, r.Y + r.SizeY / 2, r.Z + r.SizeZ / 2);
        double radius = Math.Max(1, new Vector3D(r.SizeX, r.SizeY, r.SizeZ).Length / 2);
        double vertical = camera.FieldOfView * Math.PI / 180, aspect = Scene.ActualWidth / Scene.ActualHeight;
        // FieldOfView is the vertical angle in this engine; the horizontal follows from the view's shape.
        double horizontal = 2 * Math.Atan(Math.Tan(vertical / 2) * aspect);
        double distance = radius / Math.Sin(Math.Min(horizontal, vertical) / 2) * 1.05;
        var dir = camera.LookDirection; dir.Normalize();
        camera.Position = center - dir * distance;
        camera.LookDirection = dir * distance;
        HeadLight.Direction = camera.LookDirection;
    }

    /// <summary>A fit asked for before the view had a size (true = include the table); done on the first real size.</summary>
    private bool? _pendingFit;

    private void Scene_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (_pendingFit is bool table && e.NewSize.Width >= 1 && e.NewSize.Height >= 1) Fit(0, table);
    }

    private bool _hideStock;

    /// <summary>Projekt och material → Dölj materialet i vyn: no material, only the toolpaths (whatever the Material list says).</summary>
    public bool HideStock
    {
        get => _hideStock;
        set { if (_hideStock == value) return; _hideStock = value; Layer_Changed(this, new RoutedEventArgs()); }
    }

    private void Layer_Changed(object sender, RoutedEventArgs e)
    {
        // Checked events fire while the XAML is still loading, before every checkbox exists.
        if (StockMode is null || ShowCuts is null || ShowRapids is null || ShowFixtures is null || Scene is null) return;
        SetVisible(_stock, StockMode.SelectedIndex != 2 && !_hideStock);
        // While a program is loaded its own path replaces the planned cuts (same moves, with progress).
        SetVisible(_cuts, ShowCuts.IsChecked == true && !_jobActive);
        SetVisible(_plunges, ShowCuts.IsChecked == true && !_jobActive);
        SetVisible(_jobTodo, ShowCuts.IsChecked == true && _jobActive);
        SetVisible(_jobDone, ShowCuts.IsChecked == true && _jobActive);
        // The live tool replaces the job's red bar when it is shown (both follow the status reports).
        bool liveTool = _toolShown && ShowToolPos?.IsChecked == true;
        SetVisible(_tool, liveTool);
        SetVisible(_jobTool, _jobActive && !liveTool);
        SetVisible(_rapids, ShowRapids.IsChecked == true);
        SetVisible(_airFeed, ShowRapids.IsChecked == true && !_jobActive);
        SetVisible(_fixtures, ShowFixtures.IsChecked == true);
        SetVisible(_table, ShowTable?.IsChecked == true);
        SetVisible(_tableRuler, ShowTableRulerBox?.IsChecked == true && ShowTable?.IsChecked == true);
        SetVisible(_stockRuler, ShowStockRulerBox?.IsChecked == true);
    }

    private static void SetVisible(HxElement v, bool on) => v.Visibility = on ? Visibility.Visible : Visibility.Collapsed;

    private void Fit_Click(object sender, RoutedEventArgs e) => Fit(300, includeTable: _shownKey?.StartsWith("empty") == true);

    private void FitTable_Click(object sender, RoutedEventArgs e) => Fit(300, includeTable: true);

    private static string F(double v, int d = 0) => v.ToString(d == 0 ? "0" : "0." + new string('#', d), CultureInfo.InvariantCulture);
}
