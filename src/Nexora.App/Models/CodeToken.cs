namespace Nexora.App.Models;

/// <summary>
/// Syntax highlighting categories used to colorize code blocks across themes.
/// </summary>
public enum CodeTokenKind
{
    Plain,
    Comment,
    Keyword,
    StringLiteral,
    Number,
    Function,
    TypeOrBuiltin
}

/// <summary>
/// Represents a single syntax-highlighted slice of code.
/// </summary>
public sealed record CodeToken(string Text, CodeTokenKind Kind);
