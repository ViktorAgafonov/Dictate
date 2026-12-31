namespace Dictate.Asr;

/// <summary>Creates CPU transcription backends (GigaAM-v4 CTC, TinyASR).</summary>
public static class TranscriptionBackendFactory
{
    public static ITranscriptionBackend Create(
        string modelId,
        string backend,
        string? language,
        Action<string>? log = null,
        Action<string, int, int>? downloadProgress = null)
    {
        string id = modelId.Trim().ToLowerInvariant();
        AsrDevice device = ParseBackend(backend);

        if (id is GigaAmV4Int8Model.Id or "gigaamv4-int8")
        {
            // Community INT8 package (ai-babai/gigaam-v4-onnx): downloaded on first
            // use, progress reported through the shared downloadProgress callback.
            var gigaAmV4Int8 = new GigaAmV4Int8Model();
            gigaAmV4Int8.EnsureDownloaded(log, downloadProgress);
            return new GigaAmV4Int8CpuBackend(gigaAmV4Int8, device, language, log);
        }

        if (id is TinyAsrModel.Id or "tinyasr" or "tiny-asr")
        {
            var tinyAsrModel = new TinyAsrModel();
            tinyAsrModel.EnsureDownloaded(log, downloadProgress);
            return new TinyAsrCpuBackend(tinyAsrModel, device, language, log);
        }

        throw new ArgumentException(
            $"Unknown model '{modelId}' (expected {GigaAmV4Int8Model.Id} | tinyasr)", nameof(modelId));
    }

    /// <summary>Resolves a backend name to a device. Only CPU inference exists: "cpu" and "auto" both map to the CPU path.</summary>
    private static AsrDevice ParseBackend(string backend)
    {
        string b = backend.Trim().ToLowerInvariant();
        return b switch
        {
            "cpu" => AsrDevice.Cpu,
            "auto" => AsrDevice.Auto,
            _ => throw new ArgumentException($"Unknown backend '{backend}' (expected auto|cpu)", nameof(backend)),
        };
    }
}
