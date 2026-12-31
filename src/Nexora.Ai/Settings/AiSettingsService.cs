using System.Security.Cryptography;
using System.Text.Json;
using Nexora.Core.Abstractions;
using Nexora.Core.Models;

namespace Nexora.Ai.Settings;

/// <summary>
/// Persists AI provider preferences and DPAPI-protected API keys in SQLite <see cref="ISettingsRepository"/>,
/// with fallback to gitignored <c>appsettings.Local.json</c> and environment variables.
/// </summary>
public sealed class AiSettingsService : IAiSettingsService
{
    internal const string ProviderSettingsKey = "ai.provider.settings";
    internal const string GroqApiKeySettingKey = "ai.groq.api_key.dpapi";
    internal const string OpenRouterApiKeySettingKey = "ai.openrouter.api_key.dpapi";
    internal const string G4fApiKeySettingKey = "ai.g4f.api_key.dpapi";

    private readonly ISettingsRepository _settingsRepository;
    private readonly ISecretProtector _secretProtector;
    private readonly string _localConfigPath;

    public AiSettingsService(
        ISettingsRepository settingsRepository,
        ISecretProtector secretProtector,
        string? localConfigPath = null)
    {
        _settingsRepository = settingsRepository ?? throw new ArgumentNullException(nameof(settingsRepository));
        _secretProtector = secretProtector ?? throw new ArgumentNullException(nameof(secretProtector));
        _localConfigPath = localConfigPath ?? Path.Combine(AppContext.BaseDirectory, "appsettings.Local.json");
    }

    /// <inheritdoc />
    public async Task<AiProviderSettings> GetSettingsAsync(CancellationToken cancellationToken = default)
    {
        string? json = await _settingsRepository.GetSettingAsync(ProviderSettingsKey, cancellationToken).ConfigureAwait(false);
        AiProviderSettings? loaded = string.IsNullOrWhiteSpace(json)
            ? null
            : JsonSerializer.Deserialize<AiProviderSettings>(json);

        AiProviderSettings effective = loaded ?? new AiProviderSettings();

        // Backfill new defaults cleanly when loading settings JSON saved by older versions.
        string? customPrompt = string.IsNullOrWhiteSpace(effective.CustomSystemPrompt)
            ? await TryReadLocalConfigSecretAsync("CandidateContext", cancellationToken).ConfigureAwait(false)
            : effective.CustomSystemPrompt;

        return effective with
        {
            OllamaBaseUrl = string.IsNullOrWhiteSpace(effective.OllamaBaseUrl)
                ? "http://localhost:11434"
                : effective.OllamaBaseUrl,
            OllamaModel = string.IsNullOrWhiteSpace(effective.OllamaModel)
                ? "qwen2.5-coder:1.5b"
                : effective.OllamaModel,
            OpenRouterBaseUrl = string.IsNullOrWhiteSpace(effective.OpenRouterBaseUrl)
                ? "https://openrouter.ai/api/v1"
                : effective.OpenRouterBaseUrl,
            OpenRouterModel = string.IsNullOrWhiteSpace(effective.OpenRouterModel)
                ? "liquid/lfm-3-1.7b:free"
                : effective.OpenRouterModel,
            G4fBaseUrl = string.IsNullOrWhiteSpace(effective.G4fBaseUrl)
                ? "https://g4f.space/v1"
                : effective.G4fBaseUrl,
            G4fModel = string.IsNullOrWhiteSpace(effective.G4fModel)
                ? "auto"
                : effective.G4fModel,
            CustomSystemPrompt = customPrompt
        };
    }

    /// <inheritdoc />
    public async Task SaveSettingsAsync(AiProviderSettings settings, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(settings);

        string json = JsonSerializer.Serialize(settings);
        await _settingsRepository.SetSettingAsync(ProviderSettingsKey, json, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public Task SaveGroqApiKeyAsync(string? apiKey, CancellationToken cancellationToken = default) =>
        SaveSecretAsync(GroqApiKeySettingKey, apiKey, cancellationToken);

    /// <inheritdoc />
    public Task<string?> GetGroqApiKeyAsync(CancellationToken cancellationToken = default) =>
        GetSecretAsync(GroqApiKeySettingKey, "GROQ_API_KEY", "GroqApiKey", cancellationToken);

    /// <inheritdoc />
    public async Task<bool> HasGroqApiKeyAsync(CancellationToken cancellationToken = default) =>
        !string.IsNullOrWhiteSpace(await GetGroqApiKeyAsync(cancellationToken).ConfigureAwait(false));

    /// <inheritdoc />
    public Task SaveOpenRouterApiKeyAsync(string? apiKey, CancellationToken cancellationToken = default) =>
        SaveSecretAsync(OpenRouterApiKeySettingKey, apiKey, cancellationToken);

    /// <inheritdoc />
    public Task<string?> GetOpenRouterApiKeyAsync(CancellationToken cancellationToken = default) =>
        GetSecretAsync(OpenRouterApiKeySettingKey, "OPENROUTER_API_KEY", "OpenRouterApiKey", cancellationToken);

    /// <inheritdoc />
    public async Task<bool> HasOpenRouterApiKeyAsync(CancellationToken cancellationToken = default) =>
        !string.IsNullOrWhiteSpace(await GetOpenRouterApiKeyAsync(cancellationToken).ConfigureAwait(false));

    /// <inheritdoc />
    public Task SaveG4fApiKeyAsync(string? apiKey, CancellationToken cancellationToken = default) =>
        SaveSecretAsync(G4fApiKeySettingKey, apiKey, cancellationToken);

    /// <inheritdoc />
    public Task<string?> GetG4fApiKeyAsync(CancellationToken cancellationToken = default) =>
        GetSecretAsync(G4fApiKeySettingKey, "G4F_API_KEY", "G4fApiKey", cancellationToken);

    /// <inheritdoc />
    public async Task<bool> HasG4fApiKeyAsync(CancellationToken cancellationToken = default) =>
        !string.IsNullOrWhiteSpace(await GetG4fApiKeyAsync(cancellationToken).ConfigureAwait(false));

    private async Task SaveSecretAsync(string settingKey, string? apiKey, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(apiKey))
        {
            await _settingsRepository.RemoveSettingAsync(settingKey, cancellationToken).ConfigureAwait(false);
            return;
        }

        string encrypted = _secretProtector.Protect(apiKey.Trim());
        await _settingsRepository.SetSettingAsync(settingKey, encrypted, cancellationToken).ConfigureAwait(false);
    }

    private async Task<string?> GetSecretAsync(
        string settingKey,
        string envVarName,
        string localConfigKey,
        CancellationToken cancellationToken)
    {
        string? encrypted = await _settingsRepository.GetSettingAsync(settingKey, cancellationToken).ConfigureAwait(false);
        if (!string.IsNullOrWhiteSpace(encrypted))
        {
            try
            {
                return _secretProtector.Unprotect(encrypted);
            }
            catch (Exception ex) when (ex is CryptographicException or FormatException)
            {
                return null;
            }
        }

        string? localConfigSecret = await TryReadLocalConfigSecretAsync(localConfigKey, cancellationToken).ConfigureAwait(false);
        if (!string.IsNullOrWhiteSpace(localConfigSecret))
        {
            return localConfigSecret;
        }

        string? envKey = Environment.GetEnvironmentVariable(envVarName);
        return string.IsNullOrWhiteSpace(envKey) ? null : envKey.Trim();
    }

    private async Task<string?> TryReadLocalConfigSecretAsync(string key, CancellationToken cancellationToken)
    {
        if (!File.Exists(_localConfigPath))
        {
            return null;
        }

        try
        {
            await using FileStream stream = File.OpenRead(_localConfigPath);
            using JsonDocument doc = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken).ConfigureAwait(false);

            if (doc.RootElement.TryGetProperty("Nexora", out JsonElement nexoraSection)
                && nexoraSection.TryGetProperty(key, out JsonElement nestedVal)
                && nestedVal.ValueKind == JsonValueKind.String)
            {
                string? secret = nestedVal.GetString();
                return string.IsNullOrWhiteSpace(secret) ? null : secret.Trim();
            }

            if (doc.RootElement.TryGetProperty(key, out JsonElement rootVal)
                && rootVal.ValueKind == JsonValueKind.String)
            {
                string? secret = rootVal.GetString();
                return string.IsNullOrWhiteSpace(secret) ? null : secret.Trim();
            }

            return null;
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}
