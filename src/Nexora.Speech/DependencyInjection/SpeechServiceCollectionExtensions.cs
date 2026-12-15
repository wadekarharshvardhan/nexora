using Microsoft.Extensions.DependencyInjection;
using Nexora.Core.Abstractions;
using Nexora.Speech.Configuration;
using Nexora.Speech.Models;
using Nexora.Speech.Questions;
using Nexora.Speech.Transcription;
using Nexora.Speech.Vad;

namespace Nexora.Speech.DependencyInjection;

/// <summary>
/// Registers local Silero VAD, Whisper.net transcription, question detection, and model download services.
/// </summary>
public static class SpeechServiceCollectionExtensions
{
    public static IServiceCollection AddNexoraSpeech(
        this IServiceCollection services,
        Action<SpeechModelOptions>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(services);

        SpeechModelOptions options = new();
        configure?.Invoke(options);

        services.AddSingleton(options);
        services.AddSingleton<ModelDownloadHelper>();
        services.AddSingleton<IVoiceActivityDetector, SileroVoiceActivityDetector>();
        services.AddSingleton<ITranscriber, WhisperTranscriber>();
        services.AddSingleton<IQuestionDetector, RuleBasedQuestionDetector>();

        return services;
    }
}
