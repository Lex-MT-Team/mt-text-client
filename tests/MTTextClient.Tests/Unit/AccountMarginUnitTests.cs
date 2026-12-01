using System.Collections.Concurrent;
using FluentAssertions;
using MTShared.Network;
using MTShared.Types;
using MTTextClient.Core;
using Xunit;

namespace MTTextClient.Tests.Unit;

/// <summary>
/// The margin view a dashboard reads: total, used/occupied and available for one
/// asset. A unified account can report its balance under a SPOT market while the
/// margin is actually held by futures positions, so used must come from the
/// positions when the core sends their margin; a bare lockedAmount is reported
/// as unsplit instead of being presented as a confirmed split.
/// </summary>
[Trait("Category", "Unit")]
public sealed class AccountMarginUnitTests
{
    [Fact]
    public void Position_margin_is_used_instead_of_a_spot_locked_row()
    {
        var store = new AccountStore();
        store.ProcessData(NetworkMessageType.UDS_BALANCE_RESULT, Balance(
            "USDT", MarketType.SPOT, total: 2133.74, locked: 900.2621));
        store.ProcessData(NetworkMessageType.UDS_POSITIONS_RESULT, Positions(
            Position("BTCUSDT", margin: 500m),
            Position("ETHUSDT", margin: 270m)));

        MarginSnapshot? summary = store.GetMarginSummary("USDT");
        summary.Should().NotBeNull();
        MarginSnapshot margin = summary!;

        margin.Market.Should().Be(MarketType.FUTURES);
        margin.Total.Should().Be(2133.74);
        margin.Used.Should().Be(770.0);
        margin.Available.Should().BeApproximately(1363.74, 1e-6);
        margin.LockedRaw.Should().Be(900.2621, "the raw locked value is still exposed");
        margin.UsedSource.Should().Be("positions.margin");
        margin.SplitAvailable.Should().BeTrue();
        margin.BalanceMarkets.Should().ContainSingle().Which.Should().Be(MarketType.SPOT);
        margin.OpenPositionCount.Should().Be(2);
    }

    [Fact]
    public void Without_position_margin_the_locked_amount_is_reported_unsplit()
    {
        var store = new AccountStore();
        store.ProcessData(NetworkMessageType.UDS_BALANCE_RESULT, Balance(
            "USDT", MarketType.SPOT, total: 2133.74, locked: 900.2621));

        MarginSnapshot? summary = store.GetMarginSummary("USDT");
        summary.Should().NotBeNull();
        MarginSnapshot margin = summary!;

        margin.Used.Should().Be(900.2621);
        margin.UsedSource.Should().Be("balance.locked");
        margin.SplitAvailable.Should().BeFalse("there is no position margin to confirm a split");
        margin.Available.Should().BeApproximately(1233.4779, 1e-6);
    }

    [Fact]
    public void Used_above_total_clamps_available_to_zero()
    {
        var store = new AccountStore();
        store.ProcessData(NetworkMessageType.UDS_BALANCE_RESULT, Balance(
            "USDT", MarketType.SPOT, total: 100.0, locked: 0));
        store.ProcessData(NetworkMessageType.UDS_POSITIONS_RESULT, Positions(
            Position("BTCUSDT", margin: 770m)));

        MarginSnapshot? summary = store.GetMarginSummary("USDT");
        summary.Should().NotBeNull();
        MarginSnapshot margin = summary!;

        margin.Used.Should().Be(770.0);
        margin.Available.Should().Be(0.0);
    }

    [Fact]
    public void No_balance_and_no_positions_has_no_margin_view()
    {
        var store = new AccountStore();

        store.GetMarginSummary("USDT").Should().BeNull();
    }

    [Fact]
    public void A_spot_position_margin_is_not_counted_as_futures_margin()
    {
        var store = new AccountStore();
        store.ProcessData(NetworkMessageType.UDS_BALANCE_RESULT, Balance(
            "USDT", MarketType.SPOT, total: 1000.0, locked: 0));
        store.ProcessData(NetworkMessageType.UDS_POSITIONS_RESULT, Positions(
            Position("BTCUSDT", margin: 500m, market: MarketType.SPOT)));

        MarginSnapshot? summary = store.GetMarginSummary("USDT");
        summary.Should().NotBeNull();
        MarginSnapshot margin = summary!;

        margin.Used.Should().Be(0.0);
        margin.UsedSource.Should().Be("positions.margin");
    }

    [Fact]
    public void A_usdt_position_is_not_subtracted_from_another_asset()
    {
        var store = new AccountStore();
        store.ProcessData(NetworkMessageType.UDS_BALANCE_RESULT, Balance(
            "BTC", MarketType.SPOT, total: 1.0, locked: 0));
        store.ProcessData(NetworkMessageType.UDS_POSITIONS_RESULT, Positions(
            Position("BTCUSDT", margin: 500m)));

        MarginSnapshot? summary = store.GetMarginSummary("BTC");
        summary.Should().NotBeNull();
        MarginSnapshot margin = summary!;

        margin.Total.Should().Be(1.0);
        margin.Used.Should().Be(0.0, "the only position margin is USDT-margined");
        margin.Available.Should().Be(1.0);
        margin.SplitAvailable.Should().BeFalse();
    }

    [Fact]
    public void A_futures_position_is_not_subtracted_from_a_delivery_balance()
    {
        var store = new AccountStore();
        store.ProcessData(NetworkMessageType.UDS_BALANCE_RESULT, Balance(
            "BTC", MarketType.DELIVERY, total: 1.0, locked: 0));
        store.ProcessData(NetworkMessageType.UDS_POSITIONS_RESULT, Positions(
            Position("BTCUSDT", margin: 500m)));

        MarginSnapshot? summary = store.GetMarginSummary("BTC");
        summary.Should().NotBeNull();
        MarginSnapshot margin = summary!;

        margin.Market.Should().Be(MarketType.DELIVERY);
        margin.Total.Should().Be(1.0);
        margin.Used.Should().Be(0.0, "the only position is FUTURES-margined");
        margin.Available.Should().Be(1.0);
        margin.SplitAvailable.Should().BeFalse();
    }

    [Fact]
    public void Only_positions_quoted_in_the_asset_are_counted()
    {
        var store = new AccountStore();
        store.ProcessData(NetworkMessageType.UDS_BALANCE_RESULT, Balance(
            "USDT", MarketType.FUTURES, total: 1000.0, locked: 0));
        store.ProcessData(NetworkMessageType.UDS_POSITIONS_RESULT, Positions(
            Position("BTCUSDT", margin: 3m),
            Position("BTCUSDC", margin: 5m)));

        MarginSnapshot? summary = store.GetMarginSummary("USDT");
        summary.Should().NotBeNull();
        summary!.Used.Should().Be(3.0, "BTCUSDC margin is USDC, not USDT");
        summary.OpenPositionCount.Should().Be(1, "the count matches the positions in Used");
    }

    [Fact]
    public void An_unprovable_quote_keeps_the_locked_amount_unsplit()
    {
        var store = new AccountStore();
        store.ProcessData(NetworkMessageType.UDS_BALANCE_RESULT, Balance(
            "USDT", MarketType.FUTURES, total: 1000.0, locked: 25.0));
        store.ProcessData(NetworkMessageType.UDS_POSITIONS_RESULT, Positions(
            Position("BTCUSDC", margin: 500m)));

        MarginSnapshot? summary = store.GetMarginSummary("USDT");
        summary.Should().NotBeNull();
        MarginSnapshot margin = summary!;

        margin.Used.Should().Be(25.0, "BTCUSDC margin cannot be attributed to USDT");
        margin.Available.Should().Be(975.0);
        margin.UsedSource.Should().Be("balance.locked");
        margin.SplitAvailable.Should().BeFalse();
    }

    [Fact]
    public void A_usdc_futures_row_does_not_absorb_usdt_margin()
    {
        var store = new AccountStore();
        store.ProcessData(NetworkMessageType.UDS_BALANCE_RESULT, Balance(
            "USDC", MarketType.FUTURES, total: 1000.0, locked: 0));
        store.ProcessData(NetworkMessageType.UDS_POSITIONS_RESULT, Positions(
            Position("BTCUSDT", margin: 500m)));

        MarginSnapshot? summary = store.GetMarginSummary("USDC");
        summary.Should().NotBeNull();
        MarginSnapshot margin = summary!;

        margin.Used.Should().Be(0.0, "position margin carries no asset and USDT != USDC");
        margin.SplitAvailable.Should().BeFalse();
    }

    [Fact]
    public void A_unified_usdt_row_does_not_absorb_a_delivery_position()
    {
        var store = new AccountStore();
        store.ProcessData(NetworkMessageType.UDS_BALANCE_RESULT, Balance(
            "USDT", MarketType.SPOT, total: 1000.0, locked: 0));
        store.ProcessData(NetworkMessageType.UDS_POSITIONS_RESULT, Positions(
            Position("BTCUSD_PERP", margin: 5m, market: MarketType.DELIVERY)));

        MarginSnapshot? summary = store.GetMarginSummary("USDT");
        summary.Should().NotBeNull();
        MarginSnapshot margin = summary!;

        margin.Used.Should().Be(0.0);
    }

    [Fact]
    public void An_asset_without_a_balance_row_has_no_margin_view()
    {
        var store = new AccountStore();
        store.ProcessData(NetworkMessageType.UDS_BALANCE_RESULT, Balance(
            "USDT", MarketType.SPOT, total: 1000.0, locked: 0));
        store.ProcessData(NetworkMessageType.UDS_POSITIONS_RESULT, Positions(
            Position("BTCUSDT", margin: 500m)));

        store.GetMarginSummary("BTC").Should().BeNull();
    }

    [Fact]
    public void A_futures_row_is_preferred_over_a_larger_spot_row()
    {
        var store = new AccountStore();
        store.ProcessData(NetworkMessageType.UDS_BALANCE_RESULT, Balance(
            "USDT", MarketType.SPOT, total: 1000.0, locked: 0));
        store.ProcessData(NetworkMessageType.UDS_BALANCE_RESULT, Balance(
            "USDT", MarketType.FUTURES, total: 300.0, locked: 0));
        store.ProcessData(NetworkMessageType.UDS_POSITIONS_RESULT, Positions(
            Position("BTCUSDT", margin: 100m)));

        MarginSnapshot? summary = store.GetMarginSummary("USDT");
        summary.Should().NotBeNull();
        MarginSnapshot margin = summary!;

        margin.Market.Should().Be(MarketType.FUTURES);
        margin.Total.Should().Be(300.0);
        margin.Used.Should().Be(100.0);
        margin.Available.Should().Be(200.0);
    }

    private static BalanceData Balance(
        string asset, MarketType market, double total, double locked) =>
        new()
        {
            asset = asset,
            marketType = market,
            totalAmount = total,
            lockedAmount = locked,
            estimation = total,
        };

    private static PositionData Position(
        string symbol, decimal margin, MarketType market = MarketType.FUTURES) =>
        new()
        {
            symbol = symbol,
            marketType = market,
            positionAmount = 1m,
            positionStatus = PositionStatus.OPEN,
            positionSide = PositionSide.BOTH,
            margin = margin,
            leverage = 10,
        };

    private static PositionListData Positions(params PositionData[] positions)
    {
        var list = new PositionListData { marketType = MarketType.FUTURES };
        foreach (PositionData position in positions)
        {
            list.positions[position.symbol] =
                new ConcurrentDictionary<PositionSide, PositionData>(
                    new[] { new KeyValuePair<PositionSide, PositionData>(position.positionSide, position) });
        }
        return list;
    }
}
