using System.Buffers.Binary;
using Nexora.Core.Abstractions;
using Nexora.Core.Models;
using Nexora.Speech.Configuration;

namespace Nexora.Speech.Vad;

/// <summary>
/// Processes 32 ms frames (512 samples at 16 kHz) per audio source with ~400 ms pre-roll,
/// low-latency hangover, periodic in-speech snapshots, and max segment duration splitting.
/// </summary>
public sealed class SileroVoiceActivityDetector : IVoiceActivityDetector
{
    public const int FrameSamples = 512;
    public const int FrameBytes = FrameSamples * sizeof(short);
    public const int FrameDurationMs = 32;
    public const int DefaultPreRollFrames = 32; // 32 * 32 ms = 1024 ms (~1 s opening cushion for soft words like "what")
    public const int DefaultHangoverFrames = 24; // 24 * 32 ms = 768 ms (keeps Indian English clauses intact)
    public const int DefaultPartialIntervalFrames = 12; // 12 * 32 ms = 384 ms live partial updates
    public const int DefaultMaxSegmentFrames = 750; // 750 * 32 ms = 24.0 s continuous spoken question window
    public const float DefaultSpeechThreshold = 0.12f; // Ultra-sensitive onset for Indian English & soft accents
    private const float EnergyAssistMinRms = 0.015f;
    private const float EnergyAssistMinProbability = 0.06f;

    private readonly Func<ISileroVadEngine?> _engineFactory;
    private readonly float _speechThreshold;
    private readonly int _preRollFrames;
    private readonly int _hangoverFrames;
    private readonly int _partialIntervalFrames;
    private readonly int _maxSegmentFrames;
    private readonly object _syncRoot = new();
    private readonly Dictionary<AudioSourceKind, SourceVadStream> _streams = [];
    private bool _disposed;

    public SileroVoiceActivityDetector(SpeechModelOptions options)
        : this(
            () => options.IsSileroModelAvailable ? new SileroOnnxEngine(options.ResolvedSileroVadPath) : null,
            DefaultSpeechThreshold,
            DefaultPreRollFrames,
            DefaultHangoverFrames,
            DefaultPartialIntervalFrames,
            DefaultMaxSegmentFrames)
    {
        ArgumentNullException.ThrowIfNull(options);
    }

    internal SileroVoiceActivityDetector(
        Func<ISileroVadEngine?> engineFactory,
        float speechThreshold = DefaultSpeechThreshold,
        int preRollFrames = DefaultPreRollFrames,
        int hangoverFrames = DefaultHangoverFrames,
        int partialIntervalFrames = DefaultPartialIntervalFrames,
        int maxSegmentFrames = DefaultMaxSegmentFrames)
    {
        _engineFactory = engineFactory ?? throw new ArgumentNullException(nameof(engineFactory));
        _speechThreshold = speechThreshold;
        _preRollFrames = Math.Max(1, preRollFrames);
        _hangoverFrames = Math.Max(1, hangoverFrames);
        _partialIntervalFrames = Math.Max(0, partialIntervalFrames);
        _maxSegmentFrames = Math.Max(0, maxSegmentFrames);
    }

    public event EventHandler<SpeechStartedEventArgs>? SpeechStarted;
    public event EventHandler<SpeechEndedEventArgs>? SpeechEnded;
    public event EventHandler<SpeechEndedEventArgs>? SpeechSnapshotReady;

    /// <inheritdoc />
    public void ProcessAudio(AudioSourceKind source, ReadOnlySpan<byte> pcm16Bytes, DateTimeOffset timestampUtc)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (pcm16Bytes.IsEmpty)
        {
            return;
        }

        List<SpeechStartedEventArgs> startedEvents = [];
        List<SpeechEndedEventArgs> snapshotEvents = [];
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

                stream = new SourceVadStream(
                    source,
                    engine,
                    _preRollFrames,
                    _hangoverFrames,
                    _partialIntervalFrames,
                    _maxSegmentFrames,
                    _speechThreshold);
                _streams[source] = stream;
            }

            stream.ProcessBytes(pcm16Bytes, timestampUtc, startedEvents, snapshotEvents, endedEvents);
        }

        foreach (SpeechStartedEventArgs started in startedEvents)
        {
            SpeechStarted?.Invoke(this, started);
        }

        foreach (SpeechEndedEventArgs snapshot in snapshotEvents)
        {
            SpeechSnapshotReady?.Invoke(this, snapshot);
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
        private readonly int _partialIntervalFrames;
        private readonly int _maxSegmentFrames;
        private readonly float _threshold;
        private readonly float _exitThreshold;

        private readonly List<byte> _pendingBytes = new(FrameBytes * 4);
        private readonly Queue<byte[]> _preRollQueue = new();
        private readonly MemoryStream _activeSegmentBytes = new();
        private readonly float[] _floatFrame = new float[FrameSamples];

        private bool _inSpeech;
        private int _silenceFramesSinceSpeech;
        private int _speechFramesInSegment;
        private int _totalFramesInSegment;
        private int _framesSinceLastSnapshot;
        private int _speechFramesSinceLastSnapshot;
        private long _totalFramesProcessed;
        private Guid _activeSegmentId;
        private TimeSpan _activeStartOffset;
        private DateTimeOffset _activeStartedUtc;

        public SourceVadStream(
            AudioSourceKind source,
            ISileroVadEngine engine,
            int preRollFrames,
            int hangoverFrames,
            int partialIntervalFrames,
            int maxSegmentFrames,
            float threshold)
        {
            _source = source;
            _engine = engine;
            _preRollFrames = preRollFrames;
            _hangoverFrames = hangoverFrames;
            _partialIntervalFrames = partialIntervalFrames;
            _maxSegmentFrames = maxSegmentFrames;
            _threshold = threshold;
            // Schmitt-trigger exit threshold prevents softly spoken middle/trailing syllables from dropping out.
            _exitThreshold = Math.Max(0.08f, threshold * 0.5f);
        }

        public void ProcessBytes(
            ReadOnlySpan<byte> pcm16Bytes,
            DateTimeOffset timestampUtc,
            List<SpeechStartedEventArgs> startedEvents,
            List<SpeechEndedEventArgs> snapshotEvents,
            List<SpeechEndedEventArgs> endedEvents)
        {
            _pendingBytes.AddRange(pcm16Bytes);

            int offset = 0;
            while (_pendingBytes.Count - offset >= FrameBytes)
            {
                byte[] frameBytes = new byte[FrameBytes];
                _pendingBytes.CopyTo(offset, frameBytes, 0, FrameBytes);
                offset += FrameBytes;

                ProcessSingleFrame(frameBytes, timestampUtc, startedEvents, snapshotEvents, endedEvents);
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
            List<SpeechEndedEventArgs> snapshotEvents,
            List<SpeechEndedEventArgs> endedEvents)
        {
            float peak = 0f;
            double sumSquares = 0d;
            for (int i = 0; i < FrameSamples; i++)
            {
                short sample = BinaryPrimitives.ReadInt16LittleEndian(frameBytes.AsSpan(i * sizeof(short), sizeof(short)));
                float normalized = sample / 32768.0f;
                _floatFrame[i] = normalized;
                sumSquares += normalized * normalized;
                float abs = MathF.Abs(normalized);
                if (abs > peak)
                {
                    peak = abs;
                }
            }

            float rawRms = MathF.Sqrt((float)(sumSquares / FrameSamples));

            // Gently normalize soft voices before VAD inference without amplifying low-level silence hum.
            if (peak >= 0.006f && peak < 0.35f)
            {
                float gain = MathF.Min(8.0f, 0.50f / peak);
                for (int i = 0; i < FrameSamples; i++)
                {
                    _floatFrame[i] = Math.Clamp(_floatFrame[i] * gain, -1.0f, 1.0f);
                }
            }

            float probability = _engine.PredictSpeechProbability(_floatFrame);
            bool energyAssistedSpeech = rawRms >= EnergyAssistMinRms && probability >= EnergyAssistMinProbability;
            bool isSpeech = (_inSpeech ? probability >= _exitThreshold : probability >= _threshold) || energyAssistedSpeech;
            TimeSpan frameTimestamp = TimeSpan.FromMilliseconds(_totalFramesProcessed * FrameDurationMs);
            _totalFramesProcessed++;

            if (!_inSpeech)
            {
                if (isSpeech)
                {
                    _inSpeech = true;
                    _silenceFramesSinceSpeech = 0;
                    _speechFramesInSegment = 1;
                    _totalFramesInSegment = 1;
                    _framesSinceLastSnapshot = 1;
                    _speechFramesSinceLastSnapshot = 1;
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
                    EnqueuePreRoll(frameBytes);
                }

                return;
            }

            _activeSegmentBytes.Write(frameBytes, 0, frameBytes.Length);
            _totalFramesInSegment++;
            _framesSinceLastSnapshot++;

            if (isSpeech)
            {
                _silenceFramesSinceSpeech = 0;
                _speechFramesInSegment++;
                _speechFramesSinceLastSnapshot++;
            }
            else
            {
                _silenceFramesSinceSpeech++;
                if (_silenceFramesSinceSpeech >= _hangoverFrames)
                {
                    EmitActiveSegment(endedEvents, seedOverlapPreRoll: false);
                    return;
                }
            }

            if (_maxSegmentFrames > 0 && _totalFramesInSegment >= _maxSegmentFrames)
            {
                // Split continuous unpaused speech with a short pre-roll overlap so live speech keeps streaming cleanly.
                EmitActiveSegment(endedEvents, seedOverlapPreRoll: true);
                return;
            }

            if (_partialIntervalFrames > 0
                && _speechFramesInSegment >= Math.Min(8, _partialIntervalFrames)
                && _framesSinceLastSnapshot >= _partialIntervalFrames
                && _speechFramesSinceLastSnapshot > 0)
            {
                snapshotEvents.Add(new SpeechEndedEventArgs(BuildActiveSegmentSnapshot()));
                _framesSinceLastSnapshot = 0;
                _speechFramesSinceLastSnapshot = 0;
            }
        }

        public void Flush(List<SpeechEndedEventArgs> endedEvents)
        {
            if (_inSpeech && _activeSegmentBytes.Length > 0)
            {
                EmitActiveSegment(endedEvents, seedOverlapPreRoll: false);
            }
        }

        public void Reset()
        {
            _pendingBytes.Clear();
            _preRollQueue.Clear();
            _activeSegmentBytes.SetLength(0);
            _inSpeech = false;
            _silenceFramesSinceSpeech = 0;
            _speechFramesInSegment = 0;
            _totalFramesInSegment = 0;
            _framesSinceLastSnapshot = 0;
            _speechFramesSinceLastSnapshot = 0;
            _totalFramesProcessed = 0;
            _engine.ResetState();
        }

        private SpeechSegment BuildActiveSegmentSnapshot()
        {
            byte[] segmentBytes = _activeSegmentBytes.ToArray();
            TimeSpan endOffset = TimeSpan.FromMilliseconds(_totalFramesProcessed * FrameDurationMs);
            return new SpeechSegment(
                _activeSegmentId,
                _source,
                segmentBytes,
                _activeStartOffset,
                endOffset,
                _activeStartedUtc);
        }

        private void EmitActiveSegment(List<SpeechEndedEventArgs> endedEvents, bool seedOverlapPreRoll)
        {
            SpeechSegment segment = BuildActiveSegmentSnapshot();
            endedEvents.Add(new SpeechEndedEventArgs(segment));

            _preRollQueue.Clear();
            if (seedOverlapPreRoll && segment.Pcm16Bytes.Length >= FrameBytes)
            {
                ReadOnlySpan<byte> tailSpan = segment.Pcm16Bytes.Span;
                int overlapFrames = Math.Min(_preRollFrames / 2, tailSpan.Length / FrameBytes);
                int startOffset = tailSpan.Length - (overlapFrames * FrameBytes);
                for (int i = 0; i < overlapFrames; i++)
                {
                    EnqueuePreRoll(tailSpan.Slice(startOffset + (i * FrameBytes), FrameBytes).ToArray());
                }
            }

            _activeSegmentBytes.SetLength(0);
            _inSpeech = false;
            _silenceFramesSinceSpeech = 0;
            _speechFramesInSegment = 0;
            _totalFramesInSegment = 0;
            _framesSinceLastSnapshot = 0;
            _speechFramesSinceLastSnapshot = 0;
        }

        private void EnqueuePreRoll(byte[] frameBytes)
        {
            _preRollQueue.Enqueue(frameBytes);
            while (_preRollQueue.Count > _preRollFrames)
            {
                _preRollQueue.Dequeue();
            }
        }

        public void Dispose() => _engine.Dispose();
    }
}
