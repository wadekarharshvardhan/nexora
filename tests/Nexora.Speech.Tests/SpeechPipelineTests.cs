using System.Buffers.Binary;
using System.Net;
using System.Security.Cryptography;
using FluentAssertions;
using Nexora.Core.Abstractions;
using Nexora.Core.Models;
using Nexora.Speech.Evaluation;
using Nexora.Speech.Models;
using Nexora.Speech.Questions;
using Nexora.Speech.Vad;

namespace Nexora.Speech.Tests;

public sealed class SpeechPipelineTests
{
    [Fact]
    public void SileroVad_ShouldPreserve400msPreRollAndRespect800msHangover()
    {
        // First 20 frames (640 ms) silence, next 5 frames speech, 10 frames (320 ms) pause (< 800 ms),
        // next 5 frames speech, then 26 frames (832 ms) silence (>= 800 ms).
        Queue<float> probabilities = new(
            Enumerable.Repeat(0.05f, 20)
                .Concat(Enumerable.Repeat(0.90f, 5))
                .Concat(Enumerable.Repeat(0.05f, 10))
                .Concat(Enumerable.Repeat(0.90f, 5))
                .Concat(Enumerable.Repeat(0.05f, 26)));

        FakeVadEngine fakeEngine = new(probabilities);
        using SileroVoiceActivityDetector vad = new(
            () => fakeEngine,
            speechThreshold: 0.5f,
            preRollFrames: 13,
            hangoverFrames: 25);

        List<SpeechStartedEventArgs> started = [];
        List<SpeechEndedEventArgs> ended = [];
        vad.SpeechStarted += (_, e) => started.Add(e);
        vad.SpeechEnded += (_, e) => ended.Add(e);

        // Tag each 32 ms frame with its frame index as its first Int16 sample so we can verify exact pre-roll inclusion.
        for (int frameIndex = 0; frameIndex < 66; frameIndex++)
        {
            byte[] frameBytes = new byte[SileroVoiceActivityDetector.FrameBytes];
            BinaryPrimitives.WriteInt16LittleEndian(frameBytes, (short)(frameIndex + 1));
            vad.ProcessAudio(AudioSourceKind.Microphone, frameBytes, DateTimeOffset.UtcNow);
        }

        // Only 1 continuous segment should be emitted (the 320 ms pause did not split the sentence).
        started.Should().ContainSingle();
        ended.Should().ContainSingle();

        SpeechSegment segment = ended[0].Segment;
        segment.Source.Should().Be(AudioSourceKind.Microphone);

        // Speech began at frameIndex 20; 13 pre-roll frames mean frames 7..65 (59 frames) are included.
        short firstPreservedTag = BinaryPrimitives.ReadInt16LittleEndian(segment.Pcm16Bytes.Span);
        firstPreservedTag.Should().Be(8); // frameIndex 7 -> tag 8
        segment.Pcm16Bytes.Length.Should().Be((13 + 5 + 10 + 5 + 25) * SileroVoiceActivityDetector.FrameBytes);
    }

    [Fact]
    public async Task ModelDownloadHelper_ShouldReportProgressAndRejectChecksumMismatch()
    {
        byte[] payload = "nexora-test-model-bytes"u8.ToArray();
        string validSha256 = Convert.ToHexString(SHA256.HashData(payload));

        string tempDir = Path.Combine(Path.GetTempPath(), "NexoraSpeechTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);

        try
        {
            using HttpClient client = new(new StubHttpMessageHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(payload)
            }));

            using ModelDownloadHelper helper = new(client);
            List<ModelDownloadProgress> progressUpdates = [];
            IProgress<ModelDownloadProgress> progress = new Progress<ModelDownloadProgress>(p => progressUpdates.Add(p));

            string validDest = Path.Combine(tempDir, "model.bin");
            await helper.DownloadAndVerifyAsync("TestModel", "https://example.test/model.bin", validDest, validSha256, progress);

            File.Exists(validDest).Should().BeTrue();
            (await File.ReadAllBytesAsync(validDest)).Should().Equal(payload);

            string badDest = Path.Combine(tempDir, "bad-model.bin");
            Func<Task> badAct = async () => await helper.DownloadAndVerifyAsync(
                "BadModel",
                "https://example.test/model.bin",
                badDest,
                new string('0', 64));

            await badAct.Should().ThrowAsync<InvalidDataException>().WithMessage("*Checksum verification failed*");
            File.Exists(badDest).Should().BeFalse();
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    [Theory]
    [InlineData("Hello Nexora project", "Hello, Nexora project!", 0.0)]
    [InlineData("one two three four", "one two five four", 0.25)]
    [InlineData("one two", "one two three", 0.5)]
    public void WordErrorRateCalculator_ShouldComputeExpectedWer(string reference, string hypothesis, double expectedWer)
    {
        double wer = WordErrorRateCalculator.CalculateWer(reference, hypothesis);
        wer.Should().BeApproximately(expectedWer, 0.001);
    }

    [Theory]
    [InlineData("Tell me about the Nexora project?", true)]
    [InlineData("Walk me through how you implemented audio capture", true)]
    [InlineData("Write binary search in JavaScript", true)]
    [InlineData("How does async await work in C#", true)]
    [InlineData("ho", false)]
    [InlineData("hi?", false)]
    [InlineData("Yes I agree with that point.", false)]
    public void QuestionDetector_ShouldDistinguishQuestionsFromStatements(string utterance, bool expectedIsQuestion)
    {
        RuleBasedQuestionDetector detector = new();
        QuestionDetectionResult result = detector.Detect(utterance);

        result.IsQuestion.Should().Be(expectedIsQuestion);
    }

    private sealed class FakeVadEngine : ISileroVadEngine
    {
        private readonly Queue<float> _probabilities;

        public FakeVadEngine(Queue<float> probabilities)
        {
            _probabilities = probabilities;
        }

        public float PredictSpeechProbability(ReadOnlySpan<float> frame512Samples) =>
            _probabilities.Count > 0 ? _probabilities.Dequeue() : 0f;

        public void ResetState()
        {
        }

        public void Dispose()
        {
        }
    }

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
