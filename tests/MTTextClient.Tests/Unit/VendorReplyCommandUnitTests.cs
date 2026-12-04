using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using FluentAssertions;
using MTShared;
using MTShared.Network;
using MTShared.Network.Notifications;
using MTShared.Types;
using MTTextClient.Commands;
using MTTextClient.Core;
using MTTextClient.Tests.Infrastructure;
using Xunit;

namespace MTTextClient.Tests.Unit;

/// <summary>
/// At the command boundary: a Core reply for margin type, position
/// mode or a transfer must not become <c>success:true</c> by default. The
/// old code wrapped every reply — including "Timeout" and "Not connected" —
/// in <c>CommandResult.Ok</c>; these tests drive the real commands against a
/// scripted vendor notification and pin the failure direction.
/// </summary>
[Trait("Category", TraitCategories.Unit)]
public sealed class VendorReplyCommandUnitTests
{
    [Fact]
    public void Margin_type_rejection_is_a_failure_not_an_ok_reply()
    {
        using Rig rig = Rig.Scripted(new ModifyMarginTypeNotificationData
        {
            success = false,
            message = "Margin type change rejected",
        });

        CommandResult result = rig.Run("set-margin-type", "BTCUSDT", "CROSS", "--confirm");

        result.Success.Should().BeFalse();
        result.Code.Should().Be("rejected");
        result.Message.Should().Contain("Margin type change rejected");
    }

    [Fact]
    public void Position_mode_is_judged_by_the_success_flag_not_the_text()
    {
        // Live 2026-12-04: an applied position-mode change replies success=true with an
        // EMPTY message, so the flag — not the text — decides.
        using Rig rig = Rig.Scripted(new SetPositionModeTypeNotificationData
        {
            success = true,
            message = string.Empty,
        });

        CommandResult result = rig.Run("set-position-mode", "BTCUSDT", "HEDGE", "--confirm");

        result.Success.Should().BeTrue();
        result.Message.Should().Contain("applied");
    }

    [Fact]
    public void Position_mode_failure_with_empty_text_is_not_ok()
    {
        using Rig rig = Rig.Scripted(new SetPositionModeTypeNotificationData
        {
            success = false,
            message = string.Empty,
        });

        CommandResult result = rig.Run("set-position-mode", "BTCUSDT", "HEDGE", "--confirm");

        result.Success.Should().BeFalse();
        result.Code.Should().Be("rejected");
    }

    [Fact]
    public void Margin_type_already_set_is_ok_with_already_set()
    {
        using Rig rig = Rig.Scripted(new ModifyMarginTypeNotificationData
        {
            success = false,
            message = "No need to change margin type.",
        });

        CommandResult result = rig.Run("set-margin-type", "BTCUSDT", "CROSS", "--confirm");

        result.Success.Should().BeTrue();
        result.Message.Should().Contain("already set");
    }

    [Fact]
    public void Fund_transfer_timeout_string_is_unconfirmed_not_ok()
    {
        using Rig rig = Rig.Timeout();

        CommandResult result = rig.Run("fund-transfer", "FUNDING", "USDT", "10", "TRADING", "--confirm");

        result.Success.Should().BeFalse();
        result.Code.Should().Be("unconfirmed");
        result.Message.Should().NotContain("✓");
    }

    [Fact]
    public void Market_transfer_with_no_typed_reply_is_unconfirmed_not_ok()
    {
        using Rig rig = Rig.Timeout();

        CommandResult result = rig.Run("transfer", "USDT", "10", "SPOT", "FUTURES", "--confirm");

        result.Success.Should().BeFalse();
        result.Code.Should().Be("unconfirmed");
        result.Message.Should().NotContain("sent (timed out)");
    }

    private sealed class Rig : IDisposable
    {
        private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
        private const string ProfileName = "scripted-orders";

        private readonly ConnectionManager _manager;
        private readonly CoreConnection _conn;
        private readonly UDPClient _client;

        public ScriptedCore Core { get; }
        public OrdersCommand Command { get; }

        private Rig(object? nextNotification, bool answerNotifications)
        {
            var profile = new ServerProfile
            {
                Name = ProfileName,
                Address = "127.0.0.1",
                Port = FreeUdpPort(),
                ClientToken = "scripted-orders-token",
                Exchange = ExchangeType.BINANCE,
            };

            _conn = new CoreConnection(profile);
            _client = new UDPClient(profile.Address, profile.Port, profile.GetConnectionKeySeed());
            typeof(UDPClient).GetField("_isConnected", Private)!.SetValue(_client, true);
            typeof(CoreConnection).GetField("_udpClient", Private)!.SetValue(_conn, _client);
            typeof(CoreConnection).GetField("_isConnected", Private)!.SetValue(_conn, true);

            _manager = new ConnectionManager();
            var connections = (ConcurrentDictionary<string, CoreConnection>)
                typeof(ConnectionManager).GetField("_connections", Private)!.GetValue(_manager)!;
            connections[ProfileName] = _conn;
            _manager.ActiveConnectionName = ProfileName;

            Command = new OrdersCommand(_manager);
            Core = new ScriptedCore(_client, nextNotification, answerNotifications);
        }

        public static Rig Scripted(object notification) => new(notification, answerNotifications: true);

        public static Rig Timeout() => new(nextNotification: null, answerNotifications: false);

        public CommandResult Run(params string[] args) => Command.Execute(args);

        public void Dispose()
        {
            Core.Dispose();
            try { _conn.Disconnect(); } catch { /* best-effort */ }
            try { _client.Stop(); } catch { /* already stopped */ }
            _manager.Dispose();
        }

        private static int FreeUdpPort()
        {
            using var probe = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
            return ((IPEndPoint)probe.Client.LocalEndPoint!).Port;
        }
    }

    /// <summary>Answers the first notification subscription with the payload
    /// the test chose; with no payload it stays silent so the real timeout
    /// path runs.</summary>
    private sealed class ScriptedCore : IDisposable
    {
        private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;

        private readonly ConcurrentDictionary<int, WeakDelegate<Delegate>> _notifications;
        private readonly HashSet<int> _seen = new();
        private readonly Thread _thread;
        private readonly bool _answer;
        private volatile bool _running = true;
        private object? _next;

        public ScriptedCore(UDPClient client, object? nextNotification, bool answer)
        {
            _next = nextNotification;
            _answer = answer;
            _notifications = (ConcurrentDictionary<int, WeakDelegate<Delegate>>)
                typeof(UDPClient).GetField("_notificationCallbacks", Private)!.GetValue(client)!;
            _thread = new Thread(Loop) { IsBackground = true, Name = "ScriptedOrdersCore" };
            _thread.Start();
        }

        private void Loop()
        {
            while (_running)
            {
                foreach (KeyValuePair<int, WeakDelegate<Delegate>> pair in _notifications)
                {
                    if (!_seen.Add(pair.Key)) continue;
                    if (!_answer || _next == null) continue;

                    object payload = _next;
                    _next = null;
                    try { pair.Value.Invoke(payload); }
                    catch { /* the client filters by notification type */ }
                }
                Thread.Sleep(5);
            }
        }

        public void Dispose()
        {
            _running = false;
            _thread.Join(2_000);
        }
    }
}
