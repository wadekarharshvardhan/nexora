using NAudio.Wave;
using Nexora.Audio.Processing;

namespace Nexora.Audio.Recording;

/// <summary>
/// Writes normalized 16 kHz mono 16-bit PCM frames into a playable WAV file for debugging.
/// </summary>
public static class AudioWavWriter
{
    public static void WritePcm16MonoWav(string filePath, IReadOnlyList<byte[]> chunks)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        ArgumentNullException.ThrowIfNull(chunks);

        string? directory = Path.GetDirectoryName(filePath);
        if (!string.IsNullOrWhiteSpace(directory))
        {
            Directory.CreateDirectory(directory);
        }

        using WaveFileWriter writer = new(filePath, Pcm16MonoConverter.OutputFormat);
        foreach (byte[] chunk in chunks)
        {
            if (chunk.Length > 0)
            {
                writer.Write(chunk, 0, chunk.Length);
            }
        }
    }
}
