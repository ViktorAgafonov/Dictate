using System.Text.Json;

namespace Dictate;

public class AppSettings
{
    public string? MicDeviceName { get; set; }
    public string Model { get; set; } = Asr.GigaAmV4Int8Model.Id;
    public string Device { get; set; } = "auto";
    public string Language { get; set; } = "ru";

    /// <summary>
    /// Input gain multiplier applied to captured samples before VAD and ASR.
    /// 1.0 = no change; raise for a quiet microphone (clamped to avoid clipping).
    /// </summary>
    public float MicGain { get; set; } = 1.0f;

    /// <summary>
    /// RNNoise neural noise suppression. Requires 48 kHz capture (the engine
    /// forces it and resamples to 16 kHz afterwards). Falls back to plain
    /// capture if the device rejects 48 kHz.
    /// </summary>
    public bool EnableNoiseSuppression { get; set; } = true;

    /// <summary>Biquad high-pass filter removing low-frequency rumble/hum.</summary>
    public bool EnableHighPass { get; set; } = true;

    /// <summary>High-pass cutoff in Hz (applied at 16 kHz after resampling).</summary>
    public float HighPassCutoffHz { get; set; } = 80f;

    /// <summary>Downward noise gate muting the noise floor between words.</summary>
    public bool EnableNoiseGate { get; set; } = true;

    /// <summary>Gate threshold (RMS envelope). Keep below SilenceThreshold so quiet speech is not muted.</summary>
    public float GateThreshold { get; set; } = 0.003f;

    /// <summary>
    /// Hotkey: a plain modifier (alt/ctrl/shift/win) + a key uses RegisterHotKey;
    /// side-specific keys (rCtrl/lCtrl/rAlt/lAlt) form an exact chord, e.g. "rCtrl"+"rAlt".
    /// </summary>
    public string HotkeyModifier { get; set; } = "rCtrl";
    public string HotkeyKey { get; set; } = "rAlt";

    /// <summary>true — диктовка активна пока удерживается горячая клавиша; false — нажатие переключает.</summary>
    public bool HoldToDictate { get; set; } = true;

    public bool AutoStart { get; set; }

    // VAD parameters (AMD demo: rms < 0.01 for 5 s stops the stream)
    // Optimized for real-time: lower latency with shorter silence window
    public float SilenceThreshold { get; set; } = 0.01f;
    public int SilenceMs { get; set; } = 1500;  // 1500ms: keep monologue phrases intact across natural pauses
    public int MinPhraseMs { get; set; } = 300;  // 300ms minimum phrase
    public int MaxPhraseMs { get; set; } = 15000;  // 15s max phrase for long monologues

    /// <summary>How often to re-recognize the growing phrase and publish stable words.</summary>
    public int PartialIntervalMs { get; set; } = 1000;

    /// <summary>Lead-in cache before a phrase starts, ms (audio prepended so the first word is not cut).</summary>
    public int PreRollMs { get; set; } = 200;

    /// <summary>Trailing silence trimmed from the end of a phrase, ms.</summary>
    public int TrailTrimMs { get; set; } = 300;

    public static string SettingsPath => Path.Combine(Asr.ModelFiles.AppDataDir, "settings.json");

    public static AppSettings Load()
    {
        try
        {
            if (File.Exists(SettingsPath))
            {
                var s = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(SettingsPath));
                if (s != null)
                    return s;
            }
        }
        catch
        {
            // fall through to defaults
        }
        return new AppSettings();
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(SettingsPath)!);
            File.WriteAllText(SettingsPath,
                JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch
        {
            // non-fatal
        }
    }
}
