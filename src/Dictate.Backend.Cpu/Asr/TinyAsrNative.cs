using System.Runtime.InteropServices;

namespace Dictate.Asr;

/// <summary>
/// P/Invoke bindings for the tinyasr C API (native\tinyasr\tinyasr.h, API version 10;
/// built from https://github.com/dkaraush/tinyasr, Apache-2.0, via tools\build_tinyasr.ps1).
/// Audio is mono float, 16 kHz, [-1, 1]. One language per recognition; the engine never
/// guesses it. Returned strings are UTF-8 and owned by the object: copy before the next
/// call. Every function tolerates NULL objects (no-ops), so a failed load needs no
/// special path. Not thread-safe per object; models can serve several sessions.
/// </summary>
internal static class TinyAsrNative
{
    private const string Lib = "tinyasr";
    internal const int ErrCap = 512;

    private static bool _resolved;

    [DllImport(Lib)]
    internal static extern uint tinyasr_version();

    [DllImport(Lib)]
    internal static extern IntPtr tinyasr_load_file(
        [MarshalAs(UnmanagedType.LPUTF8Str)] string asrPath,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string vadPath,
        IntPtr err, int errLen);

    [DllImport(Lib)]
    internal static extern void tinyasr_free(IntPtr models);

    [DllImport(Lib)]
    internal static extern uint tinyasr_chunk_ms(IntPtr models);

    [DllImport(Lib)]
    internal static extern uint tinyasr_lang_count(IntPtr models);

    [DllImport(Lib)]
    internal static extern IntPtr tinyasr_lang(IntPtr models, uint i);

    [DllImport(Lib)]
    internal static extern void tinyasr_set_threads(IntPtr models, uint threads);

    [DllImport(Lib)]
    internal static extern IntPtr tinyasr_file_new(
        IntPtr models,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string lang,
        uint beam, IntPtr err, int errLen);

    [DllImport(Lib)]
    internal static extern void tinyasr_file_push(IntPtr file, float[] pcm, int n);

    [DllImport(Lib)]
    internal static extern void tinyasr_file_finish(IntPtr file);

    /// <summary>JSON array of {"text","start","end"} words, or NULL when more audio is needed.</summary>
    [DllImport(Lib)]
    internal static extern IntPtr tinyasr_file_next(IntPtr file);

    [DllImport(Lib)]
    internal static extern float tinyasr_file_progress(IntPtr file);

    [DllImport(Lib)]
    internal static extern float tinyasr_file_position(IntPtr file);

    [DllImport(Lib)]
    internal static extern void tinyasr_file_free(IntPtr file);

    // Streaming session API (tinyasr_session_new/push/finish/free) is reserved for
    // future live-dictation use; the file API above backs ITranscriptionBackend today.

    /// <summary>
    /// Loads tinyasr.dll via standard probing; falls back to a dev-tree
    /// native\tinyasr\tinyasr.dll found by walking up from the output directory.
    /// </summary>
    internal static void EnsureLoaded()
    {
        if (_resolved) return;
        try
        {
            _ = tinyasr_version();
            _resolved = true;
            return;
        }
        catch (DllNotFoundException)
        {
            for (DirectoryInfo? dir = new(AppContext.BaseDirectory); dir != null; dir = dir.Parent)
            {
                string candidate = Path.Combine(dir.FullName, "native", "tinyasr", "tinyasr.dll");
                if (File.Exists(candidate))
                {
                    NativeLibrary.Load(candidate);
                    _ = tinyasr_version();
                    _resolved = true;
                    return;
                }
            }
            throw new DllNotFoundException(
                "tinyasr.dll not found. Build it with tools\\build_tinyasr.ps1 (requires Rust) " +
                "or copy it next to the executable.");
        }
    }

    internal static string TakeError(IntPtr err) =>
        err == IntPtr.Zero ? "" : Marshal.PtrToStringUTF8(err) ?? "";

    internal static IntPtr LoadFile(string asrPath, string vadPath)
    {
        IntPtr err = Marshal.AllocHGlobal(ErrCap);
        try
        {
            IntPtr models = tinyasr_load_file(asrPath, vadPath, err, ErrCap);
            if (models == IntPtr.Zero)
                throw new InvalidDataException($"tinyasr_load_file failed: {TakeError(err)}");
            return models;
        }
        finally
        {
            Marshal.FreeHGlobal(err);
        }
    }

    internal static IntPtr FileNew(IntPtr models, string lang, uint beam)
    {
        IntPtr err = Marshal.AllocHGlobal(ErrCap);
        try
        {
            IntPtr file = tinyasr_file_new(models, lang, beam, err, ErrCap);
            if (file == IntPtr.Zero)
                throw new InvalidDataException($"tinyasr_file_new('{lang}') failed: {TakeError(err)}");
            return file;
        }
        finally
        {
            Marshal.FreeHGlobal(err);
        }
    }

    /// <summary>The model's language codes (e.g. en, ru, uk), in its file order.</summary>
    internal static IReadOnlyList<string> GetLanguages(IntPtr models)
    {
        uint n = tinyasr_lang_count(models);
        var langs = new string[n];
        for (uint i = 0; i < n; i++)
            langs[i] = Marshal.PtrToStringUTF8(tinyasr_lang(models, i)) ?? "";
        return langs;
    }
}