using System;
using System.Linq;
using System.Collections.Generic;
using System.Text;
using MTShared.Network;
using MTShared.Structs;
using MTShared.Types;
using MTTextClient.Core;
namespace MTTextClient.Commands;

/// <summary>
/// TPSL commands — view and manage Take Profit / Stop Loss positions.
///
/// Subcommands:
///   tpsl list                  — list all TPSL positions (from subscription)
///   tpsl cancel <id>           — cancel a TPSL position
///   tpsl subscribe             — subscribe to TPSL updates
///   tpsl unsubscribe           — unsubscribe from TPSL updates
///
/// Supports @profile targeting.
/// </summary>
public sealed class TPSLCommand : ICommand
{
    private readonly ConnectionManager _manager;

    public string Name => "tpsl";
    public string Description => "View and manage Take Profit / Stop Loss positions";
    public string Usage => "tpsl <list|cancel <id>|subscribe|unsubscribe> [@profile]";

    public TPSLCommand(ConnectionManager manager)
    {
        _manager = manager;
    }

    public CommandResult Execute(string[] args)
    {
        if (args.Length == 0)
        {
            return CommandResult.Fail(
                "Usage: tpsl <subcommand>\n" +
                "  list         — list all TPSL positions\n" +
                "  cancel <id>  — cancel a TPSL position\n" +
                "  subscribe    — subscribe to TPSL updates\n" +
                "  unsubscribe  — unsubscribe from TPSL updates");
        }

        string? targetProfile = null;
        bool confirmFlag = false;
        var cleanArgs = new List<string>();
        for (int i = 0; i < args.Length; i++)
        {
            if (args[i].StartsWith('@'))
            {
                targetProfile = args[i][1..];
            }
            else if (args[i].Equals("--confirm", StringComparison.OrdinalIgnoreCase) ||
                     args[i].Equals("-y", StringComparison.OrdinalIgnoreCase))
            {
                confirmFlag = true;
            }
            else
            {
                cleanArgs.Add(args[i]);
            }
        }

        if (cleanArgs.Count == 0)
        {
            return CommandResult.Fail("Missing subcommand.");
        }

        string subcommand = cleanArgs[0].ToLowerInvariant();

        return subcommand switch
        {
            "list" => HandleList(targetProfile),
            "cancel" => HandleCancel(cleanArgs, targetProfile, confirmFlag),
            "subscribe" => HandleSubscribe(targetProfile),
            "unsubscribe" => HandleUnsubscribe(targetProfile),
            "join" => HandleJoin(cleanArgs, targetProfile, confirmFlag),
            "split" => HandleSplit(cleanArgs, targetProfile, confirmFlag),
            // TPSL bulk operations (loop wrappers around the existing single-item wire methods).
            "cancel-many" => HandleCancelMany(cleanArgs, targetProfile, confirmFlag),
            "split-many"  => HandleSplitMany(cleanArgs, targetProfile, confirmFlag),
            // Panic operations (immediate MARKET close via TPSL mechanism).
            "panic"       => HandlePanic(cleanArgs, targetProfile, confirmFlag),
            "panic-many"  => HandlePanicMany(cleanArgs, targetProfile, confirmFlag),
            _ => CommandResult.Fail($"Unknown subcommand: {subcommand}. Use: list, cancel, subscribe, unsubscribe, join, split, cancel-many, split-many, panic, panic-many")
        };
    }

    private CoreConnection? ResolveConnection(string? targetProfile, out CommandResult? error)
    {
        error = null;
        CoreConnection? conn = _manager.Resolve(targetProfile);
        if (conn == null)
        {
            error = targetProfile != null
                ? CommandResult.Fail($"No connection '{targetProfile}'. Use 'status' to see connections.")
                : CommandResult.Fail("Not connected. Use 'connect <profile>' first.");
            return null;
        }
        if (!conn.IsConnected)
        {
            error = CommandResult.Fail($"[{conn.Name}] Not connected.");
            return null;
        }
        return conn;
    }

    private CommandResult HandleList(string? targetProfile)
    {
        CoreConnection? conn = ResolveConnection(targetProfile, out CommandResult? error);
        if (conn == null)
        {
            return error!;
        }

        // Open a transient SendAlgorithmTPSLsSubscribe on every read
        // Mirrors the vendor read pattern. Replaces the prior "subscribe first then list"
        // pattern that left cold connections returning an empty stub. Lazily
        // creates TPSLStore inside ForceRefreshTPSL.
        if (!TpslBookRead.TryRead(conn, 5_000))
        {
            return CommandResult.Fail(
                $"[{conn.Name}] TPSL list read_failed: no TPSL list arrived within 5s. The local cache " +
                "cannot stand in for a list that never arrived. Re-run `tpsl list`.",
                "read_failed");
        }

        TPSLStore? store = conn.TPSLStore;
        if (store == null)
        {
            return CommandResult.Fail(
                $"[{conn.Name}] TPSL list read_failed: no TPSL book is held after the read. Re-run `tpsl list`.",
                "read_failed");
        }

        IReadOnlyList<TPSLPositionSnapshot> positions = store.GetAll();
        if (!TpslBookRead.StillHeld(conn))
        {
            return CommandResult.Fail(
                $"[{conn.Name}] TPSL list read_failed: the TPSL book was cleared while it was being read. " +
                "Re-run `tpsl list`.",
                "read_failed");
        }
        var sb = new StringBuilder();
        sb.AppendLine($"[{conn.Name}] TPSL Positions ({positions.Count}):");
        sb.AppendLine();

        for (int i = 0; i < positions.Count; i++)
        {
            TPSLPositionSnapshot pos = positions[i];
            sb.AppendLine($"  [{i}] ID: {pos.Id}");
            sb.AppendLine($"      Symbol: {pos.Symbol} ({pos.MarketType}) {pos.Side}");
            sb.AppendLine($"      Qty: {pos.Qty:F6} @ Entry: {pos.EntryPrice:F4}");
            sb.AppendLine($"      TP: {(pos.TakeProfitEnabled ? $"{pos.TakeProfitPercent:F2}% ({pos.TakeProfitStatus})" : "OFF")}");
            sb.AppendLine($"      SL: {(pos.StopLossEnabled ? $"{pos.StopLossPercent:F2}% ({pos.StopLossStatus})" : "OFF")}");
            if (pos.TrailingEnabled)
            {
                sb.AppendLine($"      Trailing: {pos.TrailingSpread:F2}%");
            }
            sb.AppendLine($"      Running: {pos.IsRunning} | Split: {pos.SplitCount}x{pos.SplitPercentage:F1}%");
            sb.AppendLine();
        }

        return CommandResult.Ok(sb.ToString());
    }

    private CommandResult HandleCancel(List<string> cleanArgs, string? targetProfile, bool confirm)
    {
        if (cleanArgs.Count < 2)
        {
            return CommandResult.Fail("Usage: tpsl cancel <id> --confirm [@profile]");
        }
        if (!confirm)
        {
            return CommandResult.Fail($"Cancel TPSL ID {cleanArgs[1]}? Use --confirm to proceed.");
        }
        if (!long.TryParse(cleanArgs[1], out long tpslId))
        {
            return CommandResult.Fail($"Invalid TPSL ID: {cleanArgs[1]}");
        }

        CoreConnection? conn = ResolveConnection(targetProfile, out CommandResult? error);
        if (conn == null)
        {
            return error!;
        }

        // Prime the cache so CancelTPSL echoes the full identity tuple (an
        // id-only stub is silently dropped) and so the book check below can
        // confirm the cancel.
        if (!TpslBookRead.TryRead(conn, 5_000))
        {
            return CommandResult.Fail(
                $"[{conn.Name}] Cancel TPSL {tpslId} read_failed: no TPSL list arrived within the read " +
                "window (5s); no request was sent. Re-run `tpsl list`.",
                "read_failed");
        }

        // An id the book proves absent is not dispatched: nothing changes, so the
        // request cannot claim a cancellation — and a repeat cannot claim two.
        if (conn.TPSLStore!.GetById(tpslId) == null)
        {
            return CommandResult.Ok(
                $"[{conn.Name}] Cancel TPSL {tpslId}: not in the book — nothing to cancel (already_absent).",
                new { outcome = "already_absent", changes = 0 });
        }

        // Short ack timeout: the TPSLCancelNotificationData ack is version-fragile,
        // so the TPSL book — not the ack — is the source of truth.
        NotificationMessageData? result = conn.CancelTPSL(tpslId, timeoutMs: 4_000);
        (bool gone, bool anyRead) = WaitForTpslGone(conn, tpslId, 6_000, 750);
        if (gone)
        {
            return CommandResult.Ok(
                $"[{conn.Name}] Cancel TPSL {tpslId}: cancelled" +
                (result != null && result.IsOk
                    ? $" — {result.notificationCode}"
                    : " (verified via TPSL book; wire ack not received)"));
        }
        if (!anyRead)
        {
            return CommandResult.Fail(
                $"[{conn.Name}] Cancel TPSL {tpslId} unconfirmed: the request was sent, but no TPSL list " +
                "arrived afterwards — the book could not confirm it. Re-check with `tpsl list`.",
                "unconfirmed");
        }
        if (result == null)
        {
            return CommandResult.Fail(
                $"[{conn.Name}] Cancel TPSL {tpslId} unconfirmed: no wire ack, and the TPSL is still " +
                "present after 6s. Re-check with `tpsl list`.",
                "unconfirmed");
        }

        VendorOutcome cancelAck = VendorReply.Classify(result.msgString, out string? cancelCode);
        if (cancelAck == VendorOutcome.NotFound)
        {
            return CommandResult.Fail(
                $"[{conn.Name}] Cancel TPSL {tpslId}: {result.msgString} — the entry is not in this " +
                "profile's TPSL book; nothing was cancelled.",
                "not_found");
        }

        return CommandResult.Fail(
            $"[{conn.Name}] Cancel TPSL {tpslId} unconfirmed: acknowledged ({result.notificationCode}: " +
            $"{result.msgString}) but the entry is still listed after 6s — an acknowledgement alone does " +
            "not prove the removal. Re-check with `tpsl list`.",
            "unconfirmed");
    }

    private CommandResult HandleSubscribe(string? targetProfile)
    {
        CoreConnection? conn = ResolveConnection(targetProfile, out CommandResult? error);
        if (conn == null)
        {
            return error!;
        }

        bool subscribed = conn.SubscribeTPSL();
        if (!subscribed)
        {
            return CommandResult.Fail($"[{conn.Name}] Failed to subscribe to TPSL updates.");
        }

        return CommandResult.Ok($"[{conn.Name}] Subscribed to TPSL updates. Use 'tpsl list' to view data.");
    }

    private CommandResult HandleUnsubscribe(string? targetProfile)
    {
        CoreConnection? conn = ResolveConnection(targetProfile, out CommandResult? error);
        if (conn == null)
        {
            return error!;
        }

        conn.UnsubscribeTPSL();
        return CommandResult.Ok($"[{conn.Name}] Unsubscribed from TPSL updates.");
    }

    private CommandResult HandleJoin(List<string> args, string? targetProfile, bool confirmed)
    {
        CoreConnection? conn = ResolveConnection(targetProfile, out CommandResult? error);
        if (conn == null)
        {
            return error!;
        }

        if (!confirmed)
        {
            return CommandResult.Fail("tpsl join requires --confirm. Provide TPSL IDs to join.");
        }

        if (args.Count < 2)
        {
            return CommandResult.Fail("Usage: tpsl join <id1> <id2> [<id3>...] --confirm");
        }

        List<long> ids = new List<long>();
        for (int i = 1; i < args.Count; i++)
        {
            if (long.TryParse(args[i], out long id))
            {
                ids.Add(id);
            }
        }

        if (ids.Count < 2)
        {
            return CommandResult.Fail("Need at least 2 TPSL IDs to join.");
        }

        TPSLInfoListData tpslData = new TPSLInfoListData();
        tpslData.infoData = ids.Select(id => new TPSLInfoData { id = id }).ToList();
        string idList = string.Join(", ", ids);

        // Prime the cache (JoinTPSL echoes the full identity tuple per id) and
        // snapshot the book so we can confirm the merge without the ack.
        if (!TpslBookRead.TryRead(conn, 5_000))
        {
            return CommandResult.Fail(
                $"[{conn.Name}] TPSL join [{idList}] read_failed: no TPSL list arrived within the read " +
                "window (5s); no request was sent. Re-run `tpsl list`.",
                "read_failed");
        }
        string beforeSig = TpslBookSignature(conn);

        NotificationMessageData? result = conn.JoinTPSL(tpslData, timeoutMs: 4_000);
        string? ackText = result?.msgString;
        VendorOutcome ack = VendorReply.Classify(ackText, out _);

        // "Nothing to join" and "could not find tpsl" are answers about the
        // request, not successes to wrap: report them as no_change / not_found.
        if (ack is VendorOutcome.NoChange or VendorOutcome.AlreadyAbsent
            or VendorOutcome.NotFound or VendorOutcome.Rejected)
        {
            return VendorReply.ToResult($"[{conn.Name}] TPSL join [{idList}]", ackText);
        }

        (bool changed, bool anyRead) = WaitForTpslBookChange(conn, beforeSig, 6_000, 750);

        if (changed && (ack == VendorOutcome.Applied || result == null))
        {
            return CommandResult.Ok(
                $"[{conn.Name}] TPSL join [{idList}]: applied" +
                (result != null && result.IsOk
                    ? $" — {result.notificationCode}"
                    : " (verified via TPSL book change; wire ack not received)"));
        }

        if (changed)
        {
            return CommandResult.Fail(
                $"[{conn.Name}] TPSL join [{idList}] unconfirmed: acknowledged ({result!.notificationCode}: " +
                $"{result.msgString}) and the TPSL book changed, but the reply text is unrecognised — the " +
                "change cannot be attributed to this request. Re-check with `tpsl list`.",
                "unconfirmed");
        }

        if (!anyRead)
        {
            return CommandResult.Fail(
                $"[{conn.Name}] TPSL join [{idList}] unconfirmed: the request was sent, but no TPSL list " +
                "arrived afterwards — the book could not confirm it. Re-check with `tpsl list`.",
                "unconfirmed");
        }

        if (ack == VendorOutcome.Timeout)
        {
            return CommandResult.Fail(
                $"[{conn.Name}] TPSL join [{idList}]: {ackText} — unconfirmed; read back with `tpsl list` " +
                "before retrying",
                "unconfirmed");
        }

        if (result == null)
        {
            return CommandResult.Fail(
                $"[{conn.Name}] TPSL join [{idList}] unconfirmed: no wire ack and the TPSL book is unchanged " +
                "after 6s. Re-check with `tpsl list`.",
                "unconfirmed");
        }

        return CommandResult.Fail(
            $"[{conn.Name}] TPSL join [{idList}] unconfirmed: acknowledged ({result.notificationCode}) but the " +
            "TPSL book is unchanged — an acknowledgement alone does not prove the merge. Re-check with `tpsl list`.",
            "unconfirmed");
    }

    private CommandResult HandleSplit(List<string> args, string? targetProfile, bool confirmed)
    {
        CoreConnection? conn = ResolveConnection(targetProfile, out CommandResult? error);
        if (conn == null)
        {
            return error!;
        }

        if (!confirmed)
        {
            return CommandResult.Fail("tpsl split requires --confirm. Provide TPSL ID to split.");
        }

        if (args.Count < 2)
        {
            return CommandResult.Fail("Usage: tpsl split <tpsl_id> --confirm");
        }

        if (!long.TryParse(args[1], out long tpslId))
        {
            return CommandResult.Fail($"Invalid TPSL ID: {args[1]}");
        }

        TPSLInfoData tpslData = new TPSLInfoData();
        tpslData.id = tpslId;

        // Withhold before the request leaves the client. On the tested Core build
        // this request deletes the TPSL entry and writes no replacement, so the
        // position ends up with no take-profit and no stop-loss.
        string? coreBuild = conn.CoreStatusStore?.GetLicense()?.BuildVersion;
        if (!TpslSplitPolicy.IsBuildProvenSafe(coreBuild))
        {
            return CommandResult.Fail(
                $"[{conn.Name}] {TpslSplitPolicy.WithholdReason(coreBuild)}",
                TpslSplitPolicy.WithheldCode);
        }

        // Capture the entry *with* its protection: a split only counts as complete
        // when the replacement parts carry this quantity and these enabled legs.
        if (!TpslBookRead.TryRead(conn, 2_000))
        {
            return CommandResult.Fail(
                $"[{conn.Name}] TPSL split {tpslId} read_failed: no TPSL list arrived within the read " +
                "window (2s); no request was sent. Re-run `tpsl list`.",
                "read_failed");
        }
        TPSLPositionSnapshot? before = conn.TPSLStore!.GetById(tpslId);
        if (before == null)
        {
            return CommandResult.Fail(
                $"[{conn.Name}] protection_missing: TPSL {tpslId} is not in this profile's book — nothing to split.",
                "protection_missing");
        }

        string beforeSig = TpslBookSignature(conn);
        NotificationMessageData? result = conn.SplitTPSL(tpslData, timeoutMs: 4_000);
        var (_, anyRead) = WaitForTpslBookChange(conn, beforeSig, 6_000, 750);
        if (!anyRead)
        {
            return CommandResult.Fail(
                $"[{conn.Name}] TPSL split {tpslId} unconfirmed: the request was sent, but no TPSL list " +
                "arrived afterwards — the effect could not be read. Re-check with `tpsl list`.",
                "unconfirmed");
        }

        TpslSplitEvaluation eval = TpslSplitVerifier.Evaluate(
            before,
            conn.TPSLStore?.GetAll() ?? (IReadOnlyList<TPSLPositionSnapshot>)Array.Empty<TPSLPositionSnapshot>());

        string ack = result == null
            ? "wire ack not received"
            : $"{result.notificationCode}" + (string.IsNullOrWhiteSpace(result.msgString) ? "" : $": {result.msgString}");
        string evidence = eval.Evidence.Count == 0 ? "" : "\n  " + string.Join("\n  ", eval.Evidence);

        return eval.Verdict switch
        {
            TpslSplitVerdict.Verified => CommandResult.Ok(
                $"[{conn.Name}] TPSL split {tpslId}: {eval.Detail} ({ack}){evidence}"),
            TpslSplitVerdict.Unconfirmed => CommandResult.Fail(
                $"[{conn.Name}] TPSL split {tpslId}: {eval.Detail} ({ack})",
                "unconfirmed"),
            TpslSplitVerdict.ProtectionMissing => CommandResult.Fail(
                $"[{conn.Name}] TPSL split {tpslId}: {eval.Detail} ({ack}){evidence}",
                "protection_missing"),
            _ => CommandResult.Fail(
                $"[{conn.Name}] TPSL split {tpslId}: {eval.Detail} ({ack}){evidence}",
                "protection_incomplete"),
        };
    }

    // ── TPSL bulk operations ─────────────────────────────────────
    //
    // The MTShared wire protocol exposes only single-item Cancel / Split
    // requests. These "many" tools are loop wrappers that emit one wire call
    // per ID and aggregate the results. A single bad ID does not abort the
    // remaining ones — every ID is attempted and reported individually.

    private CommandResult HandleCancelMany(List<string> args, string? targetProfile, bool confirmed)
    {
        if (!confirmed)
        {
            return CommandResult.Fail("tpsl cancel-many requires --confirm. Provide TPSL IDs to cancel.");
        }
        if (args.Count < 2)
        {
            return CommandResult.Fail("Usage: tpsl cancel-many <id1> <id2> [...] --confirm");
        }
        CoreConnection? conn = ResolveConnection(targetProfile, out CommandResult? error);
        if (conn == null) return error!;

        // Prime the cache via a transient subscribe so the per-id
        // CancelTPSL path finds the full TPSLInfoData (cancel binds by full
        // identity tuple).
        if (!TpslBookRead.TryRead(conn, 5_000))
        {
            return CommandResult.Fail(
                $"[{conn.Name}] TPSL cancel-many read_failed: no TPSL list arrived within the read window " +
                "(5s); no request was sent. Re-run `tpsl list`.",
                "read_failed");
        }

        // One cancel per unique id. An id the book already proves absent is not
        // dispatched: nothing changes, so it cannot count as a cancellation and
        // repeating the call cannot report two.
        var sent = new List<(long id, string? parseError, bool dispatched, NotificationMessageData? result)>();
        var seen = new HashSet<long>();
        var duplicates = new List<long>();
        for (int i = 1; i < args.Count; i++)
        {
            if (!long.TryParse(args[i], out long id))
            {
                sent.Add((0L, args[i], false, null));
                continue;
            }
            if (!seen.Add(id))
            {
                duplicates.Add(id);
                continue;
            }
            if (conn.TPSLStore!.GetById(id) == null)
            {
                sent.Add((id, null, false, null));
                continue;
            }
            sent.Add((id, null, true, conn.CancelTPSL(id, timeoutMs: 4_000)));
        }

        // One post-loop book read is the source of truth: any id no longer in the
        // book is cancelled regardless of whether its (version-fragile) ack arrived.
        // If that read produced no list, every dispatched row is unconfirmed —
        // an empty cache is not evidence of removal.
        bool readAfter = TpslBookRead.TryRead(conn, 5_000);

        var rows = new List<object>();
        int ok = 0, fail = 0;
        foreach ((long id, string? parseError, bool dispatched, NotificationMessageData? result) in sent)
        {
            if (parseError != null)
            {
                rows.Add(new { id = parseError, success = false, outcome = "invalid_argument", message = "invalid id" });
                fail++;
                continue;
            }

            if (!dispatched)
            {
                rows.Add(new
                {
                    id,
                    success = true,
                    outcome = "already_absent",
                    message = "not in the book before the request — nothing cancelled",
                });
                ok++;
                continue;
            }

            if (!readAfter)
            {
                // The request was dispatched but the post-loop read produced no
                // list: the cleared cache is not evidence of removal.
                fail++;
                rows.Add(new
                {
                    id,
                    success = false,
                    outcome = "unconfirmed",
                    notificationCode = result?.notificationCode.ToString() ?? "TIMEOUT",
                    message = "the request was sent, but no TPSL list arrived afterwards — outcome " +
                              "unconfirmed; re-check `tpsl list`",
                });
                continue;
            }

            bool gone = conn.TPSLStore!.GetById(id) == null;
            if (gone)
            {
                ok++;
                rows.Add(new
                {
                    id,
                    success = true,
                    outcome = "cancelled",
                    notificationCode = result != null && result.IsOk ? result.notificationCode.ToString() : "VERIFIED",
                    message = result != null && result.IsOk
                        ? (result.msgString ?? "cancelled")
                        : "cancelled (verified via TPSL book)",
                });
                continue;
            }

            // Still listed after a fresh read: an ack alone does not prove it went.
            VendorOutcome ack = VendorReply.Classify(result?.msgString, out _);
            fail++;
            rows.Add(new
            {
                id,
                success = false,
                outcome = ack == VendorOutcome.NotFound ? "not_found" : "unconfirmed",
                notificationCode = result?.notificationCode.ToString() ?? "TIMEOUT",
                message = result?.msgString ?? "no response — still present, re-check `tpsl list`",
            });
        }

        foreach (long id in duplicates)
        {
            rows.Add(new
            {
                id,
                success = false,
                outcome = "duplicate",
                message = "duplicate id in this request — dispatched once",
            });
        }

        return CommandResult.Ok(
            $"[{conn.Name}] TPSL cancel-many: {ok} confirmed, {fail} not confirmed, {duplicates.Count} duplicate(s) " +
            $"(of {args.Count - 1} id(s)).",
            new { Server = conn.Name, Ok = ok, Failed = fail, Duplicates = duplicates.Count, Results = rows });
    }

    private CommandResult HandleSplitMany(List<string> args, string? targetProfile, bool confirmed)
    {
        if (!confirmed)
        {
            return CommandResult.Fail("tpsl split-many requires --confirm. Provide TPSL IDs to split.");
        }
        if (args.Count < 2)
        {
            return CommandResult.Fail("Usage: tpsl split-many <id1> <id2> [...] --confirm");
        }
        CoreConnection? conn = ResolveConnection(targetProfile, out CommandResult? error);
        if (conn == null) return error!;

        // Same gate as the single split: on an unproven build the request never
        // leaves the client, so a batch cannot strip protection in bulk either.
        string? coreBuild = conn.CoreStatusStore?.GetLicense()?.BuildVersion;
        if (!TpslSplitPolicy.IsBuildProvenSafe(coreBuild))
        {
            return CommandResult.Fail(
                $"[{conn.Name}] {TpslSplitPolicy.WithholdReason(coreBuild)}",
                TpslSplitPolicy.WithheldCode);
        }

        // Prime the cache so SplitTPSL can resolve the full cached TPSLInfoData
        // by id instead of falling back to an id-only stub.
        if (!TpslBookRead.TryRead(conn, 2_000))
        {
            return CommandResult.Fail(
                $"[{conn.Name}] TPSL split-many read_failed: no TPSL list arrived within the read window " +
                "(2s); no request was sent. Re-run `tpsl list`.",
                "read_failed");
        }

        var rows = new List<object>();
        var dispatched = new HashSet<long>();
        int ok = 0, fail = 0, duplicates = 0;
        for (int i = 1; i < args.Count; i++)
        {
            if (!long.TryParse(args[i], out long id))
            {
                rows.Add(new { id = args[i], success = false, outcome = "invalid_argument", message = "invalid id" });
                fail++;
                continue;
            }

            // Preserve one outcome per input, but dispatch each id at most once.
            if (!dispatched.Add(id))
            {
                rows.Add(new
                {
                    id,
                    success = false,
                    outcome = "duplicate",
                    message = "duplicate id in this request — dispatched once",
                });
                duplicates++;
                continue;
            }

            TPSLPositionSnapshot? before = conn.TPSLStore!.GetById(id);
            if (before == null)
            {
                rows.Add(new
                {
                    id,
                    success = false,
                    outcome = "protection_missing",
                    message = "not in this profile's book — nothing to split",
                });
                fail++;
                continue;
            }

            string beforeSig = TpslBookSignature(conn);
            NotificationMessageData? result = conn.SplitTPSL(new TPSLInfoData { id = id }, timeoutMs: 4_000);
            bool anyReadAfter = WaitForTpslBookChange(conn, beforeSig, 6_000, 750).AnyRead;
            if (!anyReadAfter)
            {
                fail++;
                rows.Add(new
                {
                    id,
                    success = false,
                    outcome = "unconfirmed",
                    message = "the request was sent, but no TPSL list arrived afterwards — outcome unknown",
                    ack = result?.notificationCode.ToString() ?? "TIMEOUT",
                });
                continue;
            }

            TpslSplitEvaluation eval = TpslSplitVerifier.Evaluate(
                before,
                conn.TPSLStore?.GetAll() ?? (IReadOnlyList<TPSLPositionSnapshot>)Array.Empty<TPSLPositionSnapshot>());
            bool success = eval.Verdict == TpslSplitVerdict.Verified;
            if (success) ok++; else fail++;
            rows.Add(new
            {
                id,
                success,
                outcome = eval.Verdict.ToString().ToLowerInvariant(),
                message = eval.Detail,
                ack = result?.notificationCode.ToString() ?? "TIMEOUT",
                evidence = eval.Evidence,
            });
        }

        return CommandResult.Ok(
            $"[{conn.Name}] TPSL split-many: {ok} verified, {fail} not verified, {duplicates} duplicate(s) " +
            $"(of {args.Count - 1} id(s)).",
            new { Server = conn.Name, Ok = ok, Failed = fail, Duplicates = duplicates, Results = rows });
    }

    // ── TPSL panic close ─────────────────────────────────────────
    //
    // "Panic" close = immediate MARKET-order exit of the position underlying
    // the named TPSL. Implementation: look up the TPSL in the store (must be
    // subscribed first), extract its symbol/market/side, build PositionData,
    // and call ClosePositionByTPSL with OrderType.MARKET.

    private CommandResult HandlePanic(List<string> args, string? targetProfile, bool confirmed)
    {
        if (!confirmed)
        {
            return CommandResult.Fail("tpsl panic requires --confirm. This will MARKET-close the position via TPSL.");
        }
        if (args.Count < 2)
        {
            return CommandResult.Fail("Usage: tpsl panic <tpsl_id> --confirm");
        }
        if (!long.TryParse(args[1], out long tpslId))
        {
            return CommandResult.Fail($"Invalid TPSL ID: {args[1]}");
        }
        CoreConnection? conn = ResolveConnection(targetProfile, out CommandResult? error);
        if (conn == null) return error!;

        var panicResult = PanicSingle(conn, tpslId);
        return panicResult.Success
            ? CommandResult.Ok(
                $"[{conn.Name}] TPSL panic {tpslId}: {panicResult.NotificationCode}",
                new { Server = conn.Name, Id = tpslId, panicResult.NotificationCode, panicResult.Message })
            : CommandResult.Fail(
                $"[{conn.Name}] TPSL panic {tpslId} failed: {panicResult.NotificationCode} — {panicResult.Message}",
                panicResult.NotificationCode.ToLowerInvariant());
    }

    private CommandResult HandlePanicMany(List<string> args, string? targetProfile, bool confirmed)
    {
        if (!confirmed)
        {
            return CommandResult.Fail("tpsl panic-many requires --confirm. Provide TPSL IDs to MARKET-close.");
        }
        if (args.Count < 2)
        {
            return CommandResult.Fail("Usage: tpsl panic-many <id1> <id2> [...] --confirm");
        }
        CoreConnection? conn = ResolveConnection(targetProfile, out CommandResult? error);
        if (conn == null) return error!;

        // Prime the cache; PanicSingle requires a cached TPSLInfoData lookup
        // (otherwise it reports READ_FAILED instead of a false NOT_FOUND).
        if (!TpslBookRead.TryRead(conn, 5_000))
        {
            return CommandResult.Fail(
                $"[{conn.Name}] TPSL panic-many read_failed: no TPSL list arrived within the read window " +
                "(5s); no request was sent. Re-run `tpsl list`.",
                "read_failed");
        }

        var rows = new List<object>();
        var rowNotes = new List<string>();
        int ok = 0, fail = 0;
        for (int i = 1; i < args.Count; i++)
        {
            if (!long.TryParse(args[i], out long id))
            {
                rows.Add(new { id = args[i], success = false, message = "invalid id" });
                rowNotes.Add($"{args[i]}: INVALID_ID — invalid id");
                fail++;
                continue;
            }
            var r = PanicSingle(conn, id, verifyTimeoutMs: 3_000);
            if (r.Success) ok++; else fail++;
            rows.Add(new { id, success = r.Success, r.NotificationCode, r.Message });
            rowNotes.Add($"{id}: {r.NotificationCode} — {r.Message}");
        }

        int total = args.Count - 1;
        string summary = $"[{conn.Name}] TPSL panic-many: {ok} succeeded, {fail} failed (of {total}).";
        var data = new { Server = conn.Name, Ok = ok, Failed = fail, Results = rows };
        if (ok == 0)
        {
            return CommandResult.Fail(
                $"{summary} No row closed. {string.Join("; ", rowNotes)}",
                "panic_failed", data);
        }
        return CommandResult.Ok(summary, data);
    }

    /// <summary>
    /// Single-ID panic helper used by HandlePanic and HandlePanicMany.
    /// Looks up the TPSL snapshot for the position metadata; without an
    /// active TPSL subscription (`tpsl subscribe`) the store is empty and
    /// the lookup fails with a "subscribe first" diagnostic.
    /// </summary>
    private static (bool Success, string NotificationCode, string Message) PanicSingle(
        CoreConnection conn, long tpslId, int verifyTimeoutMs = 6_000)
    {
        if (!TpslBookRead.TryRead(conn, 3_000))
        {
            return (false, "READ_FAILED",
                "no TPSL book arrived for this panic. A failed read is not an empty book; " +
                "re-run `tpsl list` before closing.");
        }
        TPSLStore? store = conn.TPSLStore;
        if (store?.HasData != true)
        {
            return (false, "READ_FAILED",
                "no TPSL book has been read in this session. Run `tpsl list` first; a failed read is not an empty book.");
        }
        TPSLPositionSnapshot? before = store.GetById(tpslId);
        if (before == null)
        {
            return (false, "NOT_FOUND",
                "TPSL not found in the freshly read book. Run `tpsl list` to confirm IDs.");
        }
        TPSLPositionSnapshot tpsl = before;
        // The TPSL-overload of panic-sell is the canonical wire path here —
        // echoes the full cached TPSLInfoData (looked up inside PanicSellTpsl)
        // so the server can bind by the full identity tuple. Closing through
        // ClosePositionByTPSL with a sparse PositionData stub was the prior
        // approach and was silently rejected.
        // Short ack timeout: the PanicSellNotificationData ack is version-fragile.
        // Panic MARKET-closes the underlying position, which removes the TPSL
        // entry from the book — that disappearance is the version-robust proof.
        NotificationMessageData? result = conn.PanicSellTpsl(tpslId, timeoutMs: 4_000);
        (bool gone, bool anyRead) = WaitForTpslGone(conn, tpslId, verifyTimeoutMs, 750);
        if (gone)
        {
            // TPSL disappearance is not independent proof that the position
            // closed: the same entry disappears when only its bracket is
            // removed. Read the position book; an open match wins over a
            // failed read, and a failed read never counts as closed.
            bool positionRead = conn.ForceRefreshAccount(3_000);
            int openMatches = 0;
            foreach (PositionSnapshot p in conn.AccountStore.GetPositions(openOnly: true))
            {
                if (string.Equals(p.Symbol, tpsl.Symbol, StringComparison.OrdinalIgnoreCase)
                    && p.MarketType == tpsl.MarketType)
                {
                    openMatches++;
                }
            }

            PositionCloseState close = PositionCloseEvidence.Classify(positionRead, openMatches);
            if (close == PositionCloseState.StillOpen)
            {
                return (false, "UNCONFIRMED",
                    $"TPSL {tpslId} is gone, but {tpsl.Symbol} ({tpsl.MarketType}) still has an open " +
                    "position — the bracket disappeared without an independent position close; " +
                    "re-check `account positions` and `tpsl list`");
            }
            if (close == PositionCloseState.ReadFailed)
            {
                return (false, "UNCONFIRMED",
                    $"TPSL {tpslId} is gone, but the position-book read did not complete — the close " +
                    "is not independently verified; re-check `account positions`");
            }

            return result != null && result.IsOk
                ? (true, result.notificationCode.ToString(),
                    (result.msgString ?? "") + " (TPSL gone and position book shows no open match)")
                : (true, "VERIFIED",
                    "closed (TPSL gone and position book shows no open match; wire ack not received)");
        }
        if (!anyRead)
        {
            return (false, "UNCONFIRMED",
                "the request was sent, but no TPSL list arrived afterwards — outcome unknown; re-check `tpsl list`");
        }
        if (result == null)
        {
            return (false, "UNCONFIRMED",
                "no wire ack and TPSL still present after verify window — re-check `tpsl list`");
        }
        return (false, "UNCONFIRMED",
            $"wire ack {result.notificationCode} ({result.msgString ?? "no message"}), but the TPSL is " +
            "still present after the verify window — not confirmed closed; re-check `tpsl list`");
    }

    // ── Book-verified confirmation ───────────────────────────────────────
    //
    // The TPSL mutator acks (TPSLCancelNotificationData, PanicSellNotificationData,
    // OrderSplitNotificationData, OrderJoinNotificationData) all arrive on the
    // shared notification channel and have been renamed / re-typed / dropped
    // across CORE builds, so a missing ack is NOT proof of failure. These helpers
    // confirm the effect against the observable TPSL book instead, which keeps the
    // mutators correct on 25810 and future versions regardless of ack behaviour.

    /// <summary>Poll the TPSL book until <paramref name="id"/> is gone or the
    /// timeout elapses. Used by cancel and panic — both remove the entry (cancel
    /// drops the bracket, panic MARKET-closes the position). Each poll forces a
    /// fresh transient subscribe so the store reflects the current server state.</summary>
    private static (bool Gone, bool AnyRead) WaitForTpslGone(CoreConnection conn, long id, int timeoutMs, int pollMs)
    {
        bool anyRead = false;
        var sw = System.Diagnostics.Stopwatch.StartNew();
        while (true)
        {
            if (TpslBookRead.TryRead(conn, 2_000))
            {
                anyRead = true;
                if (conn.TPSLStore!.GetById(id) == null && TpslBookRead.StillHeld(conn)
                    && TpslBookRead.ConfirmAbsent(conn, id, 2_000))
                {
                    return (true, true);
                }
            }
            if (sw.ElapsedMilliseconds >= timeoutMs) { return (false, anyRead); }
            System.Threading.Thread.Sleep(pollMs);
        }
    }

    /// <summary>Signature of the whole TPSL book (sorted ids + per-entry split /
    /// join / running state). A change after a split or join is the version-robust
    /// proof the mutation took effect — those ops rewrite entries in place / merge
    /// ids rather than removing a single known id, so "gone" doesn't apply.</summary>
    private static string TpslBookSignature(CoreConnection conn)
    {
        TPSLStore? store = conn.TPSLStore;
        if (store == null) { return ""; }
        var sb = new StringBuilder();
        foreach (TPSLPositionSnapshot p in store.GetAll())
        {
            sb.Append(p.Id).Append(':')
              .Append(p.SplitCount).Append('x').Append(p.SplitPercentage.ToString("F1")).Append(':')
              .Append(p.UseJoinKey).Append(':').Append(p.JoinKey).Append(':')
              .Append(p.IsRunning).Append('|');
        }
        return sb.ToString();
    }

    /// <summary>Poll until the TPSL book signature differs from
    /// <paramref name="beforeSig"/> or the timeout elapses. Used by split and join.</summary>
    private static (bool Changed, bool AnyRead) WaitForTpslBookChange(CoreConnection conn, string beforeSig, int timeoutMs, int pollMs)
    {
        bool anyRead = false;
        var sw = System.Diagnostics.Stopwatch.StartNew();
        while (true)
        {
            if (TpslBookRead.TryRead(conn, 2_000))
            {
                anyRead = true;
                if (TpslBookSignature(conn) != beforeSig && TpslBookRead.StillHeld(conn)) { return (true, true); }
            }
            if (sw.ElapsedMilliseconds >= timeoutMs) { return (false, anyRead); }
            System.Threading.Thread.Sleep(pollMs);
        }
    }

}
