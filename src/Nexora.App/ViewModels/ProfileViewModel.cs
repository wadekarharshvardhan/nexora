using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using Nexora.App.Services;
using Nexora.Core.Abstractions;
using Nexora.Core.Models;
using Nexora.Documents.Extraction;

namespace Nexora.App.ViewModels;

/// <summary>
/// Manages local resume/job-description PDF import and editable candidate profile persistence.
/// </summary>
public sealed partial class ProfileViewModel : ObservableObject
{
    private readonly IDocumentImportService _importService;
    private readonly ISettingsRepository _settingsRepository;
    private readonly IContextIndexer _contextIndexer;
    private readonly IFileOpenDialogService _fileOpenDialogService;
    private readonly ILogger<ProfileViewModel> _logger;

    [ObservableProperty]
    private string _displayName = string.Empty;

    [ObservableProperty]
    private string _targetRole = string.Empty;

    [ObservableProperty]
    private string _targetCompany = string.Empty;

    [ObservableProperty]
    private string _resumeSummary = string.Empty;

    [ObservableProperty]
    private string _resumeExperience = string.Empty;

    [ObservableProperty]
    private string _resumeProjects = string.Empty;

    [ObservableProperty]
    private string _resumeSkills = string.Empty;

    [ObservableProperty]
    private string _resumeEducation = string.Empty;

    [ObservableProperty]
    private string _resumeCertifications = string.Empty;

    [ObservableProperty]
    private string _jobRole = string.Empty;

    [ObservableProperty]
    private string _jobRequiredSkills = string.Empty;

    [ObservableProperty]
    private string _jobNiceToHaveSkills = string.Empty;

    [ObservableProperty]
    private string _jobResponsibilities = string.Empty;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ImportResumePdfCommand))]
    [NotifyCanExecuteChangedFor(nameof(ImportJobDescriptionPdfCommand))]
    [NotifyCanExecuteChangedFor(nameof(SaveProfileCommand))]
    private bool _isBusy;

    [ObservableProperty]
    private string _statusMessage = "Import your resume and job description PDFs or edit your profile below.";

    public ProfileViewModel(
        IDocumentImportService importService,
        ISettingsRepository settingsRepository,
        IContextIndexer contextIndexer,
        IFileOpenDialogService fileOpenDialogService,
        ILogger<ProfileViewModel> logger)
    {
        _importService = importService ?? throw new ArgumentNullException(nameof(importService));
        _settingsRepository = settingsRepository ?? throw new ArgumentNullException(nameof(settingsRepository));
        _contextIndexer = contextIndexer ?? throw new ArgumentNullException(nameof(contextIndexer));
        _fileOpenDialogService = fileOpenDialogService ?? throw new ArgumentNullException(nameof(fileOpenDialogService));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    private bool CanExecuteActions() => !IsBusy;

    [RelayCommand(CanExecute = nameof(CanExecuteActions))]
    public async Task LoadProfileAsync(CancellationToken cancellationToken)
    {
        CandidateProfile? profile = await _settingsRepository.GetProfileAsync(cancellationToken);
        if (profile is null)
        {
            return;
        }

        DisplayName = profile.DisplayName;
        TargetRole = profile.TargetRole;
        TargetCompany = profile.TargetCompany ?? string.Empty;

        if (profile.Resume is not null)
        {
            ResumeSummary = profile.Resume.Summary;
            ResumeExperience = profile.Resume.Experience;
            ResumeProjects = profile.Resume.Projects;
            ResumeSkills = profile.Resume.Skills;
            ResumeEducation = profile.Resume.Education;
            ResumeCertifications = profile.Resume.Certifications;
        }
        else if (!string.IsNullOrWhiteSpace(profile.Summary))
        {
            ResumeSummary = profile.Summary;
        }

        if (profile.JobDescription is not null)
        {
            JobRole = profile.JobDescription.Role;
            JobRequiredSkills = profile.JobDescription.RequiredSkills;
            JobNiceToHaveSkills = profile.JobDescription.NiceToHaveSkills;
            JobResponsibilities = profile.JobDescription.Responsibilities;
        }

        StatusMessage = "Loaded saved candidate profile from local SQLite database.";

        // Refresh FTS5/embedding index in the background so UI startup stays instant.
        _ = Task.Run(async () =>
        {
            try
            {
                await _contextIndexer.IndexProfileAsync(profile, CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                LogImportFailed(_logger, "BackgroundIndex", ex);
            }
        }, CancellationToken.None);
    }

    [RelayCommand(CanExecute = nameof(CanExecuteActions))]
    private async Task ImportResumePdfAsync(CancellationToken cancellationToken)
    {
        string? filePath = _fileOpenDialogService.PickPdfOpenPath("Import Resume PDF");
        if (string.IsNullOrWhiteSpace(filePath))
        {
            return;
        }

        IsBusy = true;
        try
        {
            ImportedResumeResult result = await _importService.ImportResumeAsync(filePath, cancellationToken);
            ApplyResume(result.Resume);
            await PersistProfileAsync(cancellationToken);

            StatusMessage = result.FromCache
                ? $"Resume '{result.Document.FileName}' loaded instantly from cache and saved."
                : $"Resume '{result.Document.FileName}' imported, parsed, and saved.";
        }
        catch (Exception ex) when (ex is DocumentExtractionException or IOException or UnauthorizedAccessException)
        {
            LogImportFailed(_logger, "Resume", ex);
            StatusMessage = ex.Message;
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand(CanExecute = nameof(CanExecuteActions))]
    private async Task ImportJobDescriptionPdfAsync(CancellationToken cancellationToken)
    {
        string? filePath = _fileOpenDialogService.PickPdfOpenPath("Import Job Description PDF");
        if (string.IsNullOrWhiteSpace(filePath))
        {
            return;
        }

        IsBusy = true;
        try
        {
            ImportedJobDescriptionResult result = await _importService.ImportJobDescriptionAsync(filePath, cancellationToken);
            ApplyJobDescription(result.JobDescription);
            await PersistProfileAsync(cancellationToken);

            StatusMessage = result.FromCache
                ? $"Job description '{result.Document.FileName}' loaded instantly from cache and saved."
                : $"Job description '{result.Document.FileName}' imported, parsed, and saved.";
        }
        catch (Exception ex) when (ex is DocumentExtractionException or IOException or UnauthorizedAccessException)
        {
            LogImportFailed(_logger, "JobDescription", ex);
            StatusMessage = ex.Message;
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand(CanExecute = nameof(CanExecuteActions))]
    private async Task SaveProfileAsync(CancellationToken cancellationToken)
    {
        IsBusy = true;
        try
        {
            await PersistProfileAsync(cancellationToken);
            StatusMessage = "Candidate profile changes saved locally.";
        }
        finally
        {
            IsBusy = false;
        }
    }

    private void ApplyResume(ParsedResume resume)
    {
        if (string.IsNullOrWhiteSpace(DisplayName) && !string.IsNullOrWhiteSpace(resume.CandidateName))
        {
            DisplayName = resume.CandidateName;
        }

        ResumeSummary = resume.Summary;
        ResumeExperience = resume.Experience;
        ResumeProjects = resume.Projects;
        ResumeSkills = resume.Skills;
        ResumeEducation = resume.Education;
        ResumeCertifications = resume.Certifications;
    }

    private void ApplyJobDescription(ParsedJobDescription job)
    {
        JobRole = job.Role;
        if (string.IsNullOrWhiteSpace(TargetRole) && !string.IsNullOrWhiteSpace(job.Role))
        {
            TargetRole = job.Role;
        }

        JobRequiredSkills = job.RequiredSkills;
        JobNiceToHaveSkills = job.NiceToHaveSkills;
        JobResponsibilities = job.Responsibilities;
    }

    private async Task PersistProfileAsync(CancellationToken cancellationToken)
    {
        ParsedResume resume = new(
            string.IsNullOrWhiteSpace(DisplayName) ? null : DisplayName.Trim(),
            ResumeSummary.Trim(),
            ResumeExperience.Trim(),
            ResumeProjects.Trim(),
            ResumeSkills.Trim(),
            ResumeEducation.Trim(),
            ResumeCertifications.Trim());

        ParsedJobDescription job = new(
            JobRole.Trim(),
            JobRequiredSkills.Trim(),
            JobNiceToHaveSkills.Trim(),
            JobResponsibilities.Trim());

        CandidateProfile profile = new(
            DisplayName.Trim(),
            TargetRole.Trim(),
            string.IsNullOrWhiteSpace(TargetCompany) ? null : TargetCompany.Trim(),
            string.IsNullOrWhiteSpace(ResumeSummary) ? null : ResumeSummary.Trim(),
            DateTimeOffset.UtcNow,
            resume,
            job);

        await _settingsRepository.SaveProfileAsync(profile, cancellationToken);
        await _contextIndexer.IndexProfileAsync(profile, cancellationToken);
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Failed to import {DocumentKind} PDF.")]
    private static partial void LogImportFailed(ILogger logger, string documentKind, Exception exception);
}
