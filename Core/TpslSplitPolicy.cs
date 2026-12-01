using System;
using System.Collections.Generic;

namespace MTTextClient.Core;

/// <summary>
/// Gate for the TPSL-split operation.
///
/// <para>A reproduced failure on a tested Core build shows that <c>SplitTPSL</c>
/// can delete the TPSL entry and write no replacement: the position stays open
/// with no take-profit and no stop-loss, while the operator is told the split
/// worked. A clearer error after that exposure fixes reporting only — the
/// position is already naked.</para>
///
/// <para>So the operation is withheld before the request leaves the client unless
/// the connected build has been positively proven safe with a disposable case
/// (split applied, all parts present, protected quantity conserved, enabled legs
/// identical). Nothing is on that list today: the only build we can test strips
/// protection.</para>
/// </summary>
public static class TpslSplitPolicy
{
    /// <summary>Domain code returned when the split is withheld.</summary>
    public const string WithheldCode = "protection_unsafe";

    /// <summary>
    /// Core builds with a disposable positive split case on record — split
    /// produced correlated, fully protected parts. Empty until such a case
    /// exists; add a build string only together with a recorded positive case.
    /// </summary>
    public static readonly IReadOnlyList<string> ProvenSafeBuilds = Array.Empty<string>();

    public static bool IsBuildProvenSafe(string? coreBuild)
    {
        if (string.IsNullOrWhiteSpace(coreBuild))
        {
            return false;
        }
        foreach (string safe in ProvenSafeBuilds)
        {
            if (string.Equals(safe, coreBuild.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }
        return false;
    }

    /// <summary>Human-readable reason, carried verbatim in the result message.</summary>
    public static string WithholdReason(string? coreBuild)
    {
        string seen = string.IsNullOrWhiteSpace(coreBuild)
            ? "the connected Core has not reported its build yet"
            : $"Core build {coreBuild.Trim()}";

        return $"{WithheldCode}: tpsl split withheld — {seen} is not on the proven-safe " +
               "list. On the tested build this request deletes the TPSL entry and creates " +
               "no protected replacement, leaving the position with no take-profit and no " +
               "stop-loss. Nothing was sent. Re-enable per build only after a disposable " +
               "case proves the parts survive with the original protected quantity and the " +
               "same enabled legs (TpslSplitPolicy.ProvenSafeBuilds).";
    }
}
