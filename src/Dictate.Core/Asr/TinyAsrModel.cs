namespace Dictate.Asr;

/// <summary>
/// Locates (and can download) the TinyASR runtime assets: the uncompressed INT4
/// .tzf pack (TelegramMessenger/TinyASR, Apache-2.0) plus the Silero VAD ONNX
/// file. The HF repo ships .gz archives; EnsureDownloaded fetches and unpacks
/// them into the resolved model directory.
/// </summary>
public sealed class TinyAsrModel
{
    public const string Id = "tinyasr-en-ru-uk";
    public const string PackName = "en-ru-uk";
    public const string Repo = "TelegramMessenger/TinyASR";
    public const long MaxModelBytes = 100_000_000;

    public string ModelDir { get; }
    public string TzfPath => Path.Combine(ModelDir, PackName + ".tzf");
    public string VadPath => Path.Combine(ModelDir, "silero_vad.onnx");

    public TinyAsrModel(string? modelDir = null)
    {
        string? explicitDir = modelDir ?? Environment.GetEnvironmentVariable("DICTATE_TINYASR_MODEL_DIR");
        if (!string.IsNullOrWhiteSpace(explicitDir))
        {
            ModelDir = Path.GetFullPath(explicitDir);
            return;
        }

        string packaged = Path.Combine(AppContext.BaseDirectory, "models", Id);
        string local = Path.Combine(ModelFiles.ModelRoot, Id);
        bool packagedReady = File.Exists(Path.Combine(packaged, PackName + ".tzf")) &&
                             File.Exists(Path.Combine(packaged, "silero_vad.onnx"));
        ModelDir = packagedReady ? packaged : local;
    }

    public bool IsDownloaded() => File.Exists(TzfPath) && File.Exists(VadPath);

    public void EnsureDownloaded(Action<string>? log = null, Action<string, int, int>? progress = null)
    {
        if (IsDownloaded())
        {
            log?.Invoke("TinyASR pack already present.");
            return;
        }
        Directory.CreateDirectory(ModelDir);
        log?.Invoke($"Model: TinyASR {PackName} (HF: {Repo}, Apache-2.0)");
        ModelFiles.DownloadGzip(Repo, $"models/{PackName}.tzf.gz", TzfPath, log, progress);
        ModelFiles.DownloadGzip(Repo, "models/silero_vad.onnx.gz", VadPath, log, progress);
    }

    public void EnsureAvailable()
    {
        if (!File.Exists(TzfPath) || !File.Exists(VadPath))
        {
            throw new FileNotFoundException(
                $"TinyASR assets are missing from '{ModelDir}'. Deploy {PackName}.tzf (uncompressed) " +
                "and silero_vad.onnx there; see models/README.md for the download command.");
        }

        long length = new FileInfo(TzfPath).Length;
        if (length <= 0 || length >= MaxModelBytes)
            throw new InvalidDataException(
                $"TinyASR pack must be smaller than {MaxModelBytes / 1_000_000} MB; found {length:N0} bytes at '{TzfPath}'.");
    }
}