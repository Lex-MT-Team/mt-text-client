using System.Collections.Generic;
using FluentAssertions;
using MTShared.Types;
using MTTextClient.Core;
using MTTextClient.Tests.Infrastructure;
using Xunit;

namespace MTTextClient.Tests.Unit;

/// <summary>
/// Guard rails. Reproductions show SplitTPSL on the tested build
/// deleting the entry and writing no replacement, so the request must never be
/// sent there — and a split that did not produce protected parts must never be
/// reported as success.
/// </summary>
[Trait("Category", TraitCategories.Unit)]
public sealed class TpslSplitGuardUnitTests
{
    private static TPSLPositionSnapshot Entry(
        long id,
        double qty = 1.0,
        double entryPrice = 100.0,
        bool tp = true,
        bool sl = true,
        string symbol = "BTCUSDT",
        string joinKey = "",
        bool useJoinKey = false,
        OrderSideType side = OrderSideType.BUY)
        => new()
        {
            Id = id,
            Symbol = symbol,
            MarketType = MarketType.FUTURES,
            Side = side,
            Qty = qty,
            EntryPrice = entryPrice,
            TakeProfitEnabled = tp,
            TakeProfitPercent = 1.5f,
            StopLossEnabled = sl,
            StopLossPercent = 0.5f,
            SplitCount = 1,
            SplitPercentage = 50f,
            UseJoinKey = useJoinKey,
            JoinKey = joinKey,
        };

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("0.7.25589")]
    public void No_build_is_proven_safe_today(string? build)
    {
        TpslSplitPolicy.IsBuildProvenSafe(build).Should().BeFalse();
    }

    [Fact]
    public void Withhold_reason_names_the_code_the_build_and_the_consequence()
    {
        string reason = TpslSplitPolicy.WithholdReason("0.7.25589");

        reason.Should().StartWith("protection_unsafe:");
        reason.Should().Contain("0.7.25589");
        reason.Should().Contain("no take-profit and no stop-loss");
        reason.Should().Contain("Nothing was sent");
    }

    [Fact]
    public void Withhold_reason_covers_an_unreported_build()
    {
        TpslSplitPolicy.WithholdReason(null).Should().Contain("has not reported its build");
    }

    [Fact]
    public void Missing_protection_is_not_success_even_though_the_old_id_is_gone()
    {
        var original = Entry(7);
        // Empty book + an unrelated symbol: the classic "split deleted it" shape.
        var after = new List<TPSLPositionSnapshot> { Entry(99, symbol: "ETHUSDT") };

        TpslSplitEvaluation eval = TpslSplitVerifier.Evaluate(original, after);

        eval.Verdict.Should().Be(TpslSplitVerdict.ProtectionMissing);
        eval.Detail.Should().Contain("protection_missing").And.Contain("BTCUSDT");
    }

    [Fact]
    public void An_unchanged_entry_cannot_be_told_apart_from_an_in_flight_split()
    {
        var original = Entry(7);

        TpslSplitEvaluation eval = TpslSplitVerifier.Evaluate(original, new[] { Entry(7) });

        eval.Verdict.Should().Be(TpslSplitVerdict.Unconfirmed);
        eval.Detail.Should().Contain("unchanged");
    }

    [Fact]
    public void Correlated_parts_that_conserve_quantity_and_legs_are_verified()
    {
        var original = Entry(7, qty: 2.0);
        var after = new[] { Entry(8, qty: 1.0), Entry(9, qty: 1.0) };

        TpslSplitEvaluation eval = TpslSplitVerifier.Evaluate(original, after);

        eval.Verdict.Should().Be(TpslSplitVerdict.Verified);
        eval.Evidence.Should().HaveCount(2);
        eval.Detail.Should().Contain("2 part(s)").And.Contain("protect 2");
    }

    [Fact]
    public void Parts_that_protect_less_than_the_original_are_incomplete()
    {
        var original = Entry(7, qty: 2.0);
        var after = new[] { Entry(8, qty: 0.5), Entry(9, qty: 0.5) };

        TpslSplitEvaluation eval = TpslSplitVerifier.Evaluate(original, after);

        eval.Verdict.Should().Be(TpslSplitVerdict.ProtectionIncomplete);
        eval.Detail.Should().Contain("protect 1 of 2");
    }

    [Fact]
    public void A_part_with_a_disabled_leg_is_incomplete()
    {
        var original = Entry(7, qty: 2.0);
        var after = new[] { Entry(8, qty: 1.0), Entry(9, qty: 1.0, sl: false) };

        TpslSplitEvaluation eval = TpslSplitVerifier.Evaluate(original, after);

        eval.Verdict.Should().Be(TpslSplitVerdict.ProtectionIncomplete);
        eval.Detail.Should().Contain("SL OFF").And.Contain("vs original 0.50%");
    }

    [Fact]
    public void Entries_on_the_same_symbol_but_another_entry_price_are_not_replacements()
    {
        var original = Entry(7, qty: 1.0, entryPrice: 100.0);
        var after = new[] { Entry(8, qty: 1.0, entryPrice: 123.0) };

        TpslSplitEvaluation eval = TpslSplitVerifier.Evaluate(original, after);

        eval.Verdict.Should().Be(TpslSplitVerdict.ProtectionMissing);
    }

    [Fact]
    public void Position_identity_prefers_the_join_key_when_the_book_uses_one()
    {
        var original = Entry(7, useJoinKey: true, joinKey: "J-1", entryPrice: 100.0);
        var after = new[]
        {
            Entry(8, qty: 0.5, useJoinKey: true, joinKey: "J-1", entryPrice: 100.0),
            Entry(9, qty: 0.5, useJoinKey: true, joinKey: "J-2", entryPrice: 100.0),
        };

        TpslSplitEvaluation eval = TpslSplitVerifier.Evaluate(original, after);

        // Only the J-1 part is correlated, and it protects half the quantity.
        eval.Verdict.Should().Be(TpslSplitVerdict.ProtectionIncomplete);
        eval.Evidence.Should().HaveCount(1);
    }
}
