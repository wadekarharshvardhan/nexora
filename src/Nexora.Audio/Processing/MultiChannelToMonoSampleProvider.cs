using NAudio.Wave;

namespace Nexora.Audio.Processing;

/// <summary>
/// Downmixes any multi-channel <see cref="ISampleProvider"/> (stereo, 5.1, 7.1, etc.) to mono by averaging channels.
/// </summary>
internal sealed class MultiChannelToMonoSampleProvider : ISampleProvider
{
    private readonly ISampleProvider _source;
    private readonly int _sourceChannels;
    private float[] _sourceBuffer = [];

    public MultiChannelToMonoSampleProvider(ISampleProvider source)
    {
        _source = source ?? throw new ArgumentNullException(nameof(source));
        _sourceChannels = source.WaveFormat.Channels;
        if (_sourceChannels < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(source), "Source must have at least one channel.");
        }

        WaveFormat = WaveFormat.CreateIeeeFloatWaveFormat(source.WaveFormat.SampleRate, 1);
    }

    public WaveFormat WaveFormat { get; }

    public int Read(Span<float> buffer)
    {
        if (_sourceChannels == 1)
        {
            return _source.Read(buffer);
        }

        int requiredSourceSamples = buffer.Length * _sourceChannels;
        if (_sourceBuffer.Length < requiredSourceSamples)
        {
            _sourceBuffer = new float[requiredSourceSamples];
        }

        int sourceSamplesRead = _source.Read(_sourceBuffer.AsSpan(0, requiredSourceSamples));
        int monoFrames = sourceSamplesRead / _sourceChannels;

        for (int frame = 0; frame < monoFrames; frame++)
        {
            float sum = 0f;
            int baseIndex = frame * _sourceChannels;
            for (int ch = 0; ch < _sourceChannels; ch++)
            {
                sum += _sourceBuffer[baseIndex + ch];
            }

            buffer[frame] = sum / _sourceChannels;
        }

        return monoFrames;
    }
}
