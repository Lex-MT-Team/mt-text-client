using System;
using System.Collections.Generic;
using System.Linq;

namespace MTTextClient.Commands;

/// <summary>
/// Pure checks behind the alert read-backs in <c>McpServer</c>.
///
/// <para>On this wire revision every alert mutation (save / delete / set-running)
/// replies with an EMPTY message, which <see cref="VendorReply"/> correctly refuses
/// to call proof. The only evidence is the alerts subscription book, so each
/// mutation re-reads it. Delete-by-id already did; delete-all and set-running did
/// not, so a change the core had applied came back <c>unconfirmed</c> / isError.</para>
///
/// <para>Public only because the test project has no InternalsVisibleTo.</para>
/// </summary>
public static class AlertReadBack
{
    /// <summary>
    /// The ids a mutation targets: the explicit list, or — for apply_to_all —
    /// every alert in the book captured BEFORE the send.
    /// </summary>
    public static IReadOnlyCollection<long> Targets(IReadOnlyCollection<long> ids, bool applyToAll,
        IEnumerable<long> bookIdsBeforeSend)
    {
        if (!applyToAll)
        {
            return ids;
        }
        return bookIdsBeforeSend.Distinct().ToList();
    }

    /// <summary>True when none of <paramref name="targets"/> is still in the book.</summary>
    public static bool AllGone(IReadOnlyCollection<long> targets, IEnumerable<long> bookIds)
    {
        HashSet<long> present = new HashSet<long>(bookIds);
        return targets.All(id => !present.Contains(id));
    }

    /// <summary>
    /// True when every target is in the book with the requested running state.
    /// A target missing from the book cannot be confirmed, so it fails the check.
    /// </summary>
    public static bool AllInRunningState(IReadOnlyCollection<long> targets,
        IEnumerable<(long Id, bool IsRunning)> book, bool running)
    {
        Dictionary<long, bool> state = new Dictionary<long, bool>();
        foreach ((long id, bool isRunning) in book)
        {
            state[id] = isRunning;
        }
        return targets.All(id => state.TryGetValue(id, out bool isRunning) && isRunning == running);
    }
}
