using System.IO;
using System.Text.RegularExpressions;
using FluentAssertions;
using MTTextClient.Core;
using MTTextClient.MCP;
using MTTextClient.Tests.Infrastructure;
using Xunit;

namespace MTTextClient.Tests.Static;

/// <summary>
/// Dispatch coverage — every name advertised by <c>tools/list</c> must have a dispatch path:
/// an arm in <see cref="McpServer.MapToolToCommand"/>, <c>HandleInternalTool</c>
/// or <c>HandleEventTool</c>.
///
/// The source switch arms are the authority, not a probe call: several
/// builders legitimately return <c>null</c> for incomplete arguments (for example,
/// mt_algos_batch_start without all_servers, mt_fleet_batch_connect with an
/// empty profiles array), and that null is a refusal, not a missing path.
///
/// Before this change <c>mt_watchdog_status</c> answered <c>-32602 Unknown
/// tool</c> and <c>mt_watchdog_token_update</c> only ever reached the confirm
/// gate: neither name appeared in any of the three switches. The fix
/// implements the stub option: both stay in the catalogue (278 tools; 265
/// command-surface + 13 diagnostics; 54 gated) and answer <c>isError:true, code:not_implemented</c>.
/// </summary>
[Collection(McpCollection.Name)]
[Trait("Category", TraitCategories.Static)]
public sealed class ToolDispatchPathTests
{
    private static readonly Regex SwitchArm =
        new("\"(mt_[a-z0-9_]+)\"\\s*=>", RegexOptions.Compiled);

    private readonly McpFixture _mcp;

    public ToolDispatchPathTests(McpFixture mcp) => _mcp = mcp;

    [Fact]
    public void Every_listed_tool_has_a_dispatch_path()
    {
        string source = File.ReadAllText(Path.Combine(RepoPaths.Root, "MCP", "McpServer.cs"));
        var mappedNames = SwitchArmNames(source, "public static string? MapToolToCommand(");
        var internalNames = SwitchArmNames(source, "private JObject? HandleInternalTool(");
        var eventNames = SwitchArmNames(source, "private JObject? HandleEventTool(");

        mappedNames.Should().NotBeEmpty("the REPL mapping switch must be discoverable in MCP/McpServer.cs");
        internalNames.Should().NotBeEmpty("the internal switch must be discoverable in MCP/McpServer.cs");
        eventNames.Should().NotBeEmpty("the event switch must be discoverable in MCP/McpServer.cs");

        var orphans = _mcp.ToolNames
            .Where(name => !mappedNames.Contains(name) &&
                           !internalNames.Contains(name) &&
                           !eventNames.Contains(name))
            .OrderBy(name => name, StringComparer.Ordinal)
            .ToList();

        orphans.Should().BeEmpty(
            because: "every advertised tool must reach MapToolToCommand, HandleInternalTool or " +
                     "HandleEventTool; a name with none of the three answers 'Unknown tool' at every " +
                     "confirm level. Orphans: " + string.Join(", ", orphans));
    }

    [Fact]
    public async Task Watchdog_status_answers_not_implemented_instead_of_unknown_tool()
    {
        var resp = await _mcp.CallTool("mt_watchdog_status", new { });

        resp.IsRpcError.Should().BeFalse(
            because: "the placeholder must be dispatched, not fall through to 'Unknown tool'");
        resp.IsToolError.Should().BeTrue();
        resp.Envelope.GetProperty("code").GetString().Should().Be("not_implemented");
        resp.Text.Should().Contain("docs/watchdog-integration.md");
    }

    [Fact]
    public void Stub_option_keeps_both_watchdog_tools_advertised()
    {
        // Pins the stub option: stub, not removal.
        _mcp.ToolNames.Count.Should().Be(278,
            because: "the stub option keeps the advertised catalogue at 278 tools (265 + 13 diagnostics)");
        _mcp.ToolNames.Should().Contain(new[] { "mt_watchdog_status", "mt_watchdog_token_update" });
        ConfirmGate.IsConfirmRequired("mt_watchdog_status").Should().BeFalse(
            because: "status is read-only and has no confirm property");
        ConfirmGate.IsConfirmRequired("mt_watchdog_token_update").Should().BeTrue(
            because: "token rotation stays behind the registry gate");
    }

    [Fact]
    public async Task Watchdog_token_update_is_still_refused_without_confirm()
    {
        // We never pass confirm=true anywhere in this suite. The dispatch-path
        // test above proves the handler arm exists; this one proves the gate
        // still runs before it.
        var resp = await _mcp.CallTool("mt_watchdog_token_update", new { token = "probe" });

        resp.IsRpcError.Should().BeTrue();
        resp.Envelope.GetProperty("code").GetInt32().Should().Be(-32602);
        resp.Envelope.GetProperty("message").GetString().Should().Contain("requires confirm=true",
            because: "the gate keeps precedence over required-argument validation");
    }

    private static HashSet<string> SwitchArmNames(string source, string signature)
    {
        int start = source.IndexOf(signature, StringComparison.Ordinal);
        start.Should().BeGreaterThan(-1, because: $"the switch signature '{signature}' must exist");
        int end = source.IndexOf("_ => null", start, StringComparison.Ordinal);
        end.Should().BeGreaterThan(start, because: "the switch must end with its fallback arm");

        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (Match match in SwitchArm.Matches(source[start..end]))
            names.Add(match.Groups[1].Value);
        return names;
    }
}
