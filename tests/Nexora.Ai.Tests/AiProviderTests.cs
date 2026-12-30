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
    public void GroundedPromptBuilder_ShouldPreventHallucinationsAndOmitProfileData()
    {
        CandidateProfile fakeProfile = new(
            "Jane Doe",
            "Staff Engineer",
            "Acme Corp",
            "Should never appear",
            DateTimeOffset.UtcNow);

        LanguageModelRequest request = new(
            "What is statelessness in HTTP?",
            new QuestionClassification(QuestionCategory.Technical, 0.7, ["http"]),
            [],
            fakeProfile);

        (string systemPrompt, string userPrompt) = GroundedPromptBuilder.Build(request);

        systemPrompt.Should().Contain("NEVER invent");
        userPrompt.Should().NotContain("Jane Doe");
        userPrompt.Should().NotContain("Acme Corp");
        userPrompt.Should().Contain("What is statelessness in HTTP?");
    }

    [Fact]
    public async Task OllamaChatLanguageModel_ForQwen3Model_ShouldDisableThinkingAndStreamAnswer()
    {
        IAiSettingsService settings = Substitute.For<IAiSettingsService>();
        settings.GetSettingsAsync(Arg.Any<CancellationToken>())
            .Returns(new AiProviderSettings(ActiveProvider: LlmProviderKind.Ollama, OllamaModel: "qwen3.5:4b"));

        string? capturedBody = null;
        const string streamBody =
            """{"message":{"role":"assistant","content":"<!DOCTYPE html> "},"done":false}""" + "\n" +
            """{"message":{"role":"assistant","content":"declares HTML5."},"done":true}""" + "\n";

        using HttpClient httpClient = new(new AsyncStubHttpMessageHandler(async (req, ct) =>
        {
            capturedBody = await req.Content!.ReadAsStringAsync(ct);
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(streamBody, Encoding.UTF8, "application/x-ndjson")
            };
        }));

        using OllamaChatLanguageModel ollama = new(settings, NullLogger<OllamaChatLanguageModel>.Instance, httpClient);
        LanguageModelResponse response = await ollama.GenerateAnswerAsync(CreateSampleRequest());

        capturedBody.Should().Contain("\"think\":false");
        capturedBody.Should().Contain("\"num_predict\":512");
        response.AnswerText.Should().Be("<!DOCTYPE html> declares HTML5.");
    }

    [Fact]
    public async Task OllamaChatLanguageModel_WhenHttpClientTimesOut_ShouldThrowTimeoutException()
    {
        IAiSettingsService settings = Substitute.For<IAiSettingsService>();
        settings.GetSettingsAsync(Arg.Any<CancellationToken>())
            .Returns(new AiProviderSettings(ActiveProvider: LlmProviderKind.Ollama, OllamaModel: "qwen3.5:4b"));

        using HttpClient httpClient = new(new AsyncStubHttpMessageHandler(async (_, ct) =>
        {
            await Task.Delay(TimeSpan.FromSeconds(5), ct);
            return new HttpResponseMessage(HttpStatusCode.OK);
        }))
        {
            Timeout = TimeSpan.FromMilliseconds(50)
        };

        using OllamaChatLanguageModel ollama = new(settings, NullLogger<OllamaChatLanguageModel>.Instance, httpClient);
        Func<Task> act = async () => await ollama.GenerateAnswerAsync(CreateSampleRequest());

        await act.Should().ThrowAsync<TimeoutException>().WithMessage("*timed out*");
    }

    [Fact]
    public async Task AiSettingsService_ShouldProtectOpenRouterKeyWithDpapi()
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

        AiSettingsService service = new(repo, new DpapiSecretProtector());
        const string secretKey = "sk-or-v1-test-openrouter-secret";

        await service.SaveOpenRouterApiKeyAsync(secretKey);

        store[AiSettingsService.OpenRouterApiKeySettingKey].Should().NotContain(secretKey);
        (await service.GetOpenRouterApiKeyAsync()).Should().Be(secretKey);
        (await service.HasOpenRouterApiKeyAsync()).Should().BeTrue();
    }

    [Fact]
    public async Task AiSettingsService_ShouldReadKeyFromLocalConfigFallback()
    {
        ISettingsRepository repo = Substitute.For<ISettingsRepository>();
        string localCfg = Path.Combine(Path.GetTempPath(), $"nexora-local-cfg-{Guid.NewGuid():N}.json");
        await File.WriteAllTextAsync(localCfg, """{"Nexora":{"OpenRouterApiKey":"sk-or-v1-local-fallback"}}""");

        try
        {
            AiSettingsService service = new(repo, new DpapiSecretProtector(), localCfg);
            (await service.GetOpenRouterApiKeyAsync()).Should().Be("sk-or-v1-local-fallback");
            (await service.HasOpenRouterApiKeyAsync()).Should().BeTrue();
        }
        finally
        {
            File.Delete(localCfg);
        }
    }

    [Fact]
    public async Task AiSettingsService_WhenCustomSystemPromptUnset_ShouldLoadCandidateContextFromLocalConfig()
    {
        ISettingsRepository repo = Substitute.For<ISettingsRepository>();
        string localCfg = Path.Combine(Path.GetTempPath(), $"nexora-local-ctx-{Guid.NewGuid():N}.json");
        await File.WriteAllTextAsync(localCfg, """{"Nexora":{"CandidateContext":"Built 8D Aura with C# WPF."}}""");

        try
        {
            AiSettingsService service = new(repo, new DpapiSecretProtector(), localCfg);
            AiProviderSettings settings = await service.GetSettingsAsync();
            settings.CustomSystemPrompt.Should().Be("Built 8D Aura with C# WPF.");
        }
        finally
        {
            File.Delete(localCfg);
        }
    }

    [Fact]
    public async Task OpenRouterLanguageModel_WhenEnabledAndKeyProvided_ShouldStreamLfmAndSendHeaders()
    {
        IAiSettingsService settings = Substitute.For<IAiSettingsService>();
        settings.GetSettingsAsync(Arg.Any<CancellationToken>())
            .Returns(new AiProviderSettings(
                ActiveProvider: LlmProviderKind.OpenRouter,
                OpenRouterModel: "liquid/lfm-3-1.7b:free",
                AllowCloudInference: true));
        settings.GetOpenRouterApiKeyAsync(Arg.Any<CancellationToken>()).Returns("sk-or-v1-live");

        string? capturedAuth = null;
        string? capturedReferer = null;
        string? capturedBody = null;
        Uri? capturedUri = null;

        const string sseBody = """
            data: {"choices":[{"delta":{"content":"There are "}}]}

            data: {"choices":[{"delta":{"content":"3 r's."}}]}

            data: {"choices":[],"usage":{"completion_tokens_details":{"reasoning_tokens":0}}}

            data: [DONE]

            """;

        using HttpClient httpClient = new(new AsyncStubHttpMessageHandler(async (req, ct) =>
        {
            capturedUri = req.RequestUri;
            capturedAuth = req.Headers.Authorization?.ToString();
            capturedReferer = req.Headers.TryGetValues("HTTP-Referer", out IEnumerable<string>? values)
                ? values.FirstOrDefault()
                : null;
            capturedBody = await req.Content!.ReadAsStringAsync(ct);

            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(sseBody, Encoding.UTF8, "text/event-stream")
            };
        }));

        using OpenRouterLanguageModel model = new(settings, NullLogger<OpenRouterLanguageModel>.Instance, httpClient);
        LanguageModelResponse response = await model.GenerateAnswerAsync(CreateSampleRequest());

        capturedUri.Should().Be(new Uri("https://openrouter.ai/api/v1/chat/completions"));
        capturedAuth.Should().Be("Bearer sk-or-v1-live");
        capturedReferer.Should().NotBeNullOrWhiteSpace();
        capturedBody.Should().Contain("liquid/lfm-3-1.7b:free");
        response.Provider.Should().Be(LlmProviderKind.OpenRouter);
        response.ModelName.Should().Be("liquid/lfm-3-1.7b:free");
        response.AnswerText.Should().Be("There are 3 r's.");
    }

    [Fact]
    public async Task RoutingLanguageModel_ShouldRouteToOpenRouterWhenSelectedWithoutOllama()
    {
        IAiSettingsService settings = Substitute.For<IAiSettingsService>();
        settings.GetSettingsAsync(Arg.Any<CancellationToken>())
            .Returns(new AiProviderSettings(ActiveProvider: LlmProviderKind.OpenRouter, AllowCloudInference: true));
        settings.GetOpenRouterApiKeyAsync(Arg.Any<CancellationToken>()).Returns("sk-or-v1-route");

        using HttpClient offlineOllamaClient = new(new StubHttpMessageHandler(_ => throw new HttpRequestException("Ollama not running")));
        using OllamaChatLanguageModel ollama = new(settings, NullLogger<OllamaChatLanguageModel>.Instance, offlineOllamaClient);

        using HttpClient unusedGroq = new(new StubHttpMessageHandler(_ => throw new HttpRequestException("Groq unused")));
        using GroqLanguageModel groq = new(settings, NullLogger<GroqLanguageModel>.Instance, unusedGroq);

        const string sseBody = "data: {\"choices\":[{\"delta\":{\"content\":\"OpenRouter LFM3 reply.\"}}]}\n\ndata: [DONE]\n";
        using HttpClient openRouterClient = new(new StubHttpMessageHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(sseBody, Encoding.UTF8, "text/event-stream")
        }));
        using OpenRouterLanguageModel openRouter = new(settings, NullLogger<OpenRouterLanguageModel>.Instance, openRouterClient);

        RoutingLanguageModel router = new(settings, ollama, groq, openRouter);
        LanguageModelResponse response = await router.GenerateAnswerAsync(CreateSampleRequest());

        response.Provider.Should().Be(LlmProviderKind.OpenRouter);
        response.AnswerText.Should().Be("OpenRouter LFM3 reply.");
    }

    [Fact]
    public void GroundedPromptBuilder_ShouldUseDefaultPythonLinearComplexityContextAndAllowOverride()
    {
        LanguageModelRequest request = CreateSampleRequest();

        (string defaultSystem, _) = GroundedPromptBuilder.Build(request);
        defaultSystem.Should().Contain("Python");
        defaultSystem.Should().Contain("O(n)");
        defaultSystem.Should().Contain("LONG OR NOISY SPOKEN QUESTIONS");
        defaultSystem.Should().Contain("Direct Text Answer First");
        defaultSystem.Should().Contain("Further Interview-Ready Points");

        (string customSystem, _) = GroundedPromptBuilder.Build(request, "Built Kisan Vakil with Redis queues.");
        customSystem.Should().Contain("Built Kisan Vakil with Redis queues.");
        customSystem.Should().Contain("STAR structure");
        customSystem.Should().Contain("NEVER invent");
    }

    [Fact]
    public async Task OpenRouterLanguageModel_WhenSseStreamContainsErrorChunk_ShouldThrowClearMessage()
    {
        IAiSettingsService settings = Substitute.For<IAiSettingsService>();
        settings.GetSettingsAsync(Arg.Any<CancellationToken>())
            .Returns(new AiProviderSettings(ActiveProvider: LlmProviderKind.OpenRouter, AllowCloudInference: true));
        settings.GetOpenRouterApiKeyAsync(Arg.Any<CancellationToken>()).Returns("sk-or-v1-test");

        const string sseErrorBody = "data: {\"error\":{\"message\":\"Provider rate limit reached\"}}\n\n";
        using HttpClient httpClient = new(new StubHttpMessageHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(sseErrorBody, Encoding.UTF8, "text/event-stream")
        }));
        using OpenRouterLanguageModel model = new(settings, NullLogger<OpenRouterLanguageModel>.Instance, httpClient);

        Func<Task> act = async () => await model.GenerateAnswerAsync(CreateSampleRequest());

        await act.Should().ThrowAsync<InvalidOperationException>().WithMessage("*Provider rate limit reached*");
    }

    private sealed class AsyncStubHttpMessageHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> _responder;

        public AsyncStubHttpMessageHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> responder)
        {
            _responder = responder;
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            _responder(request, cancellationToken);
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
