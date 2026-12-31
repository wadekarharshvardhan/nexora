namespace Nexora.Core.Pipeline;

/// <summary>
/// Bounded channel capacities, concurrency caps, and backpressure thresholds for <see cref="SessionPipeline"/>.
/// </summary>
public sealed class PipelineOptions
{
    public int AudioChannelCapacity { get; set; } = 256;
    public int SttChannelCapacity { get; set; } = 16;
    public int TranscriptChannelCapacity { get; set; } = 64;
    public int QuestionChannelCapacity { get; set; } = 1;
    public int UiEventChannelCapacity { get; set; } = 256;

    /// <summary>
    /// Limits concurrent speech-to-text model inferences on weaker PCs.
    /// </summary>
    public int MaxConcurrentSttJobs { get; set; } = 1;

    /// <summary>
    /// Limits concurrent language model generations on weaker PCs.
    /// </summary>
    public int MaxConcurrentLlmJobs { get; set; } = 1;

    /// <summary>
    /// Frames below this normalized RMS are treated as silence and shed first if audio queue nears capacity.
    /// </summary>
    public double SilenceDropThresholdRms { get; set; } = 0.008;

    /// <summary>
    /// Maximum time to wait for each stage to drain gracefully during ordered shutdown.
    /// </summary>
    public TimeSpan StageShutdownTimeout { get; set; } = TimeSpan.FromSeconds(5);

    /// <summary>
    /// Hard upper bound for a single AI answer generation job so stalled HTTP streams never wedge the queue.
    /// </summary>
    public TimeSpan AiJobTimeout { get; set; } = TimeSpan.FromSeconds(45);
}
