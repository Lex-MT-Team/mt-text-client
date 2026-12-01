using System.Linq;
using FluentAssertions;
using MTTextClient.Core;
using MTTextClient.Tests.Infrastructure;
using Xunit;

namespace MTTextClient.Tests.Static;

/// <summary>
/// Alert choices are advertised in the schema while the inputs the
/// handler accepts stay the same.
/// </summary>
[Trait("Category", TraitCategories.Static)]
public sealed class AlertsSchemaUnitTests
{
    private static Newtonsoft.Json.Linq.JObject SaveTool()
        => ToolRegistry.AllTools().Single(t => t["name"]!.ToString() == "mt_alerts_save");

    private static string[] Choices(string prop)
    {
        Newtonsoft.Json.Linq.JObject schema = (Newtonsoft.Json.Linq.JObject)SaveTool()["inputSchema"]!;
        Newtonsoft.Json.Linq.JObject? p = schema["properties"]?[prop] as Newtonsoft.Json.Linq.JObject;
        return (p?["enum"] as Newtonsoft.Json.Linq.JArray)?.Select(x => x.ToString()).ToArray() ?? System.Array.Empty<string>();
    }

    [Fact]
    public void Market_type_advertises_both_venues()
        => Choices("market_type").Should().BeEquivalentTo("FUTURES", "SPOT");

    [Fact]
    public void Condition_type_advertises_the_three_conditions()
        => Choices("condition_type").Should().BeEquivalentTo("CROSSING", "PERCENTAGE_CHANGE", "VALUE_CHANGE");

    [Fact]
    public void Direction_and_repeat_advertise_their_choices()
    {
        Choices("direction").Should().BeEquivalentTo("BOTH", "UP", "DOWN");
        Choices("repeat_type").Should().BeEquivalentTo("ONLY_ONCE", "EVERY_TIME");
    }

    [Fact]
    public void The_fields_the_handler_reads_are_still_required()
    {
        Newtonsoft.Json.Linq.JObject schema = (Newtonsoft.Json.Linq.JObject)SaveTool()["inputSchema"]!;
        string[] required = schema["required"]!.Select(x => x.ToString()).ToArray();
        required.Should().Contain(new[] { "name", "symbol", "market_type", "condition_type", "ref_price" });
    }
}
