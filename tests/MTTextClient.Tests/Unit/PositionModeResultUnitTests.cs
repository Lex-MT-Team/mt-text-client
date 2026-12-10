using FluentAssertions;
using MTShared.Types;
using MTTextClient.Commands;
using Newtonsoft.Json.Linq;
using Xunit;

namespace MTTextClient.Tests.Unit;

public sealed class PositionModeResultUnitTests
{
    [Fact]
    [Trait("Category", "Unit")]
    public void Per_symbol_read_is_reported_as_unsupported()
    {
        // Live 2026-12-08: the core's reply echoes the request's positionModeType
        // (ONE_WAY sent → "ONE_WAY" back on a HEDGE account), so it can't be trusted.
        CommandResult result = OrdersCommand.PositionModeNotReported("binance-server", "TRUMPUSDT", MarketType.FUTURES);

        result.Success.Should().BeFalse();
        result.Code.Should().Be("unsupported");
        result.Message.Should().StartWith("[binance-server] Position mode for TRUMPUSDT: not reported by the core");
        result.Message.Should().Contain("mt_orders_set_position_mode");
        JObject data = JObject.FromObject(result.Data!);
        data["Reported"]!.Value<bool>().Should().BeFalse();
        data["Market"]!.Value<string>().Should().Be("FUTURES");
        data["Action"]!.Value<string>().Should().Be("GET_POSITION_MODE");
    }
}
