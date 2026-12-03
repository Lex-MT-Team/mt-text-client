using FluentAssertions;
using MTTextClient.Tests.Infrastructure;
using Xunit;

namespace MTTextClient.Tests.Static;

/// <summary>
/// Tool arguments are interpolated into one REPL line, and the command parser
/// treats a <c>--confirm</c> or <c>-y</c> token anywhere on that line as
/// confirmation. Data must never become a flag: an order id such as
/// <c>"order-123 --confirm"</c> must be refused at the gateway even when the
/// structured <c>confirm</c> argument is false.
/// </summary>
[Collection(McpCollection.Name)]
[Trait("Category", TraitCategories.Static)]
public sealed class McpArgumentInjectionTests
{
    private readonly McpFixture _mcp;
    public McpArgumentInjectionTests(McpFixture mcp) => _mcp = mcp;

    [Theory]
    [InlineData("order-123 --confirm")]
    [InlineData("order-123 -y")]
    [InlineData("order-123 -Y")]
    [InlineData("order-123 --CONFIRM")]
    [InlineData("--confirm")]
    [InlineData("order-123\t--confirm")]
    [InlineData("order-123 \"--confirm\"")]
    [InlineData("order-123 \"\"-y")]
    [InlineData("order-123 -\"\"-confirm")]
    public async Task A_flag_in_an_order_id_is_refused(string orderId)
    {
        var resp = await _mcp.CallTool("mt_orders_cancel",
            new { client_order_id = orderId, confirm = false });

        resp.IsRpcError.Should().BeTrue("the gateway must reject data that looks like a flag");
        resp.Envelope.GetProperty("code").GetInt32().Should().Be(-32602);
        resp.Envelope.GetProperty("message").GetString().Should().Contain("must not become a flag");
    }

    [Theory]
    [InlineData("order-123 @other")]
    [InlineData("order-123 \"@other\"")]
    public async Task An_at_token_in_an_order_id_cannot_choose_a_profile(string orderId)
    {
        var resp = await _mcp.CallTool("mt_orders_cancel",
            new { client_order_id = orderId, confirm = false });

        resp.IsRpcError.Should().BeTrue("the gateway must reject data that chooses a profile");
        resp.Envelope.GetProperty("code").GetInt32().Should().Be(-32602);
        resp.Envelope.GetProperty("message").GetString().Should().Contain("must not choose a profile");
    }

    [Theory]
    [InlineData("true")]
    [InlineData("yes")]
    public async Task A_string_confirm_is_refused_on_an_internal_tool(string confirm)
    {
        var resp = await _mcp.CallTool("mt_core_shutdown", new { confirm });

        resp.IsRpcError.Should().BeTrue();
        resp.Envelope.GetProperty("code").GetInt32().Should().Be(-32602);
        resp.Envelope.GetProperty("message").GetString().Should().Contain("must be a boolean");
    }

    [Theory]
    [InlineData("@other")]
    [InlineData("\"@other\"")]
    [InlineData("-Y")]
    [InlineData("-\"\"-confirm")]
    public async Task An_array_element_cannot_inject_a_profile_or_flag(string element)
    {
        var resp = await _mcp.CallTool("mt_tpsl_panic_many",
            new { tpsl_ids = new[] { "111", element }, confirm = true });

        resp.IsRpcError.Should().BeTrue("array elements are interpolated too");
        resp.Envelope.GetProperty("code").GetInt32().Should().Be(-32602);
    }

    [Fact]
    public async Task A_comma_joined_legacy_id_list_cannot_hide_a_profile()
    {
        var resp = await _mcp.CallTool("mt_tpsl_join",
            new { tpsl_ids = "1,2,@other", confirm = true });

        resp.IsRpcError.Should().BeTrue("the builder splits commas too");
        resp.Envelope.GetProperty("code").GetInt32().Should().Be(-32602);
    }

    [Theory]
    [InlineData("\u00a0@other")]
    [InlineData("\u000b@other")]
    [InlineData("\u000c@other")]
    public async Task A_unicode_space_cannot_hide_a_profile_target(string ids)
    {
        var resp = await _mcp.CallTool("mt_tpsl_panic_many",
            new { tpsl_ids = new[] { "111", ids }, confirm = true });

        resp.IsRpcError.Should().BeTrue("builders trim all Unicode whitespace");
        resp.Envelope.GetProperty("code").GetInt32().Should().Be(-32602);
    }

    [Theory]
    [InlineData("x\"")]
    [InlineData("x[")]
    [InlineData("x{")]
    [InlineData("x{\"}\"")]
    [InlineData("[\"]\"")]
    [InlineData("{\"}\"}")]
    [InlineData("123 [\"]\"")]
    [InlineData("123 {\"}\"}")]
    public async Task An_unbalanced_quote_or_bracket_cannot_swallow_the_profile_suffix(string ids)
    {
        var resp = await _mcp.CallTool("mt_tpsl_join",
            new { tpsl_ids = ids, confirm = true });

        resp.IsRpcError.Should().BeTrue("an unbalanced token would merge the trailing profile suffix");
        resp.Envelope.GetProperty("code").GetInt32().Should().Be(-32602);
        resp.Envelope.GetProperty("message").GetString().Should().Contain("unbalanced");
    }

    [Fact]
    public async Task A_profile_array_element_cannot_confirm_a_batch()
    {
        var resp = await _mcp.CallTool("mt_fleet_batch_connect",
            new { profiles = new[] { "bench01", "--confirm" } });

        resp.IsRpcError.Should().BeTrue();
        resp.Envelope.GetProperty("code").GetInt32().Should().Be(-32602);
    }

    [Fact]
    public async Task A_non_finite_number_is_not_a_numeric_exemption()
    {
        var resp = await _mcp.CallTool("mt_orders_place", new
        {
            symbol = "BTCUSDT",
            side = "buy",
            type = "limit",
            price = "-Infinity",
            qty = "1",
        });

        resp.IsRpcError.Should().BeTrue("a token that is not a finite number is flag-shaped");
        resp.Envelope.GetProperty("code").GetInt32().Should().Be(-32602);
    }

    [Fact]
    public async Task A_string_confirm_is_refused_on_a_gated_tool_too()
    {
        var resp = await _mcp.CallTool("mt_algos_start_all", new { confirm = "yes" });

        resp.IsRpcError.Should().BeTrue();
        resp.Envelope.GetProperty("code").GetInt32().Should().Be(-32602);
        resp.Envelope.GetProperty("message").GetString().Should().Contain("must be a boolean");
    }

    [Fact]
    public async Task A_string_confirm_is_not_consent()
    {
        var resp = await _mcp.CallTool("mt_orders_cancel",
            new { client_order_id = "order-123", confirm = "false" });

        resp.IsRpcError.Should().BeTrue();
        resp.Envelope.GetProperty("code").GetInt32().Should().Be(-32602);
        resp.Envelope.GetProperty("message").GetString().Should().Contain("must be a boolean");
    }
}
