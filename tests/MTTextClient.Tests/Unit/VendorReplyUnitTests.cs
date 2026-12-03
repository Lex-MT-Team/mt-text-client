using FluentAssertions;
using MTTextClient.Commands;
using MTTextClient.Tests.Infrastructure;
using Xunit;

namespace MTTextClient.Tests.Unit;

/// <summary>
/// A Core text reply must not become <c>success:true</c> by default.
/// The evidence cases are named in the plan — "Split order failed, could not find
/// tpsl" and "Timeout" were both wrapped as success by the old code.
/// </summary>
[Trait("Category", TraitCategories.Unit)]
public sealed class VendorReplyUnitTests
{
    [Theory]
    [InlineData("Split order failed, could not find tpsl", VendorOutcome.NotFound, "not_found")]
    [InlineData("could not find tpsl id", VendorOutcome.NotFound, "not_found")]
    [InlineData("Nothing to join", VendorOutcome.NoChange, "no_change")]
    [InlineData("Nothing to split", VendorOutcome.NoChange, "no_change")]
    [InlineData("Timeout", VendorOutcome.Timeout, "unconfirmed")]
    [InlineData("request timed out", VendorOutcome.Timeout, "unconfirmed")]
    [InlineData("Already cancelled", VendorOutcome.AlreadyAbsent, "already_absent")]
    [InlineData("already running", VendorOutcome.NoChange, "no_change")]
    [InlineData("SUCCESS", VendorOutcome.Applied, null)]
    [InlineData("[]", VendorOutcome.Unknown, "unconfirmed")]
    [InlineData("{\"success\":true}", VendorOutcome.Applied, "success")]
    [InlineData("{\"ok\":true}", VendorOutcome.Applied, null)]
    [InlineData("{\"success\":false,\"previous\":{\"success\":true}}", VendorOutcome.Rejected, "rejected")]
    [InlineData("{\"success\":false,\"ok\":true}", VendorOutcome.Rejected, "rejected")]
    [InlineData("{\"success\":true,\"ok\":false}", VendorOutcome.Rejected, "rejected")]
    [InlineData("{\"result\":{\"success\":true}}", VendorOutcome.Unknown, "unconfirmed")]
    [InlineData("{\"success\":tru", VendorOutcome.Unknown, "unconfirmed")]
    [InlineData("{\"success\":false}", VendorOutcome.Rejected, "rejected")]
    [InlineData("", VendorOutcome.Unknown, "unconfirmed")]
    [InlineData("something the client has never seen", VendorOutcome.Unknown, "unconfirmed")]
    [InlineData("Split unsuccessful", VendorOutcome.Rejected, "rejected")]
    [InlineData("Order not accepted", VendorOutcome.Rejected, "rejected")]
    [InlineData("Move not completed", VendorOutcome.Rejected, "rejected")]
    [InlineData("Convert undone", VendorOutcome.Rejected, "rejected")]
    [InlineData("Split order skipped", VendorOutcome.Rejected, "rejected")]
    [InlineData("move not yet completed", VendorOutcome.Unknown, "unconfirmed")]
    [InlineData("never applied", VendorOutcome.Unknown, "unconfirmed")]
    [InlineData("order was not fully converted", VendorOutcome.Unknown, "unconfirmed")]
    [InlineData("join pending, not yet done", VendorOutcome.Unknown, "unconfirmed")]
    [InlineData("Split order will be applied", VendorOutcome.Unknown, "unconfirmed")]
    [InlineData("Join scheduled", VendorOutcome.Unknown, "unconfirmed")]
    [InlineData("Move in progress", VendorOutcome.Unknown, "unconfirmed")]
    [InlineData("partially applied", VendorOutcome.Unknown, "unconfirmed")]
    [InlineData("may have been applied", VendorOutcome.Unknown, "unconfirmed")]
    [InlineData("Completed: not", VendorOutcome.Unknown, "unconfirmed")]
    [InlineData("not already cancelled", VendorOutcome.Unknown, "unconfirmed")]
    [InlineData("already pending", VendorOutcome.Unknown, "unconfirmed")]
    [InlineData("accepted", VendorOutcome.Unknown, "unconfirmed")]
    [InlineData("Order processing", VendorOutcome.Unknown, "unconfirmed")]
    [InlineData("request submitted", VendorOutcome.Unknown, "unconfirmed")]
    [InlineData("Done? check later", VendorOutcome.Unknown, "unconfirmed")]
    [InlineData("Joined 0 orders", VendorOutcome.NoChange, "no_change")]
    [InlineData("Joined 10 orders", VendorOutcome.Unknown, "unconfirmed")]
    [InlineData("Cancelled 100 orders", VendorOutcome.Unknown, "unconfirmed")]
    [InlineData("Split order aborted", VendorOutcome.Rejected, "rejected")]
    [InlineData("Split order refused", VendorOutcome.Rejected, "rejected")]
    [InlineData("Split order declined", VendorOutcome.Rejected, "rejected")]
    [InlineData("Split order ignored", VendorOutcome.Rejected, "rejected")]
    [InlineData("Split order expired", VendorOutcome.Rejected, "rejected")]
    [InlineData("Join abandoned", VendorOutcome.Rejected, "rejected")]
    [InlineData("TP removed", VendorOutcome.Unknown, "unconfirmed")]
    [InlineData("Join cancelled", VendorOutcome.Unknown, "unconfirmed")]
    [InlineData("Success: false", VendorOutcome.Rejected, "rejected")]
    [InlineData("success=false", VendorOutcome.Rejected, "rejected")]
    [InlineData("Moved 2 orders, 0 errors", VendorOutcome.Unknown, "unconfirmed")]
    [InlineData("Split done: 3 ok, 0 failed", VendorOutcome.Applied, null)]
    [InlineData("Joined 2 positions; stale quote refreshed", VendorOutcome.Unknown, "unconfirmed")]
    [InlineData("Converted successfully; previous attempt expired", VendorOutcome.Unknown, "unconfirmed")]
    [InlineData("Cancelled 2 orders, 0 not found", VendorOutcome.Unknown, "unconfirmed")]
    [InlineData("Moved 1.0 orders", VendorOutcome.Unknown, "unconfirmed")]
    [InlineData("Convert done: 1 success, 2 failures", VendorOutcome.Unknown, "unconfirmed")]
    [InlineData("Moved 2 orders, 1 failure", VendorOutcome.Unknown, "unconfirmed")]
    [InlineData("Split done: 3 ok, 1 fail", VendorOutcome.Unknown, "unconfirmed")]
    [InlineData("Result: {\"success\":false}", VendorOutcome.Rejected, "rejected")]
    [InlineData("success=0", VendorOutcome.Rejected, "rejected")]
    [InlineData("Success: no", VendorOutcome.Rejected, "rejected")]
    [InlineData("Move completed: false", VendorOutcome.Rejected, "rejected")]
    [InlineData("Join finished without success", VendorOutcome.Unknown, "unconfirmed")]
    [InlineData("No orders moved", VendorOutcome.NoChange, "no_change")]
    [InlineData("No positions were joined", VendorOutcome.NoChange, "no_change")]
    [InlineData("Nothing was converted", VendorOutcome.NoChange, "no_change")]
    [InlineData("Done: 0 of 2 moved", VendorOutcome.NoChange, "no_change")]
    [InlineData("Moved 0 of 2 orders", VendorOutcome.NoChange, "no_change")]
    [InlineData("Converted 1 of 3", VendorOutcome.Unknown, "unconfirmed")]
    [InlineData("Cancelled 2 orders, 0 positions", VendorOutcome.Unknown, "unconfirmed")]
    [InlineData("Joined 3 positions into 1; 0 orders affected", VendorOutcome.Unknown, "unconfirmed")]
    [InlineData("Moved 2 orders, 1.0 errors", VendorOutcome.Unknown, "unconfirmed")]
    [InlineData("Join done for 1; position 0 failed", VendorOutcome.Unknown, "unconfirmed")]
    [InlineData("{\"success\":true,\"errors\":[\"x\"]}", VendorOutcome.Unknown, "unconfirmed")]
    [InlineData("Split failed: {\"success\":true}", VendorOutcome.Rejected, "rejected")]
    [InlineData("Success: no errors", VendorOutcome.Applied, null)]
    [InlineData("Success: 0 errors, 2 moved", VendorOutcome.Unknown, "unconfirmed")]
    [InlineData("Split ok: 0 failed, 3 done", VendorOutcome.Unknown, "unconfirmed")]
    [InlineData("{\"success\":true,\"error\":null}", VendorOutcome.Applied, null)]
    [InlineData("{\"success\":true,\"error\":\"\"}", VendorOutcome.Applied, null)]
    [InlineData("{\"success\":true,\"failed\":2}", VendorOutcome.Unknown, "unconfirmed")]
    [InlineData("{\"success\":true,\"errors\":{\"5\":\"rejected\"}}", VendorOutcome.Unknown, "unconfirmed")]
    [InlineData("Nothing moved", VendorOutcome.NoChange, "no_change")]
    [InlineData("None moved", VendorOutcome.NoChange, "no_change")]
    [InlineData("No order moved", VendorOutcome.NoChange, "no_change")]
    [InlineData("Nothing has been converted", VendorOutcome.NoChange, "no_change")]
    [InlineData("Zero orders moved", VendorOutcome.NoChange, "no_change")]
    [InlineData("Only 1 of the orders moved", VendorOutcome.Unknown, "unconfirmed")]
    [InlineData("Moved 1 order, 2 remaining", VendorOutcome.Unknown, "unconfirmed")]
    [InlineData("Moved 2 of 2 orders, 1 of 3 positions", VendorOutcome.Unknown, "unconfirmed")]
    [InlineData("Moved 3 orders; no positions affected", VendorOutcome.Unknown, "unconfirmed")]
    [InlineData("Done (dry run)", VendorOutcome.Unknown, "unconfirmed")]
    [InlineData("Filled 2 orders", VendorOutcome.Unknown, "unconfirmed")]
    [InlineData("Order placed", VendorOutcome.Applied, null)]
    [InlineData("ok", VendorOutcome.Applied, null)]
    [InlineData("No success", VendorOutcome.Unknown, "unconfirmed")]
    [InlineData("Nothing done", VendorOutcome.NoChange, "no_change")]
    [InlineData("None completed", VendorOutcome.NoChange, "no_change")]
    [InlineData("No orders filled", VendorOutcome.NoChange, "no_change")]
    [InlineData("Nothing was applied", VendorOutcome.NoChange, "no_change")]
    [InlineData("Zero orders executed", VendorOutcome.NoChange, "no_change")]
    [InlineData("No order placed", VendorOutcome.NoChange, "no_change")]
    [InlineData("Success: none", VendorOutcome.Rejected, "rejected")]
    [InlineData("Success: null", VendorOutcome.Rejected, "rejected")]
    [InlineData("Success - false", VendorOutcome.Rejected, "rejected")]
    [InlineData("Success is false", VendorOutcome.Rejected, "rejected")]
    [InlineData("Completed: no", VendorOutcome.Rejected, "rejected")]
    [InlineData("Done: 0", VendorOutcome.Rejected, "rejected")]
    [InlineData("Dry-run complete", VendorOutcome.Unknown, "unconfirmed")]
    [InlineData("Simulation completed", VendorOutcome.Unknown, "unconfirmed")]
    [InlineData("Split done for 1 order, 2 left", VendorOutcome.Unknown, "unconfirmed")]
    [InlineData("Done, but the order was cancelled by the exchange", VendorOutcome.Unknown, "unconfirmed")]
    [InlineData("Order placed is blocked by risk limit", VendorOutcome.Unknown, "unconfirmed")]
    [InlineData("Completed with warnings: 2 orders left untouched", VendorOutcome.Unknown, "unconfirmed")]
    [InlineData("Successfully received", VendorOutcome.Unknown, "unconfirmed")]
    [InlineData("{\"success\":true,\"errorCode\":123}", VendorOutcome.Unknown, "unconfirmed")]
    [InlineData("{\"success\":true,\"errorCode\":\"E5\"}", VendorOutcome.Unknown, "unconfirmed")]
    [InlineData("{\"success\":true,\"errorCode\":0}", VendorOutcome.Applied, null)]
    [InlineData("{\"success\":true,\"failed\":[7]}", VendorOutcome.Unknown, "unconfirmed")]
    [InlineData("{\"success\":true,\"error_message\":\"rejected\"}", VendorOutcome.Unknown, "unconfirmed")]
    [InlineData("{\"success\":true,\"status\":\"failed\"}", VendorOutcome.Unknown, "unconfirmed")]
    [InlineData("Done: {\"success\":true,\"failed\":2}", VendorOutcome.Unknown, "unconfirmed")]
    [InlineData("Done: {\"success\":true,\"errors\":[\"conversion failed\"]}", VendorOutcome.Unknown, "unconfirmed")]
    [InlineData("success:false (reason: unavailable)", VendorOutcome.Rejected, "rejected")]
    [InlineData("Moved 2 orders; 0 of 3 positions moved", VendorOutcome.Unknown, "unconfirmed")]
    [InlineData("Moved 10.0 of 20 orders", VendorOutcome.Unknown, "unconfirmed")]
    [InlineData("Done (dry run): 0 of 2 moved", VendorOutcome.Unknown, "unconfirmed")]
    [InlineData("Done: 0 errors", VendorOutcome.Unknown, "unconfirmed")]
    [InlineData("Completed: 0 errors", VendorOutcome.Unknown, "unconfirmed")]
    [InlineData("Done: 0 failed, 3 ok", VendorOutcome.Unknown, "unconfirmed")]
    [InlineData("Success: 0 warnings", VendorOutcome.Unknown, "unconfirmed")]
    [InlineData("Success: no warnings", VendorOutcome.Unknown, "unconfirmed")]
    [InlineData("Success - 0 skipped", VendorOutcome.Unknown, "unconfirmed")]
    [InlineData("OK: no problems", VendorOutcome.Unknown, "unconfirmed")]
    [InlineData("Done: no changes", VendorOutcome.Unknown, "unconfirmed")]
    [InlineData("No errors, split completed", VendorOutcome.Unknown, "unconfirmed")]
    [InlineData("No issues, all done", VendorOutcome.Unknown, "unconfirmed")]
    [InlineData("Moved 2 orders; 1 already at target", VendorOutcome.Unknown, "unconfirmed")]
    [InlineData("Cancelled 3 orders, already removed", VendorOutcome.Unknown, "unconfirmed")]
    [InlineData("Moved 2 of 2 orders; 0 of 3 positions moved", VendorOutcome.Unknown, "unconfirmed")]
    [InlineData("Moved 2 of 2 orders; failed to move positions", VendorOutcome.Unknown, "unconfirmed")]
    [InlineData("No errors, order placed", VendorOutcome.Unknown, "unconfirmed")]
    [InlineData("Success:{\"error\":\"rejected\"}", VendorOutcome.Unknown, "unconfirmed")]
    [InlineData("{\"success\":true,\"failed\":2.0}", VendorOutcome.Unknown, "unconfirmed")]
    [InlineData("{\"success\":true,\"failed\":2147483648}", VendorOutcome.Unknown, "unconfirmed")]
    [InlineData("{\"success\":true,\"errorCode\":2147483648}", VendorOutcome.Unknown, "unconfirmed")]
    [InlineData("Success.", VendorOutcome.Applied, null)]
    [InlineData("OK.", VendorOutcome.Applied, null)]
    [InlineData("Done!", VendorOutcome.Applied, null)]
    [InlineData("Split order done.", VendorOutcome.Applied, null)]
    [InlineData("No error: order filled", VendorOutcome.Unknown, "unconfirmed")]
    [InlineData("No errors: order placed", VendorOutcome.Unknown, "unconfirmed")]
    [InlineData("No error - order executed", VendorOutcome.Unknown, "unconfirmed")]
    [InlineData("No errors and split completed", VendorOutcome.Unknown, "unconfirmed")]
    [InlineData("No problems: done", VendorOutcome.Unknown, "unconfirmed")]
    [InlineData("Joined. Errors: 0", VendorOutcome.Unknown, "unconfirmed")]
    [InlineData("Moved; failed: 0", VendorOutcome.Unknown, "unconfirmed")]
    [InlineData("Errors: none", VendorOutcome.Unknown, "unconfirmed")]
    [InlineData("Rejected: 0, accepted: 2", VendorOutcome.Unknown, "unconfirmed")]
    [InlineData("Join finished without errors", VendorOutcome.Unknown, "unconfirmed")]
    [InlineData("Moved without error", VendorOutcome.Unknown, "unconfirmed")]
    [InlineData("Done: 0, failed: 0", VendorOutcome.Unknown, "unconfirmed")]
    [InlineData("Applied: 0 (already at target)", VendorOutcome.Unknown, "unconfirmed")]
    [InlineData("Success: no errors.", VendorOutcome.Applied, null)]
    [InlineData("Success {\"result\":{\"success\":false}}", VendorOutcome.Unknown, "unconfirmed")]
    [InlineData("Success:{\"error\":} true", VendorOutcome.Unknown, "unconfirmed")]
    [InlineData("Success:{\"failed\":9223372036854775808} true", VendorOutcome.Unknown, "unconfirmed")]
    [InlineData("Success:{\"success\":true,\"errorCode\":9223372036854775808} true", VendorOutcome.Unknown, "unconfirmed")]
    [InlineData("success: true", VendorOutcome.Applied, null)]
    [InlineData("Move failed: 0 of 2 moved", VendorOutcome.Rejected, "rejected")]
    [InlineData("Split failed: 0 orders moved", VendorOutcome.Rejected, "rejected")]
    [InlineData("Rejected: 0 orders moved", VendorOutcome.Rejected, "rejected")]
    [InlineData("Error: 0 positions closed", VendorOutcome.Rejected, "rejected")]
    [InlineData("Join failed: 0 positions", VendorOutcome.Rejected, "rejected")]
    [InlineData("Failed: 0 of 3", VendorOutcome.Rejected, "rejected")]
    [InlineData("Failed = 0 of 5 orders", VendorOutcome.Rejected, "rejected")]
    [InlineData("Convert failed: none converted", VendorOutcome.Rejected, "rejected")]
    [InlineData("Move rejected: none moved", VendorOutcome.Rejected, "rejected")]
    [InlineData("Errors: none and order placed", VendorOutcome.Unknown, "unconfirmed")]
    [InlineData("Errors: none and split completed", VendorOutcome.Unknown, "unconfirmed")]
    [InlineData("Not finished without errors", VendorOutcome.Unknown, "unconfirmed")]





    [InlineData("Order already absent", VendorOutcome.AlreadyAbsent, "already_absent")]
    [InlineData("Split order done; note: ok", VendorOutcome.Unknown, "unconfirmed")]
    [InlineData("Nothing to cancel", VendorOutcome.NoChange, "no_change")]
    [InlineData("Nothing to cancel; failed", VendorOutcome.Rejected, "rejected")]
    [InlineData("Nothing to cancel; not completed", VendorOutcome.Rejected, "rejected")]
    [InlineData("Order wasn't accepted", VendorOutcome.Unknown, "unconfirmed")]
    [InlineData("Split order hasn't completed", VendorOutcome.Unknown, "unconfirmed")]
    public void Classifies_the_known_replies(string reply, VendorOutcome expected, string? expectedCode)
    {
        VendorOutcome outcome = VendorReply.Classify(reply, out string? code);

        outcome.Should().Be(expected);
        if (expected != VendorOutcome.Applied)
        {
            code.Should().Be(expectedCode);
        }
    }

    [Fact]
    public void A_not_found_reply_is_a_failure_with_a_stable_code()
    {
        CommandResult result = VendorReply.ToResult("Split order 42 into 2 parts", "Split order failed, could not find tpsl");

        result.Success.Should().BeFalse();
        result.Code.Should().Be("not_found");
        result.Message.Should().Contain("could not find tpsl");
    }

    [Fact]
    public void Nothing_to_join_is_a_no_change_success_with_zero_changes()
    {
        CommandResult result = VendorReply.ToResult("TPSL join [1, 2]", "Nothing to join");

        result.Success.Should().BeTrue();
        result.Message.Should().Contain("no change attributed to this request");
        result.Data.Should().NotBeNull();
    }

    [Fact]
    public void A_timeout_is_unconfirmed_not_success()
    {
        CommandResult result = VendorReply.ToResult("triggers create", "Timeout");

        result.Success.Should().BeFalse();
        result.Code.Should().Be("unconfirmed");
        result.Message.Should().Contain("read back before retrying");
    }

    [Fact]
    public void A_write_with_no_reply_is_unconfirmed_not_ok()
    {
        CommandResult result = VendorReply.Unconfirmed("[rig] Set leverage BTCUSDT 10x");

        result.Success.Should().BeFalse();
        result.Code.Should().Be("unconfirmed");
        result.Message.Should().Contain("sent, no reply");
        result.Message.Should().Contain("read back before retrying");
    }

    [Fact]
    public void An_unrecognised_reply_cannot_be_reported_as_completion()
    {
        CommandResult result = VendorReply.ToResult("autobuy start", "queued-ish?");

        result.Success.Should().BeFalse();
        result.Code.Should().Be("unconfirmed");
        result.Message.Should().Contain("cannot prove completion");
    }

    [Fact]
    public void The_vendor_text_is_preserved_verbatim()
    {
        CommandResult result = VendorReply.ToResult("dust convert", "Dust conversion success: 3 assets");

        result.Success.Should().BeTrue();
        result.Message.Should().Contain("Dust conversion success: 3 assets");
    }
}
