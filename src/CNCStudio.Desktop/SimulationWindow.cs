using System.Diagnostics;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Threading;
using CNCStudio.Core;
using CNCStudio.Core.GCode;

namespace CNCStudio.Desktop;

/// <summary>
/// Simulering: plays the loaded program on a clock (<see cref="GCodePlayback"/>) without sending anything to the
/// machine. The main window's machine view and 3D view follow the clock exactly as they follow the real machine
/// during a run – what has run in orange, the material cut away in 3D, the tool where the program is.
/// Play/pause, speed, a time slider and stepping line by line.
/// </summary>
public sealed class SimulationWindow : Window
{
    private static readonly SolidColorBrush Ink = B(0xE8, 0xF1, 0xFA), Soft = B(0xB9, 0xCB, 0xDD), Muted = B(0x8C, 0xA3, 0xBA),
        Card = B(0x1C, 0x2A, 0x39), Warn = B(0xFF, 0xD3, 0x9F), Play = B(0x2E, 0x7A, 0x4A), Plain = B(0x34, 0x47, 0x5A);
    private static readonly double[] Speeds = { 1, 2, 5, 10, 20, 50, 100, 200, 500, 1000 };

    private readonly MainWindow _main;
    private readonly GCodePlayback _playback;
    private readonly IReadOnlyList<string> _lines;
    private readonly Slider _slider = new() { Minimum = 0, IsMoveToPointEnabled = true, Margin = new Thickness(0, 4, 0, 4) };
    private readonly Button _play;
    private readonly ComboBox _speed = new() { Width = 80, Margin = new Thickness(8, 0, 0, 0) };
    private readonly TextBlock _time = new() { FontFamily = new FontFamily("Consolas"), Foreground = Ink, FontSize = 13 };
    private readonly TextBlock _line = new() { FontFamily = new FontFamily("Consolas"), Foreground = Soft, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly TextBlock _where = new() { FontFamily = new FontFamily("Consolas"), Foreground = Ink };
    private readonly DispatcherTimer _timer = new(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(33) };
    private readonly Stopwatch _clock = new();
    private double _seconds;
    private bool _playing, _settingSlider;

    public SimulationWindow(MainWindow main, GCodePlayback playback, string name, IReadOnlyList<string> lines)
    {
        _main = main; _playback = playback; _lines = lines;
        Title = "Simulering – " + name;
        Width = 560; SizeToContent = SizeToContent.Height; ResizeMode = ResizeMode.CanMinimize;
        WindowStartupLocation = WindowStartupLocation.CenterOwner; ShowInTaskbar = false;
        Background = B(0x17, 0x21, 0x2C); Foreground = Ink; FontFamily = new FontFamily("Segoe UI");

        _play = Btn("▶ Spela", Play);
        _play.Click += (_, _) => SetPlaying(!_playing);
        var start = Btn("⏮", Plain); start.ToolTip = "Till början"; start.Click += (_, _) => { SetPlaying(false); Seek(0); };
        var end = Btn("⏭", Plain); end.ToolTip = "Till slutet"; end.Click += (_, _) => { SetPlaying(false); Seek(_playback.TotalSeconds); };
        var prev = Btn("◀ Rad", Plain); prev.ToolTip = "Till början av raden, eller föregående rad om du redan står där"; prev.Click += (_, _) => Step(-1);
        var next = Btn("Rad ▶", Plain); next.ToolTip = "Till nästa rad med en rörelse"; next.Click += (_, _) => Step(1);
        foreach (var s in Speeds) _speed.Items.Add(s.ToString(CultureInfo.InvariantCulture) + "×");
        _speed.SelectedIndex = Array.IndexOf(Speeds, 10.0);
        _speed.ToolTip = "Hur mycket snabbare än i verkligheten programmet spelas upp";

        _slider.Maximum = Math.Max(_playback.TotalSeconds, 0.001);
        _slider.ValueChanged += (_, e) => { if (!_settingSlider) Seek(e.NewValue, force: false); };
        _slider.AddHandler(Thumb.DragCompletedEvent, new DragCompletedEventHandler((_, _) => Seek(_slider.Value)));
        _slider.PreviewMouseLeftButtonUp += (_, _) => Seek(_slider.Value);

        var notes = new StackPanel();
        notes.Children.Add(Note("Ingenting skickas till maskinen. Maskinvyn och 3D-vyn visar programmet som om det kördes: det körda i orange, " +
                                "materialet som fräses bort i 3D och fräsen där programmet är.", Soft));
        if (_playback.FeedAssumed)
            notes.Children.Add(Note($"Programmet har rörelser innan någon matning (F) är angiven – de räknas med {GCodePlayback.AssumedFeed:0} mm/min.", Warn));
        notes.Children.Add(Note("Tiden räknas utan acceleration, med maskinens snabbhastigheter ($110–$112) för G0 – en verklig körning tar oftast något längre.", Muted));

        var topmost = new CheckBox { Content = "Alltid överst", Foreground = Ink, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 0, 0) };
        topmost.Checked += (_, _) => Topmost = true; topmost.Unchecked += (_, _) => Topmost = false;
        var close = Btn("Stäng simuleringen", Plain); close.IsCancel = true; close.Click += (_, _) => Close();

        Content = new StackPanel { Margin = new Thickness(16), Children =
        {
            new TextBlock { Text = "SIMULERING", FontSize = 18, FontWeight = FontWeights.Bold },
            new TextBlock { Text = name, Foreground = Soft, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 0, 0, 8) },
            Section("UPPSPELNING", new StackPanel { Children =
            {
                new WrapPanel { Children = { start, prev, _play, next, end, new TextBlock { Text = "Hastighet", Foreground = Soft, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 0, 0) }, _speed } },
                _slider,
                _time,
            } }),
            Section("PROGRAMMET", new StackPanel { Children = { _line, _where } }),
            notes,
            new WrapPanel { Margin = new Thickness(0, 10, 0, 0), Children = { close, topmost } },
        } };

        _timer.Tick += (_, _) => Tick();
        Loaded += (_, _) => Seek(0);
        Closed += (_, _) => _timer.Stop();
        KeyDown += (_, e) => { if (e.Key == System.Windows.Input.Key.Space) { SetPlaying(!_playing); e.Handled = true; } };
    }

    private double Speed => _speed.SelectedIndex >= 0 ? Speeds[_speed.SelectedIndex] : 10;

    private void SetPlaying(bool playing)
    {
        if (playing && _seconds >= _playback.TotalSeconds - 1e-9) Seek(0);     // at the end: play from the start
        _playing = playing;
        _play.Content = playing ? "❚❚ Paus" : "▶ Spela";
        if (playing) { _clock.Restart(); _timer.Start(); }
        else { _timer.Stop(); _clock.Stop(); Seek(_seconds); }               // a full redraw where it stopped
    }

    private void Tick()
    {
        double elapsed = _clock.Elapsed.TotalSeconds; _clock.Restart();
        double t = _seconds + elapsed * Speed;
        if (t >= _playback.TotalSeconds) { Seek(_playback.TotalSeconds); SetPlaying(false); return; }
        Seek(t, force: false);
    }

    private void Step(int direction)
    {
        SetPlaying(false);
        var here = _playback.At(_seconds);
        int line = here.LineIndex;
        if (direction > 0)
        {
            // The next line that moves, after the current one.
            int i = Math.Min(here.Index, _playback.Moves.Count - 1);
            while (i < _playback.Moves.Count && _playback.Moves[i].LineIndex <= line) i++;
            Seek(i >= _playback.Moves.Count ? _playback.TotalSeconds : _playback.TimeAt(i));
        }
        else
        {
            double lineStart = _playback.TimeAtLine(line);
            if (_seconds > lineStart + 1e-6) { Seek(lineStart); return; }
            int i = Math.Min(here.Index, _playback.Moves.Count) - 1;
            while (i >= 0 && _playback.Moves[i].LineIndex >= line) i--;
            Seek(i < 0 ? 0 : _playback.TimeAtLine(_playback.Moves[i].LineIndex));
        }
    }

    /// <summary>Moves the clock to <paramref name="seconds"/> and shows it here and in the main window's views.</summary>
    private void Seek(double seconds, bool force = true)
    {
        _seconds = Math.Clamp(seconds, 0, _playback.TotalSeconds);
        if (!_main.SimShow(_seconds, force)) { Close(); return; }   // the program changed or a real run started
        _settingSlider = true;
        try { _slider.Value = _seconds; } finally { _settingSlider = false; }
        var p = _playback.At(_seconds);
        _time.Text = $"{Clock(_seconds)} av {Clock(_playback.TotalSeconds)}   ({(_playback.TotalSeconds > 0 ? _seconds / _playback.TotalSeconds * 100 : 0):0}%)";
        int moving = Math.Min(p.Index, _playback.Moves.Count - 1);
        var m = moving >= 0 ? _playback.Moves[moving] : default;
        string code = p.LineIndex >= 0 && p.LineIndex < _lines.Count ? _lines[p.LineIndex].Trim() : "";
        _line.Text = p.LineIndex >= 0 ? $"Rad {p.LineIndex + 1} av {_lines.Count}:  {code}" : "Programmet har inga rörelser.";
        string F(double v) => v.ToString("0.000", CultureInfo.InvariantCulture).PadLeft(9);
        string how = p.Index >= _playback.Moves.Count ? "klart" : m.Rapid ? "snabbförflyttning (G0)" : $"matning {(m.Feed > 0 ? m.Feed : GCodePlayback.AssumedFeed):0} mm/min";
        _where.Text = $"X{F(p.X)}  Y{F(p.Y)}  Z{F(p.Z)}   {how}";
    }

    private static string Clock(double seconds)
    {
        var t = TimeSpan.FromSeconds(Math.Max(0, seconds));
        return t.TotalHours >= 1 ? $"{(int)t.TotalHours}:{t.Minutes:00}:{t.Seconds:00}" : $"{t.Minutes}:{t.Seconds:00}";
    }

    private static TextBlock Note(string text, Brush color) =>
        new() { Text = text, Foreground = color, FontSize = 11, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 4) };

    private static Border Section(string title, UIElement content) => new()
    {
        Background = Card, CornerRadius = new CornerRadius(5), Padding = new Thickness(10, 8, 10, 8), Margin = new Thickness(0, 0, 0, 10),
        Child = new StackPanel { Children = { new TextBlock { Text = title, FontWeight = FontWeights.Bold, FontSize = 11.5, Foreground = B(0xA5, 0xC0, 0xD9), Margin = new Thickness(0, 0, 0, 6) }, content } }
    };

    private static Button Btn(string text, Brush background) => new()
    {
        Content = text, Padding = new Thickness(12, 5, 12, 5), Margin = new Thickness(0, 0, 6, 0), MinWidth = 40,
        Foreground = Brushes.White, Background = background, BorderBrush = B(0x50, 0x67, 0x83)
    };

    private static SolidColorBrush B(byte r, byte g, byte b) { var s = new SolidColorBrush(Color.FromRgb(r, g, b)); s.Freeze(); return s; }
}
