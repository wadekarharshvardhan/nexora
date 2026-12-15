using System.Buffers.Binary;

namespace Nexora.Audio.Processing;

/// <summary>
/// Computes normalized root-mean-square (RMS) audio levels from 16-bit signed PCM frames.
/// </summary>
public static class AudioLevelCalculator
{
    private const double MaxInt16Magnitude = 32768.0;

    /// <summary>
    /// Returns a normalized RMS level in the range [0.0, 1.0].
    /// </summary>
    public static double CalculateNormalizedRms(ReadOnlySpan<byte> pcm16Bytes)
    {
        int sampleCount = pcm16Bytes.Length / sizeof(short);
        if (sampleCount <= 0)
        {
            return 0.0;
        }

        double sumOfSquares = 0.0;
        for (int i = 0; i < sampleCount * sizeof(short); i += sizeof(short))
        {
            short sample = BinaryPrimitives.ReadInt16LittleEndian(pcm16Bytes.Slice(i, sizeof(short)));
            double normalized = sample / MaxInt16Magnitude;
            sumOfSquares += normalized * normalized;
        }

        double rms = Math.Sqrt(sumOfSquares / sampleCount);
        return Math.Clamp(rms, 0.0, 1.0);
    }
}
