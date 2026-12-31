using System.Drawing;
using System.Windows;
using System.Windows.Controls;
using Hardcodet.Wpf.TaskbarNotification;

namespace Dictate.Ui;

/// <summary>
/// Tray icon with the spec menu: show window, autostart checkbox,
/// dictation-by-hold checkbox, exit. Double-click shows the window.
/// While dictation is active the icon carries a red "recording" dot.
/// </summary>
public sealed class DictationTray : IDisposable
{
    private readonly TaskbarIcon _icon;
    private readonly Icon _normalIcon;
    private readonly Icon _recordingIcon;
    private readonly MenuItem _autostartItem;
    private readonly MenuItem _holdItem;
    private bool _recording;

    public event Action? ShowRequested;
    public event Action<bool>? AutostartToggled;
    public event Action<bool>? HoldModeToggled;
    public event Action? ExitRequested;

    public DictationTray(bool autostart, bool holdMode, string status)
    {
        var raw = AppIcon.CreateIcon();
        _normalIcon = (Icon)raw.Clone();
        raw.Dispose();

        raw = AppIcon.CreateIcon(recording: true);
        _recordingIcon = (Icon)raw.Clone();
        raw.Dispose();

        _icon = new TaskbarIcon
        {
            Icon = _normalIcon,
            ToolTipText = status,
        };

        var menu = new ContextMenu();

        var show = new MenuItem { Header = "Показать окно" };
        show.Click += (_, _) => ShowRequested?.Invoke();

        _autostartItem = new MenuItem { Header = "Автозапуск", IsCheckable = true, IsChecked = autostart };
        _autostartItem.Click += (_, _) => AutostartToggled?.Invoke(_autostartItem.IsChecked);

        _holdItem = new MenuItem { Header = "Диктовка по удержанию клавиши", IsCheckable = true, IsChecked = holdMode };
        _holdItem.Click += (_, _) => HoldModeToggled?.Invoke(_holdItem.IsChecked);

        var exit = new MenuItem { Header = "Выход" };
        exit.Click += (_, _) => ExitRequested?.Invoke();

        menu.Items.Add(show);
        menu.Items.Add(new Separator());
        menu.Items.Add(_autostartItem);
        menu.Items.Add(_holdItem);
        menu.Items.Add(new Separator());
        menu.Items.Add(exit);

        _icon.ContextMenu = menu;
        _icon.TrayMouseDoubleClick += (_, _) => ShowRequested?.Invoke();
    }

    public void SetStatus(string status)
    {
        _icon.ToolTipText = status;
    }

    /// <summary>Swaps the tray icon: while dictation is active — with the red "recording" dot.</summary>
    public void SetRecording(bool recording)
    {
        if (_recording == recording)
            return;
        _recording = recording;
        _icon.Icon = recording ? _recordingIcon : _normalIcon;
    }

    public void SetAutostartChecked(bool checkedState)
    {
        _autostartItem.IsChecked = checkedState;
    }

    public void SetHoldChecked(bool checkedState)
    {
        _holdItem.IsChecked = checkedState;
    }

    public void Dispose()
    {
        _icon.Visibility = Visibility.Collapsed;
        _icon.Dispose();
        _normalIcon.Dispose();
        _recordingIcon.Dispose();
    }
}
