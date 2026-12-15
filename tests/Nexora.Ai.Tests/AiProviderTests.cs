using System.Net;
using System.Text;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Nexora.Ai.Prompts;
using Nexora.Ai.Providers;
using Nexora.Ai.Security;
using Nexora.Ai.Settings;
using Nexora.Core.Abstractions;
using Nexora.Core.Models;
using NSubstitute;

namespace Nexora.Ai.Tests;

public sealed class AiProviderTests
{
    [Fact]
    public async Task AiSettingsService_ShouldProtectGroqKeyWithDpapiAndNeverStorePlaintext()
    {
        Dictionary<string, string> store = [];
        ISettingsRepository repo = Substitute.For<ISettingsRepository>();
        repo.SetSettingAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                store[call.ArgAt<string>(0)] = call.ArgAt<string>(1);
                return Task.CompletedTask;
            });
        repo.GetSettingAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(call => store.TryGetValue(call.ArgAt<string>(0), out string? val) ? val : null);
        repo.RemoveSettingAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                store.Remove(call.ArgAt<string>(0));
                return Task.CompletedTask;
            });

        AiSettingsService service = new(repo, new DpapiSecretProtector());
        const string secretKey = "gsk_super_secret_test_key";

        await service.SaveGroqApiKeyAsync(secretKey);

        store[AiSettingsService.GroqApiKeySettingKey].Should().NotContain(secretKey);
        (await service.GetGroqApiKeyAsync()).Should().Be(secretKey);

        await service.SaveGroqApiKeyAsync(null);
        (await service.HasGroqApiKeyAsync()).Should().BeFalse();
    }

    [Fact]
    public async Task GroqLanguageModel_WhenCloudOptInDisabled_ShouldThrowWithoutCallingApi()
    {
        IAiSettingsService settings = Substitute.For<IAiSettingsService>();
        settings.GetSettingsAsync(Arg.Any<CancellationToken>())
            .Returns(new AiProviderSettings(ActiveProvider: LlmProviderKind.Groq, AllowCloudInference: false));
        settings.GetGroqApiKeyAsync(Arg.Any<CancellationToken>()).Returns("gsk_valid");

        int requestCount = 0;
        using HttpClient httpClient = new(new StubHttpMessageHandler(_ =>
        {
            requestCount++;
            return new HttpResponseMessage(HttpStatusCode.OK);
        }));

        using GroqLanguageModel model = new(settings, NullLogger<GroqLanguageModel>.Instance, httpClient);
        Func<Task> act = async () => await model.GenerateAnswerAsync(CreateSampleRequest());

        await act.Should().ThrowAsync<InvalidOperationException>().WithMessage("*opt-in*");
        requestCount.Should().Be(0);
    }

    [Fact]
    public async Task GroqLanguageModel_WhenEnabledAndKeyProvided_ShouldStreamAndRetryTransient429()
    {
        IAiSettingsService settings = Substitute.For<IAiSettingsService>();
        settings.GetSettingsAsync(Arg.Any<CancellationToken>())
            .Returns(new AiProviderSettings(
                ActiveProvider: LlmProviderKind.Groq,
                GroqModel: "llama-3.3-70b-versatile",
                AllowCloudInference: true));
        settings.GetGroqApiKeyAsync(Arg.Any<CancellationToken>()).Returns("gsk_live_key_123");

        int attempts = 0;
        string? capturedAuth = null;
        string? capturedPath = null;

        const string sseBody = """
            data: {"choices":[{"delta":{"content":"Built "}}]}

            data: {"choices":[{"delta":{"content":"with NAudio."}}]}

            data: [DONE]

            """;

        using HttpClient httpClient = new(new StubHttpMessageHandler(req =>
        {
            attempts++;
            capturedAuth = req.Headers.Authorization?.ToString();
            capturedPath = req.RequestUri?.AbsolutePath;

            if (attempts == 1)
            {
                return new HttpResponseMessage(HttpStatusCode.TooManyRequests);
            }

            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(sseBody, Encoding.UTF8, "text/event-stream")
            };
        }));

        using GroqLanguageModel model = new(settings, NullLogger<GroqLanguageModel>.Instance, httpClient);
        LanguageModelResponse response = await model.GenerateAnswerAsync(CreateSampleRequest());

        attempts.Should().Be(2);
        capturedAuth.Should().Be("Bearer gsk_live_key_123");
        capturedPath.Should().Be("/openai/v1/chat/completions");
        response.Provider.Should().Be(LlmProviderKind.Groq);
        response.ModelName.Should().Be("llama-3.3-70b-versatile");
        response.AnswerText.Should().Be("Built with NAudio.");
        response.HasMissingInformation.Should().BeFalse();
    }

    [Fact]
    public async Task RoutingLanguageModel_ShouldSwitchDirectlyToGroqWithoutOllamaRunning()
    {
        IAiSettingsService settings = Substitute.For<IAiSettingsService>();
        settings.GetSettingsAsync(Arg.Any<CancellationToken>())
            .Returns(new AiProviderSettings(
                ActiveProvider: LlmProviderKind.Groq,
                AllowCloudInference: true));
        settings.GetGroqApiKeyAsync(Arg.Any<CancellationToken>()).Returns("gsk_direct");

        // Offline Ollama client (would fail if touched).
        using HttpClient offlineOllamaClient = new(new StubHttpMessageHandler(_ => throw new HttpRequestException("Ollama not installed")));
        using OllamaChatLanguageModel ollama = new(settings, NullLogger<OllamaChatLanguageModel>.Instance, offlineOllamaClient);

        const string sseBody = "data: {\"choices\":[{\"delta\":{\"content\":\"Direct Groq reply.\"}}]}\n\ndata: [DONE]\n";
        using HttpClient groqClient = new(new StubHttpMessageHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(sseBody, Encoding.UTF8, "text/event-stream")
        }));
        using GroqLanguageModel groq = new(settings, NullLogger<GroqLanguageModel>.Instance, groqClient);

        RoutingLanguageModel router = new(settings, ollama, groq);
        LanguageModelResponse response = await router.GenerateAnswerAsync(CreateSampleRequest());

        response.Provider.Should().Be(LlmProviderKind.Groq);
        response.AnswerText.Should().Be("Direct Groq reply.");
    }

    [Fact]
    public void GroundedPromptBuilder_ShouldEnforceStrictGroundingAndDetectMissingEvidence()
    {
        LanguageModelRequest emptyEvidenceRequest = new(
            "Tell me about your Kubernetes clusters.",
            new QuestionClassification(QuestionCategory.Technical, 0.7, ["kubernetes"]),
            []);

        (string systemPrompt, string userPrompt) = GroundedPromptBuilder.Build(emptyEvidenceRequest);

        systemPrompt.Should().Contain("NEVER invent");
        userPrompt.Should().Contain("No matching evidence");
        GroundedPromptBuilder.DetectMissingInformation("Kubernetes is not mentioned.", []).Should().BeTrue();
    }

    private static LanguageModelRequest CreateSampleRequest() =>
        new(
            "Tell me about Nexora.",
            new QuestionClassification(QuestionCategory.ProjectDeepDive, 0.85, ["project"]),
            [
                new RetrievedContextChunk(
                    Guid.NewGuid(),
                    "Nexora uses NAudio WASAPI for dual-stream capture.",
                    "Resume • Projects",
                    "Projects",
                    "Nexora",
                    "2026 - Present",
                    0.9,
                    0.0,
                    0.9,
                    0.9)
            ]);

    private sealed class StubHttpMessageHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, HttpResponseMessage> _responder;

        public StubHttpMessageHandler(Func<HttpRequestMessage, HttpResponseMessage> responder)
        {
            _responder = responder;
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(_responder(request));
    }
}
