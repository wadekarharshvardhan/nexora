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
