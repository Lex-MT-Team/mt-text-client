using System.Collections.Generic;
using FluentAssertions;
using MTTextClient.Commands;
using Xunit;

namespace MTTextClient.Tests.Unit;

public sealed class AlertReadBackUnitTests
{
    [Fact]
    [Trait("Category", "Unit")]
    public void Targets_are_the_explicit_ids_unless_apply_to_all()
    {
        AlertReadBack.Targets(new List<long> { 5, 6 }, false, new long[] { 1, 2, 3 })
            .Should().BeEquivalentTo(new[] { 5L, 6L });
        // apply_to_all: the book captured before the send (the request carries no ids)
        AlertReadBack.Targets(new List<long>(), true, new long[] { 1, 2, 2, 3 })
            .Should().BeEquivalentTo(new[] { 1L, 2L, 3L });
    }

    [Fact]
    [Trait("Category", "Unit")]
    public void Delete_all_is_confirmed_once_every_pre_send_alert_is_gone()
    {
        IReadOnlyCollection<long> targets = new List<long> { 10, 11 };
        AlertReadBack.AllGone(targets, new long[] { 10, 11 }).Should().BeFalse();
        AlertReadBack.AllGone(targets, new long[] { 11 }).Should().BeFalse();
        AlertReadBack.AllGone(targets, new long[0]).Should().BeTrue();
        // an alert created after the snapshot is not part of this delete
        AlertReadBack.AllGone(targets, new long[] { 99 }).Should().BeTrue();
        // an empty book before the send has nothing to prove
        AlertReadBack.AllGone(new List<long>(), new long[] { 1 }).Should().BeTrue();
    }

    [Fact]
    [Trait("Category", "Unit")]
    public void Set_running_is_confirmed_only_when_every_target_shows_the_requested_state()
    {
        IReadOnlyCollection<long> targets = new List<long> { 1, 2 };
        (long, bool)[] stopped = { (1, false), (2, false), (3, true) };
        (long, bool)[] partial = { (1, false), (2, true) };
        (long, bool)[] missing = { (1, false) };

        AlertReadBack.AllInRunningState(targets, stopped, false).Should().BeTrue();
        AlertReadBack.AllInRunningState(targets, stopped, true).Should().BeFalse();
        AlertReadBack.AllInRunningState(targets, partial, false).Should().BeFalse();
        AlertReadBack.AllInRunningState(targets, missing, false).Should().BeFalse("a target missing from the book cannot be confirmed");
    }
}
