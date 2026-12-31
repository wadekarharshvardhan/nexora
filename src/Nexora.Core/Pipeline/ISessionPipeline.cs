using System.Threading.Channels;
using Nexora.Core.Models;

namespace Nexora.Core.Pipeline;

/// <summary>
/// Coordinates the end-to-end bounded-channel interview pipeline:
/// Audio -> VAD -> STT -> Question detector -> Retriever -> LLM -> UI.
/// </summary>
public interface ISessionPipeline : IAsyncDisposable
{
    bool IsRunning { get; }
    ChannelReader<PipelineUiEvent> UiEvents { get; }

    Task StartAsync(CancellationToken cancellationToken = default);
    Task StopAsync(bool waitForDrain = true, CancellationToken cancellationToken = default);

    Task SubmitQuestionAsync(
        string questionText,
        AssistantMode mode = AssistantMode.Answer,
        CancellationToken cancellationToken = default);

    void CancelActiveAiRequest();

    void EnqueueAudioFrame(AudioFrame frame);
}
