using System.Windows;
using System.Windows.Controls;
using CNCStudio.Core;
using CNCStudio.Core.Grbl;

namespace CNCStudio.Desktop;

/// <summary>Sparade platser: a button per place in the machine panel (Fräsbyte, Parkering …), managed in Maskin → Platser….</summary>
public partial class MainWindow
{
    private SavedLocations _locations = new();

    private string? LocationsPath => _document.Machine.Id is string id ? AppStorage.Current.Machines.LocationsPath(id) : null;

    private void RefreshLocations()
    {
        if (LocationsPanel is null) return;
        _locations = LocationsPath is string p ? SavedLocations.Load(p) : new SavedLocations();
        LocationsPanel.Children.Clear();
        foreach (var l in _locations.Locations)
        {
            var (tx, ty) = TablePoint.FromMachine(l.X, l.Y, TableSettings);
            var b = new Button { Content = l.Name, Tag = l, Margin = new Thickness(2), Padding = new Thickness(8, 3, 8, 3),
                ToolTip = $"Gå till {l.Name}: Z upp, sedan X {tx:0.#} Y {ty:0.#} mm från hemhörnet" + (l.Z is double z ? $", Z ned {-z:0.#} mm från toppen" : ", Z stannar uppe") + "." };
            b.Click += GoToLocation_Click;
            LocationsPanel.Children.Add(b);
        }
        LocationsHint.Visibility = _locations.Locations.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>The tool's machine position now: MPos, or WPos + WCO.</summary>
    private double[]? CurrentMachinePosition()
    {
        var st = Grbl?.LastStatus;
        if (st?.MPos is { Length: >= 3 } m) return m;
        if (st?.WPos is { Length: >= 3 } w && _lastWco is { Length: >= 3 } o) return new[] { w[0] + o[0], w[1] + o[1], w[2] + o[2] };
        return null;
    }

    private async void GoToLocation_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is not SavedLocation l) return;
        if (_runner is not null || _macroRunner is not null) { Error("Ett program eller makro körs – vänta tills det är klart."); return; }
        if (RequireIdle("Gå till " + l.Name) is not GrblClient g) return;
        if (!_homedThisSession) { Error("Kör homing först – platserna är i maskinkoordinater, som är kända först efter homing."); return; }
        IReadOnlyList<string> lines;
        try { lines = SavedLocations.GoTo(l, JogLimits); }
        catch (ArgumentException ex) { Error($"{l.Name}: {ex.Message} Ändra platsen under Maskin → Platser…."); return; }
        JogStatusText.Text = $"Går till {l.Name} (Z lyfts först) …";
        foreach (var line in lines)
            if (!await SendAsync(g, line)) return;
        JogStatusText.Text = $"Går till {l.Name}.";
    }

    /// <summary>The machine's $23/$130/$131 for mm-from-the-home-corner: read from the machine when connected, else its profile.</summary>
    private IReadOnlyDictionary<int, double> TableSettings => TablePoint.SettingsOf(JogLimits);

    private GoToTableWindow? _goToTable;

    /// <summary>Gå till ▾ → En punkt på bordet…: X/Y in mm from the home corner, as the rulers and Material på bordet.</summary>
    private void GoToTablePoint_Click(object sender, RoutedEventArgs e)
    {
        if (_goToTable is { IsLoaded: true }) { _goToTable.Activate(); return; }
        var m = _document.Machine;
        _goToTable = new GoToTableWindow(new GoToTableWindow.Hooks(
            Table: () => TableSettings,
            Margin: () => JogLimits.LimitMarginMm,
            MachinePosition: () => _homedThisSession ? CurrentMachinePosition() : null,
            MaterialZero: () => _document.HasMaterial ? WorkZeroPlacement.PointFromHome(_document) : null,
            MaterialZeroName: _document.WorkZero == WorkZero.Center ? "Materialets mitt" : "Materialets främre vänstra hörn",
            HomeCornerName: CornerName(m.HomeCorner),
            Move: MoveToTablePoint)) { Owner = this };
        _goToTable.Closed += (_, _) => _goToTable = null;
        _goToTable.Show();
    }

    /// <summary>Sends the way to a table point (Z up, across). Null when sent, otherwise why not.</summary>
    private async Task<string?> MoveToTablePoint(IReadOnlyList<string> lines, string where)
    {
        if (_runner is not null || _macroRunner is not null) return "Ett program eller makro körs – vänta tills det är klart.";
        if (Grbl is null) return "Inte ansluten till maskinen.";
        if (RequireIdle("Gå till") is not GrblClient g) return JogStatusText.Text;
        if (!_homedThisSession) return "Kör homing först – maskinkoordinaterna är kända först efter homing.";
        JogStatusText.Text = $"Går till {where} (Z lyfts först) …";
        foreach (var line in lines)
            if (!await SendAsync(g, line)) return JogStatusText.Text;
        JogStatusText.Text = $"Går till {where}.";
        return null;
    }

    private void ManageLocations_Click(object sender, RoutedEventArgs e)
    {
        if (LocationsPath is not string path) { Error("Välj en maskin först (Maskin → Maskiner…)."); return; }
        var w = new LocationsWindow(SavedLocations.Load(path), JogLimits, _document.Machine.Name, CurrentMachinePosition, TableSettings) { Owner = this };
        if (w.ShowDialog() != true) return;
        try { w.Result.Save(path); }
        catch (Exception ex) { Error("Platserna kunde inte sparas: " + ex.Message); return; }
        RefreshLocations();
        StatusText.Text = $"{w.Result.Locations.Count} sparade platser för {_document.Machine.Name}.";
    }
}
