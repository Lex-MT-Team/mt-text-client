using System;
using System.Linq;
using FluentAssertions;
using MTTextClient.Core;
using MTTextClient.Tests.Infrastructure;
using Xunit;

namespace MTTextClient.Tests.Unit;

/// <summary>
/// "connected" is transport state; data readiness is per domain and per
/// generation, and it distinguishes an authoritative empty snapshot from a
/// missing one.
/// </summary>
[Trait("Category", TraitCategories.Unit)]
public sealed class DataReadinessUnitTests
{
    private static readonly DateTime T0 = new(2026, 11, 23, 12, 0, 0, DateTimeKind.Utc);

    private static StoreObservation Fresh(int items) => new(true, DateTime.UtcNow, items);

    private static StoreObservation Old(int items) => new(true, DateTime.UtcNow.AddMinutes(-5), items);

    [Fact]
    public void A_domain_that_was_never_requested_is_unknown_not_empty()
    {
        var tracker = new DataReadinessTracker();
        tracker.StartGeneration("connect");

        DomainReadiness orders = tracker.Evaluate(_ => default)
            .Single(r => r.Domain == "orders");

        orders.Phase.Should().Be(DomainPhase.Unknown);
        orders.Detail.Should().Contain("completeness unknown");
    }

    [Fact]
    public void Requested_without_data_is_syncing()
    {
        var tracker = new DataReadinessTracker();
        tracker.StartGeneration("connect");
        tracker.MarkRequested("balances");

        DomainReadiness balances = tracker.Evaluate(_ => default).Single(r => r.Domain == "balances");

        balances.Phase.Should().Be(DomainPhase.Syncing);
        balances.Detail.Should().Contain("requested, no data received yet");
    }

    [Fact]
    public void A_fresh_zero_row_snapshot_is_empty_and_authoritative()
    {
        var tracker = new DataReadinessTracker();
        tracker.StartGeneration("connect");
        tracker.MarkRequested("orders");

        DomainReadiness orders = tracker.Evaluate(_ => Fresh(0)).Single(r => r.Domain == "orders");

        orders.Phase.Should().Be(DomainPhase.Empty);
        orders.Detail.Should().Contain("authoritative zero");
    }

    [Fact]
    public void A_fresh_snapshot_with_rows_is_ready()
    {
        var tracker = new DataReadinessTracker();
        tracker.StartGeneration("connect");

        var readiness = tracker.Evaluate(d => d == "orders" ? Fresh(3) : Fresh(0));

        readiness.Single(r => r.Domain == "orders").Phase.Should().Be(DomainPhase.Ready);
        readiness.Single(r => r.Domain == "balances").Phase.Should().Be(DomainPhase.Empty);
    }

    [Fact]
    public void Data_older_than_the_generation_is_stale()
    {
        var tracker = new DataReadinessTracker();
        tracker.StartGeneration("core-restart");

        DomainReadiness orders = tracker.Evaluate(_ => Old(4)).Single(r => r.Domain == "orders");

        orders.Phase.Should().Be(DomainPhase.Stale);
        orders.Detail.Should().Contain("predates generation 1");
    }

    [Fact]
    public void A_reconnect_starts_a_new_generation_and_invalidates_previous_readiness()
    {
        var tracker = new DataReadinessTracker();
        tracker.StartGeneration("connect");
        tracker.Evaluate(_ => Fresh(2)).Single(r => r.Domain == "orders").Phase.Should().Be(DomainPhase.Ready);

        tracker.StartGeneration("core-restart");

        tracker.Generation.Should().Be(2);
        tracker.Evaluate(_ => Fresh(2)).Single(r => r.Domain == "orders").Phase.Should().Be(DomainPhase.Ready);
        // Nothing was marked requested in generation 2, so an unobserved domain is Unknown again.
        tracker.Evaluate(_ => default).Single(r => r.Domain == "orders").Phase.Should().Be(DomainPhase.Unknown);
    }

    [Fact]
    public void A_probe_that_throws_does_not_take_the_whole_readiness_read_down()
    {
        var tracker = new DataReadinessTracker();
        tracker.StartGeneration("connect");

        var readiness = tracker.Evaluate(d => d == "tpsl" ? throw new InvalidOperationException("boom") : Fresh(1));

        readiness.Single(r => r.Domain == "tpsl").Phase.Should().Be(DomainPhase.Unknown);
        readiness.Count.Should().Be(DataReadinessTracker.Domains.Count);
    }
}
