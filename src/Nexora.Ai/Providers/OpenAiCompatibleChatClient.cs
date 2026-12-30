using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Logging;
using Nexora.Ai.Prompts;
using Nexora.Ai.Resilience;
using Nexora.Core.Models;
using Polly;

namespace Nexora.Ai.Providers;

/// <summary>
/// Shared SSE streaming helper for OpenAI-compatible chat endpoints (OpenRouter and Groq).
/// </summary>
internal static partial class OpenAiCompatibleChatClient
{
    private static readonly ResiliencePipeline<HttpResponseMessage> RetryPipeline = HttpRetryPolicies.CreateHttpRetryPipeline();

    public static async IAsyncEnumerable<string> StreamChatCompletionsAsync(
        HttpClient httpClient,
        ILogger logger,
        string providerName,
        string baseUrl,
        string modelName,
        string apiKey,
        LanguageModelRequest request,
        IReadOnlyDictionary<string, string>? extraHeaders,
        string? customSystemPrompt = null,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        (string systemPrompt, string userPrompt) = GroundedPromptBuilder.Build(request, customSystemPrompt);
        Uri endpoint = new(new Uri(EnsureTrailingSlash(baseUrl)), "chat/completions");

        ChatRequest payload = new(
            modelName,
            Temperature: 0.2,
            Stream: true,
            Messages:
            [
                new ChatMessage("system", systemPrompt),
                new ChatMessage("user", userPrompt)
            ]);

        using HttpResponseMessage response = await SendWithRetryAsync(
            httpClient,
            logger,
            providerName,
            endpoint,
            apiKey,
            payload,
            extraHeaders,
            cancellationToken).ConfigureAwait(false);

        await using Stream stream = await ReadResponseStreamSafeAsync(response, logger, providerName, cancellationToken).ConfigureAwait(false);
        using StreamReader reader = new(stream);

        while (!cancellationToken.IsCancellationRequested)
        {
            string? line = await ReadLineWithTimeoutAsync(reader, logger, providerName, cancellationToken).ConfigureAwait(false);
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

            ChatStreamChunk? chunk;
            try
            {
                chunk = JsonSerializer.Deserialize<ChatStreamChunk>(data);
            }
            catch (JsonException ex)
            {
                LogNetworkError(logger, providerName, ex.Message);
                throw new InvalidOperationException($"{providerName} returned an unreadable response chunk.", ex);
            }

            if (chunk?.Error is { Message.Length: > 0 } apiError)
            {
                LogNetworkError(logger, providerName, apiError.Message);
                throw new InvalidOperationException($"{providerName} API error: {apiError.Message}");
            }

            string? token = chunk?.Choices is { Count: > 0 } ? chunk.Choices[0].Delta?.Content : null;
            if (!string.IsNullOrEmpty(token))
            {
                yield return token;
            }
        }
    }

    private static async Task<HttpResponseMessage> SendWithRetryAsync(
        HttpClient httpClient,
        ILogger logger,
        string providerName,
        Uri endpoint,
        string apiKey,
        ChatRequest payload,
        IReadOnlyDictionary<string, string>? extraHeaders,
        CancellationToken cancellationToken)
    {
        try
        {
            HttpResponseMessage response = await RetryPipeline.ExecuteAsync(
                async ct =>
                {
                    using HttpRequestMessage httpRequest = new(HttpMethod.Post, endpoint)
                    {
                        Content = JsonContent.Create(payload)
                    };
                    httpRequest.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);

                    if (extraHeaders is not null)
                    {
                        foreach ((string headerName, string headerValue) in extraHeaders)
                        {
                            httpRequest.Headers.TryAddWithoutValidation(headerName, headerValue);
                        }
                    }

                    return await httpClient.SendAsync(httpRequest, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
                },
                cancellationToken).ConfigureAwait(false);

            if (!response.IsSuccessStatusCode)
            {
                int statusCode = (int)response.StatusCode;
                response.Dispose();
                LogHttpError(logger, providerName, statusCode);

                string detail = statusCode switch
                {
                    401 => $"{providerName} rejected the API key (HTTP 401). Check your {providerName} API key in Setup -> AI Provider or appsettings.Local.json.",
                    429 => $"{providerName} free-tier rate limit reached (HTTP 429). Wait a few seconds and click Regenerate.",
                    _ => $"{providerName} API returned HTTP {statusCode}."
                };
                throw new InvalidOperationException(detail);
            }

            return response;
        }
        catch (HttpRequestException ex)
        {
            LogNetworkError(logger, providerName, ex.Message);
            throw new InvalidOperationException($"Unable to reach {providerName} API. Check your internet connection.", ex);
        }
        catch (OperationCanceledException ex) when (!cancellationToken.IsCancellationRequested)
        {
            LogNetworkError(logger, providerName, "Request timed out.");
            throw new TimeoutException($"{providerName} API timed out waiting for '{payload.Model}'.", ex);
        }
    }

    private static async Task<Stream> ReadResponseStreamSafeAsync(
        HttpResponseMessage response,
        ILogger logger,
        string providerName,
        CancellationToken cancellationToken)
    {
        try
        {
            return await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (IOException ex)
        {
            LogNetworkError(logger, providerName, ex.Message);
            throw new InvalidOperationException($"{providerName} stream connection failed: {ex.Message}", ex);
        }
        catch (HttpRequestException ex)
        {
            LogNetworkError(logger, providerName, ex.Message);
            throw new InvalidOperationException($"{providerName} stream connection failed: {ex.Message}", ex);
        }
        catch (OperationCanceledException ex) when (!cancellationToken.IsCancellationRequested)
        {
            LogNetworkError(logger, providerName, "Stream connection timed out.");
            throw new TimeoutException($"{providerName} API timed out opening response stream.", ex);
        }
    }

    private static async Task<string?> ReadLineWithTimeoutAsync(
        StreamReader reader,
        ILogger logger,
        string providerName,
        CancellationToken cancellationToken)
    {
        try
        {
            return await reader.ReadLineAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (IOException ex)
        {
            LogNetworkError(logger, providerName, ex.Message);
            throw new InvalidOperationException($"{providerName} connection interrupted while streaming response.", ex);
        }
        catch (HttpRequestException ex)
        {
            LogNetworkError(logger, providerName, ex.Message);
            throw new InvalidOperationException($"{providerName} connection interrupted while streaming response.", ex);
        }
        catch (OperationCanceledException ex) when (!cancellationToken.IsCancellationRequested)
        {
            LogNetworkError(logger, providerName, "Stream read timed out.");
            throw new TimeoutException($"{providerName} API timed out while streaming response.", ex);
        }
    }

    private static string EnsureTrailingSlash(string url) =>
        url.EndsWith('/') ? url : $"{url}/";

    [LoggerMessage(Level = LogLevel.Warning, Message = "{Provider} API returned HTTP {StatusCode}.")]
    private static partial void LogHttpError(ILogger logger, string provider, int statusCode);

    [LoggerMessage(Level = LogLevel.Warning, Message = "{Provider} API network request failed: {Reason}")]
    private static partial void LogNetworkError(ILogger logger, string provider, string reason);

    private sealed record ChatMessage(
        [property: JsonPropertyName("role")] string Role,
        [property: JsonPropertyName("content")] string Content);

    private sealed record ChatRequest(
        [property: JsonPropertyName("model")] string Model,
        [property: JsonPropertyName("temperature")] double Temperature,
        [property: JsonPropertyName("stream")] bool Stream,
        [property: JsonPropertyName("messages")] IReadOnlyList<ChatMessage> Messages);

    private sealed record ChatDelta(
        [property: JsonPropertyName("content")] string? Content);

    private sealed record ChatChoice(
        [property: JsonPropertyName("delta")] ChatDelta? Delta);

    private sealed record ChatStreamError(
        [property: JsonPropertyName("message")] string? Message);

    private sealed record ChatStreamChunk(
        [property: JsonPropertyName("choices")] IReadOnlyList<ChatChoice>? Choices,
        [property: JsonPropertyName("error")] ChatStreamError? Error);
}
