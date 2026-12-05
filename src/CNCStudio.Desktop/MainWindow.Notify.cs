using System.Media;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using CNCStudio.Core;
using CNCStudio.Core.Grbl;

namespace CNCStudio.Desktop;

/// <summary>
/// Avisering: when the program is done, waits at an M0 pause, is stopped by an error or the machine raises an alarm,
/// the computer plays a sound (one per kind, can be turned off), the taskbar button flashes if CNC Studio is not in
/// front, and the phone page (Styr från mobilen) shows a coloured banner, vibrates and beeps.
/// </summary>
public partial class MainWindow
{
    private enum NoticeKind { Done, Pause, Stopped, Alarm }

    private long _noticeId;
    private string? _noticeText;
    private NoticeKind _noticeKind;
    /// <summary>CNC Studio sent a feed hold (Paus, Stopp, phone, gamepad): the hold that follows is not the program's M0.</summary>
    private volatile bool _userPaused;

    private bool NotifySoundOn => AppStorage.Current.Settings.NotifySound != false;

    private void Notify(NoticeKind kind, string text)
    {
        _noticeId++; _noticeText = text; _noticeKind = kind;
        if (NotifySoundOn)
        {
            try
            {
                (kind switch { NoticeKind.Done => SystemSounds.Asterisk, NoticeKind.Pause => SystemSounds.Exclamation, _ => SystemSounds.Hand }).Play();
            }
            catch (Exception) { /* no sound device */ }
        }
        if (!IsActive) FlashTaskbar();
    }

    private string? NoticeKindName => _noticeText is null ? null : _noticeKind switch
    {
        NoticeKind.Done => "done", NoticeKind.Pause => "pause", NoticeKind.Stopped => "stopped", _ => "alarm"
    };

    /// <summary>From the status reports: the running program went into Hold without Paus being pressed – an M0 in the program.</summary>
    private void NoticeHold(string? before, string now)
    {
        if (now != "Hold")
        {
            if (now == "Run") _userPaused = false;
            ClosePauseWindow();
            if (_waitingAtM0) { _waitingAtM0 = false; if (now == "Run" && _runner is not null) StatusText.Text = "Programmet körs."; }
            return;
        }
        if (before == "Hold" || _runner is null || _userPaused) return;
        var text = PauseText();
        _waitingAtM0 = true;
        StatusText.Text = "PAUSAD – " + text;
        Notify(NoticeKind.Pause, "Programmet väntar (M0) – " + text);
        ShowPauseWindow(text);
    }

    /// <summary>What the program's M0 pause asks for: from its comment (the spindle speed when the spindle is run by hand).</summary>
    private string PauseText()
    {
        bool manual = _document.Machine.Spindle == SpindleControl.Manual;
        string? rpm = null;
        if (_jobLines is { } lines && _runner is { } r)
            for (int i = Math.Min(r.AckedLines, lines.Count) - 1; i >= 0; i--)
                if (lines[i].Contains("PAUS:", StringComparison.Ordinal))
                {
                    var m = System.Text.RegularExpressions.Regex.Match(lines[i], @"(\d+)\s*varv");
                    if (m.Success) rpm = m.Groups[1].Value;
                    break;
                }
        return manual
            ? $"starta fräsen{(rpm is null ? "" : $" och ställ den på {rpm} varv/min")}, och klicka sedan Fortsätt."
            : "klicka Fortsätt när du är klar.";
    }

    private Window? _pauseWindow;
    /// <summary>The program waits at its M0: the status bar says so until it runs on (also when the box was closed first).</summary>
    private bool _waitingAtM0;

    /// <summary>
    /// The program's M0 pause in a box of its own over the window (it is easy to miss in the Körning panel): what to do,
    /// and Fortsätt. The box closes by itself when the program runs on – from here, the panel, the phone or the gamepad.
    /// </summary>
    private void ShowPauseWindow(string text)
    {
        ClosePauseWindow();
        var ink = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0xE8, 0xF1, 0xFA));
        var go = new System.Windows.Controls.Button { Content = "▶ Fortsätt programmet", Padding = new Thickness(16, 7, 16, 7), Margin = new Thickness(0, 0, 8, 0), IsDefault = true,
            Background = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0x2E, 0x7D, 0xD7)), Foreground = System.Windows.Media.Brushes.White };
        var wait = new System.Windows.Controls.Button { Content = "Stäng – jag fortsätter själv", Padding = new Thickness(12, 7, 12, 7), IsCancel = true };
        var w = new Window
        {
            Title = "Programmet väntar", Owner = this, WindowStartupLocation = WindowStartupLocation.CenterOwner, SizeToContent = SizeToContent.WidthAndHeight,
            ResizeMode = ResizeMode.NoResize, ShowInTaskbar = false, Topmost = true,
            Background = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0x17, 0x21, 0x2C)),
            Content = new System.Windows.Controls.StackPanel { Margin = new Thickness(22), MaxWidth = 460, Children =
            {
                new System.Windows.Controls.TextBlock { Text = "⏸ PAUSAD", FontSize = 20, FontWeight = FontWeights.Bold, Foreground = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0xFF, 0xD3, 0x9F)) },
                new System.Windows.Controls.TextBlock { Text = "Programmet väntar vid en paus (M0) – " + text, TextWrapping = TextWrapping.Wrap, FontSize = 14, Foreground = ink, Margin = new Thickness(0, 8, 0, 4) },
                new System.Windows.Controls.TextBlock { Text = "Maskinen står still tills du fortsätter. Rutan stängs själv när programmet kör vidare.", TextWrapping = TextWrapping.Wrap, FontSize = 11.5,
                    Foreground = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0x8C, 0xA3, 0xBA)), Margin = new Thickness(0, 0, 0, 14) },
                new System.Windows.Controls.StackPanel { Orientation = System.Windows.Controls.Orientation.Horizontal, Children = { go, wait } },
            } },
        };
        go.Click += (_, _) =>
        {
            if (Grbl is GrblClient g && g.LastStatus?.State == "Hold") g.SendRealtime(GrblProtocol.CycleStartResume);
            ClosePauseWindow();
        };
        wait.Click += (_, _) => ClosePauseWindow();
        w.Closed += (_, _) => { if (ReferenceEquals(_pauseWindow, w)) _pauseWindow = null; };
        _pauseWindow = w;
        w.Show();
    }

    private void ClosePauseWindow()
    {
        var w = _pauseWindow;
        _pauseWindow = null;
        try { w?.Close(); } catch (Exception) { }
    }

    private void NotifySound_Click(object sender, RoutedEventArgs e)
    {
        AppStorage.Current.Settings.NotifySound = NotifySoundMenuItem.IsChecked;
        try { AppStorage.Current.SaveSettings(); } catch (Exception) { }
        StatusText.Text = NotifySoundMenuItem.IsChecked ? "Ljud vid klart, paus och larm är på." : "Ljud vid klart, paus och larm är av (mobilen aviseras ändå).";
    }

    // ---- Taskbar flash (FlashWindowEx) ----

    [StructLayout(LayoutKind.Sequential)]
    private struct FLASHWINFO { public uint cbSize; public IntPtr hwnd; public uint dwFlags; public uint uCount; public uint dwTimeout; }

    [DllImport("user32.dll")]
    private static extern bool FlashWindowEx(ref FLASHWINFO info);

    private void FlashTaskbar()
    {
        try
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            if (hwnd == IntPtr.Zero) return;
            // FLASHW_ALL | FLASHW_TIMERNOFG: flash until the window comes to the front.
            var info = new FLASHWINFO { cbSize = (uint)Marshal.SizeOf<FLASHWINFO>(), hwnd = hwnd, dwFlags = 3 | 12, uCount = uint.MaxValue, dwTimeout = 0 };
            FlashWindowEx(ref info);
        }
        catch (Exception) { }
    }
}
