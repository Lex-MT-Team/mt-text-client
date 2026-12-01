using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Threading;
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
/// Read-truth for the TPSL surface: a refresh that produced no list is not an
/// empty book, and it cannot prove absence, cancellation, clearance or effect.
///
/// The failure direction runs on a connection with no wire at all, so
/// <see cref="CoreConnection.ForceRefreshTPSL"/> returns false immediately.
/// The read direction runs against a scripted Core that answers the transient
/// TPSL-book subscription at the point the vendor client hands a list to its
/// registered callback. No packet leaves the loopback interface and nothing
/// here has a trading effect.
/// </summary>
[Trait("Category", TraitCategories.Unit)]
public sealed class TpslReadEvidenceUnitTests
{
    private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
    private const string ProfileName = "tpsl-read-evidence";
    private const long Target = 222;
    private const long Other = 111;

    [Fact]
    public void List_with_a_failed_refresh_reports_read_failed_not_empty()
    {
        using Rig rig = Rig.Scripted(answerReads: false);
        rig.StopTransport();

        CommandResult result = rig.Run("list");

        result.Success.Should().BeFalse();
        result.Code.Should().Be("read_failed");
        result.Message.Should().Contain("read_failed");
        result.Message.Should().NotContain("0 entries");
    }

    [Fact]
    public void List_of_a_read_empty_book_reports_zero_entries_authoritatively()
    {
        using Rig rig = Rig.Scripted(answerReads: true);

        CommandResult result = rig.Run("list");

        result.Success.Should().BeTrue();
        result.Message.Should().Contain("TPSL Positions (0)");
    }

    [Fact]
    public void Cancel_with_a_failed_refresh_is_not_reported_as_done_or_absent()
    {
        using Rig rig = Rig.Scripted(answerReads: false);
        rig.StopTransport();

        CommandResult result = rig.Run("cancel", Target.ToString(), "--confirm");

        result.Success.Should().BeFalse();
        result.Code.Should().Be("read_failed");
        result.Message.Should().NotContain("already_absent");
        result.Message.Should().NotContain("cancelled");
    }

    [Fact]
    public void Cancel_of_an_id_absent_from_a_read_empty_book_is_already_absent()
    {
        using Rig rig = Rig.Scripted(answerReads: true);

        CommandResult result = rig.Run("cancel", Target.ToString(), "--confirm");

        result.Success.Should().BeTrue();
        result.Message.Should().Contain("already_absent");
        rig.Core!.CancelDispatches.Should().Be(0);
    }

    [Fact]
    public void Cancel_after_dispatch_with_no_read_back_is_unconfirmed()
    {
        using Rig rig = Rig.Scripted(answerReads: true, Target);
        rig.Core!.OnCancelDispatched = () =>
        {
            rig.Core.AnswerTpslReads = false;
            rig.DropLink();
        };

        CommandResult result = rig.Run("cancel", Target.ToString(), "--confirm");

        result.Success.Should().BeFalse();
        result.Code.Should().Be("unconfirmed");
        result.Message.Should().NotContain("cancelled");
    }

    [Fact]
    public void Join_with_a_failed_prime_is_read_failed_not_applied()
    {
        using Rig rig = Rig.Scripted(answerReads: false);
        rig.StopTransport();

        CommandResult result = rig.Run("join", Other.ToString(), Target.ToString(), "--confirm");

        result.Success.Should().BeFalse();
        result.Code.Should().Be("read_failed");
        result.Message.Should().NotContain("applied");
    }

    [Fact]
    public void Cancel_many_with_a_failed_prime_is_read_failed()
    {
        using Rig rig = Rig.Scripted(answerReads: false);
        rig.StopTransport();

        CommandResult result = rig.Run("cancel-many", Other.ToString(), Target.ToString(), "--confirm");

        result.Success.Should().BeFalse();
        result.Code.Should().Be("read_failed");
    }

    [Fact]
    public void Cancel_many_after_dispatch_with_no_read_back_reports_rows_unconfirmed()
    {
        using Rig rig = Rig.Scripted(answerReads: true, Target);
        rig.Core!.OnCancelDispatched = () =>
        {
            rig.Core.AnswerTpslReads = false;
            rig.DropLink();
        };

        CommandResult result = rig.Run("cancel-many", Target.ToString(), "--confirm");

        string json = Newtonsoft.Json.Linq.JObject.FromObject(result.Data!).ToString();
        json.Should().Contain("unconfirmed");
        json.Should().NotContain("cancelled");
    }

    [Fact]
    public void Panic_with_no_book_read_is_read_failed_not_not_found()
    {
        using Rig rig = Rig.Scripted(answerReads: false);
        rig.StopTransport();

        CommandResult result = rig.Run("panic", Target.ToString(), "--confirm");

        result.Success.Should().BeFalse();
        result.Code.Should().Be("read_failed");
    }

    [Fact]
    public void Panic_many_with_a_failed_prime_is_read_failed()
    {
        using Rig rig = Rig.Scripted(answerReads: false);
        rig.StopTransport();

        CommandResult result = rig.Run("panic-many", Other.ToString(), Target.ToString(), "--confirm");

        result.Success.Should().BeFalse();
        result.Code.Should().Be("read_failed");
    }

    [Fact]
    public void Panic_many_with_every_row_failed_is_a_failure_carrying_the_rows()
    {
        using Rig rig = Rig.Scripted(answerReads: true, Other);

        CommandResult result = rig.Run("panic-many", Target.ToString(), "--confirm");

        result.Success.Should().BeFalse();
        result.Code.Should().Be("panic_failed");
        result.Message.Should().Contain("0 succeeded, 1 failed");
        result.Message.Should().Contain("NOT_FOUND");
        string json = Newtonsoft.Json.Linq.JObject.FromObject(result.Data!).ToString();
        json.Should().Contain("\"success\": false");
    }

    [Fact]
    public void Panic_many_with_an_ok_ack_but_the_tpsl_still_present_is_unconfirmed()
    {
        using Rig rig = Rig.Scripted(answerReads: true, Target);
        rig.Core!.NextNotification = new PanicSellNotificationData
        {
            success = true,
            message = "closed",
        };

        CommandResult result = rig.Run("panic-many", Target.ToString(), "--confirm");

        result.Success.Should().BeFalse();
        result.Code.Should().Be("panic_failed");
        result.Message.Should().Contain("still present");
    }

    [Fact]
    public void Close_by_tpsl_with_a_failed_tpsl_read_reports_read_failed_not_no_tpsl()
    {
        using Rig rig = Rig.Scripted(answerReads: false);
        rig.StopTransport();

        CommandResult result = rig.RunOrders("close-by-tpsl", "BTCUSDT", "--confirm");

        result.Success.Should().BeFalse();
        result.Code.Should().Be("read_failed");
        result.Message.Should().NotContain("No TPSL found");
    }

    private sealed class Rig : IDisposable
    {
        private readonly ConnectionManager _manager;
        private readonly CoreConnection _conn;
        private UDPClient? _client;

        public ScriptedCore? Core { get; }
        public TPSLCommand Command { get; }
        public OrdersCommand Orders { get; }

        private Rig(bool wire, bool answerReads, long[] book)
        {
            var profile = new ServerProfile
            {
                Name = ProfileName,
                Address = "127.0.0.1",
                Port = FreeUdpPort(),
                ClientToken = "tpsl-read-evidence-token",
                Exchange = ExchangeType.BINANCE,
            };

            _conn = new CoreConnection(profile);
            typeof(CoreConnection).GetField("_isConnected", Private)!.SetValue(_conn, true);

            if (wire)
            {
                _client = new UDPClient(profile.Address, profile.Port, profile.GetConnectionKeySeed());
                typeof(UDPClient).GetField("_isConnected", Private)!.SetValue(_client, true);
                typeof(CoreConnection).GetField("_udpClient", Private)!.SetValue(_conn, _client);
                Core = new ScriptedCore(_client);
                foreach (long id in book) Core.Book.Add(id);
                Core.AnswerTpslReads = answerReads;
            }

            _manager = new ConnectionManager();
            var connections = (ConcurrentDictionary<string, CoreConnection>)
                typeof(ConnectionManager).GetField("_connections", Private)!.GetValue(_manager)!;
            connections[profile.Name] = _conn;
            _manager.ActiveConnectionName = profile.Name;
            Command = new TPSLCommand(_manager);
            Orders = new OrdersCommand(_manager);
        }

        public static Rig NoWire() => new(wire: false, answerReads: false, Array.Empty<long>());

        public static Rig Scripted(bool answerReads, params long[] book) =>
            new(wire: true, answerReads: answerReads, book: book);

        public CommandResult Run(params string[] args) => Command.Execute(args);

        public CommandResult RunOrders(params string[] args) => Orders.Execute(args);

        /// <summary>Stop the socket without clearing the connection: IsConnected
        /// stays true, but no list can arrive. The read must report that as a
        /// failed read, not as an empty book.</summary>
        public void StopTransport()
        {
            if (_conn.Client != null)
            {
                typeof(UDPClient).GetField("_isConnected", Private)!.SetValue(_conn.Client, false);
            }
        }

        /// <summary>The vendor connection drops: the store is cleared and the
        /// socket stops delivering, the two ways a failed read can masquerade
        /// as an absent entry.</summary>
        public void DropLink()
        {
            typeof(CoreConnection).GetMethod("HandleDisconnect", Private)!
                .Invoke(_conn, new object?[] { null, default(LiteNetLib.DisconnectInfo) });
        }

        public void Dispose()
        {
            Core?.Dispose();
            try { _conn.Disconnect(); } catch { /* already disconnected */ }
            try { _client?.Stop(); } catch { /* already stopped */ }
            _manager.Dispose();
        }

        private static int FreeUdpPort()
        {
            using var socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
            socket.Bind(new IPEndPoint(IPAddress.Loopback, 0));
            return ((IPEndPoint)socket.LocalEndPoint!).Port;
        }
    }

    /// <summary>
    /// Answers (or withholds) the TPSL book subscription and observes mutator
    /// dispatches. It never talks to a real Core: it invokes the callback the
    /// vendor client registered, with the book this test set up.
    /// </summary>
    private sealed class ScriptedCore : IDisposable
    {
        private readonly ConcurrentDictionary<int, WeakDelegate<Action<TPSLInfoListData>>> _tpslReads;
        private readonly ConcurrentDictionary<int, WeakDelegate<Delegate>> _notifications;
        private readonly HashSet<int> _seenReads = new();
        private readonly HashSet<int> _seenNotifications = new();
        private readonly Thread _thread;
        private volatile bool _running = true;
        private int _answered;
        private int _dispatches;

        public SynchronizedSet Book { get; } = new();
        public volatile bool AnswerTpslReads = true;
        public volatile object? NextNotification;
        public Action? OnCancelDispatched;

        public int TpslReadsAnswered => Volatile.Read(ref _answered);
        public int CancelDispatches => Volatile.Read(ref _dispatches);

        public ScriptedCore(UDPClient client)
        {
            _tpslReads = (ConcurrentDictionary<int, WeakDelegate<Action<TPSLInfoListData>>>)
                typeof(UDPClient).GetField("_algorithmTPSLsCallbacks", Private)!.GetValue(client)!;
            _notifications = (ConcurrentDictionary<int, WeakDelegate<Delegate>>)
                typeof(UDPClient).GetField("_notificationCallbacks", Private)!.GetValue(client)!;
            _thread = new Thread(Loop) { IsBackground = true, Name = "TpslReadEvidenceCore" };
            _thread.Start();
        }

        private void Loop()
        {
            while (_running)
            {
                foreach (KeyValuePair<int, WeakDelegate<Delegate>> notification in _notifications)
                {
                    if (!_seenNotifications.Add(notification.Key)) continue;
                    Interlocked.Increment(ref _dispatches);
                    OnCancelDispatched?.Invoke();

                    object? payload = NextNotification;
                    if (payload != null)
                    {
                        NextNotification = null;
                        try { notification.Value.Invoke(payload); }
                        catch { /* the client filters by notification type */ }
                    }
                }

                foreach (KeyValuePair<int, WeakDelegate<Action<TPSLInfoListData>>> read in _tpslReads)
                {
                    if (!_seenReads.Add(read.Key)) continue;
                    if (!AnswerTpslReads) continue;

                    var list = new TPSLInfoListData { isUpdate = false };
                    foreach (long id in Book.Snapshot())
                    {
                        list.infoData.Add(new TPSLInfoData
                        {
                            id = id,
                            symbol = "BTCUSDT",
                            marketType = MarketType.FUTURES,
                            side = OrderSideType.BUY,
                            qty = 1,
                            entryPrice = 100,
                            joinKey = "",
                        });
                    }

                    Interlocked.Increment(ref _answered);
                    read.Value.Invoke(list);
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

    private sealed class SynchronizedSet
    {
        private readonly HashSet<long> _ids = new();

        public void Add(long id) { lock (_ids) { _ids.Add(id); } }

        public long[] Snapshot() { lock (_ids) { return _ids.OrderBy(x => x).ToArray(); } }
    }
}
