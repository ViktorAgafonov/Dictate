namespace Dictate.Asr;

public enum AsrDevice
{
    Auto,
    Cpu,
}

/// <summary>Stable host contract shared by the app and independently built backends.</summary>
public interface ITranscriptionBackend : IDisposable
{
    string ModelId { get; }
    AsrDevice RequestedDevice { get; }
    AsrDevice Device { get; }
    string? Language { get; }
    string EpUsed { get; }
    string BackendName { get; }
    TranscriptionResult Transcribe(float[] samples16k);
}
