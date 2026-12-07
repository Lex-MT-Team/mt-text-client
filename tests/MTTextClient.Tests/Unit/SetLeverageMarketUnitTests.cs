using System.Collections.Generic;
using FluentAssertions;
using MTShared.Types;
using MTTextClient.Commands;
using Xunit;

namespace MTTextClient.Tests.Unit;

public sealed class SetLeverageMarketUnitTests
{
    [Theory]
    [Trait("Category", "Unit")]
    [InlineData(MarketType.SPOT, MarketType.FUTURES)]
    [InlineData(MarketType.MARGIN, MarketType.FUTURES)]
    [InlineData(MarketType.FUTURES, MarketType.FUTURES)]
    [InlineData(MarketType.DELIVERY, MarketType.DELIVERY)]
    [InlineData(MarketType.UNKNOWN, MarketType.FUTURES)]
    public void Derivatives_requests_are_never_sent_on_spot(MarketType lookedUp, MarketType expected)
    {
        // BTCUSDT exists on SPOT and FUTURES; the symbol-keyed lookup returned SPOT on
        // binance-server, and the SPOT request was refused with "No need to change leverage".
        OrdersCommand.DerivativesMarketFor(lookedUp).Should().Be(expected);
    }

    [Fact]
    [Trait("Category", "Unit")]
    public void Missing_pair_defaults_to_futures()
    {
        OrdersCommand.DerivativesMarketFor(null).Should().Be(MarketType.FUTURES);
    }

    [Fact]
    [Trait("Category", "Unit")]
    public void Only_bybit_not_modified_counts_as_already_set()
    {
        OrdersCommand.IsAlreadyAtLeverage(ExchangeType.BYBIT, "cause: ERROR, message: \"leverage not modified\"").Should().BeTrue();
        OrdersCommand.IsAlreadyAtLeverage(ExchangeType.BYBIT, "Illegal category").Should().BeFalse();
        OrdersCommand.IsAlreadyAtLeverage(ExchangeType.BINANCE, "No need to change leverage for btcusdt").Should().BeFalse();
        OrdersCommand.IsAlreadyAtLeverage(ExchangeType.BYBIT, null).Should().BeFalse();
    }

    private const string BINANCE_NO_NEED = "cause: ERROR, message: \"No need to change leverage for btcusdt\"";

    [Fact]
    [Trait("Category", "Unit")]
    public void Binance_no_need_counts_as_already_set_when_the_cache_confirms_it()
    {
        // Live 2026-12-07: binance-server BTCUSDT at 20x, request 20x → "No need to change leverage".
        var cached = new Dictionary<LeverageType, int> { [LeverageType.UNKNOWN] = 20 };

        OrdersCommand.IsConfirmedBinanceNoChange(ExchangeType.BINANCE, BINANCE_NO_NEED, cached, 20).Should().BeTrue();
    }

    [Fact]
    [Trait("Category", "Unit")]
    public void Binance_no_need_is_still_a_failure_when_the_cache_disagrees_or_is_empty()
    {
        // A false refusal (wrong market / unapplied change) must not pass as a no-op.
        var cached = new Dictionary<LeverageType, int> { [LeverageType.UNKNOWN] = 5 };

        OrdersCommand.IsConfirmedBinanceNoChange(ExchangeType.BINANCE, BINANCE_NO_NEED, cached, 20).Should().BeFalse();
        OrdersCommand.IsConfirmedBinanceNoChange(ExchangeType.BINANCE, BINANCE_NO_NEED,
            new Dictionary<LeverageType, int>(), 20).Should().BeFalse();
    }

    [Fact]
    [Trait("Category", "Unit")]
    public void Confirmed_no_change_applies_only_to_binance_wording()
    {
        var cached = new Dictionary<LeverageType, int> { [LeverageType.UNKNOWN] = 20 };

        OrdersCommand.IsConfirmedBinanceNoChange(ExchangeType.BYBIT, BINANCE_NO_NEED, cached, 20).Should().BeFalse();
        OrdersCommand.IsConfirmedBinanceNoChange(ExchangeType.BINANCE, "Leverage 200 is not valid", cached, 20).Should().BeFalse();
        OrdersCommand.IsConfirmedBinanceNoChange(ExchangeType.BINANCE, null, cached, 20).Should().BeFalse();
    }
}
