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
/// Local-first language model provider calling Ollama's /api/chat endpoint.
/// </summary>
public sealed partial class OllamaChatLanguageModel : ILanguageModel, IDisposable
{
    private readonly IAiSettingsService _settingsService;
    private readonly HttpClient _httpClient;
    private readonly bool _ownsHttpClient;
    private readonly ILogger<OllamaChatLanguageModel> _logger;
    private readonly ResiliencePipeline<HttpResponseMessage> _retryPipeline = HttpRetryPolicies.CreateHttpRetryPipeline();

    public OllamaChatLanguageModel(
        IAiSettingsService settingsService,
        ILogger<OllamaChatLanguageModel> logger,
        HttpClient? httpClient = null)
    {
        _settingsService = settingsService ?? throw new ArgumentNullException(nameof(settingsService));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _ownsHttpClient = httpClient is null;
        _httpClient = httpClient ?? new HttpClient { Timeout = TimeSpan.FromSeconds(120) };
    }

    /// <inheritdoc />
    public async IAsyncEnumerable<string> StreamAnswerAsync(
        LanguageModelRequest request,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        AiProviderSettings settings = await _settingsService.GetSettingsAsync(cancellationToken).ConfigureAwait(false);
        (string systemPrompt, string userPrompt) = GroundedPromptBuilder.Build(request, settings.CustomSystemPrompt);

        Uri endpoint = new(new Uri(EnsureTrailingSlash(settings.OllamaBaseUrl)), "api/chat");
        OllamaChatRequest payload = new(
            settings.OllamaModel,
            Stream: true,
            Messages:
            [
                new OllamaMessage("system", systemPrompt),
                new OllamaMessage("user", userPrompt)
            ],
            Think: ShouldDisableThinking(settings.OllamaModel) ? false : null,
            Options: new OllamaChatOptions(
                NumPredict: 512,
                Temperature: 0.1,
                NumCtx: 4096,
                RepeatPenalty: 1.1));

        using HttpResponseMessage response = await SendWithRetryAsync(endpoint, payload, settings.OllamaBaseUrl, cancellationToken).ConfigureAwait(false);
        await using Stream stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        using StreamReader reader = new(stream);

        while (!cancellationToken.IsCancellationRequested)
        {
            string? line = await ReadLineWithTimeoutAsync(reader, settings.OllamaModel, settings.OllamaBaseUrl, cancellationToken).ConfigureAwait(false);
            if (line is null)
            {
                break;
            }

            if (string.IsNullOrWhiteSpace(line))
            {
                continue;
            }

            OllamaChatStreamChunk? chunk = JsonSerializer.Deserialize<OllamaChatStreamChunk>(line);
            string? token = chunk?.Message?.Content;
            if (!string.IsNullOrEmpty(token))
            {
                yield return token;
            }

            if (chunk?.Done == true)
            {
                break;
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
            settings.OllamaModel,
            LlmProviderKind.Ollama,
            citedIds,
            missingInfo);
    }

    private async Task<HttpResponseMessage> SendWithRetryAsync(
        Uri endpoint,
        OllamaChatRequest payload,
        string baseUrl,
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
                    return await _httpClient.SendAsync(httpRequest, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
                },
                cancellationToken).ConfigureAwait(false);

            if (!response.IsSuccessStatusCode)
            {
                int code = (int)response.StatusCode;
                response.Dispose();
                LogOllamaHttpError(_logger, code);
                throw new InvalidOperationException(
                    $"Ollama returned HTTP {code}. Verify model '{payload.Model}' is pulled locally or switch to Groq in AI Settings.");
            }

            return response;
        }
        catch (HttpRequestException ex)
        {
            LogOllamaUnreachable(_logger, ex.Message);
            throw new InvalidOperationException(
                $"Could not reach local Ollama at {baseUrl}. Start Ollama or switch to Groq (direct cloud API) in AI Settings.",
                ex);
        }
        catch (OperationCanceledException ex) when (!cancellationToken.IsCancellationRequested)
        {
            // HttpClient throws TaskCanceledException on timeout; surface TimeoutException so the pipeline reports it.
            LogOllamaUnreachable(_logger, "Request timed out waiting for Ollama.");
            throw new TimeoutException(
                $"Local Ollama at {baseUrl} timed out waiting for '{payload.Model}'. Ensure Ollama is responsive or switch to Groq in Setup.",
                ex);
        }
    }

    private async Task<string?> ReadLineWithTimeoutAsync(
        StreamReader reader,
        string model,
        string baseUrl,
        CancellationToken cancellationToken)
    {
        using CancellationTokenSource idleCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        idleCts.CancelAfter(TimeSpan.FromSeconds(25));

        try
        {
            return await reader.ReadLineAsync(idleCts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException ex) when (!cancellationToken.IsCancellationRequested)
        {
            LogOllamaUnreachable(_logger, "Stream read timed out waiting for Ollama.");
            throw new TimeoutException(
                $"Local Ollama at {baseUrl} timed out while streaming '{model}'.",
                ex);
        }
    }

    private static bool ShouldDisableThinking(string modelName) =>
        modelName.Contains("qwen3", StringComparison.OrdinalIgnoreCase)
        || modelName.Contains("deepseek-r1", StringComparison.OrdinalIgnoreCase)
        || modelName.Contains("qwq", StringComparison.OrdinalIgnoreCase)
        || modelName.Contains("gpt-oss", StringComparison.OrdinalIgnoreCase);

    private static string EnsureTrailingSlash(string url) =>
        url.EndsWith('/') ? url : $"{url}/";

    [LoggerMessage(Level = LogLevel.Warning, Message = "Ollama chat request failed: {Reason}")]
    private static partial void LogOllamaUnreachable(ILogger logger, string reason);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Ollama chat endpoint returned HTTP {StatusCode}.")]
    private static partial void LogOllamaHttpError(ILogger logger, int statusCode);

    public void Dispose()
    {
        if (_ownsHttpClient)
        {
            _httpClient.Dispose();
        }
    }

    private sealed record OllamaMessage(
        [property: JsonPropertyName("role")] string Role,
        [property: JsonPropertyName("content")] string Content);

    private sealed record OllamaChatOptions(
        [property: JsonPropertyName("num_predict")] int NumPredict,
        [property: JsonPropertyName("temperature")] double Temperature,
        [property: JsonPropertyName("num_ctx")] int NumCtx,
        [property: JsonPropertyName("repeat_penalty")] double RepeatPenalty);

    private sealed record OllamaChatRequest(
        [property: JsonPropertyName("model")] string Model,
        [property: JsonPropertyName("stream")] bool Stream,
        [property: JsonPropertyName("messages")] IReadOnlyList<OllamaMessage> Messages,
        [property: JsonPropertyName("think"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] bool? Think = null,
        [property: JsonPropertyName("options"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] OllamaChatOptions? Options = null);

    private sealed record OllamaChatStreamChunk(
        [property: JsonPropertyName("message")] OllamaMessage? Message,
        [property: JsonPropertyName("done")] bool Done);
}
