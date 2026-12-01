using System.IO;
using System.Text.RegularExpressions;
using FluentAssertions;
using MTTextClient.Core;
using MTTextClient.Tests.Infrastructure;
using Xunit;

namespace MTTextClient.Tests.Static;

/// <summary>
/// O1 — the ConfirmGate must run before the event handler.
///
/// <c>HandleToolCall</c> used to call <c>HandleEventTool</c> first and the gate
/// second, so any tool routed through the event handler skipped the gate. The
/// two event tools today (<c>mt_events_poll</c>, <c>mt_events_status</c>) are
/// read-only, so moving the gate changes no live answer — but the ordering is
/// the invariant that keeps it that way.
/// </summary>
[Collection(McpCollection.Name)]
[Trait("Category", TraitCategories.Static)]
public sealed class ConfirmGateOrderTests
{
    private static readonly Regex SwitchArm =
        new("\"(mt_[a-z0-9_]+)\"\\s*=>", RegexOptions.Compiled);

    private readonly McpFixture _mcp;

    public ConfirmGateOrderTests(McpFixture mcp) => _mcp = mcp;

    [Fact]
    public void ConfirmGate_runs_before_event_and_internal_dispatch()
    {
        string source = File.ReadAllText(Path.Combine(RepoPaths.Root, "MCP", "McpServer.cs"));

        int callStart = source.IndexOf("private JObject HandleToolCall(", StringComparison.Ordinal);
        callStart.Should().BeGreaterThan(-1, because: "HandleToolCall must exist in MCP/McpServer.cs");

        int gate = source.IndexOf("ConfirmGate.RejectIfMissing(toolName, arguments)",
            callStart, StringComparison.Ordinal);
        int eventDispatch = source.IndexOf("HandleEventTool(toolName, arguments)",
            callStart, StringComparison.Ordinal);
        int internalDispatch = source.IndexOf("HandleInternalTool(toolName, arguments)",
            callStart, StringComparison.Ordinal);

        gate.Should().BeGreaterThan(-1, because: "HandleToolCall must call ConfirmGate.RejectIfMissing");
        eventDispatch.Should().BeGreaterThan(-1, because: "HandleToolCall must call HandleEventTool");
        internalDispatch.Should().BeGreaterThan(-1, because: "HandleToolCall must call HandleInternalTool");

        gate.Should().BeLessThan(eventDispatch,
            because: "O1: a tool routed through HandleEventTool must meet the gate first");
        gate.Should().BeLessThan(internalDispatch,
            because: "destructive internal tools must surface the gate's -32602, not an inner body");
    }

    [Fact]
    public void Required_argument_validation_runs_before_event_and_internal_dispatch()
    {
        string source = File.ReadAllText(Path.Combine(RepoPaths.Root, "MCP", "McpServer.cs"));

        int callStart = source.IndexOf("private JObject HandleToolCall(", StringComparison.Ordinal);
        callStart.Should().BeGreaterThan(-1);

        int validate = source.IndexOf("ValidateRequiredArguments(toolName, arguments)",
            callStart, StringComparison.Ordinal);
        int eventDispatch = source.IndexOf("HandleEventTool(toolName, arguments)",
            callStart, StringComparison.Ordinal);
        int internalDispatch = source.IndexOf("HandleInternalTool(toolName, arguments)",
            callStart, StringComparison.Ordinal);

        validate.Should().BeGreaterThan(-1);
        validate.Should().BeLessThan(eventDispatch,
            because: "F1a: validation is a dispatch-boundary rule, not an internal-tool rule; " +
                     "an event tool added later must not skip it");
        validate.Should().BeLessThan(internalDispatch,
            because: "internal tools must meet validation before their handler runs");
    }

    [Fact]
    public void No_event_handled_tool_is_registry_confirm_gated()
    {
        string source = File.ReadAllText(Path.Combine(RepoPaths.Root, "MCP", "McpServer.cs"));
        var eventNames = SwitchArmNames(source, "private JObject? HandleEventTool(");

        eventNames.Should().NotBeEmpty("the event switch must be discoverable in MCP/McpServer.cs");

        foreach (string name in eventNames)
        {
            ConfirmGate.IsConfirmRequired(name).Should().BeFalse(
                because: $"{name} is a read-only event tool; gating it would make the gate ordering " +
                         "load-bearing in a way the two current event tools do not need");
            _mcp.ToolNames.Should().Contain(name,
                because: "a name handled by HandleEventTool must be advertised in tools/list");
        }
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
