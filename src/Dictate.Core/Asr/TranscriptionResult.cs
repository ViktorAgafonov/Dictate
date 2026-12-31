namespace Dictate.Asr;

public sealed class TranscriptionResult
{
    public required string Text { get; init; }
    public required float AudioSeconds { get; init; }
    public long TotalMs { get; init; }
    public long EncodeMs { get; init; }
    public long DecodeMs { get; init; }
    public int TokenCount { get; init; }
    public string Backend { get; init; } = "";
    public string Device { get; init; } = "";
    public string Model { get; init; } = "";
    public float Rtf => AudioSeconds > 0 ? TotalMs / 1000f / AudioSeconds : 0f;
}
