using System.Diagnostics;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;
using Dictate.Audio;

namespace Dictate.Asr;

/// <summary>
/// Portable CPU backend for the community GigaAM-v4 INT8 CTC package
/// (ai-babai/gigaam-v4-onnx, ctc-e2e): preprocessor.onnx turns the 16 kHz
/// waveform into 64-bin log-mel, model.int8.onnx (dynamically quantized encoder,
/// INT8 weights) produces log_probs [1,T,146] + encoded_lengths; decoding is a
/// per-frame argmax plus CharCtcDecoder over the tokens.txt vocabulary (blank 145).
/// </summary>
public sealed class GigaAmV4Int8CpuBackend : ITranscriptionBackend
{
    private const int Classes = 146; // 145 characters + blank; cross-checked against tokens.txt and output metadata

    private readonly GigaAmV4Int8Model _model;
    private readonly InferenceSession _preprocessor;
    private readonly InferenceSession _asr;
    private readonly CharCtcDecoder _decoder;
    private readonly object _runLock = new();

    public string ModelId => _model.ModelId;
    public AsrDevice RequestedDevice { get; }
    public AsrDevice Device => AsrDevice.Cpu;
    public string? Language { get; }
    public string EpUsed => "CPUExecutionProvider";
    public string BackendName => "CPU";

    public GigaAmV4Int8CpuBackend(GigaAmV4Int8Model model, AsrDevice requestedDevice, string? language, Action<string>? log = null)
    {
        model.EnsureAvailable();
        _model = model;
        RequestedDevice = requestedDevice;
        Language = string.IsNullOrWhiteSpace(language) || language.Equals("auto", StringComparison.OrdinalIgnoreCase)
            ? null
            : language.Trim().ToLowerInvariant();

        _decoder = new CharCtcDecoder(LoadVocabulary(model.TokensPath));
        if (_decoder.BlankId != Classes - 1)
            throw new InvalidDataException(
                $"tokens.txt vocabulary ({_decoder.Vocabulary.Count} characters + blank {_decoder.BlankId}) " +
                $"does not match the {Classes}-class head.");

        using var options = new SessionOptions
        {
            GraphOptimizationLevel = GraphOptimizationLevel.ORT_ENABLE_ALL,
            ExecutionMode = ExecutionMode.ORT_SEQUENTIAL,
            IntraOpNumThreads = Math.Max(1, Math.Min(Environment.ProcessorCount, 8)),
        };
        _preprocessor = new InferenceSession(model.PreprocessorPath, options);
        _asr = new InferenceSession(model.OnnxPath, options);
        ValidateContracts();
        log?.Invoke($"GigaAM-v4 INT8 loaded ({new FileInfo(model.OnnxPath).Length / 1048576.0:F1} MiB ONNX + preprocessor, " +
                    $"{_decoder.Vocabulary.Count} characters + blank id {_decoder.BlankId} on CPU).");
    }

    /// <summary>
    /// Parses tokens.txt ("token index" lines, U+2581 represents a space, the
    /// &lt;blk&gt; line marks the blank). Returns the character entries in index
    /// order so CharCtcDecoder's blank-is-one-past-the-end rule lands on 145.
    /// </summary>
    private static IReadOnlyList<string> LoadVocabulary(string tokensPath)
    {
        var byIndex = new SortedDictionary<int, string>();
        int blankIndex = -1;
        foreach (string rawLine in File.ReadLines(tokensPath))
        {
            string line = rawLine.TrimEnd();
            if (line.Length == 0)
                continue;
            int sep = line.LastIndexOf(' ');
            if (sep <= 0 || !int.TryParse(line[(sep + 1)..], out int index))
                throw new InvalidDataException($"tokens.txt: malformed line '{rawLine}'.");
            string token = line[..sep].Replace("\u2581", " ");
            if (token == "<blk>")
                blankIndex = index;
            else
                byIndex[index] = token;
        }
        if (blankIndex < 0)
            throw new InvalidDataException("tokens.txt must contain the CTC blank token <blk>.");
        if (byIndex.Count != blankIndex)
            throw new InvalidDataException(
                $"tokens.txt: expected dense indices 0..{blankIndex - 1}, found {byIndex.Count} entries " +
                $"with blank at {blankIndex}.");
        for (int i = 0; i < blankIndex; i++)
        {
            if (!byIndex.ContainsKey(i))
                throw new InvalidDataException($"tokens.txt: missing index {i}.");
        }
        return byIndex.Values.ToList();
    }

    public TranscriptionResult Transcribe(float[] samples16k)
    {
        var total = Stopwatch.StartNew();
        if (samples16k.Length == 0)
            return new TranscriptionResult { Text = "", AudioSeconds = 0, Backend = BackendName, Device = EpUsed, Model = ModelId };

        var encode = Stopwatch.StartNew();
        long[] labels;
        lock (_runLock)
        {
            using var waveValue = OrtValue.CreateTensorValueFromMemory(samples16k, new long[] { 1, samples16k.Length });
            using var waveLenValue = OrtValue.CreateTensorValueFromMemory(new long[] { samples16k.Length }, new long[] { 1 });
            using var runOptions = new RunOptions();
            using var preOut = _preprocessor.Run(runOptions,
                new[] { "waveforms", "waveform_lengths" },
                new OrtValue[] { waveValue, waveLenValue },
                new[] { "features", "feature_lengths" });
            using var asrOut = _asr.Run(runOptions,
                new[] { "features", "feature_lengths" },
                preOut,
                new[] { "log_probs", "encoded_lengths" });
            // Batch 1 is guaranteed by this host; ValidateContracts pins the types.
            // log_probs [1, T, 146] float: T = span.Length / 146; decode the first
            // encoded_lengths[0] frames only (padding frames must not leak in).
            ReadOnlySpan<long> encoded = asrOut[1].GetTensorDataAsSpan<long>();
            if (encoded.Length < 1)
                throw new InvalidDataException("encoded_lengths must carry the batch dimension.");
            int frames = (int)encoded[0];
            ReadOnlySpan<float> logProbs = asrOut[0].GetTensorDataAsSpan<float>();
            if (logProbs.Length % Classes != 0 || logProbs.Length / Classes < frames)
                throw new InvalidDataException(
                    $"log_probs layout mismatch: {logProbs.Length} floats vs encoded_lengths={frames}.");
            labels = new long[frames];
            for (int t = 0; t < frames; t++)
            {
                int best = 0;
                float bestValue = logProbs[t * Classes];
                for (int c = 1; c < Classes; c++)
                {
                    float v = logProbs[t * Classes + c];
                    if (v > bestValue)
                    {
                        bestValue = v;
                        best = c;
                    }
                }
                labels[t] = best;
            }
        }
        long encodeMs = encode.ElapsedMilliseconds;

        var decode = Stopwatch.StartNew();
        var (text, tokenCount) = _decoder.Decode(labels);
        long decodeMs = decode.ElapsedMilliseconds;

        return new TranscriptionResult
        {
            Text = text,
            AudioSeconds = samples16k.Length / (float)AudioFormat.SampleRate,
            TotalMs = total.ElapsedMilliseconds,
            EncodeMs = encodeMs,
            DecodeMs = decodeMs,
            TokenCount = tokenCount,
            Backend = BackendName,
            Device = EpUsed,
            Model = ModelId,
        };
    }

    private void ValidateContracts()
    {
        foreach (string name in new[] { "waveforms", "waveform_lengths" })
            if (!_preprocessor.InputNames.Contains(name))
                throw new InvalidDataException($"preprocessor.onnx must accept input '{name}'.");
        foreach (string name in new[] { "features", "feature_lengths" })
        {
            if (!_preprocessor.OutputNames.Contains(name))
                throw new InvalidDataException($"preprocessor.onnx must produce '{name}'.");
            if (!_asr.InputNames.Contains(name))
                throw new InvalidDataException($"model.int8.onnx must accept input '{name}'.");
        }
        foreach (string name in new[] { "log_probs", "encoded_lengths" })
            if (!_asr.OutputNames.Contains(name))
                throw new InvalidDataException($"model.int8.onnx must produce '{name}'.");

        var logProbsMeta = _asr.OutputMetadata["log_probs"];
        if (logProbsMeta.ElementDataType != TensorElementType.Float ||
            logProbsMeta.Dimensions.Length != 3 || logProbsMeta.Dimensions[2] != Classes)
            throw new InvalidDataException(
                $"Unexpected log_probs metadata: {logProbsMeta.ElementDataType} [{string.Join(",", logProbsMeta.Dimensions)}]; " +
                $"expected float [batch, frames, {Classes}].");
        var encodedMeta = _asr.OutputMetadata["encoded_lengths"];
        if (encodedMeta.ElementDataType != TensorElementType.Int64)
            throw new InvalidDataException($"encoded_lengths must be int64, got {encodedMeta.ElementDataType}.");
    }

    public void Dispose()
    {
        _preprocessor.Dispose();
        _asr.Dispose();
    }
}