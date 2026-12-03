using System;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Sockets;
using FluentAssertions;
using MTTextClient.Tests.Infrastructure;
using Xunit;

namespace MTTextClient.Tests.Unit;

[Trait("Category", TraitCategories.Unit)]
public sealed class DiagnosticPortAllocatorUnitTests
{
    [Fact]
    public void Reserve_HandsOutAFreePortInsideTheRequestedBand()
    {
        int port = DiagnosticPortAllocator.Reserve(DiagnosticPortAllocator.LifecycleBase, DiagnosticPortAllocator.LifecycleCeiling);

        port.Should().BeGreaterThanOrEqualTo(DiagnosticPortAllocator.LifecycleBase);
        port.Should().BeLessThan(DiagnosticPortAllocator.LifecycleCeiling);

        // The port is handed out closed, so the fixture that receives it can bind it itself.
        using var socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
        socket.Invoking(s => s.Bind(new IPEndPoint(IPAddress.Loopback, port))).Should().NotThrow();
    }

    [Fact]
    public void Reserve_NeverHandsOutTheSamePortTwiceInOneProcess()
    {
        int first = DiagnosticPortAllocator.Reserve(DiagnosticPortAllocator.NativeBase, DiagnosticPortAllocator.NativeCeiling);
        int second = DiagnosticPortAllocator.Reserve(DiagnosticPortAllocator.NativeBase, DiagnosticPortAllocator.NativeCeiling);

        second.Should().NotBe(first);
    }

    [Fact]
    public void Bands_StayOutsideTheEphemeralRangeTheKernelAllocatesOnBindToZero()
    {
        // The whole point of the bands: a port handed out here cannot be taken by an unrelated
        // socket between the reserve and the handoff. Read the live range rather than assuming it.
        string[]? range = ReadEphemeralRange();
        if (range is null) return;

        int low = int.Parse(range[0], CultureInfo.InvariantCulture);
        int high = int.Parse(range[1], CultureInfo.InvariantCulture);

        AssertOutside(low, high, DiagnosticPortAllocator.FleetBase, DiagnosticPortAllocator.FleetCeiling);
        AssertOutside(low, high, DiagnosticPortAllocator.LifecycleBase, DiagnosticPortAllocator.LifecycleCeiling);
        AssertOutside(low, high, DiagnosticPortAllocator.NativeBase, DiagnosticPortAllocator.NativeCeiling);
    }

    private static void AssertOutside(int low, int high, int basePort, int ceiling)
    {
        bool overlaps = basePort <= high && ceiling - 1 >= low;
        overlaps.Should().BeFalse(
            "band " + basePort.ToString(CultureInfo.InvariantCulture) + "-" + ceiling.ToString(CultureInfo.InvariantCulture)
            + " overlaps the ephemeral range " + low.ToString(CultureInfo.InvariantCulture) + "-" + high.ToString(CultureInfo.InvariantCulture));
    }

    private static string[]? ReadEphemeralRange()
    {
        const string path = "/proc/sys/net/ipv4/ip_local_port_range";
        if (!File.Exists(path)) return null;
        string[] parts = File.ReadAllText(path).Split(new[] { ' ', '\t', '\n' }, StringSplitOptions.RemoveEmptyEntries);
        return parts.Length >= 2 ? parts : null;
    }
}
