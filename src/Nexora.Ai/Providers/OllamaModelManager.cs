using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Logging;
using Nexora.Core.Abstractions;

namespace Nexora.Ai.Providers;

/// <summary>
/// Queries installed local Ollama models via <c>/api/tags</c> and pulls new models via <c>/api/pull</c>.
/// </summary>
public sealed partial class OllamaModelManager : IOllamaModelManager, IDisposable
{
    private readonly HttpClient _httpClient;
    private readonly bool _ownsHttpClient;
    private readonly ILogger<OllamaModelManager> _logger;

    public OllamaModelManager(
        ILogger<OllamaModelManager> logger,
        HttpClient? httpClient = null)
    {
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _ownsHttpClient = httpClient is null;
        _httpClient = httpClient ?? new HttpClient { Timeout = TimeSpan.FromMinutes(30) };
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<string>> ListInstalledModelsAsync(
        string baseUrl,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(baseUrl)
            || !Uri.TryCreate(EnsureTrailingSlash(baseUrl.Trim()), UriKind.Absolute, out Uri? rootUri))
        {
            return [];
        }

        Uri endpoint = new(rootUri, "api/tags");
        using CancellationTokenSource quickTimeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        quickTimeoutCts.CancelAfter(TimeSpan.FromSeconds(4));

        try
        {
            using HttpResponseMessage response = await _httpClient
                .GetAsync(endpoint, HttpCompletionOption.ResponseContentRead, quickTimeoutCts.Token)
                .ConfigureAwait(false);

            if (!response.IsSuccessStatusCode)
            {
                return [];
            }

            OllamaTagsResponse? payload = await response.Content
                .ReadFromJsonAsync<OllamaTagsResponse>(cancellationToken: quickTimeoutCts.Token)
                .ConfigureAwait(false);

            if (payload?.Models is null || payload.Models.Count == 0)
            {
                return [];
            }

            List<string> names = [];
            HashSet<string> seen = new(StringComparer.OrdinalIgnoreCase);
            foreach (OllamaTagEntry entry in payload.Models)
            {
                if (!string.IsNullOrWhiteSpace(entry.Name) && seen.Add(entry.Name.Trim()))
                {
                    names.Add(entry.Name.Trim());
                }
            }

            return names;
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or JsonException)
        {
            if (_logger.IsEnabled(LogLevel.Debug))
            {
                LogTagsUnavailable(_logger, ex.Message);
            }

            return [];
        }
    }

    /// <inheritdoc />
    public async Task PullModelAsync(
        string baseUrl,
        string modelName,
        IProgress<OllamaModelPullProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(baseUrl);
        ArgumentException.ThrowIfNullOrWhiteSpace(modelName);

        Uri endpoint = new(new Uri(EnsureTrailingSlash(baseUrl.Trim())), "api/pull");
        OllamaPullRequest payload = new(modelName.Trim(), Stream: true);

        using HttpRequestMessage request = new(HttpMethod.Post, endpoint)
        {
            Content = JsonContent.Create(payload)
        };

        using HttpResponseMessage response = await _httpClient
            .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
            .ConfigureAwait(false);

        if (!response.IsSuccessStatusCode)
        {
            throw new InvalidOperationException(
                $"Ollama rejected pull for '{modelName.Trim()}' (HTTP {(int)response.StatusCode}). Ensure Ollama is running.");
        }

        await using Stream stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        using StreamReader reader = new(stream);

        while (!cancellationToken.IsCancellationRequested)
        {
            string? line = await reader.ReadLineAsync(cancellationToken).ConfigureAwait(false);
            if (line is null)
            {
                break;
            }

            if (string.IsNullOrWhiteSpace(line))
            {
                continue;
            }

            OllamaPullChunk? chunk = JsonSerializer.Deserialize<OllamaPullChunk>(line);
            if (chunk is null)
            {
                continue;
            }

            if (!string.IsNullOrWhiteSpace(chunk.Error))
            {
                throw new InvalidOperationException($"Ollama pull failed: {chunk.Error}");
            }

            double? percent = chunk.Total is > 0 && chunk.Completed.HasValue
                ? Math.Clamp((chunk.Completed.Value * 100.0) / chunk.Total.Value, 0.0, 100.0)
                : (string.Equals(chunk.Status, "success", StringComparison.OrdinalIgnoreCase) ? 100.0 : null);

            progress?.Report(new OllamaModelPullProgress(chunk.Status ?? "Downloading...", percent));
        }
    }

    private static string EnsureTrailingSlash(string url) =>
        url.EndsWith('/') ? url : $"{url}/";

    [LoggerMessage(Level = LogLevel.Debug, Message = "Unable to query Ollama /api/tags: {Reason}")]
    private static partial void LogTagsUnavailable(ILogger logger, string reason);

    public void Dispose()
    {
        if (_ownsHttpClient)
        {
            _httpClient.Dispose();
        }
    }

    private sealed record OllamaTagsResponse(
        [property: JsonPropertyName("models")] IReadOnlyList<OllamaTagEntry>? Models);

    private sealed record OllamaTagEntry(
        [property: JsonPropertyName("name")] string? Name);

    private sealed record OllamaPullRequest(
        [property: JsonPropertyName("name")] string Name,
        [property: JsonPropertyName("stream")] bool Stream);

    private sealed record OllamaPullChunk(
        [property: JsonPropertyName("status")] string? Status,
        [property: JsonPropertyName("completed")] long? Completed,
        [property: JsonPropertyName("total")] long? Total,
        [property: JsonPropertyName("error")] string? Error);
}
