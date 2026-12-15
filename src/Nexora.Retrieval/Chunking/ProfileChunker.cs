using System.Text;
using System.Text.RegularExpressions;
using Nexora.Core.Models;
using Nexora.Retrieval.Configuration;

namespace Nexora.Retrieval.Chunking;

/// <summary>
/// Splits a candidate's resume and job description into overlapping chunks (200-400 tokens target)
/// tagged with section, project, date range, and source metadata.
/// </summary>
public sealed partial class ProfileChunker
{
    private readonly RetrievalOptions _options;

    [GeneratedRegex(@"[A-Za-z0-9_+#]+|[^\w\s]")]
    private static partial Regex TokenRegex();

    [GeneratedRegex(@"\b((?:(?:Jan|Feb|Mar|Apr|May|Jun|Jul|Aug|Sep|Oct|Nov|Dec)[a-z]*\s+)?\d{4}\s*[-–—]\s*(?:Present|Current|(?:(?:Jan|Feb|Mar|Apr|May|Jun|Jul|Aug|Sep|Oct|Nov|Dec)[a-z]*\s+)?\d{4}))\b", RegexOptions.IgnoreCase)]
    private static partial Regex DateRangeRegex();

    [GeneratedRegex(@"^([A-Za-z0-9][A-Za-z0-9\s\.\-&/+]{1,45}?)\s*(?:\||[-–—]|:)\s+")]
    private static partial Regex ProjectOrRoleHeaderRegex();

    public ProfileChunker(RetrievalOptions options)
    {
        _options = options ?? throw new ArgumentNullException(nameof(options));
    }

    public static int EstimateTokenCount(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return 0;
        }

        return TokenRegex().Count(text);
    }

    public IReadOnlyList<DocumentChunkRecord> ChunkProfile(
        CandidateProfile profile,
        Guid resumeDocumentId,
        Guid jobDescriptionDocumentId,
        DateTimeOffset timestampUtc)
    {
        ArgumentNullException.ThrowIfNull(profile);

        List<DocumentChunkRecord> allChunks = [];
        int resumeIndex = 0;

        if (profile.Resume is not null)
        {
            (string Section, string Text)[] resumeSections =
            [
                ("Summary", profile.Resume.Summary),
                ("Experience", profile.Resume.Experience),
                ("Projects", profile.Resume.Projects),
                ("Skills", profile.Resume.Skills),
                ("Education", profile.Resume.Education),
                ("Certifications", profile.Resume.Certifications)
            ];

            foreach ((string section, string text) in resumeSections)
            {
                resumeIndex = AppendSectionChunks(
                    allChunks,
                    resumeDocumentId,
                    resumeIndex,
                    $"Resume • {section}",
                    section,
                    text,
                    timestampUtc);
            }
        }
        else if (!string.IsNullOrWhiteSpace(profile.Summary))
        {
            AppendSectionChunks(
                allChunks,
                resumeDocumentId,
                resumeIndex,
                "Resume • Summary",
                "Summary",
                profile.Summary,
                timestampUtc);
        }

        if (profile.JobDescription is not null)
        {
            int jdIndex = 0;
            (string Section, string Text)[] jdSections =
            [
                ("Role", profile.JobDescription.Role),
                ("Required Skills", profile.JobDescription.RequiredSkills),
                ("Nice-to-Have Skills", profile.JobDescription.NiceToHaveSkills),
                ("Responsibilities", profile.JobDescription.Responsibilities)
            ];

            foreach ((string section, string text) in jdSections)
            {
                jdIndex = AppendSectionChunks(
                    allChunks,
                    jobDescriptionDocumentId,
                    jdIndex,
                    $"Job Description • {section}",
                    section,
                    text,
                    timestampUtc);
            }
        }

        return allChunks;
    }

    private int AppendSectionChunks(
        List<DocumentChunkRecord> output,
        Guid documentId,
        int startIndex,
        string sourceLabel,
        string section,
        string text,
        DateTimeOffset timestampUtc)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return startIndex;
        }

        bool splitIntoEntries = section is "Projects" or "Experience";
        IReadOnlyList<string> blocks = splitIntoEntries
            ? SplitSectionEntries(text)
            : [text.Trim()];

        int chunkIndex = startIndex;
        foreach (string block in blocks)
        {
            string? projectName = ExtractProjectName(section, block);
            string? dateRange = ExtractDateRange(block);

            foreach (string window in SplitWithOverlap(block))
            {
                int tokens = EstimateTokenCount(window);
                output.Add(new DocumentChunkRecord(
                    Guid.NewGuid(),
                    documentId,
                    chunkIndex++,
                    window,
                    tokens,
                    timestampUtc,
                    Section: section,
                    ProjectName: projectName,
                    DateRange: dateRange,
                    SourceLabel: sourceLabel));
            }
        }

        return chunkIndex;
    }

    private List<string> SplitWithOverlap(string text)
    {
        int totalTokens = EstimateTokenCount(text);
        if (totalTokens <= _options.MaxChunkTokens)
        {
            return [text.Trim()];
        }

        string[] words = text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        int maxWords = Math.Max(40, (int)Math.Floor(_options.MaxChunkTokens * 0.85));
        int overlapWords = Math.Min(maxWords / 3, Math.Max(10, _options.ChunkOverlapTokens));
        int step = Math.Max(1, maxWords - overlapWords);

        List<string> windows = [];
        for (int start = 0; start < words.Length; start += step)
        {
            int count = Math.Min(maxWords, words.Length - start);
            string slice = string.Join(' ', words, start, count);
            windows.Add(slice);

            if (start + count >= words.Length)
            {
                break;
            }
        }

        return windows;
    }

    private static IReadOnlyList<string> SplitSectionEntries(string text)
    {
        string normalized = text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
        string[] paragraphs = normalized.Split("\n\n", StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (paragraphs.Length > 1)
        {
            return paragraphs;
        }

        string[] lines = normalized.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        List<string> entries = [];
        StringBuilder current = new();

        foreach (string line in lines)
        {
            bool looksLikeNewEntry = !line.StartsWith('-')
                && !line.StartsWith('•')
                && ProjectOrRoleHeaderRegex().IsMatch(line);

            if (looksLikeNewEntry && current.Length > 0)
            {
                entries.Add(current.ToString().Trim());
                current.Clear();
            }

            current.AppendLine(line);
        }

        if (current.Length > 0)
        {
            entries.Add(current.ToString().Trim());
        }

        return entries.Count > 0 ? entries : [text.Trim()];
    }

    private static string? ExtractProjectName(string section, string block)
    {
        if (section is not ("Projects" or "Experience"))
        {
            return null;
        }

        string firstLine = block.Split('\n', 2)[0].Trim();
        Match match = ProjectOrRoleHeaderRegex().Match(firstLine);
        if (match.Success)
        {
            string candidate = match.Groups[1].Value.Trim();
            return candidate.Length >= 2 ? candidate : null;
        }

        return null;
    }

    private static string? ExtractDateRange(string block)
    {
        Match match = DateRangeRegex().Match(block);
        return match.Success ? match.Groups[1].Value.Trim() : null;
    }
}
