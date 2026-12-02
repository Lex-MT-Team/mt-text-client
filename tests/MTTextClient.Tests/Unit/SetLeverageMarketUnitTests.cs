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
}
