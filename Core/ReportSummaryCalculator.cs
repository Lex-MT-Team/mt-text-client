using System;
using System.Collections.Generic;
using System.Linq;
using MTShared.Network;
using MTShared.Types;

namespace MTTextClient.Core;

/// <summary>One report row reduced to what the summary needs.</summary>
public readonly record struct ReportLedgerRow(
    bool IsFunding,
    double TotalUsdt,
    double GrossUsdt,
    double CommissionUsdt,
    double NotionalUsdt);

public sealed record ReportSummary(
    int LedgerRows,
    int TradeRows,
    int FundingRows,
    int Wins,
    int Losses,
    int Breakeven,
    double NetPnlUsdt,
    double GrossPnlUsdt,
    double FeesUsdt,
    double FundingUsdt,
    double WinRate,
    double AvgPnlUsdt,
    double AvgOrderUsdt,
    double BestTradeUsdt,
    double WorstTradeUsdt,
    double VolumeUsdt)
{
    public static ReportSummary Empty { get; } = new(
        0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0);
}

/// <summary>
/// Funding rows are ledger entries, not trades: their amount is part of
/// net P&amp;L exactly once, they stay visible in raw rows, and they are excluded
/// from trade counts, wins/losses, the win-rate denominator and trade averages.
///
/// <para>One rule, used by the live summary, the stored summaries and the
/// structured query, so the same rows cannot be classified differently in two
/// surfaces.</para>
/// </summary>
public static class ReportSummaryCalculator
{
    /// <summary>The vendor's close reason is preserved; funding rows are FUNDING_FEE.</summary>
    public static bool IsFunding(ReportData row) => row.closedBy == ReportClosedByType.FUNDING_FEE;

    public static ReportSummary FromReports(IEnumerable<ReportData> reports)
        => Compute(reports.Select(r => new ReportLedgerRow(
            IsFunding(r), r.totalUSDT, r.profitUSDT, r.commissionUSDT, r.executedQtyUSDT)));

    public static ReportSummary Compute(IEnumerable<ReportLedgerRow> rows)
    {
        List<ReportLedgerRow> all = rows.ToList();
        if (all.Count == 0)
        {
            return ReportSummary.Empty;
        }

        List<ReportLedgerRow> trades = all.Where(r => !r.IsFunding).ToList();
        List<ReportLedgerRow> funding = all.Where(r => r.IsFunding).ToList();

        double net = all.Sum(r => r.TotalUsdt);
        double gross = trades.Sum(r => r.GrossUsdt);
        double fees = trades.Sum(r => r.CommissionUsdt);
        double fundingTotal = funding.Sum(r => r.TotalUsdt);
        double volume = trades.Sum(r => r.NotionalUsdt);

        int wins = trades.Count(r => r.TotalUsdt > 0);
        int losses = trades.Count(r => r.TotalUsdt < 0);
        int breakeven = trades.Count(r => r.TotalUsdt == 0);

        double best = trades.Count > 0 ? trades.Max(r => r.TotalUsdt) : 0;
        double worst = trades.Count > 0 ? trades.Min(r => r.TotalUsdt) : 0;

        return new ReportSummary(
            LedgerRows: all.Count,
            TradeRows: trades.Count,
            FundingRows: funding.Count,
            Wins: wins,
            Losses: losses,
            Breakeven: breakeven,
            NetPnlUsdt: net,
            GrossPnlUsdt: gross,
            FeesUsdt: fees,
            FundingUsdt: fundingTotal,
            WinRate: trades.Count > 0 ? (double)wins / trades.Count * 100 : 0,
            // Trade averages are trade-only: funding is a ledger entry, not a trade.
            AvgPnlUsdt: trades.Count > 0 ? trades.Sum(r => r.TotalUsdt) / trades.Count : 0,
            AvgOrderUsdt: trades.Count > 0 ? volume / trades.Count : 0,
            BestTradeUsdt: best,
            WorstTradeUsdt: worst,
            VolumeUsdt: volume);
    }
}
