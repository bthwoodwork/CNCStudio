using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using CNCStudio.Core;
using CNCStudio.Core.GCode;

namespace CNCStudio.Desktop;

/// <summary>
/// Simulering: the loaded program played on a clock (<see cref="SimulationWindow"/>), with nothing sent to the machine.
/// The clock sets the same run position a real run's status reports set (<c>_jobPathIndex</c>, <c>_jobPathFraction</c>,
/// <c>_jobToolWork</c>), so the machine view's done/remaining path, the 3D path and the material cut away in 3D work as
/// during a run. A marker shows the simulated tool in the machine view. Closing the window puts the views back.
/// </summary>
public partial class MainWindow
{
    private static readonly Brush SimToolBrush = FrozenBrush(0x5A, 0xE0, 0xC8);

    private SimulationWindow? _simWindow;
    private GCodePlayback? _sim;
    private DateTime _simDrawnAt;
    private Canvas? _simMarker;

    internal bool Simulating => _sim is not null;

    /// <summary>The loaded file cannot run with GRBL; it was loaded only to be simulated.</summary>
    private bool _loadedForSimulationOnly;

    /// <summary>For the buttons that send the program to the machine: refuses (and says why) when it is only for simulation.</summary>
    private bool SimulationOnlyRefused(string what)
    {
        if (!_loadedForSimulationOnly || _jobLines is null) return false;
        Error($"{what}: filen är laddad bara för simulering – GRBL kan inte köra den. Spara den med en GRBL-postprocessor och öppna den igen.");
        return true;
    }

    /// <summary>A G-code file GRBL cannot run (M6, canned cycles …), loaded as it is only to be simulated.</summary>
    private void LoadForSimulationOnly(string text, string name, string? path)
    {
        var lines = text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        if (GCodePath.Parse(lines).Count == 0) { Error($"\"{name}\" har inga rörelser att simulera."); return; }
        _jobLines = lines;
        _jobName = name;
        _loadedJob = null; _loadedJobs = null; _loadedStockTop = null; _nextProgramNumber = null;
        _loadedExternalPath = path; _loadedExternal = true; _loadedForSimulationOnly = true;
        _loadedEstimate = null;
        JobInfoText.Text = $"{name}: {lines.Length} rader – laddad bara för simulering (GRBL kan inte köra den). Klicka Simulera…";
        JobProgressBar.Value = 0; JobProgressText.Text = "";
        UpdateJobButtons();
        if (_machineView) RenderMachine(refreshCam: false);
        _jobToolWork = null; Update3DJob();
        Simulate_Click(this, new RoutedEventArgs());
    }

    /// <summary>
    /// A project without material has nothing to cut in the 3D view: offer material for the program – from the file's
    /// STOCK/BLOCK or its extent. False when the user declined (the simulation then runs without material).
    /// </summary>
    private void OfferSimulationStock()
    {
        if (_document.HasMaterial || _jobLines is null) return;
        if (GCodeHints.Stock(_jobLines, JobPath) is not SimulationStock s) return;
        string F0(double v) => v.ToString("0.#", CultureInfo.InvariantCulture);
        string zero = s.WorkZero == WorkZero.Center ? "materialets mitt" : "materialets främre vänstra hörn";
        if (AppDialog.Show(this,
                $"Projektet har inget material, så 3D-vyn har inget att fräsa bort.\n\n" +
                $"Lägga till material för simuleringen: {F0(s.Width)} × {F0(s.Length)} × {F0(s.Thickness)} mm (från {s.Source}), " +
                $"med X0 Y0 i {zero} och Z0 på ovansidan?\n\nDet ändrar projektet – ångra med Ctrl+Z.",
                "Simulera", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.Yes) != MessageBoxResult.Yes) return;
        RememberChange();
        _document.MaterialWidth = s.Width; _document.MaterialHeight = s.Length; _document.MaterialThickness = s.Thickness;
        _document.WorkZero = s.WorkZero;
        _document.HasMaterial = true;
        SyncMetadata(); SyncWorkZero();
        if (_machineView) RenderMachine(refreshCam: false); else Render();
    }

    private void Simulate_Click(object sender, RoutedEventArgs e)
    {
        if (_runner is not null) { Error("Ett program körs på maskinen – simulera när det är klart."); return; }
        if (!HasJobPath) { Error("Ladda ett program först – från projektet eller en G-code-fil."); return; }
        if (_simWindow is not null) { _simWindow.Activate(); return; }
        OfferSimulationStock();
        var m = _document.Machine;
        double rapidXY = m.MaxRateX is double rx && m.MaxRateY is double ry ? Math.Min(rx, ry) : RunTimeEstimator.AssumedRapidXY;
        _sim = new GCodePlayback(JobPath, rapidXY, m.MaxRateZ ?? RunTimeEstimator.AssumedRapidZ);
        if (_workspace != Workspace.Machine) SetWorkspace(Workspace.Machine);
        else if (_machineView) RenderMachine(refreshCam: false);   // adds the simulation's tool marker
        _simWindow = new SimulationWindow(this, _sim, _jobName ?? "Program", _jobLines!) { Owner = this };
        _simWindow.Closed += (_, _) => { _simWindow = null; EndSimulation(); };
        _simWindow.Show();
        StatusText.Text = "Simulering – ingenting skickas till maskinen.";
    }

    /// <summary>
    /// Shows the program <paramref name="seconds"/> in. The whole path is redrawn at most a few times a second
    /// (big programs have hundreds of thousands of moves); <paramref name="force"/> redraws now. False when the
    /// simulation no longer applies: another program was loaded or a real run started.
    /// </summary>
    internal bool SimShow(double seconds, bool force)
    {
        if (_sim is not GCodePlayback sim || _runner is not null || !ReferenceEquals(sim.Moves, JobPath)) return false;
        var p = sim.At(seconds);
        _jobPathIndex = p.Index; _jobPathFraction = p.Fraction;
        _jobToolWork = new[] { p.X, p.Y, p.Z };
        UpdateSimMarker(p);
        double every = Math.Clamp(sim.Moves.Count / 800.0, 100, 500);   // ms between full redraws
        var now = DateTime.UtcNow;
        if (force || (now - _simDrawnAt).TotalMilliseconds >= every)
        {
            _simDrawnAt = now;
            UpdateJobPathGeometry();   // the 2D split and, through it, the 3D path and material
        }
        return true;
    }

    /// <summary>Back to the views without a run: the planned result, no simulated tool.</summary>
    private void EndSimulation()
    {
        if (_sim is null) return;
        _sim = null;
        _simWindow?.Close();
        if (_simMarker is not null) { MachineCanvas.Children.Remove(_simMarker); _simMarker = null; }
        if (_runner is null) { _jobPathIndex = 0; _jobPathFraction = 0; _jobToolWork = null; }
        UpdateJobPathGeometry();
        StatusText.Text = "Simuleringen är stängd.";
    }

    /// <summary>Called from AddJobPath (every machine-view redraw): the marker for the simulated tool.</summary>
    private void AddSimMarker()
    {
        _simMarker = null;
        if (_sim is null) return;
        double s = 1 / _zoom;
        var c = new Canvas { IsHitTestVisible = false };
        c.Children.Add(new Ellipse { Width = 22 * s, Height = 22 * s, Fill = new SolidColorBrush(Color.FromArgb(45, 0x5A, 0xE0, 0xC8)),
            Stroke = SimToolBrush, StrokeThickness = 1.5 * s, Margin = new Thickness(-11 * s, -11 * s, 0, 0) });
        c.Children.Add(new Line { X1 = -16 * s, X2 = 16 * s, Stroke = SimToolBrush, StrokeThickness = 1 * s });
        c.Children.Add(new Line { Y1 = -16 * s, Y2 = 16 * s, Stroke = SimToolBrush, StrokeThickness = 1 * s });
        var label = new TextBlock { FontSize = 10.5 * s, Foreground = SimToolBrush, FontWeight = FontWeights.SemiBold, Margin = new Thickness(13 * s, 9 * s, 0, 0) };
        c.Children.Add(label);
        c.Tag = label;
        Panel.SetZIndex(c, 101);
        MachineCanvas.Children.Add(c);
        _simMarker = c;
        if (_jobToolWork is { Length: >= 3 } w) UpdateSimMarker(new PlaybackPoint(_jobPathIndex, _jobPathFraction, w[0], w[1], w[2], -1));
    }

    private void UpdateSimMarker(PlaybackPoint p)
    {
        if (_simMarker is null) return;
        var at = WorkToMachineView(p.X, p.Y);
        Canvas.SetLeft(_simMarker, at.X); Canvas.SetTop(_simMarker, at.Y);
        if (_simMarker.Tag is TextBlock label)
            label.Text = "Simulering  Z " + p.Z.ToString("0.00", CultureInfo.InvariantCulture);
    }
}
