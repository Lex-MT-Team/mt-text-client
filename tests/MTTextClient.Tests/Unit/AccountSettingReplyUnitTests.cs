using FluentAssertions;
using MTTextClient.Commands;
using Xunit;

namespace MTTextClient.Tests.Unit;

public sealed class AccountSettingReplyUnitTests
{
    private const string ACTION = "[binance-server] Set margin type TRUMPUSDT CROSS";
    private static readonly object DATA = new { Action = "SET_MARGIN_TYPE" };
    private static readonly object ALREADY = new { Action = "SET_MARGIN_TYPE", AlreadySet = true };

    [Theory]
    [Trait("Category", "Unit")]
    [InlineData("No need to change margin type.", true)]
    [InlineData("No need to change position side.", true)]
    [InlineData("Position mode is not modified", true)]
    [InlineData("", false)]
    [InlineData(null, false)]
    [InlineData("Margin type cannot be changed if there exists position.", false)]
    public void No_change_wording_is_recognised(string? message, bool expected)
    {
        AccountSettingReply.IsNoChange(message).Should().Be(expected);
    }

    [Fact]
    [Trait("Category", "Unit")]
    public void Success_with_an_empty_message_is_applied()
    {
        // Live 2026-12-04: an applied change replies success=true with no message.
        CommandResult result = AccountSettingReply.ToResult(ACTION, true, true, "", DATA, ALREADY);

        result.Success.Should().BeTrue();
        result.Message.Should().Be(ACTION + ": applied ✓");
        result.Data.Should().BeSameAs(DATA);
    }

    [Fact]
    [Trait("Category", "Unit")]
    public void Value_already_set_is_success_with_already_set_data()
    {
        CommandResult result = AccountSettingReply.ToResult(
            ACTION, true, false, "No need to change margin type.", DATA, ALREADY);

        result.Success.Should().BeTrue();
        result.Message.Should().Contain("already set");
        result.Data.Should().BeSameAs(ALREADY);
    }

    [Fact]
    [Trait("Category", "Unit")]
    public void Other_failure_is_rejected()
    {
        CommandResult result = AccountSettingReply.ToResult(
            ACTION, true, false, "Margin type cannot be changed if there exists position.", DATA, ALREADY);

        result.Success.Should().BeFalse();
        result.Message.Should().Contain("FAILED");
    }

    [Fact]
    [Trait("Category", "Unit")]
    public void Failure_with_an_empty_message_is_not_success()
    {
        CommandResult result = AccountSettingReply.ToResult(ACTION, true, false, "", DATA, ALREADY);

        result.Success.Should().BeFalse();
    }

    [Fact]
    [Trait("Category", "Unit")]
    public void No_reply_is_unconfirmed()
    {
        CommandResult result = AccountSettingReply.ToResult(ACTION, false, false, null, DATA, ALREADY);

        result.Success.Should().BeFalse();
        result.Message.Should().Contain("unconfirmed");
    }
}
