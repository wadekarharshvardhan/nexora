using System.Runtime.CompilerServices;
using System.Text;
using Microsoft.Extensions.Logging;
using Nexora.Ai.Prompts;
using Nexora.Core.Abstractions;
using Nexora.Core.Models;

namespace Nexora.Ai.Providers;

/// <summary>
/// Direct Groq OpenAI-compatible language model provider requiring no local Ollama installation.
/// Enforces explicit user cloud opt-in and user-provided Groq API key before sending any data.
/// </summary>
public sealed class GroqLanguageModel : ILanguageModel, IDisposable
{
    private readonly IAiSettingsService _settingsService;
    private readonly HttpClient _httpClient;
    private readonly bool _ownsHttpClient;
    private readonly ILogger<GroqLanguageModel> _logger;

    public GroqLanguageModel(
        IAiSettingsService settingsService,
        ILogger<GroqLanguageModel> logger,
        HttpClient? httpClient = null)
    {
        _settingsService = settingsService ?? throw new ArgumentNullException(nameof(settingsService));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _ownsHttpClient = httpClient is null;
        _httpClient = httpClient ?? new HttpClient { Timeout = TimeSpan.FromSeconds(45) };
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
                "Groq cloud inference is disabled. Enable the explicit cloud opt-in consent in AI Settings before sending questions to Groq.");
        }

        string? apiKey = await _settingsService.GetGroqApiKeyAsync(cancellationToken).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(apiKey))
        {
            throw new InvalidOperationException(
                "No Groq API key is configured. Add your Groq API key in Setup -> AI (or set GROQ_API_KEY).");
        }

        await foreach (string token in OpenAiCompatibleChatClient.StreamChatCompletionsAsync(
            _httpClient,
            _logger,
            "Groq",
            settings.GroqBaseUrl,
            settings.GroqModel,
            apiKey,
            request,
            extraHeaders: null,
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
            settings.GroqModel,
            LlmProviderKind.Groq,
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
