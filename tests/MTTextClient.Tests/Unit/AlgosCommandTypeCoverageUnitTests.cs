using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using FluentAssertions;
using MTShared;
using MTShared.Network;
using MTShared.Types;
using MTTextClient.Commands;
using MTTextClient.Core;
using MTTextClient.Tests.Infrastructure;
using Newtonsoft.Json.Linq;
using Xunit;

namespace MTTextClient.Tests.Unit;

/// <summary>
/// Handler-level coverage for the VA/VG/AV/AG/BA type-coverage patch, driven
/// through the real <see cref="AlgosCommand"/> against a connection that is
/// marked connected but has no live core. <c>algos verify</c> reads only the
/// local store, and <c>algos create</c> without --no-dry-run sends nothing, so
/// neither needs a bench.
/// </summary>
[Trait("Category", TraitCategories.Unit)]
public sealed class AlgosCommandTypeCoverageUnitTests
{
    private const string LabelKey = "mt-algo-vector-description-lbl";

    // ── EvaluateVerification through `algos verify` ─────────────────────

    public enum Resolution { MissingSymbol, MissingMarket, Resolved }

    [Theory]
    // singles: both fields must resolve
    [InlineData("VA", AlgorithmGroupType.VECTOR, Resolution.MissingSymbol, "RUNNING_UNCONFIRMED")]
    [InlineData("VA", AlgorithmGroupType.VECTOR, Resolution.MissingMarket, "RUNNING_UNCONFIRMED")]
    [InlineData("VA", AlgorithmGroupType.VECTOR, Resolution.Resolved, "VERIFIED")]
    [InlineData("AV", AlgorithmGroupType.AVERAGES, Resolution.MissingSymbol, "RUNNING_UNCONFIRMED")]
    [InlineData("AV", AlgorithmGroupType.AVERAGES, Resolution.MissingMarket, "RUNNING_UNCONFIRMED")]
    [InlineData("AV", AlgorithmGroupType.AVERAGES, Resolution.Resolved, "VERIFIED")]
    [InlineData("BA", AlgorithmGroupType.SHOT_DETECT, Resolution.MissingSymbol, "RUNNING_UNCONFIRMED")]
    [InlineData("BA", AlgorithmGroupType.SHOT_DETECT, Resolution.MissingMarket, "RUNNING_UNCONFIRMED")]
    [InlineData("BA", AlgorithmGroupType.SHOT_DETECT, Resolution.Resolved, "VERIFIED")]
    // groups: symbol-less parent row is a scanner, verified either way
    [InlineData("VG", AlgorithmGroupType.VECTOR, Resolution.MissingSymbol, "VERIFIED")]
    [InlineData("VG", AlgorithmGroupType.VECTOR, Resolution.MissingMarket, "VERIFIED")]
    [InlineData("VG", AlgorithmGroupType.VECTOR, Resolution.Resolved, "VERIFIED")]
    [InlineData("AG", AlgorithmGroupType.AVERAGES, Resolution.MissingSymbol, "VERIFIED")]
    [InlineData("AG", AlgorithmGroupType.AVERAGES, Resolution.MissingMarket, "VERIFIED")]
    [InlineData("AG", AlgorithmGroupType.AVERAGES, Resolution.Resolved, "VERIFIED")]
    public void Verify_status_by_signature_and_resolution(
        string signature, AlgorithmGroupType groupType, Resolution resolution, string expectedStatus)
    {
        using Rig rig = new(new AlgorithmData
        {
            id = 11,
            name = AlgoTypeNames.Resolve(signature)!,
            signature = signature,
            groupType = groupType,
            isTradingAlgo = true,
            isRunning = true,
            symbol = resolution == Resolution.MissingSymbol ? "" : "btcusdt",
            marketType = resolution == Resolution.MissingMarket ? (MarketType)0 : MarketType.FUTURES,
        });

        CommandResult result = rig.Run("verify", "11");

        Field(result, "status").Should().Be(expectedStatus);
        result.Success.Should().BeTrue();
    }

    [Theory]
    [InlineData("VA", AlgorithmGroupType.VECTOR, "BUG13_SUSPECTED")]
    [InlineData("AV", AlgorithmGroupType.AVERAGES, "BUG13_SUSPECTED")]
    [InlineData("BA", AlgorithmGroupType.SHOT_DETECT, "BUG13_SUSPECTED")]
    [InlineData("VG", AlgorithmGroupType.VECTOR, "VERIFIED")]
    [InlineData("AG", AlgorithmGroupType.AVERAGES, "VERIFIED")]
    public void Verify_with_symbol_and_market_both_missing(string signature, AlgorithmGroupType groupType, string expectedStatus)
    {
        using Rig rig = new(new AlgorithmData
        {
            id = 12,
            name = AlgoTypeNames.Resolve(signature)!,
            signature = signature,
            groupType = groupType,
            isTradingAlgo = true,
            isRunning = true,
            symbol = "",
            marketType = (MarketType)0,
        });

        CommandResult result = rig.Run("verify", "12");

        Field(result, "status").Should().Be(expectedStatus);
        result.Success.Should().Be(expectedStatus == "VERIFIED");
    }

    // Live 2026-12-04: MTCore leaves symbol/marketType unset on SA rows while they run;
    // the configured values are in argsJson, so verify must read them from there.
    [Theory]
    [InlineData("SA", AlgorithmGroupType.SHOTS, "3")]
    [InlineData("SA", AlgorithmGroupType.SHOTS, "FUTURES")]
    [InlineData("VA", AlgorithmGroupType.VECTOR, "3")]
    public void Verify_reads_symbol_and_market_from_config_when_row_is_blank(
        string signature, AlgorithmGroupType groupType, string marketValue)
    {
        using Rig rig = new(new AlgorithmData
        {
            id = 13,
            name = AlgoTypeNames.Resolve(signature)!,
            signature = signature,
            groupType = groupType,
            isTradingAlgo = true,
            isRunning = true,
            symbol = "",
            marketType = (MarketType)0,
            argsJson = ConfigArgs("avaxusdt", marketValue),
        });

        CommandResult result = rig.Run("verify", "13");

        Field(result, "status").Should().Be("VERIFIED");
        Field(result, "symbol").Should().Be("avaxusdt");
        Field(result, "market").Should().Be("FUTURES");
        result.Success.Should().BeTrue();
        result.Message.Should().Contain("VERIFIED");
    }

    [Theory]
    [InlineData("", "0", "BUG13_SUSPECTED")]
    [InlineData("", "", "BUG13_SUSPECTED")]
    [InlineData("  ", "nonsense", "BUG13_SUSPECTED")]
    [InlineData("", "3", "RUNNING_UNCONFIRMED")]          // only one of the two resolves
    [InlineData("avaxusdt", "0", "RUNNING_UNCONFIRMED")]
    public void Verify_still_flags_bug13_when_config_is_also_blank(string symbolValue, string marketValue, string expectedStatus)
    {
        using Rig rig = new(new AlgorithmData
        {
            id = 14,
            name = AlgoTypeNames.Resolve("SA")!,
            signature = "SA",
            groupType = AlgorithmGroupType.SHOTS,
            isTradingAlgo = true,
            isRunning = true,
            symbol = "",
            marketType = (MarketType)0,
            argsJson = ConfigArgs(symbolValue, marketValue),
        });

        CommandResult result = rig.Run("verify", "14");

        Field(result, "status").Should().Be(expectedStatus);
        result.Success.Should().Be(expectedStatus != "BUG13_SUSPECTED");
    }

    [Theory]
    [InlineData(null, null)]
    [InlineData("", null)]
    [InlineData("0", null)]
    [InlineData("3", MarketType.FUTURES)]
    [InlineData(" futures ", MarketType.FUTURES)]
    [InlineData("999", null)]
    [InlineData("nonsense", null)]
    public void ParseConfigMarketType_handles_numeric_and_named_values(string? raw, MarketType? expected)
    {
        AlgoSymbolMarket.ParseMarketType(raw).Should().Be(expected);
    }

    private static string ConfigArgs(string symbol, string marketType) =>
        "{\"Arguments\":{" +
        "\"symbol\":{\"name\":\"symbol\",\"argumentType\":5,\"value\":\"" + symbol + "\"}," +
        "\"marketType\":{\"name\":\"marketType\",\"argumentType\":2,\"value\":\"" + marketType + "\"}}}";

    // ── CreateAlgo through `algos create` (dry run) ──────────────────────

    private static AlgorithmData Stored(long id, string signature, string name, string? description) => new()
    {
        id = id,
        signature = signature,
        name = name,
        description = description,
        groupType = AlgorithmGroupType.VECTOR,
        isTradingAlgo = true,
        argsJson = ValidArgsJson,
    };

    private const string ValidArgsJson =
        "{\"Arguments\":{\"autoStart\":{\"name\":\"autoStart\",\"argumentType\":1,\"value\":\"OFF\"}}}";

    private static AlgorithmData Row(long id, string signature, AlgorithmGroupType groupType,
                                     string name, string? description = null, string? info = null) => new()
    {
        id = id,
        signature = signature,
        name = name,
        description = description,
        groupType = groupType,
        isTradingAlgo = true,
        argsJson = info == null
            ? ValidArgsJson
            : new JObject
              {
                  ["Arguments"] = new JObject
                  {
                      ["autoStart"] = new JObject { ["name"] = "autoStart", ["argumentType"] = 1, ["value"] = "OFF" },
                      ["info"] = new JObject { ["name"] = "info", ["argumentType"] = 23, ["value"] = info },
                  },
              }.ToString(Newtonsoft.Json.Formatting.None),
    };

    private static AlgorithmData EmptyArgsRow(long id, string signature, AlgorithmGroupType groupType,
                                              string name, string? description = null) => new()
    {
        id = id,
        signature = signature,
        name = name,
        description = description,
        groupType = groupType,
        isTradingAlgo = true,
        argsJson = "{\"Arguments\":{}}",
    };

    [Fact]
    public void Create_from_legacy_source_writes_canonical_core_name()
    {
        using Rig rig = new(Stored(100, "VA", "Probe VA", null));

        CommandResult result = rig.Run("create", "--source-id", "100", "--new-name", "Fresh VA");

        result.Success.Should().BeTrue(result.Message);
        Field(result, "CoreTypeName").Should().Be("Vector");
        Field(result, "Description").Should().Be("Fresh VA");
    }

    [Fact]
    public void Create_collides_with_legacy_row_whose_label_is_in_name()
    {
        using Rig rig = new(Stored(200, "VA", "Probe VA", LabelKey));

        CommandResult result = rig.Run("create", "--source-id", "200", "--new-name", "Probe VA");

        result.Success.Should().BeFalse();
        result.Message.Should().Contain("duplicate_name").And.Contain("id=200");
    }

    [Theory]
    [InlineData("vector")]
    [InlineData("VECTOR")]
    [InlineData("Averages  Group")]
    public void Create_rejects_a_core_type_name_as_a_user_label(string name)
    {
        using Rig rig = new(Stored(201, "VA", "Vector", LabelKey));

        CommandResult result = rig.Run("create", "--source-id", "201", "--new-name", name);

        result.Success.Should().BeFalse();
        result.Message.Should().Contain("reserved_name");
    }

    [Fact]
    public void Create_collides_with_new_style_row_by_description_case_insensitively()
    {
        using Rig rig = new(Stored(202, "VA", "Vector", "My VA"));

        CommandResult result = rig.Run("create", "--source-id", "202", "--new-name", "my va");

        result.Success.Should().BeFalse();
        result.Message.Should().Contain("duplicate_name").And.Contain("id=202");
    }

    [Fact]
    public void Force_bypasses_only_the_duplicate_refusal_and_still_reports_it()
    {
        using Rig rig = new(Stored(202, "VA", "Vector", "My VA"));

        CommandResult result = rig.Run("create", "--source-id", "202", "--new-name", "My VA", "--force");

        result.Success.Should().BeTrue(result.Message);
        Field(result, "DuplicateName").Should().Be("202");
        Field(result, "CoreTypeName").Should().Be("Vector");
        result.Message.Should().Contain("WARN id=202 (forced)");
    }

    [Theory]
    [InlineData("mt-algo-vector-description-lbl")]
    [InlineData("mt-algo-1a2b3c")]
    public void Create_rejects_a_label_like_literal_the_client_would_hide(string literal)
    {
        using Rig rig = new(Stored(300, "VA", "Vector", LabelKey));

        CommandResult result = rig.Run("create", "--source-id", "300", "--new-name", literal);

        result.Success.Should().BeFalse();
        result.Message.Should().Contain("reserved_name");
    }

    [Theory]
    [InlineData("--new-name", "--no-dry-run")]
    [InlineData("--new-name", "--force")]
    [InlineData("--signature", "--no-dry-run")]
    [InlineData("--source-id", "--no-dry-run")]
    [InlineData("--source-id", "-5")]
    public void Create_refuses_a_flag_shaped_or_missing_flag_value(string flag, string value)
    {
        using Rig rig = new(Stored(400, "VA", "Vector", "Existing VA"));

        // Without the guard ParseFlagsList would read `value` as its own flag
        // (e.g. --no-dry-run, turning this dry run into a commit).
        CommandResult result = rig.Run("create", "--source-id", "400", flag, value, "--confirm");

        result.Success.Should().BeFalse();
        result.Message.Should().Contain("flag_value_required").And.Contain(flag);
    }

    [Fact]
    public void Create_refuses_a_trailing_flag_with_no_value()
    {
        using Rig rig = new(Stored(401, "VA", "Vector", "Existing VA"));

        CommandResult result = rig.Run("create", "--source-id", "401", "--new-name");

        result.Success.Should().BeFalse();
        result.Message.Should().Contain("flag_value_required");
    }

    [Theory]
    [InlineData("a--b")]
    [InlineData("Vector --no-dry-run")]
    public void Create_refuses_a_new_name_with_an_embedded_double_dash_and_sends_no_SAVE(string value)
    {
        using Rig rig = new(Stored(402, "VA", "Vector", "Existing VA"));

        // Commit flags are supplied: without the guard this would SAVE.
        var (result, sent, elapsed) = rig.RunCountingTraffic(
            "create", "--source-id", "402", "--new-name", value, "--no-dry-run", "--confirm");

        result.Success.Should().BeFalse();
        result.Message.Should().Contain("flag_value_required").And.Contain("--new-name");
        sent.Should().Be(0);
        elapsed.Should().BeLessThan(TimeSpan.FromSeconds(5));
    }

    [Fact]
    public void Create_accepts_a_new_name_with_a_single_inner_hyphen()
    {
        using Rig rig = new(Stored(403, "VA", "Vector", "Existing VA"));

        CommandResult result = rig.Run("create", "--source-id", "403", "--new-name", "BTC-5m");

        result.Success.Should().BeTrue(result.Message);
        result.Message.Should().NotContain("flag_value_required");
        Field(result, "NewName").Should().Be("BTC-5m");
    }

    [Theory]
    [InlineData("a--b", true)]
    [InlineData("Vector --no-dry-run", true)]
    [InlineData("--force", true)]
    [InlineData("-5", true)]
    [InlineData("BTC-5m", false)]
    [InlineData("Vector BTC 5m", false)]
    public void Gateway_and_handler_share_one_flag_shape_predicate(string value, bool flagShaped)
    {
        AlgoTypeNames.IsFlagShaped(value).Should().Be(flagShaped);
        MTTextClient.MCP.McpServer.IsFlagShapedName(value).Should().Be(flagShaped);
    }

    // ── strict selection for multi-signature group types ─────────────────

    [Fact]
    public void Vector_without_signature_fails_signature_required_listing_VA_and_VG()
    {
        using Rig rig = new(Row(10, "VA", AlgorithmGroupType.VECTOR, "Vector", "va row"),
                            Row(11, "VG", AlgorithmGroupType.VECTOR, "Vector Group", "vg row"));

        CommandResult result = rig.Run("create", "--algo-type", "VECTOR", "--new-name", "x");

        result.Success.Should().BeFalse();
        result.Message.Should().Contain("signature_required").And.Contain("VA").And.Contain("VG");
    }

    [Fact]
    public void Vector_with_VG_picks_the_VG_row_even_when_a_VA_row_comes_first()
    {
        using Rig rig = new(Row(10, "VA", AlgorithmGroupType.VECTOR, "Vector", "va row"),
                            Row(11, "VG", AlgorithmGroupType.VECTOR, "Vector Group", "vg row"));

        CommandResult result = rig.Run("create", "--algo-type", "VECTOR", "--signature", "VG", "--new-name", "new vg");

        result.Success.Should().BeTrue(result.Message);
        Field(result, "SourceAlgoId").Should().Be("11");
        Field(result, "SourceSignature").Should().Be("VG");
        Field(result, "CoreTypeName").Should().Be("Vector Group");
    }

    [Fact]
    public void Averages_without_signature_fails_signature_required_listing_AV_and_AG()
    {
        using Rig rig = new(Row(20, "AG", AlgorithmGroupType.AVERAGES, "Averages Group", "ag row"),
                            Row(21, "AV", AlgorithmGroupType.AVERAGES, "Averages", "av row"));

        CommandResult result = rig.Run("create", "--algo-type", "AVERAGES", "--new-name", "x");

        result.Success.Should().BeFalse();
        result.Message.Should().Contain("signature_required").And.Contain("AV").And.Contain("AG");
    }

    [Fact]
    public void Averages_with_AV_picks_the_AV_row_even_when_an_AG_row_comes_first()
    {
        using Rig rig = new(Row(20, "AG", AlgorithmGroupType.AVERAGES, "Averages Group", "ag row"),
                            Row(21, "AV", AlgorithmGroupType.AVERAGES, "Averages", "av row"));

        CommandResult result = rig.Run("create", "--algo-type", "AVERAGES", "--signature", "AV", "--new-name", "new av");

        result.Success.Should().BeTrue(result.Message);
        Field(result, "SourceAlgoId").Should().Be("21");
        Field(result, "CoreTypeName").Should().Be("Averages");
    }

    [Fact]
    public void A_signature_of_another_group_type_is_rejected_not_ignored()
    {
        using Rig rig = new(Row(10, "VA", AlgorithmGroupType.VECTOR, "Vector", "va row"));

        CommandResult result = rig.Run("create", "--algo-type", "VECTOR", "--signature", "AG", "--new-name", "x");

        result.Success.Should().BeFalse();
        result.Message.Should().Contain("signature_invalid").And.Contain("VA|VG");
    }

    [Fact]
    public void A_valid_signature_with_no_matching_row_or_template_does_not_fall_back_to_another_variant()
    {
        using Rig rig = new(Row(10, "VA", AlgorithmGroupType.VECTOR, "Vector", "va row"));

        CommandResult result = rig.Run("create", "--algo-type", "VECTOR", "--signature", "VG", "--new-name", "x");

        result.Success.Should().BeFalse();
        result.Message.Should().Contain("template_not_available");
    }

    // ── fail closed on unknown / stale templates ─────────────────────────

    [Fact]
    public void Stale_partial_bundled_template_list_fails_closed_and_sends_no_SAVE()
    {
        int vector = (int)AlgorithmGroupType.VECTOR;
        string dir = Path.Combine(Path.GetTempPath(), "mt-type-coverage-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        string file = Path.Combine(dir, "algoConfigs.json");
        // No usable VA entry: a "Template" placeholder, an empty signature,
        // a missing name, an unknown signature, and a VA whose name is not the
        // core type name. Only VG is well-formed.
        File.WriteAllText(file, new JObject
        {
            ["algorithms"] = new JArray
            {
                new JObject { ["groupType"] = vector, ["signature"] = "VA", ["name"] = "Template", ["args"] = new JObject() },
                new JObject { ["groupType"] = vector, ["signature"] = "", ["name"] = "Vector", ["args"] = new JObject() },
                new JObject { ["groupType"] = vector, ["signature"] = "VA", ["args"] = new JObject() },
                new JObject { ["groupType"] = vector, ["signature"] = "VX", ["name"] = "Vector", ["args"] = new JObject() },
                new JObject { ["groupType"] = vector, ["signature"] = "VA", ["name"] = "Vector Group", ["args"] = new JObject() },
                new JObject { ["groupType"] = vector, ["signature"] = "VA", ["name"] = "Vector" },
                new JObject { ["groupType"] = vector, ["signature"] = "VA", ["name"] = "Vector", ["args"] = "not-an-object" },
                new JObject { ["groupType"] = vector, ["signature"] = "VA", ["name"] = "Vector", ["args"] = new JObject { ["Arguments"] = new JObject() } },
                new JObject { ["groupType"] = vector, ["signature"] = "VA", ["name"] = "Vector", ["args"] = new JObject { ["Arguments"] = new JObject { ["unused"] = JValue.CreateNull() } } },
                new JObject { ["groupType"] = vector, ["signature"] = "VG", ["name"] = "Vector Group", ["args"] = new JObject { ["Arguments"] = new JObject { ["autoStart"] = new JObject { ["value"] = "OFF" } } } },
            },
        }.ToString());
        try
        {
            using Rig rig = new();
            rig.Command.BundledTemplatePaths = new[] { file };

            var (result, sent, elapsed) = rig.RunCountingTraffic("create", "--algo-type", "VECTOR", "--signature", "VA",
                                                                 "--new-name", "x", "--no-dry-run", "--confirm");

            result.Success.Should().BeFalse();
            result.Message.Should().Contain("template_not_available");
            sent.Should().Be(0, "nothing may be sent to the core when the template is refused");
            elapsed.Should().BeLessThan(TimeSpan.FromSeconds(5), "a SAVE would block on its 15 s notification timeout");

            // Positive control: the well-formed VG entry in the same file is usable.
            CommandResult vg = rig.Run("create", "--algo-type", "VECTOR", "--signature", "VG", "--new-name", "x");
            vg.Success.Should().BeTrue(vg.Message);
            Field(vg, "CoreTypeName").Should().Be("Vector Group");
            Field(vg, "PresetSource").Should().Contain("clone_from_bundled_template_file");
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void Pinned_source_with_an_empty_arguments_payload_fails_before_SAVE()
    {
        using Rig rig = new(EmptyArgsRow(950, "VA", AlgorithmGroupType.VECTOR, "Vector", "src"));

        var (result, sent, elapsed) = rig.RunCountingTraffic(
            "create", "--source-id", "950", "--new-name", "x", "--no-dry-run", "--confirm");

        result.Success.Should().BeFalse();
        result.Message.Should().Contain("source_no_usable_arguments");
        sent.Should().Be(0, "nothing may be sent to the core when the source has no usable arguments");
        elapsed.Should().BeLessThan(TimeSpan.FromSeconds(5));
    }

    [Fact]
    public void Core_config_template_with_an_empty_arguments_payload_fails_before_SAVE()
    {
        using Rig rig = new();
        rig.SeedConfigTemplate(EmptyArgsRow(951, "VA", AlgorithmGroupType.VECTOR, "Vector"));

        var (result, sent, elapsed) = rig.RunCountingTraffic(
            "create", "--algo-type", "VECTOR", "--signature", "VA",
            "--new-name", "x", "--no-dry-run", "--confirm");

        result.Success.Should().BeFalse();
        result.Message.Should().Contain("source_no_usable_arguments");
        sent.Should().Be(0, "nothing may be sent to the core when the selected template is empty");
        elapsed.Should().BeLessThan(TimeSpan.FromSeconds(5));
    }

    [Theory]
    [InlineData("{\"Arguments\":{\"unused\":null}}")]
    [InlineData("{\"Arguments\":{\"autoStart\":{\"value\":null}}}")]
    [InlineData("{\"Arguments\":{\"group1\":{\"argumentType\":100,\"value\":\"General\"}}}")]
    [InlineData("{\"Arguments\":{\"foo\":\"bar\"}}")]
    [InlineData("not-json")]
    public void Pinned_source_with_a_null_only_or_malformed_payload_fails_before_SAVE(string argsJson)
    {
        AlgorithmData row = EmptyArgsRow(952, "VA", AlgorithmGroupType.VECTOR, "Vector", "src");
        row.argsJson = argsJson;
        using Rig rig = new(row);

        var (result, sent, elapsed) = rig.RunCountingTraffic(
            "create", "--source-id", "952", "--new-name", "x", "--no-dry-run", "--confirm");

        result.Success.Should().BeFalse();
        result.Message.Should().Contain("source_no_usable_arguments");
        sent.Should().Be(0);
        elapsed.Should().BeLessThan(TimeSpan.FromSeconds(5));
    }

    [Theory]
    [InlineData("ZZ", "Probe VA")]     // unknown signature, legacy label in name
    [InlineData("", "Template")]       // empty signature, placeholder name
    [InlineData("", "Vectorr")]        // empty signature, near-miss type name
    public void Source_with_unknown_signature_and_non_core_name_fails_before_SAVE(string signature, string name)
    {
        using Rig rig = new(Row(500, signature, AlgorithmGroupType.VECTOR, name, "src"));

        var (result, sent, elapsed) = rig.RunCountingTraffic(
            "create", "--source-id", "500", "--new-name", "x", "--no-dry-run", "--confirm");

        result.Success.Should().BeFalse();
        result.Message.Should().Contain("source_signature_unknown");
        sent.Should().Be(0);
        elapsed.Should().BeLessThan(TimeSpan.FromSeconds(5));
    }

    [Fact]
    public void Create_dry_run_reports_unknown_overrides_without_dispatch()
    {
        using Rig rig = new(Row(508, "VA", AlgorithmGroupType.VECTOR, "Vector", "src"));

        var (result, sent, _) = rig.RunCountingTraffic(
            "create", "--source-id", "508", "--new-name", "x",
            "--overrides", "{\"bogus\":\"x\"}");

        result.Success.Should().BeTrue(result.Message);
        Field(result, "DryRun").Should().Be("True");
        Field(result, "UnknownOverrideFields").Should().Contain("bogus");
        sent.Should().Be(0);
    }

    [Fact]
    public void Create_unknown_override_commit_fails_before_SAVE()
    {
        using Rig rig = new(Row(502, "VA", AlgorithmGroupType.VECTOR, "Vector", "src"));

        var (result, sent, elapsed) = rig.RunCountingTraffic(
            "create", "--source-id", "502", "--new-name", "x",
            "--overrides", "{\"not_a_real_parameter\":\"x\"}",
            "--no-dry-run", "--confirm");

        result.Success.Should().BeFalse();
        result.Message.Should().Contain("override_unknown");
        sent.Should().Be(0);
        elapsed.Should().BeLessThan(TimeSpan.FromSeconds(5));
    }

    [Fact]
    public void Create_rejects_an_info_override_before_SAVE()
    {
        using Rig rig = new(Row(503, "VA", AlgorithmGroupType.VECTOR, "Vector", "src", info: "Old"));

        var (result, sent, elapsed) = rig.RunCountingTraffic(
            "create", "--source-id", "503", "--new-name", "Fresh",
            "--overrides", "{\"info\":\"Hijacked\"}",
            "--no-dry-run", "--confirm");

        result.Success.Should().BeFalse();
        result.Message.Should().Contain("override_reserved");
        sent.Should().Be(0);
        elapsed.Should().BeLessThan(TimeSpan.FromSeconds(5));
    }

    [Fact]
    public void Create_pinned_source_rejects_a_mismatched_signature_or_algo_type_before_SAVE()
    {
        using Rig bySignature = new(Row(504, "VA", AlgorithmGroupType.VECTOR, "Vector", "src"));
        var (sigResult, sigSent, _) = bySignature.RunCountingTraffic(
            "create", "--source-id", "504", "--signature", "VG", "--no-dry-run", "--confirm");
        sigResult.Success.Should().BeFalse();
        sigResult.Message.Should().Contain("source_selector_mismatch");
        sigSent.Should().Be(0);

        using Rig byType = new(Row(505, "VA", AlgorithmGroupType.VECTOR, "Vector", "src"));
        var (typeResult, typeSent, _) = byType.RunCountingTraffic(
            "create", "--source-id", "505", "--algo-type", "AVERAGES", "--no-dry-run", "--confirm");
        typeResult.Success.Should().BeFalse();
        typeResult.Message.Should().Contain("source_selector_mismatch");
        typeSent.Should().Be(0);
    }

    [Fact]
    public void Create_rejects_a_non_numeric_source_id_instead_of_auto_discovering()
    {
        using Rig rig = new(Row(506, "VA", AlgorithmGroupType.VECTOR, "Vector", "src"));

        var (result, sent, _) = rig.RunCountingTraffic(
            "create", "--source-id", "abc", "--algo-type", "WATCHERS", "--no-dry-run", "--confirm");

        result.Success.Should().BeFalse();
        result.Message.Should().Contain("source_algo_id_invalid");
        sent.Should().Be(0);
    }

    [Fact]
    public void Create_rejects_a_blank_explicit_new_name_before_SAVE()
    {
        using Rig rig = new(Row(507, "VA", AlgorithmGroupType.VECTOR, "Vector", "src"));

        var (result, sent, _) = rig.RunCountingTraffic(
            "create", "--source-id", "507", "--new-name", "   ", "--no-dry-run", "--confirm");

        result.Success.Should().BeFalse();
        result.Message.Should().Contain("new_name_invalid");
        sent.Should().Be(0);
    }

    [Fact]
    public void Source_with_unknown_signature_even_with_core_type_name_fails_before_SAVE()
    {
        using Rig rig = new(Row(501, "ZZ", AlgorithmGroupType.VECTOR, "Vector", "src"));

        var (result, sent, elapsed) = rig.RunCountingTraffic(
            "create", "--source-id", "501", "--new-name", "x", "--no-dry-run", "--confirm");

        result.Success.Should().BeFalse();
        result.Message.Should().Contain("source_signature_unknown");
        sent.Should().Be(0);
        elapsed.Should().BeLessThan(TimeSpan.FromSeconds(5));
    }

    [Fact]
    public void SelectBundledTemplate_never_returns_a_placeholder_or_mismatched_entry()
    {
        int vector = (int)AlgorithmGroupType.VECTOR;
        var root = new JObject
        {
            ["algorithms"] = new JArray
            {
                new JObject { ["groupType"] = vector, ["name"] = "Template", ["signature"] = "VG" },
                new JObject { ["groupType"] = vector, ["name"] = "Vector", ["signature"] = "VG" },
            },
        };

        AlgosCommand.SelectBundledTemplate(root, AlgorithmGroupType.VECTOR, "VG").Should().BeNull();
        AlgosCommand.SelectBundledTemplate(root, AlgorithmGroupType.VECTOR, null).Should().BeNull();
    }

    // ── one display-name resolver (list = create = rename) ───────────────

    [Fact]
    public void Cloned_info_does_not_shadow_the_new_label()
    {
        using Rig rig = new(Row(600, "VA", AlgorithmGroupType.VECTOR, "Vector", "old desc", info: "BTC Vector"));

        CommandResult result = rig.Run("create", "--source-id", "600", "--new-name", "My VA");

        result.Success.Should().BeTrue(result.Message);
        Field(result, "Description").Should().Be("My VA");
        Field(result, "DisplayNameReadback").Should().Be("My VA",
            "info outranks description, so create must write the label into info too");
    }

    [Fact]
    public void Duplicate_detection_collides_on_an_info_label_exactly_as_the_list_shows_it()
    {
        using Rig rig = new(Row(601, "VA", AlgorithmGroupType.VECTOR, "Vector", description: null, info: "My VA"),
                            Row(602, "VA", AlgorithmGroupType.VECTOR, "Vector", "source"));

        CommandResult list = rig.Run("list");
        JToken listed = JToken.FromObject(list.Data!).SelectTokens("$..[?(@.id == 601)]").Single();
        listed["name"]!.ToString().Should().Be("My VA", "the list view resolves info first");

        CommandResult result = rig.Run("create", "--source-id", "602", "--new-name", "my va");

        result.Success.Should().BeFalse();
        result.Message.Should().Contain("duplicate_name").And.Contain("id=601");
    }

    [Theory]
    [InlineData("mt-algo-info-lbl")]
    [InlineData("mt-algo-1a2b3c")]
    public void Any_mt_algo_value_is_hidden_from_the_resolver(string hidden)
    {
        AlgorithmData row = Row(700, "VA", AlgorithmGroupType.VECTOR, "Vector", description: "Desc", info: hidden);
        AlgoTypeNames.DisplayNameOf(row).Should().Be("Desc");

        row.description = hidden;
        AlgoTypeNames.DisplayNameOf(row).Should().BeNull("canonical name and mt-algo- values are never labels");
    }

    [Theory]
    [InlineData(null, null)]
    [InlineData("mt-algo-vector-description-lbl", null)]
    [InlineData(null, "mt-algo-info-lbl")]
    [InlineData("mt-algo-1a2b3c", "mt-algo-1a2b3c")]
    public void List_never_shows_a_hidden_raw_name_and_falls_back_to_the_canonical_type(
        string? description, string? info)
    {
        using Rig rig = new(Row(710, "VA", AlgorithmGroupType.VECTOR, "mt-algo-1a2b3c", description, info));

        CommandResult list = rig.Run("list");

        list.Success.Should().BeTrue(list.Message);
        list.Message.Should().NotContain("mt-algo-");
        JToken listed = JToken.FromObject(list.Data!).SelectTokens("$..[?(@.id == 710)]").Single();
        listed["name"]!.ToString().Should().Be("Vector", "no user label: the canonical type name for VA");
        listed["name"]!.ToString().Should().NotContain("mt-algo-");
    }

    [Fact]
    public void List_shows_a_neutral_label_when_the_signature_is_unknown_and_the_name_is_hidden()
    {
        using Rig rig = new(Row(711, "ZZ", AlgorithmGroupType.VECTOR, "mt-algo-1a2b3c"));

        CommandResult list = rig.Run("list");

        JToken listed = JToken.FromObject(list.Data!).SelectTokens("$..[?(@.id == 711)]").Single();
        listed["name"]!.ToString().Should().Be(AlgoTypeNames.UnlabeledDisplayName);
    }

    // ── rename (handler level) ───────────────────────────────────────────

    [Theory]
    [InlineData("mt-algo-vector-description-lbl")]
    [InlineData("mt-algo-anything")]
    [InlineData("Vector")]
    [InlineData("vector")]
    [InlineData("Averages  Group")]
    public void Rename_rejects_a_reserved_name_before_SAVE(string reserved)
    {
        using Rig rig = new(Row(800, "VA", AlgorithmGroupType.VECTOR, "Vector", "old"));

        var (result, sent, elapsed) = rig.RunCountingTraffic("rename", "800", reserved);

        result.Success.Should().BeFalse();
        result.Message.Should().Contain("reserved_name");
        sent.Should().Be(0);
        elapsed.Should().BeLessThan(TimeSpan.FromSeconds(5));
    }

    [Fact]
    public void Traffic_probe_sees_a_real_SAVE()
    {
        // Positive control for RunCountingTraffic: a valid committed create
        // does send its SAVE (no core answers, so it ends Unconfirmed after
        // the 15 s notification timeout). Without this the zero-traffic
        // assertions above could pass on a probe that sees nothing.
        using Rig rig = new(Row(803, "VA", AlgorithmGroupType.VECTOR, "Vector", "src"));

        var (result, sent, _) = rig.RunCountingTraffic(
            "create", "--source-id", "803", "--new-name", "Fresh label", "--no-dry-run", "--confirm");

        sent.Should().BeGreaterThan(0, result.Message);
        // Traffic alone does not prove success: the notification never arrived,
        // so the result must say so instead of reporting a timeout as OK.
        result.Success.Should().BeFalse(result.Message);
        result.Code.Should().Be("unconfirmed");
        result.Message.Should().Contain("unconfirmed");
    }

    // ── a write whose transport is gone is unconfirmed, never OK ──────────

    [Fact]
    public void Create_without_a_transport_is_unconfirmed_not_success()
    {
        using Rig rig = new(Row(810, "VA", AlgorithmGroupType.VECTOR, "Vector", "src"));
        rig.BlockSends();

        var (result, sent, elapsed) = rig.RunCountingTraffic(
            "create", "--source-id", "810", "--new-name", "Fresh label", "--no-dry-run", "--confirm");

        result.Success.Should().BeFalse(result.Message);
        result.Code.Should().Be("unconfirmed");
        result.Message.Should().Contain("unconfirmed");
        sent.Should().Be(0);
        elapsed.Should().BeLessThan(TimeSpan.FromSeconds(2), "no transport means no wait");
    }

    [Fact]
    public void Save_without_a_transport_is_unconfirmed_not_success()
    {
        using Rig rig = new(Row(811, "VA", AlgorithmGroupType.VECTOR, "Vector", "src"));
        rig.BlockSends();

        var (result, sent, elapsed) = rig.RunCountingTraffic("save", "811");

        result.Success.Should().BeFalse(result.Message);
        result.Code.Should().Be("unconfirmed");
        result.Message.Should().Contain("unconfirmed");
        sent.Should().Be(0);
        elapsed.Should().BeLessThan(TimeSpan.FromSeconds(2));
    }

    [Fact]
    public void Rename_without_a_transport_is_unconfirmed_not_success()
    {
        using Rig rig = new(Row(812, "VA", AlgorithmGroupType.VECTOR, "Vector", "old"));
        rig.BlockSends();

        var (result, sent, elapsed) = rig.RunCountingTraffic("rename", "812", "A new label");

        result.Success.Should().BeFalse(result.Message);
        result.Code.Should().Be("unconfirmed");
        result.Message.Should().Contain("unconfirmed");
        sent.Should().Be(0);
        elapsed.Should().BeLessThan(TimeSpan.FromSeconds(2));
    }

    [Fact]
    public void Start_without_a_transport_is_unconfirmed_not_success()
    {
        AlgorithmData row = Row(813, "VA", AlgorithmGroupType.VECTOR, "Vector", "src");
        row.symbol = "BTCUSDT";
        row.marketType = MarketType.SPOT;
        using Rig rig = new(row);
        rig.BlockSends();

        var (result, sent, elapsed) = rig.RunCountingTraffic("start", "813");

        result.Success.Should().BeFalse(result.Message);
        result.Code.Should().Be("unconfirmed");
        result.Message.Should().Contain("unconfirmed");
        sent.Should().Be(0);
        elapsed.Should().BeLessThan(TimeSpan.FromSeconds(2));
    }

    [Fact]
    public void Bulk_edit_timeout_is_unconfirmed_and_leaves_the_cache_unchanged()
    {
        AlgorithmData row = Row(820, "VA", AlgorithmGroupType.VECTOR, "Vector", "src");
        string before = row.argsJson!;
        using Rig rig = new(row);
        rig.BlockSends();

        CommandResult result = rig.Run(
            "bulk-edit",
            "--filter", "{\"ids\":[820]}",
            "--mutation", "{\"set\":{\"autoStart\":\"ON\"}}",
            "--confirm");

        result.Success.Should().BeFalse(result.Message);
        result.Code.Should().Be("unconfirmed");
        result.Message.Should().Contain("timed out");
        rig.CachedArgs(820).Should().Be(before,
            "a save without a reply must not rewrite the local row");
    }

    [Fact]
    public void Bulk_edit_refuses_a_running_row_without_mutating_it()
    {
        AlgorithmData row = Row(821, "VA", AlgorithmGroupType.VECTOR, "Vector", "src");
        row.isRunning = true;
        string before = row.argsJson!;
        using Rig rig = new(row);

        CommandResult result = rig.Run(
            "bulk-edit",
            "--filter", "{\"ids\":[821]}",
            "--mutation", "{\"set\":{\"autoStart\":\"ON\"}}",
            "--confirm");

        result.Success.Should().BeFalse(result.Message);
        result.Code.Should().Be("bulk_failed");
        rig.CachedArgs(821).Should().Be(before,
            "a refused mutation must not rewrite the local row");
    }

    [Fact]
    public void Bulk_edit_all_schema_mismatch_is_bulk_failed()
    {
        using Rig rig = new(Row(822, "VA", AlgorithmGroupType.VECTOR, "Vector", "src"));

        CommandResult result = rig.Run(
            "bulk-edit",
            "--filter", "{\"ids\":[822]}",
            "--mutation", "{\"set\":{\"noSuchParameter\":\"x\"}}",
            "--confirm");

        result.Success.Should().BeFalse(result.Message);
        result.Code.Should().Be("bulk_failed");
        JObject data = JObject.FromObject(result.Data!);
        data["Outcome"]!["Rejected"]!.Value<int>().Should().Be(1);
        data["Outcome"]!["Unchanged"]!.Value<int>().Should().Be(0);
    }

    [Fact]
    public void Rename_request_recanonicalises_name_and_sets_info_and_description()
    {
        AlgorithmData legacy = Row(801, "VA", AlgorithmGroupType.VECTOR, "Probe VA", "old", info: "old info");
        legacy.isRunning = true;

        AlgorithmData request = AlgosCommand.BuildRenameRequest(legacy, "BTC 5m");

        request.name.Should().Be("Vector");
        request.description.Should().Be("BTC 5m");
        AlgoTypeNames.InfoOf(request).Should().Be("BTC 5m");
        AlgoTypeNames.DisplayNameOf(request).Should().Be("BTC 5m");
        request.isRunning.Should().BeTrue("the request mirrors the row's state");
        // The stored row is untouched until the core confirms.
        legacy.name.Should().Be("Probe VA");
        AlgoTypeNames.InfoOf(legacy).Should().Be("old info");
    }

    [Fact]
    public void Rename_request_does_not_add_an_info_argument_the_row_lacks()
    {
        AlgorithmData row = Row(802, "VG", AlgorithmGroupType.VECTOR, "Vector Group", "old");

        AlgorithmData request = AlgosCommand.BuildRenameRequest(row, "New");

        request.argsJson.Should().Be(row.argsJson, "synthetic argument keys break start on the core (#44)");
        request.description.Should().Be("New");
    }

    // ── parser round-trip: MCP builder → real REPL parser → CreateAlgo ───

    [Fact]
    public void Generated_mcp_command_round_trips_through_the_REPL_parser_into_CreateAlgo()
    {
        using Rig rig = new(Row(900, "VA", AlgorithmGroupType.VECTOR, "Vector", "src"));
        var registry = new CommandRegistry();
        registry.Register(rig.Command);

        string? line = MTTextClient.MCP.McpServer.MapToolToCommand("mt_algos_create", new JObject
        {
            ["profile"] = Rig.ProfileName,
            ["source_algo_id"] = "900",
            ["new_name"] = "Vector  BTC \"5m\"",
            ["confirm"] = false,
        });
        line.Should().NotBeNull();

        CommandResult result = registry.Dispatch(line!);

        result.Success.Should().BeTrue(result.Message);
        Field(result, "DryRun").Should().Be("True", "no --no-dry-run was generated");
        Field(result, "Server").Should().Be(Rig.ProfileName, "the @profile suffix must survive parsing");
        Field(result, "NewName").Should().Be("Vector BTC 5m", "the spaced name must arrive as ONE token");
        Field(result, "Description").Should().Be("Vector BTC 5m");
    }

    private static string? Field(CommandResult result, string name)
    {
        result.Data.Should().NotBeNull(result.Message);
        JToken? token = JObject.FromObject(result.Data!)[name];
        return token == null || token.Type == JTokenType.Null ? null : token.ToString();
    }

    /// <summary>A connection marked connected, with no wire traffic, whose
    /// algorithm store is seeded through the real ingestion path.</summary>
    private sealed class Rig : IDisposable
    {
        private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
        public const string ProfileName = "type-coverage";

        private readonly ConnectionManager _manager;
        private readonly CoreConnection _conn;
        private readonly UDPClient _client;
        private readonly AlgosCommand _command;
        private readonly UdpClient _coreListener;

        public Rig(params AlgorithmData[] algos)
        {
            // Stand-in for the core's UDP endpoint: bound, never answers.
            _coreListener = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
            var profile = new ServerProfile
            {
                Name = ProfileName,
                Address = "127.0.0.1",
                Port = ((IPEndPoint)_coreListener.Client.LocalEndPoint!).Port,
                ClientToken = "type-coverage-token",
                Exchange = ExchangeType.BINANCE,
            };

            _conn = new CoreConnection(profile);
            _client = new UDPClient(profile.Address, profile.Port, profile.GetConnectionKeySeed());
            typeof(UDPClient).GetField("_isConnected", Private)!.SetValue(_client, true);
            typeof(CoreConnection).GetField("_udpClient", Private)!.SetValue(_conn, _client);
            typeof(CoreConnection).GetField("_isConnected", Private)!.SetValue(_conn, true);

            _conn.AlgoStore.ProcessData(NetworkMessageType.ALGORITHMS_RESULT,
                new AlgorithmsAddedEventData { Algorithms = algos.ToList() });

            _manager = new ConnectionManager();
            var connections = (ConcurrentDictionary<string, CoreConnection>)
                typeof(ConnectionManager).GetField("_connections", Private)!.GetValue(_manager)!;
            connections[ProfileName] = _conn;
            _manager.ActiveConnectionName = ProfileName;

            // No bundled template unless a test supplies one: the machine's
            // own algoConfigs.json must not decide what create picks.
            _command = new AlgosCommand(_manager) { BundledTemplatePaths = Array.Empty<string>() };
        }

        public AlgosCommand Command => _command;

        public void SeedConfigTemplate(params AlgorithmData[] templates) =>
            _conn.AlgoStore.ProcessData(NetworkMessageType.ALGORITHMS_RESULT,
                new AlgorithmListEventData
                {
                    Data = new AlgorithmListData
                    {
                        isConfigList = true,
                        algorithms = templates.ToList(),
                    },
                });

        public CommandResult Run(params string[] args) => _command.Execute(args);

        public string? CachedArgs(long id) => _conn.AlgoStore.FindById(id)?.argsJson;

        /// <summary>
        /// Trip the connection's circuit breaker so the next request is refused
        /// before it reaches the transport. The command gets a null notification,
        /// which is the same shape as a timeout and must be reported as
        /// unconfirmed — never as success.
        /// </summary>
        public void BlockSends()
        {
            for (int i = 0; i < 5; i++)
            {
                _conn.Circuit.RecordFailure();
            }
        }

        /// <summary>
        /// Runs a command and reports how many datagrams reached the core's
        /// port DURING it. Connection-level traffic sent before the call is
        /// drained first. SendAlgorithmRequest sends synchronously and then
        /// blocks on the notification timeout, so a SAVE is always on the
        /// socket by the time the command returns; a request refused before
        /// SAVE returns at once with nothing sent.
        /// </summary>
        public (CommandResult Result, int DatagramsSent, TimeSpan Elapsed) RunCountingTraffic(params string[] args)
        {
            var any = new IPEndPoint(IPAddress.Any, 0);
            while (_coreListener.Available > 0) _coreListener.Receive(ref any);
            var sw = System.Diagnostics.Stopwatch.StartNew();
            CommandResult result = _command.Execute(args);
            sw.Stop();
            int sent = 0;
            while (_coreListener.Available > 0) { _coreListener.Receive(ref any); sent++; }
            return (result, sent, sw.Elapsed);
        }

        public void Dispose()
        {
            try { _conn.Disconnect(); } catch { /* best-effort */ }
            try { _client.Stop(); } catch { /* already stopped */ }
            _manager.Dispose();
            _coreListener.Dispose();
        }

    }
}
