using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;

namespace Dictate.Dictation;

/// <summary>
/// Global hotkey with two activation modes:
///  - toggle: each press raises Toggled;
///  - hold: press raises HoldStart, key release raises HoldEnd.
/// Two binding kinds:
///  - classic: RegisterHotKey(plain modifier flag + one key), e.g. Alt+V;
///  - chord: an exact set of side-specific keys that must all be held
///    (e.g. rCtrl+rAlt), detected by polling GetAsyncKeyState —
///    RegisterHotKey cannot express right-only modifiers.
/// Works while the window is hidden in the tray (the helper window keeps
/// receiving WM_HOTKEY / the dispatcher keeps polling).
/// </summary>
public sealed class HotkeyManager : IDisposable
{
    [System.Runtime.InteropServices.DllImport("user32.dll", SetLastError = true)]
    private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

    [System.Runtime.InteropServices.DllImport("user32.dll", SetLastError = true)]
    private static extern bool UnregisterHotKey(IntPtr hWnd, int id);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int vKey);

    private const int WmHotkey = 0x0312;
    private const int HotkeyId = 0xA010;
    private const uint ModAlt = 0x0001;
    private const uint ModCtrl = 0x0002;
    private const uint ModShift = 0x0004;
    private const uint ModWin = 0x0008;
    private const uint ModNoRepeat = 0x4000;
    private const uint VkLeftControl = 0xA2;
    private const uint VkRightControl = 0xA3;
    private const uint VkLeftAlt = 0xA4;
    private const uint VkRightAlt = 0xA5;

    private enum KeyKind { None, PlainModifier, SideModifier, NormalKey }

    private readonly HwndSource _source;
    private readonly DispatcherTimer _poll;
    private readonly Action<string>? _log;
    private uint[] _chordVks = Array.Empty<uint>(); // chord mode: keys that must all be held
    private uint _vkKey;                            // classic mode: the primary key
    private bool _chordMode;
    private bool _chordActive;
    private bool _holding;
    private bool _enabled;
    private bool _disposed;

    public event Action? Toggled;
    public event Action? HoldStart;
    public event Action? HoldEnd;

    public HotkeyManager(Window window, Action<string>? log = null)
    {
        _log = log;
        var hwnd = new WindowInteropHelper(window).EnsureHandle();
        _source = HwndSource.FromHwnd(hwnd) ?? throw new InvalidOperationException("HwndSource not available");
        _source.AddHook(WndProc);

        _poll = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(30) };
        _poll.Tick += (_, _) => OnPoll();
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WmHotkey && wParam.ToInt32() == HotkeyId && _enabled && !_chordMode)
        {
            if (_holding)
            {
                // auto-repeat of the held key: ignore
            }
            else if (HoldMode)
            {
                _holding = true;
                _poll.Start();
                HoldStart?.Invoke();
            }
            else
            {
                Toggled?.Invoke();
            }
            handled = true;
        }
        return IntPtr.Zero;
    }

    private void OnPoll()
    {
        if (_chordMode)
        {
            // The chord is active while every key is held; a 30 ms poll
            // absorbs staggered press/release of the individual keys.
            bool allDown = true;
            foreach (uint vk in _chordVks)
                if ((GetAsyncKeyState((int)vk) & 0x8000) == 0)
                {
                    allDown = false;
                    break;
                }

            if (allDown && !_chordActive)
            {
                _chordActive = true;
                if (HoldMode)
                {
                    _holding = true;
                    HoldStart?.Invoke();
                }
                else
                {
                    Toggled?.Invoke();
                }
            }
            else if (!allDown && _chordActive)
            {
                _chordActive = false;
                _holding = false;
                if (HoldMode)
                    HoldEnd?.Invoke();
            }
        }
        else if (_holding && _vkKey != 0 && (GetAsyncKeyState((int)_vkKey) & 0x8000) == 0)
        {
            // the classic hold ends when the primary key is released (a modifier may go first)
            _holding = false;
            _poll.Stop();
            HoldEnd?.Invoke();
        }
    }

    public bool HoldMode { get; private set; }

    /// <summary>
    /// Binds the hotkey. A plain modifier + normal key uses RegisterHotKey;
    /// any side-specific key (rCtrl/lCtrl/rAlt/lAlt) switches to an exact-key
    /// chord polled via GetAsyncKeyState.
    /// </summary>
    public bool Configure(string modifier, string key)
    {
        Unregister();

        string modName = modifier.Trim().ToLowerInvariant();
        string keyName = key.Trim().ToLowerInvariant();

        var m = ResolveKey(modName);
        var k = ResolveKey(keyName);
        if (m.kind == KeyKind.None || k.kind == KeyKind.None)
        {
            _log?.Invoke($"Hotkey binding rejected: unknown key '{modifier}+{key}'.");
            return false;
        }

        if (m.kind == KeyKind.PlainModifier && k.kind == KeyKind.NormalKey)
        {
            // classic: RegisterHotKey(modifier flag, key)
            uint mod = modName switch
            {
                "alt" or "menu" => ModAlt,
                "ctrl" or "control" => ModCtrl,
                "shift" => ModShift,
                "win" => ModWin,
                _ => ModAlt,
            };
            _vkKey = k.vk;
            _chordMode = false;
            bool ok = RegisterHotKey(_source.Handle, HotkeyId, mod | ModNoRepeat, _vkKey);
            _enabled = ok;
            int error = ok ? 0 : System.Runtime.InteropServices.Marshal.GetLastWin32Error();
            _log?.Invoke($"Hotkey RegisterHotKey: {modName}+{keyName}, vk=0x{_vkKey:X2}, " +
                         $"registered={ok}, win32Error={error}.");
            return ok;
        }

        // chord: exact keys (e.g. rCtrl+rAlt); RegisterHotKey cannot express
        // right-only modifiers, so the binding is polled instead.
        _chordVks = new[] { m.vk, k.vk }.Distinct().ToArray();
        _chordMode = true;
        _vkKey = 0;
        _enabled = true;
        _poll.Start();
        _log?.Invoke($"Hotkey chord polling: {modName}=0x{m.vk:X2} + {keyName}=0x{k.vk:X2}, " +
                     $"intervalMs={(int)_poll.Interval.TotalMilliseconds}.");
        return true;
    }

    /// <summary>Maps a key name to its kind and virtual key code.</summary>
    private static (KeyKind kind, uint vk) ResolveKey(string name)
    {
        switch (name)
        {
            // plain modifiers (generic VKs; used only to pick the MOD flag)
            case "alt" or "menu": return (KeyKind.PlainModifier, 0xA4);
            case "ctrl" or "control": return (KeyKind.PlainModifier, 0x11);
            case "shift": return (KeyKind.PlainModifier, 0x10);
            case "win": return (KeyKind.PlainModifier, 0x5B);

            // Side-specific virtual keys: VK_L/RCONTROL and VK_L/RMENU.
            case "rctrl" or "rcontrol" or "rightctrl": return (KeyKind.SideModifier, VkRightControl);
            case "lctrl" or "lcontrol" or "leftctrl": return (KeyKind.SideModifier, VkLeftControl);
            case "ralt" or "rmenu" or "rightalt": return (KeyKind.SideModifier, VkRightAlt);
            case "lalt" or "lmenu" or "leftalt": return (KeyKind.SideModifier, VkLeftAlt);
        }

        if (name.Length == 1 && char.IsLetterOrDigit(name[0]))
            return (KeyKind.NormalKey, (uint)char.ToUpperInvariant(name[0]));
        if (name.StartsWith("f") && int.TryParse(name.AsSpan(1), out int f) && f is >= 1 and <= 24)
            return (KeyKind.NormalKey, (uint)(0x70 + f - 1));
        return name switch
        {
            "space" => (KeyKind.NormalKey, 0x20),
            "oem_comma" => (KeyKind.NormalKey, 0xBC),
            "oem_period" => (KeyKind.NormalKey, 0xBE),
            "oem_minus" => (KeyKind.NormalKey, 0xBD),
            "oem_plus" => (KeyKind.NormalKey, 0xBB),
            _ => (KeyKind.None, 0),
        };
    }

    public void SetHoldMode(bool hold)
    {
        HoldMode = hold;
        if (!hold && _holding)
        {
            _holding = false;
            _chordActive = false;
            if (!_chordMode)
                _poll.Stop();
            HoldEnd?.Invoke();
        }
    }

    public void Unregister()
    {
        _enabled = false;
        _poll.Stop();
        _chordActive = false;
        if (_holding)
            _holding = false;
        if (!_chordMode && _source != null)
            UnregisterHotKey(_source.Handle, HotkeyId);
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        Unregister();
        _poll.Stop();
        _source.RemoveHook(WndProc);
    }
}
