using System.Collections.Concurrent;
using System.Text.RegularExpressions;
using NAudio.Wave;
using Dictate.Asr;
using Dictate.Audio;

namespace Dictate.Dictation;

/// <summary>Incremental text to insert; FinalPhrase marks completion of the audio phrase.</summary>
public sealed record DictationTextUpdate(int PhraseId, string Text, string? FinalPhrase, bool IsFirstChunk);

/// <summary>
/// Live dictation engine: mic capture (16 kHz mono) -> RMS-VAD phrase segmentation
/// -> background ASR with local-agreement partial text updates.
/// VAD is ported from the AMD RyzenAI-SW demo (0.1 s chunks, rms threshold) with a
/// shorter silence window suitable for interactive dictation.
/// </summary>
public sealed class DictationEngine : IDisposable
{
    private const int ChunkSamples = 1600;          // 0.1 s VAD chunk
    private static readonly Regex WordRegex = new(@"[\p{L}\p{N}]+(?:[-'’][\p{L}\p{N}]+)*",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private sealed record TranscriptionWork(int PhraseId, float[] Audio, bool IsFinal);

    /// <summary>
    /// Lead-in buffer size in samples: PreRollMs rounded UP to 100 ms VAD-chunk
    /// boundaries, so rolling the ring never clobbers data shifted into it.
    /// </summary>
    public static int PreRollSamples(int preRollMs)
    {
        int chunks = Math.Max(1, (preRollMs + 99) / 100);
        return chunks * ChunkSamples;
    }

    /// <summary>
    /// Adaptive partial-recognition interval. The live path re-encodes the whole
    /// growing phrase, so the work is O(n^2) in phrase length; widening the
    /// interval as the phrase grows keeps a 15 s monologue phrase affordable.
    /// 0-3 s: every base interval; 3-8 s: every 2x; 8 s+: every 3x. A 15 s phrase
    /// then gets ~7 partial passes (41 s of audio) instead of 15 (120 s), while
    /// the first seconds still update every base interval for responsive feedback.
    /// </summary>
    public static int AdaptivePartialInterval(int speechMs, int baseInterval) => speechMs switch
    {
        <= 3000 => baseInterval,
        <= 8000 => baseInterval * 2,
        _ => baseInterval * 3,
    };

    private readonly object _vadLock = new();
    private readonly object _ensureLock = new();

    private AppSettings _settings;
    private readonly Action<string> _log;

    private WaveInEvent? _waveIn;
    private float _captureRate;
    private LinearResampler? _resampler;
    // Voice cleanup chain (per capture session): RNNoise runs at the capture
    // rate (48 kHz); high-pass + gate run at 16 kHz after resampling.
    private RnnoiseDenoiser? _rnnoise;
    private BiquadHighPass? _highPass;
    private NoiseGate? _gate;
    private float[] _acc = new float[ChunkSamples * 4];
    private int _accLen;

    // capture diagnostics (reset on every StartCapture)
    private int _dataCallbacks;
    private bool _firstDataLogged;
    private int _lastDiagTick;
    private float _windowMaxRms;
    private float _peakRms;

    // VAD state (capture thread only, guarded by _vadLock)
    private float[] _preBuffer;
    private float[] _phrase = Array.Empty<float>();
    private int _phraseLen;
    private bool _inSpeech;
    private int _silentChunks;
    private int _speechChunks;
    private int _phraseSequence;
    private int _activePhraseId;
    private int _lastPartialSpeechMs;
    private readonly HashSet<int> _partialWorkPending = new();

    private ITranscriptionBackend? _transcriber;
    private Task<ITranscriptionBackend>? _ensureTask;
    private string? _ensureKey; // settings snapshot _ensureTask was created for
    private BlockingCollection<TranscriptionWork>? _phraseQueue;
    private Thread? _worker;
    private int _stopRequested;
    private int _stoppedFired;

    public event Action<DictationTextUpdate>? TextUpdated;
    public event Action<float>? Level;
    public event Action? Stopped;

    /// <summary>
    /// Fires during a first-run model download: (fileName, percent 0-100). Throttled
    /// to ~2%-steps or file switches so the UI progress bar can consume it directly.
    /// </summary>
    public event Action<string, int>? ModelDownloadProgress;

    public bool IsRunning { get; private set; }
    public ITranscriptionBackend? Transcriber => _transcriber;

    /// <summary>True while a first-run model download/load task is in flight.</summary>
    public bool IsModelInitializing
    {
        get
        {
            lock (_ensureLock)
                return _transcriber == null && _ensureTask != null && !_ensureTask.IsCompleted;
        }
    }

    public DictationEngine(AppSettings settings, Action<string>? log = null)
    {
        _settings = settings;
        _log = log ?? (_ => { });
        _preBuffer = new float[PreRollSamples(settings.PreRollMs)];
    }

    /// <summary>
    /// Applies new settings; resets the transcriber (and any in-flight init task)
    /// when the model, device or language changed. Callers mutate the shared
    /// AppSettings object in place, so the change check compares the NEW settings
    /// against the transcriber's own properties and the in-flight task's captured
    /// key — never against the (same) previous settings object.
    /// </summary>
    public void Configure(AppSettings settings)
    {
        bool changed = false;
        try
        {
            string newModel = CanonicalModelId(settings.Model);
            AsrDevice newDevice = ParseDevice(settings.Device);
            string? newLanguage = NormalizeLanguage(settings.Language);
            changed = (_transcriber != null &&
                (!string.Equals(_transcriber.ModelId, newModel, StringComparison.OrdinalIgnoreCase) ||
                 _transcriber.RequestedDevice != newDevice ||
                 _transcriber.Language != newLanguage)) ||
                // Drop an in-flight download task for a previous selection too:
                // keeping it would cache a backend for the old model once it finishes.
                (_ensureTask != null && !_ensureTask.IsCompleted &&
                 !string.Equals(_ensureKey, EnsureKey(newModel, newDevice, newLanguage), StringComparison.Ordinal));
        }
        catch
        {
            // unknown model/device name: keep what we have
        }
        _settings = settings;
        // VAD parameters (threshold / silence / phrase lengths) are read live by
        // ProcessVadChunk; only the lead-in cache size needs an explicit swap.
        lock (_vadLock)
        {
            int need = PreRollSamples(settings.PreRollMs);
            if (_preBuffer.Length != need)
                _preBuffer = new float[need]; // fresh buffer; next phrase re-primes it
        }
        if (changed)
        {
            lock (_ensureLock)
            {
                _transcriber?.Dispose();
                _transcriber = null;
                _ensureTask = null;
                _ensureKey = null;
            }
        }
    }

    /// <summary>Identity of the settings snapshot an init task was created for.</summary>
    private static string EnsureKey(string model, AsrDevice device, string? language) =>
        $"{model}|{device}|{language ?? "auto"}";

    public static (int Index, string Name)[] GetMics()
    {
        var list = new List<(int, string)>();
        int count = WaveInEvent.DeviceCount;
        for (int i = 0; i < count; i++)
        {
            string? name;
            try { name = WaveInEvent.GetCapabilities(i).ProductName; }
            catch { continue; }
            if (!string.IsNullOrEmpty(name))
                list.Add((i, name!));
        }
        return list.ToArray();
    }

    public static int FindMicIndex(string? name)
    {
        if (string.IsNullOrEmpty(name))
            return 0;
        foreach (var (index, n) in GetMics())
            if (string.Equals(n, name, StringComparison.OrdinalIgnoreCase))
                return index;
        return 0;
    }

    private static string? NormalizeLanguage(string? language)
    {
        language = (language ?? "").Trim().ToLowerInvariant();
        return language.Length == 0 || language == "auto" ? null : language;
    }

    private static string CanonicalModelId(string model) => model.Trim().ToLowerInvariant();

    private static AsrDevice ParseDevice(string device) => device.Trim().ToLowerInvariant() switch
    {
        "cpu" => AsrDevice.Cpu,
        _ => AsrDevice.Auto,
    };

    /// <summary>Starts capture and the ASR worker. ASR initialization (download/load) runs in the background.</summary>
    public void Start()
    {
        lock (_vadLock)
        {
            if (IsRunning)
                return;
            IsRunning = true;
            _stopRequested = 0;
            _stoppedFired = 0;
        }

        try
        {
            _phraseQueue = new BlockingCollection<TranscriptionWork>();
            var worker = new Thread(WorkerLoop) { IsBackground = true, Name = "asr-worker" };
            lock (_vadLock)
            {
                _worker = worker;
            }
            worker.Start();
            StartCapture();
        }
        catch
        {
            // Setup failed halfway (e.g. the mic is busy): roll back so the
            // engine can be started again. Otherwise IsRunning would stay true
            // and every further Start() would be a silent no-op.
            DoStop();
            lock (_vadLock)
            {
                _worker = null;
            }
            throw;
        }
        _log("Engine started.");
    }

    /// <summary>Stops capture, flushes the in-flight phrase and waits for the worker to finish.</summary>
    public void Stop()
    {
        bool wasRunning;
        Thread? worker;
        lock (_vadLock)
        {
            wasRunning = IsRunning;
            DoStop();
            // Take this cycle's worker before a fast Start() can replace it:
            // joining the new worker would block up to 90 s.
            worker = _worker;
            _worker = null;
        }
        if (!wasRunning)
            return; // nothing to stop (e.g. Dispose() at shutdown after an explicit Stop())
        worker?.Join(TimeSpan.FromSeconds(90));
        _log("Engine stopped.");
        FireStopped();
    }

    private void DoStop()
    {
        if (Interlocked.Exchange(ref _stopRequested, 1) == 1)
            return;
        IsRunning = false;
        StopCapture();
        _phraseQueue?.CompleteAdding();
    }

    private void FireStopped()
    {
        if (Interlocked.Exchange(ref _stoppedFired, 1) == 0)
            Stopped?.Invoke();
    }

    /// <summary>Downloads/loads the transcriber in the background (cached).</summary>
    public Task<ITranscriptionBackend> EnsureTranscriberAsync()
    {
        lock (_ensureLock)
        {
            if (_transcriber != null)
                return Task.FromResult(_transcriber);
            if (_ensureTask != null)
                return _ensureTask;
            return CreateTranscriberTask();
        }
    }

    private Task<ITranscriptionBackend> CreateTranscriberTask()
    {
        // Snapshot settings: Configure() drops the task reference on a model
        // switch but cannot stop the in-flight task, so completion re-checks
        // that the selection still matches before caching the backend.
        AsrDevice device = ParseDevice(_settings.Device);
        string model = _settings.Model;
        var language = NormalizeLanguage(_settings.Language);
        string ensureKey = EnsureKey(CanonicalModelId(model), device, language);

        Task<ITranscriptionBackend> t;
        // Assign under the same lock that guards the task's stale check: the task
        // thread blocks on _ensureLock until the fields are in place, so it can
        // never complete against a stale _ensureKey. (EnsureTranscriberAsync
        // already holds this lock; Monitor is reentrant. The caller never waits
        // on the task while holding the lock, so no deadlock.)
        lock (_ensureLock)
        {
            t = Task.Run(() =>
            {
                _log($"ASR init: model={model} device={device} lang={language ?? "auto"}");

                // First-run model download: log progress (also shown in the UI status
                // line) and forward it to ModelDownloadProgress for the UI progress
                // bar. The callback fires per 64 KB chunk: log on 10%-steps, forward
                // to the UI on 2%-steps or a file switch.
                string lastFile = "";
                int lastPct = -1;
                string lastUiFile = "";
                int lastUiPct = -100;
                var tr = TranscriptionBackendFactory.Create(model, device.ToString(), language, _log,
                    (name, pct, _) =>
                    {
                        if (pct >= 0 && (name != lastUiFile || pct - lastUiPct >= 2))
                        {
                            lastUiFile = name;
                            lastUiPct = pct;
                            ModelDownloadProgress?.Invoke(name, pct);
                        }
                        if (pct < 0 || pct % 10 != 0 || (name == lastFile && pct == lastPct))
                            return;
                        lastFile = name;
                        lastPct = pct;
                        _log($"  {name}: {pct}%");
                    });

                bool stale;
                lock (_ensureLock)
                {
                    stale = !string.Equals(_ensureKey, ensureKey, StringComparison.Ordinal);
                    if (!stale)
                    {
                        _transcriber?.Dispose(); // replace a backend cached by an earlier task
                        _transcriber = tr;
                    }
                }
                if (stale)
                {
                    // A different selection was made while this one downloaded/loaded:
                    // do not cache it, let the caller retry for the current selection.
                    tr.Dispose();
                    _log($"ASR init aborted: settings changed during initialization (now {_settings.Model}).");
                    throw new OperationCanceledException(
                        $"Settings changed during initialization (now: {_settings.Model}).");
                }
                _log($"ASR ready (ep={tr.EpUsed}).");
                return tr;
            });
            _ensureTask = t;
            _ensureKey = ensureKey;
        }
        // Clear only this failed task. A later caller can then retry, while a
        // concurrent EnsureTranscriberAsync shares the in-flight initialization.
        _ = t.ContinueWith(completed =>
        {
            if (!completed.IsFaulted && !completed.IsCanceled)
                return;
            lock (_ensureLock)
            {
                if (ReferenceEquals(_ensureTask, completed))
                    _ensureTask = null;
            }
        }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        return t;
    }

    private void DisposeFilters()
    {
        _rnnoise?.Dispose();
        _rnnoise = null;
        _highPass = null;
        _gate = null;
    }

    private void StartCapture()
    {
        int index = FindMicIndex(_settings.MicDeviceName);

        // Reset per-run state before anything that can throw.
        _acc = new float[ChunkSamples * 4];
        _accLen = 0;
        _resampler = null;
        DisposeFilters();
        _dataCallbacks = 0;
        _firstDataLogged = false;
        _lastDiagTick = Environment.TickCount;
        _windowMaxRms = 0;
        _peakRms = 0;

        // NewWaveIn never starts the device; StartRecording is called exactly once here.
        WaveInEvent? w = null;
        float rate = 0; // always assigned on every reachable path below
        bool rnnoise = _settings.EnableNoiseSuppression;

        if (rnnoise)
        {
            // RNNoise needs a 48 kHz input; resample to 16 kHz afterwards.
            try
            {
                w = NewWaveIn(index, 48000);
                rate = 48000;
                _resampler = new LinearResampler(rate, AudioFormat.SampleRate);
                _rnnoise = new RnnoiseDenoiser();
                w.StartRecording();
            }
            catch (Exception ex)
            {
                _log($"48 kHz capture for noise suppression failed ({ex.Message}); continuing without RNNoise");
                w?.Dispose();
                w = null;
                _rnnoise = null;
                _resampler = null;
                rnnoise = false;
            }
        }

        if (!rnnoise)
        {
            // 16 kHz first; if the device rejects it, fall back to 48 kHz + resample.
            try
            {
                w = NewWaveIn(index, AudioFormat.SampleRate);
                rate = AudioFormat.SampleRate;
                _resampler = null;
                w.StartRecording();
            }
            catch (Exception ex)
            {
                _log($"16 kHz capture failed ({ex.Message}); falling back to 48 kHz + resample");
                w?.Dispose();
                w = null;
                try
                {
                    w = NewWaveIn(index, 48000);
                    rate = 48000;
                    // Install the resampler before StartRecording: the first
                    // DataAvailable callback can arrive as soon as capture starts.
                    _resampler = new LinearResampler(rate, AudioFormat.SampleRate);
                    w.StartRecording();
                }
                catch
                {
                    w?.Dispose();
                    _resampler = null;
                    throw;
                }
            }
        }

        _waveIn = w;
        _captureRate = rate;

        // 16 kHz post-resample cleanup filters (independent of the capture rate).
        if (_settings.EnableHighPass)
            _highPass = new BiquadHighPass(AudioFormat.SampleRate, _settings.HighPassCutoffHz);
        if (_settings.EnableNoiseGate)
            _gate = new NoiseGate(AudioFormat.SampleRate, _settings.GateThreshold);

        _log($"Capture started: mic[{index}], {rate} Hz" +
             $"{(_rnnoise != null ? " + RNNoise" : "")}" +
             $"{(_highPass != null ? " + high-pass" : "")}" +
             $"{(_gate != null ? " + gate" : "")}" +
             $"{(rate == AudioFormat.SampleRate ? "" : " -> 16000 (resample)")}");
    }

    /// <summary>
    /// Creates a WaveInEvent subscribed to <see cref="OnData"/> but not started;
    /// the caller invokes StartRecording exactly once.
    /// </summary>
    private WaveInEvent NewWaveIn(int index, int rate)
    {
        var w = new WaveInEvent
        {
            DeviceNumber = index,
            WaveFormat = new WaveFormat(rate, 16, 1),
            BufferMilliseconds = 100,
        };
        w.DataAvailable += OnData;
        w.RecordingStopped += OnRecordingStopped;
        return w;
    }

    /// <summary>
    /// Logs capture-thread failures. A silent device death would otherwise leave
    /// the UI "running" with no data and no trace in the log.
    /// </summary>
    private void OnRecordingStopped(object? sender, StoppedEventArgs e)
    {
        if (e.Exception != null)
            _log($"Capture stopped with error: {e.Exception.Message}");
        else if (Volatile.Read(ref _stopRequested) == 0)
            _log("Capture stopped unexpectedly (no exception).");
    }

    private void OnData(object? sender, WaveInEventArgs e)
    {
        try
        {
            ProcessData(e);
        }
        catch (Exception ex)
        {
            // An exception here used to kill the data flow silently: the engine
            // stayed "running" while VAD never saw another sample.
            _log($"Capture data error: {ex.Message}");
        }
    }

    private void ProcessData(WaveInEventArgs e)
    {
        int srcSamples = e.BytesRecorded / 2;
        if (srcSamples == 0)
            return;

        var src = new float[srcSamples];
        for (int i = 0; i < srcSamples; i++)
            src[i] = BitConverter.ToInt16(e.Buffer, i * 2) / 32768f;

        // RNNoise runs at the capture rate (48 kHz), before resampling.
        if (_rnnoise != null)
            _rnnoise.Denoise(src);

        if (_resampler != null)
            src = _resampler.Process(src);
        if (src.Length == 0)
            return;

        // High-pass + gate run at 16 kHz (after resampling), in place.
        if (_highPass != null)
            _highPass.Process(src);
        if (_gate != null)
            _gate.Process(src);

        // Mic gain (clamped to avoid clipping): boosts a quiet microphone before
        // VAD, ASR and the level meter. Read live so the slider takes effect at once.
        float gain = _settings.MicGain;
        if (gain > 1.001f)
        {
            for (int i = 0; i < src.Length; i++)
            {
                float v = src[i] * gain;
                src[i] = v > 1f ? 1f : (v < -1f ? -1f : v);
            }
        }

        // level (for UI)
        float rms = 0;
        for (int i = 0; i < src.Length; i++)
            rms += src[i] * src[i];
        rms = MathF.Sqrt(rms / src.Length);
        Level?.Invoke(rms);

        // capture diagnostics: first callback, then a peak-RMS line every ~2 s
        int callbacks = Interlocked.Increment(ref _dataCallbacks);
        int now = Environment.TickCount;
        if (rms > _windowMaxRms) _windowMaxRms = rms;
        if (rms > _peakRms) _peakRms = rms;
        if (!_firstDataLogged)
        {
            _firstDataLogged = true;
            _lastDiagTick = now;
            _log($"Capture data: first callback, {e.BytesRecorded} bytes, rms={rms:F3}");
        }
        else if (now - _lastDiagTick >= 2000)
        {
            _lastDiagTick = now;
            _log($"Capture level: rms={rms:F3} peak={_peakRms:F3} callbacks={callbacks}");
            _windowMaxRms = 0;
        }

        // feed the 1600-sample VAD accumulator
        if (_accLen + src.Length > _acc.Length)
        {
            var grown = new float[_acc.Length * 2];
            Array.Copy(_acc, grown, _accLen);
            _acc = grown;
        }
        Array.Copy(src, 0, _acc, _accLen, src.Length);
        _accLen += src.Length;

        while (_accLen >= ChunkSamples)
        {
            var chunk = new float[ChunkSamples];
            Array.Copy(_acc, 0, chunk, 0, ChunkSamples);
            if (_accLen > ChunkSamples)
                Array.Copy(_acc, ChunkSamples, _acc, 0, _accLen - ChunkSamples);
            _accLen -= ChunkSamples;
            ProcessVadChunk(chunk);
        }
    }

    private void ProcessVadChunk(float[] chunk)
    {
        float rms = 0;
        for (int i = 0; i < chunk.Length; i++)
            rms += chunk[i] * chunk[i];
        rms = MathF.Sqrt(rms / chunk.Length);
        bool voiced = rms >= _settings.SilenceThreshold;

        lock (_vadLock)
        {
            // roll the lead-in buffer (ring of the last N chunks)
            int preLen = _preBuffer.Length;
            int shift = Math.Min(ChunkSamples, preLen);
            Array.Copy(_preBuffer, 0, _preBuffer, shift, preLen - shift);
            Array.Copy(chunk, 0, _preBuffer, preLen - chunk.Length, chunk.Length);

            if (!_inSpeech)
            {
                if (voiced)
                {
                    _inSpeech = true;
                    _silentChunks = 0;
                    _speechChunks = 0;
                    _activePhraseId = ++_phraseSequence;
                    _lastPartialSpeechMs = 0;
                    _phrase = (float[])_preBuffer.Clone();
                    _phraseLen = _phrase.Length;
                }
                return;
            }

            _speechChunks++;
            if (voiced)
                _silentChunks = 0;
            else
                _silentChunks++;

            AppendToPhrase(chunk);

            int chunkMs = 100;
            bool silenceDone = _silentChunks * chunkMs >= _settings.SilenceMs;
            bool tooLong = _speechChunks * chunkMs >= _settings.MaxPhraseMs;

            int speechMs = _speechChunks * chunkMs;
            int baseInterval = Math.Clamp(_settings.PartialIntervalMs, 500, 5000);
            int partialIntervalMs = AdaptivePartialInterval(speechMs, baseInterval);
            if (!silenceDone && !tooLong && speechMs >= _settings.MinPhraseMs &&
                speechMs - _lastPartialSpeechMs >= partialIntervalMs)
            {
                _lastPartialSpeechMs = speechMs;
                if (_partialWorkPending.Add(_activePhraseId))
                {
                    _phraseQueue?.Add(new TranscriptionWork(_activePhraseId, CopyPhrase(), IsFinal: false));
                    _log($"VAD: queued live partial at {speechMs} ms");
                }
            }

            if (silenceDone || tooLong)
            {
                int trail = Math.Min(_silentChunks * ChunkSamples,
                    _settings.TrailTrimMs * AudioFormat.SampleRate / 1000);
                if (trail > 0 && _phraseLen > ChunkSamples + trail)
                    _phraseLen -= trail;

                int phraseMs = _speechChunks * chunkMs;
                if (phraseMs >= _settings.MinPhraseMs)
                {
                    var done = CopyPhrase();
                    _log($"VAD: phrase {phraseMs} ms ({done.Length / 16000f:F1} s)");
                    _phraseQueue?.Add(new TranscriptionWork(_activePhraseId, done, IsFinal: true));
                }
                else
                {
                    _log($"VAD: phrase skipped ({phraseMs} ms < min {_settings.MinPhraseMs} ms)");
                }
                _inSpeech = false;
                _phraseLen = 0;
            }
        }
    }

    private void AppendToPhrase(float[] chunk)
    {
        if (_phraseLen + chunk.Length > _phrase.Length)
        {
            var grown = new float[Math.Max(_phrase.Length * 2, _phraseLen + chunk.Length)];
            Array.Copy(_phrase, grown, _phraseLen);
            _phrase = grown;
        }
        Array.Copy(chunk, 0, _phrase, _phraseLen, chunk.Length);
        _phraseLen += chunk.Length;
    }

    private float[] CopyPhrase()
    {
        var copy = new float[_phraseLen];
        Array.Copy(_phrase, 0, copy, 0, _phraseLen);
        return copy;
    }

    private void StopCapture()
    {
        var w = _waveIn;
        _waveIn = null;
        if (w != null)
        {
            _log($"Capture stats: {_dataCallbacks} callbacks, peak rms {_peakRms:F3}");
            w.DataAvailable -= OnData;
            w.RecordingStopped -= OnRecordingStopped;
            try { w.StopRecording(); }
            catch { /* already stopped */ }
            w.Dispose();
        }

        // Release the per-session cleanup filters (RNNoise holds native state).
        DisposeFilters();

        // flush a partial phrase
        lock (_vadLock)
        {
            if (_inSpeech)
            {
                int minSamples = (int)(_settings.MinPhraseMs / 1000.0 * AudioFormat.SampleRate);
                if (_phraseLen >= minSamples)
                {
                    _log("VAD: flushing final partial phrase");
                    _phraseQueue?.Add(new TranscriptionWork(_activePhraseId, CopyPhrase(), IsFinal: true));
                }
                _inSpeech = false;
                _phraseLen = 0;
            }
        }
    }

    private void WorkerLoop()
    {
        try
        {
            _transcriber ??= EnsureTranscriberAsync().GetAwaiter().GetResult();
        }
        catch (Exception ex)
        {
            _log($"ASR init failed: {ex.Message}");
            DoStop();
            FireStopped();
            return;
        }

        BlockingCollection<TranscriptionWork>? queue = _phraseQueue;
        if (queue == null)
            return;

        var phraseStates = new Dictionary<int, PhraseRecognitionState>();
        foreach (TranscriptionWork work in queue.GetConsumingEnumerable())
        {
            var tr = _transcriber;
            try
            {
                if (tr == null)
                {
                    _log("ASR work skipped: backend is unavailable.");
                    if (work.IsFinal)
                    {
                        phraseStates.Remove(work.PhraseId);
                        TextUpdated?.Invoke(new DictationTextUpdate(work.PhraseId, string.Empty,
                            FinalPhrase: string.Empty, IsFirstChunk: false));
                    }
                    continue;
                }

                var r = tr.Transcribe(work.Audio);
                _log($"ASR: audio={r.AudioSeconds:F1}s total={r.TotalMs} ms encode={r.EncodeMs} decode={r.DecodeMs} tokens={r.TokenCount} ep={r.Device}");
                string text = NormalizeTranscript(r.Text);
                if (work.IsFinal)
                {
                    phraseStates.TryGetValue(work.PhraseId, out PhraseRecognitionState? state);
                    string tail = GetUncommittedTail(text, state);
                    _log($"ASR final: {text}");
                    TextUpdated?.Invoke(new DictationTextUpdate(work.PhraseId, tail, text,
                        IsFirstChunk: state?.HasEmittedText != true));
                    phraseStates.Remove(work.PhraseId);
                }
                else
                {
                    if (!phraseStates.TryGetValue(work.PhraseId, out PhraseRecognitionState? state))
                    {
                        state = new PhraseRecognitionState();
                        phraseStates.Add(work.PhraseId, state);
                    }

                    bool wasDiverged = state.Diverged;
                    string delta = state.Observe(text);
                    if (!wasDiverged && state.Diverged)
                        _log("ASR partial: a previously committed word changed; pausing partial commits until phrase finalization.");
                    if (delta.Length > 0)
                    {
                        _log($"ASR partial stable: {delta.Trim()}");
                        bool isFirstChunk = !state.HasEmittedText;
                        state.HasEmittedText = true;
                        TextUpdated?.Invoke(new DictationTextUpdate(work.PhraseId, delta,
                            FinalPhrase: null, IsFirstChunk: isFirstChunk));
                    }
                }
            }
            catch (Exception ex)
            {
                _log($"ASR error: {ex.Message}");
                if (work.IsFinal)
                {
                    phraseStates.Remove(work.PhraseId);
                    TextUpdated?.Invoke(new DictationTextUpdate(work.PhraseId, string.Empty,
                        FinalPhrase: string.Empty, IsFirstChunk: false));
                }
            }
            finally
            {
                if (!work.IsFinal)
                {
                    lock (_vadLock)
                        _partialWorkPending.Remove(work.PhraseId);
                }
            }
        }
    }

    private static string NormalizeTranscript(string text) =>
        Regex.Replace((text ?? string.Empty).Trim(), @"\s+", " ");

    private string GetUncommittedTail(string finalText, PhraseRecognitionState? state)
    {
        if (state == null || state.CommittedWords == 0)
            return finalText;

        MatchCollection words = WordRegex.Matches(finalText);
        int skipWords = Math.Min(state.CommittedWords, words.Count);
        for (int i = 0; i < skipWords; i++)
        {
            if (!string.Equals(state.CommittedWordKeys[i], words[i].Value, StringComparison.Ordinal))
            {
                _log("ASR final: committed live prefix differs from final recognition; keeping already inserted words.");
                break;
            }
        }

        if (skipWords == 0)
            return finalText;
        int end = words[skipWords - 1].Index + words[skipWords - 1].Length;
        return finalText[end..];
    }

    private static int CommonWordPrefix(MatchCollection left, MatchCollection right)
    {
        int count = Math.Min(left.Count, right.Count);
        int i = 0;
        while (i < count && string.Equals(left[i].Value, right[i].Value, StringComparison.Ordinal))
            i++;
        return i;
    }

    private sealed class PhraseRecognitionState
    {
        public string PreviousHypothesis { get; set; } = string.Empty;
        public int CommittedWords { get; set; }
        public List<string> CommittedWordKeys { get; } = new();
        public bool Diverged { get; set; }
        public bool HasEmittedText { get; set; }

        public string Observe(string hypothesis)
        {
            if (PreviousHypothesis.Length == 0)
            {
                PreviousHypothesis = hypothesis;
                return string.Empty;
            }

            MatchCollection previousWords = WordRegex.Matches(PreviousHypothesis);
            MatchCollection currentWords = WordRegex.Matches(hypothesis);
            int commonWords = CommonWordPrefix(previousWords, currentWords);
            for (int i = 0; i < CommittedWords; i++)
            {
                if (i >= currentWords.Count ||
                    !string.Equals(CommittedWordKeys[i], currentWords[i].Value, StringComparison.Ordinal))
                {
                    Diverged = true;
                    break;
                }
            }

            string delta = string.Empty;
            int stableWords = Math.Max(0, commonWords - 1); // leave the newest word editable
            if (!Diverged && stableWords > CommittedWords)
            {
                int start = CommittedWords == 0
                    ? 0
                    : currentWords[CommittedWords - 1].Index + currentWords[CommittedWords - 1].Length;
                int end = currentWords[stableWords - 1].Index + currentWords[stableWords - 1].Length;
                delta = hypothesis[start..end];
                if (CommittedWords == 0)
                    delta = delta.TrimStart();

                for (int i = CommittedWords; i < stableWords; i++)
                    CommittedWordKeys.Add(currentWords[i].Value);
                CommittedWords = stableWords;
            }

            PreviousHypothesis = hypothesis;
            return delta;
        }
    }

    public void Dispose()
    {
        Stop();
        DisposeFilters();
        lock (_ensureLock)
        {
            _transcriber?.Dispose();
            _transcriber = null;
            _ensureTask = null;
            _ensureKey = null;
        }
    }
}
