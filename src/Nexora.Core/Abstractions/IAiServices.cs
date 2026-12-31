using Nexora.Core.Models;

namespace Nexora.Core.Abstractions;

/// <summary>
/// Generates strictly grounded interview answers from a local or user-approved language model.
/// </summary>
public interface ILanguageModel
{
    IAsyncEnumerable<string> StreamAnswerAsync(
        LanguageModelRequest request,
        CancellationToken cancellationToken = default);

    Task<LanguageModelResponse> GenerateAnswerAsync(
        LanguageModelRequest request,
        CancellationToken cancellationToken = default);
}

/// <summary>
/// Encrypts and decrypts user-supplied secrets (such as an optional Groq API key) for local storage.
/// </summary>
public interface ISecretProtector
{
    string Protect(string plaintext);
    string Unprotect(string protectedPayload);
}

/// <summary>
/// Manages persisted AI provider settings and encrypted optional API keys.
/// </summary>
public interface IAiSettingsService
{
    Task<AiProviderSettings> GetSettingsAsync(CancellationToken cancellationToken = default);
    Task SaveSettingsAsync(AiProviderSettings settings, CancellationToken cancellationToken = default);

    Task SaveGroqApiKeyAsync(string? apiKey, CancellationToken cancellationToken = default);
    Task<string?> GetGroqApiKeyAsync(CancellationToken cancellationToken = default);
    Task<bool> HasGroqApiKeyAsync(CancellationToken cancellationToken = default);

    Task SaveOpenRouterApiKeyAsync(string? apiKey, CancellationToken cancellationToken = default);
    Task<string?> GetOpenRouterApiKeyAsync(CancellationToken cancellationToken = default);
    Task<bool> HasOpenRouterApiKeyAsync(CancellationToken cancellationToken = default);

    Task SaveG4fApiKeyAsync(string? apiKey, CancellationToken cancellationToken = default);
    Task<string?> GetG4fApiKeyAsync(CancellationToken cancellationToken = default);
    Task<bool> HasG4fApiKeyAsync(CancellationToken cancellationToken = default);
}
