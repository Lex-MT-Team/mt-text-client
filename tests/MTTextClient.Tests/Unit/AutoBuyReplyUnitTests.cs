using FluentAssertions;
using MTShared.Network;
using MTTextClient.Commands;
using Newtonsoft.Json.Linq;
using Xunit;

namespace MTTextClient.Tests.Unit;

public sealed class AutoBuyReplyUnitTests
{
    private const string SERVER = "binance-server";
    private const string ACTION = "REFRESH_ASSET_PAIRS";

    private static NotificationMessageData Reply(bool success, string? message) =>
        new NotificationMessageData
        {
            notificationCode = success ? NotificationCode.OK : NotificationCode.ERROR,
            msgString = message,
        };

    private static JObject DataOf(CommandResult result) => JObject.FromObject(result.Data!);

    [Fact]
    [Trait("Category", "Unit")]
    public void Success_with_an_empty_message_is_ok()
    {
        // Live 2026-12-07: REFRESH_ASSET_PAIRS replies success=true with no message.
        CommandResult result = AutoBuyReply.ToResult(SERVER, ACTION, Reply(true, ""), null);

        result.Success.Should().BeTrue();
        result.Message.Should().Be("[binance-server] autobuy REFRESH_ASSET_PAIRS: OK ✓");
        JObject data = DataOf(result);
        data["Server"]!.Value<string>().Should().Be(SERVER);
        data["Action"]!.Value<string>().Should().Be(ACTION);
        data["Success"]!.Value<bool>().Should().BeTrue();
        data["Message"]!.Value<string>().Should().BeEmpty();
    }

    [Fact]
    [Trait("Category", "Unit")]
    public void Success_with_a_message_appends_it()
    {
        CommandResult result = AutoBuyReply.ToResult(SERVER, "save", Reply(true, " Saved 1 autobuy "), null);

        result.Success.Should().BeTrue();
        result.Message.Should().Be("[binance-server] autobuy save: OK ✓ — Saved 1 autobuy");
        DataOf(result)["Action"]!.Value<string>().Should().Be("SAVE");
    }

    [Fact]
    [Trait("Category", "Unit")]
    public void Failure_flag_is_rejected_even_with_friendly_text()
    {
        CommandResult result = AutoBuyReply.ToResult(SERVER, ACTION, Reply(false, "Done"), null);

        result.Success.Should().BeFalse();
        result.Code.Should().Be("rejected");
        result.Message.Should().Be("[binance-server] autobuy REFRESH_ASSET_PAIRS: FAILED — Done");
        DataOf(result)["Success"]!.Value<bool>().Should().BeFalse();
    }

    [Fact]
    [Trait("Category", "Unit")]
    public void Failure_with_an_empty_message_says_empty_reply()
    {
        CommandResult result = AutoBuyReply.ToResult(SERVER, ACTION, Reply(false, null), null);

        result.Success.Should().BeFalse();
        result.Message.Should().EndWith("FAILED — (empty reply)");
    }

    [Fact]
    [Trait("Category", "Unit")]
    public void No_reply_is_unconfirmed()
    {
        CommandResult result = AutoBuyReply.ToResult(SERVER, ACTION, null, null);

        result.Success.Should().BeFalse();
        result.Message.Should().Contain("no reply").And.Contain("unconfirmed");
    }

    [Fact]
    [Trait("Category", "Unit")]
    public void Request_error_is_reported_without_a_reply()
    {
        CommandResult result = AutoBuyReply.ToResult(SERVER, "SAVE", null, "Invalid dataJson for SAVE: bad json");

        result.Success.Should().BeFalse();
        result.Code.Should().Be("invalid_request");
        result.Message.Should().Be("[binance-server] autobuy SAVE: Invalid dataJson for SAVE: bad json");
    }
}
