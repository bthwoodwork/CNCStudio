using System.Windows;

namespace CNCStudio.Desktop;

/// <summary>2D/3D switch. The 3D view follows the current CAM report and is not rebuilt while dragging.</summary>
public partial class MainWindow
{
    private bool _show3D;

    private void Toggle3D_Click(object sender, RoutedEventArgs e) => Set3D(!_show3D);

    private void Set3D(bool on)
    {
        _show3D = on;
        View3DPanel.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
        // The 2D drawing lies under the 3D view. WPF redraws everything under a changed area, so with the drawing
        // visible every 3D frame also redrew all of it (~5 frames/s for a large job). Hidden keeps its size and layout.
        Viewport.Visibility = on ? Visibility.Hidden : Visibility.Visible;
        View3DToggle.Content = on ? "2D" : "3D";
        View3DToggle.ToolTip = on ? "Tillbaka till 2D-ritningen (F4)" : "Visa 3D-vy med simulerat material och banor (F4)";
        View3DMenuItem.IsChecked = on;
        if (on) Update3D();
        StatusText.Text = on
            ? "3D-vy: simulerat material och banor. Höger musknapp roterar, hjulet zoomar."
            : "2D-ritning.";
    }

    /// <summary>Projekt och material → Dölj materialet i vyn: the toolpaths of every operation without the material over
    /// them – a dashed edge in 2D (Design and Maskin), nothing in 3D. Only the views; the project is not changed.</summary>
    private bool _hideStockInView;

    private void HideStock_Changed(object sender, RoutedEventArgs e)
    {
        _hideStockInView = HideStockBox?.IsChecked == true;
        if (View3DPanel is not null) View3DPanel.HideStock = _hideStockInView;
        if (StatusText is not null)
            StatusText.Text = _hideStockInView ? "Materialet är dolt i vyn – bara ritningen och körbanorna visas." : "Materialet visas i vyn.";
        Render();
        if (_machineView && MachineCanvas is not null) RenderMachine(refreshCam: false);
    }

    private void Update3D()
    {
        if (!_show3D || View3DPanel is null) return;
        if (!_document.HasMaterial) { View3DPanel.ShowEmpty(_document); Update3DTool(); return; }   // only the machine table (and the tool) without material
        View3DPanel.Show(_document, ViewReport());
        Update3DJob();
        Update3DTool();
    }

    /// <summary>The material dragged in the 3D view: one undo step, then everything (2D, Maskin, CAM) follows.</summary>
    private void MoveStockFrom3D(double x, double y)
    {
        RememberChange();
        _document.Stock.X = x; _document.Stock.Y = y;
        ShowStockFields();
        Render();
    }
}
