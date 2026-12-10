using System.Globalization;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using CNCStudio.Core;
using CNCStudio.Core.GCode;
using Microsoft.Win32;

namespace CNCStudio.Desktop;

/// <summary>
/// The operations tree at the top of the CAM panel: one node per program (= tool, in run order) with
/// its operations, and the objects without CAM. Clicking selects in the drawing; right-click offers
/// remove, copy/paste settings and export of one program.
/// </summary>
public partial class MainWindow
{
    private string? _camTreeKey;
    private bool _syncingTree;
    private IReadOnlyList<CamOperation> _copiedCam = Array.Empty<CamOperation>();

    private static readonly SolidColorBrush TreeOk = Frozen(0x4C, 0xC3, 0x7A), TreeWarn = Frozen(0xF2, 0xB1, 0x3C),
        TreeCrit = Frozen(0xFF, 0x5A, 0x5A), TreeStale = Frozen(0x8C, 0xA3, 0xBA), TreeMuted = Frozen(0x8C, 0xA3, 0xBA),
        TreeInk = Frozen(0xE8, 0xF1, 0xFA);

    private static SolidColorBrush Frozen(byte r, byte g, byte b) { var s = new SolidColorBrush(Color.FromRgb(r, g, b)); s.Freeze(); return s; }

    private static Brush StatusBrush(CamTreeStatus s) => s switch
    {
        CamTreeStatus.Ok or CamTreeStatus.Info => TreeOk, CamTreeStatus.Warning => TreeWarn,
        CamTreeStatus.Critical or CamTreeStatus.NoPath => TreeCrit, _ => TreeStale
    };

    private static string StatusName(CamTreeStatus s) => s switch
    {
        CamTreeStatus.Ok or CamTreeStatus.Info => "Kontrollerad", CamTreeStatus.Warning => "Varning",
        CamTreeStatus.Critical => "Kritiskt fel", CamTreeStatus.NoPath => "Ingen körbana", _ => "Körbana inaktuell – klicka Beräkna körbanor"
    };

    /// <summary>Rebuilds the tree when the operations or their status change (not on every redraw).</summary>
    private void UpdateCamTree()
    {
        if (CamTreeView is null) return;
        var tree = CamTree.Build(_document, _camReport);
        var key = string.Join("|", tree.Programs.SelectMany(p => p.Operations.Select(o =>
                      $"{p.Number}:{p.ToolLabel}:{o.Operation.Id}:{o.KindLabel}:{o.Detail}:{o.Status}:{Math.Round(o.CuttingMinutes, 1)}")))
                  + "#" + string.Join(",", tree.Unassigned.Select(u => u.Shape.Id));
        if (key != _camTreeKey)
        {
            // Not while a click in the tree is handled: the clicked row would be removed under the mouse. Rebuilt just after.
            if (_selectingFromTree) { Dispatcher.BeginInvoke(new Action(UpdateCamTree), System.Windows.Threading.DispatcherPriority.Background); return; }
            _camTreeKey = key;
            BuildCamTree(tree);
        }
        SyncTreeSelection();
    }

    private void BuildCamTree(CamTree tree)
    {
        _syncingTree = true;
        try
        {
            // A selected row stays readable when the tree does not have the focus (the system colour is near white, as the text).
            CamTreeView.Resources[SystemColors.InactiveSelectionHighlightBrushKey] = CamPartHighlight;
            CamTreeView.Resources[SystemColors.InactiveSelectionHighlightTextBrushKey] = TreeInk;
            CamTreeView.Items.Clear();
            string F(double v) => v.ToString("0", CultureInfo.InvariantCulture);
            foreach (var program in tree.Programs)
            {
                var ops = program.Operations.Select(o => o.Operation).ToList();
                var header = Row(StatusBrush(program.Status), $"Program {program.Number} – {program.ToolLabel}",
                    program.CuttingMinutes >= 0.5 ? $"~{F(Math.Max(1, program.CuttingMinutes))} min" : "", bold: true,
                    show: ViewToggle(ops, $"Program {program.Number}"));
                var node = new TreeViewItem { Header = header, Tag = program, IsExpanded = true,
                    ToolTip = tree.Programs.Count > 1 ? $"Eget program: sätt i {program.ToolLabel} och nolla Z innan det körs." : null,
                    ContextMenu = ProgramMenu(program) };
                foreach (var op in program.Operations)
                    node.Items.Add(new TreeViewItem
                    {
                        Header = Row(StatusBrush(op.Status), $"{op.KindLabel}  {op.ShapeLabel}", op.Detail, bold: false,
                            show: ViewToggle(new[] { op.Operation }, op.KindLabel)),
                        Tag = op, ToolTip = OperationTip(op), ContextMenu = OperationMenu(op.Shape, op.Operation.Id)
                    });
                CamTreeView.Items.Add(node);
            }
            if (tree.Unassigned.Count > 0)
            {
                var node = new TreeViewItem { Header = Row(TreeStale, "Ej tilldelade", $"{tree.Unassigned.Count} objekt", bold: true, hollow: true),
                    IsExpanded = tree.Programs.Count == 0, ToolTip = "Objekt utan bearbetning – de fräses inte." };
                foreach (var (shape, label) in tree.Unassigned)
                    node.Items.Add(new TreeViewItem { Header = Row(TreeStale, label, "ingen CAM", bold: false, hollow: true), Tag = shape,
                        ContextMenu = OperationMenu(shape) });
                CamTreeView.Items.Add(node);
            }
            if (CamTreeView.Items.Count == 0)
                CamTreeView.Items.Add(new TreeViewItem { Header = new TextBlock { Text = "Inga objekt ännu.", Foreground = TreeMuted }, Focusable = false });
        }
        finally { _syncingTree = false; }
    }

    private static string OperationTip(CamTreeOperation op)
    {
        var sb = new StringBuilder($"{op.KindLabel} · {op.ShapeLabel} · Ø {op.Operation.ToolDiameter:0.###} mm · {op.Detail}\n{StatusName(op.Status)}");
        foreach (var f in op.Findings.Where(f => f.Severity != CamSeverity.Info).Take(4))
            sb.Append($"\n• {f.Message}");
        return sb.ToString();
    }

    private static FrameworkElement Row(Brush status, string text, string detail, bool bold, bool hollow = false, CheckBox? show = null)
    {
        var dot = new Ellipse { Width = 9, Height = 9, Margin = new Thickness(0, 0, 7, 0), VerticalAlignment = VerticalAlignment.Center,
            Fill = hollow ? Brushes.Transparent : status, Stroke = status, StrokeThickness = 1.4 };
        var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 1, 0, 1) };
        if (show is not null) row.Children.Add(show);
        row.Children.Add(dot);
        row.Children.Add(new TextBlock { Text = text, Foreground = TreeInk, FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal });
        row.Children.Add(new TextBlock { Text = detail.Length == 0 ? "" : "   " + detail, Foreground = TreeMuted, FontSize = 11, VerticalAlignment = VerticalAlignment.Center });
        return row;
    }

    // ---- Showing or hiding operations in the views ----

    /// <summary>Operations whose toolpaths are hidden in the 2D and 3D views (by identity, so they stay hidden
    /// when the toolpaths are recomputed). Only the views: the programs still cut every operation.</summary>
    private readonly HashSet<Guid> _hiddenOps = new();

    private bool IsHidden(CamOperation op) => _hiddenOps.Contains(op.Id);

    /// <summary>A tree row's check box: ticked = the operations show in the views. It never selects the row.</summary>
    private CheckBox ViewToggle(IReadOnlyList<CamOperation> ops, string what)
    {
        var box = new CheckBox
        {
            IsChecked = ops.Any(o => !IsHidden(o)), Focusable = false, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0),
            ToolTip = $"Visa {what} i 2D- och 3D-vyn. Bara vyn – programmet fräser fortfarande alla operationer.",
        };
        box.Click += (_, e) =>
        {
            bool show = box.IsChecked == true;
            foreach (var o in ops)
                if (show) _hiddenOps.Remove(o.Id); else _hiddenOps.Add(o.Id);
            e.Handled = true;
            StatusText.Text = show ? $"{what} visas i vyn." : $"{what} är dold i vyn – programmet fräser den ändå.";
            // After the click: the rows' boxes (a program's and its operations') are rebuilt to match, and the views redrawn.
            Dispatcher.BeginInvoke(new Action(() => { _camTreeKey = null; Render(); }), System.Windows.Threading.DispatcherPriority.Background);
        };
        return box;
    }

    /// <summary>The CAM report as the views show it: the moves of hidden operations left out (the operations keep their places).</summary>
    private CamReport ViewReport()
    {
        if (_hiddenOps.Count == 0) return _camReport;
        var hidden = _camReport.Operations.Select((r, i) => (r, i)).Where(x => IsHidden(x.r.Operation)).Select(x => x.i).ToHashSet();
        if (hidden.Count == 0) return _camReport;
        return _camReport with { Motion = _camReport.Motion with { Moves = _camReport.Motion.Moves.Where(m => !hidden.Contains(m.OperationIndex)).ToList() } };
    }

    // ---- Selection: tree ⇄ drawing ----

    private void CamTree_SelectedItemChanged(object sender, RoutedPropertyChangedEventArgs<object> e)
    {
        if (_syncingTree || (e.NewValue as TreeViewItem)?.Tag is not object tag) return;
        var clicked = tag switch
        {
            CamTreeOperation op => op.Operation,
            CamTreeProgram { Operations.Count: > 0 } p => p.Operations[0].Operation,
            _ => null,
        };
        // The tree already shows what was clicked: while the drawing and the panels follow, the tree's own selection
        // and items stay as they are (changing them inside the click made rows take the focus from each other).
        _selectingFromTree = true;
        try
        {
            // Another operation of the same shape: what was typed for the one shown is saved first.
            if (clicked is not null && clicked.Id != _shownOperation.Operation)
            {
                if (clicked.ShapeId == _selected?.Id && !KeepOperationEdits()) return;
                ShowOperation(clicked.Id);
            }
            switch (tag)
            {
                case CamTreeOperation op: SelectOnly(new[] { op.Shape }); break;
                case DesignShape shape: SelectOnly(new[] { shape }); break;
                case CamTreeProgram program: SelectOnly(program.Operations.Select(o => o.Shape).Distinct().ToList()); break;
            }
            Dispatcher.BeginInvoke(new Action(() => CamSelectionLabel?.BringIntoView()), System.Windows.Threading.DispatcherPriority.Loaded);
        }
        finally { _selectingFromTree = false; }
    }

    /// <summary>True while a click in the tree is being handled: the tree is then not rebuilt or reselected.</summary>
    private bool _selectingFromTree;

    private static readonly SolidColorBrush CamPartHighlight = Frozen(0x2A, 0x4A, 0x6E);

    private void SelectOnly(IReadOnlyList<DesignShape> shapes)
    {
        _selection.Clear(); _selectionOrder.Clear();
        foreach (var s in shapes.Where(_document.Shapes.Contains)) { _selection.Add(s); _selectionOrder.Add(s.Id); }
        _selected = shapes.FirstOrDefault(_document.Shapes.Contains);
        RefreshCamSelection();
        Render();
    }

    /// <summary>
    /// Highlights one tree row of the object selected in the drawing. An object can have several rows (one per
    /// operation), but a tree has one selected row: the operation shown in Fräsning. Selecting every matching row made the rows take the
    /// selection and the keyboard focus from each other without end – a stack overflow that closed the program.
    /// </summary>
    private void SyncTreeSelection()
    {
        if (CamTreeView is null || _selectingFromTree) return;
        // Not _shownOperation: the fields are read after the tree is updated. A new, unsaved operation has no row.
        var active = ActiveOperation()?.Id;
        // A program row that holds the operation shown stays selected.
        if (CamTreeView.SelectedItem is TreeViewItem { Tag: CamTreeProgram program } && active is not null &&
            program.Operations.Any(o => o.Operation.Id == active)) return;
        _syncingTree = true;
        try
        {
            var rows = CamTreeView.Items.OfType<TreeViewItem>().SelectMany(g => g.Items.OfType<TreeViewItem>()).ToList();
            var target = _selected is null || _selection.Count != 1 ? null : rows.FirstOrDefault(r => r.Tag switch
            {
                CamTreeOperation o => o.Operation.Id == active,
                DesignShape s => s.Id == _selected.Id,
                _ => false,
            });
            foreach (var item in rows)
                if (item.IsSelected && !ReferenceEquals(item, target)) item.IsSelected = false;
            if (target is { IsSelected: false }) target.IsSelected = true;
        }
        finally { _syncingTree = false; }
    }

    // ---- Right-click ----

    /// <summary>The menu of an operation (a tree row), or of a whole shape (<paramref name="operationId"/> null: in the drawing).</summary>
    private ContextMenu OperationMenu(DesignShape shape, Guid? operationId = null)
    {
        var menu = new ContextMenu();
        // Filled when opened: what can be pasted, and the shape's operations, may have changed since the tree was built.
        menu.Opened += (_, _) => Fill();
        Fill();
        return menu;

        void Fill()
        {
            menu.Items.Clear();
            void Add(string header, Action action)
            {
                var mi = new MenuItem { Header = header };
                mi.Click += (_, _) => action();
                menu.Items.Add(mi);
            }
            var own = _document.CamOperations.Where(o => o.ShapeId == shape.Id).ToList();
            var one = own.FirstOrDefault(o => o.Id == operationId) ?? (own.Count == 1 ? own[0] : null);
            var add = new MenuItem { Header = "Lägg till operation" };
            add.Click += (_, _) =>
            {
                if (_selected != shape) SelectOnly(new[] { shape });
                var kinds = AddOperationMenu();
                kinds.PlacementTarget = this;
                kinds.Placement = System.Windows.Controls.Primitives.PlacementMode.MousePoint;
                kinds.IsOpen = true;
            };
            menu.Items.Add(add);
            if (one is not null) Add("Kopiera operationen på formen", () => { SelectOnly(new[] { shape }); DuplicateOperation(one.Id); });
            menu.Items.Add(new Separator());
            if (one is not null) Add("Kopiera CAM-inställningar", () => CopyCam(new[] { one }));
            if (own.Count > 1) Add($"Kopiera formens alla {own.Count} operationer", () => CopyCam(own));
            string what = _copiedCam.Count == 1 ? $"{CamTree.KindLabel(_copiedCam[0].Kind)}, Ø {_copiedCam[0].ToolDiameter:0.###} mm" : $"{_copiedCam.Count} operationer";
            if (_copiedCam.Count == 0) menu.Items.Add(new MenuItem { Header = "Klistra in CAM-inställningar", IsEnabled = false });
            else if (own.Count == 0) Add($"Klistra in CAM-inställningar ({what})", () => PasteCam(shape, replace: false));
            else
            {
                Add($"Klistra in och lägg till ({what})", () => PasteCam(shape, replace: false));
                Add($"Klistra in och ersätt formens CAM ({what})", () => PasteCam(shape, replace: true));
            }
            if (own.Count == 0) return;
            menu.Items.Add(new Separator());
            if (one is not null) Add("Ta bort operationen", () => RemoveOperation(one.Id));
            if (own.Count > 1) Add("Ta bort all CAM från formen", () =>
            {
                RememberChange();
                _document.CamOperations.RemoveAll(o => o.ShapeId == shape.Id);
                _camDirty = false; _shownOperation = default;
                Render();
                StatusText.Text = $"CAM borttagen från {CamPlanner.Label(_document, shape)}.";
            });
        }
    }

    private void CopyCam(IReadOnlyList<CamOperation> ops)
    {
        _copiedCam = ops.Select(o => o.Clone()).ToList();
        StatusText.Text = "CAM-inställningar kopierade – högerklicka på ett annat objekt och välj Klistra in.";
    }

    private void PasteCam(DesignShape target, bool replace)
    {
        if (_copiedCam.Count == 0) return;
        var ops = _copiedCam.Select(o => o.CopyFor(target.Id)).ToList();
        if (ops.Select(o => CamValidation.GetError(o, _document.MaterialThickness)).FirstOrDefault(err => err is not null) is string problem) { Error(problem); return; }
        RememberChange();
        if (replace) _document.CamOperations.RemoveAll(o => o.ShapeId == target.Id);
        _document.CamOperations.AddRange(ops);
        ShowOperation(ops[0].Id);
        Render();
        StatusText.Text = $"CAM-inställningar inklistrade på {CamPlanner.Label(_document, target)}.";
    }

    /// <summary>
    /// CAM → Planfräs hela materialet: a rectangle over the whole material with a facing operation set up
    /// in the CAM panel (pick the cutter and depth, then Spara CAM). Facing always runs first.
    /// </summary>
    private void FaceStock_Click(object sender, RoutedEventArgs e)
    {
        if (!_document.HasMaterial) { Error("Lägg till material först (Egenskaper → Projekt och material)."); return; }
        RememberChange();
        var rect = new DesignShape { Kind = ShapeKind.Rectangle, X = 0, Y = 0, Width = _document.MaterialWidth, Height = _document.MaterialHeight };
        _document.Shapes.Insert(0, rect);
        SetWorkspace(Workspace.Cam);
        SelectOnly(new[] { rect });
        CamKind.SelectedIndex = (int)CamOperationKind.Face;
        CamDepth.Text = "0.5";
        CamPass.Text = "0.5";
        StatusText.Text = "Planfräsning över hela materialet: välj fräs (gärna en planfräs), kontrollera djup och stegning och klicka Spara CAM.";
    }
    private ContextMenu ProgramMenu(CamTreeProgram program)
    {
        var menu = new ContextMenu();
        var export = new MenuItem { Header = $"Exportera bara program {program.Number} ({program.ToolLabel})…" };
        export.Click += (_, _) => ExportOneProgram(program.Number, program.ToolLabel);
        menu.Items.Add(export);
        return menu;
    }

    /// <summary>Exports one program (all checks as for a full export). The same tool can have several programs.</summary>
    private void ExportOneProgram(int number, string toolLabel)
    {
        if (GenerateCheckedJobs("Exportera program") is not { } jobs) return;
        var job = jobs.FirstOrDefault(j => j.Number == number && j.ToolLabel == toolLabel);
        if (job is null) { Error("Programmet finns inte längre – beräkna körbanorna igen."); return; }
        if (!ConfirmProgram(job, "Exportera program", "Exportera")) return;
        var dialog = new SaveFileDialog
        {
            Filter = "G-code för GRBL (*.nc)|*.nc|G-code (*.gcode)|*.gcode",
            FileName = SafeFileName(_document.Name) + (job.Count > 1 ? $" {job.Number} av {job.Count} - {SafeFileName(job.ToolLabel)}" : "") + ".nc",
            InitialDirectory = ExportFolder()
        };
        if (dialog.ShowDialog(this) != true) return;
        try
        {
            File.WriteAllText(dialog.FileName, job.Result.Text, Encoding.ASCII);
            StatusText.Text = $"Program {job.Number} sparat: {dialog.FileName} ({job.Result.Lines.Count} rader).";
        }
        catch (Exception ex) { Error("Kunde inte spara G-code: " + ex.Message); }
    }
}
