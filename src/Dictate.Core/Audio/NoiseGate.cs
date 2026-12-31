namespace Dictate.Audio;

/// <summary>
/// Downward noise gate: an envelope follower with smoothed gain attenuates
/// samples whose level stays below the threshold (background hiss/noise) while
/// passing speech. Stateful: one instance per capture session.
/// </summary>
public sealed class NoiseGate
{
    private readonly float _threshold;
    private readonly float _closedGain;
    private readonly double _attackCoeff, _releaseCoeff;
    private double _envelope;
    private double _gain = 1.0;

    public NoiseGate(int sampleRate, float threshold, float closedGain = 0f,
                     double attackMs = 1.0, double releaseMs = 40.0)
    {
        if (sampleRate <= 0)
            throw new ArgumentOutOfRangeException(nameof(sampleRate));
        _threshold = Math.Max(0f, threshold);
        _closedGain = Math.Clamp(closedGain, 0f, 1f);
        _attackCoeff = Math.Exp(-1.0 / Math.Max(1.0, attackMs * 0.001 * sampleRate));
        _releaseCoeff = Math.Exp(-1.0 / Math.Max(1.0, releaseMs * 0.001 * sampleRate));
    }

    /// <summary>Gates the buffer in place.</summary>
    public void Process(float[] samples)
    {
        for (int i = 0; i < samples.Length; i++)
        {
            double x = samples[i];
            double absx = Math.Abs(x);
            double envCoeff = absx > _envelope ? _attackCoeff : _releaseCoeff;
            _envelope = envCoeff * _envelope + (1.0 - envCoeff) * absx;

            double target = _envelope >= _threshold ? 1.0 : _closedGain;
            double gainCoeff = target > _gain ? _attackCoeff : _releaseCoeff;
            _gain = gainCoeff * _gain + (1.0 - gainCoeff) * target;
            samples[i] = (float)(x * _gain);
        }
    }

    public void Reset()
    {
        _envelope = 0;
        _gain = 1.0;
    }
}