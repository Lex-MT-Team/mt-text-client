using System.Linq;
using FluentAssertions;
using MTShared.Network;
using MTTextClient.Core;
using MTTextClient.MCP;
using MTTextClient.Tests.Infrastructure;
using Newtonsoft.Json.Linq;
using Xunit;

namespace MTTextClient.Tests.Unit;

/// <summary>
/// Type coverage for Vector / Vector Group / Averages / Averages Group (and
/// Shot Detect): every signature resolves to the exact core type name the
/// core's algorithm factory switches on, and the scanner predicate is keyed
/// on signature so single algos stay subject to the symbol+market check.
/// </summary>
[Trait("Category", TraitCategories.Unit)]
public sealed class AlgoTypeNamesTests
{
    [Fact]
    public void VA_resolves_to_Vector()
        => AlgoTypeNames.Resolve("VA").Should().Be("Vector");

    [Fact]
    public void Legacy_VE_still_resolves_to_Vector()
        => AlgoTypeNames.Resolve("VE").Should().Be("Vector");

    [Fact]
    public void VG_resolves_to_Vector_Group()
        => AlgoTypeNames.Resolve("VG").Should().Be("Vector Group");

    [Fact]
    public void AV_resolves_to_Averages()
        => AlgoTypeNames.Resolve("AV").Should().Be("Averages");

    [Fact]
    public void AG_resolves_to_Averages_Group()
        => AlgoTypeNames.Resolve("AG").Should().Be("Averages Group");

    [Fact]
    public void BA_resolves_to_Shot_Detect()
        => AlgoTypeNames.Resolve("BA").Should().Be("Shot Detect");

    [Fact]
    public void BG_resolves_to_Shot_Detect_Group()
        => AlgoTypeNames.Resolve("BG").Should().Be("Shot Detect Group");

    [Fact]
    public void DG_resolves_to_Depth_Shots_Group_and_legacy_DSG_still_does()
    {
        AlgoTypeNames.Resolve("DG").Should().Be("Depth Shots Group");
        AlgoTypeNames.Resolve("DSG").Should().Be("Depth Shots Group");
    }

    [Theory]
    [InlineData("ZZ")]
    [InlineData("")]
    [InlineData(null)]
    public void Unknown_signature_resolves_to_null(string? signature)
        => AlgoTypeNames.Resolve(signature).Should().BeNull();

    [Theory]
    [InlineData("SG")]
    [InlineData("VG")]
    [InlineData("AG")]
    [InlineData("BG")]
    [InlineData("DG")]
    [InlineData("DSG")]
    public void Scanner_predicate_covers_group_signatures(string signature)
        => AlgoTypeNames.IsScannerSignature(signature).Should().BeTrue();

    [Theory]
    [InlineData("SA")]
    [InlineData("VA")]
    [InlineData("AV")]
    [InlineData("BA")]
    [InlineData("DS")]
    [InlineData(null)]
    public void Scanner_predicate_excludes_single_signatures(string? signature)
        => AlgoTypeNames.IsScannerSignature(signature).Should().BeFalse();

    private static AlgorithmData Row(string signature, string name, string? description) => new()
    {
        id = 1,
        signature = signature,
        name = name,
        description = description,
    };

    [Fact]
    public void DisplayName_is_a_non_key_description()
        => AlgoTypeNames.DisplayNameOf(Row("VA", "Vector", "My VA")).Should().Be("My VA");

    [Fact]
    public void DisplayName_of_legacy_row_is_its_non_canonical_name()
        => AlgoTypeNames.DisplayNameOf(Row("VA", "Probe VA", "mt-algo-vector-description-lbl"))
            .Should().Be("Probe VA");

    [Fact]
    public void DisplayName_of_canonical_row_with_label_key_is_null()
        => AlgoTypeNames.DisplayNameOf(Row("VA", "Vector", "mt-algo-vector-description-lbl"))
            .Should().BeNull("a canonical type name is never a user label");

    [Theory]
    [InlineData("mt-algo-vectorgroup-description-lbl", true)]   // real template value
    [InlineData("MT-ALGO-averagesgroup-description-LBL", true)]
    [InlineData("mt-algo-1a2b3c", false)]                       // synthetic, not a -lbl key
    [InlineData("My VA", false)]
    public void Label_key_pattern_matches_only_mt_algo_lbl(string text, bool isKey)
        => AlgoTypeNames.IsLocalizationKey(text).Should().Be(isKey);

    [Fact]
    public void FindByDisplayName_matches_case_insensitively_and_skips_canonical_rows()
    {
        var rows = new[]
        {
            Row("VA", "Vector", "mt-algo-vector-description-lbl"),
            Row("VA", "Probe VA", "mt-algo-vector-description-lbl"),
        };
        AlgoTypeNames.FindByDisplayName(rows, "probe va").Should().BeSameAs(rows[1]);
        AlgoTypeNames.FindByDisplayName(rows, "Vector").Should().BeNull();
    }

    [Fact]
    public void Mcp_create_new_name_keeps_spaces_and_still_strips_punctuation()
    {
        string? cmd = McpServer.MapToolToCommand("mt_algos_create", new JObject
        {
            ["profile"] = "p1",
            ["algo_type"] = "VECTOR",
            ["new_name"] = "Vector  BTC \"5m\"; x",
            ["confirm"] = false,
        });

        cmd.Should().Contain("--new-name \"Vector BTC 5m x\"");
    }

    [Fact]
    public void Mcp_create_rejects_unknown_signature_argument_and_points_to_preset_name()
    {
        string? error = McpServer.ValidateAlgosCreateArguments(new JObject
        {
            ["profile"] = "p1",
            ["algo_type"] = "VECTOR",
            ["signature"] = "VG",
        });

        error.Should().NotBeNull();
        error.Should().Contain("'signature'").And.Contain("preset_name").And.Contain("Accepted arguments");
    }

    [Fact]
    public void Mcp_create_accepted_arguments_match_registry_schema()
    {
        JObject tool = ToolRegistry.AllTools().Single(t => t["name"]?.Value<string>() == "mt_algos_create");
        var schemaProps = ((JObject)tool["inputSchema"]!["properties"]!).Properties().Select(p => p.Name);

        McpServer.AlgosCreateAcceptedArguments.Should().BeEquivalentTo(schemaProps);
        // Every schema argument, each with a well-formed value, passes the
        // gateway (values are validated too, so a placeholder "x" would not).
        var valid = new Dictionary<string, JToken>
        {
            ["profile"] = "p1", ["algo_type"] = "VECTOR", ["preset_name"] = "VG",
            ["source_algo_id"] = "42", ["new_name"] = "Vector BTC 5m", ["overrides_json"] = "{}",
            ["force"] = true, ["no_dry_run"] = false, ["confirm"] = true,
        };
        valid.Keys.Should().BeEquivalentTo(schemaProps);
        McpServer.ValidateAlgosCreateArguments(
            new JObject(valid.Select(kv => new JProperty(kv.Key, kv.Value)))).Should().BeNull();
    }
}
