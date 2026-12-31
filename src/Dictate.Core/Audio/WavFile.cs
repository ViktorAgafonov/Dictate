using NAudio.Wave;

namespace Dictate.Audio;

/// <summary>Loads WAV files into mono float32 at 16 kHz (linear resampling when the rate differs).</summary>
public static class WavFile
{
    public static float[] Load16kMono(string path)
    {
        using var reader = new WaveFileReader(path);
        var fmt = reader.WaveFormat;
        if (fmt.Channels < 1 || fmt.Channels > 2)
            throw new InvalidOperationException($"Unsupported channel count: {fmt.Channels}");

        var data = new List<float>(fmt.SampleRate * 30);
        var buf = new byte[Math.Max(4096, fmt.AverageBytesPerSecond / 10)];
        var fbuf = new float[fmt.Channels * 16384];
        int n;
        while ((n = reader.Read(buf, 0, buf.Length)) > 0)
        {
            int frames = ConvertToFloat(buf, n, fmt, fbuf);
            for (int i = 0; i < frames; i++)
            {
                float sum = 0f;
                for (int c = 0; c < fmt.Channels; c++)
                    sum += fbuf[i * fmt.Channels + c];
                data.Add(sum / fmt.Channels);
            }
        }

        var samples = data.ToArray();
        if (fmt.SampleRate != AudioFormat.SampleRate)
            samples = ResampleSinc(samples, fmt.SampleRate, AudioFormat.SampleRate);
        return samples;
    }

    /// <summary>
    /// Zero-phase windowed-sinc resampler for file loading (matches the quality of
    /// torchaudio.transforms.Resample used by the AMD demo; a plain linear
    /// resampler droops ~12 dB at the top of the 16 kHz band when downsampled by 3).
    /// 16 sinc lobes under a Hann window, gain-normalized per fractional tap grid.
    /// </summary>
    public static float[] ResampleSinc(float[] src, int srcRate, int dstRate)
    {
        if (srcRate == dstRate)
            return src;
        if (src.Length == 0)
            return Array.Empty<float>();

        double ratio = (double)srcRate / dstRate;
        int dstLen = (int)Math.Round(src.Length * (double)dstRate / srcRate);
        const int lobes = 16;
        int half = (int)Math.Max(1, Math.Ceiling(lobes * Math.Max(ratio, 1.0 / ratio)));
        int L = 2 * half + 1;

        const int FracSteps = 256;
        var kernel = new double[FracSteps, L];
        for (int fs = 0; fs < FracSteps; fs++)
        {
            double frac = (double)fs / FracSteps;
            double norm = 0.0;
            for (int j = -half; j <= half; j++)
            {
                double x = frac - j;
                double s = Math.Abs(x) < 1e-9 ? 1.0 : Math.Sin(Math.PI * x) / (Math.PI * x);
                double t = (j + 0.5) / L;
                double w = 0.5 - 0.5 * Math.Cos(2.0 * Math.PI * t);
                kernel[fs, j + half] = s * w;
                norm += s * w;
            }
            for (int j = -half; j <= half; j++)
                kernel[fs, j + half] /= norm;
        }

        var dst = new float[dstLen];
        for (int i = 0; i < dstLen; i++)
        {
            double pos = i * ratio;
            int i0 = (int)pos;
            int fs = (int)((pos - i0) * FracSteps) % FracSteps;
            double sum = 0.0;
            for (int j = -half; j <= half; j++)
            {
                int idx = i0 + j;
                if (idx < 0 || idx >= src.Length)
                    continue;
                sum += src[idx] * kernel[fs, j + half];
            }
            dst[i] = (float)sum;
        }
        return dst;
    }

    /// <summary>
    /// Converts a PCM/float buffer into channel-interleaved mono-ready frames:
    /// dst[i * channels + c] = sample of channel c in frame i. Returns the frame count
    /// (for stereo the input holds two samples per frame; counting raw samples here
    /// would double the apparent duration after downmix).
    /// </summary>
    private static int ConvertToFloat(byte[] buf, int count, WaveFormat fmt, float[] dst)
    {
        int stride = fmt.BitsPerSample / 8;
        int channels = fmt.Channels;
        int frames = count / (stride * channels);

        for (int i = 0; i < frames; i++)
        {
            int off = i * channels * stride;
            for (int c = 0; c < channels; c++)
            {
                switch (fmt.Encoding)
                {
                    case WaveFormatEncoding.IeeeFloat:
                        if (stride != 4)
                            throw new NotSupportedException($"Unsupported float width: {fmt.BitsPerSample}");
                        dst[i * channels + c] = BitConverter.ToSingle(buf, off + c * stride);
                        break;
                    case WaveFormatEncoding.Pcm:
                        switch (fmt.BitsPerSample)
                        {
                            case 16:
                                dst[i * channels + c] = BitConverter.ToInt16(buf, off + c * 2) / 32768f;
                                break;
                            case 8:
                                dst[i * channels + c] = (buf[off + c] - 128) / 128f;
                                break;
                            case 32:
                                dst[i * channels + c] = BitConverter.ToInt32(buf, off + c * 4) / 2147483648f;
                                break;
                            default:
                                throw new NotSupportedException($"Unsupported WAV format: {fmt.Encoding} {fmt.BitsPerSample}-bit");
                        }
                        break;
                    default:
                        throw new NotSupportedException($"Unsupported WAV format: {fmt.Encoding} {fmt.BitsPerSample}-bit");
                }
            }
        }
        return frames;
    }

    public static float[] ResampleLinear(float[] src, float srcRate, float dstRate)
    {
        if (srcRate == dstRate)
            return src;

        int dstLen = (int)(src.Length * dstRate / srcRate);
        if (dstLen <= 0)
            return Array.Empty<float>();

        var dst = new float[dstLen];
        double ratio = srcRate / dstRate;
        for (int i = 0; i < dstLen; i++)
        {
            double pos = i * ratio;
            int i0 = (int)pos;
            int i1 = Math.Min(i0 + 1, src.Length - 1);
            double frac = pos - i0;
            dst[i] = (float)(src[i0] * (1.0 - frac) + src[i1] * frac);
        }
        return dst;
    }
}
