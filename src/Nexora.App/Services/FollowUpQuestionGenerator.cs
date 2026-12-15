using Nexora.Core.Models;

namespace Nexora.App.Services;

/// <summary>
/// Suggests anticipated follow-up interview questions grounded in retrieved evidence and question category.
/// </summary>
public static class FollowUpQuestionGenerator
{
    public static IReadOnlyList<string> Generate(
        QuestionClassification classification,
        IReadOnlyList<RetrievedContextChunk> evidenceChunks)
    {
        ArgumentNullException.ThrowIfNull(classification);
        ArgumentNullException.ThrowIfNull(evidenceChunks);

        List<string> suggestions = [];
        string? topProject = evidenceChunks
            .Select(c => c.ProjectName)
            .FirstOrDefault(p => !string.IsNullOrWhiteSpace(p));

        if (!string.IsNullOrWhiteSpace(topProject))
        {
            suggestions.Add($"What was the hardest technical trade-off you made in {topProject}?");
            suggestions.Add($"How did you measure or verify correctness in {topProject}?");
        }

        switch (classification.Category)
        {
            case QuestionCategory.ProjectDeepDive:
                suggestions.Add("If you rebuilt this component from scratch today, what would you simplify?");
                break;
            case QuestionCategory.SystemDesign:
                suggestions.Add("Where is the primary bottleneck under 10x traffic, and how would you mitigate it?");
                suggestions.Add("How do you handle partial failures or backpressure safely?");
                break;
            case QuestionCategory.Behavioural:
                suggestions.Add("What concrete feedback or outcome changed how you approached similar situations later?");
                break;
            case QuestionCategory.Coding:
                suggestions.Add("Can you walk through edge cases and optimize space complexity further?");
                break;
            case QuestionCategory.Hr:
                suggestions.Add("What kind of team structure and engineering culture helps you do your best work?");
                break;
            default:
                suggestions.Add("Can you share a concrete example from your recent work that illustrates this?");
                break;
        }

        return [.. suggestions.Distinct(StringComparer.Ordinal).Take(4)];
    }
}
