using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;

namespace Dictate.Asr;

/// <summary>
/// CPU backend for TinyASR (Telegram's INT4 Zipformer2 transducers) through the
/// tinyasr Rust C API. Batch path = the file API (push the whole phrase, drain
/// pieces); the streaming session API is reserved for future live-dictation work.
/// The encode/decode split is approximate: the engine does its work during push,
/// the post-finish drain only collects leftover pieces. TokenCount is a word-count
/// proxy (the engine does not expose subword counts).
/// </summary>
public sealed class TinyAsrCpuBackend : ITranscriptionBackend
{
    private IntPtr _models;
    private readonly string? _requestedLanguage;
    private readonly string _language;
    private readonly object _runLock = new();
    private bool _disposed;

    public string ModelId => TinyAsrModel.Id;
    public AsrDevice RequestedDevice { get; }
    public AsrDevice Device => AsrDevice.Cpu;
    /// <summary>The language as requested by the host (null for auto), matching the
    /// engine's NormalizeLanguage comparison; _language holds the effective code.</summary>
    public string? Language => _requestedLanguage;
    public string EpUsed => "RustINT4";
    public string BackendName => "CPU";

    public TinyAsrCpuBackend(TinyAsrModel model, AsrDevice requestedDevice, string? language, Action<string>? log = null)
    {
        TinyAsrNative.EnsureLoaded();
        model.EnsureAvailable();
        RequestedDevice = requestedDevice;

        _models = TinyAsrNative.LoadFile(model.TzfPath, model.VadPath);
        uint threads = (uint)Math.Max(1, Math.Min(Environment.ProcessorCount, 8));
        TinyAsrNative.tinyasr_set_threads(_models, threads);

        _requestedLanguage = string.IsNullOrWhiteSpace(language) ||
                              language.Equals("auto", StringComparison.OrdinalIgnoreCase)
            ? null
            : language.Trim().ToLowerInvariant();
        var available = TinyAsrNative.GetLanguages(_models);
        _language = ResolveLanguage(_requestedLanguage, available);

        log?.Invoke($"TinyASR loaded ({new FileInfo(model.TzfPath).Length / 1048576.0:F1} MiB int4 pack, " +
                    $"languages {string.Join(", ", available)}, {threads} threads).");
    }

    /// <summary>
    /// The engine recognizes exactly one language and never guesses it. The app is
    /// Russian-first, so null/auto falls back to "ru"; the en-ru-uk pack also covers
    /// en and uk. Returns the model's exact code (case-insensitive match).
    /// </summary>
    private static string ResolveLanguage(string? language, IReadOnlyList<string> available)
    {
        if (string.IsNullOrWhiteSpace(language) || language.Equals("auto", StringComparison.OrdinalIgnoreCase))
            language = "ru";
        language = language.Trim().ToLowerInvariant();
        foreach (var lang in available)
        {
            if (lang.Equals(language, StringComparison.OrdinalIgnoreCase))
                return lang;
        }
        throw new ArgumentException(
            $"Language '{language}' is not in the TinyASR pack ({string.Join(", ", available)}).");
    }

    public TranscriptionResult Transcribe(float[] samples16k)
    {
        if (_disposed) throw new ObjectDisposedException(nameof(TinyAsrCpuBackend));
        var total = Stopwatch.StartNew();
        if (samples16k.Length == 0)
            return new TranscriptionResult { Text = "", AudioSeconds = 0, Backend = BackendName, Device = EpUsed, Model = ModelId };

        lock (_runLock)
        {
            IntPtr file = TinyAsrNative.FileNew(_models, _language, beam: 0);
            try
            {
                var encode = Stopwatch.StartNew();
                TinyAsrNative.tinyasr_file_push(file, samples16k, samples16k.Length);
                TinyAsrNative.tinyasr_file_finish(file);
                long encodeMs = encode.ElapsedMilliseconds;

                var decode = Stopwatch.StartNew();
                var sb = new StringBuilder();
                int words = 0;
                while (true)
                {
                    IntPtr json = TinyAsrNative.tinyasr_file_next(file);
                    if (json == IntPtr.Zero) break;
                    AppendWords(sb, Marshal.PtrToStringUTF8(json) ?? "", ref words);
                }
                long decodeMs = decode.ElapsedMilliseconds;

                return new TranscriptionResult
                {
                    Text = sb.ToString().Trim(),
                    AudioSeconds = samples16k.Length / 16000f,
                    TotalMs = total.ElapsedMilliseconds,
                    EncodeMs = encodeMs,
                    DecodeMs = decodeMs,
                    TokenCount = words,
                    Backend = BackendName,
                    Device = EpUsed,
                    Model = ModelId,
                };
            }
            finally
            {
                TinyAsrNative.tinyasr_file_free(file);
            }
        }
    }

    /// <summary>
    /// Appends the words of one tinyasr_file_next JSON array: {"text","start","end"}
    /// per word; "join": true means the word is written without a space before it
    /// (Khmer syllables, Chinese characters). Words keep their punctuation.
    /// </summary>
    private static void AppendWords(StringBuilder sb, string json, ref int words)
    {
        using var doc = JsonDocument.Parse(json);
        if (doc.RootElement.ValueKind != JsonValueKind.Array) return;
        foreach (var w in doc.RootElement.EnumerateArray())
        {
            if (w.ValueKind != JsonValueKind.Object || !w.TryGetProperty("text", out var t)) continue;
            string word = t.GetString() ?? "";
            if (word.Length == 0) continue;
            bool join = w.TryGetProperty("join", out var j) && j.ValueKind == JsonValueKind.True;
            if (sb.Length > 0 && !join) sb.Append(' ');
            sb.Append(word);
            words++;
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (_models != IntPtr.Zero)
        {
            TinyAsrNative.tinyasr_free(_models);
            _models = IntPtr.Zero;
        }
    }
}