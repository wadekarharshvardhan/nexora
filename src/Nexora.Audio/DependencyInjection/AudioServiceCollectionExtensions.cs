using Microsoft.Extensions.DependencyInjection;
using Nexora.Audio.Capture;
using Nexora.Audio.Devices;
using Nexora.Core.Abstractions;

namespace Nexora.Audio.DependencyInjection;

/// <summary>
/// Registers WASAPI audio enumeration and dual-stream capture services in DI.
/// </summary>
public static class AudioServiceCollectionExtensions
{
    public static IServiceCollection AddNexoraAudio(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.AddSingleton<NAudioDeviceEnumerator>();
        services.AddSingleton<IAudioDeviceEnumerator>(sp => sp.GetRequiredService<NAudioDeviceEnumerator>());
        services.AddSingleton<MicrophoneAudioSource>();
        services.AddSingleton<SystemAudioSource>();
        services.AddSingleton<IAudioCapture, DualStreamAudioCapture>();

        return services;
    }
}
