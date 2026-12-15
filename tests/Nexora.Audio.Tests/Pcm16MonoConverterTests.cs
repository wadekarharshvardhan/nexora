using System.Buffers.Binary;
using FluentAssertions;
using NAudio.Wave;
using Nexora.Audio.Processing;
using Nexora.Audio.Recording;

namespace Nexora.Audio.Tests;

public sealed class Pcm16MonoConverterTests
{
    [Fact]
    public void Convert_48kHzStereoFloatSineWave_ShouldProduce16kHzMonoPcmPreserving440Hz()
    {
        Pcm16MonoConverter converter = new();
        WaveFormat sourceFormat = WaveFormat.CreateIeeeFloatWaveFormat(48000, 2);
        byte[] sourceBytes = GenerateIeeeFloatSine(sampleRate: 48000, channels: 2, frequencyHz: 440.0, durationSeconds: 1.0, amplitude: 0.5f);

        // Feed in 20 ms chunks (960 frames * 8 bytes = 7680 bytes) like real WASAPI callbacks.
        int chunkBytes = 960 * sourceFormat.BlockAlign;
        byte[] converted = ConvertInChunks(converter, sourceBytes, chunkBytes, sourceFormat);

        int outputSamples = converted.Length / sizeof(short);
        outputSamples.Should().BeInRange(15750, 16050);

        double energyAt440 = ComputeGoertzelMagnitude(converted, 16000, 440.0);
        double energyAt220 = ComputeGoertzelMagnitude(converted, 16000, 220.0);
        double energyAt880 = ComputeGoertzelMagnitude(converted, 16000, 880.0);

        energyAt440.Should().BeGreaterThan(energyAt220 * 20);
        energyAt440.Should().BeGreaterThan(energyAt880 * 20);

        double rms = AudioLevelCalculator.CalculateNormalizedRms(converted);
        rms.Should().BeApproximately(0.5 / Math.Sqrt(2.0), 0.03);
    }

    [Fact]
    public void Convert_44100HzMonoPcm16SineWave_ShouldResampleTo16kHzPreserving1000Hz()
    {
        Pcm16MonoConverter converter = new();
        WaveFormat sourceFormat = new(44100, 16, 1);
        byte[] sourceBytes = GeneratePcm16MonoSine(sampleRate: 44100, frequencyHz: 1000.0, durationSeconds: 1.0, amplitude: 0.6);

        byte[] converted = ConvertInChunks(converter, sourceBytes, 441 * sourceFormat.BlockAlign, sourceFormat);

        int outputSamples = converted.Length / sizeof(short);
        outputSamples.Should().BeInRange(15750, 16050);

        double energyAt1000 = ComputeGoertzelMagnitude(converted, 16000, 1000.0);
        double energyAt500 = ComputeGoertzelMagnitude(converted, 16000, 500.0);
        energyAt1000.Should().BeGreaterThan(energyAt500 * 20);
    }

    [Fact]
    public void Convert_96kHzSixChannelFloatAndSampleRateSwitch_ShouldConvertWithoutError()
    {
        Pcm16MonoConverter converter = new();
        WaveFormat surroundFormat = WaveFormat.CreateIeeeFloatWaveFormat(96000, 6);
        byte[] surroundBytes = GenerateIeeeFloatSine(sampleRate: 96000, channels: 6, frequencyHz: 440.0, durationSeconds: 0.25, amplitude: 0.4f);

        byte[] firstOutput = converter.Convert(surroundBytes, surroundBytes.Length, surroundFormat);
        firstOutput.Length.Should().BeGreaterThan(7000);

        // Switch format mid-stream (simulating Windows sample rate change).
        WaveFormat newFormat = WaveFormat.CreateIeeeFloatWaveFormat(44100, 2);
        byte[] secondBytes = GenerateIeeeFloatSine(sampleRate: 44100, channels: 2, frequencyHz: 440.0, durationSeconds: 0.25, amplitude: 0.4f);
        byte[] secondOutput = converter.Convert(secondBytes, secondBytes.Length, newFormat);

        secondOutput.Length.Should().BeGreaterThan(7000);
        ComputeGoertzelMagnitude(secondOutput, 16000, 440.0)
            .Should().BeGreaterThan(ComputeGoertzelMagnitude(secondOutput, 16000, 900.0) * 10);
    }

    [Fact]
    public void CalculateNormalizedRms_SilenceAndEmpty_ShouldReturnZero()
    {
        AudioLevelCalculator.CalculateNormalizedRms(ReadOnlySpan<byte>.Empty).Should().Be(0.0);
        AudioLevelCalculator.CalculateNormalizedRms(new byte[320]).Should().Be(0.0);
    }

    [Fact]
    public void AudioWavWriter_ShouldCreatePlayable16kHzMono16BitWavFile()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "NexoraAudioTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        string wavPath = Path.Combine(tempDir, "test-tone.wav");

        try
        {
            byte[] pcm16 = GeneratePcm16MonoSine(sampleRate: 16000, frequencyHz: 440.0, durationSeconds: 0.2, amplitude: 0.5);
            AudioWavWriter.WritePcm16MonoWav(wavPath, [pcm16]);

            using WaveFileReader reader = new(wavPath);
            reader.WaveFormat.SampleRate.Should().Be(16000);
            reader.WaveFormat.BitsPerSample.Should().Be(16);
            reader.WaveFormat.Channels.Should().Be(1);
            reader.Length.Should().Be(pcm16.Length);
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    private static byte[] ConvertInChunks(Pcm16MonoConverter converter, byte[] source, int chunkBytes, WaveFormat format)
    {
        using MemoryStream result = new();
        for (int offset = 0; offset < source.Length; offset += chunkBytes)
        {
            int count = Math.Min(chunkBytes, source.Length - offset);
            byte[] slice = new byte[count];
            Buffer.BlockCopy(source, offset, slice, 0, count);

            byte[] converted = converter.Convert(slice, count, format);
            result.Write(converted);
        }

        return result.ToArray();
    }

    private static byte[] GenerateIeeeFloatSine(int sampleRate, int channels, double frequencyHz, double durationSeconds, float amplitude)
    {
        int totalFrames = (int)(sampleRate * durationSeconds);
        byte[] bytes = new byte[totalFrames * channels * sizeof(float)];
        Span<byte> span = bytes;

        for (int frame = 0; frame < totalFrames; frame++)
        {
            float sample = amplitude * MathF.Sin((float)(2.0 * Math.PI * frequencyHz * frame / sampleRate));
            for (int ch = 0; ch < channels; ch++)
            {
                int offset = ((frame * channels) + ch) * sizeof(float);
                BinaryPrimitives.WriteSingleLittleEndian(span.Slice(offset, sizeof(float)), sample);
            }
        }

        return bytes;
    }

    private static byte[] GeneratePcm16MonoSine(int sampleRate, double frequencyHz, double durationSeconds, double amplitude)
    {
        int totalSamples = (int)(sampleRate * durationSeconds);
        byte[] bytes = new byte[totalSamples * sizeof(short)];
        Span<byte> span = bytes;

        for (int i = 0; i < totalSamples; i++)
        {
            short sample = (short)Math.Round(amplitude * short.MaxValue * Math.Sin(2.0 * Math.PI * frequencyHz * i / sampleRate));
            BinaryPrimitives.WriteInt16LittleEndian(span.Slice(i * sizeof(short), sizeof(short)), sample);
        }

        return bytes;
    }

    private static double ComputeGoertzelMagnitude(byte[] pcm16Bytes, int sampleRate, double targetFrequencyHz)
    {
        int sampleCount = pcm16Bytes.Length / sizeof(short);
        double omega = 2.0 * Math.PI * targetFrequencyHz / sampleRate;
        double coeff = 2.0 * Math.Cos(omega);
        double q0 = 0.0;
        double q1 = 0.0;
        double q2 = 0.0;

        for (int i = 0; i < sampleCount; i++)
        {
            short sample = BinaryPrimitives.ReadInt16LittleEndian(pcm16Bytes.AsSpan(i * sizeof(short), sizeof(short)));
            q0 = (coeff * q1) - q2 + (sample / 32768.0);
            q2 = q1;
            q1 = q0;
        }

        return (q1 * q1) + (q2 * q2) - (q1 * q2 * coeff);
    }
}
