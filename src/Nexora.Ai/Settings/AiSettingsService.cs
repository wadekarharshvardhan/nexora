using System.Security.Cryptography;
using System.Text.Json;
using Nexora.Core.Abstractions;
using Nexora.Core.Models;

namespace Nexora.Ai.Settings;

/// <summary>
/// Persists AI provider preferences and DPAPI-protected Groq API keys in SQLite <see cref="ISettingsRepository"/>.
/// </summary>
public sealed class AiSettingsService : IAiSettingsService
{
    internal const string ProviderSettingsKey = "ai.provider.settings";
    internal const string GroqApiKeySettingKey = "ai.groq.api_key.dpapi";

    private readonly ISettingsRepository _settingsRepository;
    private readonly ISecretProtector _secretProtector;

    public AiSettingsService(
        ISettingsRepository settingsRepository,
        ISecretProtector secretProtector)
    {
        _settingsRepository = settingsRepository ?? throw new ArgumentNullException(nameof(settingsRepository));
        _secretProtector = secretProtector ?? throw new ArgumentNullException(nameof(secretProtector));
    }

    /// <inheritdoc />
    public async Task<AiProviderSettings> GetSettingsAsync(CancellationToken cancellationToken = default)
    {
        string? json = await _settingsRepository.GetSettingAsync(ProviderSettingsKey, cancellationToken).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(json))
        {
            return new AiProviderSettings();
        }

        AiProviderSettings? loaded = JsonSerializer.Deserialize<AiProviderSettings>(json);
        return loaded ?? new AiProviderSettings();
    }

    /// <inheritdoc />
    public async Task SaveSettingsAsync(AiProviderSettings settings, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(settings);

        string json = JsonSerializer.Serialize(settings);
        await _settingsRepository.SetSettingAsync(ProviderSettingsKey, json, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task SaveGroqApiKeyAsync(string? apiKey, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(apiKey))
        {
            await _settingsRepository.RemoveSettingAsync(GroqApiKeySettingKey, cancellationToken).ConfigureAwait(false);
            return;
        }

        string encrypted = _secretProtector.Protect(apiKey.Trim());
        await _settingsRepository.SetSettingAsync(GroqApiKeySettingKey, encrypted, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<string?> GetGroqApiKeyAsync(CancellationToken cancellationToken = default)
    {
        string? encrypted = await _settingsRepository.GetSettingAsync(GroqApiKeySettingKey, cancellationToken).ConfigureAwait(false);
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

        string? envKey = Environment.GetEnvironmentVariable("GROQ_API_KEY");
        return string.IsNullOrWhiteSpace(envKey) ? null : envKey.Trim();
    }

    /// <inheritdoc />
    public async Task<bool> HasGroqApiKeyAsync(CancellationToken cancellationToken = default) =>
        !string.IsNullOrWhiteSpace(await GetGroqApiKeyAsync(cancellationToken).ConfigureAwait(false));
}
