using FluentAssertions;
using MTTextClient.Tests.Infrastructure;
using Xunit;

namespace MTTextClient.Tests.Static;

/// <summary>
/// F1a — internal tools must pass the same required-argument schema check as
/// CLI tools before any handler runs.
///
/// The overnight sweep called these five tools with a required field omitted and
/// got a success envelope whose body was <c>{"error":"&lt;field&gt; is required"}</c>
/// (<c>isError:false</c>). CLI tools answer <c>-32602 Missing required argument</c>
/// for the same malformed call. Each theory case below pins the CLI envelope for
/// one internal tool.
/// </summary>
[Collection(McpCollection.Name)]
[Trait("Category", TraitCategories.Static)]
public sealed class InternalToolRequiredArgumentTests
{
    private readonly McpFixture _mcp;

    public InternalToolRequiredArgumentTests(McpFixture mcp) => _mcp = mcp;

    /// <summary>The five internal tools the sweep proved, plus the config import
    /// whose schema now matches its handler, and the first required field each
    /// registry schema lists.</summary>
    public static readonly (string Tool, string Field)[] Cases =
    {
        ("mt_vault_get_profile", "name"),
        ("mt_algos_profiling", "symbol"),
        ("mt_algos_group_by_name", "name"),
        ("mt_reports_status", "request_id"),
        ("mt_alerts_save", "name"),
        ("mt_config_import_algos", "path"),
    };

    [Theory]
    [MemberData(nameof(MissingRequiredCases))]
    public async Task Internal_tool_with_missing_required_argument_answers_minus_32602(
        string toolName, string field)
    {
        var resp = await _mcp.CallTool(toolName, new { });

        resp.IsRpcError.Should().BeTrue(
            because: $"{toolName} is dispatched internally; an omitted required field must still be a " +
                     "JSON-RPC -32602, not a success envelope carrying an error body");
        resp.Envelope.GetProperty("code").GetInt32().Should().Be(-32602);
        resp.Envelope.GetProperty("message").GetString().Should()
            .Contain($"Missing required argument: {field}",
                because: "the message must name the missing field, same as the CLI-tool envelope");
    }

    public static IEnumerable<object[]> MissingRequiredCases() =>
        Cases.Select(c => new object[] { c.Tool, c.Field });
}
