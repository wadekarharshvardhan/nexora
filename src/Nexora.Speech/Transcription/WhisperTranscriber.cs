using System.Buffers.Binary;
using System.Runtime.CompilerServices;
using System.Text;
using Microsoft.Extensions.Logging;
using Nexora.Core.Abstractions;
using Nexora.Core.Models;
using Nexora.Speech.Configuration;
using Whisper.net;

namespace Nexora.Speech.Transcription;

/// <summary>
/// Local speech-to-text transcriber powered by whisper.cpp via Whisper.net.
/// Emits incremental partial updates followed by the finalized transcript segment.
/// </summary>
public sealed partial class WhisperTranscriber : ITranscriber
{
    private readonly SpeechModelOptions _options;
    private readonly ILogger<WhisperTranscriber> _logger;
    private readonly SemaphoreSlim _factoryLock = new(1, 1);

    private WhisperFactory? _factory;
    private string? _loadedModelPath;
    private bool _disposed;

    public WhisperTranscriber(
        SpeechModelOptions options,
        ILogger<WhisperTranscriber> logger)
    {
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    public bool IsModelConfigured => _options.IsWhisperModelAvailable;

    /// <inheritdoc />
    public async IAsyncEnumerable<TranscriptUpdate> TranscribeSegmentAsync(
        SpeechSegment segment,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(segment);

        if (segment.Pcm16Bytes.IsEmpty || !IsModelConfigured)
        {
            yield break;
        }

        WhisperFactory factory = await GetOrLoadFactoryAsync(cancellationToken).ConfigureAwait(false);
        float[] samples = ConvertPcm16ToFloat(segment.Pcm16Bytes.Span);
        if (samples.Length == 0)
        {
            yield break;
        }

        await using WhisperProcessor processor = factory
            .CreateBuilder()
            .WithLanguage("en")
            .Build();

        StringBuilder accumulated = new();

        await foreach (SegmentData piece in processor.ProcessAsync(samples, cancellationToken).ConfigureAwait(false))
        {
            string cleaned = piece.Text.Trim();
            if (cleaned.Length == 0)
            {
                continue;
            }

            if (accumulated.Length > 0)
            {
                accumulated.Append(' ');
            }

            accumulated.Append(cleaned);

            // Emit partial text immediately so the Transcript panel updates incrementally.
            yield return new TranscriptUpdate(
                segment.SegmentId,
                segment.Source,
                accumulated.ToString(),
                IsFinal: false,
                segment.StartOffset,
                segment.EndOffset,
                segment.StartedAtUtc,
                new SpeakerDiarizationHint(null, null));
        }

        string finalText = accumulated.ToString().Trim();
        if (finalText.Length > 0)
        {
            yield return new TranscriptUpdate(
                segment.SegmentId,
                segment.Source,
                finalText,
                IsFinal: true,
                segment.StartOffset,
                segment.EndOffset,
                segment.StartedAtUtc,
                new SpeakerDiarizationHint(null, null));
        }
    }

    private async Task<WhisperFactory> GetOrLoadFactoryAsync(CancellationToken cancellationToken)
    {
        string targetPath = _options.ResolvedWhisperPath;

        await _factoryLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_factory is not null && string.Equals(_loadedModelPath, targetPath, StringComparison.OrdinalIgnoreCase))
            {
                return _factory;
            }

            _factory?.Dispose();
            _factory = WhisperFactory.FromPath(targetPath);
            _loadedModelPath = targetPath;
            string modelFileName = Path.GetFileName(targetPath);
            if (_logger.IsEnabled(LogLevel.Information))
            {
                LogWhisperModelLoaded(_logger, modelFileName);
            }
            return _factory;
        }
        finally
        {
            _factoryLock.Release();
        }
    }

    internal static float[] ConvertPcm16ToFloat(ReadOnlySpan<byte> pcm16Bytes)
    {
        int sampleCount = pcm16Bytes.Length / sizeof(short);
        if (sampleCount == 0)
        {
            return [];
        }

        float[] samples = new float[sampleCount];
        for (int i = 0; i < sampleCount; i++)
        {
            short pcm = BinaryPrimitives.ReadInt16LittleEndian(pcm16Bytes.Slice(i * sizeof(short), sizeof(short)));
            samples[i] = pcm / 32768.0f;
        }

        return samples;
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Loaded local Whisper model '{ModelFileName}'.")]
    private static partial void LogWhisperModelLoaded(ILogger logger, string modelFileName);

    public async ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return;
        }

        await _factoryLock.WaitAsync().ConfigureAwait(false);
        try
        {
            _factory?.Dispose();
            _factory = null;
            _disposed = true;
        }
        finally
        {
            _factoryLock.Release();
            _factoryLock.Dispose();
        }
    }
}
