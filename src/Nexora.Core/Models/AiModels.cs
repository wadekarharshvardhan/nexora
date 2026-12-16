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
    string OllamaModel = "qwen3.5:4b",
    string GroqBaseUrl = "https://api.groq.com/openai/v1",
    string GroqModel = "llama-3.3-70b-versatile",
    bool AllowCloudInference = false);

/// <summary>
/// Controls how the central Assistant panel frames responses.
/// </summary>
public enum AssistantMode
{
    /// <summary>
    /// Generates a direct, speakable interview answer grounded in candidate evidence.
    /// </summary>
    Answer = 0,

    /// <summary>
    /// Analyzes what the question tests, matching strengths, gaps, and talking points.
    /// </summary>
    Analyze = 1,

    /// <summary>
    /// Provides a deeper technical breakdown (architecture, trade-offs, and implementation details).
    /// </summary>
    TechnicalExplanation = 2
}

/// <summary>
/// Request payload for generating a strictly grounded interview answer.
/// </summary>
public sealed record LanguageModelRequest(
    string Question,
    QuestionClassification Classification,
    IReadOnlyList<RetrievedContextChunk> GroundedChunks,
    CandidateProfile? Profile = null,
    AssistantMode Mode = AssistantMode.Answer);

/// <summary>
/// Completed language model answer with grounding metadata.
/// </summary>
public sealed record LanguageModelResponse(
    string AnswerText,
    string ModelName,
    LlmProviderKind Provider,
    IReadOnlyList<Guid> CitedChunkIds,
    bool HasMissingInformation);
