using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Nexora.App.Services;
using Nexora.App.ViewModels;
using Nexora.Core.Abstractions;
using Nexora.Core.Models;
using Nexora.Documents.Extraction;
using NSubstitute;

namespace Nexora.App.Tests;

public sealed class ProfileViewModelTests
{
    [Fact]
    public async Task ImportResumeAndJobDescription_ShouldPopulateEditableFieldsAndPersistEdits()
    {
        IDocumentImportService importService = Substitute.For<IDocumentImportService>();
        ISettingsRepository settings = Substitute.For<ISettingsRepository>();
        IFileOpenDialogService fileDialog = Substitute.For<IFileOpenDialogService>();

        fileDialog.PickPdfOpenPath("Import Resume PDF").Returns("resume.pdf");
        fileDialog.PickPdfOpenPath("Import Job Description PDF").Returns("jd.pdf");

        DateTimeOffset now = DateTimeOffset.UtcNow;
        importService.ImportResumeAsync("resume.pdf", Arg.Any<CancellationToken>())
            .Returns(new ImportedResumeResult(
                new DocumentRecord(Guid.NewGuid(), "resume", "resume.pdf", DocumentType.Resume, "text", "HASH1", now, now),
                new ParsedResume("Maya Patel", "Summary text", "Exp text", "Proj text", "C#, WPF", "B.Tech", "Cert A"),
                FromCache: false));

        importService.ImportJobDescriptionAsync("jd.pdf", Arg.Any<CancellationToken>())
            .Returns(new ImportedJobDescriptionResult(
                new DocumentRecord(Guid.NewGuid(), "jd", "jd.pdf", DocumentType.JobDescription, "text", "HASH2", now, now),
                new ParsedJobDescription("Staff .NET Engineer", "C#, SQLite", "ONNX", "Build desktop apps"),
                FromCache: true));

        ProfileViewModel vm = new(
            importService,
            settings,
            Substitute.For<IContextIndexer>(),
            fileDialog,
            NullLogger<ProfileViewModel>.Instance);

        await vm.ImportResumePdfCommand.ExecuteAsync(null);
        await vm.ImportJobDescriptionPdfCommand.ExecuteAsync(null);

        vm.DisplayName.Should().Be("Maya Patel");
        vm.TargetRole.Should().Be("Staff .NET Engineer");
        vm.ResumeSkills.Should().Be("C#, WPF");
        vm.JobRequiredSkills.Should().Be("C#, SQLite");

        // User edits extracted fields and saves.
        vm.ResumeSkills = "C#, WPF, SQLite, NAudio";
        vm.TargetCompany = "Northwind";
        await vm.SaveProfileCommand.ExecuteAsync(null);

        await settings.Received().SaveProfileAsync(
            Arg.Is<CandidateProfile>(p =>
                p.DisplayName == "Maya Patel" &&
                p.TargetCompany == "Northwind" &&
                p.Resume != null &&
                p.Resume.Skills == "C#, WPF, SQLite, NAudio" &&
                p.JobDescription != null &&
                p.JobDescription.Role == "Staff .NET Engineer"),
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task ImportResume_WhenOcrNeeded_ShouldSurfaceClearMessage()
    {
        IDocumentImportService importService = Substitute.For<IDocumentImportService>();
        ISettingsRepository settings = Substitute.For<ISettingsRepository>();
        IFileOpenDialogService fileDialog = Substitute.For<IFileOpenDialogService>();

        fileDialog.PickPdfOpenPath("Import Resume PDF").Returns("scanned.pdf");
        importService.ImportResumeAsync("scanned.pdf", Arg.Any<CancellationToken>())
            .Returns<ImportedResumeResult>(_ => throw new DocumentExtractionException(
                "This PDF contains no selectable text and appears to be scanned. OCR is needed before Nexora can import it.",
                isOcrRequired: true));

        ProfileViewModel vm = new(
            importService,
            settings,
            Substitute.For<IContextIndexer>(),
            fileDialog,
            NullLogger<ProfileViewModel>.Instance);

        await vm.ImportResumePdfCommand.ExecuteAsync(null);

        vm.StatusMessage.Should().Contain("OCR is needed");
    }

    [Fact]
    public async Task LoadProfile_WhenSavedProfileExists_ShouldPopulateAllSections()
    {
        IDocumentImportService importService = Substitute.For<IDocumentImportService>();
        ISettingsRepository settings = Substitute.For<ISettingsRepository>();
        IFileOpenDialogService fileDialog = Substitute.For<IFileOpenDialogService>();

        CandidateProfile saved = new(
            "Rohan",
            "Backend Engineer",
            "Fabrikam",
            "Summary",
            DateTimeOffset.UtcNow,
            new ParsedResume("Rohan", "Summary", "Exp", "Proj", "C#", "BS", "Cert"),
            new ParsedJobDescription("Backend Engineer", "SQLite", "Docker", "APIs"));

        settings.GetProfileAsync(Arg.Any<CancellationToken>()).Returns(saved);

        ProfileViewModel vm = new(
            importService,
            settings,
            Substitute.For<IContextIndexer>(),
            fileDialog,
            NullLogger<ProfileViewModel>.Instance);
        await vm.LoadProfileCommand.ExecuteAsync(null);

        vm.DisplayName.Should().Be("Rohan");
        vm.TargetCompany.Should().Be("Fabrikam");
        vm.ResumeExperience.Should().Be("Exp");
        vm.JobResponsibilities.Should().Be("APIs");
    }
}
