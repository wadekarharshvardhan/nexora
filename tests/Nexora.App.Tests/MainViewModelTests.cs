using System.IO;
using System.Threading.Channels;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Nexora.App.Services;
using Nexora.App.ViewModels;
using Nexora.Core.Abstractions;
using Nexora.Core.Models;
using Nexora.Core.Pipeline;
using Nexora.Speech.Configuration;
using Nexora.Speech.Models;
using Nexora.Speech.Questions;
using NSubstitute;

namespace Nexora.App.Tests;

public sealed class MainViewModelTests
{
    [Fact]
    public async Task StartCapture_WhenConsentDeclined_ShouldNotStartCapture()
    {
        (MainViewModel vm, IAudioCapture capture, ISettingsRepository settings, IConsentDialogService consent, _, _, _, _) = CreateSubject();
        await using (vm)
        {
            settings.GetSettingAsync(MainViewModel.ConsentSettingKey, Arg.Any<CancellationToken>())
                .Returns((string?)null);
            consent.ConfirmCaptureConsentAsync(true, Arg.Any<CancellationToken>())
                .Returns(false);

            await vm.StartCaptureCommand.ExecuteAsync(null);

            vm.IsCapturing.Should().BeFalse();
            vm.RecordingStatusLabel.Should().Be("READY");
            await capture.DidNotReceiveWithAnyArgs().StartAsync(default!, default);
            await settings.DidNotReceiveWithAnyArgs().SetSettingAsync(default!, default!, default);
        }
    }

    [Fact]
    public async Task StartPauseResumeAndStop_WhenConsentAccepted_ShouldTransitionStatesCleanly()
    {
        (MainViewModel vm, IAudioCapture capture, ISettingsRepository settings, IConsentDialogService consent, ISessionRepository sessions, _, _, _) = CreateSubject();
        await using (vm)
        {
            settings.GetSettingAsync(MainViewModel.ConsentSettingKey, Arg.Any<CancellationToken>())
                .Returns((string?)null);
            consent.ConfirmCaptureConsentAsync(true, Arg.Any<CancellationToken>())
                .Returns(true);

            await vm.StartCaptureCommand.ExecuteAsync(null);
            vm.IsCapturing.Should().BeTrue();
            vm.RecordingStatusLabel.Should().Be("RECORDING");

            await vm.PauseSessionCommand.ExecuteAsync(null);
            vm.IsCapturing.Should().BeFalse();
            vm.IsPaused.Should().BeTrue();
            vm.RecordingStatusLabel.Should().Be("PAUSED");

            await vm.PauseSessionCommand.ExecuteAsync(null);
            vm.IsCapturing.Should().BeTrue();
            vm.IsPaused.Should().BeFalse();
            vm.RecordingStatusLabel.Should().Be("RECORDING");

            await vm.StopCaptureCommand.ExecuteAsync(null);
            vm.IsCapturing.Should().BeFalse();
            vm.IsPaused.Should().BeFalse();
            vm.RecordingStatusLabel.Should().Be("READY");
            vm.MicrophoneLevel.Should().Be(0);
            vm.SystemAudioLevel.Should().Be(0);
            await capture.Received(2).StopAsync(Arg.Any<CancellationToken>());
            await sessions.Received().SaveSessionAsync(Arg.Is<InterviewSession>(s => s.EndedAtUtc != null), Arg.Any<CancellationToken>());
        }
    }

    [Fact]
    public async Task EndToEndUiWorkflow_ImportStartDetectStreamAndCopy_ShouldWorkFromViewModels()
    {
        (MainViewModel vm, _, ISettingsRepository settings, IConsentDialogService consent, _, IContextRetriever retriever, ILanguageModel llm, IClipboardService clipboard) = CreateSubject();
        await using (vm)
        {
            settings.GetSettingAsync(MainViewModel.ConsentSettingKey, Arg.Any<CancellationToken>()).Returns("true");
            consent.ConfirmCaptureConsentAsync(Arg.Any<bool>(), Arg.Any<CancellationToken>()).Returns(true);

            RetrievedContextChunk evidence = new(
                Guid.NewGuid(),
                "Nexora uses NAudio WASAPI and SQLite FTS5.",
                "Resume • Projects",
                "Projects",
                "Nexora",
                "2025 - Present",
                0.92,
                0.85,
                0.88,
                0.88);

            retriever.RetrieveAsync("Tell me about the Nexora project?", 5, Arg.Any<CancellationToken>())
                .Returns(new RetrievalResult(
                    "Tell me about the Nexora project?",
                    new QuestionClassification(QuestionCategory.ProjectDeepDive, 0.9, ["project"]),
                    [evidence],
                    UsedVectorSearch: true));

            llm.StreamAnswerAsync(Arg.Is<LanguageModelRequest>(r => r.Mode == AssistantMode.Answer), Arg.Any<CancellationToken>())
                .Returns(StreamTokens("I built ", "Nexora with ", "NAudio and SQLite."));

            llm.StreamAnswerAsync(Arg.Is<LanguageModelRequest>(r => r.Mode == AssistantMode.TechnicalExplanation), Arg.Any<CancellationToken>())
                .Returns(StreamTokens("Technical deep dive: dual WASAPI channels."));

            // 1. Start session
            await vm.StartCaptureCommand.ExecuteAsync(null);
            vm.IsCapturing.Should().BeTrue();

            // 2. Question detected / submitted -> streamed answer
            vm.ManualQuestionInput = "Tell me about the Nexora project?";
            await vm.SubmitManualQuestionCommand.ExecuteAsync(null);

            await WaitUntilAsync(() => vm.StreamedAnswer == "I built Nexora with NAudio and SQLite.");

            vm.DetectedQuestion.Should().Be("Tell me about the Nexora project?");
            vm.StreamedAnswer.Should().Be("I built Nexora with NAudio and SQLite.");
            vm.EvidenceChunks.Should().ContainSingle();
            vm.FollowUpQuestions.Should().NotBeEmpty();
            vm.AnswerCitations.Should().Contain("Resume • Projects");

            // 3. Copy answer
            vm.CopyAnswerCommand.Execute(null);
            clipboard.Received(1).SetText("I built Nexora with NAudio and SQLite.");
            vm.CopiedBannerVisible.Should().BeTrue();

            // 4. Technical Explanation button
            await vm.ExplainTechnicallyCommand.ExecuteAsync(null);
            await WaitUntilAsync(() => vm.StreamedAnswer == "Technical deep dive: dual WASAPI channels.");
            vm.StreamedAnswer.Should().Be("Technical deep dive: dual WASAPI channels.");
            vm.AnswerPanelTitle.Should().Be("Technical Explanation");
        }
    }

    [Fact]
    public async Task ToggleHighContrast_AndTranscriptSourceLabels_ShouldRespectAccessibilityAndNoInterviewerAssumption()
    {
        (MainViewModel vm, _, _, _, _, _, _, _) = CreateSubject();
        await using (vm)
        {
            vm.ToggleHighContrastCommand.Execute(null);
            vm.IsHighContrast.Should().BeTrue();

            vm.ToggleHighContrastCommand.Execute(null);
            vm.IsHighContrast.Should().BeFalse();

            TranscriptItemViewModel micItem = new(Guid.NewGuid(), AudioSourceKind.Microphone, DateTimeOffset.UtcNow, "Hello", true);
            TranscriptItemViewModel sysItem = new(Guid.NewGuid(), AudioSourceKind.SystemAudio, DateTimeOffset.UtcNow, "Tell me about yourself", true);

            micItem.SourceLabel.Should().Be("Mic");
            sysItem.SourceLabel.Should().Be("System audio");
            sysItem.SourceLabel.Should().NotContain("Interviewer");
        }
    }

    private static async IAsyncEnumerable<string> StreamTokens(params string[] tokens)
    {
        foreach (string token in tokens)
        {
            await Task.Delay(5);
            yield return token;
        }
    }

    private static (
        MainViewModel ViewModel,
        IAudioCapture Capture,
        ISettingsRepository Settings,
        IConsentDialogService Consent,
        ISessionRepository Sessions,
        IContextRetriever Retriever,
        ILanguageModel LanguageModel,
        IClipboardService Clipboard) CreateSubject()
    {
        IAudioDeviceEnumerator enumerator = Substitute.For<IAudioDeviceEnumerator>();
        enumerator.GetMicrophoneDevices().Returns([new AudioDeviceInfo("mic-1", "Default Mic", AudioSourceKind.Microphone, true)]);
        enumerator.GetSystemOutputDevices().Returns([new AudioDeviceInfo("sys-1", "Default Speakers", AudioSourceKind.SystemAudio, true)]);

        Channel<AudioFrame> micChannel = Channel.CreateUnbounded<AudioFrame>();
        Channel<AudioFrame> sysChannel = Channel.CreateUnbounded<AudioFrame>();

        IAudioCapture capture = Substitute.For<IAudioCapture>();
        capture.MicrophoneFrames.Returns(micChannel.Reader);
        capture.SystemAudioFrames.Returns(sysChannel.Reader);

        ISettingsRepository settings = Substitute.For<ISettingsRepository>();
        ISessionRepository sessions = Substitute.For<ISessionRepository>();
        IVoiceActivityDetector vad = Substitute.For<IVoiceActivityDetector>();
        ITranscriber transcriber = Substitute.For<ITranscriber>();
        IQuestionDetector questionDetector = new RuleBasedQuestionDetector();
        IContextRetriever retriever = Substitute.For<IContextRetriever>();
        ILanguageModel languageModel = Substitute.For<ILanguageModel>();
        IAiSettingsService aiSettings = Substitute.For<IAiSettingsService>();
        aiSettings.GetSettingsAsync(Arg.Any<CancellationToken>()).Returns(new AiProviderSettings());

        SpeechModelOptions speechOptions = new() { ModelsDirectory = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N")) };
        ModelDownloadHelper modelDownloader = new();
        IConsentDialogService consent = Substitute.For<IConsentDialogService>();
        IFileSaveDialogService fileSave = Substitute.For<IFileSaveDialogService>();
        IClipboardService clipboard = Substitute.For<IClipboardService>();
        IThemeService themeService = Substitute.For<IThemeService>();
        IUiDispatcher dispatcher = new ImmediateUiDispatcher();

        ProfileViewModel profileVm = new(
            Substitute.For<IDocumentImportService>(),
            settings,
            Substitute.For<IContextIndexer>(),
            Substitute.For<IFileOpenDialogService>(),
            NullLogger<ProfileViewModel>.Instance);

        ContextViewModel contextVm = new(
            retriever,
            Substitute.For<IContextIndexer>(),
            settings);

        AiAssistantViewModel assistantVm = new(
            aiSettings,
            retriever,
            settings,
            languageModel,
            dispatcher,
            NullLogger<AiAssistantViewModel>.Instance);

        SessionPipeline pipeline = new(
            vad,
            transcriber,
            questionDetector,
            retriever,
            languageModel,
            settings);

        MainViewModel vm = new(
            enumerator,
            capture,
            settings,
            sessions,
            pipeline,
            aiSettings,
            speechOptions,
            modelDownloader,
            consent,
            fileSave,
            clipboard,
            themeService,
            dispatcher,
            profileVm,
            contextVm,
            assistantVm,
            NullLogger<MainViewModel>.Instance);

        return (vm, capture, settings, consent, sessions, retriever, languageModel, clipboard);
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        DateTimeOffset deadline = DateTimeOffset.UtcNow.AddSeconds(3);
        while (!condition() && DateTimeOffset.UtcNow < deadline)
        {
            await Task.Delay(15);
        }

        condition().Should().BeTrue();
    }

    private sealed class ImmediateUiDispatcher : IUiDispatcher
    {
        public void Invoke(Action action) => action();
    }
}
