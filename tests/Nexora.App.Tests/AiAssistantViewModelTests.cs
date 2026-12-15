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
        IContextRetriever retriever = Substitute.For<IContextRetriever>();
        ISettingsRepository settings = Substitute.For<ISettingsRepository>();
        ILanguageModel languageModel = Substitute.For<ILanguageModel>();

        aiSettings.HasGroqApiKeyAsync(Arg.Any<CancellationToken>()).Returns(true);

        AiAssistantViewModel vm = new(
            aiSettings,
            retriever,
            settings,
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
    public async Task GenerateAnswer_ShouldRetrieveEvidenceAndStreamTokens()
    {
        IAiSettingsService aiSettings = Substitute.For<IAiSettingsService>();
        IContextRetriever retriever = Substitute.For<IContextRetriever>();
        ISettingsRepository settings = Substitute.For<ISettingsRepository>();
        ILanguageModel languageModel = Substitute.For<ILanguageModel>();

        aiSettings.HasGroqApiKeyAsync(Arg.Any<CancellationToken>()).Returns(true);

        RetrievedContextChunk chunk = new(
            Guid.NewGuid(),
            "Nexora uses NAudio WASAPI.",
            "Resume • Projects",
            "Projects",
            "Nexora",
            "2026 - Present",
            0.9,
            0.0,
            0.9,
            0.9);

        retriever.RetrieveAsync("Tell me about Nexora", 5, Arg.Any<CancellationToken>())
            .Returns(new RetrievalResult(
                "Tell me about Nexora",
                new QuestionClassification(QuestionCategory.ProjectDeepDive, 0.85, ["project"]),
                [chunk],
                UsedVectorSearch: false));

        languageModel.StreamAnswerAsync(Arg.Any<LanguageModelRequest>(), Arg.Any<CancellationToken>())
            .Returns(StreamTokens("Nexora ", "captures ", "WASAPI audio."));

        AiAssistantViewModel vm = new(
            aiSettings,
            retriever,
            settings,
            languageModel,
            new ImmediateDispatcher(),
            NullLogger<AiAssistantViewModel>.Instance)
        {
            IsGroqSelected = true,
            AllowCloudInference = true,
            QuestionText = "Tell me about Nexora"
        };

        await vm.GenerateAnswerCommand.ExecuteAsync(null);

        vm.AnswerText.Should().Be("Nexora captures WASAPI audio.");
        vm.CitedSources.Should().ContainSingle().Which.Should().Be("Resume • Projects");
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
