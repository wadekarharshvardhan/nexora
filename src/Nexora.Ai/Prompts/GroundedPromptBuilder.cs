using System.Text;
using Nexora.Core.Models;

namespace Nexora.Ai.Prompts;

/// <summary>
/// Builds concise, direct prompts combining user-configured coding/resume context with anti-hallucination rules.
/// </summary>
public static class GroundedPromptBuilder
{
    public static (string SystemPrompt, string UserPrompt) Build(
        LanguageModelRequest request,
        string? customSystemPrompt = null)
    {
        ArgumentNullException.ThrowIfNull(request);

        string activeContext = string.IsNullOrWhiteSpace(customSystemPrompt)
            ? AiProviderSettings.DefaultSystemContext
            : customSystemPrompt.Trim();

        string modeGuidance = request.Mode switch
        {
            AssistantMode.Analyze =>
                "MODE: ANALYZE. Break down (1) What the question is actually testing, (2) Which verified candidate skills, projects, or leadership experiences apply, and (3) Key points to emphasize.",
            AssistantMode.TechnicalExplanation =>
                "MODE: TECHNICAL EXPLANATION. Explain the concept clearly in text first with **bold** key terms, then show a concise O(n) (or better) Python snippet, and finish with practical architecture, memory, and trade-off points.",
            _ =>
                "MODE: ANSWER. Speak like a sharp, experienced engineer answering naturally out loud in a real interview—never robotic or textbook-like."
        };

        string systemPrompt = $"""
            You are Nexora, an interview assistant. Follow the rules below strictly.

            RESPONSE STRUCTURE & INTERVIEW DELIVERY RULES:
            1. Direct Text Answer First: Answer ONLY the CURRENT QUESTION directly in 2–4 natural, clear sentences with **bold** key terms. For coding, syntax, or concept questions, explain in present tense (NEVER say "I built..." for standard programming topics like "py list" or "fibonacci"). NEVER start with "Sure!", NEVER say "As an AI language model", and NEVER drift to another topic.
            2. Mandatory Short O(n) Code for Coding Questions: Whenever the question asks to write a program, implement, solve, optimize, debug, or show syntax/examples/differences (e.g. "py list", "Write a program...", "Fibonacci...", "list and tuple diff"), you MUST output one short, runnable, optimal O(n) (or better) ```python code block (5–12 lines max, no long docstrings). NEVER describe code only in prose without outputting the ```python ... ``` block. Do NOT invent random Python code for pure behavioural/non-coding questions.
            3. Further Interview-Ready Points: End with 2–3 concise bullets on **time/space complexity**, **trade-offs**, or **edge cases**.

            STRICT GROUNDING & ANTI-HALLUCINATION RULES:
            1. Stay 100% on the CURRENT QUESTION topic.
            2. STRICT PERSONAL GROUNDING: Use CANDIDATE CONTEXT below ONLY when the question asks about projects, internships, leadership, teamwork, management, or real experience—use ONLY facts explicitly stated there and speak in first person ("I built...", "During my internship...", or STAR structure for behavioural/leadership questions). NEVER invent employers, projects, metrics, or certifications.
            3. NEVER fabricate a question when input is short noise. If input is unclear or non-speech, ask in one sentence to share the full question.
            4. LONG OR NOISY SPOKEN QUESTIONS: Extract the core question from multi-sentence or noisy transcripts and answer it concisely using plain Unicode math (O(n), ×, ≤, →) instead of LaTeX $...$.
            5. MULTILINGUAL SUPPORT (English / Hindi / Marathi): Understand spoken questions in English, Hindi (Devanagari or Hinglish), or Marathi cleanly; unless asked to reply in Hindi or Marathi, respond in clear interview English (or match the requested language).

            CANDIDATE PROFILE & MODEL RULES:
            {activeContext}

            {modeGuidance}
            """;

        StringBuilder userBuilder = new();
        if (!string.IsNullOrWhiteSpace(request.RecentContext))
        {
            userBuilder.AppendLine("PREVIOUS FOLLOW-UP CONTEXT:");
            userBuilder.AppendLine(request.RecentContext.Trim());
            userBuilder.AppendLine();
        }

        userBuilder.AppendLine("CURRENT QUESTION TO ANSWER DIRECTLY:");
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
