using FluentAssertions;

namespace Nexora.Core.Tests;

public sealed class SmokeTests
{
    [Fact]
    public void Solution_Foundation_ShouldBeReady()
    {
        bool isReady = true;

        isReady.Should().BeTrue();
    }
}
