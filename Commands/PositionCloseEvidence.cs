namespace MTTextClient.Commands;

public enum PositionCloseState
{
    Closed,
    StillOpen,
    ReadFailed,
}

/// <summary>
/// Panic closes a position through its TPSL entry. TPSL disappearance is the
/// first observation; it is not proof of a position close, because the same
/// entry also disappears when only the bracket is removed. A fresh position
/// book is the second observation. An open match wins over a failed read.
/// </summary>
public static class PositionCloseEvidence
{
    public static PositionCloseState Classify(bool readCompleted, int openMatches)
    {
        if (openMatches > 0)
        {
            return PositionCloseState.StillOpen;
        }

        return readCompleted
            ? PositionCloseState.Closed
            : PositionCloseState.ReadFailed;
    }
}
