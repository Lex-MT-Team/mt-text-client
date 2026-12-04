using System;
using System.Collections.Generic;
using System.Linq;

namespace MTTextClient.Commands;

/// <summary>
/// One TPSL book entry as the split/join read-back sees it.
/// </summary>
public readonly record struct TpslEntry(long Id, string Symbol, double Qty);

/// <summary>
/// Pure checks behind the <c>orders split</c> / <c>orders join</c> read-backs.
///
/// <para>Live on 2026-12-04 (binance-, bybit-, okx-server, CORE 0.7.26755): a split
/// of a TPSL order is APPLIED (1 TPSL → <c>count</c> TPSLs, same total qty) while the
/// core replies "Split order failed, could not find tpsl"; a join is applied while the
/// reply is empty. The reply text cannot be trusted either way, so both commands now
/// read the TPSL book before and after the send and judge by the book.</para>
///
/// <para>Scope is the order's symbol: only entries of that symbol are compared, so an
/// unrelated TPSL elsewhere cannot make or break the proof. A split must ADD entries,
/// a join must REMOVE entries, each must introduce at least one new id, and the
/// symbol's total qty must be unchanged (a close / fill would drop it).</para>
///
/// <para>Public only because the test project has no InternalsVisibleTo.</para>
/// </summary>
public static class TpslSplitJoinReadBack
{
    private const double QTY_TOLERANCE = 1e-6;

    /// <summary>The entries of <paramref name="symbol"/> (case-insensitive).</summary>
    public static IReadOnlyList<TpslEntry> ForSymbol(IEnumerable<TpslEntry> book, string symbol)
    {
        return book.Where(e => String.Equals(e.Symbol, symbol, StringComparison.OrdinalIgnoreCase)).ToList();
    }

    /// <summary>True when the symbol's TPSLs grew, a new id appeared, and the total qty held.</summary>
    public static bool SplitApplied(IReadOnlyList<TpslEntry> before, IReadOnlyList<TpslEntry> after)
    {
        return before.Count > 0 && after.Count > before.Count && HasNewId(before, after) && SameQty(before, after);
    }

    /// <summary>True when the symbol's TPSLs shrank (but not to zero), a new id appeared, and the total qty held.</summary>
    public static bool JoinApplied(IReadOnlyList<TpslEntry> before, IReadOnlyList<TpslEntry> after)
    {
        return after.Count > 0 && after.Count < before.Count && HasNewId(before, after) && SameQty(before, after);
    }

    private static bool HasNewId(IReadOnlyList<TpslEntry> before, IReadOnlyList<TpslEntry> after)
    {
        HashSet<long> old = new HashSet<long>(before.Select(e => e.Id));
        return after.Any(e => !old.Contains(e.Id));
    }

    private static bool SameQty(IReadOnlyList<TpslEntry> before, IReadOnlyList<TpslEntry> after)
    {
        double a = before.Sum(e => e.Qty);
        double b = after.Sum(e => e.Qty);
        return Math.Abs(a - b) <= QTY_TOLERANCE * Math.Max(1.0, Math.Abs(a));
    }
}
