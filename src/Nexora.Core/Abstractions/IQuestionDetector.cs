namespace Nexora.Core.Abstractions;

/// <summary>
/// Result of evaluating a transcript utterance to see if it asks an interview question.
/// </summary>
public sealed record QuestionDetectionResult(
    bool IsQuestion,
    string QuestionText,
    double Confidence);

/// <summary>
/// Detects candidate-facing interview questions from transcript utterances.
/// </summary>
public interface IQuestionDetector
{
    QuestionDetectionResult Detect(string transcriptText);
}
