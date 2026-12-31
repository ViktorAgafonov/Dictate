using System.Runtime.InteropServices;
using System.Windows;

namespace Dictate.Dictation;

/// <summary>
/// Inserts text into the focused input field: SendInput with KEYEVENTF_UNICODE
/// (no clipboard involvement, safe in any app); falls back to clipboard + Ctrl+V.
/// TrimOverlap avoids repeating a fragment that was already inserted
/// (overlap between consecutive recognized phrases / chunk boundaries).
/// </summary>
public static class TextInserter
{
    [StructLayout(LayoutKind.Sequential)]
    private struct INPUT
    {
        public uint type;
        public InputUnion u;
    }

    [StructLayout(LayoutKind.Explicit)]
    private struct InputUnion
    {
        [FieldOffset(0)] public MOUSEINPUT mi;
        [FieldOffset(0)] public KEYINPUT ki;
        [FieldOffset(0)] public HARDWAREINPUT hi;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MOUSEINPUT
    {
        public int dx, dy;
        public uint mouseData, dwFlags, time;
        public IntPtr dwExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct KEYINPUT
    {
        public ushort wVk, wScan;
        public uint dwFlags, time;
        public IntPtr dwExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct HARDWAREINPUT
    {
        public uint uMsg;
        public ushort wParamL, wParamH;
    }

    private const uint InputKeyboard = 1;
    private const uint KeyEventfKeyup = 0x0002;
    private const uint KeyEventfUnicode = 0x0004;
    private const ushort VkControl = 0x11;
    private const ushort VkV = 0x56;

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint SendInput(uint nInputs, INPUT[] pInputs, int cbSize);

    /// <summary>Sends the text as Unicode key events (down+up per character).</summary>
    public static bool Insert(string text)
    {
        if (string.IsNullOrEmpty(text))
            return false;

        var inputs = new INPUT[text.Length * 2];
        int i = 0;
        foreach (char c in text)
        {
            inputs[i++] = MakeUnicodeKey(c, up: false);
            inputs[i++] = MakeUnicodeKey(c, up: true);
        }
        uint sent = SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<INPUT>());
        return sent == inputs.Length;
    }

    /// <summary>Clipboard fallback: save clipboard, set text, Ctrl+V, restore.</summary>
    /// <remarks>Must be called on the UI (STA) thread.</remarks>
    public static bool InsertClipboard(string text)
    {
        if (string.IsNullOrEmpty(text))
            return false;

        string? saved = null;
        bool hadText = false;
        try
        {
            hadText = Clipboard.ContainsText();
            if (hadText)
                saved = Clipboard.GetText();
            Clipboard.SetText(text);

            var inputs = new INPUT[]
            {
                MakeVkKey(VkControl, up: false),
                MakeVkKey(VkV, up: false),
                MakeVkKey(VkV, up: true),
                MakeVkKey(VkControl, up: true),
            };
            uint sent = SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<INPUT>());
            return sent == inputs.Length;
        }
        catch
        {
            return false;
        }
        finally
        {
            try
            {
                if (saved != null)
                    Clipboard.SetText(saved);
                else if (hadText)
                    Clipboard.Clear();
            }
            catch
            {
                // restoring the clipboard is best-effort
            }
        }
    }

    /// <summary>
    /// Inserts a phrase that must not repeat what was already inserted:
    /// trims the overlapping tail of <paramref name="previouslyInserted"/> from the
    /// beginning of the phrase, then SendInput (clipboard fallback).
    /// Returns what was actually inserted.
    /// </summary>
    public static (bool Ok, string Inserted) InsertPhrase(string phrase, string previouslyInserted)
    {
        string text = TrimOverlap(previouslyInserted, phrase);
        if (text.Length == 0)
            return (true, string.Empty);
        if (Insert(text))
            return (true, text);
        if (InsertClipboard(text))
            return (true, text);
        return (false, string.Empty);
    }

    /// <summary>
    /// If <paramref name="previous"/> ends with a leading fragment of
    /// <paramref name="next"/> (up to 32 chars), that fragment is already on screen
    /// and is removed from the beginning of the next phrase.
    /// </summary>
    public static string TrimOverlap(string previous, string next)
    {
        if (string.IsNullOrEmpty(previous) || string.IsNullOrEmpty(next))
            return next;

        int maxOverlap = Math.Min(previous.Length, next.Length);
        for (int k = Math.Min(maxOverlap, 32); k > 0; k--)
        {
            if (previous.EndsWith(next.Substring(0, k), StringComparison.OrdinalIgnoreCase))
                return next[k..];
        }
        return next;
    }

    private static INPUT MakeUnicodeKey(char c, bool up)
    {
        var inp = new INPUT { type = InputKeyboard };
        inp.u.ki.wScan = c;
        inp.u.ki.dwFlags = KeyEventfUnicode | (up ? KeyEventfKeyup : 0);
        return inp;
    }

    private static INPUT MakeVkKey(ushort vk, bool up)
    {
        var inp = new INPUT { type = InputKeyboard };
        inp.u.ki.wVk = vk;
        inp.u.ki.dwFlags = up ? KeyEventfKeyup : 0;
        return inp;
    }
}
