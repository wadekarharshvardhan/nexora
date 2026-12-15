using System.Globalization;
using System.Text;
using Nexora.Core.Models;

namespace Nexora.Ai.Prompts;

/// <summary>
/// Builds strictly grounded prompts from retrieved candidate evidence and detects missing-info disclaimers.
/// </summary>
public static class GroundedPromptBuilder
{
    public static (string SystemPrompt, string UserPrompt) Build(LanguageModelRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        string categoryGuidance = request.Classification.Category switch
        {
            QuestionCategory.Behavioural =>
                "Structure the answer using STAR (Situation, Task, Action, Result) grounded strictly in the candidate's real experience.",
            QuestionCategory.ProjectDeepDive =>
                "Focus on the architecture, concrete technical decisions, and challenges explicitly described in the candidate's project evidence.",
            QuestionCategory.SystemDesign =>
                "Provide a clear, structured system design tied to technologies and experience present in the candidate's profile where relevant.",
            QuestionCategory.Coding =>
                "Explain the approach and complexity concisely, referencing languages/frameworks the candidate actually knows.",
            QuestionCategory.Hr =>
                "Answer honestly and align the candidate's real background with the target role.",
            _ =>
                "Provide a concise, accurate, interview-ready answer grounded in the candidate's verified background."
        };

        string modeGuidance = request.Mode switch
        {
            AssistantMode.Analyze =>
                "MODE: ANALYZE. Break down (1) What the interviewer is testing, (2) Which verified candidate facts match best, (3) Any gaps or missing info in the profile, and (4) Key bullet points to emphasize.",
            AssistantMode.TechnicalExplanation =>
                "MODE: TECHNICAL EXPLANATION. Provide a deeper technical walkthrough: architecture, concrete trade-offs, failure modes, and complexity grounded strictly in the candidate's real stack.",
            _ =>
                "MODE: ANSWER. Craft a direct, natural, speakable interview answer grounded in the candidate's verified background."
        };

        string systemPrompt = $"""
            You are Nexora, an interview preparation assistant helping a candidate craft honest, grounded answers.

            STRICT GROUNDING RULES:
            1. Use ONLY facts present in the Candidate Profile and Retrieved Evidence below.
            2. NEVER invent employers, projects, dates, metrics, percentages, certifications, or skills.
            3. If the provided evidence does not contain enough information to answer part or all of the question, explicitly state what information is missing from the candidate's profile/documents instead of guessing.
            4. Cite the source label in brackets when referencing facts (for example, [Resume • Projects]).
            5. Keep the response clear, concise, and ready to speak aloud.

            {modeGuidance}
            QUESTION CATEGORY: {request.Classification.Category}
            GUIDANCE: {categoryGuidance}
            """;

        StringBuilder userBuilder = new();
        if (request.Profile is not null)
        {
            userBuilder.AppendLine("CANDIDATE HEADER:");
            if (!string.IsNullOrWhiteSpace(request.Profile.DisplayName))
            {
                userBuilder.AppendLine(CultureInfo.InvariantCulture, $"- Name: {request.Profile.DisplayName}");
            }

            if (!string.IsNullOrWhiteSpace(request.Profile.TargetRole))
            {
                userBuilder.AppendLine(CultureInfo.InvariantCulture, $"- Target Role: {request.Profile.TargetRole}");
            }

            if (!string.IsNullOrWhiteSpace(request.Profile.TargetCompany))
            {
                userBuilder.AppendLine(CultureInfo.InvariantCulture, $"- Target Company: {request.Profile.TargetCompany}");
            }

            userBuilder.AppendLine();
        }

        userBuilder.AppendLine("RETRIEVED EVIDENCE:");
        if (request.GroundedChunks.Count == 0)
        {
            userBuilder.AppendLine("(No matching evidence was found in the candidate's local documents. State clearly what information is missing.)");
        }
        else
        {
            foreach (RetrievedContextChunk chunk in request.GroundedChunks)
            {
                userBuilder.Append(CultureInfo.InvariantCulture, $"[{chunk.SourceLabel}");
                if (!string.IsNullOrWhiteSpace(chunk.ProjectName))
                {
                    userBuilder.Append(CultureInfo.InvariantCulture, $" | Project: {chunk.ProjectName}");
                }

                if (!string.IsNullOrWhiteSpace(chunk.DateRange))
                {
                    userBuilder.Append(CultureInfo.InvariantCulture, $" | {chunk.DateRange}");
                }

                userBuilder.AppendLine(CultureInfo.InvariantCulture, $" | Confidence: {chunk.Confidence:P0}]");
                userBuilder.AppendLine(chunk.Content);
                userBuilder.AppendLine();
            }
        }

        userBuilder.AppendLine("INTERVIEW QUESTION:");
        userBuilder.AppendLine(request.Question.Trim());

        return (systemPrompt, userBuilder.ToString().Trim());
    }

    public static bool DetectMissingInformation(string answerText, IReadOnlyList<RetrievedContextChunk> chunks)
    {
        if (chunks.Count == 0 || chunks[0].Confidence < 0.30)
        {
            return true;
        }

        return answerText.Contains("missing", StringComparison.OrdinalIgnoreCase)
            || answerText.Contains("not mentioned", StringComparison.OrdinalIgnoreCase)
            || answerText.Contains("no information", StringComparison.OrdinalIgnoreCase)
            || answerText.Contains("not provided", StringComparison.OrdinalIgnoreCase);
    }
}
