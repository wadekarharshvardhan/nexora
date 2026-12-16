using System.Text;
using System.Text.RegularExpressions;
using Nexora.App.Models;

namespace Nexora.App.ViewModels;

/// <summary>
/// Splits streamed assistant responses into headings, readable paragraphs, bullets, and fenced code blocks.
/// </summary>
public static partial class FormattedAnswerParser
{
    public static IReadOnlyList<AnswerBlock> Parse(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return [];
        }

        List<AnswerBlock> blocks = [];
        StringBuilder proseBuffer = new();
        StringBuilder codeBuffer = new();
        bool inCodeFence = false;
        string codeLanguage = string.Empty;

        string normalized = text.Replace("\r\n", "\n", StringComparison.Ordinal);
        string[] lines = normalized.Split('\n');

        foreach (string line in lines)
        {
            string trimmedStart = line.TrimStart();
            if (trimmedStart.StartsWith("```", StringComparison.Ordinal))
            {
                if (!inCodeFence)
                {
                    FlushProse(proseBuffer, blocks);
                    inCodeFence = true;
                    codeLanguage = trimmedStart[3..].Trim();
                }
                else
                {
                    FlushCode(codeBuffer, codeLanguage, blocks);
                    inCodeFence = false;
                    codeLanguage = string.Empty;
                }

                continue;
            }

            if (inCodeFence)
            {
                if (codeBuffer.Length > 0)
                {
                    codeBuffer.AppendLine();
                }

                codeBuffer.Append(line);
                continue;
            }

            string trimmed = line.Trim();
            if (trimmed.Length == 0)
            {
                FlushProse(proseBuffer, blocks);
                continue;
            }

            if (TryExtractHeading(trimmed, out string headingText))
            {
                FlushProse(proseBuffer, blocks);
                blocks.Add(new AnswerBlock(AnswerBlockKind.Heading, string.Empty, FormatReadableProse(headingText)));
                continue;
            }

            if (TryFormatBulletLine(trimmed, out string bulletText))
            {
                FlushProse(proseBuffer, blocks);
                blocks.Add(new AnswerBlock(AnswerBlockKind.BulletItem, string.Empty, FormatReadableProse(bulletText)));
                continue;
            }

            if (proseBuffer.Length > 0)
            {
                proseBuffer.Append(' ');
            }

            proseBuffer.Append(FormatReadableProse(trimmed));
        }

        if (inCodeFence)
        {
            FlushCode(codeBuffer, codeLanguage, blocks);
        }
        else
        {
            FlushProse(proseBuffer, blocks);
        }

        return blocks;
    }

    internal static string FormatReadableProse(string raw)
    {
        if (string.IsNullOrEmpty(raw))
        {
            return string.Empty;
        }

        string text = raw
            .Replace("**", string.Empty, StringComparison.Ordinal)
            .Replace("__", string.Empty, StringComparison.Ordinal)
            .Replace("`", string.Empty, StringComparison.Ordinal);

        text = MathFractionRegex().Replace(text, "$1/$2");
        text = MathSqrtRegex().Replace(text, "√($1)");
        text = MathCommandRegex().Replace(text, match => match.Value switch
        {
            @"\times" => "×",
            @"\cdot" => "·",
            @"\div" => "÷",
            @"\leq" or @"\le" => "≤",
            @"\geq" or @"\ge" => "≥",
            @"\neq" or @"\ne" => "≠",
            @"\approx" => "≈",
            @"\rightarrow" or @"\to" => "→",
            @"\leftarrow" => "←",
            @"\infty" => "∞",
            @"\pm" => "±",
            _ => match.Value
        });

        text = InlineLatexDollarRegex().Replace(text, "$1");
        text = text
            .Replace(@"\[", string.Empty, StringComparison.Ordinal)
            .Replace(@"\]", string.Empty, StringComparison.Ordinal)
            .Replace(@"\(", string.Empty, StringComparison.Ordinal)
            .Replace(@"\)", string.Empty, StringComparison.Ordinal);

        return MultiSpaceRegex().Replace(text, " ").Trim();
    }

    private static bool TryExtractHeading(string trimmed, out string headingText)
    {
        int hashes = 0;
        while (hashes < trimmed.Length && hashes < 6 && trimmed[hashes] == '#')
        {
            hashes++;
        }

        if (hashes > 0 && hashes < trimmed.Length && trimmed[hashes] == ' ')
        {
            headingText = trimmed[(hashes + 1)..].Trim();
            return headingText.Length > 0;
        }

        headingText = string.Empty;
        return false;
    }

    private static bool TryFormatBulletLine(string trimmed, out string bulletText)
    {
        if ((trimmed.StartsWith("- ", StringComparison.Ordinal) || trimmed.StartsWith("* ", StringComparison.Ordinal))
            && trimmed.Length > 2)
        {
            bulletText = $"• {trimmed[2..].Trim()}";
            return true;
        }

        if (NumberedListRegex().IsMatch(trimmed))
        {
            bulletText = trimmed;
            return true;
        }

        bulletText = string.Empty;
        return false;
    }

    private static void FlushProse(StringBuilder buffer, List<AnswerBlock> blocks)
    {
        string content = buffer.ToString().Trim();
        buffer.Clear();
        if (!string.IsNullOrEmpty(content))
        {
            blocks.Add(new AnswerBlock(AnswerBlockKind.Paragraph, string.Empty, content));
        }
    }

    private static void FlushCode(StringBuilder buffer, string language, List<AnswerBlock> blocks)
    {
        string content = buffer.ToString().TrimEnd();
        buffer.Clear();
        if (!string.IsNullOrEmpty(content))
        {
            blocks.Add(new AnswerBlock(
                AnswerBlockKind.CodeBlock,
                string.IsNullOrWhiteSpace(language) ? "code" : language,
                content));
        }
    }

    [GeneratedRegex(@"^\d+\.\s+")]
    private static partial Regex NumberedListRegex();

    [GeneratedRegex(@"\\frac\{([^{}]+)\}\{([^{}]+)\}")]
    private static partial Regex MathFractionRegex();

    [GeneratedRegex(@"\\sqrt\{([^{}]+)\}")]
    private static partial Regex MathSqrtRegex();

    [GeneratedRegex(@"\\(?:times|cdot|div|leq|le|geq|ge|neq|ne|approx|rightarrow|to|leftarrow|infty|pm)\b")]
    private static partial Regex MathCommandRegex();

    [GeneratedRegex(@"\${1,2}([^$]+?)\${1,2}")]
    private static partial Regex InlineLatexDollarRegex();

    [GeneratedRegex(@"[ \t]{2,}")]
    private static partial Regex MultiSpaceRegex();
}
