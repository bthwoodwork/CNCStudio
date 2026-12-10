using System.Windows;
using System.Windows.Controls;
using CNCStudio.Core;

namespace CNCStudio.Desktop;

/// <summary>
/// The operations of the selected shape, at the top of Fräsning: any number of them, each with its own tool and all its
/// own settings. The fields below the list show one operation – the one selected in the list (or in the Jobb tree).
/// Spara CAM and Ta bort are about that one only.
/// </summary>
public partial class MainWindow
{
    /// <summary>The operation shown in Fräsning (when it belongs to the selected shape; else the shape's first).</summary>
    private Guid? _activeOperation;
    /// <summary>A new operation being set up: in the list, but not in the project until it is saved.</summary>
    private CamOperation? _draftOperation;
    /// <summary>A field in Fräsning was changed since the operation was shown or saved.</summary>
    private bool _camDirty;
    /// <summary>What the fields show now: the shape and the operation (null = a shape without any).</summary>
    private (Guid? Shape, Guid? Operation) _shownOperation;
    private bool _syncingOperations;

    /// <summary>The operation Fräsning is about: the new one, the chosen one or the shape's first. Null for a shape without any.</summary>
    private CamOperation? ActiveOperation()
    {
        if (_selected is null) return null;
        if (_draftOperation?.ShapeId == _selected.Id) return _draftOperation;
        var own = CamSecondPass.RunOrder(_document.CamOperations, _selected.Id);
        return own.FirstOrDefault(o => o.Id == _activeOperation) ?? own.FirstOrDefault();
    }

    private static string OperationTool(CamOperation op) => op.ToolName ?? (op.ToolKind switch
    {
        ToolKind.VBit => $"V-fräs Ø {F(op.ToolDiameter)} mm {F(op.ToolAngleDeg)}°",
        _ => ToolText(op.ToolKind, op.ToolDiameter, op.ToolAngleDeg)
    });

    private void RefreshOperationList()
    {
        if (CamOperationList is null) return;
        _syncingOperations = true;
        try
        {
            CamOperationList.Items.Clear();
            var active = ActiveOperation();
            var own = _selected is null ? Array.Empty<CamOperation>() : CamSecondPass.RunOrder(_document.CamOperations, _selected.Id);
            void Add(CamOperation op, string number, string detail)
            {
                var text = new StackPanel();
                text.Children.Add(new TextBlock { Text = $"{number}{CamTree.KindLabel(op.Kind)}", FontWeight = FontWeights.SemiBold, Foreground = TreeInk });
                text.Children.Add(new TextBlock { Text = detail, FontSize = 11, Foreground = TreeMuted, TextTrimming = TextTrimming.CharacterEllipsis });
                var item = new ListBoxItem { Content = text, Tag = op.Id, Padding = new Thickness(8, 4, 8, 4) };
                CamOperationList.Items.Add(item);
                if (op == active) CamOperationList.SelectedItem = item;
            }
            for (int i = 0; i < own.Count; i++)
                Add(own[i], $"{i + 1}. ", $"{OperationTool(own[i])} · {F(own[i].FeedRate)} mm/min · {F(own[i].SpindleRpm)} varv/min");
            if (_draftOperation is not null && _draftOperation == active) Add(_draftOperation, "Ny: ", "välj fräs och värden nedan, klicka Spara CAM");
            CamOperationList.Visibility = CamOperationList.Items.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            CamOperationsHint.Text = CamOperationList.Items.Count switch
            {
                0 => "Formen har ingen operation ännu. Fyll i fälten nedan och klicka Spara CAM.",
                1 => "Lägg till fler om formen ska fräsas med flera fräsar.",
                _ => "Körs uppifrån och ned. Fälten nedan gäller den markerade operationen."
            };
            bool draft = _draftOperation is not null && _draftOperation == active;
            int at = active is null || draft ? -1 : own.ToList().IndexOf(active);
            CamOperationUp.IsEnabled = at > 0 && SameClass(own[at], own[at - 1]);
            CamOperationDown.IsEnabled = at >= 0 && at < own.Count - 1 && SameClass(own[at], own[at + 1]);
            CamOperationCopy.IsEnabled = at >= 0;
        }
        finally { _syncingOperations = false; }
    }

    private static bool SameClass(CamOperation a, CamOperation b) =>
        CamSecondPass.RunClass(a.Kind) == CamSecondPass.RunClass(b.Kind);

    /// <summary>
    /// Before another operation is shown: changed fields are saved on the operation they belong to, so nothing typed is lost.
    /// False when they cannot be saved (the reason has been shown).
    /// </summary>
    private bool KeepOperationEdits()
    {
        if (!_camDirty || _selected is null || _shownOperation.Shape != _selected.Id) return true;
        if (CamProblem(out var op) is string problem) { Error("Operationen som visas är ändrad men kan inte sparas: " + problem); return false; }
        StoreOperation(op!);
        return true;
    }

    /// <summary>The operation in the fields, or why it cannot be saved.</summary>
    private string? CamProblem(out CamOperation? op)
    {
        op = ReadCam();
        if (op is null) return "Markera ett objekt och ange giltiga CAM-värden.";
        if (CamValidation.GetError(op, _document.MaterialThickness) is string err) return err;
        var shapeId = op.ShapeId;
        var target = _document.Shapes.FirstOrDefault(sh => sh.Id == shapeId);
        return target?.Kind == ShapeKind.VectorPath && target.Contours.Any(c => !c.Closed)
            ? "Öppna polylinjer kan inte få area-baserade CAM-operationer. Stäng konturen först." : null;
    }

    private static bool Is3D(CamOperation op) => op.Kind is CamOperationKind.Carve3D or CamOperationKind.Carve3DRough or CamOperationKind.Carve3DFinish;

    /// <summary>Puts a checked operation in the project: in its own place if it is there already, else where it belongs.</summary>
    private void StoreOperation(CamOperation op)
    {
        RememberChange();
        int at = _document.CamOperations.FindIndex(o => o.Id == op.Id);
        if (at >= 0) _document.CamOperations[at] = op;
        else CamSecondPass.Insert(_document.CamOperations, op);
        // Roughing and finishing take the same area: the finishing tool must not meet material that is not roughed.
        if (Is3D(op))
            foreach (var other in _document.CamOperations.Where(o => o.ShapeId == op.ShapeId && Is3D(o))) other.ModelOnly = op.ModelOnly;
        _activeOperation = op.Id;
        _draftOperation = null;
        _camDirty = false;
        _shownOperation = default;                 // read back from the project
    }

    /// <summary>Shows one operation of a shape in Fräsning (from the list or the Jobb tree).</summary>
    private void ShowOperation(Guid operationId)
    {
        _draftOperation = null;
        _activeOperation = operationId;
        _camDirty = false;
        _shownOperation = default;
    }

    private void CamOperationList_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_syncingOperations || (CamOperationList.SelectedItem as ListBoxItem)?.Tag is not Guid id) return;
        if (id == ActiveOperation()?.Id) return;
        // After the click: the list is rebuilt, which must not happen while it handles the selection.
        Dispatcher.BeginInvoke(new Action(() =>
        {
            if (KeepOperationEdits()) ShowOperation(id);
            Render();
        }));
    }

    private void AddOperation_Click(object sender, RoutedEventArgs e)
    {
        var menu = AddOperationMenu();
        menu.PlacementTarget = (UIElement)sender;
        menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
        menu.IsOpen = true;
    }

    /// <summary>The kinds of operation that suit the selected shape – those that build on one it already has come first.</summary>
    private ContextMenu AddOperationMenu()
    {
        var menu = new ContextMenu();
        void Item(string header, CamOperationKind kind, string? tip = null)
        {
            var item = new MenuItem { Header = header, ToolTip = tip };
            item.Click += (_, _) => AddOperation(kind);
            menu.Items.Add(item);
        }
        if (_selected is null) return menu;
        var own = _document.CamOperations.Where(o => o.ShapeId == _selected.Id).Select(o => o.Kind).ToHashSet();
        if (_selected.Model is not null)
        {
            Item("3D-grovfräsning", CamOperationKind.Carve3DRough, "Nivå för nivå med en grov fräs. Sparar lite material på ytan till finfräsningen.");
            Item("3D-finfräsning", CamOperationKind.Carve3DFinish, "Följer ytan i täta rader, helst med kulfräs. Lägg till flera för finare och finare fräsar.");
            Item("3D-fräsning med en fräs", CamOperationKind.Carve3D, "Hela modellen nivå för nivå med en och samma fräs.");
            menu.Items.Add(new Separator());
        }
        if (own.Contains(CamOperationKind.Pocket))
            Item("Fickans detaljer med mindre fräs", CamOperationKind.PocketRest, "Bara hörn och smala partier som den större fräsen inte nådde.");
        if (own.Contains(CamOperationKind.VCarve) || own.Contains(CamOperationKind.VCarvePlug))
            Item("Rensa V-carvingens breda bottnar", CamOperationKind.VCarveClear, "En rak fräs tar de plana bottnarna, V-fräsen bara kanterna.");
        if (menu.Items.Count > 0 && menu.Items[^1] is MenuItem && _selected.Model is null) menu.Items.Add(new Separator());
        Item("Utvändig kontur", CamOperationKind.Outside);
        Item("Invändig kontur", CamOperationKind.Inside);
        Item("Fickfräsning", CamOperationKind.Pocket);
        Item("Borrning", CamOperationKind.Drill);
        Item("V-carving", CamOperationKind.VCarve);
        Item("Fasning av kanten", CamOperationKind.Chamfer, "V-fräsen längs formens kant. Läggs före utskärningen, medan delen sitter fast.");
        Item("Planfräsning", CamOperationKind.Face);
        return menu;
    }

    private void AddOperation(CamOperationKind kind)
    {
        if (_selected is null) return;
        if (!KeepOperationEdits()) { Render(); return; }
        _draftOperation = NewOperation(kind, _selected);
        _camDirty = false;
        _shownOperation = default;
        Render();
        StatusText.Text = $"Ny operation: {CamTree.KindLabel(kind)}. Välj fräs, kontrollera värdena och klicka Spara CAM.";
    }

    /// <summary>A new operation's starting values: as deep as what the shape already has, the rest the usual defaults.</summary>
    private CamOperation NewOperation(CamOperationKind kind, DesignShape shape)
    {
        var own = _document.CamOperations.Where(o => o.ShapeId == shape.Id).ToList();
        bool v = kind is CamOperationKind.VCarve or CamOperationKind.VCarvePlug or CamOperationKind.Chamfer;
        var op = new CamOperation
        {
            ShapeId = shape.Id, Kind = kind, UseTabs = kind is CamOperationKind.Outside or CamOperationKind.Inside,
            ToolKind = v ? ToolKind.VBit : ToolKind.FlatEndMill, ToolDiameter = v ? 12.7 : 3.175, ToolAngleDeg = kind == CamOperationKind.Chamfer ? 90 : 60,
        };
        var deepest = own.Where(o => o.Kind != CamOperationKind.Chamfer && o.Kind != CamOperationKind.Face).Select(o => (double?)o.TotalDepth).LastOrDefault();
        if (kind == CamOperationKind.PocketRest) deepest = own.Where(o => o.Kind == CamOperationKind.Pocket).Select(o => (double?)o.TotalDepth).LastOrDefault();
        op.TotalDepth = kind == CamOperationKind.Face ? 0.5 : Math.Min(deepest ?? 6, _document.HasMaterial ? _document.MaterialThickness : double.MaxValue);
        op.ModelOnly = Is3D(op) && own.Any(o => Is3D(o) && o.ModelOnly);
        // A contour around a 3D model cuts it out: through the material, not to the model's depth.
        if (kind == CamOperationKind.Outside && shape.Model is not null && _document.HasMaterial) op.TotalDepth = _document.MaterialThickness;
        if (kind == CamOperationKind.Carve3DFinish) op.StepoverPercent = CamSecondPass.DefaultFinishStepoverPercent;
        return op;
    }

    private void DuplicateOperation_Click(object sender, RoutedEventArgs e)
    {
        if (!KeepOperationEdits() || ActiveOperation() is not { } op || op == _draftOperation) { Render(); return; }
        DuplicateOperation(op.Id);
    }

    private void DuplicateOperation(Guid id)
    {
        int at = _document.CamOperations.FindIndex(o => o.Id == id);
        if (at < 0) return;
        var copy = _document.CamOperations[at].CopyFor(_document.CamOperations[at].ShapeId);
        RememberChange();
        _document.CamOperations.Insert(at + 1, copy);
        ShowOperation(copy.Id);
        Render();
        StatusText.Text = $"Operationen är kopierad ({CamTree.KindLabel(copy.Kind)}). Byt fräs eller värden på kopian och klicka Spara CAM.";
    }

    private void OperationUp_Click(object sender, RoutedEventArgs e) => MoveOperation(-1);
    private void OperationDown_Click(object sender, RoutedEventArgs e) => MoveOperation(1);

    /// <summary>Runs the shown operation one step earlier or later among its shape's (facing stays first, outside contours last).</summary>
    private void MoveOperation(int step)
    {
        if (_selected is null || !KeepOperationEdits() || ActiveOperation() is not { } op || op == _draftOperation) { Render(); return; }
        var own = CamSecondPass.RunOrder(_document.CamOperations, _selected.Id).ToList();
        int at = own.IndexOf(op), to = at + step;
        if (at < 0 || to < 0 || to >= own.Count || !SameClass(op, own[to])) return;
        RememberChange();
        int a = _document.CamOperations.IndexOf(op), b = _document.CamOperations.IndexOf(own[to]);
        (_document.CamOperations[a], _document.CamOperations[b]) = (_document.CamOperations[b], _document.CamOperations[a]);
        _activeOperation = op.Id;
        Render();
        StatusText.Text = $"{CamTree.KindLabel(op.Kind)} körs nu som nummer {to + 1} på formen.";
    }

    private void RemoveOperation(Guid id)
    {
        var op = _document.CamOperations.FirstOrDefault(o => o.Id == id);
        if (op is null) return;
        RememberChange();
        _document.CamOperations.Remove(op);
        if (_shownOperation.Operation == id) { _camDirty = false; _shownOperation = default; }
        int left = _document.CamOperations.Count(o => o.ShapeId == op.ShapeId);
        Render();
        StatusText.Text = $"{CamTree.KindLabel(op.Kind)} borttagen." + (left > 0 ? $" Formen har {left} operation{(left == 1 ? "" : "er")} kvar." : "");
    }
}
