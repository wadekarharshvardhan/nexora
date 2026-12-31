using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Nexora.App.Services;
using Nexora.App.ViewModels;
using Nexora.Core.Abstractions;
using Nexora.Core.Models;
using NSubstitute;

namespace Nexora.App.Tests;

public sealed class AiAssistantViewModelTests
{
    [Fact]
    public async Task SaveSettings_WithGroqSelectedAndApiKey_ShouldPersistAndClearPlaintextInput()
    {
        IAiSettingsService aiSettings = Substitute.For<IAiSettingsService>();
        ILanguageModel languageModel = Substitute.For<ILanguageModel>();

        aiSettings.HasGroqApiKeyAsync(Arg.Any<CancellationToken>()).Returns(true);

        AiAssistantViewModel vm = new(
            aiSettings,
            languageModel,
            new ImmediateDispatcher(),
            NullLogger<AiAssistantViewModel>.Instance)
        {
            IsGroqSelected = true,
            GroqModel = "llama-3.3-70b-versatile",
            GroqApiKeyInput = "gsk_test_secret_123",
            AllowCloudInference = true
        };

        await vm.SaveSettingsCommand.ExecuteAsync(null);

        vm.GroqApiKeyInput.Should().BeEmpty();
        vm.HasSavedGroqKey.Should().BeTrue();
        await aiSettings.Received(1).SaveGroqApiKeyAsync("gsk_test_secret_123", Arg.Any<CancellationToken>());
        await aiSettings.Received(1).SaveSettingsAsync(
            Arg.Is<AiProviderSettings>(s =>
                s.ActiveProvider == LlmProviderKind.Groq &&
                s.GroqModel == "llama-3.3-70b-versatile" &&
                s.AllowCloudInference),
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task SaveSettings_WithG4fSelectedAndApiKey_ShouldPersistAndClearPlaintextInput()
    {
        IAiSettingsService aiSettings = Substitute.For<IAiSettingsService>();
        ILanguageModel languageModel = Substitute.For<ILanguageModel>();

        aiSettings.HasG4fApiKeyAsync(Arg.Any<CancellationToken>()).Returns(true);

        AiAssistantViewModel vm = new(
            aiSettings,
            languageModel,
            new ImmediateDispatcher(),
            NullLogger<AiAssistantViewModel>.Instance)
        {
            IsG4fSelected = true,
            G4fBaseUrl = "https://g4f.space/v1",
            G4fModel = "auto",
            G4fApiKeyInput = "g4f_test_secret_123",
            AllowCloudInference = false
        };

        await vm.SaveSettingsCommand.ExecuteAsync(null);

        vm.G4fApiKeyInput.Should().BeEmpty();
        vm.HasSavedG4fKey.Should().BeTrue();
        vm.AllowCloudInference.Should().BeTrue();
        await aiSettings.Received(1).SaveG4fApiKeyAsync("g4f_test_secret_123", Arg.Any<CancellationToken>());
        await aiSettings.Received(1).SaveSettingsAsync(
            Arg.Is<AiProviderSettings>(s =>
                s.ActiveProvider == LlmProviderKind.G4f &&
                s.G4fBaseUrl == "https://g4f.space/v1" &&
                s.G4fModel == "auto" &&
                s.AllowCloudInference),
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task GenerateAnswer_ShouldStreamTokensDirectlyWithoutProfileOrPdfContext()
    {
        IAiSettingsService aiSettings = Substitute.For<IAiSettingsService>();
        ILanguageModel languageModel = Substitute.For<ILanguageModel>();

        aiSettings.HasGroqApiKeyAsync(Arg.Any<CancellationToken>()).Returns(true);

        languageModel.StreamAnswerAsync(
                Arg.Is<LanguageModelRequest>(r => r.Question == "Explain binary search" && r.Profile == null && r.GroundedChunks.Count == 0),
                Arg.Any<CancellationToken>())
            .Returns(StreamTokens("Binary ", "search halves ", "the range."));

        AiAssistantViewModel vm = new(
            aiSettings,
            languageModel,
            new ImmediateDispatcher(),
            NullLogger<AiAssistantViewModel>.Instance)
        {
            IsGroqSelected = true,
            AllowCloudInference = true,
            QuestionText = "Explain binary search"
        };

        await vm.GenerateAnswerCommand.ExecuteAsync(null);

        vm.AnswerText.Should().Be("Binary search halves the range.");
        vm.CitedSources.Should().BeEmpty();
    }

    [Fact]
    public async Task SaveSettings_WithOpenRouterSelectedAndApiKey_ShouldPersistAndClearPlaintextInput()
    {
        IAiSettingsService aiSettings = Substitute.For<IAiSettingsService>();
        ILanguageModel languageModel = Substitute.For<ILanguageModel>();

        aiSettings.HasOpenRouterApiKeyAsync(Arg.Any<CancellationToken>()).Returns(true);

        AiAssistantViewModel vm = new(
            aiSettings,
            languageModel,
            new ImmediateDispatcher(),
            NullLogger<AiAssistantViewModel>.Instance)
        {
            IsOpenRouterSelected = true,
            OpenRouterModel = "liquid/lfm-3-1.7b:free",
            OpenRouterApiKeyInput = "sk-or-v1-secret-abc",
            AllowCloudInference = true
        };

        await vm.SaveSettingsCommand.ExecuteAsync(null);

        vm.OpenRouterApiKeyInput.Should().BeEmpty();
        vm.HasSavedOpenRouterKey.Should().BeTrue();
        await aiSettings.Received(1).SaveOpenRouterApiKeyAsync("sk-or-v1-secret-abc", Arg.Any<CancellationToken>());
        await aiSettings.Received(1).SaveSettingsAsync(
            Arg.Is<AiProviderSettings>(s =>
                s.ActiveProvider == LlmProviderKind.OpenRouter &&
                s.OpenRouterModel == "liquid/lfm-3-1.7b:free" &&
                s.AllowCloudInference),
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task CustomSystemPrompt_ShouldSaveAndResetToDefaultPythonContext()
    {
        IAiSettingsService aiSettings = Substitute.For<IAiSettingsService>();
        ILanguageModel languageModel = Substitute.For<ILanguageModel>();

        AiAssistantViewModel vm = new(
            aiSettings,
            languageModel,
            new ImmediateDispatcher(),
            NullLogger<AiAssistantViewModel>.Instance);

        vm.CustomSystemPrompt.Should().Contain("Python");
        vm.CustomSystemPrompt.Should().Contain("O(n)");

        vm.CustomSystemPrompt = "Custom short Python context";
        await vm.SaveSettingsCommand.ExecuteAsync(null);

        await aiSettings.Received(1).SaveSettingsAsync(
            Arg.Is<AiProviderSettings>(s => s.CustomSystemPrompt == "Custom short Python context"),
            Arg.Any<CancellationToken>());

        vm.ResetDefaultContextCommand.Execute(null);
        vm.CustomSystemPrompt.Should().Be(AiProviderSettings.DefaultSystemContext);
    }

    [Fact]
    public async Task RefreshAndPullOllamaModels_ShouldPopulateCatalogAndSaveSelectedModel()
    {
        IAiSettingsService aiSettings = Substitute.For<IAiSettingsService>();
        ILanguageModel languageModel = Substitute.For<ILanguageModel>();
        IOllamaModelManager modelManager = Substitute.For<IOllamaModelManager>();
        modelManager.ListInstalledModelsAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(["custom-llama:latest", "qwen2.5-coder:1.5b"]);

        AiAssistantViewModel vm = new(
            aiSettings,
            languageModel,
            new ImmediateDispatcher(),
            NullLogger<AiAssistantViewModel>.Instance,
            modelManager)
        {
            OllamaModel = "gemma3:4b"
        };

        await vm.RefreshOllamaModelsCommand.ExecuteAsync(null);
        vm.SuggestedOllamaModels.Should().Contain("custom-llama:latest");
        vm.SuggestedOllamaModels.Should().Contain("gemma3:4b");

        await vm.PullOllamaModelCommand.ExecuteAsync(null);
        await modelManager.Received(1).PullModelAsync(
            "http://localhost:11434",
            "gemma3:4b",
            Arg.Any<IProgress<OllamaModelPullProgress>?>(),
            Arg.Any<CancellationToken>());
        vm.SelectedProvider.Should().Be(LlmProviderKind.Ollama);
        vm.OllamaPullProgress.Should().Be(100);
    }

    private static async IAsyncEnumerable<string> StreamTokens(params string[] tokens)
    {
        foreach (string token in tokens)
        {
            await Task.Yield();
            yield return token;
        }
    }

    private sealed class ImmediateDispatcher : IUiDispatcher
    {
        public void Invoke(Action action) => action();
    }
}
