using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using MTShared;
using MTShared.Network;
using MTShared.Types;

namespace MTTextClient.Core;

/// <summary>
/// Prerequisites an algorithm must satisfy before a START can mean anything.
/// The core resolves the algorithm from its own store, so a row whose
/// market or symbol never resolved can report running while doing no work.
///
/// <para>Scanner groups (signatures SG / VG / AG / BG / DG, legacy DSG) legitimately keep the parent
/// row symbol-less; they are reported as a scanner, not as a failure.</para>
///
/// <para>Filter binding is not carried on this wire revision's algorithm row, so
/// this type reports that as unknown instead of inventing a count.</para>
/// </summary>
public sealed record AlgoPrerequisite(
    long Id,
    string Name,
    bool SymbolResolved,
    bool MarketResolved,
    bool ScannerGroup,
    bool Ready,
    IReadOnlyList<string> Blockers,
    IReadOnlyList<string> Notes,
    string Detail)
{
    public static AlgoPrerequisite Describe(AlgorithmData algo)
    {
        if (algo == null) throw new ArgumentNullException(nameof(algo));

        bool symbolResolved = !string.IsNullOrWhiteSpace(algo.symbol);
        int marketValue = (int)algo.marketType;
        bool marketResolved = marketValue != 0 &&
                              !string.Equals(algo.marketType.ToString(), "UNKNOWN", StringComparison.OrdinalIgnoreCase);

        // Keyed on signature, not groupType: a single VA/AV/BA shares its
        // group's groupType and must still pass the symbol+market check.
        bool scannerGroup = AlgoTypeNames.IsScannerSignature(algo.signature);

        var blockers = new List<string>();
        var notes = new List<string>();

        if (scannerGroup)
        {
            notes.Add("scanner group: the parent row may stay symbol/market unresolved while it runs");
        }
        else if (algo.isTradingAlgo)
        {
            if (!symbolResolved) blockers.Add("symbol unresolved");
            if (!marketResolved) blockers.Add($"market unresolved ({(int)algo.marketType})");
        }

        notes.Add("filter binding is not carried on this wire revision — binding count unknown");

        bool ready = blockers.Count == 0;
        string detail = ready
            ? $"prerequisites met: symbol={algo.symbol}, market={algo.marketType}"
            : $"prerequisites NOT met: {string.Join(", ", blockers)}";

        return new AlgoPrerequisite(algo.id, algo.name, symbolResolved, marketResolved, scannerGroup,
            ready, blockers, notes, detail);
    }
}

/// <summary>
/// Algorithm type catalog: maps signature codes to the Core-internal type
/// names, classifies scanner (group) signatures, and resolves an instance's
/// display name. Lives in Core so both the commands and
/// <see cref="AlgoPrerequisite"/> consume it without a Core -> Commands edge.
///
/// <para>Core uses AlgorithmData.name as the type identifier in a switch
/// statement to instantiate the correct algorithm class. If name doesn't match
/// exactly, the algo silently fails to start (null algorithm, no error).</para>
///
/// <para>Public only because the test project has no InternalsVisibleTo.</para>
/// </summary>
public static class AlgoTypeNames
{
    private static readonly Dictionary<string, string> SignatureToName = new(StringComparer.OrdinalIgnoreCase)
    {
        ["SA"] = "Shot",
        ["SG"] = "Shots Group",
        ["DS"] = "Depth Shot",
        ["DG"] = "Depth Shots Group",
        ["DSG"] = "Depth Shots Group",  // legacy signature, kept for older rows
        ["MW"] = "Markets Watcher",
        ["AV"] = "Averages",
        ["AG"] = "Averages Group",
        ["VA"] = "Vector",
        ["VE"] = "Vector",              // legacy signature, kept for older rows
        ["VG"] = "Vector Group",
        ["SI"] = "Signal",
        ["MS"] = "Markets Saver",
        ["BA"] = "Shot Detect",
        ["BG"] = "Shot Detect Group",
    };

    private static readonly HashSet<string> CoreTypeNames =
        new(SignatureToName.Values, StringComparer.Ordinal);

    // Signature -> group type (family). Current signatures first; legacy ones
    // (VE, DSG) are accepted as selectors for older rows but never advertised.
    private static readonly (string Signature, AlgorithmGroupType GroupType, bool Legacy)[] SignatureFamilies =
    {
        ("SA", AlgorithmGroupType.SHOTS, false),       ("SG", AlgorithmGroupType.SHOTS, false),
        ("BA", AlgorithmGroupType.SHOT_DETECT, false), ("BG", AlgorithmGroupType.SHOT_DETECT, false),
        ("AV", AlgorithmGroupType.AVERAGES, false),    ("AG", AlgorithmGroupType.AVERAGES, false),
        ("VA", AlgorithmGroupType.VECTOR, false),      ("VG", AlgorithmGroupType.VECTOR, false),
        ("VE", AlgorithmGroupType.VECTOR, true),
        ("DS", AlgorithmGroupType.DEPTHSHOTS, false),  ("DG", AlgorithmGroupType.DEPTHSHOTS, false),
        ("DSG", AlgorithmGroupType.DEPTHSHOTS, true),
        ("MW", AlgorithmGroupType.WATCHERS, false),
        ("SI", AlgorithmGroupType.SIGNALS, false),
        ("MS", AlgorithmGroupType.SAVER, false),
    };

    /// <summary>The current (non-legacy) signatures of a group type, e.g.
    /// VECTOR -> [VA, VG]. Empty for a type the catalog does not know.</summary>
    public static IReadOnlyList<string> SignaturesFor(AlgorithmGroupType groupType)
        => SignatureFamilies.Where(f => f.GroupType == groupType && !f.Legacy).Select(f => f.Signature).ToList();

    /// <summary>True when <paramref name="signature"/> (current or legacy)
    /// belongs to <paramref name="groupType"/>.</summary>
    public static bool IsSignatureOf(AlgorithmGroupType groupType, string? signature)
        => signature != null && SignatureFamilies.Any(f =>
               f.GroupType == groupType && string.Equals(f.Signature, signature, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// True when a group type has BOTH a single and a group (scanner)
    /// signature (SHOTS SA/SG, SHOT_DETECT BA/BG, AVERAGES AV/AG, VECTOR VA/VG,
    /// DEPTHSHOTS DS/DG). Auto-discovery by group type alone is ambiguous for
    /// these, so a signature must be given.
    /// </summary>
    public static bool RequiresSignature(AlgorithmGroupType groupType)
    {
        IReadOnlyList<string> sigs = SignaturesFor(groupType);
        return sigs.Any(IsScannerSignature) && sigs.Any(s => !IsScannerSignature(s));
    }

    // Group (scanner) signatures. The parent row of a group legitimately stays
    // symbol/market-less while the per-market work runs underneath it. Keyed on
    // SIGNATURE, not groupType: groupType is the family (AVERAGES, VECTOR, ...)
    // and is shared by the single algo and its group, so it cannot tell VA
    // from VG or AV from AG. Singles (SA, VA, AV, BA, DS, ...) are NOT scanners.
    private static readonly HashSet<string> ScannerSignatures =
        new(StringComparer.OrdinalIgnoreCase) { "SG", "VG", "AG", "BG", "DG", "DSG" };

    // Template descriptions are localization keys of the form
    // "mt-algo-<type>-description-lbl" (templates/algoConfigs.json), i.e. a
    // type-level caption the GUI translates, not an instance label.
    private static readonly Regex LocalizationKey =
        new("^mt-algo-.*-lbl$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>
    /// Resolves the Core-internal algorithm type name from a signature code.
    /// Returns null if the signature is unknown.
    /// </summary>
    public static string? Resolve(string? signature)
        => signature != null && SignatureToName.TryGetValue(signature, out string? name) ? name : null;

    /// <summary>
    /// True when <paramref name="name"/> is one of the type names MTCore's
    /// algorithm factory switches on. A stored name that fails this check
    /// cannot be instantiated: the factory falls through and returns null
    /// without raising an error.
    /// </summary>
    public static bool IsCoreTypeName(string? name)
        => name != null && CoreTypeNames.Contains(name);

    /// <summary>
    /// Case- and whitespace-insensitive core type-name check for labels. The
    /// factory check above stays Ordinal; this one only decides whether a
    /// string would be mistaken for a type name in listings/duplicate checks.
    /// </summary>
    public static bool IsCoreTypeNameIgnoreCase(string? name)
    {
        if (name == null) return false;
        string normalized = string.Join(" ", name.Split(' ', StringSplitOptions.RemoveEmptyEntries));
        return CoreTypeNames.Any(n => string.Equals(n, normalized, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// True when <paramref name="signature"/> is a group/scanner signature
    /// (SG, VG, AG, BG, DG, legacy DSG) exempt from the single-symbol+market check.
    /// </summary>
    public static bool IsScannerSignature(string? signature)
        => signature != null && ScannerSignatures.Contains(signature);

    /// <summary>True when <paramref name="text"/> has the localization-key
    /// shape <c>mt-algo-*-lbl</c> (a type caption, never an instance label).</summary>
    public static bool IsLocalizationKey(string? text)
        => text != null && LocalizationKey.IsMatch(text.Trim());

    /// <summary>
    /// True for a value the client never shows as an instance label: anything
    /// with the <c>mt-algo-</c> prefix — the <c>mt-algo-*-lbl</c> localization
    /// keys and the synthetic <c>mt-algo-XXXX</c> literals alike. Shared by the
    /// list view, the display-name resolver and the create/rename guards.
    /// </summary>
    public static bool IsHiddenLabel(string? text)
        => text != null && text.Trim().StartsWith("mt-algo-", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// True when <paramref name="value"/> would be read as a command flag: it
    /// starts with '-' or contains "--" anywhere. The ONE predicate shared by
    /// the MCP gateway (<c>McpServer.IsFlagShapedName</c>) and the
    /// <c>algos create</c> handler guard, so both reject the same values
    /// ("a--b", "Vector --no-dry-run") while a single inner hyphen ("BTC-5m")
    /// stays valid.
    /// </summary>
    public static bool IsFlagShaped(string value)
        => value.StartsWith('-') || value.Contains("--", StringComparison.Ordinal);

    /// <summary>Neutral list label for a row with no user label and no known signature.</summary>
    public const string UnlabeledDisplayName = "(unlabeled)";

    /// <summary>
    /// The value of the row's <c>info</c> argument (the GUI's per-instance
    /// label field inside argsJson), trimmed, or null when absent/empty.
    /// </summary>
    public static string? InfoOf(AlgorithmData algo)
    {
        AlgorithmConfig? config = AlgorithmStore.ParseConfig(algo);
        if (config?.Parameters == null) return null;
        foreach (AlgorithmParameter parameter in config.Parameters)
        {
            if (!string.Equals(parameter.Key, "info", StringComparison.OrdinalIgnoreCase)) continue;
            string? value = parameter.DisplayValue?.Trim();
            return string.IsNullOrEmpty(value) ? null : value;
        }
        return null;
    }

    /// <summary>
    /// The instance display name of <paramref name="algo"/> — the ONE resolver
    /// shared by the list/info views, create (duplicate detection) and rename:
    /// <list type="number">
    ///   <item>the <c>info</c> argument, unless hidden (<see cref="IsHiddenLabel"/>);</item>
    ///   <item>otherwise <c>description</c>, unless hidden;</item>
    ///   <item>otherwise a legacy <c>name</c> — only when it is not hidden and
    ///         not the canonical type name for the row's signature (a legacy
    ///         row whose display label was written into <c>name</c>);</item>
    ///   <item>otherwise null — canonical type names are never user labels.</item>
    /// </list>
    /// </summary>
    public static string? DisplayNameOf(AlgorithmData algo)
    {
        if (algo == null) throw new ArgumentNullException(nameof(algo));

        string? info = InfoOf(algo);
        if (!string.IsNullOrEmpty(info) && !IsHiddenLabel(info))
            return info;

        string? description = algo.description?.Trim();
        if (!string.IsNullOrEmpty(description) && !IsHiddenLabel(description))
            return description;

        string? name = algo.name?.Trim();
        if (string.IsNullOrEmpty(name) || IsHiddenLabel(name)) return null;
        string? canonical = Resolve(algo.signature);
        bool isCanonical = canonical != null
            ? string.Equals(name, canonical, StringComparison.OrdinalIgnoreCase)
            : IsCoreTypeNameIgnoreCase(name);
        return isCanonical ? null : name;
    }

    /// <summary>
    /// First row whose <see cref="DisplayNameOf"/> equals
    /// <paramref name="displayName"/> (case-insensitive), or null.
    /// </summary>
    public static AlgorithmData? FindByDisplayName(IEnumerable<AlgorithmData> algos, string displayName)
    {
        foreach (AlgorithmData algo in algos)
        {
            if (string.Equals(DisplayNameOf(algo), displayName.Trim(), StringComparison.OrdinalIgnoreCase))
                return algo;
        }
        return null;
    }
}
