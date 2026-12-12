using System.IO;
using System.Globalization;
using System.ComponentModel;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using CNCStudio.Core;
using Microsoft.Win32;

namespace CNCStudio.Desktop;

public partial class MainWindow : Window
{
    private CncDocument _document = new();
    private bool _machineView;
    private bool _fixtureDrawing;
    private FixtureBlock? _selectedFixture;
    private Point? _machineDragStart;
    private bool _movingStock;
    private bool _movingFixture;
    private Point _machineDragOriginal;
    private readonly Brush _fixtureBrush = new SolidColorBrush(Color.FromArgb(195, 205, 101, 56));
    private DesignShape? _selected;
    private Point? _start;
    private Point _original;
    private Tool _tool = Tool.Select;
    /// <summary>The object under the pointer when a drawing gesture started on top of it (selected on a plain click).</summary>
    private DesignShape? _drawStartedOn;
    private bool _moving;
    private bool _marqueeActive;
    private Point _marqueeStart, _marqueeEnd;
    private bool _marqueeAdd;
    private bool _drawing;
    private bool _resizing;
    private ResizeHandle? _activeHandle;
    private double _resizeWidth, _resizeHeight;
    private readonly HashSet<DesignShape> _selection = new();
    private readonly Dictionary<DesignShape, Point> _moveOrigins = new();
    private double _zoom = 1.0;
    private readonly Canvas _gridLayer = new() { IsHitTestVisible = false };
    // Stable grid/ruler visuals are rebuilt only when view coordinates change,
    // not each time an object is dragged or resized.
    private (double Zoom, double X, double Y, double W, double H, double MatW, double MatH)? _gridCache;
    private (double Zoom, double X, double Y, double W, double H, double Mode, double MapX, double MapY)? _rulerCache;
    private bool _panning;
    private Point _panStart;
    private Point _panOrigin;
    private bool _loadingCam;
    private bool _showContourPreview = true;
    private sealed record ResizeHandle(DesignShape Shape, string Corner);
    private string? _path;
    private enum Tool { Select, Rectangle, Ellipse, Polyline }
    private readonly List<Point> _polyPoints = new();
    private Point _polyHover;
    private bool _snapEnabled = true;
    private readonly Stack<string> _undo = new();
    private readonly Stack<string> _redo = new();
    private bool _gestureSaved;
    private readonly List<Guid> _selectionOrder = new();
    private void RememberChange()
    {
        NoteChange();
        _undo.Push(JsonSerializer.Serialize(_document));
        if (_undo.Count > 60)
        {
            var recent = _undo.Take(60).Reverse().ToArray();
            _undo.Clear();
            foreach (var item in recent) _undo.Push(item);
        }
        _redo.Clear();
    }
    private void RestoreSnapshot(string snapshot)
    {
        _document = JsonSerializer.Deserialize<CncDocument>(snapshot) ?? new CncDocument();
        _selected = null;
        _selection.Clear();
        _selectionOrder.Clear();
        _start = null;
        _polyPoints.Clear();
        _moving = false;
        _marqueeActive = false;
        _drawing = false;
        _resizing = false;
        _selectedFixture = null;
        SyncMetadata();
        Render();
    }
    private void Undo_Click(object sender, RoutedEventArgs e)
    {
        if (_undo.Count == 0) return;
        NoteChange();
        _redo.Push(JsonSerializer.Serialize(_document));
        RestoreSnapshot(_undo.Pop());
        StatusText.Text = "Ångrat senaste ändringen.";
    }
    private void Redo_Click(object sender, RoutedEventArgs e)
    {
        if (_redo.Count == 0) return;
        NoteChange();
        _undo.Push(JsonSerializer.Serialize(_document));
        RestoreSnapshot(_redo.Pop());
        StatusText.Text = "Gjort om senaste ändringen.";
    }
    private static Geometry ShapeGeometry(DesignShape s)
    {
        var rect = new Rect(s.X, s.Y, s.Width, s.Height);
        if (s.Kind == ShapeKind.Rectangle) return new RectangleGeometry(rect);
        if (s.Kind == ShapeKind.Ellipse) return new EllipseGeometry(rect);
        var geo = new PathGeometry { FillRule = FillRule.EvenOdd };
        foreach (var contour in s.Contours ?? new())
        {
            if (contour.Points.Count < 2) continue;
            var start = contour.Points[0];
            var fig = new PathFigure
            {
                StartPoint = new Point(s.X + start.X * s.Width, s.Y + start.Y * s.Height),
                IsClosed = contour.Closed,
                IsFilled = contour.Closed
            };
            for (int i = 1; i < contour.Points.Count; i++)
                fig.Segments.Add(new LineSegment(new Point(s.X + contour.Points[i].X * s.Width,
                    s.Y + contour.Points[i].Y * s.Height), true));
            geo.Figures.Add(fig);
        }
        geo.Freeze();
        return geo;
    }
    private static DesignShape ShapeFromGeometry(Geometry input)
    {
        // 0.15 mm maximum flattening deviation for curves. Stored contours remain editable,
        // not raster pixels. The imported vector path is suitable for later CAM validation.
        var flat = input.GetFlattenedPathGeometry(0.15, ToleranceType.Absolute);
        var bounds = flat.Bounds;
        if (bounds.IsEmpty || bounds.Width <= .00001 || bounds.Height <= .00001)
            throw new InvalidOperationException("Operationen gav ingen yta. Kontrollera att objekten överlappar.");
        var output = new DesignShape { Kind = ShapeKind.VectorPath, X = bounds.X, Y = bounds.Y,
            Width = bounds.Width, Height = bounds.Height };
        foreach (var fig in flat.Figures)
        {
            if (!fig.IsClosed || !fig.IsFilled) continue;
            var points = new List<Point> { fig.StartPoint };
            foreach (var segment in fig.Segments)
            {
                if (segment is PolyLineSegment many) points.AddRange(many.Points);
                else if (segment is LineSegment line) points.Add(line.Point);
            }
            if (points.Count > 1 && (points[0] - points[^1]).Length < .00001) points.RemoveAt(points.Count - 1);
            if (points.Count < 3) continue;
            output.Contours.Add(new VectorContour { Points = points.Select(pt =>
                new VectorPoint((pt.X - bounds.X) / bounds.Width, (pt.Y - bounds.Y) / bounds.Height)).ToList() });
        }
        if (output.Contours.Count == 0) throw new InvalidOperationException("Ingen sluten kontur kunde skapas.");
        return output;
    }
    private enum BooleanAction { Union, Difference, Intersection, Xor }
    private void BooleanApply(BooleanAction action)
    {
        var ordered = _selectionOrder.Select(id => _document.Shapes.FirstOrDefault(s => s.Id == id))
            .OfType<DesignShape>().Where(s => _selection.Contains(s)).Distinct().ToList();
        foreach (var missing in _document.Shapes.Where(s => _selection.Contains(s) && !ordered.Contains(s))) ordered.Add(missing);
        if (ordered.Count < 2) { Error("Markera minst två objekt med Ctrl+klick."); return; }
        if (ordered.Any(shape => shape.Kind == ShapeKind.VectorPath && shape.Contours.Any(c => !c.Closed)))
        { Error("Boolean kräver slutna konturer. Stäng polylinjen först."); return; }
        try
        {
            Geometry geometry = ShapeGeometry(ordered[0]);
            var mode = action switch
            {
                BooleanAction.Union => GeometryCombineMode.Union,
                BooleanAction.Difference => GeometryCombineMode.Exclude,
                BooleanAction.Intersection => GeometryCombineMode.Intersect,
                _ => GeometryCombineMode.Xor
            };
            for (int i = 1; i < ordered.Count; i++)
                geometry = Geometry.Combine(geometry, ShapeGeometry(ordered[i]), mode, null, 0.15, ToleranceType.Absolute);
            var result = ShapeFromGeometry(geometry);
            var linkedCam = _document.CamOperations.Count(op => ordered.Any(s => s.Id == op.ShapeId));
            RememberChange();
            _document.Shapes.RemoveAll(s => ordered.Contains(s));
            _document.CamOperations.RemoveAll(op => ordered.Any(s => s.Id == op.ShapeId));
            _document.Shapes.Add(result);
            _selection.Clear(); _selection.Add(result); _selected = result;
            Render();
            StatusText.Text = $"{action}: {ordered.Count} objekt blev en vektorform med {result.Contours.Count} kontur(er)." +
                (linkedCam > 0 ? " Tidigare CAM-kopplingar togs bort: konfigurera ny verktygsbana." : "");
        }
        catch (Exception ex) { Error("Boolean-operationen kunde inte slutföras: " + ex.Message); }
    }
    private void Union_Click(object sender, RoutedEventArgs e) => BooleanApply(BooleanAction.Union);
    private void Difference_Click(object sender, RoutedEventArgs e) => BooleanApply(BooleanAction.Difference);
    private void Intersection_Click(object sender, RoutedEventArgs e) => BooleanApply(BooleanAction.Intersection);
    private void Xor_Click(object sender, RoutedEventArgs e) => BooleanApply(BooleanAction.Xor);


    public MainWindow() { InitializeComponent(); View3DPanel.StockMoved += MoveStockFrom3D; View3DPanel.StockClicked += StockClickedIn3D; InitRulers(); RestorePlacement(); Render(); }

    /// <summary>The size and place the window had when it was last closed on this computer (if it still fits on the screens).</summary>
    private void RestorePlacement()
    {
        var saved = AppStorage.Current.Settings.MainWindow?.FitTo(SystemParameters.VirtualScreenLeft, SystemParameters.VirtualScreenTop,
            SystemParameters.VirtualScreenWidth, SystemParameters.VirtualScreenHeight, MinWidth, MinHeight);
        if (saved is null) return;   // first start, or closed on a monitor that is gone: default size, centred
        WindowStartupLocation = WindowStartupLocation.Manual;
        Left = saved.Left; Top = saved.Top; Width = saved.Width; Height = saved.Height;
        if (saved.Maximized) WindowState = WindowState.Maximized;
    }

    /// <summary>Remembers the window's size and place (the normal size if it is maximized; minimized counts as normal).</summary>
    private void SavePlacement()
    {
        try
        {
            var r = WindowState == WindowState.Normal ? new Rect(Left, Top, ActualWidth, ActualHeight) : RestoreBounds;
            if (r.IsEmpty || r.Width <= 0 || r.Height <= 0) return;
            AppStorage.Current.Settings.MainWindow = new WindowPlacement
            {
                Left = r.Left, Top = r.Top, Width = r.Width, Height = r.Height, Maximized = WindowState == WindowState.Maximized
            };
            AppStorage.Current.SaveSettings();
        }
        catch (Exception) { }   // not being able to remember the window must never stop the program from closing
    }
    private void Window_Loaded(object sender, RoutedEventArgs e)
    {
        InitDocking();   // the saved panel layout, before the workspace decides which panels are shown
        InitJogPresets();
        RefreshMacroList();
        if (_path is null && AppStorage.Current.LoadMachineProfile() is MachineProfile defaults) _document.Machine = defaults;
        FitToMaterial(); InitGrblUi(); InitGamepad(); InitSettingsBackup(); RefreshLocations(); RefreshCamTemplates();
        ShowStorageStatus();
        RefreshMachineSummary(); RefreshMotionFields(); RefreshToolPicker(); RefreshMaterialPicker(); SyncWorkZero();
        SetWorkspace(Workspace.Design);
        if (!OfferRestore()) OpenFromCommandLine();
        StartAutosave();
    }

    /// <summary>
    /// "CNCStudio.Desktop.exe projekt.cncstudio.json [--3d]": opens the project (e.g. when a project file
    /// is double-clicked) and optionally starts in the 3D view.
    /// </summary>
    private void OpenFromCommandLine()
    {
        var args = Environment.GetCommandLineArgs().Skip(1).ToList();
        var file = args.FirstOrDefault(a => !a.StartsWith("--", StringComparison.Ordinal) && File.Exists(a));
        // No project on the command line: open blank – the user opens a project or starts a new one.
        if (file is null || !OpenProject(file)) ShowStartScreen();
        if (args.Contains("--3d")) Set3D(true);
    }
    private static double Clamp(double n, double lo, double hi) => Math.Max(lo, Math.Min(hi, n));
    private void UpdateZoomLabel()
    {
        ZoomLabel.Text = $"Zoom {_zoom * 100:0} %";
        if (GridStepLabel is not null) GridStepLabel.Text = $"Rutnät: {GridStep(_zoom):0.##} mm";
    }
    private void ApplyZoom(double newZoom, Point anchor)
    {
        newZoom = Clamp(newZoom, .1, 8);
        if (Math.Abs(newZoom - _zoom) < .00001) return;
        var scale = newZoom / _zoom;
        DesignOffset.X = anchor.X - (anchor.X - DesignOffset.X) * scale;
        DesignOffset.Y = anchor.Y - (anchor.Y - DesignOffset.Y) * scale;
        MachineOffset.X = DesignOffset.X; MachineOffset.Y = DesignOffset.Y;
        _zoom = newZoom;
        DesignScale.ScaleX = DesignScale.ScaleY = newZoom;
        MachineScale.ScaleX = MachineScale.ScaleY = newZoom;
        UpdateZoomLabel();
        RefreshViewportDecorations();
    }
    /// <summary>The design surface: the material, or the machine's work area while the project has no material.</summary>
    private (double W, double H) DesignArea => _document.HasMaterial
        ? (_document.MaterialWidth, _document.MaterialHeight)
        : (_document.Machine.WorkWidthMm, _document.Machine.WorkLengthMm);

    private void FitToMaterial()
    {
        if (Viewport.ActualWidth <= 0 || Viewport.ActualHeight <= 0) return;
        double areaWidth = _machineView ? _document.Machine.WorkWidthMm : DesignArea.W;
        double areaHeight = _machineView ? _document.Machine.WorkLengthMm : DesignArea.H;
        _zoom = Clamp(Math.Min((Viewport.ActualWidth - 60) / areaWidth,
            (Viewport.ActualHeight - 110) / areaHeight), .1, 8);
        DesignScale.ScaleX = DesignScale.ScaleY = _zoom;
        DesignOffset.X = (Viewport.ActualWidth - areaWidth * _zoom) / 2;
        // Extra room at the bottom: the work-zero marker sits there and the hint bar overlays it.
        DesignOffset.Y = (Viewport.ActualHeight - 30 - areaHeight * _zoom) / 2;
        MachineScale.ScaleX = MachineScale.ScaleY = _zoom;
        MachineOffset.X = DesignOffset.X; MachineOffset.Y = DesignOffset.Y;
        UpdateZoomLabel();
        RefreshViewportDecorations();
    }
    private void Viewport_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (!_panning && !_moving && _start is null) FitToMaterial();
    }
    private void Viewport_Wheel(object sender, MouseWheelEventArgs e)
    {
        ApplyZoom(_zoom * (e.Delta > 0 ? 1.15 : 1 / 1.15), e.GetPosition(Viewport));
        e.Handled = true;
    }
    private void Viewport_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton == MouseButton.Left && !_machineView && _stockSelected && ReferenceEquals(e.OriginalSource, Viewport)) { SetStockSelected(false); Render(); }
        if (e.ChangedButton != MouseButton.Middle) return;
        _panning = true;
        _panStart = e.GetPosition(Viewport);
        _panOrigin = new Point(DesignOffset.X, DesignOffset.Y);
        Viewport.CaptureMouse();
        e.Handled = true;
    }
    private void Viewport_MouseMove(object sender, MouseEventArgs e)
    {
        UpdateCursorText(e);
        if (!_panning) return;
        var p = e.GetPosition(Viewport);
        DesignOffset.X = _panOrigin.X + p.X - _panStart.X;
        DesignOffset.Y = _panOrigin.Y + p.Y - _panStart.Y;
        MachineOffset.X = DesignOffset.X; MachineOffset.Y = DesignOffset.Y;
        RefreshViewportDecorations();
    }
    private void Viewport_MouseUp(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Middle) return;
        _panning = false;
        if (Viewport.IsMouseCaptured) Viewport.ReleaseMouseCapture();
    }
    private void Fit_Click(object sender, RoutedEventArgs e) => FitToMaterial();
    private void ActualSize_Click(object sender, RoutedEventArgs e)
        => ApplyZoom(1, new Point(Viewport.ActualWidth / 2, Viewport.ActualHeight / 2));
    private void ToggleProperties_Click(object sender, RoutedEventArgs e) => SetPanelVisible("Properties", !_propertiesVisible);
    private void MainWindow_Closing(object? sender, CancelEventArgs e)
    {
        if (_runner is not null && AppDialog.Show(this,
                "Ett program körs på maskinen. Stänger du nu avbryts sändningen mitt i jobbet (läget sparas och kan återupptas).\n\nStänga ändå?",
                "Program körs", MessageBoxButton.OKCancel, MessageBoxImage.Warning, MessageBoxResult.Cancel) != MessageBoxResult.OK)
        { e.Cancel = true; return; }
        if (!ConfirmDiscardChanges("stänger")) { e.Cancel = true; return; }
        StopRemote();                       // the phone page stops answering with the program
        SavePlacement();
        SaveDockLayout();
        if (_grbl is not null) DisconnectGrbl("Programmet stängs.");
        MirrorOnClose();
    }
    private enum Workspace { Design, Cam, Machine }
    private Workspace _workspace = Workspace.Design;

    private void DesignWorkspace_Click(object sender, RoutedEventArgs e) => SetWorkspace(Workspace.Design);
    private void CamWorkspace_Click(object sender, RoutedEventArgs e) => SetWorkspace(Workspace.Cam);
    private void MachineWorkspace_Click(object sender, RoutedEventArgs e) => SetWorkspace(Workspace.Machine);

    /// <summary>
    /// The one place that switches workspace: view (material or machine table), panels and the
    /// highlighted tab/menu item. Design and CAM show the material; Maskin shows the machine table.
    /// </summary>
    private void SetWorkspace(Workspace ws)
    {
        // Design: draw and place the material. CAM: how each shape is cut, and the job. Maskin: run it.
        // The selected shape is kept between Design and CAM.
        _workspace = ws;
        if (ws == Workspace.Cam) { _polyPoints.Clear(); _tool = Tool.Select; }   // nothing is drawn in CAM
        View3DPanel.CanMoveStock = ws == Workspace.Design;
        if (ws != Workspace.Design) SetStockSelected(false);
        SetMachineView(ws == Workspace.Machine);
        switch (ws)
        {
            case Workspace.Design:
                SetPanelVisible("Machine", false); SetPanelVisible("Job", false); SetPanelVisible("Macros", false);
                SetPanelVisible("Run", false); SetPanelVisible("MachineExtras", false);
                SetPanelVisible("Tools", true); SetPanelVisible("Properties", true);
                SetPanelVisible("Cam", false); SetPanelVisible("CamJob", false);
                StatusText.Text = "Design – rita och placera materialet. Hur formerna fräses väljer du i CAM (F2).";
                break;
            case Workspace.Cam:
                SetPanelVisible("Machine", false); SetPanelVisible("Job", false); SetPanelVisible("Macros", false);
                SetPanelVisible("Run", false); SetPanelVisible("MachineExtras", false);
                SetPanelVisible("Cam", true); SetPanelVisible("CamJob", true);
                SetPanelVisible("Tools", false); SetPanelVisible("Properties", false);
                if (Anchorable("Cam") is { } c) c.IsActive = true;
                StatusText.Text = _selected is null
                    ? "CAM – markera en form och välj till höger hur den ska fräsas. Formerna ritas och flyttas i Design (F1)."
                    : "CAM – välj till höger hur den markerade formen ska fräsas, och klicka Spara CAM.";
                break;
            case Workspace.Machine:
                SetPanelVisible("Tools", false); SetPanelVisible("Cam", false); SetPanelVisible("CamJob", false);
                // The machine control on the right, program, run and the tool tabs under the view.
                // Makron first, so "Probning och mer" is the tab in front in their shared pane.
                SetPanelVisible("Properties", false);  // material, fixtures and Z: Probning och mer → Material och fastspänningar…
                SetPanelVisible("Macros", true); SetPanelVisible("MachineExtras", true);
                SetPanelVisible("Machine", true); SetPanelVisible("Job", true); SetPanelVisible("Run", true);
                RefreshMacroList();
                RefreshJobHistory();
                StatusText.Text = "Maskin – anslut, nolla, jogga och kör.";
                break;
        }
        MarkWorkspace();
    }

    /// <summary>In CAM the drawing is only looked at and selected: true (with a hint) when a command would change it.</summary>
    private bool DrawingLocked()
    {
        if (_workspace != Workspace.Cam) return false;
        StatusText.Text = "Formerna ändras i Design – tryck F1.";
        return true;
    }

    private void MarkWorkspace()
    {
        if (DesignTab is null) return;
        DrawMenu.IsEnabled = ObjectMenu.IsEnabled = _workspace != Workspace.Cam;
        // The properties panel shows what belongs to the workspace.
        bool machine = _workspace == Workspace.Machine;
        DesignSections.Visibility = machine ? Visibility.Collapsed : Visibility.Visible;
        StockPlacementExpander.Visibility = machine ? Visibility.Collapsed : Visibility.Visible;   // the material is moved in Design only
        MachineSections.Visibility = machine ? Visibility.Visible : Visibility.Collapsed;
        if (Anchorable("Properties") is { } properties) properties.Title = machine ? "Maskinbord" : "Egenskaper";
        DesignTab.Tag = _workspace == Workspace.Design ? "Active" : null;
        CamTab.Tag = _workspace == Workspace.Cam ? "Active" : null;
        MachineTab.Tag = _workspace == Workspace.Machine ? "Active" : null;
        DesignMenuItem.IsChecked = _workspace == Workspace.Design;
        CamMenuItem.IsChecked = _workspace == Workspace.Cam;
        MachineMenuItem.IsChecked = _workspace == Workspace.Machine;
    }
    private void SaveAs_Click(object sender, RoutedEventArgs e)
    {
        var previous = _path;
        _path = null;
        Save_Click(sender, e);
        if (_path is null) _path = previous;
    }
    private void Exit_Click(object sender, RoutedEventArgs e) => Close();
    private LogViewerWindow? _logViewer;

    private void ShowLogs_Click(object sender, RoutedEventArgs e)
    {
        if (_logViewer is { IsLoaded: true }) { _logViewer.Activate(); return; }
        _logViewer = new LogViewerWindow { Owner = this };
        _logViewer.Show();
    }

    private ManualWindow? _manual;
    /// <summary>Hjälp → Manual… (Shift+F1): one manual window; a second click brings it to the front.</summary>
    private void Manual_Click(object sender, RoutedEventArgs e)
    {
        if (_manual is { IsLoaded: true }) { _manual.Activate(); return; }
        _manual = new ManualWindow { Owner = this };
        _manual.Closed += (_, _) => _manual = null;
        _manual.Show();
    }
    private void About_Click(object sender, RoutedEventArgs e)
        => AppDialog.Show(this, AppTitle + "\n\n2D-CAD, DXF/SVG-import, kontur- och fickfräsning med automatisk CAM-kontroll, 3D-vy, G-code för GRBL 1.1 och maskinstyrning (jogg, nollning, inställningar, konsol).\n\nInte testad mot riktig maskin ännu.", "Om CNC Studio", MessageBoxButton.OK, MessageBoxImage.Information);

    private void Window_KeyDown(object sender, KeyEventArgs e)
    {
        // Start view: only Ctrl+N and Ctrl+O – nothing may act on the hidden empty document behind it.
        if (StartScreenVisible)
        {
            if (Keyboard.Modifiers == ModifierKeys.Control && e.Key == Key.N) { New_Click(this, new RoutedEventArgs()); e.Handled = true; }
            else if (Keyboard.Modifiers == ModifierKeys.Control && e.Key == Key.O) { Open_Click(this, new RoutedEventArgs()); e.Handled = true; }
            return;
        }
        // Workspace shortcuts work everywhere, also while typing in a field.
        if (e.Key == Key.F1 && Keyboard.Modifiers == ModifierKeys.Shift) { Manual_Click(this, new RoutedEventArgs()); e.Handled = true; return; }
        if (e.Key == Key.F1) { SetWorkspace(Workspace.Design); e.Handled = true; return; }
        if (e.Key == Key.F2) { SetWorkspace(Workspace.Cam); e.Handled = true; return; }
        if (e.Key == Key.F3) { SetWorkspace(Workspace.Machine); e.Handled = true; return; }
        if (e.Key == Key.F4) { Set3D(!_show3D); e.Handled = true; return; }
        if (Keyboard.FocusedElement is TextBox) return;
        if (_fixtureDrawing && e.Key == Key.Escape)
        { SetFixtureDrawing(false); _machineDragStart = null;
          if (MachineCanvas.IsMouseCaptured) MachineCanvas.ReleaseMouseCapture(); RenderMachine();
          StatusText.Text = "Fastspänningsritning avbruten."; e.Handled = true; return; }
        if (_polyPoints.Count > 0 && e.Key == Key.Enter)
        { FinishPolyline(true); e.Handled = true; return; }
        if (_polyPoints.Count > 0 && e.Key == Key.Escape)
        { _polyPoints.Clear(); Render(); StatusText.Text = "Polylinje avbruten."; e.Handled = true; return; }
        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Control) && Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) && e.Key == Key.S)
        { SaveAs_Click(sender, new RoutedEventArgs()); e.Handled = true; return; }
        if (Keyboard.Modifiers == ModifierKeys.Control && e.Key == Key.S)
        { Save_Click(sender, new RoutedEventArgs()); e.Handled = true; return; }
        if (Keyboard.Modifiers == ModifierKeys.Control && e.Key == Key.E)
        { ExportGCode_Click(sender, new RoutedEventArgs()); e.Handled = true; return; }
        if (Keyboard.Modifiers == ModifierKeys.Control && e.Key == Key.I)
        { ImportVector_Click(sender, new RoutedEventArgs()); e.Handled = true; return; }
        if (Keyboard.Modifiers == ModifierKeys.Control && e.Key == Key.O)
        { Open_Click(sender, new RoutedEventArgs()); e.Handled = true; return; }
        if (Keyboard.Modifiers == ModifierKeys.Control && e.Key == Key.N)
        { New_Click(sender, new RoutedEventArgs()); e.Handled = true; return; }
        if (Keyboard.Modifiers == ModifierKeys.Control && e.Key == Key.A)
        { SelectAll_Click(sender, new RoutedEventArgs()); e.Handled = true; return; }
        if (Keyboard.Modifiers == ModifierKeys.Control && e.Key == Key.G)
        { Group_Click(sender, new RoutedEventArgs()); e.Handled = true; return; }
        if (Keyboard.Modifiers == (ModifierKeys.Control | ModifierKeys.Shift) && e.Key == Key.G)
        { Ungroup_Click(sender, new RoutedEventArgs()); e.Handled = true; return; }
        if (e.Key == Key.R && (Keyboard.Modifiers == ModifierKeys.Control || Keyboard.Modifiers == (ModifierKeys.Control | ModifierKeys.Shift)) && _selection.Count > 0)
        { RotateSelection(clockwise: !Keyboard.Modifiers.HasFlag(ModifierKeys.Shift)); e.Handled = true; return; }
        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Control) && e.Key == Key.Z)
        { Undo_Click(sender, new RoutedEventArgs()); e.Handled = true; }
        else if (Keyboard.Modifiers.HasFlag(ModifierKeys.Control) && e.Key == Key.Y)
        { Redo_Click(sender, new RoutedEventArgs()); e.Handled = true; }
        else if (e.Key == Key.Delete) { Delete_Click(sender, new RoutedEventArgs()); e.Handled = true; }
        else if (e.Key == Key.D && Keyboard.Modifiers.HasFlag(ModifierKeys.Control))
        { Duplicate_Click(sender, new RoutedEventArgs()); e.Handled = true; }
        else if (e.Key == Key.F) { FitToMaterial(); e.Handled = true; }
        else if (e.Key == Key.Escape)
        { _polyPoints.Clear(); _selected = null; _selection.Clear(); _selectionOrder.Clear(); _tool = Tool.Select; _start = null; _moving = false; _marqueeActive = false;
          _resizing = false; _activeHandle = null; if (DesignCanvas.IsMouseCaptured) DesignCanvas.ReleaseMouseCapture();
          Render(); e.Handled = true; }
    }
    private static double Snap(double n) => Math.Round(n, 0);
    private Point SnapPoint(Point point)
    {
        if (!_snapEnabled) return point;
        var threshold = 9 / _zoom;
        Point? closest = null;
        var best = threshold * threshold;
        void Candidate(double x, double y)
        {
            var d = (point.X - x) * (point.X - x) + (point.Y - y) * (point.Y - y);
            if (d < best) { best = d; closest = new Point(x, y); }
        }
        foreach (var shape in _document.Shapes)
        {
            if (shape.Kind == ShapeKind.VectorPath)
            {
                foreach (var contour in shape.Contours)
                    foreach (var p in contour.Points)
                        Candidate(shape.X + p.X * shape.Width, shape.Y + p.Y * shape.Height);
            }
            else
            {
                Candidate(shape.X, shape.Y);
                Candidate(shape.X + shape.Width, shape.Y);
                Candidate(shape.X, shape.Y + shape.Height);
                Candidate(shape.X + shape.Width, shape.Y + shape.Height);
            }
        }
        if (_polyPoints.Count > 0) Candidate(_polyPoints[0].X, _polyPoints[0].Y);
        return closest ?? new Point(Snap(point.X), Snap(point.Y));
    }
    private void PolylineTool_Click(object sender, RoutedEventArgs e)
    { _polyPoints.Clear(); _tool = Tool.Polyline; Render(); StatusText.Text = "Polylinje: klicka punkter, Enter = sluten, högerklick = öppen, Esc = avbryt. Shift+klick på objekt = ny punkt."; }
    private bool? _rightPanelsForSelection;

    /// <summary>
    /// Egenskaper and Fräsning share the right column: with nothing selected Egenskaper (project and material) gets
    /// most of it, with a shape selected Fräsning does. Only when that changes – a size the user drags stays until then.
    /// </summary>
    private void BalanceRightPanels(bool selected)
    {
        if (_rightPanelsForSelection == selected) return;
        _rightPanelsForSelection = selected;
        if (Anchorable("Properties")?.Parent is AvalonDock.Layout.LayoutAnchorablePane props &&
            Anchorable("Cam")?.Parent is AvalonDock.Layout.LayoutAnchorablePane cam && props != cam &&
            props.Parent == cam.Parent)
        {
            props.DockHeight = new GridLength(selected ? 0.8 : 1, GridUnitType.Star);
            cam.DockHeight = new GridLength(selected ? 1.6 : 0.3, GridUnitType.Star);
        }
    }

    /// <summary>A rail button with a menu (Kombinera, Justera): the menu opens beside it on a normal click.</summary>
    private void RailMenu_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { ContextMenu: { } menu } b) return;
        menu.PlacementTarget = b;
        menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Right;
        menu.IsOpen = true;
    }
    private void ClosePolyline_Click(object sender, RoutedEventArgs e) => FinishPolyline(true);
    private void ToggleSnap_Click(object sender, RoutedEventArgs e)
    { _snapEnabled = !_snapEnabled; SnapButton.Content = _snapEnabled ? "Snap på" : "Snap av"; StatusText.Text = _snapEnabled ? "Snappning till hörn, ändpunkter och 1 mm-rutnät." : "Snappning avstängd."; }
    private void FinishPolyline(bool closed)
    {
        if (_polyPoints.Count < (closed ? 3 : 2))
        { StatusText.Text = closed ? "Sluten polylinje kräver minst tre punkter." : "Öppen polylinje kräver minst två punkter."; return; }
        var pts = _polyPoints.ToList();
        if (pts.Count > 1 && (pts[0] - pts[^1]).Length < 0.00001) pts.RemoveAt(pts.Count - 1);
        if (pts.Count < (closed ? 3 : 2)) { StatusText.Text = "För få olika punkter."; return; }
        var minX = pts.Min(pt => pt.X); var minY = pts.Min(pt => pt.Y);
        var maxX = pts.Max(pt => pt.X); var maxY = pts.Max(pt => pt.Y);
        var width = Math.Max(maxX - minX, 0.001); var height = Math.Max(maxY - minY, 0.001);
        var shape = new DesignShape { Kind = ShapeKind.VectorPath, X = minX, Y = minY,
            Width = width, Height = height,
            Contours = new List<VectorContour> { new() { Closed = closed,
                Points = pts.Select(pt => new VectorPoint((pt.X - minX)/width, (pt.Y-minY)/height)).ToList() } } };
        RememberChange();
        _document.Shapes.Add(shape);
        _polyPoints.Clear(); _selection.Clear(); _selectionOrder.Clear();
        _selection.Add(shape); _selectionOrder.Add(shape.Id); _selected = shape;
        _tool = Tool.Select; Render();
        StatusText.Text = closed ? "Sluten polylinje skapad." : "Öppen polylinje skapad (inte fräsbar som yta).";
    }
    private void Canvas_RightDown(object sender, MouseButtonEventArgs e)
    {
        if (TabContextMenu((e.OriginalSource as FrameworkElement)?.Tag, e.GetPosition(DesignCanvas))) { e.Handled = true; return; }
        if (_tool == Tool.Polyline && _polyPoints.Count > 0) { FinishPolyline(false); e.Handled = true; return; }
        if (ShapeContextMenu((e.OriginalSource as FrameworkElement)?.Tag)) e.Handled = true;
    }
    private static bool SegmentsIntersect(Point a, Point b, Point c, Point d)
    {
        static double Cross(Point p, Point q, Point r)
            => (q.X-p.X)*(r.Y-p.Y) - (q.Y-p.Y)*(r.X-p.X);
        var ab1 = Cross(a,b,c); var ab2 = Cross(a,b,d);
        var cd1 = Cross(c,d,a); var cd2 = Cross(c,d,b);
        return ab1 * ab2 < -1e-10 && cd1 * cd2 < -1e-10;
    }
    private static int CountSelfIntersections(DesignShape shape, VectorContour contour)
    {
        var pts = contour.Points.Select(v => new Point(shape.X + v.X * shape.Width, shape.Y + v.Y * shape.Height)).ToList();
        var n = contour.Closed ? pts.Count : pts.Count - 1;
        int count = 0;
        for (int i = 0; i < n; i++)
        for (int j = i + 2; j < n; j++)
        {
            if (contour.Closed && i == 0 && j == n-1) continue;
            if (SegmentsIntersect(pts[i], pts[(i+1)%pts.Count], pts[j], pts[(j+1)%pts.Count])) count++;
        }
        return count;
    }
    private void VectorCheck_Click(object sender, RoutedEventArgs e)
    {
        var open = _document.Shapes.SelectMany(sh => sh.Kind == ShapeKind.VectorPath
            ? sh.Contours.Where(c => !c.Closed).Select(c => (sh, c))
            : Enumerable.Empty<(DesignShape sh, VectorContour c)>()).ToList();
        var invalid = _document.Shapes.Where(sh => sh.Width <= 0 || sh.Height <= 0 ||
            (sh.Kind == ShapeKind.VectorPath && sh.Contours.Any(c => c.Points.Count < (c.Closed ? 3 : 2)))).ToList();
        var duplicates = 0; var intersections = 0;
        foreach (var sh in _document.Shapes.Where(s => s.Kind == ShapeKind.VectorPath))
            foreach (var c in sh.Contours) intersections += CountSelfIntersections(sh, c);
        for (int i = 0; i < _document.Shapes.Count; i++)
            for (int j = i + 1; j < _document.Shapes.Count; j++)
            {
                var a = _document.Shapes[i]; var b = _document.Shapes[j];
                if (a.Kind == b.Kind && Math.Abs(a.X-b.X)<.001 && Math.Abs(a.Y-b.Y)<.001 &&
                    Math.Abs(a.Width-b.Width)<.001 && Math.Abs(a.Height-b.Height)<.001 &&
                    (a.Kind != ShapeKind.VectorPath || JsonSerializer.Serialize(a.Contours)==JsonSerializer.Serialize(b.Contours)))
                    duplicates++;
            }
        var nearGap = open.Where(x => x.c.Points.Count >= 3 &&
            (new Point(x.sh.X + x.c.Points[0].X*x.sh.Width, x.sh.Y + x.c.Points[0].Y*x.sh.Height) -
             new Point(x.sh.X + x.c.Points[^1].X*x.sh.Width, x.sh.Y + x.c.Points[^1].Y*x.sh.Height)).Length <= .5).ToList();
        var report = $"Objekt: {_document.Shapes.Count}\nÖppna konturer: {open.Count}\nGlapp under 0,5 mm (möjligt att sluta): {nearGap.Count}\nOgiltiga objekt: {invalid.Count}\nMöjliga dubletter: {duplicates}\nSjälvskärningar (linjesegment): {intersections}\n\n" +
            "Kontrollen gör inte en fullständig CAD-topologianalys.";
        if (nearGap.Count > 0)
        {
            var response = AppDialog.Show(this, report + "\n\nVill du sluta de små glappen? Ändringen kan ångras med Ctrl+Z.",
                "Vektorkontroll", MessageBoxButton.YesNo, MessageBoxImage.Question);
            if (response == MessageBoxResult.Yes)
            {
                RememberChange();
                foreach (var (_, contour) in nearGap)
                {
                    contour.Closed = true;
                    // Remove near-duplicate last vertex to avoid a tiny closing edge.
                    if (contour.Points.Count > 3) contour.Points.RemoveAt(contour.Points.Count-1);
                }
                Render(); StatusText.Text = $"Slöt {nearGap.Count} konturer (ångra: Ctrl+Z).";
            }
        }
        else AppDialog.Show(this, report, "Vektorkontroll", MessageBoxButton.OK,
            invalid.Count > 0 || intersections > 0 ? MessageBoxImage.Warning : MessageBoxImage.Information);
    }
    private static string F(double n) => n.ToString("0.###", CultureInfo.InvariantCulture);
    private static bool Parse(TextBox box, out double result) => double.TryParse(box.Text.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out result) && double.IsFinite(result);
    /// <summary>Shows a problem; with <paramref name="focus"/> the field is focused and selected afterwards.</summary>
    private void Error(string message, Control? focus = null)
    {
        AppDialog.Show(this, message, "CNC Studio", MessageBoxButton.OK, MessageBoxImage.Warning);
        if (focus is null) return;
        focus.Focus(); Keyboard.Focus(focus);
        if (focus is TextBox box) box.SelectAll();
    }
    // Visually synchronize the tool palette with the actual interaction mode.
    // This is called after automatic return to Select as well as menu/tool clicks.
    private void UpdateToolButtonStates()
    {
        SetToolButtonState(SelectToolButton, _tool == Tool.Select);
        // Crosshair while a drawing tool is armed, so it is clear the next drag draws.
        UpdateStockCursor();
        SetToolButtonState(RectangleToolButton, _tool == Tool.Rectangle);
        SetToolButtonState(EllipseToolButton, _tool == Tool.Ellipse);
        SetToolButtonState(PolylineToolButton, _tool == Tool.Polyline);
    }

    private static void SetToolButtonState(Button button, bool active)
    {
        button.Background = new SolidColorBrush(active
            ? Color.FromRgb(20, 106, 169)
            : Color.FromRgb(49, 66, 85));
        button.Foreground = Brushes.White;
        button.BorderBrush = new SolidColorBrush(active
            ? Color.FromRgb(153, 215, 255)
            : Color.FromRgb(72, 92, 112));
        button.BorderThickness = active ? new Thickness(2) : new Thickness(1);
        button.FontWeight = active ? FontWeights.Bold : FontWeights.Normal;
        button.ToolTip = active ? "Aktivt verktyg" : "Välj verktyg";
    }

    // Grid stroke widths are expressed in physical screen pixels, not model millimetres.
    // Only the visible part of the stock is drawn to keep high-zoom rendering responsive.
    private void RefreshViewportDecorations()
    {
        RefreshRulers();
        if (_machineView) RenderMachine();
        else
        {
            RefreshAdaptiveGrid(); RefreshRulers();
            // Line widths are in screen pixels (n / _zoom): redraw once zooming settles.
            if (Math.Abs(_renderedZoom - _zoom) > 1e-9)
            {
                _zoomRedraw ??= new System.Windows.Threading.DispatcherTimer(
                    TimeSpan.FromMilliseconds(80), System.Windows.Threading.DispatcherPriority.Background,
                    (_, _) => { _zoomRedraw!.Stop(); if (!_moving && !_resizing && !_drawing) Render(); },
                    Dispatcher);
                _zoomRedraw.Stop(); _zoomRedraw.Start();
            }
        }
    }

    private double _renderedZoom = double.NaN;
    private System.Windows.Threading.DispatcherTimer? _zoomRedraw;

    private static double GridStep(double zoom) => zoom >= 1.5 ? 1 :
        zoom >= 0.75 ? 5 : zoom >= 0.3 ? 10 : 50;

    private static bool AtMultiple(double coordinate, double step)
        => Math.Abs(coordinate / step - Math.Round(coordinate / step)) < 0.00001;

    private Point? _stockDragStart;
    private Point _stockDragOriginal, _stockDragOffset;
    private readonly Canvas _designTableLayer = new() { IsHitTestVisible = false };
    private (double X, double Y, double W, double H, double Zoom, double Step)? _designTableCache;

    /// <summary>The machine table drawn behind the material in the design view: placed so the material sits
    /// where it is on the table (Stock.X/Y), with the table's 10/50/100 mm grid.</summary>
    private void AddDesignTable()
    {
        double w = _document.Machine.WorkWidthMm, h = _document.Machine.WorkLengthMm;
        double ox = -_document.Stock.X, oy = -_document.Stock.Y, step = Math.Max(GridStep(_zoom), 10);
        var key = (ox, oy, w, h, _zoom, step);
        if (_designTableCache != key)
        {
            _designTableCache = key;
            _designTableLayer.Children.Clear();
            _designTableLayer.Width = w; _designTableLayer.Height = h;
            Canvas.SetLeft(_designTableLayer, ox); Canvas.SetTop(_designTableLayer, oy);
            _designTableLayer.Children.Add(new Rectangle { Width = w, Height = h, Fill = CanvasTheme.MachineBed });
            var c = CanvasTheme.GridColor;
            Brush GridBrush(double v) => new SolidColorBrush(Color.FromArgb(
                AtMultiple(v, 100) ? (byte)75 : AtMultiple(v, 50) ? (byte)45 : (byte)18, c.R, c.G, c.B));
            for (double x = 0; x <= w && x / step < 3000; x += step)
                _designTableLayer.Children.Add(new Line { X1 = x, Y1 = 0, X2 = x, Y2 = h, Stroke = GridBrush(x), StrokeThickness = 0.8 / _zoom });
            for (double y = 0; y <= h && y / step < 3000; y += step)
                _designTableLayer.Children.Add(new Line { X1 = 0, Y1 = y, X2 = w, Y2 = y, Stroke = GridBrush(y), StrokeThickness = 0.8 / _zoom });
            _designTableLayer.Children.Add(new Rectangle { Width = w, Height = h, Stroke = CanvasTheme.MachineBedEdge, StrokeThickness = 1.2 / _zoom });
        }
        DesignCanvas.Children.Add(_designTableLayer);
    }

    private void RefreshAdaptiveGrid()
    {
        var key = (_zoom, DesignOffset.X, DesignOffset.Y, Viewport.ActualWidth,
            Viewport.ActualHeight, DesignArea.W, DesignArea.H);
        if (_gridCache.HasValue && _gridCache.Value == key) return;
        _gridCache = key;
        _gridLayer.Children.Clear();
        _gridLayer.Width = DesignArea.W;
        _gridLayer.Height = DesignArea.H;
        if (Viewport.ActualWidth <= 0 || Viewport.ActualHeight <= 0 || _zoom <= 0) return;

        double step = GridStep(_zoom);
        double minX = Math.Max(0, -DesignOffset.X / _zoom);
        double maxX = Math.Min(DesignArea.W, (Viewport.ActualWidth - DesignOffset.X) / _zoom);
        double minY = Math.Max(0, -DesignOffset.Y / _zoom);
        double maxY = Math.Min(DesignArea.H, (Viewport.ActualHeight - DesignOffset.Y) / _zoom);
        if (maxX < minX || maxY < minY) return;

        // Constant 0.45-1.15px grid strokes regardless of zoom. Fine 1mm lines
        // are deliberately faint; every 10/50mm receives stronger emphasis.
        void AddGridLine(double v, bool vertical)
        {
            bool major50 = AtMultiple(v, 50);
            bool major10 = AtMultiple(v, 10);
            byte alpha = major50 ? (byte)70 : major10 ? (byte)42 : (byte)18;
            double stroke = (major50 ? 1.0 : major10 ? 0.8 : 0.6) / _zoom;
            var line = vertical
                ? new Line { X1 = v, X2 = v, Y1 = 0, Y2 = DesignArea.H }
                : new Line { X1 = 0, X2 = DesignArea.W, Y1 = v, Y2 = v };
            var c = CanvasTheme.GridColor;
            line.Stroke = new SolidColorBrush(Color.FromArgb(alpha, c.R, c.G, c.B));
            line.StrokeThickness = stroke;
            line.IsHitTestVisible = false;
            _gridLayer.Children.Add(line);
        }
        for (double x = Math.Ceiling(minX / step) * step; x <= maxX + .00001; x += step)
            AddGridLine(x, true);
        for (double y = Math.Ceiling(minY / step) * step; y <= maxY + .00001; y += step)
            AddGridLine(y, false);
    }

    private static double ChooseRulerLabelStep(double zoom)
    {
        // Labels should remain readable at any zoom level (at least ~55 pixels apart).
        foreach (var step in new double[] { 1, 2, 5, 10, 20, 25, 50, 100, 200, 250, 500, 1000, 2000, 5000 })
            if (step * zoom >= 55) return step;
        return 10000;
    }

    /// <summary>
    /// The rulers along the top and left edge of the 2D view, over the whole visible area (not only the material).
    /// Design: work coordinates – 0 at the material's zero point (X0 Y0 of the program), Y growing backwards as in
    /// the G-code. Maskin: the table measured from the home corner, as the fields under Material på bordet.
    /// A ruler value v maps to a canvas coordinate c by c = (v − b) / a (a = ±1).
    /// </summary>
    private void RefreshRulers()
    {
        if (TopRuler is null || LeftRuler is null) return;
        double ax, bx, ay, by;
        if (_machineView)
        {
            double w = _document.Machine.WorkWidthMm, l = _document.Machine.WorkLengthMm;
            (ax, bx) = OriginLeft ? (1.0, 0.0) : (-1.0, w);
            (ay, by) = OriginFront ? (-1.0, l) : (1.0, 0.0);
        }
        else
        {
            var (wx0, wy0) = _document.HasMaterial ? _document.ToWork(0, 0) : (0, _document.Machine.WorkLengthMm);
            (ax, bx) = (1.0, wx0);
            (ay, by) = (-1.0, wy0);
        }
        var key = (_zoom, DesignOffset.X, DesignOffset.Y, Viewport.ActualWidth, Viewport.ActualHeight, _machineView ? 1.0 : 0.0, bx + 1000 * ax, by + 1000 * ay);
        if (_rulerCache.HasValue && _rulerCache.Value == key) return;
        _rulerCache = key;
        TopRuler.Children.Clear();
        LeftRuler.Children.Clear();
        if (Viewport.ActualWidth <= 0 || Viewport.ActualHeight <= 0 || _zoom <= 0) return;

        double labelStep = ChooseRulerLabelStep(_zoom);
        double tickStep = GridStep(_zoom);
        var tickBrush = new SolidColorBrush(Color.FromRgb(158, 183, 209));
        var labelBrush = new SolidColorBrush(Color.FromRgb(224, 235, 247));
        var zeroBrush = new SolidColorBrush(Color.FromRgb(0x6F, 0xB6, 0xFF));

        // The visible canvas range, then the same range in ruler values.
        double c0x = -DesignOffset.X / _zoom, c1x = (Viewport.ActualWidth - DesignOffset.X) / _zoom;
        double c0y = -DesignOffset.Y / _zoom, c1y = (Viewport.ActualHeight - DesignOffset.Y) / _zoom;
        double v0x = Math.Min(ax * c0x + bx, ax * c1x + bx), v1x = Math.Max(ax * c0x + bx, ax * c1x + bx);
        double v0y = Math.Min(ay * c0y + by, ay * c1y + by), v1y = Math.Max(ay * c0y + by, ay * c1y + by);
        if ((v1x - v0x) / tickStep > 4000 || (v1y - v0y) / tickStep > 4000) return;

        for (double v = Math.Ceiling(v0x / tickStep) * tickStep; v <= v1x + .00001; v += tickStep)
        {
            double pixel = DesignOffset.X + (v - bx) / ax * _zoom;
            bool labeled = AtMultiple(v, labelStep), zero = Math.Abs(v) < 1e-6;
            TopRuler.Children.Add(new Line { X1 = pixel, X2 = pixel, Y1 = zero ? 4 : labeled ? 13 : 21, Y2 = 29,
                Stroke = zero ? zeroBrush : tickBrush, StrokeThickness = zero ? 2 : 1, IsHitTestVisible = false });
            if (!labeled || pixel < 36 || pixel > Viewport.ActualWidth - 24) continue;
            var text = new TextBlock { Text = (v == 0 ? 0 : v).ToString("0.##", CultureInfo.CurrentCulture),
                Foreground = zero ? zeroBrush : labelBrush, FontSize = 10, FontWeight = zero ? FontWeights.Bold : FontWeights.Normal, IsHitTestVisible = false };
            Canvas.SetLeft(text, pixel + 3);
            Canvas.SetTop(text, 0);
            TopRuler.Children.Add(text);
        }
        for (double v = Math.Ceiling(v0y / tickStep) * tickStep; v <= v1y + .00001; v += tickStep)
        {
            double pixel = DesignOffset.Y + (v - by) / ay * _zoom;
            bool labeled = AtMultiple(v, labelStep), zero = Math.Abs(v) < 1e-6;
            LeftRuler.Children.Add(new Line { X1 = zero ? 4 : labeled ? 14 : 27, X2 = 37, Y1 = pixel, Y2 = pixel,
                Stroke = zero ? zeroBrush : tickBrush, StrokeThickness = zero ? 2 : 1, IsHitTestVisible = false });
            if (!labeled || pixel < 30 || pixel > Viewport.ActualHeight - 16) continue;
            var text = new TextBlock { Text = (v == 0 ? 0 : v).ToString("0.##", CultureInfo.CurrentCulture),
                Foreground = zero ? zeroBrush : labelBrush, FontSize = 10, FontWeight = zero ? FontWeights.Bold : FontWeights.Normal, IsHitTestVisible = false,
                RenderTransform = new RotateTransform(-90) };
            Canvas.SetLeft(text, 3);
            Canvas.SetTop(text, pixel + 8);
            LeftRuler.Children.Add(text);
        }
    }

    private void Render()
    {
        // Events can fire while the window is still being built (a checkbox's IsChecked in the XAML):
        // nothing is drawn until every part exists.
        if (!IsInitialized || SelectedLabel is null) return;
        if (_stockSelected && (_selection.Count > 0 || !_document.HasMaterial || _workspace != Workspace.Design)) SetStockSelected(false);
        // Toolpaths are not recalculated while a shape is being moved, resized or drawn;
        // the review runs again (from cache where possible) when the gesture ends.
        bool geometryGesture = _moving || _resizing || _drawing;
        if (!geometryGesture) { RefreshCamReport(); Update3D(); }
        // Never redraw the hidden machine view during CAD pointer movement.
        if (_machineView && MachineCanvas is not null) RenderMachine(refreshCam: false);
        UpdateToolButtonStates();
        _renderedZoom = _zoom;
        var (areaW, areaH) = DesignArea;
        DesignCanvas.Width = areaW;
        DesignCanvas.Height = areaH;
        DesignCanvas.Children.Clear();
        if (_document.HasMaterial)
        {
            // The machine table around the material (as in the 3D view), the material a solid block on it.
            // Dölj materialet i vyn: only a dashed edge, so the toolpaths under it show.
            DesignCanvas.Background = _hideStockInView ? CanvasTheme.Stock : CanvasTheme.DesignStock;
            AddDesignTable();
            DesignCanvas.Children.Add(new Rectangle { Width = _document.MaterialWidth, Height = _document.MaterialHeight,
                Fill = _hideStockInView ? Brushes.Transparent : CanvasTheme.DesignStock, Stroke = CanvasTheme.DesignStockEdge, StrokeThickness = 1.4 / _zoom,
                StrokeDashArray = _hideStockInView ? new DoubleCollection { 5, 4 } : null, IsHitTestVisible = false });
            if (_stockSelected) AddStockSelection();
        }
        else
        {
            // No material: the work area itself is the table, with the drawing grid.
            DesignCanvas.Background = CanvasTheme.Stock;
            DesignCanvas.Children.Add(_gridLayer);
            RefreshAdaptiveGrid();
        }
        foreach (var s in _document.Shapes)
        {
            Shape element;
            if (s.Kind == ShapeKind.VectorPath)
                element = new System.Windows.Shapes.Path { Data = ShapeGeometry(s) };
            else
            {
                element = s.Kind == ShapeKind.Rectangle ? new Rectangle() : new Ellipse();
                element.Width = s.Width; element.Height = s.Height;
            }
            bool isSelected = _selection.Contains(s);
            element.Stroke = isSelected ? CanvasTheme.SelectedStroke : CanvasTheme.ShapeStroke;
            element.StrokeThickness = (isSelected ? 1.8 : 1.2) / _zoom;
            element.StrokeLineJoin = PenLineJoin.Round;
            element.Fill = _hideStockInView || (s.Kind == ShapeKind.VectorPath && s.Contours.Any(c => !c.Closed))
                ? Brushes.Transparent : isSelected ? CanvasTheme.SelectedFill : CanvasTheme.ShapeFill;
            element.Tag = s;
            if (s.Kind != ShapeKind.VectorPath)
            { Canvas.SetLeft(element, s.X); Canvas.SetTop(element, s.Y); }
            DesignCanvas.Children.Add(element);
            if (s.Model is { } model)
            {
                // A 3D model is shown as its box with its name and depth, and the outline that contours follow.
                var edge = new StreamGeometry { FillRule = FillRule.EvenOdd };
                using (var g = edge.Open())
                    foreach (var path in ModelOutline.Region(s))
                    {
                        g.BeginFigure(new Point(path[0].x, path[0].y), false, true);
                        g.PolyLineTo(path.Skip(1).Select(v => new Point(v.x, v.y)).ToList(), true, false);
                    }
                edge.Freeze();
                DesignCanvas.Children.Add(new System.Windows.Shapes.Path { Data = edge, Stroke = element.Stroke, StrokeThickness = 1.2 / _zoom, IsHitTestVisible = false });
                var label = new TextBlock { Text = $"3D: {model.Name} · {model.DepthMm:0.#} mm", FontSize = 12 / _zoom, Foreground = CanvasTheme.ShapeStroke, IsHitTestVisible = false };
                Canvas.SetLeft(label, s.X + 3 / _zoom); Canvas.SetTop(label, s.Y + 3 / _zoom);
                DesignCanvas.Children.Add(label);
            }
            // All standalone shapes use the same invisible bounding rectangle,
            // regardless of whether their geometry is a rectangle, ellipse or vector path.
            if (_selection.Contains(s) && s.GroupId is null)
            {
                var frame = new Rectangle
                {
                    Width = s.Width, Height = s.Height,
                    Fill = Brushes.Transparent,
                    Stroke = CanvasTheme.SelectionFrame,
                    StrokeThickness = 1 / _zoom,
                    StrokeDashArray = new DoubleCollection { 4, 4 },
                    IsHitTestVisible = false
                };
                Canvas.SetLeft(frame, s.X);
                Canvas.SetTop(frame, s.Y);
                DesignCanvas.Children.Add(frame);

                // Four diagonal and four axis-only resize grips, all a constant
                // on-screen size. Render them after the shape so they take hit priority.
                var halfX = s.X + s.Width / 2;
                var halfY = s.Y + s.Height / 2;
                var grips = new (double X, double Y, string Side, Cursor Pointer)[]
                {
                    (s.X, s.Y, "NW", Cursors.SizeNWSE),
                    (halfX, s.Y, "N", Cursors.SizeNS),
                    (s.X + s.Width, s.Y, "NE", Cursors.SizeNESW),
                    (s.X + s.Width, halfY, "E", Cursors.SizeWE),
                    (s.X + s.Width, s.Y + s.Height, "SE", Cursors.SizeNWSE),
                    (halfX, s.Y + s.Height, "S", Cursors.SizeNS),
                    (s.X, s.Y + s.Height, "SW", Cursors.SizeNESW),
                    (s.X, halfY, "W", Cursors.SizeWE)
                };
                var gripSize = 7 / _zoom;
                if (_workspace == Workspace.Cam) grips = [];      // sizes are changed in Design
                foreach (var grip in grips)
                {
                    var handleElement = new Rectangle
                    {
                        Width = gripSize, Height = gripSize,
                        Fill = CanvasTheme.GripFill,
                        Stroke = CanvasTheme.SelectedStroke,
                        StrokeThickness = 1.2 / _zoom,
                        Tag = new ResizeHandle(s, grip.Side),
                        Cursor = grip.Pointer
                    };
                    Canvas.SetLeft(handleElement, grip.X - gripSize / 2);
                    Canvas.SetTop(handleElement, grip.Y - gripSize / 2);
                    DesignCanvas.Children.Add(handleElement);
                }
            }
        }
        // XY-only CAD/CAM preview. This is not G-code and does not imply valid tabs or safe moves.
        // Generating toolpaths on every MouseMove is prohibitively expensive.
        // Recalculate after MouseUp; transient drags show only their geometry.
        // Design shows only the drawing; the toolpaths belong to CAM (and Maskin, which draws its own).
        if (_showContourPreview && !geometryGesture && _workspace == Workspace.Cam)
            DrawCamResults(DesignCanvas, 0, 0);
        if (!geometryGesture && _document.HasMaterial) DrawWorkZeroMarker(DesignCanvas, 0, 0);
        UpdateCamHealth();
        if (_marqueeActive)
        {
            var box = WindowRect(_marqueeStart, _marqueeEnd);
            var crossing = _marqueeEnd.X < _marqueeStart.X;
            var brush = crossing ? Color.FromRgb(0x6F, 0xB6, 0xFF) : Color.FromRgb(0x3D, 0xD6, 0xF5);
            var outline = new Rectangle
            {
                Width = box.Width, Height = box.Height,
                Fill = new SolidColorBrush(Color.FromArgb(30, brush.R, brush.G, brush.B)),
                Stroke = new SolidColorBrush(brush), StrokeThickness = 1 / _zoom,
                StrokeDashArray = crossing ? new DoubleCollection { 5, 3 } : null,
                IsHitTestVisible = false
            };
            Canvas.SetLeft(outline, box.Left); Canvas.SetTop(outline, box.Top);
            DesignCanvas.Children.Add(outline);
        }
        if (_polyPoints.Count > 0)
        {
            var preview = new Polyline { Stroke = CanvasTheme.DraftStroke, StrokeThickness = 1.4 / _zoom,
                StrokeDashArray = new DoubleCollection { 5, 3 }, IsHitTestVisible = false };
            foreach (var pt in _polyPoints) preview.Points.Add(pt);
            preview.Points.Add(_polyHover);
            DesignCanvas.Children.Add(preview);
            foreach (var pt in _polyPoints)
            {
                var marker = new Ellipse { Width = 6 / _zoom, Height = 6 / _zoom,
                    Fill = CanvasTheme.DraftStroke, IsHitTestVisible = false };
                Canvas.SetLeft(marker, pt.X - marker.Width / 2);
                Canvas.SetTop(marker, pt.Y - marker.Height / 2);
                DesignCanvas.Children.Add(marker);
            }
        }
        // Nothing selected: the object's (empty) fields fold away so project and material show in full.
        if (ObjectExpander is not null) ObjectExpander.IsExpanded = _selected is not null;
        SelectedLabel.Text = _selected is null ? "Inget objekt markerat" :
            _selection.Count > 1 ? $"{_selection.Count} objekt markerade (visar aktivt)" : CamPlanner.Label(_document, _selected);
        XBox.Text = _selected is null ? "" : F(_selected.X);
        YBox.Text = _selected is null ? "" : F(_selected.Y);
        WidthBox.Text = _selected is null ? "" : F(_selected.Width);
        HeightBox.Text = _selected is null ? "" : F(_selected.Height);
        RefreshCamSelection();
        RefreshRulers();
    }
    private static Rect WindowRect(Point a, Point b)
        => new(Math.Min(a.X, b.X), Math.Min(a.Y, b.Y), Math.Abs(a.X - b.X), Math.Abs(a.Y - b.Y));

    private IEnumerable<DesignShape> GroupMembers(DesignShape shape)
        => shape.GroupId is Guid id
            ? _document.Shapes.Where(s => s.GroupId == id)
            : new[] { shape };

    private void SelectShape(DesignShape shape, bool toggle)
    {
        var members = GroupMembers(shape).ToList();
        if (!toggle)
        {
            _selection.Clear(); _selectionOrder.Clear();
            foreach (var member in members) { _selection.Add(member); _selectionOrder.Add(member.Id); }
        }
        else
        {
            var remove = members.All(_selection.Contains);
            foreach (var member in members)
            {
                if (remove) { _selection.Remove(member); _selectionOrder.Remove(member.Id); }
                else if (_selection.Add(member)) _selectionOrder.Add(member.Id);
            }
        }
        _selected = _selection.Contains(shape) ? shape : _document.Shapes.FirstOrDefault(_selection.Contains);
    }

    private bool WindowHits(DesignShape shape, Rect bounds, bool crossing)
    {
        if (bounds.Width < .001 || bounds.Height < .001) return false;
        var geometry = ShapeGeometry(shape);
        if (!crossing)
        {
            // Bounds containment is exact for completely-contained shapes, including curves.
            return bounds.Contains(geometry.Bounds);
        }
        var region = new RectangleGeometry(bounds);
        var filled = shape.Kind != ShapeKind.VectorPath || shape.Contours.Any(c => c.Closed);
        if (filled && geometry.FillContainsWithDetail(region) != IntersectionDetail.Empty) return true;
        var pen = new Pen(Brushes.Black, 0.02);
        return geometry.StrokeContainsWithDetail(pen, region) != IntersectionDetail.Empty;
    }

    private void CommitMarquee()
    {
        var bounds = WindowRect(_marqueeStart, _marqueeEnd);
        if (!_marqueeAdd) { _selection.Clear(); _selectionOrder.Clear(); }
        if (bounds.Width > 1 / _zoom && bounds.Height > 1 / _zoom)
        {
            var crossing = _marqueeEnd.X < _marqueeStart.X;
            // A group counts as one selection unit; any member touched by a crossing window
            // selects the full group. For containment every member must fit in the window.
            var hit = _document.Shapes.Where(s => WindowHits(s, bounds, crossing)).ToHashSet();
            var complete = _document.Shapes.Where(s => s.GroupId is Guid id &&
                _document.Shapes.Where(m => m.GroupId == id).All(hit.Contains)).ToHashSet();
            foreach (var shape in _document.Shapes)
            {
                if (!(shape.GroupId is null ? hit.Contains(shape) :
                      crossing ? _document.Shapes.Any(m => m.GroupId == shape.GroupId && hit.Contains(m)) : complete.Contains(shape)))
                    continue;
                if (_selection.Add(shape)) _selectionOrder.Add(shape.Id);
            }
            StatusText.Text = $"{_selection.Count} objekt markerade ({(crossing ? "korsande" : "inneslutande")} ruta).";
        }
        _selected = _document.Shapes.FirstOrDefault(_selection.Contains);
        _marqueeActive = false;
        // A plain click (no window) on the material selects the material.
        bool click = bounds.Width <= 3 / _zoom && bounds.Height <= 3 / _zoom;
        bool onMaterial = _document.HasMaterial && _marqueeStart.X >= 0 && _marqueeStart.Y >= 0 &&
            _marqueeStart.X <= _document.MaterialWidth && _marqueeStart.Y <= _document.MaterialHeight;
        SetStockSelected(click && onMaterial && _selection.Count == 0 && !_marqueeAdd && _workspace == Workspace.Design);
    }

    private void SelectAll_Click(object sender, RoutedEventArgs e)
    {
        _selection.Clear(); _selectionOrder.Clear();
        foreach (var shape in _document.Shapes) { _selection.Add(shape); _selectionOrder.Add(shape.Id); }
        _selected = _document.Shapes.FirstOrDefault(); Render();
        StatusText.Text = $"Alla {_selection.Count} objekt markerade.";
    }

    private void Group_Click(object sender, RoutedEventArgs e)
    {
        if (DrawingLocked()) return;
        if (_selection.Count < 2) { Error("Markera minst två objekt för att skapa en grupp."); return; }
        RememberChange();
        var id = Guid.NewGuid();
        foreach (var shape in _selection) shape.GroupId = id;
        Render(); StatusText.Text = $"Grupp skapad med {_selection.Count} objekt.";
    }

    private void Ungroup_Click(object sender, RoutedEventArgs e)
    {
        if (DrawingLocked()) return;
        var groups = _selection.Where(s => s.GroupId.HasValue).Select(s => s.GroupId).Distinct().ToHashSet();
        if (groups.Count == 0) { Error("Markera en grupp att dela upp."); return; }
        RememberChange();
        foreach (var shape in _document.Shapes.Where(s => groups.Contains(s.GroupId))) shape.GroupId = null;
        Render(); StatusText.Text = $"{groups.Count} grupp(er) upplösta.";
    }

    private void Canvas_Down(object sender, MouseButtonEventArgs e)
    {
        var p = e.GetPosition(DesignCanvas);
        var sourceTag = (e.OriginalSource as FrameworkElement)?.Tag;
        if (_tool == Tool.Select && BeginTabDrag(sourceTag, p)) { e.Handled = true; return; }
        // The material: a click selects it, and once selected a drag on it (not on a shape) moves it on the table.
        bool onStock = _document.HasMaterial && !_machineView && _tool == Tool.Select && sourceTag is not DesignShape && sourceTag is not ResizeHandle
            && p.X >= 0 && p.Y >= 0 && p.X <= _document.MaterialWidth && p.Y <= _document.MaterialHeight;
        if (sourceTag is DesignShape or ResizeHandle && _stockSelected) SetStockSelected(false);
        if (onStock && _stockSelected && Keyboard.Modifiers == ModifierKeys.None && _document.Stock.Locked)
        { StatusText.Text = "Materialet är låst – avmarkera Lås materialet under Material på bordet för att flytta det."; e.Handled = true; return; }
        if (onStock && _stockSelected && Keyboard.Modifiers == ModifierKeys.None)
        {
            _stockDragStart = e.GetPosition(Viewport);
            _stockDragOriginal = new Point(_document.Stock.X, _document.Stock.Y);
            _stockDragOffset = new Point(DesignOffset.X, DesignOffset.Y);
            DesignCanvas.CaptureMouse(); e.Handled = true; return;
        }
        var handle = sourceTag as ResizeHandle;
        var clicked = handle?.Shape ?? sourceTag as DesignShape;
        // An armed drawing tool draws on top of other objects too (a hole inside a rectangle);
        // Ctrl+click still selects the object under the pointer. A resize grip is always a resize.
        bool ctrl = Keyboard.Modifiers.HasFlag(ModifierKeys.Control);
        _drawStartedOn = null;
        if (_tool != Tool.Select && clicked is not null && handle is null && !ctrl)
        { _drawStartedOn = clicked; clicked = null; }
        if (e.ClickCount >= 2 && _tool == Tool.Select && handle is null && clicked?.Text is not null)
        { if (!DrawingLocked()) EditText(clicked); e.Handled = true; return; }
        if (_tool == Tool.Polyline && (clicked is null || Keyboard.Modifiers.HasFlag(ModifierKeys.Shift)))
        {
            var snapped = SnapPoint(p);
            if (_polyPoints.Count >= 3 && (snapped - _polyPoints[0]).Length < 0.00001)
            { FinishPolyline(true); e.Handled = true; return; }
            if (_polyPoints.Count == 0 || (snapped - _polyPoints[^1]).Length > 0.00001)
                _polyPoints.Add(snapped);
            _polyHover = snapped;
            if (e.ClickCount >= 2 && _polyPoints.Count >= 2) FinishPolyline(false);
            else Render();
            e.Handled = true;
            return;
        }
        // Existing objects can always be selected, even if a drawing tool was active.
        // After that click, return to normal selection mode so the next drag on
        // empty canvas creates a selection window without pressing Select first.
        if (clicked is not null && _tool != Tool.Select)
            _tool = Tool.Select;
        // Ctrl/Shift + drag on empty space also selects when a shape tool is armed.
        // An explicit drawing tool otherwise takes precedence until one shape is created.
        var forcedMarquee = clicked is null &&
            (Keyboard.Modifiers.HasFlag(ModifierKeys.Control) ||
             Keyboard.Modifiers.HasFlag(ModifierKeys.Shift));
        _gestureSaved = false;
        _drawing = false;
        if (clicked is not null || _tool == Tool.Select || forcedMarquee)
        {
            var additive = Keyboard.Modifiers.HasFlag(ModifierKeys.Control) || Keyboard.Modifiers.HasFlag(ModifierKeys.Shift);
            if (clicked is null)
            {
                // Dragging empty canvas in Select mode creates a CAD-style selection window.
                // Left-to-right = containment (green), right-to-left = crossing (blue).
                _marqueeActive = true;
                _marqueeStart = p; _marqueeEnd = p; _marqueeAdd = additive;
                if (!additive) { _selection.Clear(); _selected = null; _selectionOrder.Clear(); }
                _moving = false; _resizing = false; _start = null;
            }
            else
            {
                if (handle is null && additive)
                    SelectShape(clicked, true);
                else if (!_selection.Contains(clicked) || handle is not null)
                    SelectShape(clicked, false);
                _resizing = handle is not null && _workspace != Workspace.Cam && _selection.Count == 1 && clicked.GroupId is null;
                _moving = _selected is not null && !_resizing && !additive && handle is null && _workspace != Workspace.Cam;
                _start = additive ? null : p;
                _moveOrigins.Clear();
                foreach (var shape in _selection) _moveOrigins[shape] = new Point(shape.X, shape.Y);
                if (_selected is not null) _original = new Point(_selected.X, _selected.Y);
                _activeHandle = _resizing ? handle : null;
                if (_selected is not null) { _resizeWidth = _selected.Width; _resizeHeight = _selected.Height; }
            }
        }
        else
        {
            _drawing = true;
            RememberChange(); _gestureSaved = true;
            _start = p;
            _selected = new DesignShape { Kind = _tool == Tool.Rectangle ? ShapeKind.Rectangle : ShapeKind.Ellipse, X = Snap(p.X), Y = Snap(p.Y), Width = 1, Height = 1 };
            _document.Shapes.Add(_selected);
            _selection.Clear(); _selection.Add(_selected);
            _selectionOrder.Clear(); _selectionOrder.Add(_selected.Id);
        }
        DesignCanvas.CaptureMouse(); Render();
    }
    private void Canvas_Move(object sender, MouseEventArgs e)
    {
        if (_tabDrag is not null) { MoveTabDrag(e.GetPosition(DesignCanvas)); return; }
        if (_stockDragStart is Point stockStart)
        {
            if (e.LeftButton != MouseButtonState.Pressed) return;
            var now = e.GetPosition(Viewport);
            _document.Stock.X = Clamp(_stockDragOriginal.X + (now.X - stockStart.X) / _zoom, 0,
                Math.Max(0, _document.Machine.WorkWidthMm - _document.MaterialWidth));
            _document.Stock.Y = Clamp(_stockDragOriginal.Y + (now.Y - stockStart.Y) / _zoom, 0,
                Math.Max(0, _document.Machine.WorkLengthMm - _document.MaterialHeight));
            // The table stays where it is on screen; the material (and the view's origin) follows the pointer.
            DesignOffset.X = MachineOffset.X = _stockDragOffset.X + (_document.Stock.X - _stockDragOriginal.X) * _zoom;
            DesignOffset.Y = MachineOffset.Y = _stockDragOffset.Y + (_document.Stock.Y - _stockDragOriginal.Y) * _zoom;
            Canvas.SetLeft(_designTableLayer, -_document.Stock.X); Canvas.SetTop(_designTableLayer, -_document.Stock.Y);
            ShowStockFields(); RefreshRulers();
            return;
        }
        if (_marqueeActive)
        {
            if (e.LeftButton != MouseButtonState.Pressed) return;
            _marqueeEnd = e.GetPosition(DesignCanvas);
            Render(); return;
        }
        if (_tool == Tool.Polyline && _polyPoints.Count > 0 && _start is null)
        {
            _polyHover = SnapPoint(e.GetPosition(DesignCanvas));
            Render(); return;
        }
        if (_start is null || e.LeftButton != MouseButtonState.Pressed || _selected is null) return;
        if (_workspace == Workspace.Cam)
        {
            // A drag on a shape in CAM: say why it stays where it is.
            if ((e.GetPosition(DesignCanvas) - _start.Value).Length > 4 / _zoom) DrawingLocked();
            return;
        }
        var p = e.GetPosition(DesignCanvas);
        if ((_resizing || _moving) && !_gestureSaved)
        {
            // A click that only selects is not a change: the pointer must move a few pixels before the shape follows.
            if ((p - _start.Value).Length < 3 / _zoom) return;
            RememberChange(); _gestureSaved = true;
        }
        if (_resizing && _activeHandle is not null)
        {
            var selected = _activeHandle.Shape;
            var original = _original;
            var right = original.X + _resizeWidth;
            var bottom = original.Y + _resizeHeight;
            var corner = _activeHandle.Corner;
            // Side grips only change one axis. Corner grips change both.
            // Keep the opposite side fixed, prevent inversion and avoid
            // moving outside the material or collapsing to a zero-size shape.
            const double minSize = 0.1;
            var left = corner.Contains('W')
                ? Clamp(Snap(p.X), 0, right - minSize) : original.X;
            var top = corner.Contains('N')
                ? Clamp(Snap(p.Y), 0, bottom - minSize) : original.Y;
            var newRight = corner.Contains('E')
                ? Clamp(Snap(p.X), left + minSize, DesignArea.W) : right;
            var newBottom = corner.Contains('S')
                ? Clamp(Snap(p.Y), top + minSize, DesignArea.H) : bottom;
            selected.X = left;
            selected.Y = top;
            selected.Width = Math.Max(minSize, newRight - left);
            selected.Height = Math.Max(minSize, newBottom - top);
        }
        else if (_moving)
        {
            var dx = Snap(p.X - _start.Value.X);
            var dy = Snap(p.Y - _start.Value.Y);
            // The selection moves as one piece: it stops as a whole when its first shape reaches the edge
            // (clamping each shape on its own pushed a group's parts onto each other).
            if (_moveOrigins.Count > 0)
            {
                // (A shape already past the edge does not throw the others off: the group just cannot go further that way.)
                dx = Math.Max(dx, Math.Min(0, -_moveOrigins.Values.Min(o => o.X)));
                dy = Math.Max(dy, Math.Min(0, -_moveOrigins.Values.Min(o => o.Y)));
            }
            foreach (var (shape, origin) in _moveOrigins)
            {
                shape.X = origin.X + dx;
                shape.Y = origin.Y + dy;
            }
        }
        else if (_drawing)
        {
            _selected.X = Math.Max(0, Snap(Math.Min(_start.Value.X, p.X)));
            _selected.Y = Math.Max(0, Snap(Math.Min(_start.Value.Y, p.Y)));
            _selected.Width = Math.Max(1, Snap(Math.Abs(p.X - _start.Value.X)));
            _selected.Height = Math.Max(1, Snap(Math.Abs(p.Y - _start.Value.Y)));
        }
        Render();
    }
    private void Canvas_Up(object sender, MouseButtonEventArgs e)
    {
        if (EndTabDrag()) { e.Handled = true; return; }
        if (_stockDragStart is not null)
        {
            _stockDragStart = null;
            DesignCanvas.ReleaseMouseCapture();
            double x = _document.Stock.X, y = _document.Stock.Y;
            if (Math.Abs(x - _stockDragOriginal.X) > .001 || Math.Abs(y - _stockDragOriginal.Y) > .001)
            {
                // One undo step: record the position before the drag.
                _document.Stock.X = _stockDragOriginal.X; _document.Stock.Y = _stockDragOriginal.Y;
                RememberChange();
                _document.Stock.X = x; _document.Stock.Y = y;
            }
            _designTableCache = null; ShowStockFields(); Render();
            return;
        }
        if (_marqueeActive)
        {
            _marqueeEnd = e.GetPosition(DesignCanvas);
            CommitMarquee();
            _start = null; _gestureSaved = false;
            DesignCanvas.ReleaseMouseCapture(); Render();
            return;
        }
        if (_drawing)
        {
            if (_start != null && _selected != null && _selected.Width <= 1 && _selected.Height <= 1)
            {
                _document.Shapes.Remove(_selected);
                _selection.Remove(_selected);
                _selectionOrder.Remove(_selected.Id);
                _selected = null;
                StatusText.Text = "Ingen form skapades. Dra på tom yta för att markera objekt.";
                // A plain click (no drag) on an object with a drawing tool armed: select that object.
                if (_drawStartedOn is DesignShape under && _document.Shapes.Contains(under)) SelectShape(under, false);
            }
            else
                StatusText.Text = "Form skapad. Dra på tom yta för områdesmarkering.";
            // Rectangle/Ellipse are one-shot tools. Never leave a drawing tool
            // armed after completing a shape: next empty drag means selection.
            _tool = Tool.Select;
        }
        _moving = false; _drawing = false; _resizing = false; _activeHandle = null; _start = null;
        _gestureSaved = false;
        DesignCanvas.ReleaseMouseCapture(); Render();
    }
    private void SelectTool_Click(object sender, RoutedEventArgs e) { _polyPoints.Clear(); _tool = Tool.Select; UpdateToolButtonStates(); StatusText.Text = "Verktyg: markera/flytta"; }
    private void RectangleTool_Click(object sender, RoutedEventArgs e) { _polyPoints.Clear(); _tool = Tool.Rectangle; UpdateToolButtonStates(); StatusText.Text = "Verktyg: rektangel"; }
    private void EllipseTool_Click(object sender, RoutedEventArgs e) { _polyPoints.Clear(); _tool = Tool.Ellipse; UpdateToolButtonStates(); StatusText.Text = "Verktyg: ellips"; }
    private void Delete_Click(object sender, RoutedEventArgs e)
    {
        if (_selection.Count == 0 || DrawingLocked()) return;
        RememberChange();
        foreach (var shape in _selection)
        { _document.Shapes.Remove(shape); _document.CamOperations.RemoveAll(o => o.ShapeId == shape.Id); }
        _selection.Clear(); _selectionOrder.Clear(); _selected = null; Render();
    }
    private void Duplicate_Click(object sender, RoutedEventArgs e)
    {
        if (_selection.Count == 0 || DrawingLocked()) return;
        RememberChange();
        var duplicatedGroups = new Dictionary<Guid, Guid>();
        var duplicates = _document.Shapes.Where(s => _selection.Contains(s))
            .Select(s => new DesignShape { Kind = s.Kind,
                GroupId = s.GroupId is Guid gid ? (duplicatedGroups.TryGetValue(gid, out var cloned)
                    ? cloned : duplicatedGroups[gid] = Guid.NewGuid()) : null,
                X = s.X + 10, Y = s.Y + 10,
                Width = s.Width, Height = s.Height,
                Contours = s.Contours.Select(c => new VectorContour { Closed = c.Closed,
                    Points = c.Points.Select(p => new VectorPoint(p.X, p.Y)).ToList() }).ToList(),
                Text = s.Text?.Clone(), Model = s.Model }).ToList();
        _document.Shapes.AddRange(duplicates);
        var originals = _document.Shapes.Where(x => _selection.Contains(x)).ToList();
        for (int i = 0; i < Math.Min(originals.Count, duplicates.Count); i++)
        {
            foreach (var op in _document.CamOperations.Where(o => o.ShapeId == originals[i].Id).ToList())
                _document.CamOperations.Add(op.CopyFor(duplicates[i].Id));
        }
        _selection.Clear(); foreach (var item in duplicates) _selection.Add(item);
        _selected = duplicates.FirstOrDefault();
        _selectionOrder.Clear(); _selectionOrder.AddRange(duplicates.Select(d => d.Id)); Render();
    }
    // Commit only the property being edited. This prevents a redraw from overwriting
    // unrelated text boxes, and records exactly one undo step per changed value.
    private void ObjectProperty_LostKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        if (sender is not TextBox field || _selected is null) return;
        CommitObjectProperty(field);
    }

    private void ObjectProperty_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter || sender is not TextBox field) return;
        CommitObjectProperty(field);
        // Advance focus just like Tab after committing the current field.
        field.MoveFocus(new TraversalRequest(FocusNavigationDirection.Next));
        e.Handled = true;
    }

    private void CommitObjectProperty(TextBox field)
    {
        if (_selected is null) return;
        var isPosition = ReferenceEquals(field, XBox) || ReferenceEquals(field, YBox);
        if (!Parse(field, out var value) || value < 0 || (!isPosition && value <= 0))
        {
            field.BorderBrush = Brushes.OrangeRed;
            field.BorderThickness = new Thickness(2);
            StatusText.Text = "Ogiltigt värde. Använd icke-negativa koordinater och positiva mått i mm.";
            return;
        }

        var oldValue = ReferenceEquals(field, XBox) ? _selected.X :
            ReferenceEquals(field, YBox) ? _selected.Y :
            ReferenceEquals(field, WidthBox) ? _selected.Width : _selected.Height;
        field.ClearValue(TextBox.BorderBrushProperty);
        field.ClearValue(TextBox.BorderThicknessProperty);
        if (Math.Abs(value - oldValue) < 0.0000001) return;

        RememberChange();
        if (ReferenceEquals(field, XBox)) _selected.X = value;
        else if (ReferenceEquals(field, YBox)) _selected.Y = value;
        else if (ReferenceEquals(field, WidthBox)) _selected.Width = value;
        else if (ReferenceEquals(field, HeightBox)) _selected.Height = value;
        Render();
        StatusText.Text = "Objektets mått/position uppdaterad. Ångra: Ctrl+Z.";
    }

    private void UpdateShape_Click(object sender, RoutedEventArgs e)
    {
        if (_selected is null) { Error("Markera ett objekt först."); return; }
        if (!Parse(XBox, out var x) || !Parse(YBox, out var y) || !Parse(WidthBox, out var w) || !Parse(HeightBox, out var h) || w <= 0 || h <= 0 || x < 0 || y < 0)
        { Error("Ange giltiga positiva mått och koordinater."); return; }
        RememberChange();
        _selected.X = x; _selected.Y = y; _selected.Width = w; _selected.Height = h; Render();
    }
    private void UpdateMaterial_Click(object sender, RoutedEventArgs e)
    {
        if (!Parse(MaterialWidthBox, out var w) || !Parse(MaterialHeightBox, out var h) || !Parse(MaterialThicknessBox, out var t) || w <= 0 || h <= 0 || t <= 0 || w > 5000 || h > 5000)
        { Error("Ogiltigt materialmått. Bredd och höjd ska vara 1–5000 mm och tjockleken större än 0.", MaterialWidthBox); return; }
        RememberChange();
        bool added = !_document.HasMaterial;
        _document.Name = NameBox.Text;
        _document.MaterialWidth = w; _document.MaterialHeight = h; _document.MaterialThickness = t;
        _document.HasMaterial = true;
        SyncMetadata(); Render(); FitToMaterial();
        if (added) StatusText.Text = $"Material tillagt: {F(w)} × {F(h)} × {F(t)} mm.";
        if (MachineSetupValidation.StockProblem(_document) is string outside)
            StatusText.Text = outside + " Flytta materialet under Maskin → Materialplacering – inga körbanor beräknas så länge.";
    }


    private void ImportVector_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Filter = "Vektorfiler|*.svg;*.dxf|SVG|*.svg|ASCII DXF|*.dxf", Title = "Importera vektorgeometri" };
        if (dialog.ShowDialog(this) != true) return;
        if (_workspace == Workspace.Cam) SetWorkspace(Workspace.Design);      // the imported shapes are placed there
        try
        {
            var result = VectorFileImporter.Read(dialog.FileName);
            var bounds = result.Bounds;
            if (bounds.Width > 5000 || bounds.Height > 5000)
                throw new InvalidDataException("Ritningens storlek överstiger 5000 mm. Kontrollera filens enheter.");
            int opened = result.Shapes.Count(s => s.Contours.Any(c => !c.Closed));
            var message = $"Fil: {System.IO.Path.GetFileName(dialog.FileName)}\n\n" +
                $"Konturer: {result.Shapes.Count}\nÖppna: {opened}\n" +
                $"Mått: {F(bounds.Width)} × {F(bounds.Height)} mm\n\n" +
                result.Notes + "\n\nImportera och placera ritningen med vänster övre hörn 10 × 10 mm på arbetsytan?";
            if (AppDialog.Show(this, message, "Förhandskontroll av vektorimport",
                MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
            // A single undo snapshot covers the entire import. Existing geometry remains unchanged.
            RememberChange();
            double dx = 10 - bounds.X, dy = 10 - bounds.Y;
            foreach (var s in result.Shapes) { s.X += dx; s.Y += dy; _document.Shapes.Add(s); }
            _selection.Clear(); _selectionOrder.Clear();
            foreach (var sh in result.Shapes) { _selection.Add(sh); _selectionOrder.Add(sh.Id); }
            _selected = result.Shapes[0];
            _tool = Tool.Select;
            _polyPoints.Clear();
            Render();
            bool outside = bounds.Width + 10 > _document.MaterialWidth || bounds.Height + 10 > _document.MaterialHeight;
            StatusText.Text = $"Importerat {result.Shapes.Count} konturer från {System.IO.Path.GetFileName(dialog.FileName)}." +
                (outside ? " VARNING: en del av geometrin ligger utanför materialet." : "");
            if (outside) Error("Importen är genomförd, men geometrin ligger delvis utanför materialet. Justera materialstorlek eller placering innan bearbetning.");
        }
        catch (Exception ex) { Error("Importen avbröts: " + ex.Message); }
    }

    private void New_Click(object sender, RoutedEventArgs e)
    { if (!ConfirmDiscardChanges("börjar ett nytt projekt")) return; _polyPoints.Clear(); _undo.Clear(); _redo.Clear(); _document = NewDocument(); _camPlanner.Clear(); View3DPanel?.ResetView(); _selected = null; _selection.Clear(); _selectionOrder.Clear(); _path = null; SyncMetadata(); Render(); FitToMaterial(); HideStartScreen(); MarkSaved(); if (_workspace == Workspace.Cam) SetWorkspace(Workspace.Design); StatusText.Text = "Nytt projekt."; }
    private void SyncMetadata()
    { NameBox.Text = _document.Name;
      bool has = _document.HasMaterial;
      MaterialWidthBox.Text = has ? F(_document.MaterialWidth) : ""; MaterialHeightBox.Text = has ? F(_document.MaterialHeight) : ""; MaterialThicknessBox.Text = has ? F(_document.MaterialThickness) : "";
      MaterialButton.Content = has ? "Uppdatera material" : "Lägg till material";
      NoMaterialText.Visibility = has ? Visibility.Collapsed : Visibility.Visible;
      RefreshMachineSummary();
      ShowStockFields();
      RefreshFixtureFields(); RefreshMotionFields(); SyncWorkZero(); RefreshMaterialPicker(); RefreshLocations(); }
    private void Save_Click(object sender, RoutedEventArgs e)
    {
        // Without material the size fields are empty on purpose: the project is saved with its placeholders.
        double w = _document.MaterialWidth, h = _document.MaterialHeight, t = _document.MaterialThickness;
        if (_document.HasMaterial && (!Parse(MaterialWidthBox, out w) || !Parse(MaterialHeightBox, out h) || !Parse(MaterialThicknessBox, out t) || w <= 0 || h <= 0 || t <= 0 || w > 5000 || h > 5000)) { Error("Kontrollera materialmåtten innan du sparar (bredd och höjd 1–5000 mm, tjocklek större än 0).", MaterialWidthBox); return; }
        if (_document.CamOperations.Any(o => CamValidation.GetError(o, t) is not null))
        { Error("En CAM-operation är inte giltig för aktuell materialtjocklek. Kontrollera CAM-inställningarna."); return; }
        _document.Name = NameBox.Text; _document.MaterialWidth = w; _document.MaterialHeight = h; _document.MaterialThickness = t;
        // Saving the project only needs a valid profile; material outside the work area is shown in CAM instead.
        if ((MachineSetupValidation.ValidateProfile(_document.Machine) ?? MachineSetupValidation.FixtureValues(_document)) is string setupError) { Error(setupError); return; }
        if (_path is null)
        {
            var dialog = new SaveFileDialog { Filter = "CNC Studio-projekt (*.cncstudio.json)|*.cncstudio.json", AddExtension = false,
                FileName = SafeFileName(_document.Name) + ProjectCatalog.Extension, InitialDirectory = ProjectsFolder(), Title = "Spara projekt" };
            if (dialog.ShowDialog(this) != true) return;
            // The name may be typed without the extension (or as .json): always save as .cncstudio.json.
            var path = ProjectCatalog.WithExtension(dialog.FileName);
            if (path != dialog.FileName && File.Exists(path) && MessageBox.Show(this,
                    $"{System.IO.Path.GetFileName(path)} finns redan. Vill du ersätta den?", "Spara projekt",
                    MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return;
            _path = path;
        }
        try { DocumentStorage.Save(_path, _document); MarkSaved(); StatusText.Text = "Sparat: " + _path; }
        catch (Exception ex) { Error("Kunde inte spara: " + ex.Message); }
    }
    private void Open_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Filter = "CNC Studio-projekt|*.cncstudio.json;*.json|Alla filer|*.*", InitialDirectory = ProjectsFolder() };
        if (dialog.ShowDialog(this) != true) return;
        OpenProject(dialog.FileName);
    }

    /// <summary>Opens a project file; true if it was opened (an error is shown otherwise).</summary>
    private bool OpenProject(string path)
    {
        if (!ConfirmDiscardChanges("öppnar ett annat projekt")) return false;
        try { var document = DocumentStorage.Load(path); _document = document; AdoptSavedMachineProfile(); _camPlanner.Clear(); View3DPanel?.ResetView(); _path = path; _selected = null; _selection.Clear(); _selectionOrder.Clear(); _undo.Clear(); _redo.Clear(); _polyPoints.Clear(); SyncMetadata(); Render(); FitToMaterial(); MarkSaved(); StatusText.Text = "Öppnat: " + _path; }
        catch (Exception ex) { Error("Kunde inte öppna: " + ex.Message); return false; }
        HideStartScreen();
        return true;
    }
    private void CamPanel_Click(object sender, RoutedEventArgs e) => SetPanelVisible("Cam", !_camVisible);
    private void RefreshCamSelection()
    {
        if (CamSelectionLabel is null || CamKind is null) return;
        _loadingCam = true;
        try
        {
            // The settings show only for a selected shape; without one, just the hint (the job list is its own panel).
            if (CamSettingsPanel is not null) CamSettingsPanel.Visibility = _selected is null ? Visibility.Collapsed : Visibility.Visible;
            BalanceRightPanels(_selected is not null);
            CamSelectionLabel.Text = _selected is null ? "Markera en form på ritytan för att välja hur den ska fräsas. Alla operationer finns i panelen Jobb under ritytan."
                : _selection.Count > 1 ? $"Markerat: {_selection.Count} objekt – inställningarna gäller {CamPlanner.Label(_document, _selected)}"
                : $"Markerat: {CamPlanner.Label(_document, _selected)} · {_selected.Width:0.###} × {_selected.Height:0.###} mm";
            if (_draftOperation is not null && _draftOperation.ShapeId != _selected?.Id) _draftOperation = null;
            var operation = ActiveOperation();
            // Values being typed stay through a redraw: the fields are read again when another operation is shown.
            if (!_camDirty || _shownOperation != (_selected?.Id, operation?.Id))
            {
                FillCamFields(operation);
                _camDirty = false;
                _shownOperation = (_selected?.Id, operation?.Id);
            }
            RefreshOperationList();
            UpdateCamPanels();
        }
        finally { _loadingCam = false; }
        UpdateCamSummary();
    }
    /// <summary>The Fräsning fields from an operation (null = the defaults for the selected shape).</summary>
    private void FillCamFields(CamOperation? operation)
    {
            CamKind.SelectedIndex = operation is null ? (_selected?.Model is not null ? (int)CamOperationKind.Carve3DRough : 0) : (int)operation.Kind;
            CamDiameter.Text = F(operation?.ToolDiameter ?? 3.175);
            CamVAngle.Text = F(operation?.ToolAngleDeg ?? new CamOperation().ToolAngleDeg);
            CamInlayStart.Text = F(operation?.Kind == CamOperationKind.VCarvePlug ? operation.InlayStartDepthMm : 3);
            CamRoughAllowance.Text = F(operation?.RoughAllowanceMm ?? Carve3DToolpaths.DefaultRoughAllowanceMm);
            CamFinishStepover.Text = F(Math.Round(operation?.Kind == CamOperationKind.Carve3DFinish ? operation.ToolDiameter * operation.StepoverPercent / 100
                : CamSecondPass.DefaultFinishStepoverMm(operation?.ToolDiameter ?? 3.175), 4));
            CamInlayClearance.Text = F(operation?.Kind == CamOperationKind.VCarvePlug ? operation.InlayClearanceMm : 0.05);
            CamDepth.Text = F(operation?.Kind == CamOperationKind.Chamfer ? operation.ChamferWidthMm : operation?.TotalDepth ?? _selected?.Model?.DepthMm ?? 6);
            CamOnionSkin.IsChecked = operation?.OnionSkinMm > 0;
            CamOnionSkinMm.Text = F(operation?.OnionSkinMm > 0 ? operation.OnionSkinMm : 0.3);
            CamPass.Text = F(operation?.DepthPerPass ?? 2);
            CamTabs.IsChecked = operation?.UseTabs ?? true;
            var defaults = new CamOperation();
            CamFeed.Text = F(operation?.FeedRate ?? defaults.FeedRate);
            CamPlunge.Text = F(operation?.PlungeRate ?? defaults.PlungeRate);
            CamRpm.Text = F(operation?.SpindleRpm ?? defaults.SpindleRpm);
            CamTabCount.Text = (operation?.TabCount ?? defaults.TabCount).ToString(CultureInfo.InvariantCulture);
            CamTabWidth.Text = F(operation?.TabWidth ?? defaults.TabWidth);
            CamTabHeight.Text = F(operation?.TabHeight ?? defaults.TabHeight);
            CamStepover.Text = F(operation?.StepoverPercent ?? defaults.StepoverPercent);
            CamRasterAngle.Text = F(operation?.RasterAngleDeg ?? 0);
            CamFaceOverhang.Text = F(operation?.FaceOverhangMm ?? defaults.FaceOverhangMm);
            CamFaceDirection.SelectedIndex = operation?.FaceAlongY == true ? 1 : 0;
            CamFaceCenterReachesLimits.IsChecked = operation?.FaceCenterReachesLimits == true;
            CamDogbones.IsChecked = operation?.Dogbones == true;
            CamModelOnly.IsChecked = operation?.ModelOnly == true;
            CamRestMachining.IsChecked = operation?.RestMachining == true;
            CamPlungeMode.SelectedIndex = (int)(operation?.Plunge ?? defaults.Plunge);
            CamRampAngle.Text = F(operation?.RampAngleDeg ?? defaults.RampAngleDeg);
            CamRampFeed.Text = F(operation?.RampFeedPercent ?? defaults.RampFeedPercent);
            CamDirectionPicker.SelectedIndex = (int)(operation?.Direction ?? defaults.Direction);
            SelectTool(operation?.ToolName);
    }

    /// <summary>Rest machining on: deep rest is taken in steps, so a depth per pass that is the whole depth becomes 1 mm.</summary>
    private void CamRestMachining_Changed(object sender, RoutedEventArgs e)
    {
        if (!_loadingCam && CamRestMachining.IsChecked == true && Parse(CamPass, out var pass) && Parse(CamDepth, out var depth) && pass >= Math.Min(depth, 2) - 1e-9)
            CamPass.Text = F(1);
        CamInput_Changed(sender, e);
    }

    private void CamInput_Changed(object sender, RoutedEventArgs e)
    {
        if (!_loadingCam && IsInitialized) _camDirty = true;
        UpdateCamPanels();
        if (!_loadingCam) UpdateCamSummary();
    }

    /// <summary>Pocket: show stepover, hide tabs (they do not apply). Contour: the opposite.</summary>
    private void UpdateCamPanels()
    {
        // Called while the XAML is still loading (SelectionChanged fires early): wait until every part exists.
        if (CamKind is null || PocketSettingsPanel is null || CamTabs is null || TabSettingsPanel is null ||
            PlungeModePanel is null || CamPassLabel is null || RampAnglePanel is null || RampFeedPanel is null || CamPlungeMode is null) return;
        bool pocket = CamKind.SelectedIndex == (int)CamOperationKind.Pocket;
        bool drill = CamKind.SelectedIndex == (int)CamOperationKind.Drill;
        bool face = CamKind.SelectedIndex == (int)CamOperationKind.Face;
        bool rough = CamKind.SelectedIndex == (int)CamOperationKind.Carve3DRough, finish = CamKind.SelectedIndex == (int)CamOperationKind.Carve3DFinish;
        bool carve3d = rough || finish || CamKind.SelectedIndex == (int)CamOperationKind.Carve3D;
        bool clear = CamKind.SelectedIndex == (int)CamOperationKind.VCarveClear, rest = clear || CamKind.SelectedIndex == (int)CamOperationKind.PocketRest;
        bool plug = CamKind.SelectedIndex == (int)CamOperationKind.VCarvePlug;
        bool chamfer = CamKind.SelectedIndex == (int)CamOperationKind.Chamfer;
        bool vcarve = CamKind.SelectedIndex == (int)CamOperationKind.VCarve || plug;
        if (VCarveAnglePanel is not null) VCarveAnglePanel.Visibility = vcarve || chamfer ? Visibility.Visible : Visibility.Collapsed;
        if (CamDepthLabel is not null) CamDepthLabel.Text = chamfer ? "Fasbredd (mm)" : "Totalt djup (mm)";
        if (InlayPlugPanel is not null) InlayPlugPanel.Visibility = plug ? Visibility.Visible : Visibility.Collapsed;
        // The depth follows from something else: the 3D model, or the V-carving whose bottoms are cleared.
        if (CamDepth is not null)
        {
            CamDepth.IsEnabled = FixedDepth((CamOperationKind)Math.Max(0, CamKind.SelectedIndex)) is null;
            if (FixedDepth((CamOperationKind)Math.Max(0, CamKind.SelectedIndex)) is double fixedDepth && CamDepth.Text != F(fixedDepth)) CamDepth.Text = F(fixedDepth);
        }
        // Finishing is one pass over the surface – except rest machining, which takes deep rest in steps.
        bool restMachining = finish && CamRestMachining?.IsChecked == true;
        if (CamRestMachining is not null) CamRestMachining.Visibility = finish ? Visibility.Visible : Visibility.Collapsed;
        if (CamPassPanel is not null) CamPassPanel.Visibility = finish && !restMachining ? Visibility.Collapsed : Visibility.Visible;
        if (CamPassLabel is not null) CamPassLabel.Text = restMachining ? "Djup per steg i djupa rester (mm)" : "Djup per pass (mm)";
        if (CamFinishStepoverPanel is not null) CamFinishStepoverPanel.Visibility = finish ? Visibility.Visible : Visibility.Collapsed;
        if (CamRoughAllowancePanel is not null) CamRoughAllowancePanel.Visibility = rough ? Visibility.Visible : Visibility.Collapsed;
        if (CamKindHint is not null)
        {
            CamKindHint.Text = rough ? "Grovfräser nivå för nivå och sparar lite material på ytan. Lägg till en 3D-finfräsning efter."
                : finish ? "Följer hela ytan i ett svep, helst med kulfräs. Ska ha en 3D-grovfräsning före sig i listan."
                : clear ? "Rensar de breda plana bottnarna på V-carvingens djup. V-fräsen tar då bara kanterna."
                : rest ? "Tar bara det fickans större fräs inte nådde: hörn och smala partier. Fickfräsningen ska ligga före i listan."
                : "";
            CamKindHint.Visibility = CamKindHint.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        }
        PocketSettingsPanel.Visibility = pocket || rest || face || carve3d && !finish ? Visibility.Visible : Visibility.Collapsed;
        if (FaceSettingsPanel is not null) FaceSettingsPanel.Visibility = face ? Visibility.Visible : Visibility.Collapsed;
        if (CamRasterAnglePanel is not null) CamRasterAnglePanel.Visibility = carve3d ? Visibility.Visible : Visibility.Collapsed;
        if (CamModelOnly is not null) CamModelOnly.Visibility = carve3d ? Visibility.Visible : Visibility.Collapsed;
        if (CamStepoverLabel is not null) CamStepoverLabel.Text = face ? "Stegning mellan raderna (% av fräsdiametern)" : "Stegning (% av fräsdiametern)";
        bool contour = CamKind.SelectedIndex is (int)CamOperationKind.Outside or (int)CamOperationKind.Inside;
        CamTabs.Visibility = !contour ? Visibility.Collapsed : Visibility.Visible;
        bool onion = CamOnionSkin?.IsChecked == true;
        if (OnionSkinPanel is not null) OnionSkinPanel.Visibility = CamTabs.Visibility;
        if (CamOnionSkinMm is not null) CamOnionSkinMm.IsEnabled = onion;
        CamTabs.IsEnabled = !onion;
        CamDogbones.Visibility = !contour && !pocket ? Visibility.Collapsed : Visibility.Visible;
        TabSettingsPanel.Visibility = contour && !onion && CamTabs.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        // Drilling plunges straight down, facing plunges beside the material: ramping does not apply.
        if (PlungeModePanel is not null) PlungeModePanel.Visibility = drill || face ? Visibility.Collapsed : Visibility.Visible;
        // A round shape larger than the tool is drilled with a spiral: the depth is then per turn.
        bool helix = drill && _selected is not null && DrillToolpaths.IsCircle(_selected) &&
                     CamDiameter is not null && Parse(CamDiameter, out var dia) && (_selected.Width + _selected.Height) / 2 > dia + DrillToolpaths.SizeTolerance;
        if (CamPassLabel is not null) CamPassLabel.Text = helix ? "Djup per varv i spiralen (mm)" : drill ? "Djup per steg (mm) – lyfter ur hålet mellan stegen" : "Djup per pass (mm)";
        if (RampAnglePanel is not null && CamPlungeMode is not null)
            RampAnglePanel.Visibility = RampFeedPanel.Visibility = CamPlungeMode.SelectedIndex == (int)PlungeMode.Ramp ? Visibility.Visible : Visibility.Hidden;
    }
    /// <summary>The depth when it is not the user's to set: a 3D model's own, or the V-carving's whose bottoms are cleared.</summary>
    private double? FixedDepth(CamOperationKind kind) => _selected is null ? null : kind switch
    {
        CamOperationKind.Carve3D or CamOperationKind.Carve3DRough or CamOperationKind.Carve3DFinish => _selected.Model?.DepthMm,
        CamOperationKind.VCarveClear => _document.CamOperations.FirstOrDefault(o => o.ShapeId == _selected.Id && o.Kind is CamOperationKind.VCarve or CamOperationKind.VCarvePlug) is { } v
            ? VCarveToolpaths.MaxDepth(v) : null,
        _ => null
    };

    /// <summary>The operation in the fields (with the shown operation's identity), or null when a value is missing.</summary>
    private CamOperation? ReadCam()
    {
        if (_selected is null || CamKind is null || CamDiameter is null || CamDepth is null || CamPass is null)
            return null;
        if (!Parse(CamDiameter, out var diameter) || !Parse(CamDepth, out var depth) || !Parse(CamPass, out var step))
            return null;
        var kind = (CamOperationKind)Math.Max(0, CamKind.SelectedIndex);
        bool pocket = kind == CamOperationKind.Pocket;
        bool face = kind == CamOperationKind.Face;
        bool vcarve = kind is CamOperationKind.VCarve or CamOperationKind.VCarvePlug;
        bool chamfer = kind == CamOperationKind.Chamfer;
        double inlayStart = 0, inlayClearance = 0;
        bool rough = kind == CamOperationKind.Carve3DRough, finish = kind == CamOperationKind.Carve3DFinish;
        bool carve3d = rough || finish || kind == CamOperationKind.Carve3D;
        var active = ActiveOperation();
        if (FixedDepth(kind) is double fixedDepth) depth = fixedDepth;
        if (finish) step = depth;                                            // one pass over the surface
        double roughAllowance = Carve3DToolpaths.DefaultRoughAllowanceMm;
        if (rough && (CamRoughAllowance is null || !Parse(CamRoughAllowance, out roughAllowance))) return null;
        if (kind == CamOperationKind.VCarvePlug &&
            (CamInlayStart is null || CamInlayClearance is null || !Parse(CamInlayStart, out inlayStart) || !Parse(CamInlayClearance, out inlayClearance)))
            return null;
        bool useTabs = kind is CamOperationKind.Outside or CamOperationKind.Inside && CamTabs.IsChecked == true; // tabs only hold a part that is cut out
        double vAngle = new CamOperation().ToolAngleDeg;
        if (CamVAngle is not null && !Parse(CamVAngle, out vAngle))
        {
            if (vcarve || chamfer) return null;
            vAngle = new CamOperation().ToolAngleDeg;
        }
        var defaults = new CamOperation();
        double stepover = defaults.StepoverPercent;
        if (CamStepover is not null && !Parse(CamStepover, out stepover))
        {
            if (pocket || face || rough || kind is CamOperationKind.Carve3D or CamOperationKind.PocketRest or CamOperationKind.VCarveClear) return null;
            stepover = defaults.StepoverPercent;
        }
        if (finish)
        {
            // Set in mm between the rows; kept as a share of the diameter like every other stepover.
            if (CamFinishStepover is null || !Parse(CamFinishStepover, out var rows) || diameter <= 0) return null;
            stepover = rows / diameter * 100;
        }
        double rasterAngle = 0;
        if (carve3d && (CamRasterAngle is null || !Parse(CamRasterAngle, out rasterAngle))) return null;
        int tabCount = defaults.TabCount; double tabWidth = defaults.TabWidth, tabHeight = defaults.TabHeight;
        if (CamTabCount is not null && CamTabWidth is not null && CamTabHeight is not null)
        {
            bool okCount = int.TryParse(CamTabCount.Text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var c);
            bool okWidth = Parse(CamTabWidth, out var w), okHeight = Parse(CamTabHeight, out var h);
            // Tab fields only need to be valid when tabs are used.
            if (useTabs && !(okCount && okWidth && okHeight)) return null;
            if (okCount) tabCount = c;
            if (okWidth) tabWidth = w;
            if (okHeight) tabHeight = h;
        }
        if (CamFeed is null || CamPlunge is null || CamRpm is null ||
            !Parse(CamFeed, out var feed) || !Parse(CamPlunge, out var plunge) || !Parse(CamRpm, out var rpm))
            return null;
        var plungeMode = CamPlungeMode is not null && CamPlungeMode.SelectedIndex == (int)PlungeMode.Ramp ? PlungeMode.Ramp : PlungeMode.Vertical;
        double rampAngle = defaults.RampAngleDeg;
        if (CamRampAngle is not null && !Parse(CamRampAngle, out rampAngle))
        {
            if (plungeMode == PlungeMode.Ramp) return null;
            rampAngle = defaults.RampAngleDeg;
        }
        double rampFeed = defaults.RampFeedPercent;
        if (CamRampFeed is not null && !Parse(CamRampFeed, out rampFeed))
        {
            if (plungeMode == PlungeMode.Ramp) return null;
            rampFeed = defaults.RampFeedPercent;
        }
        // The tool keeps its name and kind only while its diameter is unchanged; otherwise it is a custom cutter.
        var tool = SelectedTool;
        bool fromLibrary = tool is not null && Math.Abs(tool.Diameter - diameter) < 1e-9;
        // A tool that is not in this computer's library stays what it was while its diameter is unchanged.
        var kept = !fromLibrary && active is not null && active != _draftOperation && Math.Abs(active.ToolDiameter - diameter) < 1e-9 &&
                   (active.ToolName is null || _tools.Tools.All(t => t.Name != active.ToolName)) ? active : null;
        // Fasning: the depth field is the chamfer's width; the depth follows from the bit's angle.
        double chamferWidth = chamfer ? depth : defaults.ChamferWidthMm;
        if (chamfer) depth = Math.Round(ChamferToolpaths.Depth(chamferWidth, vAngle), 4);
        var result = new CamOperation { Id = active?.Id ?? Guid.NewGuid(), ShapeId = _selected.Id,
            Kind = kind, ToolDiameter = diameter, ChamferWidthMm = chamferWidth,
            TotalDepth = depth, DepthPerPass = step, UseTabs = useTabs,
            TabCount = tabCount, TabWidth = tabWidth, TabHeight = tabHeight,
            FeedRate = feed, PlungeRate = plunge, SpindleRpm = rpm, StepoverPercent = stepover, RasterAngleDeg = rasterAngle,
            ToolName = fromLibrary ? tool!.Name : kept?.ToolName,
            // V-carving always uses a V-bit (also a custom one typed in by diameter and angle).
            ToolKind = vcarve || chamfer ? ToolKind.VBit : fromLibrary ? tool!.Kind : kept is { ToolKind: not ToolKind.VBit } ? kept.ToolKind : ToolKind.FlatEndMill,
            // A tapered ball nose takes its angle from the library (the angle field is the V-bit's).
            ToolAngleDeg = fromLibrary && tool!.Kind == ToolKind.TaperedBallNose ? tool.AngleDeg : kept is { ToolKind: ToolKind.TaperedBallNose } ? kept.ToolAngleDeg : vAngle,
            InlayStartDepthMm = inlayStart, InlayClearanceMm = inlayClearance,
            RoughAllowanceMm = roughAllowance, ModelOnly = carve3d && CamModelOnly?.IsChecked == true,
            RestMachining = kind == CamOperationKind.Carve3DFinish && CamRestMachining?.IsChecked == true,
            Plunge = plungeMode, RampAngleDeg = rampAngle, RampFeedPercent = rampFeed,
            FaceOverhangMm = CamFaceOverhang is not null && Parse(CamFaceOverhang, out var overhang) ? overhang : defaults.FaceOverhangMm,
            FaceAlongY = CamFaceDirection?.SelectedIndex == 1,
            FaceCenterReachesLimits = kind == CamOperationKind.Face && CamFaceCenterReachesLimits?.IsChecked == true,
            Dogbones = kind is CamOperationKind.Inside or CamOperationKind.Outside or CamOperationKind.Pocket && CamDogbones?.IsChecked == true,
            Direction = (MillingDirection)Math.Max(0, CamDirectionPicker?.SelectedIndex ?? 0) };
        // Hand-placed tabs belong to the shape's cut: keep them when the settings are saved again.
        if (kind is CamOperationKind.Outside or CamOperationKind.Inside &&
            active is { ManualTabs: { Count: > 0 } tabs } && active.Kind == kind)
            result.ManualTabs = tabs.Select(t => new TabPoint(t.X, t.Y)).ToList();
        if (kind is CamOperationKind.Outside or CamOperationKind.Inside && CamOnionSkin?.IsChecked == true)
        {
            if (!Parse(CamOnionSkinMm, out var skin)) return null;
            result.OnionSkinMm = skin;
        }
        return result;
    }
    /// <summary>"Ø 6 mm rak", "Ø 3 mm kulfräs", "konisk kulfräs R0.8 11°".</summary>
    private static string ToolText(ToolKind kind, double diameter, double angle) => kind switch
    {
        ToolKind.TaperedBallNose => $"konisk kulfräs R{F(diameter / 2)} {F(angle)}°",
        ToolKind.BallNose => $"Ø {F(diameter)} mm kulfräs",
        _ => $"Ø {F(diameter)} mm rak"
    };

    private void UpdateCamSummary()
    {
        if (CamSummary is null) return;
        var op = ReadCam();
        if (op is null) { CamSummary.Text = "Markera ett objekt och ange numeriska värden."; return; }
        var error = CamValidation.GetError(op, _document.MaterialThickness);
        string kind = op.Kind switch
        {
            CamOperationKind.Outside => "Utvändig kontur", CamOperationKind.Inside => "Invändig kontur",
            CamOperationKind.Drill => "Borrning", CamOperationKind.Face => "Planfräsning", CamOperationKind.VCarve => "V-carving", CamOperationKind.VCarvePlug => "Inlay-hane",
            CamOperationKind.PocketRest => "Fickans detaljer", CamOperationKind.VCarveClear => "V-carvingens bottnar", _ => "Ficka"
        };
        if (error is null && op.Kind == CamOperationKind.Chamfer)
        {
            CamSummary.Text = $"Fasning · {F(op.ChamferWidthMm)} mm bred med {F(op.ToolAngleDeg)}° V-fräs Ø {F(op.ToolDiameter)} mm · spetsen längs kanten, {F(Math.Round(op.TotalDepth, 2))} mm djupt";
            return;
        }
        if (error is null && op.Kind == CamOperationKind.Carve3DFinish && _selected?.Model is not null)
        {
            CamSummary.Text = $"3D-finfräsning · {ToolText(op.ToolKind, op.ToolDiameter, op.ToolAngleDeg)} · följer ytan ned till {F(op.TotalDepth)} mm · rader med {F(Math.Round(op.ToolDiameter * op.StepoverPercent / 100, 3))} mm stegning" + (op.ModelOnly ? " · bara modellen" : "") +
                (op.RestMachining ? $" · restfräsning: bara där den större finfräsen inte kom åt, djupa rester i steg om högst {F(op.DepthPerPass)} mm" : "");
            return;
        }
        if (error is null && op.Kind is CamOperationKind.Carve3D or CamOperationKind.Carve3DRough or CamOperationKind.Carve3DFinish)
        {
            CamSummary.Text = _selected?.Model is null ? "3D-fräsning kräver en 3D-modell – importera en med Rita → 3D-modell från STL…."
                : $"{(op.Kind == CamOperationKind.Carve3DRough ? "3D-grovfräsning" : "3D-fräsning")} · {ToolText(op.ToolKind, op.ToolDiameter, op.ToolAngleDeg)} · {F(op.TotalDepth)} mm djup i {Math.Ceiling(op.TotalDepth / op.DepthPerPass - 1e-9):0} nivåer · " +
                  $"rader med {F(op.ToolDiameter * op.StepoverPercent / 100)} mm stegning" +
                  (op.Kind == CamOperationKind.Carve3DRough ? $" · sparar {F(op.RoughAllowanceMm)} mm till finfräsningen" : "") + (op.ModelOnly ? " · bara modellen" : "");
            return;
        }
        if (error is null && op.Kind == CamOperationKind.VCarvePlug)
        {
            CamSummary.Text = $"Inlay-hane · {F(op.ToolAngleDeg)}° V-fräs Ø {F(op.ToolDiameter)} mm · fräser runt formen från {F(op.InlayStartDepthMm)} mm vid konturen ned till {F(Math.Round(VCarveToolpaths.MaxDepth(op), 2))} mm · " +
                $"spel {F(op.InlayClearanceMm)} mm · hanen står {F(Math.Round(VCarveToolpaths.MaxDepth(op) - op.InlayStartDepthMm, 2))} mm upp";
            return;
        }
        if (error is null && op.Kind == CamOperationKind.VCarve)
        {
            double max = VCarveToolpaths.MaxDepth(op);
            CamSummary.Text = $"V-carving · {F(op.ToolAngleDeg)}° V-fräs Ø {F(op.ToolDiameter)} mm · djupet följer formens bredd, högst {F(Math.Round(max, 2))} mm" +
                (max < op.TotalDepth - 1e-9 ? " (fräsens full bredd)" : "") +
                $" · bredare partier får plan botten · {F(op.DepthPerPass)} mm per pass" +
                (_document.CamOperations.Any(o => o.ShapeId == op.ShapeId && o.Kind == CamOperationKind.VCarveClear) ? " · bottnarna rensas av en egen operation" : "");
            return;
        }
        if (error is null && op.Kind == CamOperationKind.Face)
        {
            CamSummary.Text = $"Planfräsning · Ø {F(op.ToolDiameter)} mm · {F(op.TotalDepth)} mm totalt i {Math.Ceiling(op.TotalDepth / op.DepthPerPass - 1e-9):0} pass · " +
                $"rader längs {(op.FaceAlongY ? "Y" : "X")} med {F(op.ToolDiameter * op.StepoverPercent / 100)} mm stegning · {F(op.FaceOverhangMm)} mm ut förbi kanten{(op.FaceCenterReachesLimits ? " · fräsens centrum når gränslägena (fräsen går utanför)" : "")} · körs först";
            return;
        }
        if (error is null && op.Kind == CamOperationKind.Drill && _selected is not null && DrillToolpaths.HelixHoleDiameter(_selected, op) is double hole)
        {
            var radii = DrillToolpaths.HelixRadii(hole, op.ToolDiameter);
            int turns = (int)Math.Ceiling(op.TotalDepth / op.DepthPerPass - 1e-9);
            double perTurn = op.TotalDepth / Math.Max(1, turns);
            CamSummary.Text = $"Spiralborrning · hål Ø {F(hole)} mm med Ø {F(op.ToolDiameter)} mm fräs · {F(op.TotalDepth)} mm djupt · " +
                $"{turns} varv à {F(Math.Round(perTurn, 3))} mm ({F(Math.Round(DrillToolpaths.HelixAngleDeg(radii[^1], perTurn), 1))}°) + ett plant i botten" +
                (radii.Count > 1 ? $" · {radii.Count} spiraler inifrån och ut" : "") + $" · {F(op.RampFeedRate)} mm/min";
            return;
        }
        if (error is null && op.Kind == CamOperationKind.Drill)
        {
            int pecks = (int)Math.Ceiling(op.TotalDepth / op.DepthPerPass - 1e-9);
            CamSummary.Text = $"Borrning · hål Ø {F(op.ToolDiameter)} mm i objektets mitt · {F(op.TotalDepth)} mm djupt · " +
                (pecks <= 1 ? "i ett steg" : $"{pecks} steg à {F(op.DepthPerPass)} mm, lyfter ur hålet mellan stegen") +
                $" · nedmatning {F(op.PlungeRate)} mm/min";
            return;
        }
        CamSummary.Text = error ?? $"{kind} · Ø {F(op.ToolDiameter)} mm · {F(op.TotalDepth)} mm djup · " +
            $"{Math.Ceiling(op.TotalDepth / op.DepthPerPass):0} pass · " +
            (op.Kind is CamOperationKind.Pocket or CamOperationKind.PocketRest or CamOperationKind.VCarveClear
                ? $"stegning {F(op.StepoverPercent)} % ({F(op.ToolDiameter * op.StepoverPercent / 100)} mm)"
                : op.OnionSkinMm > 0 ? $"Tunt sista lager {F(op.OnionSkinMm)} mm (inga flikar)"
                : "Hållflikar: " + (!op.UseTabs ? "Nej"
                    : op.TotalDepth >= _document.MaterialThickness - 1e-6
                        ? (op.ManualTabs is { Count: > 0 } m ? $"{m.Count} st placerade för hand" : $"{op.TabCount} st") + $", {F(op.TabWidth)} × {F(op.TabHeight)} mm"
                        : "används först vid genomskärning")) +
            (error is null && op.Dogbones ? " · dogbones i innerhörnen" : "");
    }
    private void SaveCam_Click(object sender, RoutedEventArgs e)
    {
        if (CamProblem(out var op) is string problem) { Error(problem); return; }
        bool added = _document.CamOperations.All(o => o.Id != op!.Id);
        StoreOperation(op!);
        _showContourPreview = true;
        if (ContourVisibilityCheck is not null) ContourVisibilityCheck.IsChecked = true;
        // A newly saved operation is always computed at once, even for heavy shapes.
        _camReport = _camPlanner.Review(_document, computeShapes: new[] { op!.ShapeId });
        Render();
        StatusText.Text = $"{CamTree.KindLabel(op.Kind)} {(added ? "tillagd" : "sparad")}. Grön streckad XY-bana visas direkt (ej körbar G-code).";
    }
    private void ToggleContourPreview_Click(object sender, RoutedEventArgs e)
    {
        // Design never shows them: from there the command goes to CAM with the toolpaths on.
        bool fromDesign = _workspace == Workspace.Design;
        if (fromDesign) SetWorkspace(Workspace.Cam);
        _showContourPreview = fromDesign || !_showContourPreview;
        if (ContourVisibilityCheck is not null) ContourVisibilityCheck.IsChecked = _showContourPreview;
        Render();
        StatusText.Text = _showContourPreview ? "XY-verktygsbanor synliga (ej körbar G-code)." : "XY-verktygsbanor dolda.";
    }

    private void ContourVisibility_Changed(object sender, RoutedEventArgs e)
    {
        if (ContourVisibilityCheck is null || !IsInitialized) return; // XAML initialization
        _showContourPreview = ContourVisibilityCheck.IsChecked == true;
        if (DesignCanvas is not null && MachineCanvas is not null) Render();
    }

    private void RemoveCam_Click(object sender, RoutedEventArgs e)
    {
        if (_selected is null) return;
        if (ActiveOperation() is not { } op) return;
        if (op != _draftOperation) { RemoveOperation(op.Id); return; }
        _draftOperation = null; _camDirty = false; _shownOperation = default;
        Render();
        StatusText.Text = "Den nya operationen är borttagen.";
    }

}
