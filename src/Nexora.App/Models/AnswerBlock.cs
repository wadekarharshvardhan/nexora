namespace Nexora.App.Models;

/// <summary>
/// Categorizes a parsed block within a streamed assistant response for tailored typography.
/// </summary>
public enum AnswerBlockKind
{
    Paragraph,
    Heading,
    BulletItem,
    CodeBlock,
    Table
}

/// <summary>
/// Represents one row of cells inside a parsed Markdown table block.
/// </summary>
public sealed record AnswerTableRow(
    bool IsHeader,
    IReadOnlyList<string> Cells);

/// <summary>
/// Represents an inline formatted span inside a prose or bullet block.
/// </summary>
public sealed record TextRun(
    string Text,
    bool IsBold = false,
    bool IsCode = false);

/// <summary>
/// Represents a styled segment (heading, bullet, paragraph, table, or fenced code block) in an answer.
/// </summary>
public sealed record AnswerBlock(
    AnswerBlockKind Kind,
    string Language,
    string Content,
    IReadOnlyList<AnswerTableRow>? Rows = null,
    IReadOnlyList<TextRun>? Inlines = null)
{
    public bool IsCodeBlock => Kind == AnswerBlockKind.CodeBlock;
    public bool IsTable => Kind == AnswerBlockKind.Table;
}
