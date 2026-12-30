using System.Text;
using System.Text.RegularExpressions;
using Nexora.App.Models;

namespace Nexora.App.ViewModels;

/// <summary>
/// Splits streamed assistant responses into headings, readable paragraphs, bullets, Markdown tables, and fenced code blocks.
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
        StringBuilder proseRawBuffer = new();
        List<string> tableLines = [];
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
                    FlushTable(tableLines, blocks);
                    FlushProse(proseRawBuffer, blocks);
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
                FlushTable(tableLines, blocks);
                FlushProse(proseRawBuffer, blocks);
                continue;
            }

            if (IsTableLine(trimmed))
            {
                FlushProse(proseRawBuffer, blocks);
                tableLines.Add(trimmed);
                continue;
            }

            FlushTable(tableLines, blocks);

            if (TryExtractHeading(trimmed, out string headingText))
            {
                FlushProse(proseRawBuffer, blocks);
                blocks.Add(new AnswerBlock(AnswerBlockKind.Heading, string.Empty, FormatReadableProse(headingText)));
                continue;
            }

            if (TryFormatBulletLine(trimmed, out string bulletText))
            {
                FlushProse(proseRawBuffer, blocks);
                blocks.Add(new AnswerBlock(
                    AnswerBlockKind.BulletItem,
                    string.Empty,
                    FormatReadableProse(bulletText),
                    Inlines: ParseInlineRuns(bulletText)));
                continue;
            }

            string cleanLine = trimmed.StartsWith("> ", StringComparison.Ordinal)
                ? trimmed[2..].Trim()
                : trimmed;

            if (proseRawBuffer.Length > 0)
            {
                proseRawBuffer.Append(' ');
            }

            proseRawBuffer.Append(cleanLine);
        }

        FlushTable(tableLines, blocks);
        if (inCodeFence)
        {
            FlushCode(codeBuffer, codeLanguage, blocks);
        }
        else
        {
            FlushProse(proseRawBuffer, blocks);
        }

        return blocks;
    }

    internal static string FormatReadableProse(string raw)
    {
        if (string.IsNullOrEmpty(raw))
        {
            return string.Empty;
        }

        string text = NormalizeMathAndWhitespace(raw)
            .Replace("**", string.Empty, StringComparison.Ordinal)
            .Replace("__", string.Empty, StringComparison.Ordinal)
            .Replace("`", string.Empty, StringComparison.Ordinal);

        text = ItalicStarRegex().Replace(text, "$1");
        text = ItalicUnderscoreRegex().Replace(text, "$1");

        return MultiSpaceRegex().Replace(text, " ").Trim();
    }

    internal static IReadOnlyList<TextRun> ParseInlineRuns(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return [];
        }

        string normalized = NormalizeMathAndWhitespace(raw);
        normalized = ItalicStarRegex().Replace(normalized, "$1");
        normalized = ItalicUnderscoreRegex().Replace(normalized, "$1");

        List<TextRun> runs = [];
        int cursor = 0;

        foreach (Match match in InlineSpanRegex().Matches(normalized))
        {
            if (match.Index > cursor)
            {
                AppendNormalizedRun(runs, normalized[cursor..match.Index], isBold: false, isCode: false);
            }

            if (match.Groups["bold"].Success)
            {
                string boldText = match.Groups["bold"].Value.Replace("`", string.Empty, StringComparison.Ordinal);
                AppendNormalizedRun(runs, boldText, isBold: true, isCode: false);
            }
            else if (match.Groups["code"].Success)
            {
                AppendNormalizedRun(runs, match.Groups["code"].Value, isBold: false, isCode: true);
            }

            cursor = match.Index + match.Length;
        }

        if (cursor < normalized.Length)
        {
            AppendNormalizedRun(runs, normalized[cursor..], isBold: false, isCode: false);
        }

        return runs;
    }

    private static void AppendNormalizedRun(List<TextRun> runs, string text, bool isBold, bool isCode)
    {
        string cleaned = text
            .Replace("**", string.Empty, StringComparison.Ordinal)
            .Replace("__", string.Empty, StringComparison.Ordinal);
        if (!isCode)
        {
            cleaned = cleaned.Replace("`", string.Empty, StringComparison.Ordinal);
        }

        cleaned = MultiSpaceRegex().Replace(cleaned, " ");
        if (cleaned.Length > 0)
        {
            runs.Add(new TextRun(cleaned, isBold, isCode));
        }
    }

    private static string NormalizeMathAndWhitespace(string raw)
    {
        string text = MathFractionRegex().Replace(raw, "$1/$2");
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
        return text
            .Replace(@"\[", string.Empty, StringComparison.Ordinal)
            .Replace(@"\]", string.Empty, StringComparison.Ordinal)
            .Replace(@"\(", string.Empty, StringComparison.Ordinal)
            .Replace(@"\)", string.Empty, StringComparison.Ordinal);
    }

    private static bool IsTableLine(string trimmed)
    {
        int pipeCount = 0;
        foreach (char ch in trimmed)
        {
            if (ch == '|')
            {
                pipeCount++;
            }
        }

        return pipeCount >= 2 || (trimmed.StartsWith('|') && pipeCount >= 1);
    }

    private static void FlushTable(List<string> tableLines, List<AnswerBlock> blocks)
    {
        if (tableLines.Count == 0)
        {
            return;
        }

        List<IReadOnlyList<string>> rawRows = [];
        bool sawSeparator = false;
        int maxColumns = 0;

        foreach (string line in tableLines)
        {
            List<string> cells = SplitTableRow(line);
            if (cells.Count == 0)
            {
                continue;
            }

            if (IsSeparatorRow(cells))
            {
                sawSeparator = true;
                continue;
            }

            maxColumns = Math.Max(maxColumns, cells.Count);
            rawRows.Add(cells);
        }

        tableLines.Clear();

        if (rawRows.Count == 0 || maxColumns == 0)
        {
            return;
        }

        List<AnswerTableRow> rows = new(rawRows.Count);
        for (int r = 0; r < rawRows.Count; r++)
        {
            List<string> padded = new(maxColumns);
            for (int c = 0; c < maxColumns; c++)
            {
                string cellText = c < rawRows[r].Count ? FormatReadableProse(rawRows[r][c]) : string.Empty;
                padded.Add(cellText);
            }

            bool isHeader = r == 0 && (sawSeparator || rawRows.Count > 1);
            rows.Add(new AnswerTableRow(isHeader, padded));
        }

        string plainSummary = string.Join(Environment.NewLine, rows.Select(r => string.Join(" | ", r.Cells)));
        blocks.Add(new AnswerBlock(AnswerBlockKind.Table, string.Empty, plainSummary, rows));
    }

    private static List<string> SplitTableRow(string line)
    {
        string working = line.Trim();
        if (working.StartsWith('|'))
        {
            working = working[1..];
        }

        if (working.EndsWith('|') && !working.EndsWith(@"\|", StringComparison.Ordinal))
        {
            working = working[..^1];
        }

        return [.. working.Split('|').Select(cell => cell.Trim())];
    }

    private static bool IsSeparatorRow(IReadOnlyList<string> cells) =>
        cells.All(cell => cell.Length > 0 && TableSeparatorCellRegex().IsMatch(cell));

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

    private static void FlushProse(StringBuilder rawBuffer, List<AnswerBlock> blocks)
    {
        string raw = rawBuffer.ToString().Trim();
        rawBuffer.Clear();
        if (string.IsNullOrEmpty(raw))
        {
            return;
        }

        string content = FormatReadableProse(raw);
        if (!string.IsNullOrEmpty(content))
        {
            blocks.Add(new AnswerBlock(AnswerBlockKind.Paragraph, string.Empty, content, Inlines: ParseInlineRuns(raw)));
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

    [GeneratedRegex(@"^:?-{2,}:?$")]
    private static partial Regex TableSeparatorCellRegex();

    [GeneratedRegex(@"(?:\*\*(?<bold>[^*\r\n]+?)\*\*|__(?<bold>[^_\r\n]+?)__|``?(?<code>[^`\r\n]+?)`?`)")]
    private static partial Regex InlineSpanRegex();

    [GeneratedRegex(@"(?<!\*)\*(?!\*)([^*\r\n]+?)(?<!\*)\*(?!\*)")]
    private static partial Regex ItalicStarRegex();

    [GeneratedRegex(@"(?<!\w)_([^_\r\n]+?)_(?!\w)")]
    private static partial Regex ItalicUnderscoreRegex();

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
