using System.Collections.Generic;
using FluentAssertions;
using MTShared.Network;
using MTShared.Types;
using MTTextClient.Commands;
using Newtonsoft.Json.Linq;
using Xunit;

namespace MTTextClient.Tests.Unit;

public sealed class MoveBatchResultUnitTests
{
    private const string SERVER = "binance-server";

    private static readonly Dictionary<string, decimal> ORDERS = new()
    {
        ["x-tp"] = 5.821m,
        ["x-sl"] = 5.558m,
    };

    private static NotificationMessageData Reply(bool success, string? message) =>
        new NotificationMessageData
        {
            notificationCode = success ? NotificationCode.OK : NotificationCode.ERROR,
            msgString = message,
        };

    [Fact]
    [Trait("Category", "Unit")]
    public void Success_with_an_empty_message_is_ok()
    {
        // Live 2026-12-07: the batch was applied but the reply message was empty.
        CommandResult result = OrdersCommand.MoveBatchResult(SERVER, MarketType.FUTURES, ORDERS, Reply(true, ""));

        result.Success.Should().BeTrue();
        result.Message.Should().Be("[binance-server] Move batch (2 orders): OK ✓");
        JObject data = JObject.FromObject(result.Data!);
        data["Server"]!.Value<string>().Should().Be(SERVER);
        data["Market"]!.Value<string>().Should().Be("FUTURES");
        data["Count"]!.Value<int>().Should().Be(2);
        data["Success"]!.Value<bool>().Should().BeTrue();
        data["Action"]!.Value<string>().Should().Be("MOVE_BATCH");
        data["Orders"]![0]!["ClientOrderId"]!.Value<string>().Should().Be("x-tp");
        data["Orders"]![0]!["NewPrice"]!.Value<decimal>().Should().Be(5.821m);
    }

    [Fact]
    [Trait("Category", "Unit")]
    public void Success_with_a_message_appends_it()
    {
        CommandResult result = OrdersCommand.MoveBatchResult(SERVER, MarketType.FUTURES, ORDERS, Reply(true, " moved "));

        result.Success.Should().BeTrue();
        result.Message.Should().Be("[binance-server] Move batch (2 orders): OK ✓ — moved");
    }

    [Fact]
    [Trait("Category", "Unit")]
    public void Failure_flag_is_rejected_even_with_friendly_text()
    {
        CommandResult result = OrdersCommand.MoveBatchResult(SERVER, MarketType.FUTURES, ORDERS, Reply(false, "OK"));

        result.Success.Should().BeFalse();
        result.Code.Should().Be("rejected");
        result.Message.Should().Be("[binance-server] Move batch (2 orders): FAILED — OK");
    }

    [Fact]
    [Trait("Category", "Unit")]
    public void Failure_with_an_empty_message_says_empty_reply()
    {
        CommandResult result = OrdersCommand.MoveBatchResult(SERVER, MarketType.FUTURES, ORDERS, Reply(false, null));

        result.Success.Should().BeFalse();
        result.Message.Should().EndWith("FAILED — (empty reply)");
    }

    [Fact]
    [Trait("Category", "Unit")]
    public void No_reply_is_unconfirmed()
    {
        CommandResult result = OrdersCommand.MoveBatchResult(SERVER, MarketType.FUTURES, ORDERS, null);

        result.Success.Should().BeFalse();
        result.Message.Should().Contain("no reply").And.Contain("unconfirmed");
    }
}
