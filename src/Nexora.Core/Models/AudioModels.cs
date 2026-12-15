namespace Nexora.Core.Models;

/// <summary>
/// Describes an available Windows audio input or output endpoint.
/// </summary>
public sealed record AudioDeviceInfo(
    string DeviceId,
    string FriendlyName,
    AudioSourceKind SourceKind,
    bool IsDefault);

/// <summary>
/// Represents a normalized 16 kHz mono 16-bit PCM audio frame tagged with its origin stream.
/// </summary>
public sealed record AudioFrame(
    AudioSourceKind Source,
    ReadOnlyMemory<byte> Pcm16Bytes,
    int SampleRate,
    int Channels,
    double RmsLevel,
    DateTimeOffset CapturedAtUtc);

/// <summary>
/// Represents lifecycle and hardware changes on an audio capture stream.
/// </summary>
public enum AudioSourceState
{
    Stopped = 0,
    Capturing = 1,
    Reinitialized = 2,
    Disconnected = 3,
    Error = 4
}

/// <summary>
/// Event payload describing a capture stream state transition, unplug, or sample-rate reset.
/// </summary>
public sealed class AudioSourceStatusChangedEventArgs : EventArgs
{
    public AudioSourceStatusChangedEventArgs(
        AudioSourceKind sourceKind,
        AudioSourceState state,
        string? message = null)
    {
        SourceKind = sourceKind;
        State = state;
        Message = message;
    }

    public AudioSourceKind SourceKind { get; }
    public AudioSourceState State { get; }
    public string? Message { get; }
}

/// <summary>
/// Specifies which devices and streams to capture during an explicitly started session.
/// </summary>
public sealed record AudioCaptureSelection(
    string? MicrophoneDeviceId,
    string? SystemDeviceId,
    bool CaptureMicrophone = true,
    bool CaptureSystemAudio = true);
