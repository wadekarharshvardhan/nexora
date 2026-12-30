using Microsoft.Extensions.Logging;
using NAudio.CoreAudioApi;
using NAudio.Wave;
using Nexora.Audio.Devices;
using Nexora.Core.Models;

namespace Nexora.Audio.Capture;

/// <summary>
/// Captures microphone audio via WASAPI.
/// </summary>
public sealed class MicrophoneAudioSource : WasapiAudioSourceBase
{
    public MicrophoneAudioSource(
        NAudioDeviceEnumerator deviceEnumerator,
        ILogger<MicrophoneAudioSource> logger)
        : base(deviceEnumerator, logger)
    {
    }

    public override AudioSourceKind SourceKind => AudioSourceKind.Microphone;
    protected override DataFlow EndpointFlow => DataFlow.Capture;

    protected override WasapiRecorder BuildRecorder(MMDevice device) =>
        new WasapiRecorderBuilder()
            .WithDevice(device)
            .WithBufferLength(20)
            .Build();
}
