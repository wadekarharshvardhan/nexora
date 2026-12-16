namespace Nexora.App.Models;

/// <summary>
/// Categorizes a parsed block within a streamed assistant response for tailored typography.
/// </summary>
public enum AnswerBlockKind
{
    Paragraph,
    Heading,
    BulletItem,
    CodeBlock
}

/// <summary>
/// Represents a styled segment (heading, bullet, paragraph, or fenced code block) in an answer.
/// </summary>
public sealed record AnswerBlock(
    AnswerBlockKind Kind,
    string Language,
    string Content)
{
    public bool IsCodeBlock => Kind == AnswerBlockKind.CodeBlock;
}
