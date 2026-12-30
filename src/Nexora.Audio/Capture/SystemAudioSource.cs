using Microsoft.Extensions.Logging;
using NAudio.CoreAudioApi;
using NAudio.Wave;
using Nexora.Audio.Devices;
using Nexora.Core.Models;

namespace Nexora.Audio.Capture;

/// <summary>
/// Captures desktop/system audio via WASAPI loopback as a separate stream from microphone input.
/// </summary>
public sealed class SystemAudioSource : WasapiAudioSourceBase
{
    public SystemAudioSource(
        NAudioDeviceEnumerator deviceEnumerator,
        ILogger<SystemAudioSource> logger)
        : base(deviceEnumerator, logger)
    {
    }

    public override AudioSourceKind SourceKind => AudioSourceKind.SystemAudio;
    protected override DataFlow EndpointFlow => DataFlow.Render;
    protected override bool EmitSilenceWhenIdle => true;

    protected override WasapiRecorder BuildRecorder(MMDevice device) =>
        new WasapiRecorderBuilder()
            .WithDevice(device)
            .WithLoopbackCapture()
            .WithPollingSync()
            .WithBufferLength(20)
            .Build();
}
