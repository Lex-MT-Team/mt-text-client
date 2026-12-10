using System.Collections.Generic;
using FluentAssertions;
using MTTextClient.Commands;
using Xunit;

namespace MTTextClient.Tests.Unit;

public sealed class TpslSplitJoinReadBackUnitTests
{
    private static List<TpslEntry> Book(params (long Id, string Symbol, double Qty)[] entries)
    {
        List<TpslEntry> list = new List<TpslEntry>();
        foreach ((long id, string symbol, double qty) in entries)
        {
            list.Add(new TpslEntry(id, symbol, qty));
        }
        return list;
    }

    [Fact]
    [Trait("Category", "Unit")]
    public void ForSymbol_keeps_only_the_orders_symbol_case_insensitively()
    {
        List<TpslEntry> book = Book((1, "avaxusdt", 20), (2, "btcusdt", 1), (3, "AVAXUSDT", 5));
        TpslSplitJoinReadBack.ForSymbol(book, "AvaxUsdt").Should().HaveCount(2);
    }

    [Fact]
    [Trait("Category", "Unit")]
    public void Split_is_confirmed_by_more_entries_with_a_new_id_and_the_same_qty()
    {
        // live shape: 1 TPSL of 20 → 3 TPSLs 6/6/8 with new ids
        List<TpslEntry> before = Book((100, "avaxusdt", 20));
        List<TpslEntry> after = Book((101, "avaxusdt", 6), (102, "avaxusdt", 6), (103, "avaxusdt", 8));
        TpslSplitJoinReadBack.SplitApplied(before, after).Should().BeTrue();
    }

    [Fact]
    [Trait("Category", "Unit")]
    public void Split_is_not_confirmed_by_an_unchanged_or_recreated_book()
    {
        List<TpslEntry> before = Book((100, "ach-usdt-swap", 100));
        // unchanged
        TpslSplitJoinReadBack.SplitApplied(before, before).Should().BeFalse();
        // re-created with a new id but NOT split (live: OKX qty below 3 × step)
        TpslSplitJoinReadBack.SplitApplied(before, Book((101, "ach-usdt-swap", 100))).Should().BeFalse();
        // position closed (book emptied)
        TpslSplitJoinReadBack.SplitApplied(before, Book()).Should().BeFalse();
        // no TPSL to start with
        TpslSplitJoinReadBack.SplitApplied(Book(), Book((1, "x", 1), (2, "x", 1))).Should().BeFalse();
    }

    [Fact]
    [Trait("Category", "Unit")]
    public void Split_is_not_confirmed_when_the_total_qty_changed()
    {
        List<TpslEntry> before = Book((100, "avaxusdt", 20));
        List<TpslEntry> after = Book((101, "avaxusdt", 6), (102, "avaxusdt", 6));
        TpslSplitJoinReadBack.SplitApplied(before, after).Should().BeFalse();
    }

    [Fact]
    [Trait("Category", "Unit")]
    public void Join_is_confirmed_by_fewer_entries_with_a_new_id_and_the_same_qty()
    {
        List<TpslEntry> before = Book((101, "avaxusdt", 6.6), (102, "avaxusdt", 6.6), (103, "avaxusdt", 6.8));
        TpslSplitJoinReadBack.JoinApplied(before, Book((104, "avaxusdt", 20))).Should().BeTrue();
    }

    [Fact]
    [Trait("Category", "Unit")]
    public void Join_is_not_confirmed_by_nothing_to_join_or_a_closed_position()
    {
        List<TpslEntry> single = Book((100, "avaxusdt", 20));
        TpslSplitJoinReadBack.JoinApplied(single, single).Should().BeFalse();
        List<TpslEntry> three = Book((101, "avaxusdt", 6), (102, "avaxusdt", 6), (103, "avaxusdt", 8));
        TpslSplitJoinReadBack.JoinApplied(three, Book()).Should().BeFalse();
        // fewer entries but no new id: a part was closed / filled, not joined
        TpslSplitJoinReadBack.JoinApplied(three, Book((101, "avaxusdt", 6), (102, "avaxusdt", 6))).Should().BeFalse();
    }
}
