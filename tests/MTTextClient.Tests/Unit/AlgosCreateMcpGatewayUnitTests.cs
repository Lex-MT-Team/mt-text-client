using System.Reflection;
using FluentAssertions;
using MTTextClient.Commands;
using MTTextClient.Core;
using MTTextClient.MCP;
using MTTextClient.Tests.Infrastructure;
using Newtonsoft.Json.Linq;
using Xunit;

namespace MTTextClient.Tests.Unit;

/// <summary>
/// mt_algos_create through the real in-process MCP request path
/// (JSON-RPC line → gateway validation → MapToolToCommand →
/// <see cref="CommandRegistry.Dispatch"/> → the real REPL parser), with the
/// "algos" command replaced by a recorder. The recorder proves two things a
/// subprocess test cannot: a rejected call reaches no command at all (zero
/// dispatch, so no row can be created), and an accepted call arrives as
/// exactly the expected argument tokens after REPL parsing.
/// </summary>
[Trait("Category", TraitCategories.Unit)]
public sealed class AlgosCreateMcpGatewayUnitTests : IDisposable
{
    private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;

    private readonly McpServer _server = new();
    private readonly RecordingAlgosCommand _algos = new();

    public AlgosCreateMcpGatewayUnitTests()
    {
        var registry = (CommandRegistry)typeof(McpServer).GetField("_registry", Private)!.GetValue(_server)!;
        registry.Register(_algos); // replaces the real "algos" command
    }

    public void Dispose()
        => ((ConnectionManager)typeof(McpServer).GetField("_manager", Private)!.GetValue(_server)!).Dispose();

    private JObject Call(JObject arguments)
    {
        var request = new JObject
        {
            ["jsonrpc"] = "2.0",
            ["id"] = 1,
            ["method"] = "tools/call",
            ["params"] = new JObject { ["name"] = "mt_algos_create", ["arguments"] = arguments },
        };
        MethodInfo dispatchLine = typeof(McpServer).GetMethod("DispatchLine", Private)!;
        return (JObject)dispatchLine.Invoke(_server, new object[] { request.ToString(Newtonsoft.Json.Formatting.None) })!;
    }

    private static JObject Args(params (string Key, JToken Value)[] extra)
    {
        var args = new JObject { ["profile"] = "p1", ["algo_type"] = "VECTOR", ["confirm"] = true };
        foreach (var (key, value) in extra) args[key] = value;
        return args;
    }

    private void ShouldBeRejectedWithoutDispatch(JObject response, string mustMention)
    {
        response["error"].Should().NotBeNull(response.ToString());
        response["error"]!["code"]!.Value<int>().Should().Be(-32602);
        response["error"]!["message"]!.Value<string>().Should().Contain(mustMention);
        _algos.Calls.Should().BeEmpty("a rejected mt_algos_create must not reach the algos command");
    }

    // ── 1. new_name flag injection ───────────────────────────────────────

    [Theory]
    [InlineData("--no-dry-run")]
    [InlineData("--force")]
    [InlineData("--NO-DRY-RUN")]
    [InlineData("-x")]
    [InlineData("  --no-dry-run")]
    [InlineData("\"--no-dry-run\"")]        // quotes are stripped, leaving the flag
    [InlineData("Vector --no-dry-run")]     // embedded "--"
    [InlineData("a--b")]
    public void Flag_shaped_new_name_is_rejected_and_never_dispatched(string newName)
    {
        JObject response = Call(Args(("new_name", newName)));

        ShouldBeRejectedWithoutDispatch(response, "new_name");
    }

    [Theory]
    [InlineData("///")]
    [InlineData("\"\"")]
    [InlineData("   ")]
    public void New_name_that_sanitizes_to_nothing_is_rejected_not_replaced_by_the_default(string newName)
    {
        JObject response = Call(Args(("preset_name", "VA"), ("new_name", newName)));

        ShouldBeRejectedWithoutDispatch(response, "new_name");
    }

    [Fact]
    public void New_name_with_a_single_inner_hyphen_is_accepted()
    {
        JObject response = Call(Args(("new_name", "BTC-5m")));

        response["error"].Should().BeNull(response.ToString());
        _algos.Calls.Should().ContainSingle()
            .Which.Should().ContainInOrder("--new-name", "BTC-5m");
    }

    // ── 2. preset_name ───────────────────────────────────────────────────

    [Theory]
    [InlineData("VECTR")]
    [InlineData("UNKNOWN")]
    [InlineData("")]
    public void Unknown_algo_type_is_rejected_and_never_dispatched(string algoType)
    {
        JObject response = Call(Args(("algo_type", algoType)));

        ShouldBeRejectedWithoutDispatch(response, "algo_type");
    }

    [Fact]
    public void Padded_algo_type_is_trimmed_and_forwarded()
    {
        JObject response = Call(Args(("algo_type", " VECTOR ")));

        response["error"].Should().BeNull(response.ToString());
        _algos.Calls.Should().ContainSingle()
            .Which.Should().ContainInOrder("--algo-type", "VECTOR");
    }

    [Theory]
    [InlineData("Vector Group")]
    [InlineData(" VG")]
    [InlineData("VG\t")]
    public void Preset_name_with_whitespace_is_rejected_and_never_dispatched(string preset)
    {
        JObject response = Call(Args(("preset_name", preset)));

        ShouldBeRejectedWithoutDispatch(response, "whitespace");
    }

    [Theory]
    [InlineData("--no-dry-run")]
    [InlineData("V-G")]
    [InlineData("")]
    public void Preset_name_that_is_not_a_signature_code_is_rejected(string preset)
    {
        JObject response = Call(Args(("preset_name", preset)));

        ShouldBeRejectedWithoutDispatch(response, "preset_name");
    }

    [Fact]
    public void Signature_code_preset_name_is_forwarded_as_signature()
    {
        JObject response = Call(Args(("preset_name", "VG")));

        response["error"].Should().BeNull(response.ToString());
        _algos.Calls.Should().ContainSingle()
            .Which.Should().ContainInOrder("--signature", "VG");
    }

    // ── 3. source_algo_id ────────────────────────────────────────────────

    [Theory]
    [InlineData("abc")]
    [InlineData("12x")]
    [InlineData("0")]
    [InlineData("-5")]
    [InlineData("+5")]
    [InlineData(" 5")]
    [InlineData("")]
    [InlineData("99999999999999999999")]    // overflows long
    public void Invalid_source_algo_id_is_rejected_instead_of_falling_back(string sourceId)
    {
        JObject response = Call(Args(("source_algo_id", sourceId)));

        ShouldBeRejectedWithoutDispatch(response, "source_algo_id");
    }

    [Fact]
    public void Positive_source_algo_id_is_forwarded()
    {
        JObject response = Call(Args(("source_algo_id", "42")));

        response["error"].Should().BeNull(response.ToString());
        _algos.Calls.Should().ContainSingle()
            .Which.Should().ContainInOrder("--source-id", "42");
    }

    // ── 4. parser round-trip ─────────────────────────────────────────────

    [Fact]
    public void Spaced_new_name_survives_the_real_REPL_parser_as_one_token()
    {
        JObject response = Call(Args(
            ("preset_name", "VG"),
            ("new_name", "Vector  BTC \"5m\""),
            ("force", true)));

        response["error"].Should().BeNull(response.ToString());
        _algos.Calls.Should().ContainSingle().Which.Should().Equal(
            "create",
            "--algo-type", "VECTOR",
            "--signature", "VG",
            "--new-name", "Vector BTC 5m",
            "--force",
            "@p1",
            "--confirm");
    }

    /// <summary>Stands in for the real "algos" command and records the
    /// argument vector the REPL parser produced.</summary>
    private sealed class RecordingAlgosCommand : ICommand
    {
        public List<string[]> Calls { get; } = new();
        public string Name => "algos";
        public string Description => "recorder";
        public string Usage => "algos";

        public CommandResult Execute(string[] args)
        {
            Calls.Add(args);
            return CommandResult.Ok("recorded");
        }
    }
}
