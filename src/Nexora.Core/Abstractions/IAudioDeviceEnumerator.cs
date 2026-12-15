using Nexora.Core.Models;

namespace Nexora.Core.Abstractions;

/// <summary>
/// Enumerates local audio capture and render endpoints and notifies when devices change.
/// </summary>
public interface IAudioDeviceEnumerator : IDisposable
{
    event EventHandler? DevicesChanged;

    IReadOnlyList<AudioDeviceInfo> GetMicrophoneDevices();
    IReadOnlyList<AudioDeviceInfo> GetSystemOutputDevices();
}
