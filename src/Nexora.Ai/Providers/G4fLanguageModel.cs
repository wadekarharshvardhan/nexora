using System.Runtime.CompilerServices;
using System.Text;
using Microsoft.Extensions.Logging;
using Nexora.Ai.Prompts;
using Nexora.Core.Abstractions;
using Nexora.Core.Models;

namespace Nexora.Ai.Providers;

/// <summary>
/// GPT4Free (g4f.dev) OpenAI-compatible language model provider supporting hosted endpoints
/// (https://g4f.space/v1 with free g4f.dev API key) and local self-hosted servers (http://localhost:1337/v1).
/// </summary>
public sealed class G4fLanguageModel : ILanguageModel, IDisposable
{
    private readonly IAiSettingsService _settingsService;
    private readonly HttpClient _httpClient;
    private readonly bool _ownsHttpClient;
    private readonly ILogger<G4fLanguageModel> _logger;

    public G4fLanguageModel(
        IAiSettingsService settingsService,
        ILogger<G4fLanguageModel> logger,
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
        string baseUrl = string.IsNullOrWhiteSpace(settings.G4fBaseUrl)
            ? "https://g4f.space/v1"
            : settings.G4fBaseUrl.Trim();
        string modelName = string.IsNullOrWhiteSpace(settings.G4fModel)
            ? "auto"
            : settings.G4fModel.Trim();

        bool isLocalEndpoint = IsLoopbackEndpoint(baseUrl);
        if (!isLocalEndpoint && !settings.AllowCloudInference)
        {
            throw new InvalidOperationException(
                "G4F cloud inference is disabled. Open Setup -> AI, enable the G4F cloud opt-in checkbox, or point G4F Endpoint to http://localhost:1337/v1.");
        }

        string? apiKey = await _settingsService.GetG4fApiKeyAsync(cancellationToken).ConfigureAwait(false);
        if (RequiresHostedApiKey(baseUrl) && string.IsNullOrWhiteSpace(apiKey))
        {
            throw new InvalidOperationException(
                "No G4F API key is configured. Get a free API key at https://g4f.dev/members.html, paste it in Setup -> AI (or set G4F_API_KEY), or use local http://localhost:1337/v1.");
        }

        await foreach (string token in OpenAiCompatibleChatClient.StreamChatCompletionsAsync(
            _httpClient,
            _logger,
            "G4F",
            baseUrl,
            modelName,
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
        string modelName = string.IsNullOrWhiteSpace(settings.G4fModel) ? "auto" : settings.G4fModel.Trim();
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
            modelName,
            LlmProviderKind.G4f,
            citedIds,
            missingInfo);
    }

    private static bool IsLoopbackEndpoint(string baseUrl) =>
        Uri.TryCreate(baseUrl, UriKind.Absolute, out Uri? uri) && uri.IsLoopback;

    private static bool RequiresHostedApiKey(string baseUrl) =>
        Uri.TryCreate(baseUrl, UriKind.Absolute, out Uri? uri)
        && uri.Host.Equals("g4f.space", StringComparison.OrdinalIgnoreCase);

    public void Dispose()
    {
        if (_ownsHttpClient)
        {
            _httpClient.Dispose();
        }
    }
}
