using System.Globalization;
using System.Windows;
using CNCStudio.Core;

namespace CNCStudio.Desktop;

/// <summary>
/// Where X0 Y0 is set on the machine and where the project's material lies on the table: when they differ, the views show
/// the tool beside the material (the machine still cuts at the zero that was set – the start check reads it from GRBL).
/// Maskinstyrning then says so and offers to move the material in the project to the zero (Nolla vid materialet does the
/// opposite: the zero to the material).
/// </summary>
public partial class MainWindow
{
    /// <summary>How far (mm, on the table) the zero set on the machine is from the material's zero point as drawn; null when unknown.</summary>
    private (double Dx, double Dy)? ZeroMismatch()
    {
        if (!_document.HasMaterial || !_homedThisSession || Grbl is null || _lastWco is not { Length: >= 2 } wco) return null;
        // The work zero is where the machine stands at work X0 Y0: MPos = WCO.
        var (zx, zy, _, _) = ToolOnTable(new[] { wco[0], wco[1], 0.0 });
        var (dx, dy) = _document.FromWork(0, 0);                 // the zero point on the drawn material (design coordinates)
        return (zx - (_document.Stock.X + dx), zy - (_document.Stock.Y + dy));
    }

    private (double, double)? _shownMismatch;

    /// <summary>On every status report: the notice in Maskinstyrning shows only when they are more than 1 mm apart.</summary>
    private void UpdateZeroMatch()
    {
        if (ZeroMatchPanel is null) return;
        var d = ZeroMismatch();
        double dist = d is { } m ? Math.Sqrt(m.Dx * m.Dx + m.Dy * m.Dy) : 0;
        if (d is null || dist < 1)
        {
            if (ZeroMatchPanel.Visibility != Visibility.Collapsed) ZeroMatchPanel.Visibility = Visibility.Collapsed;
            _shownMismatch = null;
            return;
        }
        var rounded = (Math.Round(d.Value.Dx), Math.Round(d.Value.Dy));
        if (_shownMismatch == rounded && ZeroMatchPanel.Visibility == Visibility.Visible) return;
        _shownMismatch = rounded;
        string where = _document.WorkZero == WorkZero.Center ? "mitt" : "främre vänstra hörn";
        string F(double v) => v.ToString("0", CultureInfo.InvariantCulture);
        ZeroMatchText.Text = $"X0 Y0 är satt {F(dist)} mm från materialets {where} i projektet. Maskinen fräser där du satt nollan – " +
                             "men vyerna visar fräsen bredvid materialet, och fastspänningarna kontrolleras mot fel plats.";
        bool locked = _document.Stock.Locked;
        MoveStockToZeroButton.IsEnabled = !locked;
        MoveStockToZeroButton.ToolTip = locked
            ? "Materialet är låst på bordet (Material på bordet → Lås materialet). Lås upp det först."
            : "Flyttar materialet i projektet (Material på bordet) så att dess nollpunkt hamnar där du satt X0 Y0. Maskinen rör sig inte och G-coden ändras inte.";
        ZeroMatchPanel.Visibility = Visibility.Visible;
    }

    private void MoveStockToZero_Click(object sender, RoutedEventArgs e)
    {
        if (ZeroMismatch() is not { } d) return;
        if (_document.Stock.Locked) { Error("Materialet är låst på bordet – lås upp det under Material på bordet först."); return; }
        RememberChange();
        _document.Stock.X = Math.Round(_document.Stock.X + d.Dx, 2);
        _document.Stock.Y = Math.Round(_document.Stock.Y + d.Dy, 2);
        ShowStockFields();
        Render();
        if (_machineView && MachineCanvas is not null) RenderMachine(refreshCam: false);
        _shownMismatch = null;
        UpdateZeroMatch();
        StatusText.Text = MachineSetupValidation.StockProblem(_document) is string problem
            ? "Materialet flyttat till nollpunkten – men " + problem
            : "Materialet är flyttat så att dess nollpunkt ligger där X0 Y0 är satt. Spara projektet för att behålla placeringen.";
    }
}
