using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Logging;
using Nexora.Ai.Prompts;
using Nexora.Ai.Resilience;
using Nexora.Core.Abstractions;
using Nexora.Core.Models;
using Polly;

namespace Nexora.Ai.Providers;

/// <summary>
/// Direct Groq OpenAI-compatible language model provider requiring no local Ollama installation.
/// Enforces explicit user cloud opt-in and user-provided Groq API key before sending any data.
/// </summary>
public sealed partial class GroqLanguageModel : ILanguageModel, IDisposable
{
    private readonly IAiSettingsService _settingsService;
    private readonly HttpClient _httpClient;
    private readonly bool _ownsHttpClient;
    private readonly ILogger<GroqLanguageModel> _logger;
    private readonly ResiliencePipeline<HttpResponseMessage> _retryPipeline = HttpRetryPolicies.CreateHttpRetryPipeline();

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
                "No Groq API key is configured. Add your Groq API key in AI Settings (or set GROQ_API_KEY).");
        }

        (string systemPrompt, string userPrompt) = GroundedPromptBuilder.Build(request);

        Uri endpoint = new(new Uri(EnsureTrailingSlash(settings.GroqBaseUrl)), "chat/completions");
        GroqChatRequest payload = new(
            settings.GroqModel,
            Temperature: 0.2,
            Stream: true,
            Messages:
            [
                new GroqMessage("system", systemPrompt),
                new GroqMessage("user", userPrompt)
            ]);

        using HttpResponseMessage response = await SendWithRetryAsync(endpoint, apiKey, payload, cancellationToken).ConfigureAwait(false);
        await using Stream stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        using StreamReader reader = new(stream);

        while (!cancellationToken.IsCancellationRequested)
        {
            string? line = await reader.ReadLineAsync(cancellationToken).ConfigureAwait(false);
            if (line is null)
            {
                break;
            }

            if (!line.StartsWith("data:", StringComparison.Ordinal))
            {
                continue;
            }

            string data = line["data:".Length..].Trim();
            if (data.Length == 0)
            {
                continue;
            }

            if (string.Equals(data, "[DONE]", StringComparison.Ordinal))
            {
                break;
            }

            GroqStreamChunk? chunk = JsonSerializer.Deserialize<GroqStreamChunk>(data);
            string? token = chunk?.Choices is { Count: > 0 } ? chunk.Choices[0].Delta?.Content : null;
            if (!string.IsNullOrEmpty(token))
            {
                yield return token;
            }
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

    private async Task<HttpResponseMessage> SendWithRetryAsync(
        Uri endpoint,
        string apiKey,
        GroqChatRequest payload,
        CancellationToken cancellationToken)
    {
        try
        {
            HttpResponseMessage response = await _retryPipeline.ExecuteAsync(
                async ct =>
                {
                    using HttpRequestMessage httpRequest = new(HttpMethod.Post, endpoint)
                    {
                        Content = JsonContent.Create(payload)
                    };
                    httpRequest.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
                    return await _httpClient.SendAsync(httpRequest, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
                },
                cancellationToken).ConfigureAwait(false);

            if (!response.IsSuccessStatusCode)
            {
                int statusCode = (int)response.StatusCode;
                response.Dispose();
                LogGroqHttpError(_logger, statusCode);

                string detail = statusCode == 401
                    ? "Groq rejected the API key (HTTP 401). Check your Groq API key in AI Settings."
                    : $"Groq API returned HTTP {statusCode}.";
                throw new InvalidOperationException(detail);
            }

            return response;
        }
        catch (HttpRequestException ex)
        {
            LogGroqNetworkError(_logger, ex.Message);
            throw new InvalidOperationException("Unable to reach Groq API. Check your internet connection.", ex);
        }
    }

    private static string EnsureTrailingSlash(string url) =>
        url.EndsWith('/') ? url : $"{url}/";

    [LoggerMessage(Level = LogLevel.Warning, Message = "Groq API returned HTTP {StatusCode}.")]
    private static partial void LogGroqHttpError(ILogger logger, int statusCode);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Groq API network request failed: {Reason}")]
    private static partial void LogGroqNetworkError(ILogger logger, string reason);

    public void Dispose()
    {
        if (_ownsHttpClient)
        {
            _httpClient.Dispose();
        }
    }

    private sealed record GroqMessage(
        [property: JsonPropertyName("role")] string Role,
        [property: JsonPropertyName("content")] string Content);

    private sealed record GroqChatRequest(
        [property: JsonPropertyName("model")] string Model,
        [property: JsonPropertyName("temperature")] double Temperature,
        [property: JsonPropertyName("stream")] bool Stream,
        [property: JsonPropertyName("messages")] IReadOnlyList<GroqMessage> Messages);

    private sealed record GroqDelta(
        [property: JsonPropertyName("content")] string? Content);

    private sealed record GroqChoice(
        [property: JsonPropertyName("delta")] GroqDelta? Delta);

    private sealed record GroqStreamChunk(
        [property: JsonPropertyName("choices")] IReadOnlyList<GroqChoice>? Choices);
}
