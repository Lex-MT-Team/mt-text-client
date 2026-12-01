using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace MTTextClient.Core;

public enum TpslSplitVerdict
{
    /// <summary>Fresh read shows correlated replacement parts with the original protection.</summary>
    Verified,
    /// <summary>Fresh read proves the original is gone and nothing replaced it.</summary>
    ProtectionMissing,
    /// <summary>Parts exist but the protected quantity or the enabled legs do not match.</summary>
    ProtectionIncomplete,
    /// <summary>The book did not change, or the read cannot be trusted as fresh.</summary>
    Unconfirmed,
}

public sealed record TpslSplitEvaluation(
    TpslSplitVerdict Verdict,
    string Detail,
    IReadOnlyList<string> Evidence);

/// <summary>
/// Correlates a TPSL split against the book that followed it.
///
/// <para>A wire acknowledgement, an unrelated list change, or the old id merely
/// disappearing do not prove a split: the tested Core build produces exactly that
/// while dropping the protection. Completion therefore requires evidence on the
/// affected position — replacement parts that carry the original protected
/// quantity and the same enabled legs.</para>
/// </summary>
public static class TpslSplitVerifier
{
    public static TpslSplitEvaluation Evaluate(
        TPSLPositionSnapshot original,
        IReadOnlyList<TPSLPositionSnapshot> afterBook,
        double qtyTolerance = 1e-6,
        float percentTolerance = 0.01f)
    {
        var parts = afterBook.Where(p => IsCorrelated(original, p)).ToList();

        if (parts.Count == 0)
        {
            return new TpslSplitEvaluation(
                TpslSplitVerdict.ProtectionMissing,
                $"protection_missing: no TPSL entry for {Identity(original)} after the split",
                Array.Empty<string>());
        }

        // The only entry left is the original, unchanged: the request did nothing.
        if (parts.Count == 1 && parts[0].Id == original.Id
            && Math.Abs(parts[0].Qty - original.Qty) <= Math.Max(1e-9, Math.Abs(original.Qty) * qtyTolerance))
        {
            return new TpslSplitEvaluation(
                TpslSplitVerdict.Unconfirmed,
                $"unconfirmed: {Identity(original)} is unchanged in the book — cannot tell an " +
                "in-flight split from a rejected one",
                new[] { EvidenceLine(parts[0]) });
        }

        double totalQty = parts.Sum(p => p.Qty);
        double tolerance = Math.Max(1e-9, Math.Abs(original.Qty) * qtyTolerance);
        if (Math.Abs(totalQty - original.Qty) > tolerance)
        {
            return new TpslSplitEvaluation(
                TpslSplitVerdict.ProtectionIncomplete,
                $"protection_incomplete: parts on {Identity(original)} protect " +
                $"{totalQty.ToString("0.########", CultureInfo.InvariantCulture)} of " +
                $"{original.Qty.ToString("0.########", CultureInfo.InvariantCulture)}",
                parts.Select(EvidenceLine).ToList());
        }

        var mismatches = new List<string>();
        foreach (TPSLPositionSnapshot part in parts)
        {
            if (part.TakeProfitEnabled != original.TakeProfitEnabled
                || Math.Abs(part.TakeProfitPercent - original.TakeProfitPercent) > percentTolerance)
            {
                mismatches.Add(
                    $"id {part.Id}: TP {(part.TakeProfitEnabled ? part.TakeProfitPercent.ToString("F2", CultureInfo.InvariantCulture) + "%" : "OFF")} " +
                    $"vs original {(original.TakeProfitEnabled ? original.TakeProfitPercent.ToString("F2", CultureInfo.InvariantCulture) + "%" : "OFF")}");
            }
            if (part.StopLossEnabled != original.StopLossEnabled
                || Math.Abs(part.StopLossPercent - original.StopLossPercent) > percentTolerance)
            {
                mismatches.Add(
                    $"id {part.Id}: SL {(part.StopLossEnabled ? part.StopLossPercent.ToString("F2", CultureInfo.InvariantCulture) + "%" : "OFF")} " +
                    $"vs original {(original.StopLossEnabled ? original.StopLossPercent.ToString("F2", CultureInfo.InvariantCulture) + "%" : "OFF")}");
            }
            if (part.TrailingEnabled != original.TrailingEnabled
                || Math.Abs(part.TrailingSpread - original.TrailingSpread) > percentTolerance)
            {
                mismatches.Add($"id {part.Id}: trailing differs from the original");
            }
        }

        if (mismatches.Count > 0)
        {
            return new TpslSplitEvaluation(
                TpslSplitVerdict.ProtectionIncomplete,
                "protection_incomplete: replacement legs do not match the original — " +
                string.Join("; ", mismatches),
                parts.Select(EvidenceLine).ToList());
        }

        return new TpslSplitEvaluation(
            TpslSplitVerdict.Verified,
            $"verified: {parts.Count} part(s) protect {totalQty.ToString("0.########", CultureInfo.InvariantCulture)} " +
            $"of the original {original.Qty.ToString("0.########", CultureInfo.InvariantCulture)} on {Identity(original)} " +
            "with the same enabled legs",
            parts.Select(EvidenceLine).ToList());
    }

    /// <summary>
    /// Two entries belong to the same position when symbol, side and market match
    /// and the position identity agrees: the join key when the book uses one,
    /// otherwise the entry price the parts were created from.
    /// </summary>
    private static bool IsCorrelated(TPSLPositionSnapshot a, TPSLPositionSnapshot b)
    {
        if (!string.Equals(a.Symbol, b.Symbol, StringComparison.OrdinalIgnoreCase)
            || a.Side != b.Side
            || a.MarketType != b.MarketType)
        {
            return false;
        }

        if (a.UseJoinKey && !string.IsNullOrEmpty(a.JoinKey))
        {
            return string.Equals(a.JoinKey, b.JoinKey, StringComparison.Ordinal);
        }

        double scale = Math.Max(1.0, Math.Abs(a.EntryPrice));
        return Math.Abs(a.EntryPrice - b.EntryPrice) <= scale * 1e-9;
    }

    private static string Identity(TPSLPositionSnapshot p)
        => $"{p.Symbol} {p.Side} {p.MarketType} entry {p.EntryPrice.ToString("0.########", CultureInfo.InvariantCulture)}";

    private static string EvidenceLine(TPSLPositionSnapshot p)
        => $"id {p.Id}: qty {p.Qty.ToString("0.########", CultureInfo.InvariantCulture)}, " +
           $"TP {(p.TakeProfitEnabled ? p.TakeProfitPercent.ToString("F2", CultureInfo.InvariantCulture) + "%" : "OFF")}, " +
           $"SL {(p.StopLossEnabled ? p.StopLossPercent.ToString("F2", CultureInfo.InvariantCulture) + "%" : "OFF")}, " +
           $"split {p.SplitCount}x{p.SplitPercentage.ToString("F1", CultureInfo.InvariantCulture)}%";
}
