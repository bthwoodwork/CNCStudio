using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using CNCStudio.Core.Grbl;

namespace CNCStudio.Desktop;

/// <summary>
/// Gå till en punkt på bordet: X and Y in mm from the home corner – the measure of the rulers in Maskin, Material på
/// bordet and the tool marker – instead of GRBL's negative machine coordinates. Shows where the tool is in the same
/// measure, and fills in the material's zero or the tool's position with one click. Z is lifted first (G53).
/// </summary>
public sealed class GoToTableWindow : Window
{
    private static readonly SolidColorBrush Ink = B(0xE8, 0xF1, 0xFA), Muted = B(0x8C, 0xA3, 0xBA), Bad = B(0xFF, 0x7A, 0x86), Card = B(0x1C, 0x2A, 0x39);

    /// <summary>What the window needs from the main window.</summary>
    public sealed record Hooks(
        Func<IReadOnlyDictionary<int, double>> Table,
        Func<double> Margin,
        Func<double[]?> MachinePosition,
        Func<(double X, double Y)?> MaterialZero,
        string MaterialZeroName,
        string HomeCornerName,
        Func<IReadOnlyList<string>, string, Task<string?>> Move);

    private readonly Hooks _h;
    private readonly TextBox _x = Box(), _y = Box();
    private readonly TextBlock _here = new() { FontFamily = new FontFamily("Consolas"), Foreground = Ink };
    private readonly TextBlock _status = new() { Foreground = Muted, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 0) };
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(250) };

    public GoToTableWindow(Hooks hooks)
    {
        _h = hooks;
        Title = "Gå till en punkt på bordet";
        Width = 430; SizeToContent = SizeToContent.Height; ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterOwner; ShowInTaskbar = false;
        Background = B(0x17, 0x21, 0x2C); Foreground = Ink; FontFamily = new FontFamily("Segoe UI");

        var material = Btn("Materialets nollpunkt", B(0x34, 0x47, 0x5A));
        material.ToolTip = $"{hooks.MaterialZeroName} enligt Material på bordet – där X0 Y0 hamnar om du nollar vid materialet.";
        material.Click += (_, _) =>
        {
            if (_h.MaterialZero() is not { } p) { _status.Text = "Projektet har inget material på bordet."; return; }
            _x.Text = F(p.X); _y.Text = F(p.Y); _status.Text = $"{hooks.MaterialZeroName} enligt placeringen.";
        };
        var tool = Btn("Där fräsen står", B(0x34, 0x47, 0x5A));
        tool.Click += (_, _) =>
        {
            if (Here() is not { } p) { _status.Text = "Fräsens position är okänd – anslut och homa maskinen."; return; }
            _x.Text = F(p.X); _y.Text = F(p.Y); _status.Text = "Fräsens läge nu.";
        };
        var go = Btn("Gå dit", B(0x2E, 0x7D, 0xD7)); go.IsDefault = true; go.FontWeight = FontWeights.SemiBold;
        go.Click += async (_, _) => await Go();
        var close = Btn("Stäng", B(0x34, 0x47, 0x5A)); close.IsCancel = true; close.Click += (_, _) => Close();

        var fields = new Grid { Margin = new Thickness(0, 4, 0, 0) };
        fields.ColumnDefinitions.Add(new ColumnDefinition()); fields.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(10) }); fields.ColumnDefinitions.Add(new ColumnDefinition());
        var fx = Labeled("X (mm från hemhörnet)", _x); var fy = Labeled("Y (mm från hemhörnet)", _y);
        Grid.SetColumn(fy, 2); fields.Children.Add(fx); fields.Children.Add(fy);

        Content = new StackPanel { Margin = new Thickness(16), Children =
        {
            new TextBlock { Text = "GÅ TILL EN PUNKT PÅ BORDET", FontSize = 16, FontWeight = FontWeights.Bold },
            new TextBlock { Foreground = Muted, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 8),
                Text = $"Samma mått som linjalerna i maskinvyn och Material på bordet: positiva mm från hemhörnet ({hooks.HomeCornerName}). " +
                       "CNC Studio räknar om till maskinkoordinater. Z lyfts först, sedan går fräsen dit i sidled." },
            new Border { Background = Card, CornerRadius = new CornerRadius(5), Padding = new Thickness(10, 8, 10, 8), Child = new StackPanel { Children =
            {
                new TextBlock { Text = "FRÄSEN STÅR NU", FontWeight = FontWeights.Bold, FontSize = 11.5, Foreground = B(0xA5, 0xC0, 0xD9), Margin = new Thickness(0, 0, 0, 4) },
                _here
            } } },
            fields,
            new WrapPanel { Margin = new Thickness(0, 8, 0, 0), Children = { material, tool } },
            _status,
            new WrapPanel { Margin = new Thickness(0, 12, 0, 0), Children = { go, close } },
        } };
        _timer.Tick += (_, _) => ShowHere();
        Loaded += (_, _) => { _timer.Start(); ShowHere(); _x.Focus(); };
        Closed += (_, _) => _timer.Stop();
    }

    private (double X, double Y)? Here() =>
        _h.MachinePosition() is { Length: >= 2 } m ? TablePoint.FromMachine(m[0], m[1], _h.Table()) : null;

    private void ShowHere() =>
        _here.Text = Here() is { } p ? $"X {F(p.X),8}   Y {F(p.Y),8}  mm från hemhörnet" : "okänt – anslut och homa maskinen";

    private async Task Go()
    {
        if (!P(_x, out var x) || !P(_y, out var y)) { Fail("Skriv X och Y som tal i mm från hemhörnet."); return; }
        IReadOnlyList<string> lines;
        try { lines = TablePoint.GoTo(x, y, _h.Table(), _h.Margin()); }
        catch (ArgumentException ex) { Fail(ex.Message); return; }
        _status.Foreground = Muted; _status.Text = $"Går till X {F(x)} Y {F(y)} från hemhörnet …";
        var problem = await _h.Move(lines, $"X {F(x)} Y {F(y)} från hemhörnet");
        if (problem is not null) Fail(problem);
        else { _status.Foreground = Muted; _status.Text = $"Går till X {F(x)} Y {F(y)} från hemhörnet (Z lyftes först)."; }
    }

    private void Fail(string text) { _status.Foreground = Bad; _status.Text = text; }

    private static bool P(TextBox t, out double v) =>
        double.TryParse(t.Text.Trim().Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out v) && double.IsFinite(v);
    private static FrameworkElement Labeled(string label, Control c) =>
        new StackPanel { Children = { new TextBlock { Text = label, Foreground = Muted, FontSize = 11 }, c } };
    private static TextBox Box() => new() { Padding = new Thickness(5, 3, 5, 3) };
    private static Button Btn(string text, Brush background) => new()
    {
        Content = text, Padding = new Thickness(12, 5, 12, 5), Margin = new Thickness(0, 0, 8, 0),
        Foreground = Brushes.White, Background = background, BorderBrush = B(0x50, 0x67, 0x83)
    };
    private static string F(double v) => v.ToString("0.###", CultureInfo.InvariantCulture);
    private static SolidColorBrush B(byte r, byte g, byte b) { var s = new SolidColorBrush(Color.FromRgb(r, g, b)); s.Freeze(); return s; }
}
