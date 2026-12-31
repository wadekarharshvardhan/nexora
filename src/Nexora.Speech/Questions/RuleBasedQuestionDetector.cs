using Nexora.Core.Abstractions;

namespace Nexora.Speech.Questions;

/// <summary>
/// Rule-based detector identifying interview questions from transcribed speech.
/// </summary>
public sealed class RuleBasedQuestionDetector : IQuestionDetector
{
    private static readonly string[] ConversationalTagEndings =
    [
        " right?",
        ", right?",
        " okay?",
        ", okay?",
        " ok?",
        ", ok?",
        " correct?",
        ", correct?",
        " yes?",
        ", yes?",
        " no?",
        ", no?",
        " isn't it?",
        ", isn't it?"
    ];

    private static readonly string[] QuestionStarters =
    [
        "tell me",
        "walk me through",
        "can you",
        "could you",
        "would you",
        "do you",
        "did you",
        "have you",
        "are you",
        "will you",
        "describe a time",
        "describe ",
        "how would",
        "how do",
        "how did",
        "how does",
        "how is",
        "how are",
        "how can",
        "how to",
        "what is",
        "what's",
        "what are",
        "what was",
        "what were",
        "what does",
        "what do",
        "which ",
        "why did",
        "why do",
        "why does",
        "why is",
        "explain ",
        "define ",
        "compare ",
        "write ",
        "implement ",
        "solve ",
        "when have you",
        "difference between",
        // Hindi (Devanagari + Romanized Hinglish)
        "क्या ",
        "कैसे ",
        "क्यों ",
        "कब ",
        "कहाँ ",
        "कौन ",
        "किस ",
        "कितने ",
        "कितना ",
        "बताइए",
        "बताओ",
        "समझाइए",
        "समझाओ",
        "लिखिए",
        "kya ",
        "kaise ",
        "kyu ",
        "kyun ",
        "batao ",
        "bataiye ",
        "samjhao ",
        "samjhaiye ",
        // Marathi (Devanagari + Romanized)
        "काय ",
        "कसे ",
        "कसा ",
        "कशी ",
        "का ",
        "केव्हा ",
        "कुठे ",
        "कोण",
        "सांगा",
        "स्पष्ट करा",
        "लिहा",
        "kay ",
        "kasa ",
        "kase ",
        "sanga "
    ];

    private static readonly string[] HindiMarathiQuestionContains =
    [
        "क्या ",
        " क्या",
        "कैसे",
        "क्यों",
        "काय ",
        " काय",
        "कसे",
        "फरक",
        "बताइए",
        "समझाइए",
        "सांगा",
        "स्पष्ट करा"
    ];

    /// <inheritdoc />
    public QuestionDetectionResult Detect(string transcriptText)
    {
        if (string.IsNullOrWhiteSpace(transcriptText))
        {
            return new QuestionDetectionResult(false, string.Empty, 0.0);
        }

        string trimmed = transcriptText.Trim();
        int wordCount = trimmed.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length;
        if (trimmed.Length < 10 || wordCount < 2)
        {
            return new QuestionDetectionResult(false, string.Empty, 0.0);
        }

        string lower = trimmed.ToLowerInvariant();
        if (wordCount >= 3 && QuestionStarters.Any(prefix => lower.StartsWith(prefix, StringComparison.Ordinal)))
        {
            return new QuestionDetectionResult(true, trimmed, 0.80);
        }

        if (wordCount >= 3 && HindiMarathiQuestionContains.Any(token => lower.Contains(token, StringComparison.Ordinal)))
        {
            return new QuestionDetectionResult(true, trimmed, 0.78);
        }

        if (trimmed.EndsWith('?') || trimmed.EndsWith('？'))
        {
            if (ConversationalTagEndings.Any(tag => lower.EndsWith(tag, StringComparison.Ordinal)))
            {
                return new QuestionDetectionResult(false, string.Empty, 0.15);
            }

            return new QuestionDetectionResult(true, trimmed, 0.95);
        }

        if (lower.Contains('?', StringComparison.Ordinal) || lower.Contains('？', StringComparison.Ordinal))
        {
            return new QuestionDetectionResult(true, trimmed, 0.85);
        }

        return new QuestionDetectionResult(false, string.Empty, 0.15);
    }
}
