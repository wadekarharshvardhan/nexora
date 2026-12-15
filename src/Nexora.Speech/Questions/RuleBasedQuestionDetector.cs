using Nexora.Core.Abstractions;

namespace Nexora.Speech.Questions;

/// <summary>
/// Rule-based detector identifying interview questions from transcribed speech.
/// </summary>
public sealed class RuleBasedQuestionDetector : IQuestionDetector
{
    private static readonly string[] QuestionStarters =
    [
        "tell me",
        "walk me through",
        "can you explain",
        "could you explain",
        "would you explain",
        "describe a time",
        "describe how",
        "how would you",
        "how do you",
        "how did you",
        "what is",
        "what are",
        "what was",
        "why did you",
        "why do you",
        "explain ",
        "compare ",
        "when have you"
    ];

    /// <inheritdoc />
    public QuestionDetectionResult Detect(string transcriptText)
    {
        if (string.IsNullOrWhiteSpace(transcriptText))
        {
            return new QuestionDetectionResult(false, string.Empty, 0.0);
        }

        string trimmed = transcriptText.Trim();
        if (trimmed.Length < 8)
        {
            return new QuestionDetectionResult(false, string.Empty, 0.0);
        }

        if (trimmed.EndsWith('?'))
        {
            return new QuestionDetectionResult(true, trimmed, 0.95);
        }

        string lower = trimmed.ToLowerInvariant();
        if (QuestionStarters.Any(prefix => lower.StartsWith(prefix, StringComparison.Ordinal)))
        {
            return new QuestionDetectionResult(true, trimmed, 0.80);
        }

        if (lower.Contains('?', StringComparison.Ordinal))
        {
            return new QuestionDetectionResult(true, trimmed, 0.85);
        }

        return new QuestionDetectionResult(false, string.Empty, 0.15);
    }
}
