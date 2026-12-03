using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using FluentAssertions;
using MTShared;
using MTShared.Network;
using MTShared.Types;
using MTTextClient.Commands;
using MTTextClient.Core;
using MTTextClient.Tests.Infrastructure;
using Newtonsoft.Json.Linq;
using Xunit;

namespace MTTextClient.Tests.Unit;

/// <summary>
/// Command-level coverage for `account margin`: the subcommand must dispatch
/// (not fall through to the unknown-subcommand error) and its payload must
/// carry the normalised total/used/available view.
/// </summary>
[Trait("Category", TraitCategories.Unit)]
public sealed class AccountMarginCommandUnitTests
{
    [Fact]
    public void Margin_subcommand_dispatches_and_returns_the_split()
    {
        using Rig rig = new();
        rig.SeedBalance(total: 2133.74, locked: 900.2621);
        rig.SeedFuturesPositions(("BTCUSDT", 500m), ("ETHUSDT", 270m));

        CommandResult result = rig.Run("margin", "usdt");

        result.Success.Should().BeTrue(result.Message);
        result.Message.Should().NotContain("Unknown subcommand");
        JObject data = JObject.FromObject(result.Data!);
        data["Asset"]!.ToString().Should().Be("USDT");
        data["Market"]!.ToString().Should().Be("FUTURES");
        decimal.Parse(data["Used"]!.ToString(), System.Globalization.CultureInfo.InvariantCulture)
            .Should().Be(770m);
        data["UsedSource"]!.ToString().Should().Be("positions.margin");
        data["SplitAvailable"]!.Value<bool>().Should().BeTrue();
    }

    [Fact]
    public void Summary_carries_the_margin_block()
    {
        using Rig rig = new();
        rig.SeedBalance(total: 1000.0, locked: 250.0);

        CommandResult result = rig.Run("summary");

        result.Success.Should().BeTrue(result.Message);
        JObject data = JObject.FromObject(result.Data!);
        data["Margin"].Should().NotBeNull("the summary exposes the normalised margin");
        decimal.Parse(data["Margin"]!["Used"]!.ToString(), System.Globalization.CultureInfo.InvariantCulture)
            .Should().Be(250m);
        data["Margin"]!["Source"]!.ToString().Should().Be("balance.locked");
    }

    /// <summary>A connection marked connected, with a bound UDP listener that
    /// never answers, and an account store seeded through the real ingestion
    /// path.</summary>
    private sealed class Rig : IDisposable
    {
        private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
        private const string ProfileName = "margin-test";

        private readonly ConnectionManager _manager;
        private readonly CoreConnection _conn;
        private readonly UDPClient _client;
        private readonly AccountCommand _command;
        private readonly UdpClient _coreListener;

        public Rig()
        {
            _coreListener = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
            var profile = new ServerProfile
            {
                Name = ProfileName,
                Address = "127.0.0.1",
                Port = ((IPEndPoint)_coreListener.Client.LocalEndPoint!).Port,
                ClientToken = "margin-test-token",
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

            _command = new AccountCommand(_manager);
        }

        public CommandResult Run(params string[] args) => _command.Execute(args);

        public void SeedBalance(double total, double locked) =>
            _conn.AccountStore.ProcessData(NetworkMessageType.UDS_BALANCE_RESULT, new BalanceData
            {
                asset = "USDT",
                marketType = MarketType.SPOT,
                totalAmount = total,
                lockedAmount = locked,
                estimation = total,
            });

        public void SeedFuturesPositions(params (string Symbol, decimal Margin)[] positions)
        {
            var list = new PositionListData { marketType = MarketType.FUTURES };
            foreach ((string symbol, decimal margin) in positions)
            {
                list.positions[symbol] = new ConcurrentDictionary<PositionSide, PositionData>(
                    new[]
                    {
                        new KeyValuePair<PositionSide, PositionData>(
                            PositionSide.BOTH,
                            new PositionData
                            {
                                symbol = symbol,
                                marketType = MarketType.FUTURES,
                                positionAmount = 1m,
                                positionStatus = PositionStatus.OPEN,
                                positionSide = PositionSide.BOTH,
                                margin = margin,
                                leverage = 10,
                            }),
                    });
            }
            _conn.AccountStore.ProcessData(NetworkMessageType.UDS_POSITIONS_RESULT, list);
        }

        public void Dispose()
        {
            try { _conn.Disconnect(); } catch { /* best-effort */ }
            try { _client.Stop(); } catch { /* already stopped */ }
            _manager.Dispose();
            _coreListener.Dispose();
        }
    }
}
