using System.Runtime.CompilerServices;
using Nexora.Core.Abstractions;
using Nexora.Core.Models;

namespace Nexora.Ai.Providers;

/// <summary>
/// Routes generation requests to G4F (g4f.dev), OpenRouter API, Groq API, or local Ollama based on current settings.
/// </summary>
public sealed class RoutingLanguageModel : ILanguageModel
{
    private readonly IAiSettingsService _settingsService;
    private readonly OllamaChatLanguageModel _ollamaModel;
    private readonly GroqLanguageModel _groqModel;
    private readonly OpenRouterLanguageModel? _openRouterModel;
    private readonly G4fLanguageModel? _g4fModel;

    public RoutingLanguageModel(
        IAiSettingsService settingsService,
        OllamaChatLanguageModel ollamaModel,
        GroqLanguageModel groqModel,
        OpenRouterLanguageModel? openRouterModel = null,
        G4fLanguageModel? g4fModel = null)
    {
        _settingsService = settingsService ?? throw new ArgumentNullException(nameof(settingsService));
        _ollamaModel = ollamaModel ?? throw new ArgumentNullException(nameof(ollamaModel));
        _groqModel = groqModel ?? throw new ArgumentNullException(nameof(groqModel));
        _openRouterModel = openRouterModel;
        _g4fModel = g4fModel;
    }

    /// <inheritdoc />
    public async IAsyncEnumerable<string> StreamAnswerAsync(
        LanguageModelRequest request,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        ILanguageModel active = await ResolveActiveModelAsync(cancellationToken).ConfigureAwait(false);
        await foreach (string token in active.StreamAnswerAsync(request, cancellationToken).ConfigureAwait(false))
        {
            yield return token;
        }
    }

    /// <inheritdoc />
    public async Task<LanguageModelResponse> GenerateAnswerAsync(
        LanguageModelRequest request,
        CancellationToken cancellationToken = default)
    {
        ILanguageModel active = await ResolveActiveModelAsync(cancellationToken).ConfigureAwait(false);
        return await active.GenerateAnswerAsync(request, cancellationToken).ConfigureAwait(false);
    }

    private async Task<ILanguageModel> ResolveActiveModelAsync(CancellationToken cancellationToken)
    {
        AiProviderSettings settings = await _settingsService.GetSettingsAsync(cancellationToken).ConfigureAwait(false);
        return settings.ActiveProvider switch
        {
            LlmProviderKind.G4f when _g4fModel is not null => _g4fModel,
            LlmProviderKind.OpenRouter when _openRouterModel is not null => _openRouterModel,
            LlmProviderKind.Groq => _groqModel,
            _ => _ollamaModel
        };
    }
}
