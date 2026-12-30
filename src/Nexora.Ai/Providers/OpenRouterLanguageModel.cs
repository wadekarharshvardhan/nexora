using System.Runtime.CompilerServices;
using System.Text;
using Microsoft.Extensions.Logging;
using Nexora.Ai.Prompts;
using Nexora.Core.Abstractions;
using Nexora.Core.Models;

namespace Nexora.Ai.Providers;

/// <summary>
/// Direct OpenRouter API language model provider (defaulting to LiquidAI: LFM3-1.7B).
/// Stores the user's API key encrypted locally via DPAPI and requires explicit cloud opt-in.
/// </summary>
public sealed class OpenRouterLanguageModel : ILanguageModel, IDisposable
{
    private static readonly IReadOnlyDictionary<string, string> OpenRouterHeaders = new Dictionary<string, string>
    {
        ["HTTP-Referer"] = "https://github.com/wadekarharshvardhan/nexora",
        ["X-Title"] = "Nexora"
    };

    private readonly IAiSettingsService _settingsService;
    private readonly HttpClient _httpClient;
    private readonly bool _ownsHttpClient;
    private readonly ILogger<OpenRouterLanguageModel> _logger;

    public OpenRouterLanguageModel(
        IAiSettingsService settingsService,
        ILogger<OpenRouterLanguageModel> logger,
        HttpClient? httpClient = null)
    {
        _settingsService = settingsService ?? throw new ArgumentNullException(nameof(settingsService));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _ownsHttpClient = httpClient is null;
        _httpClient = httpClient ?? new HttpClient { Timeout = TimeSpan.FromSeconds(60) };
    }

    /// <inheritdoc />
    public async IAsyncEnumerable<string> StreamAnswerAsync(
        LanguageModelRequest request,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        AiProviderSettings settings = await _settingsService.GetSettingsAsync(cancellationToken).ConfigureAwait(false);
        if (!settings.AllowCloudInference)
        {
            throw new InvalidOperationException(
                "OpenRouter cloud inference is disabled. Open Setup -> AI, paste your OpenRouter API key, check the opt-in box, and click Save.");
        }

        string? apiKey = await _settingsService.GetOpenRouterApiKeyAsync(cancellationToken).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(apiKey))
        {
            throw new InvalidOperationException(
                "No OpenRouter API key is configured. Open Setup -> AI, paste your OpenRouter API key, and click Save (or set OPENROUTER_API_KEY).");
        }

        await foreach (string token in OpenAiCompatibleChatClient.StreamChatCompletionsAsync(
            _httpClient,
            _logger,
            "OpenRouter",
            settings.OpenRouterBaseUrl,
            settings.OpenRouterModel,
            apiKey,
            request,
            OpenRouterHeaders,
            settings.CustomSystemPrompt,
            cancellationToken).ConfigureAwait(false))
        {
            yield return token;
        }
    }

    /// <inheritdoc />
    public async Task<LanguageModelResponse> GenerateAnswerAsync(
        LanguageModelRequest request,
        CancellationToken cancellationToken = default)
    {
        AiProviderSettings settings = await _settingsService.GetSettingsAsync(cancellationToken).ConfigureAwait(false);
        StringBuilder builder = new();

        await foreach (string token in StreamAnswerAsync(request, cancellationToken).ConfigureAwait(false))
        {
            builder.Append(token);
        }

        string answerText = builder.ToString().Trim();
        List<Guid> citedIds = [.. request.GroundedChunks.Select(c => c.ChunkId)];
        bool missingInfo = GroundedPromptBuilder.DetectMissingInformation(answerText, request.GroundedChunks);

        return new LanguageModelResponse(
            answerText,
            settings.OpenRouterModel,
            LlmProviderKind.OpenRouter,
            citedIds,
            missingInfo);
    }

    public void Dispose()
    {
        if (_ownsHttpClient)
        {
            _httpClient.Dispose();
        }
    }
}
