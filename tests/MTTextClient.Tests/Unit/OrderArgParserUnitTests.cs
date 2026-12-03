using FluentAssertions;
using MTShared;
using MTShared.Network;
using MTShared.Structs;
using MTShared.Types;
using MTTextClient.Core;
using MTTextClient.Tests.Infrastructure;
using Newtonsoft.Json.Linq;
using Xunit;

namespace MTTextClient.Tests.Unit;

/// <summary>
/// Regression guard: enum arguments must be parsed strictly.
///
/// The old code called <c>Enum.TryParse</c> and ignored the boolean, so
/// <c>--type WEIRD</c> left the default (LIMIT) in place and the order went to
/// the venue as a limit order at the caller's price. Numeric tokens ("1") are
/// the same class of bug: <c>Enum.TryParse</c> happily maps them onto enum
/// ordinals.
/// </summary>
[Trait("Category", TraitCategories.Unit)]
public sealed class OrderArgParserUnitTests
{
    [Theory]
    [InlineData("WEIRD")]
    [InlineData("1")]
    [InlineData("0")]
    [InlineData("MARKET,LIMIT")]
    [InlineData("")]
    public void Place_order_type_rejects_everything_outside_the_allow_list(string raw)
    {
        bool ok = OrderArgParser.TryParsePlaceOrderType(raw, out _, out string? code, out string? error);

        ok.Should().BeFalse(because: $"'{raw}' is not a MARKET/LIMIT order type");
        code.Should().Be("invalid_order_type");
        error.Should().Contain("invalid_order_type").And.Contain("MARKET|LIMIT");
    }

    [Theory]
    [InlineData("MARKET")]
    [InlineData("market")]
    [InlineData("LIMIT")]
    [InlineData("Limit")]
    public void Place_order_type_accepts_the_allow_list_case_insensitively(string raw)
    {
        bool ok = OrderArgParser.TryParsePlaceOrderType(raw, out OrderType value, out string? code, out string? error);

        ok.Should().BeTrue(because: $"'{raw}' is in the allow-list");
        code.Should().BeNull();
        error.Should().BeNull();
        value.ToString().Should().Be(raw.ToUpperInvariant());
    }

    [Fact]
    public void Numeric_enum_values_are_rejected_even_when_the_enum_has_that_ordinal()
    {
        // OrderType.MARKET may well be ordinal 0 or 1 — a caller passing "1"
        // is guessing at wire numbers, not naming a type. Reject it.
        OrderArgParser.TryParseTpslOrderType("1", "--tp-type", out _, out string? code, out _)
            .Should().BeFalse();
        code.Should().Be("invalid_order_type");
    }

    [Fact]
    public void Side_is_limited_to_buy_and_sell()
    {
        OrderArgParser.TryParseOrderSide("SELL", out OrderSideType side, out _, out _).Should().BeTrue();
        side.Should().Be(OrderSideType.SELL);

        OrderArgParser.TryParseOrderSide("2", out _, out string? code, out _).Should().BeFalse();
        code.Should().Be("invalid_side");
    }

    [Fact]
    public void Time_in_force_and_market_type_report_their_own_codes()
    {
        OrderArgParser.TryParseTimeInForce("SOMETIME", out _, out string? tifCode, out _).Should().BeFalse();
        tifCode.Should().Be("invalid_time_in_force");

        OrderArgParser.TryParseMarketType("MOON", out _, out string? marketCode, out _).Should().BeFalse();
        marketCode.Should().Be("invalid_market");
    }
}
