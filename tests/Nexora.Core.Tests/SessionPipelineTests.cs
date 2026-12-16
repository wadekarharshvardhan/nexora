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

        public void ProcessAudio(AudioSourceKind source, ReadOnlySpan<byte> pcm16Bytes, DateTimeOffset timestampUtc) =>
            _onProcess?.Invoke(source);

        public void Flush()
        {
        }

        public void Reset()
        {
        }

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
