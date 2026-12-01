using FluentAssertions;
using MTTextClient.Commands;
using MTTextClient.Tests.Infrastructure;
using Xunit;

namespace MTTextClient.Tests.Unit;

/// <summary>
/// A bulk request is a set of independent writes. The overall result must not
/// call the whole set applied when every row timed out, and must not hide a
/// mixed set behind a bare success. These are the states the CLI, MCP and the
/// report text all key off.
/// </summary>
[Trait("Category", TraitCategories.Unit)]
public sealed class BulkWriteSummaryUnitTests
{
    [Fact]
    public void An_all_timeout_bulk_is_unconfirmed_and_not_success()
    {
        BulkWriteSummary summary = BulkWriteSummary.Create(
            requested: 3, applied: 0, unconfirmed: 3, rejected: 0, unchanged: 0);

        summary.State.Should().Be(BulkWriteState.Unconfirmed);
        summary.Success.Should().BeFalse();
        summary.Code.Should().Be("unconfirmed");
        summary.Message.Should().Contain("3").And.Contain("timed out");
    }

    [Fact]
    public void An_all_rejected_bulk_is_bulk_failed()
    {
        BulkWriteSummary summary = BulkWriteSummary.Create(
            requested: 2, applied: 0, unconfirmed: 0, rejected: 2, unchanged: 0);

        summary.State.Should().Be(BulkWriteState.Failed);
        summary.Success.Should().BeFalse();
        summary.Code.Should().Be("bulk_failed");
    }

    [Fact]
    public void A_mixed_applied_and_timeout_is_partial_success_with_counts()
    {
        BulkWriteSummary summary = BulkWriteSummary.Create(
            requested: 4, applied: 2, unconfirmed: 1, rejected: 1, unchanged: 0);

        summary.State.Should().Be(BulkWriteState.Partial);
        summary.Success.Should().BeTrue(
            because: "two writes are verified applied; the unknown row must stay visible, not erase them");
        summary.Message.Should().Contain("2 confirmed").And.Contain("1 timed out").And.Contain("1 rejected");
        summary.Data.Should().NotBeNull();
    }

    [Fact]
    public void An_idempotent_empty_bulk_is_no_change_not_closed()
    {
        BulkWriteSummary summary = BulkWriteSummary.Create(
            requested: 0, applied: 0, unconfirmed: 0, rejected: 0, unchanged: 0);

        summary.State.Should().Be(BulkWriteState.NoChange);
        summary.Success.Should().BeTrue();
        summary.Message.Should().Contain("no items");
    }

    [Fact]
    public void An_all_unchanged_bulk_is_no_change()
    {
        BulkWriteSummary summary = BulkWriteSummary.Create(
            requested: 3, applied: 0, unconfirmed: 0, rejected: 0, unchanged: 3);

        summary.State.Should().Be(BulkWriteState.NoChange);
        summary.Success.Should().BeTrue();
        summary.Message.Should().Contain("already in the requested state");
    }

    [Fact]
    public void Unaccounted_rows_are_unknown_not_applied()
    {
        BulkWriteSummary summary = BulkWriteSummary.Create(
            requested: 3, applied: 1, unconfirmed: 0, rejected: 0, unchanged: 0);

        summary.State.Should().Be(BulkWriteState.Partial);
        summary.Message.Should().Contain("1 confirmed").And.Contain("2 timed out");
    }

    [Fact]
    public void Negative_row_counts_are_inconsistent_not_success()
    {
        BulkWriteSummary summary = BulkWriteSummary.Create(
            requested: 1, applied: -1, unconfirmed: 0, rejected: 0, unchanged: 0);

        summary.State.Should().Be(BulkWriteState.Unconfirmed);
        summary.Success.Should().BeFalse();
        summary.Message.Should().Contain("negative");
    }

    [Fact]
    public void Over_accounted_rows_are_inconsistent_not_success()
    {
        BulkWriteSummary summary = BulkWriteSummary.Create(
            requested: 2, applied: 3, unconfirmed: 0, rejected: 0, unchanged: 0);

        summary.State.Should().Be(BulkWriteState.Unconfirmed);
        summary.Success.Should().BeFalse();
        summary.Message.Should().Contain("inconsistent");
    }

    [Fact]
    public void A_fully_applied_bulk_has_no_warning()
    {
        BulkWriteSummary summary = BulkWriteSummary.Create(
            requested: 2, applied: 2, unconfirmed: 0, rejected: 0, unchanged: 0);

        summary.State.Should().Be(BulkWriteState.Applied);
        summary.Success.Should().BeTrue();
        summary.Message.Should().NotContain("PARTIAL");
    }
}
