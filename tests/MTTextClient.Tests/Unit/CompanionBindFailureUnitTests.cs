extern alias companion;

using System.Net.Sockets;
using FluentAssertions;
using MTTextClient.Tests.Infrastructure;
using Xunit;
using NativeCompanionServer = companion::MTTextClient.Core.Diagnostics.Companion.NativeCompanionServer;

namespace MTTextClient.Tests.Unit;

[Trait("Category", TraitCategories.Unit)]
public sealed class CompanionBindFailureUnitTests
{
    [Fact]
    public void AddressInUse_KeepsTheRetryableMarker()
    {
        string message = NativeCompanionServer.BindFailureMessage(4311, 3, SocketError.AddressAlreadyInUse);

        message.Should().Be("Companion listener could not start: diagnostic port 4311 is already in use after 3 bind attempts.");
    }

    [Fact]
    public void FreePort_ReportsTheBindRace()
    {
        string message = NativeCompanionServer.BindFailureMessage(4312, 3, SocketError.Success);

        message.Should().Be("Companion listener could not start: diagnostic port 4312 could not be bound after 3 attempts.");
    }

    [Fact]
    public void OtherSocketFault_KeepsItsOwnErrorAndDoesNotClaimThePortIsInUse()
    {
        string message = NativeCompanionServer.BindFailureMessage(4313, 3, SocketError.AccessDenied);

        message.Should().Be("Companion listener bind failed: diagnostic port 4313 reported AccessDenied after 3 bind attempts.");
        message.Should().NotContain("already in use");
        message.Should().NotStartWith("Companion listener could not start");
    }
}
