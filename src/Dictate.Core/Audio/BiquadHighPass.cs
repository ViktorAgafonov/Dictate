namespace Dictate.Audio;

/// <summary>
/// Biquad high-pass filter (RBJ cookbook), processing in place. Removes
/// low-frequency rumble, HVAC hum and electrical noise below the cutoff.
/// Stateful: one instance per capture session; recreated on restart.
/// </summary>
public sealed class BiquadHighPass
{
    private readonly double _b0, _b1, _b2, _a1, _a2;
    private double _x1, _x2, _y1, _y2;

    public BiquadHighPass(int sampleRate, double cutoffHz, double q = 0.7071)
    {
        if (sampleRate <= 0)
            throw new ArgumentOutOfRangeException(nameof(sampleRate));
        // Keep the cutoff inside the representable band.
        cutoffHz = Math.Clamp(cutoffHz, 10.0, sampleRate * 0.495);
        double w0 = 2.0 * Math.PI * cutoffHz / sampleRate;
        double sinw = Math.Sin(w0);
        double cosw = Math.Cos(w0);
        double alpha = sinw / (2.0 * q);
        double a0 = 1.0 + alpha;
        _b0 = (1.0 + cosw) / 2.0 / a0;
        _b1 = -(1.0 + cosw) / a0;
        _b2 = (1.0 + cosw) / 2.0 / a0;
        _a1 = -2.0 * cosw / a0;
        _a2 = (1.0 - alpha) / a0;
    }

    /// <summary>Filters the buffer in place.</summary>
    public void Process(float[] samples)
    {
        for (int i = 0; i < samples.Length; i++)
        {
            double x = samples[i];
            double y = _b0 * x + _b1 * _x1 + _b2 * _x2 - _a1 * _y1 - _a2 * _y2;
            _x2 = _x1;
            _x1 = x;
            _y2 = _y1;
            _y1 = y;
            samples[i] = (float)y;
        }
    }

    public void Reset()
    {
        _x1 = _x2 = _y1 = _y2 = 0;
    }
}