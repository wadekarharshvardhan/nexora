using System.Runtime.InteropServices;
using NAudio.CoreAudioApi;
using Nexora.Core.Abstractions;
using Nexora.Core.Models;

namespace Nexora.Audio.Devices;

/// <summary>
/// Enumerates Windows WASAPI capture and render devices and listens for plug/unplug notifications.
/// </summary>
public sealed class NAudioDeviceEnumerator : IAudioDeviceEnumerator
{
    private readonly MMDeviceEnumerator _enumerator = new();
    private readonly MMDeviceNotificationClient _notificationClient;
    private bool _disposed;

    public NAudioDeviceEnumerator()
    {
        _notificationClient = _enumerator.CreateNotificationClient(useSynchronizationContext: false);
        _notificationClient.DeviceStateChanged += OnEndpointChanged;
        _notificationClient.DeviceAdded += OnEndpointChanged;
        _notificationClient.DeviceRemoved += OnEndpointChanged;
        _notificationClient.DefaultDeviceChanged += OnEndpointChanged;
        _notificationClient.PropertyValueChanged += OnEndpointChanged;
    }

    /// <inheritdoc />
    public event EventHandler? DevicesChanged;

    /// <inheritdoc />
    public IReadOnlyList<AudioDeviceInfo> GetMicrophoneDevices() =>
        GetDevices(DataFlow.Capture, AudioSourceKind.Microphone);

    /// <inheritdoc />
    public IReadOnlyList<AudioDeviceInfo> GetSystemOutputDevices() =>
        GetDevices(DataFlow.Render, AudioSourceKind.SystemAudio);

    internal MMDevice ResolveDevice(DataFlow dataFlow, string? deviceId)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        if (!string.IsNullOrWhiteSpace(deviceId))
        {
            MMDevice explicitDevice = _enumerator.GetDevice(deviceId);
            if (explicitDevice.State == DeviceState.Active)
            {
                return explicitDevice;
            }

            explicitDevice.Dispose();
            throw new InvalidOperationException($"Audio device '{deviceId}' is not active.");
        }

        return _enumerator.GetDefaultAudioEndpoint(dataFlow, Role.Multimedia);
    }

    internal bool IsDeviceActive(string? deviceId)
    {
        if (_disposed || string.IsNullOrWhiteSpace(deviceId))
        {
            return false;
        }

        try
        {
            using MMDevice device = _enumerator.GetDevice(deviceId);
            return device.State == DeviceState.Active;
        }
        catch (Exception ex) when (ex is COMException or ArgumentException)
        {
            return false;
        }
    }

    private List<AudioDeviceInfo> GetDevices(DataFlow flow, AudioSourceKind sourceKind)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        string? defaultDeviceId = TryGetDefaultDeviceId(flow);
        using MMDeviceCollection collection = _enumerator.EnumerateAudioEndPoints(flow, DeviceState.Active);

        List<AudioDeviceInfo> results = new(collection.Count);
        foreach (MMDevice device in collection)
        {
            using (device)
            {
                results.Add(new AudioDeviceInfo(
                    device.ID,
                    device.FriendlyName,
                    sourceKind,
                    string.Equals(device.ID, defaultDeviceId, StringComparison.OrdinalIgnoreCase)));
            }
        }

        return results;
    }

    private string? TryGetDefaultDeviceId(DataFlow flow)
    {
        try
        {
            using MMDevice defaultDevice = _enumerator.GetDefaultAudioEndpoint(flow, Role.Multimedia);
            return defaultDevice.ID;
        }
        catch (COMException)
        {
            return null;
        }
    }

    private void OnEndpointChanged(object? sender, EventArgs e) =>
        DevicesChanged?.Invoke(this, EventArgs.Empty);

    /// <inheritdoc />
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _notificationClient.DeviceStateChanged -= OnEndpointChanged;
        _notificationClient.DeviceAdded -= OnEndpointChanged;
        _notificationClient.DeviceRemoved -= OnEndpointChanged;
        _notificationClient.DefaultDeviceChanged -= OnEndpointChanged;
        _notificationClient.PropertyValueChanged -= OnEndpointChanged;
        _notificationClient.Dispose();
        _enumerator.Dispose();
        _disposed = true;
    }
}
