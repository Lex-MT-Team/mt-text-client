using System.Collections.Generic;
using FluentAssertions;
using MTShared.Network;
using MTTextClient.Core;
using MTTextClient.Tests.Infrastructure;
using Xunit;

namespace MTTextClient.Tests.Unit;

/// <summary>
/// Fleet and profile views come from one typed list, counts stay distinct
/// (configured vs running), and an unread profile is unknown, not zero.
/// </summary>
[Trait("Category", TraitCategories.Unit)]
public sealed class AutoStopSummariesUnitTests
{
    private static AutoStopStore Store(int balanceRunning, int balanceStopped, int reportRunning, int reportStopped)
    {
        var store = new AutoStopStore();
        var balance = new List<AutoStopOnBalanceData>();
        var reports = new List<AutoStopOnReportsData>();
        long id = 100;
        for (int i = 0; i < balanceRunning; i++) balance.Add(new AutoStopOnBalanceData { id = id++, isRunning = true });
        for (int i = 0; i < balanceStopped; i++) balance.Add(new AutoStopOnBalanceData { id = id++, isRunning = false });
        for (int i = 0; i < reportRunning; i++) reports.Add(new AutoStopOnReportsData { id = id++, isRunning = true });
        for (int i = 0; i < reportStopped; i++) reports.Add(new AutoStopOnReportsData { id = id++, isRunning = false });

        store.ProcessEvent(new AutoStopListEvent
        {
            AutoStopsOnBalance = balance,
            AutoStopsOnReports = reports,
        });
        return store;
    }

    [Fact]
    public void An_unread_store_is_unknown_not_zero_configured()
    {
        AutoStopProfileSummary summary = AutoStopSummaries.From("profile-b", null);

        summary.Known.Should().BeFalse();
        summary.ConfiguredTotal.Should().Be(0);
        summary.FilterKind.Should().Be("unknown");
        summary.Detail.Should().Contain("unknown, not zero");
    }

    [Fact]
    public void A_received_empty_snapshot_is_a_known_zero()
    {
        AutoStopProfileSummary summary = AutoStopSummaries.From("profile-a", Store(0, 0, 0, 0));

        summary.Known.Should().BeTrue();
        summary.ConfiguredTotal.Should().Be(0);
        summary.FilterKind.Should().Be("none");
    }

    [Fact]
    public void One_configured_balance_filter_shows_one_in_both_views()
    {
        AutoStopStore store = Store(balanceRunning: 1, balanceStopped: 0, reportRunning: 0, reportStopped: 0);

        // Both views call this same function, so equality is the contract.
        AutoStopProfileSummary fleet = AutoStopSummaries.From("profile-a", store);
        AutoStopProfileSummary profile = AutoStopSummaries.From("profile-a", store);

        fleet.ConfiguredBalance.Should().Be(1);
        fleet.RunningBalance.Should().Be(1);
        fleet.FilterKind.Should().Be("balance");
        profile.Should().Be(fleet);
    }

    [Fact]
    public void Stopping_changes_running_and_removing_changes_configured()
    {
        AutoStopStore store = Store(balanceRunning: 1, balanceStopped: 0, reportRunning: 0, reportStopped: 0);
        AutoStopProfileSummary before = AutoStopSummaries.From("profile-a", store);

        // Stop: same entry, isRunning=false.
        store.ProcessEvent(new AutoStopOnBalanceUpdatedEvent
        {
            AutoStops = new List<AutoStopOnBalanceData> { new() { id = 100, isRunning = false } },
        });
        AutoStopProfileSummary stopped = AutoStopSummaries.From("profile-a", store);

        before.ConfiguredBalance.Should().Be(1);
        stopped.ConfiguredBalance.Should().Be(1);
        stopped.RunningBalance.Should().Be(0);

        // Remove: the entry disappears from the store.
        store.ProcessEvent(new AutoStopOnBalanceRemovedEvent { AutoStopIds = new List<long> { 100 } });
        AutoStopProfileSummary removed = AutoStopSummaries.From("profile-a", store);

        removed.ConfiguredBalance.Should().Be(0);
        removed.RunningBalance.Should().Be(0);
    }

    [Fact]
    public void Balance_and_report_filters_report_their_own_counts_and_kind()
    {
        AutoStopProfileSummary summary = AutoStopSummaries.From(
            "profile-a", Store(balanceRunning: 2, balanceStopped: 1, reportRunning: 1, reportStopped: 1));

        summary.FilterKind.Should().Be("both");
        summary.ConfiguredBalance.Should().Be(3);
        summary.RunningBalance.Should().Be(2);
        summary.ConfiguredReports.Should().Be(2);
        summary.RunningReports.Should().Be(1);
        summary.ConfiguredTotal.Should().Be(5);
        summary.RunningTotal.Should().Be(3);
    }
}
