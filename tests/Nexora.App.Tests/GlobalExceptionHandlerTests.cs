using System.IO;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using Nexora.App.Logging;
using Nexora.App.Services;
using NSubstitute;

namespace Nexora.App.Tests;

public sealed class GlobalExceptionHandlerTests
{
    [Fact]
    public void GetLogsDirectory_ShouldTargetNexoraLogsUnderLocalAppData()
    {
        string fakeLocalAppData = Path.Combine("C:", "Users", "TestUser", "AppData", "Local");

        string logsDirectory = AppLogPaths.GetLogsDirectory(fakeLocalAppData);

        logsDirectory.Should().Be(Path.Combine(fakeLocalAppData, "Nexora", "logs"));
    }

    [Fact]
    public void HandleException_WhenShowDialogIsTrue_ShouldLogAndShowFriendlyDialog()
    {
        ILogger<GlobalExceptionHandler> logger = Substitute.For<ILogger<GlobalExceptionHandler>>();
        IUserErrorNotifier notifier = Substitute.For<IUserErrorNotifier>();
        using GlobalExceptionHandler handler = new(logger, notifier, @"C:\Temp\Nexora\logs");
        InvalidOperationException exception = new("Simulated failure");

        handler.HandleException(exception, "UnitTest", showDialog: true);

        notifier.Received(1).ShowError(
            "Nexora - Unexpected Error",
            Arg.Is<string>(msg =>
                msg.Contains("Something unexpected happened", StringComparison.Ordinal) &&
                msg.Contains(@"C:\Temp\Nexora\logs", StringComparison.Ordinal)));
    }

    [Fact]
    public void HandleException_WhenShowDialogIsFalse_ShouldNotShowDialog()
    {
        ILogger<GlobalExceptionHandler> logger = Substitute.For<ILogger<GlobalExceptionHandler>>();
        IUserErrorNotifier notifier = Substitute.For<IUserErrorNotifier>();
        using GlobalExceptionHandler handler = new(logger, notifier, @"C:\Temp\Nexora\logs");

        handler.HandleException(new InvalidOperationException("Background error"), "TaskScheduler", showDialog: false);

        notifier.DidNotReceiveWithAnyArgs().ShowError(default!, default!);
    }
}
