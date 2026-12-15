namespace Nexora.App.Services;

/// <summary>
/// Bounded thread-safe buffer holding recent 16 kHz mono 16-bit PCM chunks for debug WAV export.
/// </summary>
internal sealed class PcmCaptureBuffer
{
    // Cap debug buffer at ~5 minutes of 16 kHz mono 16-bit PCM (~9.6 MB).
    private const int DefaultMaxBytes = 16000 * sizeof(short) * 300;

    private readonly object _syncRoot = new();
    private readonly Queue<byte[]> _chunks = new();
    private readonly int _maxBytes;
    private int _totalBytes;

    public PcmCaptureBuffer(int maxBytes = DefaultMaxBytes)
    {
        _maxBytes = maxBytes;
    }

    public bool HasAudio
    {
        get
        {
            lock (_syncRoot)
            {
                return _totalBytes > 0;
            }
        }
    }

    public void Clear()
    {
        lock (_syncRoot)
        {
            _chunks.Clear();
            _totalBytes = 0;
        }
    }

    public void Append(ReadOnlySpan<byte> pcmBytes)
    {
        if (pcmBytes.IsEmpty)
        {
            return;
        }

        byte[] copy = pcmBytes.ToArray();
        lock (_syncRoot)
        {
            _chunks.Enqueue(copy);
            _totalBytes += copy.Length;

            while (_totalBytes > _maxBytes && _chunks.Count > 0)
            {
                byte[] removed = _chunks.Dequeue();
                _totalBytes -= removed.Length;
            }
        }
    }

    public IReadOnlyList<byte[]> Snapshot()
    {
        lock (_syncRoot)
        {
            return [.. _chunks];
        }
    }
}
