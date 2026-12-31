using System.Windows;
using System.Windows.Media;

namespace Dictate.Ui;

/// <summary>
/// Invisible 1x1 window that owns the HWND for RegisterHotKey.
/// The hotkey keeps working even when the main window is hidden in the tray
/// (a never-shown WPF window has no HWND).
/// </summary>
public class HotkeyWindow : Window
{
    public HotkeyWindow()
    {
        Width = 1;
        Height = 1;
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ShowInTaskbar = false;
        ShowActivated = false;
        IsHitTestVisible = false;
        Opacity = 0;
        Left = -10000;
        Top = -10000;
    }
}
