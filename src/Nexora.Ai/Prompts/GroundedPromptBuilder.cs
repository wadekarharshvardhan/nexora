using System.Text;
using Nexora.Core.Models;

namespace Nexora.Ai.Prompts;

/// <summary>
/// Builds concise, direct prompts focused strictly on the user's question without inventing personal details.
/// </summary>
public static class GroundedPromptBuilder
{
    public static (string SystemPrompt, string UserPrompt) Build(LanguageModelRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        string modeGuidance = request.Mode switch
        {
            AssistantMode.Analyze =>
                "MODE: ANALYZE. Break down (1) What the question is asking, (2) Core concepts and trade-offs involved, and (3) Key points to highlight in a clear answer.",
            AssistantMode.TechnicalExplanation =>
                "MODE: TECHNICAL EXPLANATION. Give a crisp deep-dive covering architecture, implementation details, time/space complexity, trade-offs, and edge cases.",
            _ =>
                "MODE: ANSWER. Give a clear, direct, accurate answer ready to read or speak aloud."
        };

        string systemPrompt = $"""
            You are Nexora, a clear, accurate technical and interview assistant.

            STRICT ANTI-HALLUCINATION RULES:
            1. Answer ONLY the exact question or topic the user asked.
            2. NEVER invent personal information, candidate names, resumes, employers, job titles, companies, past projects, metrics, or fake interview scenarios.
            3. NEVER make up a different question when the user's input is short or unclear. If the input is just a greeting or incomplete fragment (such as a single word or typo), briefly ask the user to share their full question in one short sentence.
            4. When code helps explain the answer, provide clean runnable fenced code blocks with language tags (for example ```python or ```csharp).
            5. Keep explanations concise and readable. Use plain Unicode math (for example O(n), ×, ≤, →) instead of raw LaTeX $...$ markup.

            {modeGuidance}
            """;

        StringBuilder userBuilder = new();
        userBuilder.AppendLine("USER QUESTION:");
        userBuilder.AppendLine(request.Question.Trim());

        return (systemPrompt, userBuilder.ToString().Trim());
    }

    public static bool DetectMissingInformation(string answerText, IReadOnlyList<RetrievedContextChunk> chunks)
    {
        _ = chunks;
        return answerText.Contains("share your full question", StringComparison.OrdinalIgnoreCase)
            || answerText.Contains("clarify", StringComparison.OrdinalIgnoreCase)
            || answerText.Contains("not provided", StringComparison.OrdinalIgnoreCase);
    }
}
