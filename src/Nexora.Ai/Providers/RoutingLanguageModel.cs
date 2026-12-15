using System.Runtime.CompilerServices;
using Nexora.Core.Abstractions;
using Nexora.Core.Models;

namespace Nexora.Ai.Providers;

/// <summary>
/// Routes generation requests to local Ollama (default) or direct Groq API based on current settings.
/// </summary>
public sealed class RoutingLanguageModel : ILanguageModel
{
    private readonly IAiSettingsService _settingsService;
    private readonly OllamaChatLanguageModel _ollamaModel;
    private readonly GroqLanguageModel _groqModel;

    public RoutingLanguageModel(
        IAiSettingsService settingsService,
        OllamaChatLanguageModel ollamaModel,
        GroqLanguageModel groqModel)
    {
        _settingsService = settingsService ?? throw new ArgumentNullException(nameof(settingsService));
        _ollamaModel = ollamaModel ?? throw new ArgumentNullException(nameof(ollamaModel));
        _groqModel = groqModel ?? throw new ArgumentNullException(nameof(groqModel));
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
        return settings.ActiveProvider == LlmProviderKind.Groq ? _groqModel : _ollamaModel;
    }
}
