# Codebase split

The solution is a monorepo with buildable project boundaries:

| Project | Owns |
|---|---|
| `Dictate.Core` | Audio I/O and processing (WAV, resampling, filters, denoiser), model descriptors (GigaAM-v4 INT8, TinyASR), shared downloader and path helpers, backend contract and result |
| `Dictate.Backend.Cpu` | ONNX Runtime (CPU) GigaAM-v4 INT8 inference (community graph), TinyASR P/Invoke backend, backend factory, character CTC decode |
| `Dictate` | WPF/CLI shell, audio capture, settings and user interaction |

`ITranscriptionBackend` and `TranscriptionResult` in Core are the shared seam.
New implementations should report the same audio duration, total, encode and
decode timings, token count, model and backend label so benchmark records stay
comparable. The desktop app references the CPU backend.

```powershell
dotnet build src\Dictate.Backend.Cpu\Dictate.Backend.Cpu.csproj -c Release
dotnet build Dictate.sln -c Release
```

GigaAM's CTC decode is greedy argmax/collapse over a character vocabulary;
the CPU backend exposes the GigaAM-v4 INT8 and TinyASR paths
through `TranscriptionBackendFactory`.

TinyASR runs through the native Rust engine `native\tinyasr\tinyasr.dll`
(built by `tools\build_tinyasr.ps1`, Apache-2.0) via the tinyasr C API; the
batch path uses the file API (push the whole phrase, drain JSON word pieces).

The shipped `gigaam-v4-int8` id is the community INT8 package
(ai-babai/gigaam-v4-onnx, ctc-e2e): `GigaAmV4Int8CpuBackend` runs their
`preprocessor.onnx` (waveform -> log-mel) into `model.int8.onnx` (log_probs
[1,T,146] + encoded_lengths), then per-frame argmax + `CharCtcDecoder` over
`tokens.txt` (blank 145). Model weights are never packaged: `ModelFiles`
downloads them on first use from Hugging Face into the model root (SHA-256
pins for the v4 package, gzip unpacking for the TinyASR pack).
