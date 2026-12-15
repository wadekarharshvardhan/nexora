using System.Buffers.Binary;
using Nexora.Core.Abstractions;
using Nexora.Core.Models;
using Nexora.Speech.Configuration;

namespace Nexora.Speech.Vad;

/// <summary>
/// Processes 32 ms frames (512 samples at 16 kHz) per audio source with ~400 ms pre-roll
/// and ~800 ms hangover to emit clean speech-start and speech-end events.
/// </summary>
public sealed class SileroVoiceActivityDetector : IVoiceActivityDetector
{
    public const int FrameSamples = 512;
    public const int FrameBytes = FrameSamples * sizeof(short);
    public const int FrameDurationMs = 32;
    public const int DefaultPreRollFrames = 13; // 13 * 32 ms = 416 ms (~400 ms)
    public const int DefaultHangoverFrames = 25; // 25 * 32 ms = 800 ms
    public const float DefaultSpeechThreshold = 0.5f;

    private readonly Func<ISileroVadEngine?> _engineFactory;
    private readonly float _speechThreshold;
    private readonly int _preRollFrames;
    private readonly int _hangoverFrames;
    private readonly object _syncRoot = new();
    private readonly Dictionary<AudioSourceKind, SourceVadStream> _streams = [];
    private bool _disposed;

    public SileroVoiceActivityDetector(SpeechModelOptions options)
        : this(
            () => options.IsSileroModelAvailable ? new SileroOnnxEngine(options.ResolvedSileroVadPath) : null,
            DefaultSpeechThreshold,
            DefaultPreRollFrames,
            DefaultHangoverFrames)
    {
        ArgumentNullException.ThrowIfNull(options);
    }

    internal SileroVoiceActivityDetector(
        Func<ISileroVadEngine?> engineFactory,
        float speechThreshold = DefaultSpeechThreshold,
        int preRollFrames = DefaultPreRollFrames,
        int hangoverFrames = DefaultHangoverFrames)
    {
        _engineFactory = engineFactory ?? throw new ArgumentNullException(nameof(engineFactory));
        _speechThreshold = speechThreshold;
        _preRollFrames = Math.Max(1, preRollFrames);
        _hangoverFrames = Math.Max(1, hangoverFrames);
    }

    public event EventHandler<SpeechStartedEventArgs>? SpeechStarted;
    public event EventHandler<SpeechEndedEventArgs>? SpeechEnded;

    /// <inheritdoc />
    public void ProcessAudio(AudioSourceKind source, ReadOnlySpan<byte> pcm16Bytes, DateTimeOffset timestampUtc)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (pcm16Bytes.IsEmpty)
        {
            return;
        }

        List<SpeechStartedEventArgs> startedEvents = [];
        List<SpeechEndedEventArgs> endedEvents = [];

        lock (_syncRoot)
        {
            if (!_streams.TryGetValue(source, out SourceVadStream? stream))
            {
                ISileroVadEngine? engine = _engineFactory();
                if (engine is null)
                {
                    return;
                }

                stream = new SourceVadStream(source, engine, _preRollFrames, _hangoverFrames, _speechThreshold);
                _streams[source] = stream;
            }

            stream.ProcessBytes(pcm16Bytes, timestampUtc, startedEvents, endedEvents);
        }

        foreach (SpeechStartedEventArgs started in startedEvents)
        {
            SpeechStarted?.Invoke(this, started);
        }

        foreach (SpeechEndedEventArgs ended in endedEvents)
        {
            SpeechEnded?.Invoke(this, ended);
        }
    }

    /// <inheritdoc />
    public void Flush()
    {
        List<SpeechEndedEventArgs> endedEvents = [];

        lock (_syncRoot)
        {
            foreach (SourceVadStream stream in _streams.Values)
            {
                stream.Flush(endedEvents);
            }
        }

        foreach (SpeechEndedEventArgs ended in endedEvents)
        {
            SpeechEnded?.Invoke(this, ended);
        }
    }

    /// <inheritdoc />
    public void Reset()
    {
        lock (_syncRoot)
        {
            foreach (SourceVadStream stream in _streams.Values)
            {
                stream.Reset();
            }
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        lock (_syncRoot)
        {
            foreach (SourceVadStream stream in _streams.Values)
            {
                stream.Dispose();
            }

            _streams.Clear();
            _disposed = true;
        }
    }

    private sealed class SourceVadStream : IDisposable
    {
        private readonly AudioSourceKind _source;
        private readonly ISileroVadEngine _engine;
        private readonly int _preRollFrames;
        private readonly int _hangoverFrames;
        private readonly float _threshold;

        private readonly List<byte> _pendingBytes = new(FrameBytes * 4);
        private readonly Queue<byte[]> _preRollQueue = new();
        private readonly MemoryStream _activeSegmentBytes = new();
        private readonly float[] _floatFrame = new float[FrameSamples];

        private bool _inSpeech;
        private int _silenceFramesSinceSpeech;
        private long _totalFramesProcessed;
        private Guid _activeSegmentId;
        private TimeSpan _activeStartOffset;
        private DateTimeOffset _activeStartedUtc;

        public SourceVadStream(
            AudioSourceKind source,
            ISileroVadEngine engine,
            int preRollFrames,
            int hangoverFrames,
            float threshold)
        {
            _source = source;
            _engine = engine;
            _preRollFrames = preRollFrames;
            _hangoverFrames = hangoverFrames;
            _threshold = threshold;
        }

        public void ProcessBytes(
            ReadOnlySpan<byte> pcm16Bytes,
            DateTimeOffset timestampUtc,
            List<SpeechStartedEventArgs> startedEvents,
            List<SpeechEndedEventArgs> endedEvents)
        {
            _pendingBytes.AddRange(pcm16Bytes);

            int offset = 0;
            while (_pendingBytes.Count - offset >= FrameBytes)
            {
                byte[] frameBytes = new byte[FrameBytes];
                _pendingBytes.CopyTo(offset, frameBytes, 0, FrameBytes);
                offset += FrameBytes;

                ProcessSingleFrame(frameBytes, timestampUtc, startedEvents, endedEvents);
            }

            if (offset > 0)
            {
                _pendingBytes.RemoveRange(0, offset);
            }
        }

        private void ProcessSingleFrame(
            byte[] frameBytes,
            DateTimeOffset timestampUtc,
            List<SpeechStartedEventArgs> startedEvents,
            List<SpeechEndedEventArgs> endedEvents)
        {
            for (int i = 0; i < FrameSamples; i++)
            {
                short sample = BinaryPrimitives.ReadInt16LittleEndian(frameBytes.AsSpan(i * sizeof(short), sizeof(short)));
                _floatFrame[i] = sample / 32768.0f;
            }

            float probability = _engine.PredictSpeechProbability(_floatFrame);
            bool isSpeech = probability >= _threshold;
            TimeSpan frameTimestamp = TimeSpan.FromMilliseconds(_totalFramesProcessed * FrameDurationMs);
            _totalFramesProcessed++;

            if (!_inSpeech)
            {
                if (isSpeech)
                {
                    _inSpeech = true;
                    _silenceFramesSinceSpeech = 0;
                    _activeSegmentId = Guid.NewGuid();
                    _activeStartedUtc = timestampUtc;
                    _activeSegmentBytes.SetLength(0);

                    int preRollCount = _preRollQueue.Count;
                    long preRollMs = preRollCount * FrameDurationMs;
                    _activeStartOffset = frameTimestamp > TimeSpan.FromMilliseconds(preRollMs)
                        ? frameTimestamp - TimeSpan.FromMilliseconds(preRollMs)
                        : TimeSpan.Zero;

                    // Prepend pre-roll frames so the opening phonemes/first word are preserved.
                    while (_preRollQueue.Count > 0)
                    {
                        byte[] preRollFrame = _preRollQueue.Dequeue();
                        _activeSegmentBytes.Write(preRollFrame, 0, preRollFrame.Length);
                    }

                    _activeSegmentBytes.Write(frameBytes, 0, frameBytes.Length);
                    startedEvents.Add(new SpeechStartedEventArgs(_activeSegmentId, _source, _activeStartOffset, timestampUtc));
                }
                else
                {
                    _preRollQueue.Enqueue(frameBytes);
                    while (_preRollQueue.Count > _preRollFrames)
                    {
                        _preRollQueue.Dequeue();
                    }
                }

                return;
            }

            _activeSegmentBytes.Write(frameBytes, 0, frameBytes.Length);

            if (isSpeech)
            {
                _silenceFramesSinceSpeech = 0;
            }
            else
            {
                _silenceFramesSinceSpeech++;
                if (_silenceFramesSinceSpeech >= _hangoverFrames)
                {
                    EmitActiveSegment(endedEvents);
                }
            }
        }

        public void Flush(List<SpeechEndedEventArgs> endedEvents)
        {
            if (_inSpeech && _activeSegmentBytes.Length > 0)
            {
                EmitActiveSegment(endedEvents);
            }
        }

        public void Reset()
        {
            _pendingBytes.Clear();
            _preRollQueue.Clear();
            _activeSegmentBytes.SetLength(0);
            _inSpeech = false;
            _silenceFramesSinceSpeech = 0;
            _totalFramesProcessed = 0;
            _engine.ResetState();
        }

        private void EmitActiveSegment(List<SpeechEndedEventArgs> endedEvents)
        {
            byte[] segmentBytes = _activeSegmentBytes.ToArray();
            TimeSpan endOffset = TimeSpan.FromMilliseconds(_totalFramesProcessed * FrameDurationMs);
            SpeechSegment segment = new(
                _activeSegmentId,
                _source,
                segmentBytes,
                _activeStartOffset,
                endOffset,
                _activeStartedUtc);

            endedEvents.Add(new SpeechEndedEventArgs(segment));
            _activeSegmentBytes.SetLength(0);
            _preRollQueue.Clear();
            _inSpeech = false;
            _silenceFramesSinceSpeech = 0;
        }

        public void Dispose() => _engine.Dispose();
    }
}
