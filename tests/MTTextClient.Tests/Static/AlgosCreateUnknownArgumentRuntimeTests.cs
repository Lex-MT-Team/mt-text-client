using FluentAssertions;
using MTTextClient.Tests.Infrastructure;
using Xunit;

namespace MTTextClient.Tests.Static;

/// <summary>
/// mt_algos_create rejects unknown argument names through the real MCP
/// dispatch path (tools/call on the MCP subprocess). The rejection happens in
/// the gateway's argument validation, before any MTCore dispatch, so no bench
/// is needed — same reasoning as <see cref="ConfirmGateRuntimeTests"/>.
/// </summary>
[Collection(McpCollection.Name)]
[Trait("Category", TraitCategories.Static)]
public sealed class AlgosCreateUnknownArgumentRuntimeTests
{
    private readonly McpFixture _mcp;
    public AlgosCreateUnknownArgumentRuntimeTests(McpFixture mcp) => _mcp = mcp;

    [Fact]
    public async Task Unknown_signature_argument_is_rejected_at_the_gateway()
    {
        var resp = await _mcp.CallTool("mt_algos_create", new
        {
            profile = "no_such_profile",
            algo_type = "VECTOR",
            signature = "VG",
            confirm = true,
        });

        resp.IsRpcError.Should().BeTrue("an unknown argument must not be silently ignored");
        string message = resp.Envelope.GetProperty("message").GetString() ?? "";
        message.Should().Contain("'signature'").And.Contain("preset_name").And.Contain("Accepted arguments");
    }

    [Fact]
    public async Task Flag_shaped_new_name_is_rejected_at_the_gateway()
    {
        // Before the fix this became `algos create ... --new-name --no-dry-run
        // --confirm`: ParseFlagsList read --no-dry-run as a real flag and the
        // dry run committed. The gateway now refuses it with an RPC error, so
        // the command is never dispatched and no row can be created (the
        // in-process recorder test AlgosCreateMcpGatewayUnitTests asserts the
        // zero-dispatch part directly).
        var resp = await _mcp.CallTool("mt_algos_create", new
        {
            profile = "no_such_profile",
            algo_type = "VECTOR",
            preset_name = "VA",
            new_name = "--no-dry-run",
            confirm = true,
        });

        resp.IsRpcError.Should().BeTrue("a flag-shaped new_name must be refused before dispatch");
        string message = resp.Envelope.GetProperty("message").GetString() ?? "";
        message.Should().Contain("new_name").And.Contain("flag");
    }

    [Fact]
    public async Task Whitespace_preset_name_is_rejected_at_the_gateway()
    {
        var resp = await _mcp.CallTool("mt_algos_create", new
        {
            profile = "no_such_profile",
            algo_type = "VECTOR",
            preset_name = "Vector Group",
            confirm = true,
        });

        resp.IsRpcError.Should().BeTrue("a display-name preset must not be dropped into auto-discovery");
        (resp.Envelope.GetProperty("message").GetString() ?? "").Should().Contain("preset_name").And.Contain("VG");
    }

    [Fact]
    public async Task Non_numeric_source_algo_id_is_rejected_at_the_gateway()
    {
        var resp = await _mcp.CallTool("mt_algos_create", new
        {
            profile = "no_such_profile",
            algo_type = "VECTOR",
            source_algo_id = "abc",
            confirm = true,
        });

        resp.IsRpcError.Should().BeTrue("an invalid source id must not fall back to auto-discovery");
        (resp.Envelope.GetProperty("message").GetString() ?? "").Should().Contain("source_algo_id");
    }

    [Fact]
    public async Task Known_arguments_pass_the_gateway()
    {
        var resp = await _mcp.CallTool("mt_algos_create", new
        {
            profile = "no_such_profile",
            algo_type = "VECTOR",
            preset_name = "VG",
            confirm = true,
        });

        // Reaches the command (which then fails for the missing connection),
        // i.e. it is not an argument-validation RPC error.
        resp.IsRpcError.Should().BeFalse();
        (resp.Text ?? "").Should().Contain("no_such_profile");
    }
}
