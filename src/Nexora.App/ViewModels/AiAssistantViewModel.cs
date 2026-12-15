using System.Collections.ObjectModel;
using System.Text;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using Nexora.App.Services;
using Nexora.Core.Abstractions;
using Nexora.Core.Models;

namespace Nexora.App.ViewModels;

/// <summary>
/// Manages local Ollama vs direct Groq API settings (with DPAPI key storage and explicit opt-in)
/// and streams strictly grounded answers from retrieved profile evidence.
/// </summary>
public sealed partial class AiAssistantViewModel : ObservableObject
{
    private readonly IAiSettingsService _aiSettingsService;
    private readonly IContextRetriever _retriever;
    private readonly ISettingsRepository _settingsRepository;
    private readonly ILanguageModel _languageModel;
    private readonly IUiDispatcher _uiDispatcher;
    private readonly ILogger<AiAssistantViewModel> _logger;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsOllamaSelected))]
    [NotifyPropertyChangedFor(nameof(IsGroqSelected))]
    private LlmProviderKind _selectedProvider = LlmProviderKind.Ollama;

    [ObservableProperty]
    private string _ollamaBaseUrl = "http://localhost:11434";

    [ObservableProperty]
    private string _ollamaModel = "llama3.2";

    [ObservableProperty]
    private string _groqModel = "llama-3.3-70b-versatile";

    [ObservableProperty]
    private string _groqApiKeyInput = string.Empty;

    [ObservableProperty]
    private bool _hasSavedGroqKey;

    [ObservableProperty]
    private bool _allowCloudInference;

    [ObservableProperty]
    private string _questionText = string.Empty;

    [ObservableProperty]
    private string _answerText = string.Empty;

    [ObservableProperty]
    private string _evidenceSummary = "No answer generated yet.";

    [ObservableProperty]
    private string _statusMessage = "Local Ollama is default. To run without Ollama, select Groq, add your API key, and enable cloud opt-in.";

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SaveSettingsCommand))]
    [NotifyCanExecuteChangedFor(nameof(ClearGroqKeyCommand))]
    [NotifyCanExecuteChangedFor(nameof(GenerateAnswerCommand))]
    private bool _isBusy;

    public AiAssistantViewModel(
        IAiSettingsService aiSettingsService,
        IContextRetriever retriever,
        ISettingsRepository settingsRepository,
        ILanguageModel languageModel,
        IUiDispatcher uiDispatcher,
        ILogger<AiAssistantViewModel> logger)
    {
        _aiSettingsService = aiSettingsService ?? throw new ArgumentNullException(nameof(aiSettingsService));
        _retriever = retriever ?? throw new ArgumentNullException(nameof(retriever));
        _settingsRepository = settingsRepository ?? throw new ArgumentNullException(nameof(settingsRepository));
        _languageModel = languageModel ?? throw new ArgumentNullException(nameof(languageModel));
        _uiDispatcher = uiDispatcher ?? throw new ArgumentNullException(nameof(uiDispatcher));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    public IReadOnlyList<LlmProviderKind> AvailableProviders { get; } =
    [
        LlmProviderKind.Ollama,
        LlmProviderKind.Groq
    ];

    public IReadOnlyList<string> SuggestedGroqModels { get; } =
    [
        "llama-3.3-70b-versatile",
        "llama-3.1-8b-instant",
        "mixtral-8x7b-32768"
    ];

    public ObservableCollection<string> CitedSources { get; } = [];

    public bool IsOllamaSelected
    {
        get => SelectedProvider == LlmProviderKind.Ollama;
        set
        {
            if (value)
            {
                SelectedProvider = LlmProviderKind.Ollama;
            }
        }
    }

    public bool IsGroqSelected
    {
        get => SelectedProvider == LlmProviderKind.Groq;
        set
        {
            if (value)
            {
                SelectedProvider = LlmProviderKind.Groq;
            }
        }
    }

    private bool CanExecute() => !IsBusy;

    [RelayCommand(CanExecute = nameof(CanExecute))]
    public async Task LoadSettingsAsync(CancellationToken cancellationToken)
    {
        AiProviderSettings settings = await _aiSettingsService.GetSettingsAsync(cancellationToken);
        SelectedProvider = settings.ActiveProvider;
        OllamaBaseUrl = settings.OllamaBaseUrl;
        OllamaModel = settings.OllamaModel;
        GroqModel = settings.GroqModel;
        AllowCloudInference = settings.AllowCloudInference;
        HasSavedGroqKey = await _aiSettingsService.HasGroqApiKeyAsync(cancellationToken);
    }

    [RelayCommand(CanExecute = nameof(CanExecute))]
    private async Task SaveSettingsAsync(CancellationToken cancellationToken)
    {
        IsBusy = true;
        try
        {
            AiProviderSettings updated = new(
                SelectedProvider,
                string.IsNullOrWhiteSpace(OllamaBaseUrl) ? "http://localhost:11434" : OllamaBaseUrl.Trim(),
                string.IsNullOrWhiteSpace(OllamaModel) ? "llama3.2" : OllamaModel.Trim(),
                "https://api.groq.com/openai/v1",
                string.IsNullOrWhiteSpace(GroqModel) ? "llama-3.3-70b-versatile" : GroqModel.Trim(),
                AllowCloudInference);

            await _aiSettingsService.SaveSettingsAsync(updated, cancellationToken);

            if (!string.IsNullOrWhiteSpace(GroqApiKeyInput))
            {
                await _aiSettingsService.SaveGroqApiKeyAsync(GroqApiKeyInput, cancellationToken);
                GroqApiKeyInput = string.Empty;
            }

            HasSavedGroqKey = await _aiSettingsService.HasGroqApiKeyAsync(cancellationToken);

            StatusMessage = SelectedProvider == LlmProviderKind.Groq
                ? (AllowCloudInference && HasSavedGroqKey
                    ? $"Saved Groq settings (model: {updated.GroqModel}). Ready to answer directly without Ollama."
                    : "Saved Groq settings. Make sure both your Groq API key and cloud opt-in checkbox are enabled before generating.")
                : $"Saved local Ollama settings (model: {updated.OllamaModel}).";
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand(CanExecute = nameof(CanExecute))]
    private async Task ClearGroqKeyAsync(CancellationToken cancellationToken)
    {
        IsBusy = true;
        try
        {
            await _aiSettingsService.SaveGroqApiKeyAsync(null, cancellationToken);
            GroqApiKeyInput = string.Empty;
            HasSavedGroqKey = await _aiSettingsService.HasGroqApiKeyAsync(cancellationToken);
            StatusMessage = "Removed stored Groq API key.";
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand(CanExecute = nameof(CanExecute))]
    private async Task GenerateAnswerAsync(CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(QuestionText))
        {
            StatusMessage = "Enter an interview question first.";
            return;
        }

        IsBusy = true;
        AnswerText = string.Empty;
        CitedSources.Clear();

        try
        {
            // Persist unsaved edits on provider/model/key before calling the model.
            await SaveSettingsCoreWithoutBusyAsync(cancellationToken);

            RetrievalResult retrieval = await _retriever.RetrieveAsync(QuestionText, topK: 5, cancellationToken);
            CandidateProfile? profile = await _settingsRepository.GetProfileAsync(cancellationToken);

            foreach (string source in retrieval.Chunks.Select(c => c.SourceLabel).Distinct(StringComparer.Ordinal))
            {
                CitedSources.Add(source);
            }

            EvidenceSummary = retrieval.Chunks.Count == 0
                ? $"Category: {retrieval.Classification.Category} | No matching profile evidence found."
                : $"Category: {retrieval.Classification.Category} | {retrieval.Chunks.Count} evidence chunks (top confidence {retrieval.Chunks[0].Confidence:P0})";

            LanguageModelRequest request = new(
                QuestionText,
                retrieval.Classification,
                retrieval.Chunks,
                profile);

            StringBuilder buffer = new();
            await foreach (string token in _languageModel.StreamAnswerAsync(request, cancellationToken).ConfigureAwait(false))
            {
                buffer.Append(token);
                string snapshot = buffer.ToString();
                _uiDispatcher.Invoke(() => AnswerText = snapshot);
            }

            _uiDispatcher.Invoke(() =>
            {
                StatusMessage = SelectedProvider == LlmProviderKind.Groq
                    ? $"Generated grounded answer via Groq ({GroqModel})."
                    : $"Generated grounded answer via local Ollama ({OllamaModel}).";
            });
        }
        catch (Exception ex) when (ex is InvalidOperationException or TimeoutException)
        {
            LogGenerationFailed(_logger, SelectedProvider, ex);
            _uiDispatcher.Invoke(() => StatusMessage = ex.Message);
        }
        finally
        {
            _uiDispatcher.Invoke(() => IsBusy = false);
        }
    }

    private async Task SaveSettingsCoreWithoutBusyAsync(CancellationToken cancellationToken)
    {
        AiProviderSettings updated = new(
            SelectedProvider,
            string.IsNullOrWhiteSpace(OllamaBaseUrl) ? "http://localhost:11434" : OllamaBaseUrl.Trim(),
            string.IsNullOrWhiteSpace(OllamaModel) ? "llama3.2" : OllamaModel.Trim(),
            "https://api.groq.com/openai/v1",
            string.IsNullOrWhiteSpace(GroqModel) ? "llama-3.3-70b-versatile" : GroqModel.Trim(),
            AllowCloudInference);

        await _aiSettingsService.SaveSettingsAsync(updated, cancellationToken);

        if (!string.IsNullOrWhiteSpace(GroqApiKeyInput))
        {
            await _aiSettingsService.SaveGroqApiKeyAsync(GroqApiKeyInput, cancellationToken);
            GroqApiKeyInput = string.Empty;
            HasSavedGroqKey = await _aiSettingsService.HasGroqApiKeyAsync(cancellationToken);
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Language model generation failed for provider {Provider}.")]
    private static partial void LogGenerationFailed(ILogger logger, LlmProviderKind provider, Exception exception);
}
