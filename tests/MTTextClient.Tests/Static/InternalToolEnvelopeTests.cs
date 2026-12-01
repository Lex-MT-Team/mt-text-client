using System.Reflection;
using FluentAssertions;
using MTTextClient.MCP;
using MTTextClient.Tests.Infrastructure;
using Newtonsoft.Json.Linq;
using Xunit;

namespace MTTextClient.Tests.Static;

/// <summary>
/// F1a/F1b — the MCP envelope for every internal tool is derived from one
/// rule: a non-null, non-empty TOP-LEVEL <c>error</c> means <c>isError:true</c>.
///
/// The previous code used a three-name allowlist
/// (<c>mt_config_restore/snapshot/import_algos</c>), so
/// <c>mt_alerts_save/delete/set_running</c> write refusals and every other
/// internal error body answered <c>isError:false</c>. Nested
/// <c>error</c>/<c>error_message</c> fields must stay data.
/// </summary>
[Collection(McpCollection.Name)]
[Trait("Category", TraitCategories.Static)]
public sealed class InternalToolEnvelopeTests
{
    private readonly McpFixture _mcp;

    public InternalToolEnvelopeTests(McpFixture mcp) => _mcp = mcp;

    private static JObject Envelope(JObject body)
    {
        MethodInfo? build = typeof(McpServer).GetMethod(
            "BuildInternalToolEnvelope", BindingFlags.NonPublic | BindingFlags.Static);
        build.Should().NotBeNull(
            because: "the top-level-error rule must live in BuildInternalToolEnvelope; " +
                     "the old allowlist is gone");
        return (JObject)build!.Invoke(null, new object[] { body })!;
    }

    [Fact]
    public void Top_level_error_is_isError_and_carries_the_refusal_code()
    {
        // Shape of an mt_alerts_save/delete/set_running write refusal: the
        // top-level `error` IS the refusal code and there is no `code` field.
        var body = new JObject
        {
            ["success"] = false,
            ["outcome"] = "unconfirmed",
            ["error"] = "unconfirmed",
            ["message"] = "",
        };

        JObject env = Envelope(body);

        env["isError"]!.Value<bool>().Should().BeTrue(
            because: "a write refusal is a failure even when the body also carries success/outcome fields");
        env["code"]!.ToString().Should().Be("unconfirmed");
    }

    [Fact]
    public void Body_code_wins_over_the_error_text_in_the_envelope()
    {
        var body = new JObject
        {
            ["error"] = "invalid_snapshot: path is required",
            ["code"] = "invalid_snapshot",
        };

        JObject env = Envelope(body);

        env["isError"]!.Value<bool>().Should().BeTrue();
        env["code"]!.ToString().Should().Be("invalid_snapshot",
            because: "the structured code field is the caller-facing code when the body declares one");
    }

    [Fact]
    public void Null_error_is_not_an_error()
    {
        var body = new JObject { ["success"] = true, ["error"] = null };

        Envelope(body)["isError"]!.Value<bool>().Should().BeFalse(
            because: "mt_alerts_* emit \"error\": null on the accepted path");
    }

    [Fact]
    public void Empty_error_is_not_an_error()
    {
        var body = new JObject { ["success"] = true, ["error"] = "" };

        Envelope(body)["isError"]!.Value<bool>().Should().BeFalse();
    }

    [Fact]
    public void Absent_error_is_not_an_error()
    {
        var body = new JObject { ["status"] = "ok", ["count"] = 3 };

        JObject env = Envelope(body);

        env["isError"]!.Value<bool>().Should().BeFalse();
        env.ContainsKey("code").Should().BeFalse();
    }

    [Fact]
    public void Nested_error_message_is_data_not_an_envelope_error()
    {
        // mt_reports_status exposes a past request's error_message at top level
        // (and some tools nest an `error` object). Neither may flip isError.
        var body = new JObject
        {
            ["status"] = "completed",
            ["request_id"] = "req-1",
            ["error_message"] = "unknown exchange",
            ["row"] = new JObject { ["error"] = "nested failure" },
        };

        JObject env = Envelope(body);

        env["isError"]!.Value<bool>().Should().BeFalse(
            because: "only the top-level `error` field is the envelope failure marker");
        env.ContainsKey("code").Should().BeFalse();
    }

    [Fact]
    public void Prefixed_error_uses_its_leading_token_as_the_code()
    {
        var body = new JObject { ["error"] = "no_connection: profile 'lex' is not connected" };

        JObject env = Envelope(body);

        env["isError"]!.Value<bool>().Should().BeTrue();
        env["code"]!.ToString().Should().Be("no_connection",
            because: "the leading identifier before the colon is the stable code; the sentence is the detail");
    }

    [Theory]
    [InlineData("No active connection")]
    [InlineData("Failed to get settings: Not connected. Use 'connect <profile>' first.")]
    [InlineData("Vault HTTP 500: backend exploded")]
    public void Free_text_errors_omit_the_envelope_code(string errorText)
    {
        JObject env = Envelope(new JObject { ["error"] = errorText });

        env["isError"]!.Value<bool>().Should().BeTrue(
            because: "the top-level error is still a failure");
        env.ContainsKey("code").Should().BeFalse(
            because: "a code with whitespace or capitals is not a stable token a caller can branch on");
    }

    [Fact]
    public void Every_derived_envelope_code_is_a_stable_token()
    {
        var bodies = new[]
        {
            new JObject { ["error"] = "unconfirmed" },
            new JObject { ["error"] = "no_connection: profile 'x' is not connected" },
            new JObject { ["error"] = "invalid_date: yesterday" },
            new JObject { ["error"] = "not_implemented" },
            new JObject { ["error"] = "Some free text without an identifier prefix" },
        };

        foreach (JObject body in bodies)
        {
            JObject env = Envelope(body);
            if (!env.ContainsKey("code")) continue;
            string code = env["code"]!.ToString();
            code.Should().MatchRegex("^[a-z][a-z0-9_]*$",
                because: $"'{code}' must be a token callers can switch on");
        }
    }

    [Fact]
    public async Task Internal_tool_error_body_is_wired_to_isError_at_the_boundary()
    {
        // Real dispatch path: mt_alerts_save with syntactically valid args but
        // an unresolvable profile returns a top-level no_connection error.
        var resp = await _mcp.CallTool("mt_alerts_save", new
        {
            name = "envelope-regression",
            symbol = "BTCUSDT",
            market_type = "FUTURES",
            condition_type = "CROSSING",
            ref_price = 1.0,
            profile = "__no_such_profile__",
        }, TimeSpan.FromSeconds(60));

        resp.IsRpcError.Should().BeFalse();
        resp.IsToolError.Should().BeTrue(
            because: "the body's top-level error must surface as isError at the MCP boundary");
        resp.Text.Should().Contain("no_connection");
        resp.Envelope.GetProperty("code").GetString().Should().Be("no_connection",
            because: "the envelope code is the stable prefix, not the whole sentence");
    }

    [Fact]
    public async Task Internal_tool_without_error_stays_a_success_envelope()
    {
        var resp = await _mcp.CallTool("mt_metrics_get", new { });

        resp.IsToolError.Should().BeFalse(
            because: "a body with no top-level error is a success even for an internal tool");
        resp.Envelope.TryGetProperty("code", out _).Should().BeFalse();
    }
}
