namespace Dictate.Audio;

/// <summary>
/// Stateful linear resampler for streaming audio chunks (keeps the fractional
/// position between Process calls, so chunk boundaries stay continuous).
/// Used when the capture device does not support 16 kHz.
/// </summary>
public sealed class LinearResampler
{
    private readonly double _ratio;
    private double _pos;
    private float _previousSample;
    private bool _hasPreviousSample;

    public LinearResampler(float srcRate, float dstRate)
    {
        if (!float.IsFinite(srcRate) || !float.IsFinite(dstRate) || srcRate <= 0 || dstRate <= 0)
            throw new ArgumentException("Rates must be positive");
        _ratio = srcRate / dstRate;
    }

    public void Reset()
    {
        _pos = 0;
        _previousSample = 0;
        _hasPreviousSample = false;
    }

    public float[] Process(float[] chunk)
    {
        if (chunk.Length == 0)
            return Array.Empty<float>();

        // _pos is relative to the beginning of this chunk. After each call it
        // is rebased by chunk.Length, so the fractional phase survives without
        // growing for the lifetime of a streaming capture.
        int capacity = checked((int)Math.Ceiling((chunk.Length + 1.0) / _ratio) + 2);
        var outBuf = new float[capacity];
        int n = 0;
        while (_pos < chunk.Length - 1)
        {
            float x0;
            float x1;
            double frac;
            if (_pos < 0)
            {
                // Interpolate across the previous/current chunk boundary.
                if (!_hasPreviousSample)
                    break;
                x0 = _previousSample;
                x1 = chunk[0];
                frac = _pos + 1.0;
            }
            else
            {
                int i0 = (int)_pos;
                frac = _pos - i0;
                x0 = chunk[i0];
                x1 = chunk[i0 + 1];
            }
            outBuf[n++] = (float)(x0 * (1.0 - frac) + x1 * frac);
            _pos += _ratio;
        }

        _pos -= chunk.Length;
        _previousSample = chunk[^1];
        _hasPreviousSample = true;
        return n == outBuf.Length ? outBuf : outBuf[..n];
    }
}
