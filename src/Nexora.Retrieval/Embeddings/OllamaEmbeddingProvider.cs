using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Logging;
using Nexora.Core.Abstractions;
using Nexora.Retrieval.Configuration;

namespace Nexora.Retrieval.Embeddings;

/// <summary>
/// Calls a local Ollama instance (for example nomic-embed-text) to generate vector embeddings.
/// Degrades gracefully by returning null when Ollama is not running.
/// </summary>
public sealed partial class OllamaEmbeddingProvider : IEmbeddingProvider, IDisposable
{
    private readonly RetrievalOptions _options;
    private readonly HttpClient _httpClient;
    private readonly bool _ownsHttpClient;
    private readonly ILogger<OllamaEmbeddingProvider> _logger;
    private DateTimeOffset _offlineCooldownUntilUtc = DateTimeOffset.MinValue;

    public OllamaEmbeddingProvider(
        RetrievalOptions options,
        ILogger<OllamaEmbeddingProvider> logger,
        HttpClient? httpClient = null)
    {
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));

        if (httpClient is null)
        {
            _httpClient = new HttpClient
            {
                BaseAddress = new Uri(_options.OllamaBaseUrl, UriKind.Absolute),
                Timeout = _options.EmbeddingTimeout
            };
            _ownsHttpClient = true;
        }
        else
        {
            _httpClient = httpClient;
            if (_httpClient.BaseAddress is null)
            {
                _httpClient.BaseAddress = new Uri(_options.OllamaBaseUrl, UriKind.Absolute);
            }
            _ownsHttpClient = false;
        }
    }

    public string ModelName => _options.EmbeddingModelName;

    /// <inheritdoc />
    public async Task<float[]?> EmbedAsync(string text, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        if (DateTimeOffset.UtcNow < _offlineCooldownUntilUtc)
        {
            return null;
        }

        try
        {
            using HttpResponseMessage response = await _httpClient.PostAsJsonAsync(
                "/api/embed",
                new OllamaEmbedRequest(ModelName, text),
                cancellationToken).ConfigureAwait(false);

            if (response.StatusCode == HttpStatusCode.NotFound)
            {
                return await EmbedLegacyEndpointAsync(text, cancellationToken).ConfigureAwait(false);
            }

            if (!response.IsSuccessStatusCode)
            {
                LogOllamaUnexpectedStatus(_logger, (int)response.StatusCode);
                return null;
            }

            OllamaEmbedResponse? payload = await response.Content
                .ReadFromJsonAsync<OllamaEmbedResponse>(cancellationToken: cancellationToken)
                .ConfigureAwait(false);

            return payload?.Embeddings is { Count: > 0 } ? payload.Embeddings[0] : null;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or TimeoutException)
        {
            // Avoid burning multiple seconds per chunk when local Ollama is not running.
            _offlineCooldownUntilUtc = DateTimeOffset.UtcNow.AddSeconds(15);
            LogOllamaUnavailable(_logger, ex.Message);
            return null;
        }
    }

    private async Task<float[]?> EmbedLegacyEndpointAsync(string text, CancellationToken cancellationToken)
    {
        using HttpResponseMessage response = await _httpClient.PostAsJsonAsync(
            "/api/embeddings",
            new OllamaLegacyEmbedRequest(ModelName, text),
            cancellationToken).ConfigureAwait(false);

        if (!response.IsSuccessStatusCode)
        {
            if (response.StatusCode == HttpStatusCode.NotFound)
            {
                // Embedding model isn't pulled locally; skip vector calls briefly so FTS5 responds immediately.
                _offlineCooldownUntilUtc = DateTimeOffset.UtcNow.AddSeconds(60);
            }

            LogOllamaUnexpectedStatus(_logger, (int)response.StatusCode);
            return null;
        }

        OllamaLegacyEmbedResponse? payload = await response.Content
            .ReadFromJsonAsync<OllamaLegacyEmbedResponse>(cancellationToken: cancellationToken)
            .ConfigureAwait(false);

        return payload?.Embedding;
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Ollama embedding endpoint unavailable ({Reason}); using keyword retrieval.")]
    private static partial void LogOllamaUnavailable(ILogger logger, string reason);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Ollama embedding endpoint returned HTTP {StatusCode}; using keyword retrieval.")]
    private static partial void LogOllamaUnexpectedStatus(ILogger logger, int statusCode);

    public void Dispose()
    {
        if (_ownsHttpClient)
        {
            _httpClient.Dispose();
        }
    }

    private sealed record OllamaEmbedRequest(
        [property: JsonPropertyName("model")] string Model,
        [property: JsonPropertyName("input")] string Input);

    private sealed record OllamaEmbedResponse(
        [property: JsonPropertyName("embeddings")] IReadOnlyList<float[]>? Embeddings);

    private sealed record OllamaLegacyEmbedRequest(
        [property: JsonPropertyName("model")] string Model,
        [property: JsonPropertyName("prompt")] string Prompt);

    private sealed record OllamaLegacyEmbedResponse(
        [property: JsonPropertyName("embedding")] float[]? Embedding);
}
