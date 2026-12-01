using System.Collections.Generic;
using MTShared.Network;

namespace MTTextClient.Core;

public enum ReportRowsOutcome
{
    /// <summary>The reply was read and contains no rows at all.</summary>
    Empty,

    /// <summary>The reply was read and at least one row is usable.</summary>
    Readable,

    /// <summary>The reply carries rows, but every one is null.</summary>
    AllUnreadable,
}

/// <summary>
/// One filter for wire-decoded report rows. A list can contain null elements
/// when the connected core's wire layout differs from the pinned assemblies;
/// sorting or exporting such a list dereferences null. Every reports surface
/// (query, CSV export, MCP) uses this filter so the same reply yields the same
/// readable rows and the same dropped count.
/// </summary>
public static class ReportRows
{
    public static ReportRowsOutcome Classify(
        IReadOnlyList<ReportData>? rows, out List<ReportData> readable, out int dropped)
    {
        readable = Readable(rows, out dropped);
        if (readable.Count > 0)
        {
            return ReportRowsOutcome.Readable;
        }

        return rows is { Count: > 0 }
            ? ReportRowsOutcome.AllUnreadable
            : ReportRowsOutcome.Empty;
    }

    public static List<ReportData> Readable(IReadOnlyList<ReportData>? rows, out int dropped)
    {
        dropped = 0;
        var readable = new List<ReportData>(rows?.Count ?? 0);
        if (rows == null)
        {
            return readable;
        }

        for (int i = 0; i < rows.Count; i++)
        {
            ReportData? row = rows[i];
            if (row == null)
            {
                dropped++;
                continue;
            }

            readable.Add(row);
        }

        return readable;
    }
}
