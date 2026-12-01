using System;
using System.Collections.Generic;
using System.Linq;

namespace MTTextClient.Core;

/// <summary>
/// One typed view of a profile's auto-stop filters, shared by the fleet and the
/// per-profile command.
///
/// <para>Rounds ago the fleet view read the legacy settings blob
/// (<c>AutoStopAlgorithm.Balance.Filters</c>) while the profile view read the
/// AUTO_STOP subscription store; the vendor removed the blob, so the two views
/// could disagree about the same profile. Counting happens here once.</para>
///
/// <para><see cref="Known"/> is false when the store has never received a
/// snapshot: that is unknown, not zero, and it must not render as "none
/// configured".</para>
/// </summary>
public sealed record AutoStopProfileSummary(
    string Profile,
    bool Known,
    int ConfiguredBalance,
    int RunningBalance,
    int ConfiguredReports,
    int RunningReports,
    string FilterKind,
    DateTime? FreshnessUtc,
    string Detail)
{
    public int ConfiguredTotal => ConfiguredBalance + ConfiguredReports;
    public int RunningTotal => RunningBalance + RunningReports;

    public static AutoStopProfileSummary Unread(string profile) => new(
        profile, false, 0, 0, 0, 0, "unknown", null,
        "auto-stop store has no snapshot for this profile yet — count unknown, not zero");
}

public static class AutoStopSummaries
{
    public static AutoStopProfileSummary From(string profile, AutoStopStore? store)
    {
        if (store == null || !store.HasData)
        {
            return AutoStopProfileSummary.Unread(profile);
        }

        IReadOnlyList<MTShared.Network.AutoStopOnBalanceData> balance = store.Balance;
        IReadOnlyList<MTShared.Network.AutoStopOnReportsData> reports = store.Reports;

        int runningBalance = balance.Count(a => a.isRunning);
        int runningReports = reports.Count(r => r.isRunning);

        string kind = balance.Count > 0 && reports.Count > 0 ? "both"
            : balance.Count > 0 ? "balance"
            : reports.Count > 0 ? "report"
            : "none";

        string detail =
            $"{balance.Count} balance ({runningBalance} running), {reports.Count} report ({runningReports} running)";

        return new AutoStopProfileSummary(
            profile, true,
            balance.Count, runningBalance,
            reports.Count, runningReports,
            kind,
            store.LastUpdateUtc == default ? null : store.LastUpdateUtc,
            detail);
    }
}
