using System;
using FluentAssertions;
using MTTextClient.Core;
using MTTextClient.Tests.Infrastructure;
using Xunit;

namespace MTTextClient.Tests.Unit;

/// <summary>
/// Subscription request state is separate from the last sample, one
/// identity per key, cleared on unsubscribe/disconnect, and a quiet feed is not
/// an empty result.
/// </summary>
[Trait("Category", TraitCategories.Unit)]
public sealed class SubscriptionRegistryUnitTests
{
    private static readonly StoreObservation Empty = default;

    private static StoreObservation Data(int items, DateTime? last = null)
        => new(true, last ?? DateTime.UtcNow, items);

    [Fact]
    public void Requested_with_no_data_is_a_quiet_feed_not_an_empty_result()
    {
        var registry = new SubscriptionRegistry();
        registry.Set("alerts", 42);

        SubscriptionState state = registry.Describe("alerts", Empty);

        state.Phase.Should().Be(SubscriptionPhase.Requested);
        state.RequestId.Should().Be(42);
        state.Detail.Should().Contain("quiet feed, not a rejection and not an empty result");
    }

    [Fact]
    public void Data_after_a_request_is_streaming_with_last_event_and_count()
    {
        var registry = new SubscriptionRegistry();
        registry.Set("alerts", 42);
        DateTime last = new(2026, 11, 23, 12, 0, 0, DateTimeKind.Utc);

        SubscriptionState state = registry.Describe("alerts", Data(0, last));

        state.Phase.Should().Be(SubscriptionPhase.Streaming);
        state.LastEventUtc.Should().Be(last);
        state.CachedCount.Should().Be(0);
    }

    [Fact]
    public void Unsubscribe_clears_the_identity_but_reports_retained_data()
    {
        var registry = new SubscriptionRegistry();
        registry.Set("alerts", 42);
        registry.Clear("alerts");

        SubscriptionState state = registry.Describe("alerts", Data(3));

        state.Phase.Should().Be(SubscriptionPhase.NotSubscribed);
        state.RequestId.Should().Be(0);
        state.Detail.Should().Contain("retained");
    }

    [Fact]
    public void One_identity_per_key_a_resubscribe_replaces_the_id()
    {
        var registry = new SubscriptionRegistry();
        registry.Set("ticker", 1);
        registry.Set("ticker", 7);

        registry.GetRequestId("ticker").Should().Be(7);
        registry.Describe("ticker", Empty).RequestId.Should().Be(7);
    }

    [Fact]
    public void Disconnect_clears_every_identity()
    {
        var registry = new SubscriptionRegistry();
        registry.Set("alerts", 1);
        registry.Set("uds", 2);
        registry.ClearAll();

        registry.Describe("alerts", Empty).Phase.Should().Be(SubscriptionPhase.NotSubscribed);
        registry.Describe("uds", Empty).Phase.Should().Be(SubscriptionPhase.NotSubscribed);
    }

    [Fact]
    public void A_feed_that_carries_no_allocatable_id_is_still_requested()
    {
        var registry = new SubscriptionRegistry();
        // SendNotificationSubscribe returns 0 on this wire revision while it does
        // deliver data; the state must not claim NotSubscribed for it.
        registry.Set("notifications", 0, "id not allocated by this wire revision");

        SubscriptionState state = registry.Describe("notifications", Empty);

        state.Phase.Should().Be(SubscriptionPhase.Requested);
        state.Detail.Should().Contain("id not allocated");
    }
}
