using System;
using FluentAssertions;
using MTTextClient.Commands;
using MTTextClient.Core;
using MTTextClient.Tests.Infrastructure;
using Xunit;

namespace MTTextClient.Tests.Unit;

/// <summary>
/// Regression guard at the command entry point (not just the parser).
///
/// Every rejection here must happen BEFORE the connection lookup: the tests run
/// with a manager that has no profiles, so a case that reached
/// <c>ResolveConnection</c> would come back "Not connected" instead of the
/// domain code. That ordering is exactly what the acceptance probe asserts
/// over MCP.
/// </summary>
[Trait("Category", TraitCategories.Unit)]
public sealed class OrdersPlaceValidationUnitTests : IDisposable
{
    private readonly ConnectionManager _manager = new();
    private readonly OrdersCommand _orders;

    public OrdersPlaceValidationUnitTests()
    {
        _orders = new OrdersCommand(_manager);
    }

    public void Dispose() => _manager.Dispose();

    private CommandResult Place(params string[] tail)
    {
        var args = new string[tail.Length + 1];
        args[0] = "place";
        Array.Copy(tail, 0, args, 1, tail.Length);
        return _orders.Execute(args);
    }

    [Fact]
    public void Unknown_type_is_rejected_before_any_connection_lookup()
    {
        CommandResult r = Place("BTCUSDT", "BUY", "1", "0.5", "--type", "WEIRD");

        r.Success.Should().BeFalse();
        r.Code.Should().Be("invalid_order_type");
        r.Message.Should().Contain("invalid_order_type").And.Contain("WEIRD");
        r.Message.Should().NotContain("Not connected", because: "validation precedes connection resolution");
    }

    [Fact]
    public void Numeric_type_is_rejected_before_any_connection_lookup()
    {
        CommandResult r = Place("BTCUSDT", "BUY", "1", "0.5", "--type", "1");

        r.Success.Should().BeFalse();
        r.Code.Should().Be("invalid_order_type");
        r.Message.Should().NotContain("Not connected");
    }

    [Fact]
    public void Unparseable_price_does_not_silently_become_a_market_order()
    {
        CommandResult r = Place("BTCUSDT", "BUY", "1", "not-a-price");

        r.Success.Should().BeFalse();
        r.Code.Should().Be("invalid_price");
        r.Message.Should().NotContain("Not connected");
    }

    [Fact]
    public void Unknown_time_in_force_is_rejected()
    {
        CommandResult r = Place("BTCUSDT", "BUY", "1", "0.5", "--tif", "SOMETIME");

        r.Success.Should().BeFalse();
        r.Code.Should().Be("invalid_time_in_force");
    }

    [Fact]
    public void Dangling_flag_is_rejected_instead_of_being_ignored()
    {
        CommandResult r = Place("BTCUSDT", "BUY", "1", "0.5", "--type");

        r.Success.Should().BeFalse();
        r.Code.Should().Be("invalid_argument");
    }

    [Fact]
    public void Valid_arguments_pass_validation_and_then_fail_on_the_missing_connection()
    {
        CommandResult r = Place("BTCUSDT", "BUY", "1", "0.5", "--type", "limit");

        r.Success.Should().BeFalse();
        r.Code.Should().BeNull(because: "no domain validation fired");
        r.Message.Should().Contain("Not connected");
    }
}
