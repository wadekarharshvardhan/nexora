using System.Buffers.Binary;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;

namespace Nexora.Audio.Processing;

/// <summary>
/// Converts arbitrary PCM or IEEE float audio buffers into 16 kHz, mono, 16-bit signed PCM.
/// Keeps resampling state across consecutive packets until the source <see cref="WaveFormat"/> changes.
/// </summary>
public sealed class Pcm16MonoConverter
{
    public const int TargetSampleRate = 16000;
    public const int TargetBitsPerSample = 16;
    public const int TargetChannels = 1;

    private static readonly WaveFormat TargetFormat = new(TargetSampleRate, TargetBitsPerSample, TargetChannels);

    private WaveFormat? _currentSourceFormat;
    private BufferedWaveProvider? _bufferedInput;
    private ISampleProvider? _pipeline;
    private float[] _floatScratch = new float[4096];

    /// <summary>
    /// Gets the standardized output format (16 kHz, 16-bit, mono PCM).
    /// </summary>
    public static WaveFormat OutputFormat => TargetFormat;

    /// <summary>
    /// Converts a buffer in <paramref name="sourceFormat"/> into 16 kHz mono 16-bit PCM bytes.
    /// </summary>
    public byte[] Convert(byte[] sourceBytes, int bytesRecorded, WaveFormat sourceFormat)
    {
        ArgumentNullException.ThrowIfNull(sourceBytes);
        ArgumentNullException.ThrowIfNull(sourceFormat);

        if (bytesRecorded <= 0)
        {
            return [];
        }

        return Convert(sourceBytes.AsSpan(0, bytesRecorded), sourceFormat);
    }

    /// <summary>
    /// Converts a span in <paramref name="sourceFormat"/> into 16 kHz mono 16-bit PCM bytes.
    /// </summary>
    public byte[] Convert(ReadOnlySpan<byte> sourceBytes, WaveFormat sourceFormat)
    {
        ArgumentNullException.ThrowIfNull(sourceFormat);

        if (sourceBytes.IsEmpty)
        {
            return [];
        }

        EnsurePipeline(sourceFormat);

        _bufferedInput!.AddSamples(sourceBytes);

        int inputFrames = sourceBytes.Length / Math.Max(1, sourceFormat.BlockAlign);
        int estimatedOutputSamples = (int)Math.Ceiling(inputFrames * ((double)TargetSampleRate / sourceFormat.SampleRate)) + 64;
        if (_floatScratch.Length < estimatedOutputSamples)
        {
            _floatScratch = new float[estimatedOutputSamples];
        }

        using MemoryStream outputStream = new(estimatedOutputSamples * sizeof(short));
        Span<byte> sampleBytes = stackalloc byte[sizeof(short)];

        while (true)
        {
            int samplesRead = _pipeline!.Read(_floatScratch.AsSpan());
            if (samplesRead <= 0)
            {
                break;
            }

            for (int i = 0; i < samplesRead; i++)
            {
                float clamped = Math.Clamp(_floatScratch[i], -1.0f, 1.0f);
                short pcm16 = (short)MathF.Round(clamped * short.MaxValue);
                BinaryPrimitives.WriteInt16LittleEndian(sampleBytes, pcm16);
                outputStream.Write(sampleBytes);
            }
        }

        return outputStream.ToArray();
    }

    private void EnsurePipeline(WaveFormat sourceFormat)
    {
        if (_pipeline is not null && FormatsMatch(_currentSourceFormat, sourceFormat))
        {
            return;
        }

        _currentSourceFormat = sourceFormat;
        _bufferedInput = new BufferedWaveProvider(sourceFormat, TimeSpan.FromSeconds(5))
        {
            // Return only buffered audio rather than zero-padding between real-time callbacks.
            ReadFully = false,
            DiscardOnBufferOverflow = true
        };

        ISampleProvider provider = _bufferedInput.ToSampleProvider();
        if (provider.WaveFormat.Channels > 1)
        {
            provider = new MultiChannelToMonoSampleProvider(provider);
        }

        if (provider.WaveFormat.SampleRate != TargetSampleRate)
        {
            provider = new WdlResamplingSampleProvider(provider, TargetSampleRate);
        }

        _pipeline = provider;
    }

    private static bool FormatsMatch(WaveFormat? left, WaveFormat right)
    {
        if (left is null)
        {
            return false;
        }

        return left.Encoding == right.Encoding
            && left.SampleRate == right.SampleRate
            && left.Channels == right.Channels
            && left.BitsPerSample == right.BitsPerSample;
    }
}
