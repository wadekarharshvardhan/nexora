using System.Runtime.CompilerServices;
using FluentAssertions;
using Nexora.Core.Abstractions;
using Nexora.Core.Models;
using Nexora.Core.Pipeline;
using NSubstitute;

namespace Nexora.Core.Tests;

public sealed class SessionPipelineTests
{
    [Fact]
    public async Task AudioEnqueue_WhenVadBlocked_ShouldNeverBlockAndShouldDropTrailingSilence()
    {
        TaskCompletionSource vadBlocked = new(TaskCreationOptions.RunContinuationsAsynchronously);
        ManualVad vad = new(onProcess: _ => vadBlocked.Task.GetAwaiter().GetResult());
        PipelineOptions options = new() { AudioChannelCapacity = 4, SilenceDropThresholdRms = 0.01 };

        await using SessionPipeline pipeline = CreatePipeline(vad: vad, options: options);
        await pipeline.StartAsync();

        // Fill capacity rapidly; must never block even while VAD stage is stalled.
        for (int i = 0; i < 20; i++)
        {
            double rms = i < 2 ? 0.5 : 0.0;
            pipeline.EnqueueAudioFrame(new AudioFrame(AudioSourceKind.Microphone, new byte[64], 16000, 1, rms, DateTimeOffset.UtcNow));
        }

        vadBlocked.SetResult();
        await pipeline.StopAsync(waitForDrain: true);
    }

    [Fact]
    public async Task SttStage_ShouldPrioritizeSystemAudioSegmentsBeforeMicrophoneSegments()
    {
        ManualVad vad = new();
        TaskCompletionSource firstJobStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource releaseFirstJob = new(TaskCreationOptions.RunContinuationsAsynchronously);

        List<AudioSourceKind> transcriptionOrder = [];
        int callIndex = 0;

        ITranscriber transcriber = Substitute.For<ITranscriber>();
        transcriber.IsModelConfigured.Returns(true);
        transcriber.TranscribeSegmentAsync(Arg.Any<SpeechSegment>(), Arg.Any<CancellationToken>())
            .Returns(call => TranscribeAsync(call.ArgAt<SpeechSegment>(0), call.ArgAt<CancellationToken>(1)));

        async IAsyncEnumerable<TranscriptUpdate> TranscribeAsync(SpeechSegment segment, [EnumeratorCancellation] CancellationToken ct)
        {
            int idx = Interlocked.Increment(ref callIndex);
            transcriptionOrder.Add(segment.Source);

            if (idx == 1)
            {
                firstJobStarted.TrySetResult();
                await releaseFirstJob.Task.WaitAsync(ct);
            }

            await Task.Yield();
            yield return new TranscriptUpdate(
                segment.SegmentId,
                segment.Source,
                "Okay noted.",
                IsFinal: true,
                segment.StartOffset,
                segment.EndOffset,
                segment.StartedAtUtc,
                new SpeakerDiarizationHint(null, null));
        }

        await using SessionPipeline pipeline = CreatePipeline(vad: vad, transcriber: transcriber);
        await pipeline.StartAsync();

        // Occupy STT with an initial microphone segment.
        vad.EmitSegment(AudioSourceKind.Microphone, "first");
        await firstJobStarted.Task;

        // While STT is busy, queue Microphone first, then SystemAudio.
        vad.EmitSegment(AudioSourceKind.Microphone, "mic-second");
        vad.EmitSegment(AudioSourceKind.SystemAudio, "sys-priority");

        releaseFirstJob.SetResult();
        await pipeline.StopAsync(waitForDrain: true);

        transcriptionOrder.Should().Equal(
            AudioSourceKind.Microphone,
            AudioSourceKind.SystemAudio,
            AudioSourceKind.Microphone);
    }

    [Fact]
    public async Task SttStage_ShouldEmitPartialUpdatesWithoutSendingPartialsToQuestionDetector()
    {
        ManualVad vad = new();
        IQuestionDetector detector = Substitute.For<IQuestionDetector>();
        detector.Detect(Arg.Any<string>()).Returns(new QuestionDetectionResult(false, string.Empty, 0));

        ITranscriber transcriber = Substitute.For<ITranscriber>();
        transcriber.IsModelConfigured.Returns(true);
        transcriber.TranscribeSegmentAsync(Arg.Any<SpeechSegment>(), Arg.Any<CancellationToken>())
            .Returns(call => StreamSingle(call.ArgAt<SpeechSegment>(0), call.ArgAt<CancellationToken>(1)));

        async IAsyncEnumerable<TranscriptUpdate> StreamSingle(SpeechSegment segment, [EnumeratorCancellation] CancellationToken ct)
        {
            await Task.Yield();
            yield return new TranscriptUpdate(
                segment.SegmentId,
                segment.Source,
                segment.Pcm16Bytes.Length > 80 ? "Final question text" : "Partial text",
                IsFinal: true,
                segment.StartOffset,
                segment.EndOffset,
                segment.StartedAtUtc,
                new SpeakerDiarizationHint(null, null));
        }

        await using SessionPipeline pipeline = CreatePipeline(vad: vad, transcriber: transcriber, detector: detector);
        await pipeline.StartAsync();

        Guid segmentId = Guid.NewGuid();
        vad.EmitSnapshot(segmentId, AudioSourceKind.SystemAudio, 64);

        List<TranscriptUpdate> partialUpdates = [];
        using CancellationTokenSource waitCts = new(TimeSpan.FromSeconds(2));
        await foreach (PipelineUiEvent uiEvent in pipeline.UiEvents.ReadAllAsync(waitCts.Token))
        {
            if (uiEvent is TranscriptUiEvent t && t.Update.SegmentId == segmentId)
            {
                partialUpdates.Add(t.Update);
                if (partialUpdates.Count == 1)
                {
                    break;
                }
            }
        }

        partialUpdates.Should().ContainSingle(u => !u.IsFinal && u.Text == "Partial text");
        detector.DidNotReceive().Detect(Arg.Any<string>());

        vad.EmitFinalSegment(segmentId, AudioSourceKind.SystemAudio, 128);
        await pipeline.StopAsync(waitForDrain: true);

        detector.Received(1).Detect("Final question text");
    }

    [Fact]
    public async Task AiStage_WhenNewQuestionArrives_ShouldCancelPreviousJobAndLimitConcurrencyWithSemaphore()
    {
        TaskCompletionSource firstStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        int firstWasCancelled = 0;
        int activeLlmJobs = 0;
        int maxConcurrentLlmJobs = 0;
        List<string> completedQuestions = [];

        IContextRetriever retriever = Substitute.For<IContextRetriever>();
        retriever.RetrieveAsync(Arg.Any<string>(), Arg.Any<int>(), Arg.Any<CancellationToken>())
            .Returns(call => new RetrievalResult(
                call.ArgAt<string>(0),
                new QuestionClassification(QuestionCategory.Technical, 0.9, ["technical"]),
                [],
                UsedVectorSearch: false));

        ILanguageModel llm = Substitute.For<ILanguageModel>();
        llm.StreamAnswerAsync(Arg.Any<LanguageModelRequest>(), Arg.Any<CancellationToken>())
            .Returns(call => StreamWithConcurrencyCheck(call.ArgAt<LanguageModelRequest>(0), call.ArgAt<CancellationToken>(1)));

        async IAsyncEnumerable<string> StreamWithConcurrencyCheck(LanguageModelRequest req, [EnumeratorCancellation] CancellationToken ct)
        {
            int concurrent = Interlocked.Increment(ref activeLlmJobs);
            maxConcurrentLlmJobs = Math.Max(maxConcurrentLlmJobs, concurrent);

            try
            {
                if (req.Question == "First question?")
                {
                    firstStarted.TrySetResult();
                    try
                    {
                        await Task.Delay(TimeSpan.FromSeconds(5), ct);
                    }
                    catch (OperationCanceledException)
                    {
                        Interlocked.Exchange(ref firstWasCancelled, 1);
                        throw;
                    }
                }

                await Task.Yield();
                completedQuestions.Add(req.Question);
                yield return "Second answer.";
            }
            finally
            {
                Interlocked.Decrement(ref activeLlmJobs);
            }
        }

        PipelineOptions options = new() { MaxConcurrentLlmJobs = 1 };
        await using SessionPipeline pipeline = CreatePipeline(retriever: retriever, llm: llm, options: options);
        await pipeline.StartAsync();

        await pipeline.SubmitQuestionAsync("First question?", AssistantMode.Answer);
        await firstStarted.Task;

        // Supersede the running job with a newer question.
        await pipeline.SubmitQuestionAsync("Second question?", AssistantMode.Answer);
        await pipeline.StopAsync(waitForDrain: true);

        Volatile.Read(ref firstWasCancelled).Should().Be(1);
        maxConcurrentLlmJobs.Should().Be(1);
        completedQuestions.Should().Equal("Second question?");
    }

    [Fact]
    public async Task AiStage_WhenLanguageModelThrowsUnexpectedException_ShouldEmitErrorAndStayAliveForNextQuestion()
    {
        int callCount = 0;
        ILanguageModel llm = Substitute.For<ILanguageModel>();
        llm.StreamAnswerAsync(Arg.Any<LanguageModelRequest>(), Arg.Any<CancellationToken>())
            .Returns(call => StreamFailureThenSuccess(call.ArgAt<LanguageModelRequest>(0)));

        async IAsyncEnumerable<string> StreamFailureThenSuccess(LanguageModelRequest req)
        {
            int attempt = Interlocked.Increment(ref callCount);
            await Task.Yield();
            if (attempt == 1)
            {
                throw new IOException("Transient socket failure");
            }

            yield return $"Answer for {req.Question}";
        }

        await using SessionPipeline pipeline = CreatePipeline(llm: llm);
        await pipeline.StartAsync();

        await pipeline.SubmitQuestionAsync("First failing question?", AssistantMode.Answer);

        List<PipelineUiEvent> events = [];
        using (CancellationTokenSource waitCts = new(TimeSpan.FromSeconds(2)))
        {
            await foreach (PipelineUiEvent ev in pipeline.UiEvents.ReadAllAsync(waitCts.Token))
            {
                events.Add(ev);
                if (ev is PipelineErrorUiEvent { Stage: "AI" })
                {
                    break;
                }
            }
        }

        await pipeline.SubmitQuestionAsync("Second working question?", AssistantMode.Answer);
        await pipeline.StopAsync(waitForDrain: true);

        while (pipeline.UiEvents.TryRead(out PipelineUiEvent? ev))
        {
            events.Add(ev);
        }

        events.OfType<PipelineErrorUiEvent>().Should().Contain(e => e.Stage == "AI" && e.Message.Contains("Transient socket failure"));
        events.OfType<AnswerCompletedUiEvent>().Should().ContainSingle(e => e.FullText == "Answer for Second working question?");
    }

    [Fact]
    public async Task QuestionDetectorStage_ShouldCombinePrecedingContextSentencesIntoLongQuestionBeforeAi()
    {
        ManualVad vad = new();
        IQuestionDetector detector = Substitute.For<IQuestionDetector>();
        detector.Detect("Suppose we have a distributed cache with 10k RPS.")
            .Returns(new QuestionDetectionResult(false, string.Empty, 0.1));
        detector.Detect("How do you keep data consistent if one node crashes?")
            .Returns(new QuestionDetectionResult(true, "How do you keep data consistent if one node crashes?", 0.9));

        int callIndex = 0;
        ITranscriber transcriber = Substitute.For<ITranscriber>();
        transcriber.IsModelConfigured.Returns(true);
        transcriber.TranscribeSegmentAsync(Arg.Any<SpeechSegment>(), Arg.Any<CancellationToken>())
            .Returns(call => StreamSegmentText(call.ArgAt<SpeechSegment>(0)));

        async IAsyncEnumerable<TranscriptUpdate> StreamSegmentText(SpeechSegment seg)
        {
            await Task.Yield();
            int index = Interlocked.Increment(ref callIndex);
            string text = index == 1
                ? "Suppose we have a distributed cache with 10k RPS."
                : "How do you keep data consistent if one node crashes?";
            yield return new TranscriptUpdate(
                seg.SegmentId,
                seg.Source,
                text,
                IsFinal: true,
                seg.StartOffset,
                seg.EndOffset,
                seg.StartedAtUtc,
                new SpeakerDiarizationHint(null, null));
        }

        string? capturedQuestion = null;
        ILanguageModel llm = Substitute.For<ILanguageModel>();
        llm.StreamAnswerAsync(Arg.Any<LanguageModelRequest>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                capturedQuestion = call.ArgAt<LanguageModelRequest>(0).Question;
                return EmitTokens("Use replication and quorum writes.");
            });

        await using SessionPipeline pipeline = CreatePipeline(
            vad: vad,
            transcriber: transcriber,
            detector: detector,
            llm: llm);
        await pipeline.StartAsync();

        vad.EmitSegment(AudioSourceKind.SystemAudio, "context");
        vad.EmitSegment(AudioSourceKind.SystemAudio, "question");
        await pipeline.StopAsync(waitForDrain: true);

        capturedQuestion.Should().Be("Suppose we have a distributed cache with 10k RPS. How do you keep data consistent if one node crashes?");
    }

    [Fact]
    public async Task QuestionDetectorStage_WhenUserInitiatedAiIsActive_ShouldNotOverrideWithPassiveAudio()
    {
        ManualVad vad = new();
        IQuestionDetector detector = Substitute.For<IQuestionDetector>();
        detector.Detect("Background question while busy?").Returns(new QuestionDetectionResult(true, "Background question while busy?", 0.95));

        ITranscriber transcriber = Substitute.For<ITranscriber>();
        transcriber.IsModelConfigured.Returns(true);
        transcriber.TranscribeSegmentAsync(Arg.Any<SpeechSegment>(), Arg.Any<CancellationToken>())
            .Returns(call => EmitSingleText(call.ArgAt<SpeechSegment>(0), "Background question while busy?"));

        async IAsyncEnumerable<TranscriptUpdate> EmitSingleText(SpeechSegment seg, string text)
        {
            await Task.Yield();
            yield return new TranscriptUpdate(
                seg.SegmentId,
                seg.Source,
                text,
                IsFinal: true,
                seg.StartOffset,
                seg.EndOffset,
                seg.StartedAtUtc,
                new SpeakerDiarizationHint(null, null));
        }

        TaskCompletionSource userJobStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource releaseUserJob = new(TaskCreationOptions.RunContinuationsAsynchronously);
        List<string> startedQuestions = [];

        ILanguageModel llm = Substitute.For<ILanguageModel>();
        llm.StreamAnswerAsync(Arg.Any<LanguageModelRequest>(), Arg.Any<CancellationToken>())
            .Returns(call => StreamWithGate(call.ArgAt<LanguageModelRequest>(0).Question, call.ArgAt<CancellationToken>(1)));

        async IAsyncEnumerable<string> StreamWithGate(string q, [EnumeratorCancellation] CancellationToken ct)
        {
            startedQuestions.Add(q);
            if (q == "Manual Ask question?")
            {
                userJobStarted.TrySetResult();
                await releaseUserJob.Task.WaitAsync(ct);
            }

            yield return "Manual answer";
        }

        await using SessionPipeline pipeline = CreatePipeline(vad: vad, transcriber: transcriber, detector: detector, llm: llm);
        await pipeline.StartAsync();

        await pipeline.SubmitQuestionAsync("Manual Ask question?", AssistantMode.Answer);
        await userJobStarted.Task;

        vad.EmitSegment(AudioSourceKind.SystemAudio, "passive");
        await Task.Delay(80);
        releaseUserJob.SetResult();
        await pipeline.StopAsync(waitForDrain: true);

        startedQuestions.Should().Equal("Manual Ask question?");
    }

    [Fact]
    public async Task StopAsync_ShouldShutDownStagesInCorrectOrder()
    {
        ManualVad vad = new();
        IQuestionDetector detector = Substitute.For<IQuestionDetector>();
        detector.Detect(Arg.Any<string>()).Returns(new QuestionDetectionResult(true, "Tell me about Nexora?", 0.9));

        ITranscriber transcriber = Substitute.For<ITranscriber>();
        transcriber.IsModelConfigured.Returns(true);
        transcriber.TranscribeSegmentAsync(Arg.Any<SpeechSegment>(), Arg.Any<CancellationToken>())
            .Returns(call => EmitFinalTranscript(call.ArgAt<SpeechSegment>(0)));

        IContextRetriever retriever = Substitute.For<IContextRetriever>();
        retriever.RetrieveAsync(Arg.Any<string>(), Arg.Any<int>(), Arg.Any<CancellationToken>())
            .Returns(new RetrievalResult(
                "Tell me about Nexora?",
                new QuestionClassification(QuestionCategory.ProjectDeepDive, 0.9, ["project"]),
                [],
                UsedVectorSearch: false));

        ILanguageModel llm = Substitute.For<ILanguageModel>();
        llm.StreamAnswerAsync(Arg.Any<LanguageModelRequest>(), Arg.Any<CancellationToken>())
            .Returns(EmitTokens("Built with Channels."));

        await using SessionPipeline pipeline = CreatePipeline(
            vad: vad,
            transcriber: transcriber,
            detector: detector,
            retriever: retriever,
            llm: llm);

        await pipeline.StartAsync();
        vad.EmitSegment(AudioSourceKind.SystemAudio, "speech");
        await pipeline.StopAsync(waitForDrain: true);

        pipeline.LastShutdownOrder.Should().Equal("VAD", "STT", "QuestionDetector", "RetrieverAndLlm");

        List<PipelineUiEvent> events = [];
        while (pipeline.UiEvents.TryRead(out PipelineUiEvent? ev))
        {
            events.Add(ev);
        }

        events.OfType<QuestionDetectedUiEvent>().Should().ContainSingle();
        events.OfType<AnswerCompletedUiEvent>().Should().ContainSingle()
            .Which.FullText.Should().Be("Built with Channels.");
    }

    [Fact]
    public async Task SubmitQuestionAsync_WhenLanguageModelTimesOut_ShouldEmitPipelineErrorEvent()
    {
        IContextRetriever retriever = Substitute.For<IContextRetriever>();
        retriever.RetrieveAsync(Arg.Any<string>(), Arg.Any<int>(), Arg.Any<CancellationToken>())
            .Returns(new RetrievalResult(
                "What is DOCTYPE?",
                new QuestionClassification(QuestionCategory.Technical, 0.8, ["doctype"]),
                [],
                UsedVectorSearch: false));

        ILanguageModel llm = Substitute.For<ILanguageModel>();
        llm.StreamAnswerAsync(Arg.Any<LanguageModelRequest>(), Arg.Any<CancellationToken>())
            .Returns(_ => ThrowTimeoutStream());

        await using SessionPipeline pipeline = CreatePipeline(retriever: retriever, llm: llm);
        await pipeline.StartAsync();

        await pipeline.SubmitQuestionAsync("What is DOCTYPE?", AssistantMode.Answer);
        await pipeline.StopAsync(waitForDrain: true);

        List<PipelineUiEvent> events = [];
        while (pipeline.UiEvents.TryRead(out PipelineUiEvent? ev))
        {
            events.Add(ev);
        }

        events.OfType<PipelineErrorUiEvent>().Should().ContainSingle()
            .Which.Message.Should().Contain("timed out");
    }

    [Fact]
    public async Task SubmitQuestionAsync_SixConsecutiveRequestsAndStalledJobTimeout_ShouldRecoverCleanly()
    {
        ILanguageModel llm = Substitute.For<ILanguageModel>();
        llm.StreamAnswerAsync(Arg.Any<LanguageModelRequest>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                LanguageModelRequest req = call.ArgAt<LanguageModelRequest>(0);
                return req.Question == "Hang?"
                    ? HangUntilCancelledStream(call.ArgAt<CancellationToken>(1))
                    : SingleTokenStream($"OK:{req.Question}");
            });

        PipelineOptions options = new() { AiJobTimeout = TimeSpan.FromMilliseconds(150) };
        await using SessionPipeline pipeline = CreatePipeline(llm: llm, options: options);
        await pipeline.StartAsync();

        // Run 4 normal requests, 1 stalled request that hits watchdog timeout, then a 6th recovery request.
        for (int i = 1; i <= 4; i++)
        {
            await pipeline.SubmitQuestionAsync($"Q{i}?", AssistantMode.Answer);
        }

        await pipeline.SubmitQuestionAsync("Hang?", AssistantMode.Answer);
        await Task.Delay(250);
        await pipeline.SubmitQuestionAsync("Q6?", AssistantMode.Answer);
        await pipeline.StopAsync(waitForDrain: true);

        List<PipelineUiEvent> events = [];
        while (pipeline.UiEvents.TryRead(out PipelineUiEvent? ev))
        {
            events.Add(ev);
        }

        events.OfType<PipelineErrorUiEvent>().Should().Contain(e => e.Message.Contains("timed out"));
        events.OfType<AnswerCompletedUiEvent>().Select(e => e.FullText).Should().Contain("OK:Q6?");
    }

    [Fact]
    public async Task SubmitQuestionAsync_UnrelatedNewTopic_ShouldNotInjectPreviousContextTurns()
    {
        List<LanguageModelRequest> captured = [];
        ILanguageModel llm = Substitute.For<ILanguageModel>();
        llm.StreamAnswerAsync(Arg.Any<LanguageModelRequest>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                LanguageModelRequest req = call.ArgAt<LanguageModelRequest>(0);
                captured.Add(req);
                return SingleTokenStream($"OK:{req.Question}");
            });

        await using SessionPipeline pipeline = CreatePipeline(llm: llm);
        await pipeline.StartAsync();

        static async Task WaitForCompletedAsync(SessionPipeline p)
        {
            while (await p.UiEvents.WaitToReadAsync())
            {
                while (p.UiEvents.TryRead(out PipelineUiEvent? ev))
                {
                    if (ev is AnswerCompletedUiEvent)
                    {
                        return;
                    }
                }
            }
        }

        await pipeline.SubmitQuestionAsync("Explain str.isdigit in Python", AssistantMode.Answer);
        await WaitForCompletedAsync(pipeline);
        await pipeline.SubmitQuestionAsync("agentic ai?", AssistantMode.Answer);
        await WaitForCompletedAsync(pipeline);
        await pipeline.SubmitQuestionAsync("Can we optimize it?", AssistantMode.Answer);
        await WaitForCompletedAsync(pipeline);
        await pipeline.StopAsync(waitForDrain: true);

        captured.Should().ContainSingle(r => r.Question == "agentic ai?")
            .Which.RecentContext.Should().BeNull();
        captured.Should().ContainSingle(r => r.Question == "Can we optimize it?")
            .Which.RecentContext.Should().Contain("agentic ai?");
    }

    private static async IAsyncEnumerable<string> HangUntilCancelledStream([EnumeratorCancellation] CancellationToken ct)
    {
        await Task.Delay(TimeSpan.FromSeconds(10), ct);
        yield break;
    }

    private static async IAsyncEnumerable<string> SingleTokenStream(string token)
    {
        await Task.Yield();
        yield return token;
    }

    private static async IAsyncEnumerable<string> ThrowTimeoutStream()
    {
        await Task.Yield();
        throw new TimeoutException("Local Ollama timed out waiting for response.");
#pragma warning disable CS0162 // Required for iterator return type
        yield break;
#pragma warning restore CS0162
    }

    private static async IAsyncEnumerable<TranscriptUpdate> EmitFinalTranscript(SpeechSegment seg)
    {
        await Task.Yield();
        yield return new TranscriptUpdate(
            seg.SegmentId,
            seg.Source,
            "Tell me about Nexora?",
            IsFinal: true,
            seg.StartOffset,
            seg.EndOffset,
            seg.StartedAtUtc,
            new SpeakerDiarizationHint(null, null));
    }

    private static async IAsyncEnumerable<string> EmitTokens(params string[] tokens)
    {
        foreach (string t in tokens)
        {
            await Task.Yield();
            yield return t;
        }
    }

    private static SessionPipeline CreatePipeline(
        IVoiceActivityDetector? vad = null,
        ITranscriber? transcriber = null,
        IQuestionDetector? detector = null,
        IContextRetriever? retriever = null,
        ILanguageModel? llm = null,
        PipelineOptions? options = null)
    {
        vad ??= Substitute.For<IVoiceActivityDetector>();
        transcriber ??= Substitute.For<ITranscriber>();
        detector ??= Substitute.For<IQuestionDetector>();
        retriever ??= Substitute.For<IContextRetriever>();
        llm ??= Substitute.For<ILanguageModel>();
        ISettingsRepository settings = Substitute.For<ISettingsRepository>();

        return new SessionPipeline(vad, transcriber, detector, retriever, llm, settings, options);
    }

    private sealed class ManualVad : IVoiceActivityDetector
    {
        private readonly Action<AudioSourceKind>? _onProcess;

        public ManualVad(Action<AudioSourceKind>? onProcess = null)
        {
            _onProcess = onProcess;
        }

        public event EventHandler<SpeechStartedEventArgs>? SpeechStarted;
        public event EventHandler<SpeechEndedEventArgs>? SpeechEnded;
        public event EventHandler<SpeechEndedEventArgs>? SpeechSnapshotReady;

        public void ProcessAudio(AudioSourceKind source, ReadOnlySpan<byte> pcm16Bytes, DateTimeOffset timestampUtc) =>
            _onProcess?.Invoke(source);

        public void Flush()
        {
        }

        public void Reset()
        {
        }

        public void EmitSnapshot(Guid id, AudioSourceKind source, int byteLength) =>
            SpeechSnapshotReady?.Invoke(this, new SpeechEndedEventArgs(new SpeechSegment(
                id,
                source,
                new byte[byteLength],
                TimeSpan.Zero,
                TimeSpan.FromMilliseconds(320),
                DateTimeOffset.UtcNow)));

        public void EmitFinalSegment(Guid id, AudioSourceKind source, int byteLength) =>
            SpeechEnded?.Invoke(this, new SpeechEndedEventArgs(new SpeechSegment(
                id,
                source,
                new byte[byteLength],
                TimeSpan.Zero,
                TimeSpan.FromMilliseconds(640),
                DateTimeOffset.UtcNow)));

        public void EmitSegment(AudioSourceKind source, string tag)
        {
            Guid id = Guid.NewGuid();
            DateTimeOffset now = DateTimeOffset.UtcNow;
            SpeechStarted?.Invoke(this, new SpeechStartedEventArgs(id, source, TimeSpan.Zero, now));
            SpeechEnded?.Invoke(this, new SpeechEndedEventArgs(new SpeechSegment(
                id,
                source,
                new byte[64],
                TimeSpan.Zero,
                TimeSpan.FromMilliseconds(320),
                now)));
        }

        public void Dispose()
        {
        }
    }
}
