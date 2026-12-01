namespace MTTextClient.Commands;

/// <summary>
/// Overall state of a bulk request made of independent writes (one per market,
/// position or group). Rows keep their own evidence; this type only decides
/// whether the aggregate may claim success.
/// </summary>
public enum BulkWriteState
{
    NoChange,
    Applied,
    Partial,
    Unconfirmed,
    Failed,
}

/// <summary>
/// Aggregates per-row outcomes without erasing them. A timeout is an unknown
/// outcome, not a failed write: the request may have reached Core. Therefore
/// zero applied + any timeout is <c>unconfirmed</c>, while zero applied and only
/// explicit rejections is <c>bulk_failed</c>. Applied rows plus unknowns stay a
/// partial success with the counts visible.
/// </summary>
public sealed class BulkWriteSummary
{
    private BulkWriteSummary(
        BulkWriteState state,
        bool success,
        string? code,
        string message,
        object? data)
    {
        State = state;
        Success = success;
        Code = code;
        Message = message;
        Data = data;
    }

    public BulkWriteState State { get; }
    public bool Success { get; }
    public string? Code { get; }
    public string Message { get; }
    public object? Data { get; }

    public static BulkWriteSummary Create(
        int requested,
        int applied,
        int unconfirmed,
        int rejected,
        int unchanged)
    {
        if (requested < 0 || applied < 0 || unconfirmed < 0 || rejected < 0 || unchanged < 0)
        {
            return new BulkWriteSummary(
                BulkWriteState.Unconfirmed,
                success: false,
                code: "unconfirmed",
                "negative row counts were reported — the aggregate is inconsistent; read back before retrying.",
                new { Requested = requested, Applied = applied, Unconfirmed = unconfirmed, Rejected = rejected, Unchanged = unchanged });
        }

        // Every requested row must be accounted for. A caller that forgets a
        // row must not make the aggregate look better than the evidence: the
        // unaccounted rows are unknown, not applied.
        int accounted = applied + unconfirmed + rejected + unchanged;
        if (accounted < requested)
        {
            unconfirmed += requested - accounted;
        }
        else if (accounted > requested)
        {
            return new BulkWriteSummary(
                BulkWriteState.Unconfirmed,
                success: false,
                code: "unconfirmed",
                $"{requested} requested but {accounted} row outcomes were reported — the aggregate is inconsistent; read back before retrying.",
                new
                {
                    Requested = requested,
                    Applied = applied,
                    Unconfirmed = unconfirmed,
                    Rejected = rejected,
                    Unchanged = unchanged,
                });
        }

        var data = new
        {
            Requested = requested,
            Applied = applied,
            Unconfirmed = unconfirmed,
            Rejected = rejected,
            Unchanged = unchanged,
        };

        if (requested == 0)
        {
            return new BulkWriteSummary(
                BulkWriteState.NoChange,
                success: true,
                code: null,
                "no items to act on — no change attributed to this request.",
                data);
        }

        if (applied == 0 && unconfirmed == 0 && rejected == 0)
        {
            return new BulkWriteSummary(
                BulkWriteState.NoChange,
                success: true,
                code: null,
                $"{unchanged} item(s) already in the requested state — no change attributed to this request.",
                data);
        }

        if (applied == 0 && unconfirmed > 0)
        {
            return new BulkWriteSummary(
                BulkWriteState.Unconfirmed,
                success: false,
                code: "unconfirmed",
                $"{requested} requested; no item was confirmed applied and {unconfirmed} timed out. "
                    + "The requests may have reached Core — read back before retrying.",
                data);
        }

        if (applied == 0 && rejected > 0)
        {
            return new BulkWriteSummary(
                BulkWriteState.Failed,
                success: false,
                code: "bulk_failed",
                $"{requested} requested; every item was rejected.",
                data);
        }

        if (applied > 0 && (unconfirmed > 0 || rejected > 0))
        {
            return new BulkWriteSummary(
                BulkWriteState.Partial,
                success: true,
                code: null,
                $"PARTIAL — {applied} confirmed, {unconfirmed} timed out, {rejected} rejected, "
                    + $"{unchanged} unchanged (of {requested}). Read back the unconfirmed rows before retrying.",
                data);
        }

        return new BulkWriteSummary(
            BulkWriteState.Applied,
            success: true,
            code: null,
            $"{applied}/{requested} confirmed applied.",
            data);
    }

    public CommandResult ToResult(string heading, object? context = null)
    {
        object? resultData = context == null
            ? Data
            : new { Context = context, Outcome = Data };
        return Success
            ? CommandResult.Ok($"{heading}: {Message}", resultData)
            : CommandResult.Fail($"{heading}: {Message}", Code, resultData);
    }
}
