using System.IO;
using System.Threading.Channels;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Nexora.App.Models;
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
    public async Task EndToEndUiWorkflow_StartAskStreamAndCopy_ShouldWorkWithoutProfileOrPdfContext()
    {
        (MainViewModel vm, _, ISettingsRepository settings, IConsentDialogService consent, _, _, ILanguageModel llm, IClipboardService clipboard) = CreateSubject();
        await using (vm)
        {
            settings.GetSettingAsync(MainViewModel.ConsentSettingKey, Arg.Any<CancellationToken>()).Returns("true");
            consent.ConfirmCaptureConsentAsync(Arg.Any<bool>(), Arg.Any<CancellationToken>()).Returns(true);

            llm.StreamAnswerAsync(
                    Arg.Is<LanguageModelRequest>(r => r.Mode == AssistantMode.Answer && r.Profile == null && r.GroundedChunks.Count == 0),
                    Arg.Any<CancellationToken>())
                .Returns(StreamTokens("Stateless ", "means each ", "request is independent."));

            llm.StreamAnswerAsync(Arg.Is<LanguageModelRequest>(r => r.Mode == AssistantMode.TechnicalExplanation), Arg.Any<CancellationToken>())
                .Returns(StreamTokens("Technical deep dive: HTTP servers carry no session state."));

            // 1. Initialize clears any legacy saved profile setting and displays active G4F badge
            await vm.InitializeAsync();
            await settings.Received(1).RemoveSettingAsync("candidate.profile", Arg.Any<CancellationToken>());
            vm.ModelStatusBadge.Should().Be("G4F • auto");

            // 2. Start session
            await vm.StartCaptureCommand.ExecuteAsync(null);
            vm.IsCapturing.Should().BeTrue();

            // 3. Question submitted -> streamed answer
            vm.ManualQuestionInput = "What does stateless mean?";
            await vm.SubmitManualQuestionCommand.ExecuteAsync(null);

            await WaitUntilAsync(() => vm.StreamedAnswer == "Stateless means each request is independent.");

            vm.DetectedQuestion.Should().Be("What does stateless mean?");
            vm.StreamedAnswer.Should().Be("Stateless means each request is independent.");

            // 4. Copy answer
            vm.CopyAnswerCommand.Execute(null);
            clipboard.Received(1).SetText("Stateless means each request is independent.");
            vm.CopiedBannerVisible.Should().BeTrue();

            // 5. Technical Explanation button
            await vm.ExplainTechnicallyCommand.ExecuteAsync(null);
            await WaitUntilAsync(() => vm.StreamedAnswer == "Technical deep dive: HTTP servers carry no session state.");
            vm.StreamedAnswer.Should().Be("Technical deep dive: HTTP servers carry no session state.");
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

    [Fact]
    public void FormattedAnswerParser_ShouldSplitProseAndCodeBlocksIncludingIncompleteStream()
    {
        const string markdown = """
            ### Code Example
            Use binary search over the sorted array:

            ```javascript
            function search(nums, target) {
              return -1;
            }
            ```

            ### How It Works
            1. Call `factorial(5)` for ($5 \times factorial(4)$).
            - Complexity is $O(n)$.
            """;

        IReadOnlyList<AnswerBlock> blocks = FormattedAnswerParser.Parse(markdown);

        blocks.Should().HaveCount(6);
        blocks[0].Kind.Should().Be(AnswerBlockKind.Heading);
        blocks[0].Content.Should().Be("Code Example");
        blocks[1].Kind.Should().Be(AnswerBlockKind.Paragraph);
        blocks[1].Content.Should().Contain("binary search");
        blocks[2].Kind.Should().Be(AnswerBlockKind.CodeBlock);
        blocks[2].IsCodeBlock.Should().BeTrue();
        blocks[2].Language.Should().Be("javascript");
        blocks[2].Content.Should().Contain("function search(nums, target)");
        blocks[3].Kind.Should().Be(AnswerBlockKind.Heading);
        blocks[3].Content.Should().Be("How It Works");
        blocks[4].Kind.Should().Be(AnswerBlockKind.BulletItem);
        blocks[4].Content.Should().Be("1. Call factorial(5) for (5 × factorial(4)).");
        blocks[5].Kind.Should().Be(AnswerBlockKind.BulletItem);
        blocks[5].Content.Should().Be("• Complexity is O(n).");

        // Incomplete streaming fence should already render inside a code container.
        IReadOnlyList<AnswerBlock> partial = FormattedAnswerParser.Parse("```csharp\nvar x = 1;");
        partial.Should().ContainSingle();
        partial[0].IsCodeBlock.Should().BeTrue();
        partial[0].Language.Should().Be("csharp");

        // Bold keywords and inline code spans should be preserved as TextRun spans.
        IReadOnlyList<AnswerBlock> boldParsed = FormattedAnswerParser.Parse("A **list** is **mutable**, while `tuple` is **immutable**.");
        boldParsed.Should().ContainSingle();
        boldParsed[0].Content.Should().Be("A list is mutable, while tuple is immutable.");
        boldParsed[0].Inlines.Should().NotBeNull();
        boldParsed[0].Inlines!.Should().Contain(r => r.IsBold && r.Text == "mutable");
        boldParsed[0].Inlines!.Should().Contain(r => r.IsCode && r.Text == "tuple");
    }

    [Fact]
    public void FormattedAnswerParser_ShouldParseMarkdownTablesAndStripItalics()
    {
        const string markdown = """
            Comparison summary:

            | Aspect | Binary Tree | Recursion |
            | :--- | --- | --- |
            | Definition | Hierarchical nodes | An *algorithmic technique* |
            | Complexity | Average $O(\log n)$ | Linear $O(n)$ |
            """;

        IReadOnlyList<AnswerBlock> blocks = FormattedAnswerParser.Parse(markdown);

        blocks.Should().HaveCount(2);
        blocks[0].Kind.Should().Be(AnswerBlockKind.Paragraph);
        blocks[0].Content.Should().Be("Comparison summary:");

        AnswerBlock table = blocks[1];
        table.Kind.Should().Be(AnswerBlockKind.Table);
        table.IsTable.Should().BeTrue();
        table.Rows.Should().HaveCount(3);
        table.Rows![0].IsHeader.Should().BeTrue();
        table.Rows[0].Cells.Should().Equal("Aspect", "Binary Tree", "Recursion");
        table.Rows[1].IsHeader.Should().BeFalse();
        table.Rows[1].Cells.Should().Equal("Definition", "Hierarchical nodes", "An algorithmic technique");
        table.Rows[2].Cells[2].Should().Be("Linear O(n)");
    }

    [Fact]
    public async Task ToggleLightDarkTheme_ShouldSwitchModesCleanly()
    {
        (MainViewModel vm, _, _, _, _, _, _, _) = CreateSubject();
        await using (vm)
        {
            vm.ActiveThemeMode.Should().Be(AppThemeMode.Dark);
            vm.IsLightTheme.Should().BeFalse();
            vm.ThemeToggleLabel.Should().Be("Light");

            vm.ToggleLightDarkThemeCommand.Execute(null);
            vm.ActiveThemeMode.Should().Be(AppThemeMode.Light);
            vm.IsLightTheme.Should().BeTrue();
            vm.ThemeToggleLabel.Should().Be("Dark");

            vm.ToggleLightDarkThemeCommand.Execute(null);
            vm.ActiveThemeMode.Should().Be(AppThemeMode.Dark);
            vm.IsLightTheme.Should().BeFalse();
        }
    }

    [Fact]
    public async Task HudToggles_AndCopyCodeBlock_ShouldManageCardDrawersAndClipboard()
    {
        (MainViewModel vm, _, _, _, _, _, _, IClipboardService clipboard) = CreateSubject();
        await using (vm)
        {
            vm.IsCardExpanded.Should().BeTrue();
            vm.ShowHideLabel.Should().Be("Hide");

            vm.ToggleCardVisibilityCommand.Execute(null);
            vm.IsCardExpanded.Should().BeFalse();
            vm.ShowHideLabel.Should().Be("Show");

            vm.IsChatInputVisible.Should().BeTrue();
            vm.ToggleChatInputCommand.Execute(null);
            vm.IsChatInputVisible.Should().BeFalse();
            vm.ToggleChatInputCommand.Execute(null);
            vm.IsCardExpanded.Should().BeTrue();
            vm.IsChatInputVisible.Should().BeTrue();

            vm.ToggleTranscriptDrawerCommand.Execute(null);
            vm.IsTranscriptDrawerOpen.Should().BeTrue();

            vm.TranscriptItems.Add(new TranscriptItemViewModel(Guid.NewGuid(), AudioSourceKind.SystemAudio, DateTimeOffset.UtcNow, "Hello", true));
            vm.HasTranscriptItems.Should().BeTrue();
            vm.ClearTranscriptCommand.Execute(null);
            vm.HasTranscriptItems.Should().BeFalse();
            vm.WaveformBars.Should().HaveCount(16);

            vm.StreamedAnswer = "Intro\n```csharp\nreturn 42;\n```\nOutro";
            vm.AnswerBlocks.Should().HaveCount(3);

            vm.CopyCodeBlockCommand.Execute("return 42;");
            clipboard.Received(1).SetText("return 42;");
            vm.CopiedBannerVisible.Should().BeTrue();
        }
    }

    [Fact]
    public void CodeSyntaxHighlighter_ShouldClassifyKeywordsCommentsStringsNumbersAndFunctions()
    {
        const string pythonCode = """
            # Base case
            def factorial(n):
                if n <= 1:
                    return 1
                print("done")
            """;

        IReadOnlyList<CodeToken> pyTokens = CodeSyntaxHighlighter.Tokenize(pythonCode, "python");

        pyTokens.Should().Contain(t => t.Kind == CodeTokenKind.Comment && t.Text == "# Base case");
        pyTokens.Should().Contain(t => t.Kind == CodeTokenKind.Keyword && t.Text == "def");
        pyTokens.Should().Contain(t => t.Kind == CodeTokenKind.Function && t.Text == "factorial");
        pyTokens.Should().Contain(t => t.Kind == CodeTokenKind.Number && t.Text == "1");
        pyTokens.Should().Contain(t => t.Kind == CodeTokenKind.StringLiteral && t.Text == "\"done\"");

        const string jsCode = "let mid = Math.floor((left + right) / 2); // midpoint";
        IReadOnlyList<CodeToken> jsTokens = CodeSyntaxHighlighter.Tokenize(jsCode, "javascript");

        jsTokens.Should().Contain(t => t.Kind == CodeTokenKind.Keyword && t.Text == "let");
        jsTokens.Should().Contain(t => t.Kind == CodeTokenKind.TypeOrBuiltin && t.Text == "Math");
        jsTokens.Should().Contain(t => t.Kind == CodeTokenKind.Function && t.Text == "floor");
        jsTokens.Should().Contain(t => t.Kind == CodeTokenKind.Comment && t.Text == "// midpoint");
    }

    [Fact]
    public async Task ClearAnswerCommand_ShouldResetQuestionAnswerAndButtonStates()
    {
        (MainViewModel vm, _, _, _, _, _, _, _) = CreateSubject();
        await using (vm)
        {
            vm.ClearAnswerCommand.CanExecute(null).Should().BeFalse();
            vm.CopyAnswerCommand.CanExecute(null).Should().BeFalse();
            vm.RegenerateAnswerCommand.CanExecute(null).Should().BeFalse();

            vm.DetectedQuestion = "What is binary search?";
            vm.StreamedAnswer = "Binary search splits a sorted array in half.";

            vm.ClearAnswerCommand.CanExecute(null).Should().BeTrue();
            vm.CopyAnswerCommand.CanExecute(null).Should().BeTrue();
            vm.RegenerateAnswerCommand.CanExecute(null).Should().BeTrue();

            vm.ClearAnswerCommand.Execute(null);

            vm.DetectedQuestion.Should().BeEmpty();
            vm.StreamedAnswer.Should().BeEmpty();
            vm.AnswerBlocks.Should().BeEmpty();
            vm.ClearAnswerCommand.CanExecute(null).Should().BeFalse();
            vm.CopyAnswerCommand.CanExecute(null).Should().BeFalse();
        }
    }

    [Fact]
    public void AppHostFactory_ShouldResolveMainViewModelWithoutProfileOrPdfServices()
    {
        string tempLocalAppData = Path.Combine(Path.GetTempPath(), $"nexora-host-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempLocalAppData);

        try
        {
            using Microsoft.Extensions.Hosting.IHost host = AppHostFactory.CreateHost(localAppDataOverride: tempLocalAppData);
            MainViewModel vm = Microsoft.Extensions.DependencyInjection.ServiceProviderServiceExtensions.GetRequiredService<MainViewModel>(host.Services);
            vm.Should().NotBeNull();
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            if (Directory.Exists(tempLocalAppData))
            {
                Directory.Delete(tempLocalAppData, recursive: true);
            }
        }
    }

    [Fact]
    public void PasswordBoxBinding_WhenInitiallyBoundToEmptyString_ShouldCapturePastedPassword()
    {
        Exception? threadError = null;
        string? capturedValue = null;

        Thread sta = new(() =>
        {
            try
            {
                System.Windows.Controls.PasswordBox box = new();
                System.Windows.Data.Binding binding = new(nameof(ManualQuestionInputProxy.Secret))
                {
                    Source = new ManualQuestionInputProxy(),
                    Mode = System.Windows.Data.BindingMode.TwoWay
                };

                System.Windows.Data.BindingOperations.SetBinding(
                    box,
                    Behaviors.PasswordBoxBinding.BoundPasswordProperty,
                    binding);

                box.Password = "gsk_test_realtime_key";
                capturedValue = ((ManualQuestionInputProxy)binding.Source).Secret;
            }
            catch (Exception ex)
            {
                threadError = ex;
            }
        });
        sta.SetApartmentState(ApartmentState.STA);
        sta.Start();
        sta.Join();

        threadError.Should().BeNull();
        capturedValue.Should().Be("gsk_test_realtime_key");
    }

    [Fact]
    public async Task CloseSetupDrawer_WhenGroqKeyEntered_ShouldAutoSaveAndRefreshBadge()
    {
        (MainViewModel vm, _, _, _, _, _, _, _) = CreateSubject();
        await using (vm)
        {
            vm.ActionableErrorMessage = "No Groq API key is configured.";
            vm.Assistant.IsGroqSelected = true;
            vm.Assistant.GroqModel = "llama-3.3-70b-versatile";
            vm.Assistant.GroqApiKeyInput = "gsk_auto_save_key";

            await vm.CloseSetupDrawerCommand.ExecuteAsync(null);

            vm.IsSetupDrawerOpen.Should().BeFalse();
            vm.ActionableErrorMessage.Should().BeNull();
            vm.Assistant.AllowCloudInference.Should().BeTrue();
            vm.Assistant.GroqApiKeyInput.Should().BeEmpty();
        }
    }

    [Fact]
    public async Task CloseSetupDrawer_WhenG4fKeyEntered_ShouldAutoSaveAndRefreshBadge()
    {
        (MainViewModel vm, _, _, _, _, _, _, _) = CreateSubject();
        await using (vm)
        {
            vm.ActionableErrorMessage = "No G4F API key is configured.";
            vm.Assistant.IsG4fSelected = true;
            vm.Assistant.G4fModel = "auto";
            vm.Assistant.G4fApiKeyInput = "g4f_auto_save_key";

            await vm.CloseSetupDrawerCommand.ExecuteAsync(null);

            vm.IsSetupDrawerOpen.Should().BeFalse();
            vm.ActionableErrorMessage.Should().BeNull();
            vm.Assistant.AllowCloudInference.Should().BeTrue();
            vm.Assistant.G4fApiKeyInput.Should().BeEmpty();
        }
    }

    [Fact]
    public async Task SelectedSpeechLanguage_WhenSwitchedToHindiOrMarathi_ShouldUpdateOptionsAndPersist()
    {
        (MainViewModel vm, _, ISettingsRepository settings, _, _, _, _, _) = CreateSubject();
        await using (vm)
        {
            MainViewModel.SpeechLanguageOption hindi = vm.AvailableSpeechLanguages.Single(l => l.Code == "hi");
            vm.SelectedSpeechLanguage = hindi;

            await Task.Delay(50);
            await settings.Received().SetSettingAsync(MainViewModel.SpeechLanguageSettingKey, "hi", Arg.Any<CancellationToken>());

            MainViewModel.SpeechLanguageOption marathi = vm.AvailableSpeechLanguages.Single(l => l.Code == "mr");
            vm.SelectedSpeechLanguage = marathi;
            await vm.CloseSetupDrawerCommand.ExecuteAsync(null);

            await settings.Received().SetSettingAsync(MainViewModel.SpeechLanguageSettingKey, "mr", Arg.Any<CancellationToken>());
        }
    }

    [Fact]
    public async Task SubmitManualQuestion_FiveConsecutiveRequests_ShouldNeverLockOrStopResponding()
    {
        (MainViewModel vm, _, _, _, _, _, ILanguageModel llm, _) = CreateSubject();
        await using (vm)
        {
            llm.StreamAnswerAsync(Arg.Any<LanguageModelRequest>(), Arg.Any<CancellationToken>())
                .Returns(call => StreamTokens($"Answer for {call.ArgAt<LanguageModelRequest>(0).Question}"));

            await vm.InitializeAsync();

            for (int i = 1; i <= 5; i++)
            {
                string q = $"Question {i}?";
                vm.ManualQuestionInput = q;
                await vm.SubmitManualQuestionCommand.ExecuteAsync(null);

                await WaitUntilAsync(() => !vm.IsGeneratingAnswer && vm.StreamedAnswer == $"Answer for {q}");
                vm.StreamedAnswer.Should().Be($"Answer for {q}");
            }
        }
    }

    private sealed class ManualQuestionInputProxy
    {
        public string Secret { get; set; } = string.Empty;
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

        AiAssistantViewModel assistantVm = new(
            aiSettings,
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
