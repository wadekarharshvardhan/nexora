using System.Text;
using System.Text.RegularExpressions;

namespace Nexora.Documents.Parsing;

/// <summary>
/// Shared line normalization and heading-matching helpers for rule-based document parsers.
/// </summary>
internal static partial class SectionParsingHelpers
{
    [GeneratedRegex(@"\s+")]
    private static partial Regex MultiSpaceRegex();

    [GeneratedRegex(@"^(?:#+\s*|\d+[\.\)]\s*)?([A-Za-z][A-Za-z0-9\s/&+\-]{1,50}?)\s*(?::\s*(.*))?$")]
    private static partial Regex HeadingOrInlineRegex();

    public static IReadOnlyList<string> SplitCleanLines(string rawText)
    {
        if (string.IsNullOrWhiteSpace(rawText))
        {
            return [];
        }

        string normalized = rawText.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
        string[] rawLines = normalized.Split('\n');
        List<string> result = new(rawLines.Length);

        foreach (string rawLine in rawLines)
        {
            string trimmed = rawLine.Trim();
            if (trimmed.Length == 0)
            {
                if (result.Count > 0 && result[^1].Length > 0)
                {
                    result.Add(string.Empty);
                }

                continue;
            }

            result.Add(MultiSpaceRegex().Replace(trimmed, " "));
        }

        while (result.Count > 0 && result[^1].Length == 0)
        {
            result.RemoveAt(result.Count - 1);
        }

        return result;
    }

    public static bool TryMatchSectionHeading<TSection>(
        string line,
        IReadOnlyDictionary<string, TSection> headingLookup,
        out TSection section,
        out string inlineRemainder)
        where TSection : struct
    {
        section = default;
        inlineRemainder = string.Empty;

        if (string.IsNullOrWhiteSpace(line) || line.Length > 90)
        {
            return false;
        }

        Match match = HeadingOrInlineRegex().Match(line);
        if (!match.Success)
        {
            return false;
        }

        string candidate = match.Groups[1].Value.Trim().ToLowerInvariant();
        if (!headingLookup.TryGetValue(candidate, out section))
        {
            return false;
        }

        inlineRemainder = match.Groups[2].Value.Trim();

        // Treat lines without a colon as headings only when standalone (no trailing remainder).
        bool hadColon = line.Contains(':', StringComparison.Ordinal);
        return hadColon || inlineRemainder.Length == 0;
    }

    public static string FinalizeSection(StringBuilder builder) =>
        builder.ToString().Trim();
}
