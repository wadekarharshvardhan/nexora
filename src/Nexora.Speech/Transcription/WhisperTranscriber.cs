using System.Buffers.Binary;
using System.Runtime.CompilerServices;
using System.Text;
using Microsoft.Extensions.Logging;
using Nexora.Core.Abstractions;
using Nexora.Core.Models;
using Nexora.Speech.Configuration;
using Whisper.net;
using Whisper.net.LibraryLoader;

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
    public async Task WarmUpAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (!IsModelConfigured)
        {
            return;
        }

        _ = await GetOrLoadFactoryAsync(cancellationToken).ConfigureAwait(false);
    }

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

        int workerThreads = Math.Clamp(Environment.ProcessorCount / 2, 2, 6);
        WhisperProcessorBuilder builder = factory
            .CreateBuilder()
            .WithThreads(workerThreads)
            .WithTemperature(0.0f);

        bool isEnglishOnlyModel = (_loadedModelPath ?? string.Empty).EndsWith(".en.bin", StringComparison.OrdinalIgnoreCase);
        if (isEnglishOnlyModel)
        {
            builder.WithLanguage("en");
        }
        else
        {
            builder.WithLanguageDetection();
        }

        if (!segment.IsPartialSnapshot)
        {
            builder.WithBeamSearchSamplingStrategy(beam => beam.WithBeamSize(3));
        }

        await using WhisperProcessor processor = builder.Build();

        StringBuilder accumulated = new();

        await foreach (SegmentData piece in processor.ProcessAsync(samples, cancellationToken).ConfigureAwait(false))
        {
            string cleaned = NormalizeWhisperPiece(piece.Text);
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
            _factory = CreateFactoryWithGpuFallback(targetPath);
            _loadedModelPath = targetPath;
            string modelFileName = Path.GetFileName(targetPath);
            string backend = RuntimeOptions.LoadedLibrary?.ToString() ?? "Auto";
            if (_logger.IsEnabled(LogLevel.Information))
            {
                LogWhisperModelLoaded(_logger, modelFileName, backend);
            }
            return _factory;
        }
        finally
        {
            _factoryLock.Release();
        }
    }

    internal static string NormalizeWhisperPiece(string rawText)
    {
        string trimmed = rawText.Trim();
        if (trimmed.Length == 0)
        {
            return string.Empty;
        }

        // Ignore Whisper non-speech placeholder tokens so partial captions stay readable.
        if (trimmed.StartsWith('[') && trimmed.EndsWith(']')
            && (trimmed.Contains("BLANK_AUDIO", StringComparison.OrdinalIgnoreCase)
                || trimmed.Contains("SILENCE", StringComparison.OrdinalIgnoreCase)
                || trimmed.Contains("PAUSE", StringComparison.OrdinalIgnoreCase)))
        {
            return string.Empty;
        }

        if (string.Equals(trimmed, "(silence)", StringComparison.OrdinalIgnoreCase))
        {
            return string.Empty;
        }

        return trimmed;
    }

    internal static float[] ConvertPcm16ToFloat(ReadOnlySpan<byte> pcm16Bytes)
    {
        int sampleCount = pcm16Bytes.Length / sizeof(short);
        if (sampleCount == 0)
        {
            return [];
        }

        float[] samples = new float[sampleCount];
        float peak = 0f;
        for (int i = 0; i < sampleCount; i++)
        {
            short pcm = BinaryPrimitives.ReadInt16LittleEndian(pcm16Bytes.Slice(i * sizeof(short), sizeof(short)));
            float sample = pcm / 32768.0f;
            samples[i] = sample;
            float abs = MathF.Abs(sample);
            if (abs > peak)
            {
                peak = abs;
            }
        }

        // Normalize soft speech gain (e.g., quiet speaker output or soft opening syllables like "what").
        if (peak >= 0.008f && peak < 0.45f)
        {
            float gain = MathF.Min(8.0f, 0.75f / peak);
            for (int i = 0; i < samples.Length; i++)
            {
                samples[i] = Math.Clamp(samples[i] * gain, -1.0f, 1.0f);
            }
        }

        return samples;
    }

    private WhisperFactory CreateFactoryWithGpuFallback(string modelPath)
    {
        try
        {
            return WhisperFactory.FromPath(modelPath, new WhisperFactoryOptions { UseGpu = true });
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            if (_logger.IsEnabled(LogLevel.Warning))
            {
                LogGpuFallback(_logger, ex.Message);
            }

            return WhisperFactory.FromPath(modelPath, new WhisperFactoryOptions { UseGpu = false });
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Loaded local Whisper model '{ModelFileName}' using backend '{Backend}'.")]
    private static partial void LogWhisperModelLoaded(ILogger logger, string modelFileName, string backend);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Whisper GPU initialization failed ({Reason}); falling back to CPU.")]
    private static partial void LogGpuFallback(ILogger logger, string reason);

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
