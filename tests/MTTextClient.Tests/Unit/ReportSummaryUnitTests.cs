using FluentAssertions;
using MTTextClient.Core;
using MTTextClient.Tests.Infrastructure;
using Xunit;

namespace MTTextClient.Tests.Unit;

/// <summary>
/// Funding is a ledger entry, not a trade. The acceptance example is the
/// plan's: one +2.00 trade and one -0.03 funding row give 2 ledger rows, 1
/// trade, 1 win, 0 losses, 100% win rate and +1.97 net.
/// </summary>
[Trait("Category", TraitCategories.Unit)]
public sealed class ReportSummaryUnitTests
{
    private static ReportLedgerRow Trade(double total) => new(false, total, total, 0.10, 100.0);

    private static ReportLedgerRow Funding(double total) => new(true, total, 0, 0, 0);

    [Fact]
    public void Funding_is_in_net_pnl_once_and_out_of_the_trade_statistics()
    {
        ReportSummary s = ReportSummaryCalculator.Compute(new[]
        {
            Trade(2.00),
            Funding(-0.03),
        });

        s.LedgerRows.Should().Be(2);
        s.TradeRows.Should().Be(1);
        s.FundingRows.Should().Be(1);
        s.Wins.Should().Be(1);
        s.Losses.Should().Be(0);
        s.WinRate.Should().Be(100);
        s.NetPnlUsdt.Should().BeApproximately(1.97, 1e-9);
        s.FundingUsdt.Should().BeApproximately(-0.03, 1e-9);
        s.AvgPnlUsdt.Should().BeApproximately(2.00, 1e-9);
    }

    [Fact]
    public void A_funding_only_interval_has_no_trades_and_no_division_by_zero()
    {
        ReportSummary s = ReportSummaryCalculator.Compute(new[] { Funding(-0.03) });

        s.TradeRows.Should().Be(0);
        s.Wins.Should().Be(0);
        s.Losses.Should().Be(0);
        s.WinRate.Should().Be(0);
        s.AvgPnlUsdt.Should().Be(0);
        s.AvgOrderUsdt.Should().Be(0);
        s.BestTradeUsdt.Should().Be(0);
        s.WorstTradeUsdt.Should().Be(0);
        s.NetPnlUsdt.Should().BeApproximately(-0.03, 1e-9);
    }

    [Fact]
    public void Funding_never_counts_as_a_loss_even_when_negative()
    {
        ReportSummary s = ReportSummaryCalculator.Compute(new[]
        {
            Trade(1.00),
            Trade(-0.50),
            Funding(-0.25),
            Funding(-0.25),
        });

        s.Wins.Should().Be(1);
        s.Losses.Should().Be(1);
        s.WinRate.Should().Be(50);
        s.NetPnlUsdt.Should().BeApproximately(0.00, 1e-9);
    }

    [Fact]
    public void Trade_averages_use_trade_rows_only()
    {
        ReportSummary s = ReportSummaryCalculator.Compute(new[]
        {
            Trade(10.0),
            Trade(30.0),
            Funding(5.0),
        });

        // (10 + 30) net over 2 trades, not 45 over 3 rows.
        s.AvgPnlUsdt.Should().BeApproximately(20.0, 1e-9);
        s.AvgOrderUsdt.Should().BeApproximately(100.0, 1e-9);
    }

    [Fact]
    public void Breakeven_trades_stay_in_the_denominator()
    {
        ReportSummary s = ReportSummaryCalculator.Compute(new[]
        {
            Trade(2.0),
            Trade(0.0),
        });

        s.Wins.Should().Be(1);
        s.Breakeven.Should().Be(1);
        s.WinRate.Should().Be(50);
    }

    [Fact]
    public void An_empty_set_reports_zeros()
    {
        ReportSummary s = ReportSummaryCalculator.Compute(System.Array.Empty<ReportLedgerRow>());

        s.Should().Be(ReportSummary.Empty);
    }
}
