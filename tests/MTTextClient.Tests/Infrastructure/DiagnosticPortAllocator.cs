using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Sockets;

namespace MTTextClient.Tests.Infrastructure;

/// <summary>
/// Hands out diagnostic ports from a band the kernel does not allocate on bind-to-zero
/// (ip_local_port_range is 32768-60999 on this host).
///
/// The fixtures used to reserve a port by binding to port 0 and closing the socket before another
/// process bound it. Every candidate therefore came from the ephemeral range, where any unrelated
/// socket in the window could take the port between the reserve and the handoff. A band outside
/// that range removes the competition; the probe bind still proves the port is free at handoff
/// time, and ports already handed out in this process are skipped so two fixtures never share a
/// candidate.
///
/// Each fixture type owns its own band because xUnit runs test classes in parallel and two
/// fixtures that only release-and-rebind would otherwise be able to pick the same port.
/// </summary>
internal static class DiagnosticPortAllocator
{
    internal const int FleetBase = 20000;
    internal const int FleetCeiling = 30000;
    internal const int LifecycleBase = 30000;
    internal const int LifecycleCeiling = 31000;
    internal const int NativeBase = 31000;
    internal const int NativeCeiling = 32000;

    private static readonly object Gate = new();
    private static readonly Dictionary<int, int> Cursors = new();
    private static readonly HashSet<int> HandedOut = new();

    internal static int Reserve(int basePort, int ceiling)
    {
        lock (Gate)
        {
            if (!Cursors.TryGetValue(basePort, out int cursor)) cursor = basePort;
            for (int attempt = 0; attempt < ceiling - basePort; attempt++)
            {
                int port = cursor++;
                if (cursor >= ceiling) cursor = basePort;
                if (HandedOut.Contains(port)) continue;
                using var socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
                try
                {
                    socket.Bind(new IPEndPoint(IPAddress.Loopback, port));
                }
                catch (SocketException)
                {
                    continue;
                }
                HandedOut.Add(port);
                Cursors[basePort] = cursor;
                return port;
            }
            throw new InvalidOperationException(
                "No free diagnostic port in " + basePort.ToString(System.Globalization.CultureInfo.InvariantCulture)
                + "-" + ceiling.ToString(System.Globalization.CultureInfo.InvariantCulture) + ".");
        }
    }
}
