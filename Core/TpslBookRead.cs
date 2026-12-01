namespace MTTextClient.Core;

/// <summary>
/// The one definition of "a TPSL list arrived for this call". A refresh that
/// timed out, a link that dropped, or a store cleared by a disconnect is no
/// read at all — it can never stand in for an empty book.
/// </summary>
internal static class TpslBookRead
{
    /// <summary>Force a fresh TPSL read and report whether this call produced
    /// a list that the store still holds.</summary>
    public static bool TryRead(CoreConnection conn, int timeoutMs)
    {
        if (!conn.ForceRefreshTPSL(timeoutMs))
        {
            return false;
        }
        return StillHeld(conn);
    }

    /// <summary>Re-check after a lookup so a disconnect that clears the store
    /// mid-read cannot be mistaken for an absent entry. The list must also
    /// have reached a quiet window: a segmented initial list without a wire
    /// terminator cannot prove absence until the last segment has settled.</summary>
    public static bool StillHeld(CoreConnection conn)
    {
        TPSLStore? store = conn.TPSLStore;
        return store?.HasData == true && conn.IsConnected && conn.LastTpslReadSettled;
    }

    /// <summary>
    /// Confirm that an entry is absent from two consecutive settled reads with
    /// the same id set. One settled read is not enough: a segmented initial
    /// list can expose its early segment before the rest arrives. A changing
    /// set or an unsettled read returns false, and the caller must keep the
    /// outcome unconfirmed.
    /// </summary>
    public static bool ConfirmAbsent(CoreConnection conn, long id, int timeoutMs)
    {
        string? first = conn.LastTpslReadFingerprint;
        if (first == null || conn.TPSLStore?.GetById(id) != null)
        {
            return false;
        }
        if (!conn.ForceRefreshTPSL(timeoutMs))
        {
            return false;
        }
        return conn.LastTpslReadSettled
            && conn.LastTpslReadFingerprint == first
            && conn.TPSLStore?.GetById(id) == null;
    }
}
