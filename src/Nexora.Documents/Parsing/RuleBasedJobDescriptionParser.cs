using System.Text;
using Nexora.Core.Abstractions;
using Nexora.Core.Models;

namespace Nexora.Documents.Parsing;

/// <summary>
/// Parses job description text into role, required skills, nice-to-have skills, and responsibilities.
/// Never invents missing requirements or duties.
/// </summary>
public sealed class RuleBasedJobDescriptionParser : IJobDescriptionParser
{
    private enum JobSection
    {
        Role,
        RequiredSkills,
        NiceToHaveSkills,
        Responsibilities
    }

    private static readonly Dictionary<string, JobSection> HeadingMap = new(StringComparer.OrdinalIgnoreCase)
    {
        ["role"] = JobSection.Role,
        ["job title"] = JobSection.Role,
        ["position"] = JobSection.Role,
        ["title"] = JobSection.Role,

        ["required skills"] = JobSection.RequiredSkills,
        ["requirements"] = JobSection.RequiredSkills,
        ["must have"] = JobSection.RequiredSkills,
        ["must-have"] = JobSection.RequiredSkills,
        ["minimum qualifications"] = JobSection.RequiredSkills,
        ["basic qualifications"] = JobSection.RequiredSkills,
        ["required qualifications"] = JobSection.RequiredSkills,
        ["skills required"] = JobSection.RequiredSkills,
        ["what you bring"] = JobSection.RequiredSkills,

        ["nice to have"] = JobSection.NiceToHaveSkills,
        ["nice-to-have"] = JobSection.NiceToHaveSkills,
        ["nice to have skills"] = JobSection.NiceToHaveSkills,
        ["nice-to-have skills"] = JobSection.NiceToHaveSkills,
        ["preferred skills"] = JobSection.NiceToHaveSkills,
        ["preferred qualifications"] = JobSection.NiceToHaveSkills,
        ["desired skills"] = JobSection.NiceToHaveSkills,
        ["bonus"] = JobSection.NiceToHaveSkills,
        ["bonus points"] = JobSection.NiceToHaveSkills,

        ["responsibilities"] = JobSection.Responsibilities,
        ["key responsibilities"] = JobSection.Responsibilities,
        ["what you will do"] = JobSection.Responsibilities,
        ["what you'll do"] = JobSection.Responsibilities,
        ["your role"] = JobSection.Responsibilities,
        ["duties"] = JobSection.Responsibilities,
        ["about the role"] = JobSection.Responsibilities
    };

    /// <inheritdoc />
    public ParsedJobDescription Parse(string jobDescriptionText)
    {
        if (string.IsNullOrWhiteSpace(jobDescriptionText))
        {
            return new ParsedJobDescription(string.Empty, string.Empty, string.Empty, string.Empty);
        }

        IReadOnlyList<string> lines = SectionParsingHelpers.SplitCleanLines(jobDescriptionText);
        Dictionary<JobSection, StringBuilder> sections = new()
        {
            [JobSection.Role] = new(),
            [JobSection.RequiredSkills] = new(),
            [JobSection.NiceToHaveSkills] = new(),
            [JobSection.Responsibilities] = new()
        };

        JobSection? currentSection = null;
        string? firstHeaderLine = null;

        foreach (string line in lines)
        {
            if (SectionParsingHelpers.TryMatchSectionHeading(line, HeadingMap, out JobSection matched, out string remainder))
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
                if (firstHeaderLine is null && line.Length is >= 3 and <= 80)
                {
                    firstHeaderLine = line;
                }

                continue;
            }

            if (line.Length == 0)
            {
                if (sections[currentSection.Value].Length > 0)
                {
                    sections[currentSection.Value].AppendLine();
                }

                continue;
            }

            sections[currentSection.Value].AppendLine(line);
        }

        string explicitRole = SectionParsingHelpers.FinalizeSection(sections[JobSection.Role]);
        string role = explicitRole.Length > 0 ? explicitRole : (firstHeaderLine ?? string.Empty);

        return new ParsedJobDescription(
            role,
            SectionParsingHelpers.FinalizeSection(sections[JobSection.RequiredSkills]),
            SectionParsingHelpers.FinalizeSection(sections[JobSection.NiceToHaveSkills]),
            SectionParsingHelpers.FinalizeSection(sections[JobSection.Responsibilities]));
    }
}
