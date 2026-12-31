namespace Dictate.Asr;

/// <summary>
/// Community INT8 export of GigaAM-v4 (ai-sage/GigaAM-v4, revision 'ctc', MIT):
/// the ai-babai/gigaam-v4-onnx "ctc-e2e" package. Pipeline: preprocessor.onnx
/// (waveform -> 64-bin log-mel) -> model.int8.onnx (features -> log_probs
/// [B,T,146] + encoded_lengths) -> character CTC decode (tokens.txt, blank 145).
/// The SHA-256 pins were taken from the repo's SHA256SUMS on 2026-12-31; if the
/// repo revises a file, update the constants or delete the local copy and re-run
/// --download. LICENSE/NOTICE attribution ships alongside the weights.
/// </summary>
public sealed class GigaAmV4Int8Model
{
    public const string Id = "gigaam-v4-int8";
    public const string Repo = "ai-babai/gigaam-v4-onnx";
    public const long MaxModelBytes = 400_000_000;

    private const string ModelFile = "model.int8.onnx";
    private const string PreprocessorFile = "preprocessor.onnx";
    private const string TokensFile = "tokens.txt";

    // SHA-256 of the ctc-e2e files as listed in the repo's SHA256SUMS (2026-12-31).
    private const string ModelSha256 = "0f61ec8ca69517cb68e24531c5000053b80ab84cf7071cc294571edfae493462";
    private const string PreprocessorSha256 = "16766f24ee0b35f680854a1798e65dfc011fe818094b3e29c9fc3a86871d3a7b";
    private const string TokensSha256 = "c6a37fab667d53c37e66835c90083808daa116c3993c5e93ce518b5a3896de6e";

    public string ModelDir { get; }
    public string ModelId => Id;
    public string OnnxPath => Path.Combine(ModelDir, ModelFile);
    public string PreprocessorPath => Path.Combine(ModelDir, PreprocessorFile);
    public string TokensPath => Path.Combine(ModelDir, TokensFile);
    public string LicensePath => Path.Combine(ModelDir, "LICENSE");
    public string NoticePath => Path.Combine(ModelDir, "NOTICE");

    public GigaAmV4Int8Model(string? modelDir = null)
    {
        string? explicitDir = modelDir ?? Environment.GetEnvironmentVariable("DICTATE_GIGAAM_V4_INT8_MODEL_DIR");
        ModelDir = Path.GetFullPath(string.IsNullOrWhiteSpace(explicitDir)
            ? Path.Combine(ModelFiles.ModelRoot, Id)
            : explicitDir);
    }

    public bool IsDownloaded()
        => File.Exists(OnnxPath) && File.Exists(PreprocessorPath) && File.Exists(TokensPath);

    public void EnsureDownloaded(Action<string>? log = null, Action<string, int, int>? progress = null)
    {
        Directory.CreateDirectory(ModelDir);
        log?.Invoke($"Model: GigaAM-v4 INT8 (HF: {Repo}, ctc-e2e package, MIT)");
        ModelFiles.Download(Repo, $"ctc-e2e/{ModelFile}", OnnxPath, log, progress, ModelSha256);
        ModelFiles.Download(Repo, $"ctc-e2e/{PreprocessorFile}", PreprocessorPath, log, progress, PreprocessorSha256);
        ModelFiles.Download(Repo, $"ctc-e2e/{TokensFile}", TokensPath, log, progress, TokensSha256);
        // MIT text + upstream NOTICE (attribution required by the package), unpinned.
        ModelFiles.Download(Repo, "LICENSE", LicensePath, log, null, null);
        ModelFiles.Download(Repo, "NOTICE", NoticePath, log, null, null);
    }

    public void EnsureAvailable()
    {
        if (!IsDownloaded())
            throw new FileNotFoundException(
                $"GigaAM-v4 INT8 assets are missing from '{ModelDir}'. Download them with: " +
                $"Dictate.exe --download --model {Id}");
        long length = new FileInfo(OnnxPath).Length;
        if (length <= 0 || length >= MaxModelBytes)
            throw new InvalidDataException(
                $"GigaAM-v4 INT8 ONNX must be smaller than {MaxModelBytes / 1_000_000} MB; found {length:N0} bytes at '{OnnxPath}'.");
    }
}