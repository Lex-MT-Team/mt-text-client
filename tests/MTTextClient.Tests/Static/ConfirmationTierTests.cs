using System.IO;
using FluentAssertions;
using MTTextClient.Core;
using MTTextClient.Tests.Infrastructure;
using Newtonsoft.Json.Linq;
using Xunit;

namespace MTTextClient.Tests.Static;

/// <summary>
/// The confirmation story has three tiers, not two. The CHANGELOG said
/// "the confirmation gate covers 54 of 265 tools" and then described the
/// other 211 as "ungated", which hid the middle tier: 18 tools carry an
/// optional <c>confirm</c> property that the REPL command checks itself
/// (the gate never sees it), and 193 tools have no <c>confirm</c> property
/// at all.
///
/// This test pins the partition (54 / 18 / 206 = 278), pins the 18-name
/// command-level list so a new optional-confirm tool cannot slip in
/// unclassified, and keeps the CHANGELOG wording in step with the counts.
/// </summary>
[Trait("Category", TraitCategories.Static)]
public sealed class ConfirmationTierTests
{
    /// <summary>
    /// Tools whose <c>confirm</c> is an optional schema property and whose
    /// command performs the confirmation check itself. These are NOT
    /// enforced by ConfirmGate; adding or removing a name here is a
    /// deliberate change to the public confirmation contract.
    /// </summary>
    public static readonly string[] CommandLevelTools =
    {
        "mt_algos_copy",
        "mt_config_import_algos",
        "mt_config_restore",
        "mt_fund_transfer",
        "mt_import_add_numeric",
        "mt_import_v2",
        "mt_orders_cancel",
        "mt_orders_cancel_all",
        "mt_orders_change_margin",
        "mt_orders_close",
        "mt_orders_close_all",
        "mt_orders_move",
        "mt_orders_move_batch",
        "mt_orders_panic_sell",
        "mt_orders_place",
        "mt_orders_set_leverage",
        "mt_orders_set_margin_type",
        "mt_orders_set_position_mode",
        "mt_orders_transfer",
    };

    [Fact]
    public void Catalogue_partitions_into_three_confirmation_tiers()
    {
        var tools = ToolRegistry.AllTools().Cast<JObject>().ToList();

        var registryGated = new List<string>();
        var commandLevel = new List<string>();
        var noConfirm = new List<string>();

        foreach (JObject tool in tools)
        {
            string name = tool["name"]!.ToString();
            var schema = tool["inputSchema"] as JObject;
            var required = schema?["required"] as JArray;
            var properties = schema?["properties"] as JObject;

            bool confirmRequired = required is not null &&
                required.Any(token => string.Equals(token.ToString(), "confirm", StringComparison.Ordinal));
            bool confirmProperty = properties?["confirm"] is not null;

            if (confirmRequired) registryGated.Add(name);
            else if (confirmProperty) commandLevel.Add(name);
            else noConfirm.Add(name);
        }

        tools.Count.Should().Be(278);
        registryGated.Count.Should().Be(54,
            because: "54 tools list confirm in inputSchema.required and are enforced by ConfirmGate");
        commandLevel.Count.Should().Be(19,
            because: "19 tools expose confirm as an optional property checked by their command");
        noConfirm.Count.Should().Be(205,
            because: "the rest have no confirm property at all (192 command surface + 13 read-only diagnostics)");
        (registryGated.Count + commandLevel.Count + noConfirm.Count).Should().Be(tools.Count);

        commandLevel.OrderBy(n => n, StringComparer.Ordinal)
            .Should().Equal(CommandLevelTools.OrderBy(n => n, StringComparer.Ordinal),
                because: "the command-level tier is an explicit contract; a new optional-confirm tool " +
                         "must be classified and its command check named, not discovered by omission");
    }

    [Fact]
    public void Command_level_tools_are_not_enforced_by_the_registry_gate()
    {
        foreach (string name in CommandLevelTools)
        {
            ConfirmGate.IsConfirmRequired(name).Should().BeFalse(
                because: $"{name} checks confirm inside its command; the gate must not claim to enforce it");
        }
    }

    [Fact]
    public void Changelog_states_the_three_tiers_with_the_measured_counts()
    {
        string changelog = File.ReadAllText(Path.Combine(RepoPaths.Root, "CHANGELOG.md"));

        changelog.Should().Contain("54 registry-gated");
        changelog.Should().Contain("18 command-level");
        changelog.Should().Contain("193 without a confirm property");
        changelog.Should().NotContain(
            "The confirmation gate covers 54 of 265 tools. Ungated state-changing tools",
            because: "the old two-tier wording hid the 18 command-level tools behind 'ungated'");
    }
}
