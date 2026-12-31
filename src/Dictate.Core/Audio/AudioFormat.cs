namespace Dictate.Audio;

/// <summary>Shared audio constants: capture, resampling and the ASR front ends
/// (GigaAM mel extractor, TinyASR) all work at 16 kHz mono.</summary>
public static class AudioFormat
{
    public const int SampleRate = 16000;
}
