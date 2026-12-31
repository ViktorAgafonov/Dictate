using Rnnoise = global::RNNoise.NET;

namespace Dictate.Audio;

/// <summary>
/// Thin wrapper around the RNNoise neural noise suppressor (48 kHz, 480-sample
/// frames). The denoiser keeps internal state, so a fresh instance is required
/// whenever capture restarts (reusing state across discontinuous audio causes
/// pops). Input and output are normalized float samples in [-1, 1].
/// </summary>
public sealed class RnnoiseDenoiser : IDisposable
{
    private readonly Rnnoise.Denoiser _denoiser = new();
    private bool _disposed;

    /// <summary>Denoises a 48 kHz mono buffer in place (streaming; keeps state).</summary>
    public void Denoise(float[] samples48k)
    {
        if (_disposed || samples48k.Length == 0)
            return;
        _denoiser.Denoise(samples48k, finish: false);
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        _denoiser.Dispose();
    }
}