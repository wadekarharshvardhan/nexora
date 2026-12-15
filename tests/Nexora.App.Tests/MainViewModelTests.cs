using System.Threading.Channels;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Nexora.App.Services;
using Nexora.App.ViewModels;
using Nexora.Core.Abstractions;
using Nexora.Core.Models;
using NSubstitute;

namespace Nexora.App.Tests;

public sealed class MainViewModelTests
{
    [Fact]
    public async Task StartCapture_WhenConsentDeclined_ShouldNotStartCapture()
    {
        (MainViewModel vm, IAudioCapture capture, ISettingsRepository settings, IConsentDialogService consent) = CreateSubject();
        await using (vm)
        {
            settings.GetSettingAsync(MainViewModel.ConsentSettingKey, Arg.Any<CancellationToken>())
                .Returns((string?)null);
            consent.ConfirmCaptureConsentAsync(true, Arg.Any<CancellationToken>())
                .Returns(false);

            await vm.StartCaptureCommand.ExecuteAsync(null);

            vm.IsCapturing.Should().BeFalse();
            await capture.DidNotReceiveWithAnyArgs().StartAsync(default!, default);
            await settings.DidNotReceiveWithAnyArgs().SetSettingAsync(default!, default!, default);
        }
    }

    [Fact]
    public async Task StartAndStopCapture_WhenConsentAccepted_ShouldPersistConsentAndToggleState()
    {
        (MainViewModel vm, IAudioCapture capture, ISettingsRepository settings, IConsentDialogService consent) = CreateSubject();
        await using (vm)
        {
            settings.GetSettingAsync(MainViewModel.ConsentSettingKey, Arg.Any<CancellationToken>())
                .Returns((string?)null);
            consent.ConfirmCaptureConsentAsync(true, Arg.Any<CancellationToken>())
                .Returns(true);

            await vm.StartCaptureCommand.ExecuteAsync(null);

            vm.IsCapturing.Should().BeTrue();
            await settings.Received(1).SetSettingAsync(MainViewModel.ConsentSettingKey, "true", Arg.Any<CancellationToken>());
            await capture.Received(1).StartAsync(
                Arg.Is<AudioCaptureSelection>(s =>
                    s.MicrophoneDeviceId == "mic-1" &&
                    s.SystemDeviceId == "sys-1" &&
                    s.CaptureMicrophone &&
                    s.CaptureSystemAudio),
                Arg.Any<CancellationToken>());

            await vm.StopCaptureCommand.ExecuteAsync(null);

            vm.IsCapturing.Should().BeFalse();
            vm.MicrophoneLevel.Should().Be(0);
            vm.SystemAudioLevel.Should().Be(0);
            await capture.Received(1).StopAsync(Arg.Any<CancellationToken>());
        }
    }

    private static (MainViewModel ViewModel, IAudioCapture Capture, ISettingsRepository Settings, IConsentDialogService Consent) CreateSubject()
    {
        IAudioDeviceEnumerator enumerator = Substitute.For<IAudioDeviceEnumerator>();
        enumerator.GetMicrophoneDevices().Returns([new AudioDeviceInfo("mic-1", "Default Mic", AudioSourceKind.Microphone, true)]);
        enumerator.GetSystemOutputDevices().Returns([new AudioDeviceInfo("sys-1", "Default Speakers", AudioSourceKind.SystemAudio, true)]);

        Channel<AudioFrame> micChannel = Channel.CreateUnbounded<AudioFrame>();
        Channel<AudioFrame> sysChannel = Channel.CreateUnbounded<AudioFrame>();

        IAudioCapture capture = Substitute.For<IAudioCapture>();
        capture.MicrophoneFrames.Returns(micChannel.Reader);
        capture.SystemAudioFrames.Returns(sysChannel.Reader);

        ISettingsRepository settings = Substitute.For<ISettingsRepository>();
        IConsentDialogService consent = Substitute.For<IConsentDialogService>();
        IFileSaveDialogService fileSave = Substitute.For<IFileSaveDialogService>();
        IUiDispatcher dispatcher = new ImmediateUiDispatcher();

        ProfileViewModel profileVm = new(
            Substitute.For<IDocumentImportService>(),
            settings,
            Substitute.For<IContextIndexer>(),
            Substitute.For<IFileOpenDialogService>(),
            NullLogger<ProfileViewModel>.Instance);

        ContextViewModel contextVm = new(
            Substitute.For<IContextRetriever>(),
            Substitute.For<IContextIndexer>(),
            settings);

        AiAssistantViewModel assistantVm = new(
            Substitute.For<IAiSettingsService>(),
            Substitute.For<IContextRetriever>(),
            settings,
            Substitute.For<ILanguageModel>(),
            dispatcher,
            NullLogger<AiAssistantViewModel>.Instance);

        MainViewModel vm = new(
            enumerator,
            capture,
            settings,
            consent,
            fileSave,
            dispatcher,
            profileVm,
            contextVm,
            assistantVm,
            NullLogger<MainViewModel>.Instance);

        return (vm, capture, settings, consent);
    }

    private sealed class ImmediateUiDispatcher : IUiDispatcher
    {
        public void Invoke(Action action) => action();
    }
}
