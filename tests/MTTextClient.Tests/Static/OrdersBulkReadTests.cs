using System;
using System.IO;
using FluentAssertions;
using MTTextClient.Tests.Infrastructure;
using Xunit;

namespace MTTextClient.Tests.Static;

/// <summary>
/// Bulk order/position commands derive their work list from a cache. An
/// empty cache after a failed refresh is not an authoritative empty set:
/// "No active orders" or "No open positions" must never be the answer to a
/// read that did not arrive.
/// </summary>
[Trait("Category", TraitCategories.Static)]
public sealed class OrdersBulkReadTests
{
    [Fact]
    public void CancelAll_requires_a_fresh_order_read_before_the_empty_answer()
    {
        string source = File.ReadAllText(Path.Combine(RepoPaths.Root, "Commands", "OrdersCommand.cs"));
        string method = Slice(source, "private CommandResult CancelAllOrders", "private CommandResult ClosePosition");

        method.Should().Contain("ForceRefreshOrders(",
            because: "cancel-all must not act on a stale or empty cache");
        method.Should().Contain("read_failed",
            because: "a failed order read has its own outcome, not 'No active orders'");
    }

    [Fact]
    public void CloseAll_requires_a_fresh_account_read_before_the_empty_answer()
    {
        string source = File.ReadAllText(Path.Combine(RepoPaths.Root, "Commands", "OrdersCommand.cs"));
        string method = Slice(source, "private CommandResult CloseAllPositions", "#region New Order Operations");

        method.Should().Contain("ForceRefreshAccount(",
            because: "close-all must not act on a stale or empty position cache");
        method.Should().Contain("read_failed",
            because: "a failed position read has its own outcome, not 'No open positions'");
    }

    private static string Slice(string source, string start, string end)
    {
        int from = source.IndexOf(start, StringComparison.Ordinal);
        from.Should().BeGreaterThanOrEqualTo(0, because: $"method marker '{start}' must exist");
        int to = source.IndexOf(end, from + start.Length, StringComparison.Ordinal);
        to.Should().BeGreaterThan(from, because: $"method end marker '{end}' must follow");
        return source.Substring(from, to - from);
    }
}
