using FluentAssertions;
using MTShared;
using MTShared.Network;
using MTShared.Types;
using MTTextClient.Core;
using MTTextClient.Tests.Infrastructure;
using Xunit;

namespace MTTextClient.Tests.Unit;

/// <summary>
/// An algorithm start reports its market/symbol prerequisites instead of
/// discovering an unresolved row afterwards.
/// </summary>
[Trait("Category", TraitCategories.Unit)]
public sealed class AlgoPrerequisitesUnitTests
{
    private static AlgorithmData Trading(string symbol, MarketType market) => new()
    {
        id = 7,
        name = "Averages",
        signature = "AV",
        symbol = symbol,
        marketType = market,
        isTradingAlgo = true,
    };

    [Fact]
    public void A_trading_algo_with_symbol_and_market_is_ready()
    {
        AlgoPrerequisite p = AlgoPrerequisite.Describe(Trading("btcusdt", MarketType.FUTURES));

        p.Ready.Should().BeTrue();
        p.Blockers.Should().BeEmpty();
        p.Detail.Should().Contain("prerequisites met");
    }

    [Fact]
    public void A_trading_algo_without_symbol_or_market_reports_both_blockers()
    {
        AlgoPrerequisite p = AlgoPrerequisite.Describe(Trading("", (MarketType)0));

        p.Ready.Should().BeFalse();
        p.Blockers.Should().Contain("symbol unresolved");
        p.Blockers.Should().Contain(x => x.StartsWith("market unresolved"));
        p.Detail.Should().Contain("prerequisites NOT met");
    }

    [Fact]
    public void A_blank_row_falls_back_to_the_algos_configured_symbol_and_market()
    {
        // Live 2026-12-04: MTCore leaves SA rows blank; the values are in argsJson.
        AlgorithmData shot = Trading("", (MarketType)0);
        shot.signature = "SA";
        shot.argsJson = "{\"Arguments\":{" +
            "\"symbol\":{\"name\":\"symbol\",\"value\":\"avaxusdt\"}," +
            "\"marketType\":{\"name\":\"marketType\",\"value\":\"3\"}}}";

        AlgoPrerequisite p = AlgoPrerequisite.Describe(shot);

        p.Ready.Should().BeTrue();
        p.Blockers.Should().BeEmpty();
        p.Detail.Should().Be("prerequisites met: symbol=avaxusdt, market=FUTURES");
    }

    [Fact]
    public void A_scanner_group_is_not_blocked_by_an_unresolved_parent_row()
    {
        AlgorithmData scanner = new()
        {
            id = 8,
            name = "Shots Group",
            signature = "SG",
            symbol = "",
            marketType = (MarketType)0,
            isTradingAlgo = true,
            groupType = AlgorithmGroupType.SHOTS,
        };

        AlgoPrerequisite p = AlgoPrerequisite.Describe(scanner);

        p.ScannerGroup.Should().BeTrue();
        p.Ready.Should().BeTrue();
        p.Notes.Should().Contain(x => x.Contains("scanner group"));
    }

    private static AlgorithmData Unresolved(string name, string signature, AlgorithmGroupType groupType) => new()
    {
        id = 9,
        name = name,
        signature = signature,
        symbol = "",
        marketType = (MarketType)0,
        isTradingAlgo = true,
        groupType = groupType,
    };

    [Fact]
    public void VA_without_symbol_is_blocked()
    {
        AlgoPrerequisite p = AlgoPrerequisite.Describe(Unresolved("Vector", "VA", AlgorithmGroupType.VECTOR));

        p.ScannerGroup.Should().BeFalse();
        p.Ready.Should().BeFalse();
        p.Blockers.Should().Contain("symbol unresolved");
    }

    [Fact]
    public void AV_without_symbol_is_blocked()
    {
        AlgoPrerequisite p = AlgoPrerequisite.Describe(Unresolved("Averages", "AV", AlgorithmGroupType.AVERAGES));

        p.ScannerGroup.Should().BeFalse();
        p.Ready.Should().BeFalse();
        p.Blockers.Should().Contain("symbol unresolved");
    }

    [Fact]
    public void VG_without_symbol_is_exempt_as_scanner()
    {
        AlgoPrerequisite p = AlgoPrerequisite.Describe(Unresolved("Vector Group", "VG", AlgorithmGroupType.VECTOR));

        p.ScannerGroup.Should().BeTrue();
        p.Ready.Should().BeTrue();
        p.Blockers.Should().BeEmpty();
    }

    [Fact]
    public void AG_without_symbol_is_exempt_as_scanner()
    {
        AlgoPrerequisite p = AlgoPrerequisite.Describe(Unresolved("Averages Group", "AG", AlgorithmGroupType.AVERAGES));

        p.ScannerGroup.Should().BeTrue();
        p.Ready.Should().BeTrue();
        p.Blockers.Should().BeEmpty();
    }

    [Fact]
    public void DG_without_symbol_is_exempt_as_scanner()
    {
        AlgoPrerequisite p = AlgoPrerequisite.Describe(Unresolved("Depth Shots Group", "DG", AlgorithmGroupType.DEPTHSHOTS));

        p.ScannerGroup.Should().BeTrue();
        p.Ready.Should().BeTrue();
    }

    [Fact]
    public void BA_single_is_blocked_even_with_shot_detect_group_type()
    {
        AlgoPrerequisite p = AlgoPrerequisite.Describe(Unresolved("Shot Detect", "BA", AlgorithmGroupType.SHOT_DETECT));

        p.ScannerGroup.Should().BeFalse();
        p.Ready.Should().BeFalse();
    }

    [Fact]
    public void Filter_binding_is_reported_unknown_not_invented()
    {
        AlgoPrerequisite p = AlgoPrerequisite.Describe(Trading("btcusdt", MarketType.SPOT));

        p.Notes.Should().Contain(x => x.Contains("filter binding is not carried"));
    }
}
