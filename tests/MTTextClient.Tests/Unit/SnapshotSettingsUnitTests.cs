using FluentAssertions;
using MTTextClient.Core;
using MTTextClient.Tests.Infrastructure;
using Newtonsoft.Json.Linq;
using Xunit;

namespace MTTextClient.Tests.Unit;

/// <summary>
/// Regression guard: <c>mt_config_snapshot</c> writes the settings block as
/// the array that <c>settings get</c> returns (<c>[{Key,Value}, …]</c>), while
/// the restore path used to accept only an object. A snapshot written by the
/// tool itself therefore could not be previewed, let alone restored. Both
/// shapes must normalise to key/value pairs and a malformed block must be
/// rejected with a reason.
/// </summary>
[Trait("Category", TraitCategories.Unit)]
public sealed class SnapshotSettingsUnitTests
{
    [Fact]
    public void List_shape_is_the_one_settings_get_returns()
    {
        var snapshot = JObject.Parse("""
        {
          "profile": "test01",
          "settings": [
            {"Key": "Core.A", "Value": "1"},
            {"Key": "Core.B", "Value": "two"},
            {"Key": "Core.C", "Value": 3.5}
          ]
        }
        """);

        bool ok = SnapshotSettings.TryRead(snapshot, out var entries, out string error, out string shape);

        ok.Should().BeTrue(because: error);
        shape.Should().Be("list");
        entries.Should().HaveCount(3);
        entries[0].Key.Should().Be("Core.A");
        entries[0].Value.Should().Be("1");
        entries[2].Value.Should().Be("3.5", because: "numeric values are rendered as settings text");
    }

    [Fact]
    public void Object_shape_is_accepted_with_the_same_result()
    {
        var snapshot = JObject.Parse("""{ "settings": { "Core.A": "1", "Core.B": "two" } }""");

        bool ok = SnapshotSettings.TryRead(snapshot, out var entries, out string error, out string shape);

        ok.Should().BeTrue(because: error);
        shape.Should().Be("object");
        entries.Should().HaveCount(2);
        entries[1].Should().Be(new System.Collections.Generic.KeyValuePair<string, string>("Core.B", "two"));
    }

    [Fact]
    public void Lowercase_key_value_names_are_tolerated()
    {
        var snapshot = JObject.Parse("""{ "settings": [ {"key": "Core.A", "value": "1"} ] }""");

        SnapshotSettings.TryRead(snapshot, out var entries, out string error, out _).Should().BeTrue(because: error);
        entries.Should().ContainSingle().Which.Key.Should().Be("Core.A");
    }

    [Fact]
    public void Duplicate_keys_are_rejected()
    {
        var snapshot = JObject.Parse("""
        { "settings": [ {"Key": "Core.A", "Value": "1"}, {"Key": "Core.A", "Value": "2"} ] }
        """);

        bool ok = SnapshotSettings.TryRead(snapshot, out var entries, out string error, out _);

        ok.Should().BeFalse(because: "two values for one key cannot both be applied");
        entries.Should().BeEmpty();
        error.Should().Contain("duplicate key 'Core.A'");
    }

    [Theory]
    [InlineData("""{ "profile": "x" }""", "no settings block")]
    [InlineData("""{ "settings": null }""", "no settings block")]
    [InlineData("""{ "settings": "not-a-block" }""", "must be an object or a Key/Value list")]
    [InlineData("""{ "settings": 42 }""", "must be an object or a Key/Value list")]
    [InlineData("""{ "settings": [ {"Value": "1"} ] }""", "has no Key")]
    [InlineData("""{ "settings": [ "Core.A=1" ] }""", "is not an object with Key/Value")]
    public void Malformed_settings_blocks_are_rejected_with_a_reason(string json, string expected)
    {
        bool ok = SnapshotSettings.TryRead(JObject.Parse(json), out var entries, out string error, out _);

        ok.Should().BeFalse();
        entries.Should().BeEmpty();
        error.Should().Contain(expected);
    }
}
