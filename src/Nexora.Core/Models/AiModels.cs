namespace Nexora.Core.Models;

/// <summary>
/// Selects which language model backend generates interview answers.
/// </summary>
public enum LlmProviderKind
{
    /// <summary>
    /// Local-first Ollama server (default, no API key or internet required).
    /// </summary>
    Ollama = 0,

    /// <summary>
    /// Direct Groq OpenAI-compatible API (no local Ollama required; requires user API key and explicit cloud opt-in).
    /// </summary>
    Groq = 1
}

/// <summary>
/// Persisted configuration for local and optional direct cloud language model providers.
/// </summary>
public sealed record AiProviderSettings(
    LlmProviderKind ActiveProvider = LlmProviderKind.Ollama,
    string OllamaBaseUrl = "http://localhost:11434",
    string OllamaModel = "llama3.2",
    string GroqBaseUrl = "https://api.groq.com/openai/v1",
    string GroqModel = "llama-3.3-70b-versatile",
    bool AllowCloudInference = false);

/// <summary>
/// Request payload for generating a strictly grounded interview answer.
/// </summary>
public sealed record LanguageModelRequest(
    string Question,
    QuestionClassification Classification,
    IReadOnlyList<RetrievedContextChunk> GroundedChunks,
    CandidateProfile? Profile = null);

/// <summary>
/// Completed language model answer with grounding metadata.
/// </summary>
public sealed record LanguageModelResponse(
    string AnswerText,
    string ModelName,
    LlmProviderKind Provider,
    IReadOnlyList<Guid> CitedChunkIds,
    bool HasMissingInformation);
