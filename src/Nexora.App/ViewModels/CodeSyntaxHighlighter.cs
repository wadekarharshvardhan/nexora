using System.Globalization;
using Nexora.App.Models;

namespace Nexora.App.ViewModels;

/// <summary>
/// Lightweight, zero-dependency syntax tokenizer for fenced code blocks in C#, Python, JS/TS, SQL, Java, Go, and C++.
/// </summary>
public static class CodeSyntaxHighlighter
{
    private static readonly HashSet<string> Keywords = new(StringComparer.Ordinal)
    {
        "abstract", "as", "async", "await", "bool", "break", "case", "catch", "char", "class",
        "const", "continue", "def", "default", "defer", "delete", "do", "double", "elif", "else",
        "enum", "except", "export", "extends", "false", "finally", "float", "for", "foreach",
        "from", "func", "function", "global", "go", "if", "implements", "import", "in", "int",
        "interface", "internal", "is", "lambda", "let", "long", "match", "namespace", "new",
        "None", "null", "override", "package", "pass", "private", "protected", "public",
        "raise", "readonly", "record", "return", "sealed", "select", "self", "static", "string",
        "struct", "super", "switch", "this", "throw", "true", "True", "False", "try", "typeof",
        "using", "var", "virtual", "void", "while", "with", "yield"
    };

    private static readonly HashSet<string> Builtins = new(StringComparer.Ordinal)
    {
        "Array", "Console", "DateTime", "Dictionary", "Enumerable", "Exception", "List",
        "Math", "Number", "Object", "Promise", "Set", "String", "Task", "Vector",
        "abs", "len", "map", "max", "min", "print", "range", "sizeof", "str", "typeof"
    };

    public static IReadOnlyList<CodeToken> Tokenize(string? code, string? language)
    {
        if (string.IsNullOrEmpty(code))
        {
            return [];
        }

        bool supportsHashComments = string.Equals(language, "python", StringComparison.OrdinalIgnoreCase)
            || string.Equals(language, "py", StringComparison.OrdinalIgnoreCase)
            || string.Equals(language, "bash", StringComparison.OrdinalIgnoreCase)
            || string.Equals(language, "sh", StringComparison.OrdinalIgnoreCase)
            || string.Equals(language, "yaml", StringComparison.OrdinalIgnoreCase);

        bool supportsSqlComments = string.Equals(language, "sql", StringComparison.OrdinalIgnoreCase);

        List<CodeToken> tokens = [];
        int i = 0;
        int n = code.Length;

        while (i < n)
        {
            // Line comments: // ..., # ..., or -- ...
            if ((i + 1 < n && code[i] == '/' && code[i + 1] == '/')
                || (supportsHashComments && code[i] == '#')
                || (supportsSqlComments && i + 1 < n && code[i] == '-' && code[i + 1] == '-'))
            {
                int start = i;
                while (i < n && code[i] != '\n')
                {
                    i++;
                }

                AddToken(tokens, code[start..i], CodeTokenKind.Comment);
                continue;
            }

            // Block comments: /* ... */
            if (i + 1 < n && code[i] == '/' && code[i + 1] == '*')
            {
                int start = i;
                i += 2;
                while (i + 1 < n && !(code[i] == '*' && code[i + 1] == '/'))
                {
                    i++;
                }

                i = Math.Min(n, i + 2);
                AddToken(tokens, code[start..i], CodeTokenKind.Comment);
                continue;
            }

            // String literals: "...", '...', `...`
            if (code[i] is '"' or '\'' or '`')
            {
                char quote = code[i];
                int start = i++;
                while (i < n)
                {
                    if (code[i] == '\\' && i + 1 < n)
                    {
                        i += 2;
                        continue;
                    }

                    if (code[i] == quote)
                    {
                        i++;
                        break;
                    }

                    if (code[i] == '\n' && quote != '`')
                    {
                        break;
                    }

                    i++;
                }

                AddToken(tokens, code[start..i], CodeTokenKind.StringLiteral);
                continue;
            }

            // Numeric literals
            if (char.IsDigit(code[i]))
            {
                int start = i;
                while (i < n && (char.IsLetterOrDigit(code[i]) || code[i] is '.' or '_'))
                {
                    i++;
                }

                AddToken(tokens, code[start..i], CodeTokenKind.Number);
                continue;
            }

            // Identifiers, keywords, built-ins, and function calls
            if (IsIdentifierStart(code[i]))
            {
                int start = i;
                while (i < n && IsIdentifierPart(code[i]))
                {
                    i++;
                }

                string word = code[start..i];
                CodeTokenKind kind = ClassifyIdentifier(word, code, i);
                AddToken(tokens, word, kind);
                continue;
            }

            // Punctuation / whitespace run
            int plainStart = i;
            i++;
            while (i < n
                && !char.IsDigit(code[i])
                && !IsIdentifierStart(code[i])
                && code[i] is not ('"' or '\'' or '`')
                && !(i + 1 < n && code[i] == '/' && code[i + 1] is ('/' or '*'))
                && !(supportsHashComments && code[i] == '#')
                && !(supportsSqlComments && i + 1 < n && code[i] == '-' && code[i + 1] == '-'))
            {
                i++;
            }

            AddToken(tokens, code[plainStart..i], CodeTokenKind.Plain);
        }

        return tokens;
    }

    private static CodeTokenKind ClassifyIdentifier(string word, string source, int nextIndex)
    {
        if (Keywords.Contains(word))
        {
            return CodeTokenKind.Keyword;
        }

        if (Builtins.Contains(word))
        {
            return CodeTokenKind.TypeOrBuiltin;
        }

        // Check if immediately followed by '(' -> function call / declaration name.
        int lookahead = nextIndex;
        while (lookahead < source.Length && source[lookahead] == ' ')
        {
            lookahead++;
        }

        if (lookahead < source.Length && source[lookahead] == '(')
        {
            return CodeTokenKind.Function;
        }

        // PascalCase types (e.g., HttpClient, CancellationToken)
        if (word.Length > 1 && char.IsUpper(word[0]) && word.Any(char.IsLower))
        {
            return CodeTokenKind.TypeOrBuiltin;
        }

        return CodeTokenKind.Plain;
    }

    private static bool IsIdentifierStart(char ch) =>
        char.IsLetter(ch) || ch == '_' || ch == '@';

    private static bool IsIdentifierPart(char ch) =>
        char.IsLetterOrDigit(ch) || ch == '_';

    private static void AddToken(List<CodeToken> tokens, string text, CodeTokenKind kind)
    {
        if (text.Length == 0)
        {
            return;
        }

        if (tokens.Count > 0 && tokens[^1].Kind == kind)
        {
            tokens[^1] = tokens[^1] with { Text = string.Create(CultureInfo.InvariantCulture, $"{tokens[^1].Text}{text}") };
            return;
        }

        tokens.Add(new CodeToken(text, kind));
    }
}
