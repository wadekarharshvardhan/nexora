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
    Groq = 1,

    /// <summary>
    /// Direct OpenRouter API (e.g. liquid/lfm-3-1.7b:free; requires user API key and explicit cloud opt-in).
    /// </summary>
    OpenRouter = 2
}

/// <summary>
/// Persisted configuration for local and optional direct cloud language model providers.
/// </summary>
public sealed record AiProviderSettings(
    LlmProviderKind ActiveProvider = LlmProviderKind.OpenRouter,
    string OllamaBaseUrl = "http://localhost:11434",
    string OllamaModel = "qwen3.5:4b",
    string GroqBaseUrl = "https://api.groq.com/openai/v1",
    string GroqModel = "llama-3.3-70b-versatile",
    bool AllowCloudInference = false,
    string OpenRouterBaseUrl = "https://openrouter.ai/api/v1",
    string OpenRouterModel = "liquid/lfm-3-1.7b:free",
    string? CustomSystemPrompt = null)
{
    public const string DefaultSystemContext =
        "Always give concise, clear explanations and write code in Python by default (use another programming language only when necessary or explicitly requested). Prefer O(n) linear or better time complexity whenever achievable, and keep code short, logically sound, and authentic.";
}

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
