using System.Text;
using System.Text.RegularExpressions;
using Nexora.Core.Abstractions;
using Nexora.Core.Models;

namespace Nexora.Documents.Parsing;

/// <summary>
/// Parses resume text into standard editable sections using heading rules and regex.
/// Never invents missing sections or credentials.
/// </summary>
public sealed partial class RuleBasedResumeParser : IResumeParser
{
    private enum ResumeSection
    {
        Summary,
        Experience,
        Projects,
        Skills,
        Education,
        Certifications
    }

    private static readonly Dictionary<string, ResumeSection> HeadingMap = new(StringComparer.OrdinalIgnoreCase)
    {
        ["summary"] = ResumeSection.Summary,
        ["professional summary"] = ResumeSection.Summary,
        ["executive summary"] = ResumeSection.Summary,
        ["profile"] = ResumeSection.Summary,
        ["objective"] = ResumeSection.Summary,
        ["about"] = ResumeSection.Summary,
        ["about me"] = ResumeSection.Summary,

        ["experience"] = ResumeSection.Experience,
        ["work experience"] = ResumeSection.Experience,
        ["professional experience"] = ResumeSection.Experience,
        ["employment"] = ResumeSection.Experience,
        ["employment history"] = ResumeSection.Experience,
        ["work history"] = ResumeSection.Experience,
        ["career history"] = ResumeSection.Experience,

        ["projects"] = ResumeSection.Projects,
        ["key projects"] = ResumeSection.Projects,
        ["selected projects"] = ResumeSection.Projects,
        ["personal projects"] = ResumeSection.Projects,
        ["open source projects"] = ResumeSection.Projects,

        ["skills"] = ResumeSection.Skills,
        ["technical skills"] = ResumeSection.Skills,
        ["core competencies"] = ResumeSection.Skills,
        ["technologies"] = ResumeSection.Skills,
        ["tech stack"] = ResumeSection.Skills,
        ["tools & technologies"] = ResumeSection.Skills,

        ["education"] = ResumeSection.Education,
        ["academic background"] = ResumeSection.Education,
        ["academic qualifications"] = ResumeSection.Education,

        ["certifications"] = ResumeSection.Certifications,
        ["certificates"] = ResumeSection.Certifications,
        ["licenses & certifications"] = ResumeSection.Certifications,
        ["licenses and certifications"] = ResumeSection.Certifications,
        ["credentials"] = ResumeSection.Certifications
    };

    [GeneratedRegex(@"^([A-Za-z][A-Za-z'\-\.]+(?:\s+[A-Za-z][A-Za-z'\-\.]+){0,3})$")]
    private static partial Regex CandidateNameLineRegex();

    /// <inheritdoc />
    public ParsedResume Parse(string resumeText)
    {
        if (string.IsNullOrWhiteSpace(resumeText))
        {
            return new ParsedResume(null, string.Empty, string.Empty, string.Empty, string.Empty, string.Empty, string.Empty);
        }

        IReadOnlyList<string> lines = SectionParsingHelpers.SplitCleanLines(resumeText);
        Dictionary<ResumeSection, StringBuilder> sections = new()
        {
            [ResumeSection.Summary] = new(),
            [ResumeSection.Experience] = new(),
            [ResumeSection.Projects] = new(),
            [ResumeSection.Skills] = new(),
            [ResumeSection.Education] = new(),
            [ResumeSection.Certifications] = new()
        };

        StringBuilder unclassified = new();
        ResumeSection? currentSection = null;
        string? candidateName = null;

        foreach (string line in lines)
        {
            if (SectionParsingHelpers.TryMatchSectionHeading(line, HeadingMap, out ResumeSection matched, out string remainder))
            {
                currentSection = matched;
                if (remainder.Length > 0)
                {
                    sections[matched].AppendLine(remainder);
                }

                continue;
            }

            if (currentSection is null)
            {
                if (candidateName is null && LooksLikeCandidateName(line))
                {
                    candidateName = line;
                }

                AppendLine(unclassified, line);
                continue;
            }

            AppendLine(sections[currentSection.Value], line);
        }

        return new ParsedResume(
            candidateName,
            SectionParsingHelpers.FinalizeSection(sections[ResumeSection.Summary]),
            SectionParsingHelpers.FinalizeSection(sections[ResumeSection.Experience]),
            SectionParsingHelpers.FinalizeSection(sections[ResumeSection.Projects]),
            SectionParsingHelpers.FinalizeSection(sections[ResumeSection.Skills]),
            SectionParsingHelpers.FinalizeSection(sections[ResumeSection.Education]),
            SectionParsingHelpers.FinalizeSection(sections[ResumeSection.Certifications]),
            SectionParsingHelpers.FinalizeSection(unclassified));
    }

    private static bool LooksLikeCandidateName(string line) =>
        line.Length is >= 3 and <= 50
        && !line.Contains('@', StringComparison.Ordinal)
        && !line.Any(char.IsDigit)
        && CandidateNameLineRegex().IsMatch(line);

    private static void AppendLine(StringBuilder builder, string line)
    {
        if (line.Length == 0)
        {
            if (builder.Length > 0)
            {
                builder.AppendLine();
            }

            return;
        }

        builder.AppendLine(line);
    }
}
