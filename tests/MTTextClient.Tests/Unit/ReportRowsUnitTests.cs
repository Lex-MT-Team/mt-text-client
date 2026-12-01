using System.Collections.Generic;
using FluentAssertions;
using MTShared.Network;
using MTTextClient.Core;
using MTTextClient.Tests.Infrastructure;
using Xunit;

namespace MTTextClient.Tests.Unit;

/// <summary>
/// A reports reply can contain null rows when the core's wire layout differs
/// from the pinned assemblies. The shared filter keeps the readable rows in
/// order and counts what it dropped, so every surface reports the same result.
/// </summary>
[Trait("Category", TraitCategories.Unit)]
public sealed class ReportRowsUnitTests
{
    [Fact]
    public void Null_rows_are_dropped_and_counted()
    {
        var rows = new List<ReportData>
        {
            new() { id = 1 },
            null!,
            new() { id = 2 },
        };

        List<ReportData> readable = ReportRows.Readable(rows, out int dropped);

        dropped.Should().Be(1);
        readable.Should().HaveCount(2);
        readable[0].id.Should().Be(1);
        readable[1].id.Should().Be(2);
    }

    [Fact]
    public void A_null_list_is_an_empty_result_with_no_drops()
    {
        List<ReportData> readable = ReportRows.Readable(null, out int dropped);

        readable.Should().BeEmpty();
        dropped.Should().Be(0);
    }

    [Fact]
    public void An_empty_reply_is_empty_not_unreadable()
    {
        ReportRowsOutcome outcome = ReportRows.Classify(new List<ReportData>(), out List<ReportData> readable, out int dropped);

        outcome.Should().Be(ReportRowsOutcome.Empty);
        readable.Should().BeEmpty();
        dropped.Should().Be(0);
    }

    [Fact]
    public void An_all_null_reply_is_all_unreadable()
    {
        var rows = new List<ReportData> { null!, null! };

        ReportRowsOutcome outcome = ReportRows.Classify(rows, out List<ReportData> readable, out int dropped);

        outcome.Should().Be(ReportRowsOutcome.AllUnreadable);
        readable.Should().BeEmpty();
        dropped.Should().Be(2);
    }

    [Fact]
    public void A_mixed_reply_is_readable_and_counts_the_drops()
    {
        var rows = new List<ReportData> { new() { id = 7 }, null! };

        ReportRowsOutcome outcome = ReportRows.Classify(rows, out List<ReportData> readable, out int dropped);

        outcome.Should().Be(ReportRowsOutcome.Readable);
        readable.Should().ContainSingle().Which.id.Should().Be(7);
        dropped.Should().Be(1);
    }
}
