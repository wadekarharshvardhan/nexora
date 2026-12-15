using FluentAssertions;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;
using Nexora.Core.Abstractions;
using Nexora.Core.Models;
using Nexora.Data.Migrations;
using Nexora.Data.Repositories;
using Nexora.Data.Sqlite;
using Nexora.Documents.Extraction;
using Nexora.Documents.Parsing;
using Nexora.Documents.Services;
using NSubstitute;

namespace Nexora.Documents.Tests;

public sealed class DocumentPipelineTests : IDisposable
{
    private readonly string _tempDir;

    public DocumentPipelineTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "NexoraDocTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
    }

    [Fact]
    public async Task ExtractText_BlankScannedPdf_ShouldThrowClearOcrRequiredMessage()
    {
        string blankPdf = Path.Combine(_tempDir, "scanned.pdf");
        SamplePdfGenerator.CreateBlankPdf(blankPdf);

        PdfPigDocumentExtractor extractor = new(new DocumentExtractionOptions(), NullLogger<PdfPigDocumentExtractor>.Instance);

        Func<Task> act = async () => await extractor.ExtractTextAsync(blankPdf);

        DocumentExtractionException ex = (await act.Should().ThrowAsync<DocumentExtractionException>()).Which;
        ex.IsOcrRequired.Should().BeTrue();
        ex.Message.Should().Contain("OCR is needed");
    }

    [Fact]
    public async Task ExtractText_InvalidExtensionFakeHeaderAndOversized_ShouldFailValidation()
    {
        string txtPath = Path.Combine(_tempDir, "notes.txt");
        await File.WriteAllTextAsync(txtPath, "hello");

        string fakePdfPath = Path.Combine(_tempDir, "fake.pdf");
        await File.WriteAllTextAsync(fakePdfPath, "Not a real PDF header");

        string largePdfPath = Path.Combine(_tempDir, "large.pdf");
        SamplePdfGenerator.CreateTextPdf(largePdfPath, ["Line 1"]);

        PdfPigDocumentExtractor extractor = new(
            new DocumentExtractionOptions { MaxFileSizeBytes = 100 },
            NullLogger<PdfPigDocumentExtractor>.Instance);

        Func<Task> wrongExtension = async () => await extractor.ExtractTextAsync(txtPath);
        await wrongExtension.Should().ThrowAsync<DocumentExtractionException>()
            .WithMessage("*Only PDF files*");

        Func<Task> fakeHeader = async () => await extractor.ExtractTextAsync(fakePdfPath);
        await fakeHeader.Should().ThrowAsync<DocumentExtractionException>()
            .WithMessage("*not a valid PDF*");

        Func<Task> oversized = async () => await extractor.ExtractTextAsync(largePdfPath);
        await oversized.Should().ThrowAsync<DocumentExtractionException>()
            .WithMessage("*or smaller*");
    }

    [Fact]
    public async Task ImportResumeAndJobDescription_SamplePdfs_ShouldParseAllSectionsAndCacheByHash()
    {
        string resumePdf = Path.Combine(_tempDir, "sample-resume.pdf");
        SamplePdfGenerator.CreateTextPdf(resumePdf, [
            "Aarav Sharma",
            "Summary",
            "Senior .NET engineer building local-first desktop apps.",
            "Experience",
            "Contoso - Senior Software Engineer (2022 - Present)",
            "Built C# WPF and SQLite services.",
            "Projects",
            "Nexora - Open-source local interview preparation tool.",
            "Skills",
            "C#, .NET 10, WPF, SQLite, Dapper, NAudio",
            "Education",
            "B.Tech in Computer Science",
            "Certifications",
            "Microsoft Certified: Azure Developer Associate"
        ]);

        string jdPdf = Path.Combine(_tempDir, "sample-jd.pdf");
        SamplePdfGenerator.CreateTextPdf(jdPdf, [
            "Role: Principal .NET Desktop Engineer",
            "Responsibilities",
            "- Architect local-first WPF applications",
            "- Mentor engineers and review PRs",
            "Required Skills",
            "- C#, .NET, SQLite, MVVM",
            "Nice to Have",
            "- Audio processing and ONNX Runtime experience"
        ]);

        (DocumentImportService importService, DocumentRepository docRepo) = await CreateRealImportServiceAsync();

        ImportedResumeResult firstResume = await importService.ImportResumeAsync(resumePdf);
        firstResume.FromCache.Should().BeFalse();
        firstResume.Resume.CandidateName.Should().Be("Aarav Sharma");
        firstResume.Resume.Summary.Should().Contain("Senior .NET engineer");
        firstResume.Resume.Experience.Should().Contain("Contoso");
        firstResume.Resume.Projects.Should().Contain("Nexora");
        firstResume.Resume.Skills.Should().Contain("WPF");
        firstResume.Resume.Education.Should().Contain("Computer Science");
        firstResume.Resume.Certifications.Should().Contain("Azure Developer");

        // Importing the same resume PDF again should hit the SHA-256 hash cache immediately.
        ImportedResumeResult secondResume = await importService.ImportResumeAsync(resumePdf);
        secondResume.FromCache.Should().BeTrue();
        secondResume.Resume.Should().Be(firstResume.Resume);

        ImportedJobDescriptionResult firstJd = await importService.ImportJobDescriptionAsync(jdPdf);
        firstJd.FromCache.Should().BeFalse();
        firstJd.JobDescription.Role.Should().Be("Principal .NET Desktop Engineer");
        firstJd.JobDescription.Responsibilities.Should().Contain("Architect local-first WPF");
        firstJd.JobDescription.RequiredSkills.Should().Contain("SQLite");
        firstJd.JobDescription.NiceToHaveSkills.Should().Contain("ONNX Runtime");

        ImportedJobDescriptionResult secondJd = await importService.ImportJobDescriptionAsync(jdPdf);
        secondJd.FromCache.Should().BeTrue();
        secondJd.JobDescription.Should().Be(firstJd.JobDescription);

        IReadOnlyList<DocumentRecord> storedDocs = await docRepo.GetAllDocumentsAsync();
        storedDocs.Should().HaveCount(2);
    }

    [Fact]
    public async Task ImportResume_WhenHashAlreadyCached_ShouldNotInvokeExtractorAgain()
    {
        string resumePdf = Path.Combine(_tempDir, "cached-resume.pdf");
        SamplePdfGenerator.CreateTextPdf(resumePdf, ["Summary", "Experienced C# engineer."]);

        string sha256 = await PdfPigDocumentExtractor.ComputeSha256Async(resumePdf, CancellationToken.None);

        IDocumentExtractor mockExtractor = Substitute.For<IDocumentExtractor>();
        mockExtractor.ExtractTextAsync(resumePdf, Arg.Any<CancellationToken>())
            .Returns(new ExtractedDocument("cached-resume.pdf", sha256, "Summary\nExperienced C# engineer.", 1));

        NexoraDataOptions dataOptions = new()
        {
            DatabasePath = Path.Combine(_tempDir, "cache-test.db"),
            BackupsDirectory = Path.Combine(_tempDir, "backups")
        };
        SqliteConnectionFactory factory = new(dataOptions);
        DatabaseMigrationRunner runner = new(dataOptions, factory, NullLogger<DatabaseMigrationRunner>.Instance);
        await runner.MigrateAsync();

        DocumentImportService service = new(
            mockExtractor,
            new RuleBasedResumeParser(),
            new RuleBasedJobDescriptionParser(),
            new DocumentRepository(factory),
            new CacheRepository(factory),
            new DocumentExtractionOptions(),
            NullLogger<DocumentImportService>.Instance);

        ImportedResumeResult first = await service.ImportResumeAsync(resumePdf);
        ImportedResumeResult second = await service.ImportResumeAsync(resumePdf);

        first.FromCache.Should().BeFalse();
        second.FromCache.Should().BeTrue();
        await mockExtractor.Received(1).ExtractTextAsync(resumePdf, Arg.Any<CancellationToken>());
    }

    private async Task<(DocumentImportService Service, DocumentRepository DocRepo)> CreateRealImportServiceAsync()
    {
        NexoraDataOptions dataOptions = new()
        {
            DatabasePath = Path.Combine(_tempDir, "docs.db"),
            BackupsDirectory = Path.Combine(_tempDir, "backups")
        };

        SqliteConnectionFactory connectionFactory = new(dataOptions);
        DatabaseMigrationRunner runner = new(
            dataOptions,
            connectionFactory,
            NullLogger<DatabaseMigrationRunner>.Instance);
        await runner.MigrateAsync();

        DocumentRepository docRepo = new(connectionFactory);
        CacheRepository cacheRepo = new(connectionFactory);
        DocumentExtractionOptions options = new();
        PdfPigDocumentExtractor extractor = new(options, NullLogger<PdfPigDocumentExtractor>.Instance);

        DocumentImportService importService = new(
            extractor,
            new RuleBasedResumeParser(),
            new RuleBasedJobDescriptionParser(),
            docRepo,
            cacheRepo,
            options,
            NullLogger<DocumentImportService>.Instance);

        return (importService, docRepo);
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }
}
