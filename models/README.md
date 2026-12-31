# Local ASR models

The distributed package ships **no model weights**: Dictate downloads them on
first use into the model root — `%LOCALAPPDATA%\Dictate\models` (override with
`DICTATE_MODEL_ROOT`). This directory holds the local development copies and is
ignored by Git.

## Shipped models (downloaded on first use)

### GigaAM-v4 INT8 (default model, id `gigaam-v4-int8`)

Community INT8 export of GigaAM-v4: **`ai-babai/gigaam-v4-onnx`**, `ctc-e2e`
package (MIT). The repo's `NOTICE` attributes the GigaAM weights and code to the
Giga team (MIT) and notes upstream encoder code adapted from Xiaomi Corp.,
Daniel Povey and Zengwei Yao (Apache-2.0). Original weights:
`ai-sage/GigaAM-v4` revision `ctc` (MIT), character-level CTC e2e head.

| File | Size | Role |
|---|---:|---|
| `model.int8.onnx` | ~231 MiB | CTC encoder+head, dynamic weight-only INT8 quantization |
| `preprocessor.onnx` | ~0.4 MiB | waveform -> 64-bin log-mel (`waveforms`/`waveform_lengths` in, `features`/`feature_lengths` out) |
| `tokens.txt` | <1 KiB | 146-entry vocabulary (U+2581 = space, `<blk>` = blank 145) |
| `LICENSE`, `NOTICE` | — | attribution, downloaded alongside the weights |

The app verifies SHA-256 pins (constants in `GigaAmV4Int8Model`, taken from the
repo's `SHA256SUMS` on 2026-12-31) after each fresh download. If the repo
revises a file, update the pins or delete the local copy and re-download.

```powershell
# What the app does (or just run: Dictate.exe --download --model gigaam-v4-int8)
$dir = Join-Path (Resolve-Path .\models).Path 'gigaam-v4-int8'
New-Item -ItemType Directory -Force -Path $dir | Out-Null
$base = 'https://huggingface.co/ai-babai/gigaam-v4-onnx/resolve/main'
curl.exe -L -o (Join-Path $dir 'model.int8.onnx') "$base/ctc-e2e/model.int8.onnx"
curl.exe -L -o (Join-Path $dir 'preprocessor.onnx') "$base/ctc-e2e/preprocessor.onnx"
curl.exe -L -o (Join-Path $dir 'tokens.txt') "$base/ctc-e2e/tokens.txt"
curl.exe -L -o (Join-Path $dir 'LICENSE') "$base/LICENSE"
curl.exe -L -o (Join-Path $dir 'NOTICE') "$base/NOTICE"
```

`DICTATE_GIGAAM_V4_INT8_MODEL_DIR` overrides the directory during development.

### TinyASR (id `tinyasr-en-ru-uk`)

TinyASR (Telegram, Apache-2.0): INT4 pack `en-ru-uk.tzf` (~36.5 MiB, en/ru/uk)
plus `silero_vad.onnx` (~2 MiB). The HF repo (`TelegramMessenger/TinyASR`)
ships `.gz` archives; the app downloads and unpacks them automatically
(`Dictate.exe --download --model tinyasr`). The native engine
`native\tinyasr\tinyasr.dll` is built by `tools\build_tinyasr.ps1` (Rust + MSVC
Build Tools) and ships inside the package. `DICTATE_TINYASR_MODEL_DIR` overrides
the directory during development.

## Evaluation

Current measurements (community INT8 + TinyASR, 3 warm runs): root README,
section "Методика измерения качества и скорости".