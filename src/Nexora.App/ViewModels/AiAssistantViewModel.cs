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
/// Manages OpenRouter (default: LiquidAI LFM3-1.7B), Groq, and local Ollama settings
/// with DPAPI-encrypted API key storage.
/// </summary>
public sealed partial class AiAssistantViewModel : ObservableObject
{
    private readonly IAiSettingsService _aiSettingsService;
    private readonly ILanguageModel _languageModel;
    private readonly IUiDispatcher _uiDispatcher;
    private readonly ILogger<AiAssistantViewModel> _logger;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsG4fSelected))]
    [NotifyPropertyChangedFor(nameof(IsOpenRouterSelected))]
    [NotifyPropertyChangedFor(nameof(IsOllamaSelected))]
    [NotifyPropertyChangedFor(nameof(IsGroqSelected))]
    private LlmProviderKind _selectedProvider = LlmProviderKind.G4f;

    [ObservableProperty]
    private string _g4fBaseUrl = "https://g4f.space/v1";

    [ObservableProperty]
    private string _g4fModel = "auto";

    [ObservableProperty]
    private string _g4fApiKeyInput = string.Empty;

    [ObservableProperty]
    private bool _hasSavedG4fKey;

    [ObservableProperty]
    private string _openRouterModel = "liquid/lfm-3-1.7b:free";

    [ObservableProperty]
    private string _openRouterApiKeyInput = string.Empty;

    [ObservableProperty]
    private bool _hasSavedOpenRouterKey;

    [ObservableProperty]
    private string _ollamaBaseUrl = "http://localhost:11434";

    [ObservableProperty]
    private string _ollamaModel = "qwen2.5-coder:1.5b";

    [ObservableProperty]
    private string _groqModel = "qwen/qwen3.8-27b";

    [ObservableProperty]
    private string _groqApiKeyInput = string.Empty;

    [ObservableProperty]
    private bool _hasSavedGroqKey;

    [ObservableProperty]
    private bool _allowCloudInference;

    [ObservableProperty]
    private string _customSystemPrompt = AiProviderSettings.DefaultSystemContext;

    [ObservableProperty]
    private string _questionText = string.Empty;

    [ObservableProperty]
    private string _answerText = string.Empty;

    [ObservableProperty]
    private string _evidenceSummary = "Direct Q&A mode.";

    [ObservableProperty]
    private string _statusMessage = "Paste your OpenRouter API key below, enable cloud opt-in, and click Save AI Settings.";

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SaveSettingsCommand))]
    [NotifyCanExecuteChangedFor(nameof(ClearG4fKeyCommand))]
    [NotifyCanExecuteChangedFor(nameof(ClearGroqKeyCommand))]
    [NotifyCanExecuteChangedFor(nameof(ClearOpenRouterKeyCommand))]
    [NotifyCanExecuteChangedFor(nameof(GenerateAnswerCommand))]
    private bool _isBusy;

    public AiAssistantViewModel(
        IAiSettingsService aiSettingsService,
        ILanguageModel languageModel,
        IUiDispatcher uiDispatcher,
        ILogger<AiAssistantViewModel> logger)
    {
        _aiSettingsService = aiSettingsService ?? throw new ArgumentNullException(nameof(aiSettingsService));
        _languageModel = languageModel ?? throw new ArgumentNullException(nameof(languageModel));
        _uiDispatcher = uiDispatcher ?? throw new ArgumentNullException(nameof(uiDispatcher));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    public IReadOnlyList<LlmProviderKind> AvailableProviders { get; } =
    [
        LlmProviderKind.G4f,
        LlmProviderKind.OpenRouter,
        LlmProviderKind.Ollama
    ];

    public IReadOnlyList<string> SuggestedG4fEndpoints { get; } =
    [
        "https://g4f.space/v1",
        "http://localhost:1337/v1"
    ];

    public IReadOnlyList<string> SuggestedG4fModels { get; } =
    [
        "auto",
        "deepseek-v4.1-flash-1214",
        "nvidia/nemotron-3.5-super-vl-120b-a12b",
        "openai/gpt-oss-120b",
        "qwen/qwen4-35b-a3b"
    ];

    public IReadOnlyList<string> SuggestedOpenRouterModels { get; } =
    [
        "liquid/lfm-3-1.7b:free"
    ];

    public IReadOnlyList<string> SuggestedOllamaModels { get; } =
    [
        "qwen2.5-coder:1.5b",
        "qwen3.5:4b"
    ];

    public IReadOnlyList<string> SuggestedGroqModels { get; } =
    [
        "qwen/qwen3.8-27b",
        "openai/gpt-oss-120b",
        "openai/gpt-oss-20b",
        "llama-3.3-70b-versatile",
        "llama-3.1-8b-instant"
    ];

    public ObservableCollection<string> CitedSources { get; } = [];

    public bool IsG4fSelected
    {
        get => SelectedProvider == LlmProviderKind.G4f;
        set
        {
            if (value)
            {
                SelectedProvider = LlmProviderKind.G4f;
            }
        }
    }

    public bool IsOpenRouterSelected
    {
        get => SelectedProvider == LlmProviderKind.OpenRouter;
        set
        {
            if (value)
            {
                SelectedProvider = LlmProviderKind.OpenRouter;
            }
        }
    }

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
        G4fBaseUrl = settings.G4fBaseUrl;
        G4fModel = settings.G4fModel;
        OpenRouterModel = settings.OpenRouterModel;
        OllamaBaseUrl = settings.OllamaBaseUrl;
        OllamaModel = settings.OllamaModel;
        GroqModel = settings.GroqModel;
        AllowCloudInference = settings.AllowCloudInference;
        CustomSystemPrompt = string.IsNullOrWhiteSpace(settings.CustomSystemPrompt)
            ? AiProviderSettings.DefaultSystemContext
            : settings.CustomSystemPrompt;
        HasSavedG4fKey = await _aiSettingsService.HasG4fApiKeyAsync(cancellationToken);
        HasSavedOpenRouterKey = await _aiSettingsService.HasOpenRouterApiKeyAsync(cancellationToken);
        HasSavedGroqKey = await _aiSettingsService.HasGroqApiKeyAsync(cancellationToken);
    }

    [RelayCommand(CanExecute = nameof(CanExecute))]
    private async Task SaveSettingsAsync(CancellationToken cancellationToken)
    {
        IsBusy = true;
        try
        {
            await SaveSettingsCoreWithoutBusyAsync(cancellationToken);

            StatusMessage = SelectedProvider switch
            {
                LlmProviderKind.G4f => IsLoopbackUrl(G4fBaseUrl) || (AllowCloudInference && HasSavedG4fKey)
                    ? $"Saved G4F settings (model: {G4fModel}). Ready to answer."
                    : "Saved G4F settings. Paste your free g4f.dev key and enable cloud opt-in (or use http://localhost:1337/v1).",
                LlmProviderKind.OpenRouter => AllowCloudInference && HasSavedOpenRouterKey
                    ? $"Saved OpenRouter API settings (model: {OpenRouterModel}). Ready without Ollama."
                    : "Saved OpenRouter settings. Paste your OpenRouter API key and check the cloud opt-in box before generating.",
                LlmProviderKind.Groq => AllowCloudInference && HasSavedGroqKey
                    ? $"Saved Groq settings (model: {GroqModel}). Ready to answer directly without Ollama."
                    : "Saved Groq settings. Make sure both your Groq API key and cloud opt-in checkbox are enabled before generating.",
                _ => $"Saved local Ollama settings (model: {OllamaModel})."
            };
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private void ResetDefaultContext() => CustomSystemPrompt = AiProviderSettings.DefaultSystemContext;

    [RelayCommand(CanExecute = nameof(CanExecute))]
    private async Task ClearG4fKeyAsync(CancellationToken cancellationToken)
    {
        IsBusy = true;
        try
        {
            await _aiSettingsService.SaveG4fApiKeyAsync(null, cancellationToken);
            G4fApiKeyInput = string.Empty;
            HasSavedG4fKey = await _aiSettingsService.HasG4fApiKeyAsync(cancellationToken);
            StatusMessage = "Removed stored G4F API key.";
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand(CanExecute = nameof(CanExecute))]
    private async Task ClearOpenRouterKeyAsync(CancellationToken cancellationToken)
    {
        IsBusy = true;
        try
        {
            await _aiSettingsService.SaveOpenRouterApiKeyAsync(null, cancellationToken);
            OpenRouterApiKeyInput = string.Empty;
            HasSavedOpenRouterKey = await _aiSettingsService.HasOpenRouterApiKeyAsync(cancellationToken);
            StatusMessage = "Removed stored OpenRouter API key.";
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
            StatusMessage = "Enter a question first.";
            return;
        }

        IsBusy = true;
        AnswerText = string.Empty;
        CitedSources.Clear();

        try
        {
            await SaveSettingsCoreWithoutBusyAsync(cancellationToken);

            QuestionClassification classification = new(QuestionCategory.Technical, 1.0, []);
            EvidenceSummary = "Direct Q&A mode.";

            LanguageModelRequest request = new(
                QuestionText,
                classification,
                [],
                Profile: null);

            StringBuilder buffer = new();
            await foreach (string token in _languageModel.StreamAnswerAsync(request, cancellationToken).ConfigureAwait(false))
            {
                buffer.Append(token);
                string snapshot = buffer.ToString();
                _uiDispatcher.Invoke(() => AnswerText = snapshot);
            }

            _uiDispatcher.Invoke(() =>
            {
                StatusMessage = SelectedProvider switch
                {
                    LlmProviderKind.G4f => $"Generated answer via G4F ({G4fModel}).",
                    LlmProviderKind.OpenRouter => $"Generated answer via OpenRouter ({OpenRouterModel}).",
                    LlmProviderKind.Groq => $"Generated answer via Groq ({GroqModel}).",
                    _ => $"Generated answer via local Ollama ({OllamaModel})."
                };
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
        // Explicitly pasting a cloud API key implies user intent to allow inference for that provider.
        if (!AllowCloudInference
            && ((IsG4fSelected && !string.IsNullOrWhiteSpace(G4fApiKeyInput))
                || (IsGroqSelected && !string.IsNullOrWhiteSpace(GroqApiKeyInput))
                || (IsOpenRouterSelected && !string.IsNullOrWhiteSpace(OpenRouterApiKeyInput))))
        {
            AllowCloudInference = true;
        }

        AiProviderSettings updated = BuildProviderSettings();
        await _aiSettingsService.SaveSettingsAsync(updated, cancellationToken);

        if (!string.IsNullOrWhiteSpace(G4fApiKeyInput))
        {
            await _aiSettingsService.SaveG4fApiKeyAsync(G4fApiKeyInput, cancellationToken);
            G4fApiKeyInput = string.Empty;
        }

        if (!string.IsNullOrWhiteSpace(OpenRouterApiKeyInput))
        {
            await _aiSettingsService.SaveOpenRouterApiKeyAsync(OpenRouterApiKeyInput, cancellationToken);
            OpenRouterApiKeyInput = string.Empty;
        }

        if (!string.IsNullOrWhiteSpace(GroqApiKeyInput))
        {
            await _aiSettingsService.SaveGroqApiKeyAsync(GroqApiKeyInput, cancellationToken);
            GroqApiKeyInput = string.Empty;
        }

        HasSavedG4fKey = await _aiSettingsService.HasG4fApiKeyAsync(cancellationToken);
        HasSavedOpenRouterKey = await _aiSettingsService.HasOpenRouterApiKeyAsync(cancellationToken);
        HasSavedGroqKey = await _aiSettingsService.HasGroqApiKeyAsync(cancellationToken);
    }

    private AiProviderSettings BuildProviderSettings() =>
        new(
            SelectedProvider,
            string.IsNullOrWhiteSpace(OllamaBaseUrl) ? "http://localhost:11434" : OllamaBaseUrl.Trim(),
            string.IsNullOrWhiteSpace(OllamaModel) ? "qwen2.5-coder:1.5b" : OllamaModel.Trim(),
            "https://api.groq.com/openai/v1",
            string.IsNullOrWhiteSpace(GroqModel) ? "qwen/qwen3.8-27b" : GroqModel.Trim(),
            AllowCloudInference,
            "https://openrouter.ai/api/v1",
            string.IsNullOrWhiteSpace(OpenRouterModel) ? "liquid/lfm-3-1.7b:free" : OpenRouterModel.Trim(),
            string.IsNullOrWhiteSpace(CustomSystemPrompt) ? null : CustomSystemPrompt.Trim(),
            string.IsNullOrWhiteSpace(G4fBaseUrl) ? "https://g4f.space/v1" : G4fBaseUrl.Trim(),
            string.IsNullOrWhiteSpace(G4fModel) ? "auto" : G4fModel.Trim());

    private static bool IsLoopbackUrl(string baseUrl) =>
        Uri.TryCreate(baseUrl, UriKind.Absolute, out Uri? uri) && uri.IsLoopback;

    [LoggerMessage(Level = LogLevel.Warning, Message = "Language model generation failed for provider {Provider}.")]
    private static partial void LogGenerationFailed(ILogger logger, LlmProviderKind provider, Exception exception);
}
