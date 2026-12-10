using System.Threading;
using System;
using System.Collections.Generic;
using System.Linq;
using MTShared;
using MTShared.Network;
using MTShared.Types;
using MTTextClient.Core;
using Newtonsoft.Json.Linq;
namespace MTTextClient.Commands;

/// <summary>
/// Algorithm management commands with multi-server support.
/// Full algorithm lifecycle — list, get, start, stop, save, delete, clone,
/// config view/edit, group management, toggle debug, rename.
/// 
/// All commands operate on the active connection unless @profile is specified.
/// 
/// algos list             — list algos on active connection
/// algos list @bnc_001    — list algos on bnc_001
/// algos list-all         — list algos across ALL connections
/// algos search <query>   — search algos by name/signature/symbol
/// algos get <id>         — get algo detail
/// algos start <id>       — start algo
/// algos stop <id>        — stop algo
/// algos stop-all         — stop all algos
/// algos start-all        — start all algos
/// algos save <id>        — save algo config changes to Core
/// algos save-start <id>  — save and immediately start
/// algos delete <id>      — delete algo (requires confirmation flag)
/// algos toggle-debug <id>— toggle debug mode
/// algos rename <id> <name> — rename algorithm
/// algos config <id>      — view algo configuration (parsed argsJson)
/// algos config <id> set <key> <value> — set a config parameter
/// algos groups           — list algorithm groups/folders
/// algos group <groupId>  — list algos in a group
/// algos clone-group <groupId> — clone an entire group
/// algos delete-group <groupId> — delete an entire group (requires --confirm)
/// algos copy <id> @destination  — copy algo from active to destination server (--confirm)
/// algos export <id>             — export algo as portable JSON
///
/// FIX HISTORY:
///   - Rename uses description field, preserves type name in name field.
///   - START_ALL/STOP_ALL uses AlgorithmData, not AlgorithmListData.
///   - DELETE_GROUP uses AlgorithmData (single request), not AlgorithmListData.
///     Core handles DELETE_GROUP in AlgorithmRequest handler, not AlgorithmListRequest.
/// </summary>
public sealed class AlgosCommand : ICommand
{
    private readonly ConnectionManager _manager;

    public AlgosCommand(ConnectionManager manager)
    {
        _manager = manager;
    }

    public string Name => "algos";
    public string Description => "Full algorithm lifecycle management (supports @profile targeting)";
    public string Usage => @"algos list|list-all|search|get|start|stop|start-all|stop-all|
  save|save-start|delete|toggle-debug|rename|config|groups|group|clone-group|delete-group|
  copy|export";

    public CommandResult Execute(string[] args)
    {
        if (args.Length == 0)
        {
            return CommandResult.Fail(Usage);
        }

        // Parse out @profile suffix and --confirm flag from any position
        string? targetProfile = null;
        bool confirmFlag = false;
        var cleanArgs = new List<string>();
        foreach (string arg in args)
        {
            if (arg.StartsWith('@'))
            {
                targetProfile = arg[1..];
            }
            else if (arg.Equals("--confirm", StringComparison.OrdinalIgnoreCase) ||
                     arg.Equals("-y", StringComparison.OrdinalIgnoreCase))
            {
                confirmFlag = true;
            }
            else
            {
                cleanArgs.Add(arg);
            }
        }

        string? subCmd = cleanArgs[0].ToLowerInvariant();
        string[]? subArgs = cleanArgs.Count > 1 ? cleanArgs.GetRange(1, cleanArgs.Count - 1).ToArray() : Array.Empty<string>();

        return subCmd switch
        {
            "list" or "ls" => ListAlgos(targetProfile),
            "list-all" or "ls-all" => ListAllAlgos(),
            "search" => SearchAlgos(subArgs, targetProfile),
            "get" => GetAlgo(subArgs, targetProfile),
            "start" => AlgoAction(subArgs, AlgoActionType.START, targetProfile),
            "stop" => AlgoAction(subArgs, AlgoActionType.STOP, targetProfile),
            "start-all" => AlgoAction(Array.Empty<string>(), AlgoActionType.START_ALL, targetProfile),
            "stop-all" => AlgoAction(Array.Empty<string>(), AlgoActionType.STOP_ALL, targetProfile),
            "save" => SaveAlgo(subArgs, AlgoActionType.SAVE, targetProfile),
            "save-start" => SaveAlgo(subArgs, AlgoActionType.SAVE_START, targetProfile),
            "delete" => DeleteAlgo(subArgs, targetProfile, confirmFlag),
            "toggle-debug" => ToggleDebug(subArgs, targetProfile),
            "rename" => RenameAlgo(subArgs, targetProfile),
            "config" => HandleConfig(subArgs, targetProfile),
            "groups" => ListGroups(targetProfile),
            "group" => ListGroupAlgos(subArgs, targetProfile),
            "clone-group" => CloneGroup(subArgs, targetProfile),
            "delete-group" => DeleteGroup(subArgs, targetProfile, confirmFlag),
            "copy" or "cp" => CopyAlgo(subArgs, targetProfile, confirmFlag),
            "export" => ExportAlgo(subArgs, targetProfile),
            // File-backed clipboard for cross-profile transfer.
            "copy-to-clipboard" => CopyToClipboard(subArgs, targetProfile),
            "paste-from-clipboard" => PasteFromClipboard(subArgs, targetProfile, confirmFlag),
            "import-json" => ImportFromJson(subArgs, targetProfile, confirmFlag),
            // Bulk field-level edit across many algos.
            "bulk-edit" => BulkEdit(subArgs, targetProfile, confirmFlag),
            // Create a new algorithm via clone-from-source.
            "create" => CreateAlgo(subArgs, targetProfile, confirmFlag),
            // List the connected core's default per-type templates (isConfigList).
            "templates" or "tpl" => ListCoreTemplates(targetProfile),
            "start-verify" or "sv" => StartAndVerify(subArgs, targetProfile),
            "verify" => VerifyAlgo(subArgs, targetProfile),
            _ => CommandResult.Fail($"Unknown subcommand: {subCmd}. {Usage}")
        };
    }

    #region Connection Resolution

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

    #endregion

    #region List / Search / Get

    // List the connected core's default per-type algorithm templates. The core
    // broadcasts these as an AlgorithmListData with isConfigList=true (the same
    // set the vendor GUI's "add new algorithm" dialog seeds from); they carry
    // the core's current-version default argument set and are the clone source
    // used by `algos create` and `import v2`.
    private CommandResult ListCoreTemplates(string? targetProfile)
    {
        CoreConnection? conn = ResolveConnection(targetProfile, out CommandResult? error);
        if (conn == null)
        {
            return error!;
        }

        if (conn.AlgoStore.ConfigTemplateCount == 0)
        {
            // The config-list rides the algorithms subscription; a transient
            // refresh provokes it on cores that don't push it eagerly.
            conn.ForceRefreshAlgos();
        }

        IReadOnlyCollection<AlgorithmData> templates = conn.AlgoStore.ConfigTemplates;
        if (templates.Count == 0)
        {
            return CommandResult.Ok(
                $"[{conn.Name}] No core config-list templates received yet. " +
                "They arrive with the algorithms subscription shortly after connect.");
        }

        var data = templates
            .OrderBy(t => t.groupType.ToString(), StringComparer.Ordinal)
            .ThenBy(t => t.signature, StringComparer.Ordinal)
            .Select(t =>
            {
                int argCount = 0;
                if (!string.IsNullOrWhiteSpace(t.argsJson))
                {
                    try { argCount = (JObject.Parse(t.argsJson)["Arguments"] as JObject)?.Count ?? 0; }
                    catch { /* leave 0 */ }
                }
                return (object)new
                {
                    t.signature,
                    t.name,
                    GroupType = t.groupType.ToString(),
                    Market = t.marketType.ToString(),
                    IsTrading = t.isTradingAlgo,
                    ArgCount = argCount,
                };
            })
            .ToList();

        return CommandResult.Ok(
            $"[{conn.Name}] {data.Count} core default template(s) — clone source for `algos create` / `import v2`:",
            data);
    }

    private CommandResult ListAlgos(string? targetProfile)
    {
        CoreConnection? conn = ResolveConnection(targetProfile, out CommandResult? error);
        if (conn == null)
        {
            return error!;
        }

        IReadOnlyList<AlgorithmData>? algos = conn.AlgoStore.GetAll();
        if (algos.Count == 0)
        {
            // Long-lived subscribe doesn't always push an initial snapshot;
            // open a transient subscribe to force one. Same pattern as the
            // UDS-backed account reads.
            conn.ForceRefreshAlgos();
            algos = conn.AlgoStore.GetAll();
        }
        if (algos.Count == 0)
        {
            return CommandResult.Ok($"[{conn.Name}] No algorithms loaded yet.");
        }

        (int running, int stopped, int processing) = conn.AlgoStore.GetCounts();
        var data = new List<object>(algos.Count);
        foreach (AlgorithmData a in algos)
        {
            data.Add(new
            {
                a.id,
                name = ResolveDisplayName(a),
                CoreName = a.name,
                a.signature,
                Running = a.isRunning ? "YES" : "no",
                isRunning = a.isRunning,
                Processing = a.isProcessing ? "YES" : "no",
                Market = a.marketType.ToString(),
                a.symbol,
                GroupType = a.groupType.ToString(),
                Group = a.groupID
            });
        }

        return CommandResult.Ok(
            $"[{conn.Name}] {algos.Count} algorithm(s) — {running} running, {stopped} stopped, {processing} processing.",
            data);
    }


    /// <summary>
    /// Resolve display name in priority info → description → name.
    /// Filters out the raw mt-algo-XXXX synthetic names so user-set
    /// labels surface in list/info outputs. Raw on-wire name still emitted
    /// alongside as CoreName for joins / id-based tooling.
    /// </summary>
    private static string ResolveDisplayName(AlgorithmData algo)
        // Same resolver as create (duplicate detection) and rename, so what the
        // list shows is exactly what a duplicate check compares against.
        // When there is no user label, fall back to the canonical type name for
        // the signature, then to a non-hidden stored name (only a core type
        // name can reach here), then to a neutral string. Never the raw
        // mt-algo- name the resolver hid.
        => AlgoTypeNames.DisplayNameOf(algo)
           ?? AlgoTypeNames.Resolve(algo.signature)
           ?? (string.IsNullOrWhiteSpace(algo.name) || AlgoTypeNames.IsHiddenLabel(algo.name)
               ? AlgoTypeNames.UnlabeledDisplayName
               : algo.name.Trim());

    /// <summary>List algos across ALL connected servers.</summary>
    private CommandResult ListAllAlgos()
    {
        IReadOnlyList<CoreConnection>? allConns = _manager.GetAll();
        var connections = new List<CoreConnection>();
        foreach (CoreConnection c in allConns)
        {
            if (c.IsConnected)
            {
                connections.Add(c);
            }
        }

        if (connections.Count == 0)
        {
            return CommandResult.Fail("No active connections.");
        }

        var allData = new List<object>();
        int totalAlgos = 0, totalRunning = 0;

        foreach (CoreConnection conn in connections)
        {
            IReadOnlyList<AlgorithmData> algos = conn.AlgoStore.GetAll();
            totalAlgos += algos.Count;
            foreach (AlgorithmData a2 in algos)
            {
                if (a2.isRunning)
                {
                    totalRunning++;
                }
            }

            foreach (AlgorithmData a in algos)
            {
                allData.Add(new
                {
                    Server = conn.Name,
                    a.id,
                    name = ResolveDisplayName(a),
                    CoreName = a.name,
                    Running = a.isRunning ? "YES" : "no",
                    isRunning = a.isRunning,
                    Market = a.marketType.ToString(),
                    a.symbol,
                    GroupType = a.groupType.ToString()
                });
            }
        }

        return CommandResult.Ok(
            $"All servers: {totalAlgos} algorithm(s), {totalRunning} running across {connections.Count} connection(s).",
            allData);
    }

    private CommandResult SearchAlgos(string[] args, string? targetProfile)
    {
        if (args.Length < 1)
        {
            return CommandResult.Fail("Usage: algos search <query>");
        }

        string? query = string.Join(" ", args);
        CoreConnection? conn = ResolveConnection(targetProfile, out CommandResult? error);
        if (conn == null)
        {
            return error!;
        }

        IReadOnlyList<AlgorithmData>? results = conn.AlgoStore.Search(query);
        if (results.Count == 0)
        {
            return CommandResult.Ok($"[{conn.Name}] No algorithms matching '{query}'.");
        }

        var data = new List<object>(results.Count);
        foreach (AlgorithmData a in results)
        {
            data.Add(new
            {
                a.id,
                name = ResolveDisplayName(a),
                CoreName = a.name,
                a.signature,
                Running = a.isRunning ? "YES" : "no",
                a.symbol,
                isRunning = a.isRunning,
                GroupType = a.groupType.ToString()
            });
        }

        return CommandResult.Ok($"[{conn.Name}] {results.Count} algorithm(s) matching '{query}'.", data);
    }

    private CommandResult GetAlgo(string[] args, string? targetProfile)
    {
        CoreConnection? conn = ResolveConnection(targetProfile, out CommandResult? error);
        if (conn == null)
        {
            return error!;
        }

        if (args.Length < 1 || !long.TryParse(args[0], out long id))
        {
            return CommandResult.Fail("Usage: algos get <id>");
        }

        AlgorithmData? algo = conn.AlgoStore.FindById(id);
        if (algo == null)
        {
            return CommandResult.Fail($"[{conn.Name}] Algorithm {id} not found.");
        }

        // Find group name
        AlgorithmGroupData? group = conn.AlgoStore.FindGroupById(algo.groupID);
        string? groupName = group?.name ?? $"(group {algo.groupID})";

        var data = new
        {
            Server = conn.Name,
            algo.id,
            name = ResolveDisplayName(algo),
            CoreName = algo.name,
            algo.signature,
            algo.description,
            Running = algo.isRunning,
            Processing = algo.isProcessing,
            Profiling = algo.isProfilingOn,
            Market = algo.marketType.ToString(),
            algo.symbol,
            GroupId = algo.groupID,
            GroupName = groupName,
            GroupType = algo.groupType.ToString(),
            IsClone = algo.isClone,
            IsTradingAlgo = algo.isTradingAlgo,
            Version = algo.version,
            Created = SafeFromUnixMs(algo.created),
            Updated = SafeFromUnixMs(algo.updated),
            ArgsJsonLength = algo.argsJson?.Length ?? 0
        };

        return CommandResult.Ok($"[{conn.Name}] Algorithm {id}: {algo.name}", data);
    }

    #endregion

    #region Start / Stop

    // Short accept-ack wait for the async STOP_ALL. Warm acks land in ~0.4s and a
    // cold-start ack in ~1.8s; 5s gives generous margin yet stays under the test
    // runner's 8s stop-fire window, so even a dropped ack returns a clean
    // "accepted (async)" instead of a long hang. See the STOP_ALL branch below.
    private const int STOP_ALL_ACK_TIMEOUT_MS = 5_000;

    private CommandResult AlgoAction(string[] args, AlgoActionType actionType, string? targetProfile)
    {
        CoreConnection? conn = ResolveConnection(targetProfile, out CommandResult? error);
        if (conn == null)
        {
            return error!;
        }

        if (conn.Client == null)
        {
            return CommandResult.Fail($"[{conn.Name}] Client not available.");
        }

        // Individual start/stop
        if (actionType == AlgoActionType.START || actionType == AlgoActionType.STOP)
        {
            if (args.Length < 1 || !long.TryParse(args[0], out long id))
            {
                return CommandResult.Fail($"Usage: algos {actionType.ToString().ToLower()} <id>");
            }

            AlgorithmData? algo = conn.AlgoStore.FindById(id);
            if (algo == null)
            {
                return CommandResult.Fail($"[{conn.Name}] Algorithm {id} not found.");
            }

            // Since MTCore 0.7.25589 START/STOP carry only the algorithm id
            // (AlgorithmRun/StopRequestData) — the core resolves the algorithm from
            // its own store, so the old payload normalisation (wire round-trip plus
            // signature-derived type name) has no place to go and is no longer needed.
            //
            // The flip side: the core instantiates from the name it has stored, and
            // its factory switches on exact type names ("Shots Group", "Averages", …).
            // A stored name that is a display label instead falls through the switch
            // and the core returns success while starting nothing. Refuse up front
            // rather than report a start that did not happen.
            if (actionType == AlgoActionType.START && !AlgoTypeNames.IsCoreTypeName(algo.name))
            {
                string? expected = AlgoTypeNames.Resolve(algo.signature);
                string label = string.IsNullOrEmpty(algo.description) ? algo.name : algo.description;
                return CommandResult.Fail(
                    $"[{conn.Name}] Algorithm {id} ({label}): cannot START — the core has this algorithm " +
                    $"stored under the type name '{algo.name}', which its algorithm factory does not know" +
                    (expected != null ? $" (signature {algo.signature} needs '{expected}')" : "") +
                    ". MTCore instantiates from its own stored name, so the request would report success " +
                    "and start nothing. Repair the stored name first — `algos rename " + id +
                    " <display name>` restores it and keeps the label in description.");
            }

            // Surface the START prerequisites on the result instead of leaving the
            // caller to discover an unresolved market/symbol afterwards.
            AlgoPrerequisite? prerequisites = actionType == AlgoActionType.START
                ? AlgoPrerequisite.Describe(algo)
                : null;

            NotificationMessageData? notification = conn.SendAlgorithmRequest(algo, actionType);

            if (notification == null)
            {
                return VendorReply.Unconfirmed(
                    $"[{conn.Name}] Algorithm {id}: {actionType}",
                    new { Server = conn.Name, id, Action = actionType.ToString(), prerequisites },
                    prerequisites is { Ready: false } ? prerequisites.Detail + "." : null);
            }

            return notification.IsOk
                ? CommandResult.Ok(
                    $"[{conn.Name}] Algorithm {id} ({algo.name}): {actionType} ✓" +
                    (prerequisites is { Ready: false } ? $" — {prerequisites.Detail}." : ""),
                    new { Server = conn.Name, id, algo.name, Action = actionType.ToString(),
                          notification.msgString, prerequisites })
                : CommandResult.Fail($"[{conn.Name}] Algorithm {id} ({algo.name}): {actionType} FAILED — {notification.notificationCode}: {notification.msgString}");
        }
        else
        {
            // START_ALL / STOP_ALL — AlgorithmsRun/StopAllRequestData, no payload.
            //
            // STOP_ALL is dispatched with AsyncMode=true (see BuildAlgorithmRequest):
            // the core accepts the request and stops algorithms in the background,
            // replying with a prompt accept-ack (~1 RTT) instead of blocking to
            // completion. Wait only a short window for that ack so a dropped/late
            // ack (the cold-start transient-subscription race) can't hang the caller
            // for the full default timeout. The core executes regardless, so a
            // missing ack is reported as ACCEPTED (not a timeout) and callers verify
            // the result with `algos list`. START_ALL keeps the default wait.
            bool asyncStopAll = actionType == AlgoActionType.STOP_ALL;
            int timeoutMs = asyncStopAll ? STOP_ALL_ACK_TIMEOUT_MS : 30_000;

            NotificationMessageData? notification =
                conn.SendAlgorithmRequest(new AlgorithmData(), actionType, timeoutMs);

            if (notification == null)
            {
                return asyncStopAll
                    ? CommandResult.Ok(
                        $"[{conn.Name}] {actionType} accepted (async) — stopping in background; verify with `algos list`.",
                        new { Server = conn.Name, Action = actionType.ToString(), Async = true, AckReceived = false })
                    : VendorReply.Unconfirmed(
                        $"[{conn.Name}] {actionType}",
                        new { Server = conn.Name, Action = actionType.ToString() });
            }

            return notification.IsOk
                ? CommandResult.Ok($"[{conn.Name}] {actionType} ✓",
                    new { Server = conn.Name, Action = actionType.ToString(), notification.msgString })
                : CommandResult.Fail($"[{conn.Name}] {actionType} FAILED — {notification.notificationCode}: {notification.msgString}");
        }
    }

    #endregion

    #region Save / Save-Start

    private CommandResult SaveAlgo(string[] args, AlgoActionType saveType, string? targetProfile)
    {
        CoreConnection? conn = ResolveConnection(targetProfile, out CommandResult? error);
        if (conn == null)
        {
            return error!;
        }

        if (args.Length < 1 || !long.TryParse(args[0], out long id))
        {
            return CommandResult.Fail($"Usage: algos {(saveType == AlgoActionType.SAVE_START ? "save-start" : "save")} <id>");
        }

        AlgorithmData? algo = conn.AlgoStore.FindById(id);
        if (algo == null)
        {
            return CommandResult.Fail($"[{conn.Name}] Algorithm {id} not found.");
        }

        var request = new AlgorithmData(algo);

        // Match canonical client behaviour: stamp the current config-schema
        // version on every save so the server marks the persisted record as
        // current. Without this, older-version records can be silently skipped
        // on reload. Read it from the vendor validator rather than hardcoding:
        // a literal that falls behind MTShared downgrades the stored config and
        // makes the core re-run its legacy parameter migrations on it.
        request.version = MTShared.Utils.AlgorithmValidator.VERSION;

        // BUG FIX: Ensure proper algorithm type name for SAVE_START.
        // Core's SaveAlgorithm uses config.name to start the algo after saving.
        if (saveType == AlgoActionType.SAVE_START)
        {
            string? typeName = AlgoTypeNames.Resolve(algo.signature);
            if (typeName != null)
            {
                request.name = typeName;
            }
            // Also flag in-progress for the start half of the save+start flow.
            request.isProcessing = true;
        }

        NotificationMessageData? notification = conn.SendAlgorithmRequest(request, saveType);

        string? actionName = saveType == AlgoActionType.SAVE_START ? "SAVE+START" : "SAVE";

        if (notification == null)
        {
            return VendorReply.Unconfirmed(
                $"[{conn.Name}] Algorithm {id}: {actionName}",
                new { Server = conn.Name, id, algo.name, Action = actionName });
        }

        return notification.IsOk
            ? CommandResult.Ok($"[{conn.Name}] Algorithm {id} ({algo.name}): {actionName} ✓",
                new { Server = conn.Name, id, algo.name, Action = actionName, notification.msgString })
            : CommandResult.Fail($"[{conn.Name}] Algorithm {id} ({algo.name}): {actionName} FAILED — {notification.notificationCode}: {notification.msgString}");
    }

    #endregion

    #region Delete (with confirmation gate)

    private CommandResult DeleteAlgo(string[] args, string? targetProfile, bool confirmed)
    {
        CoreConnection? conn = ResolveConnection(targetProfile, out CommandResult? error);
        if (conn == null)
        {
            return error!;
        }

        if (args.Length < 1 || !long.TryParse(args[0], out long id))
        {
            return CommandResult.Fail("Usage: algos delete <id> --confirm");
        }

        AlgorithmData? algo = conn.AlgoStore.FindById(id);
        if (algo == null)
        {
            return CommandResult.Ok($"[{conn.Name}] Algorithm {id}: already deleted (not found).",
                new { Server = conn.Name, Id = id, Status = "already_deleted" });
        }

        // Safety gate: require explicit confirmation for destructive operations
        if (!confirmed)
        {
            return CommandResult.Fail(
                $"[{conn.Name}] ⚠ DELETE algorithm {id} ({algo.name}) on {conn.Name}?\n" +
                $"  This is IRREVERSIBLE. Re-run with --confirm flag:\n" +
                $"  algos delete {id} --confirm");
        }

        if (algo.isRunning)
        {
            return CommandResult.Fail(
                $"[{conn.Name}] Algorithm {id} ({algo.name}) is RUNNING. Stop it first:\n" +
                $"  algos stop {id}");
        }

        NotificationMessageData? notification = conn.SendAlgorithmRequest(algo, AlgoActionType.DELETE);

        if (notification == null)
        {
            return VendorReply.Unconfirmed(
                $"[{conn.Name}] Algorithm {id}: DELETE",
                new { Server = conn.Name, id, algo.name, Action = "DELETE" });
        }

        return notification.IsOk
            ? CommandResult.Ok($"[{conn.Name}] Algorithm {id} ({algo.name}): DELETED ✓",
                new { Server = conn.Name, id, algo.name, Action = "DELETE" })
            : CommandResult.Fail($"[{conn.Name}] Algorithm {id} ({algo.name}): DELETE FAILED — {notification.notificationCode}: {notification.msgString}");
    }

    #endregion

    #region Toggle Debug

    private CommandResult ToggleDebug(string[] args, string? targetProfile)
    {
        CoreConnection? conn = ResolveConnection(targetProfile, out CommandResult? error);
        if (conn == null)
        {
            return error!;
        }

        if (args.Length < 1 || !long.TryParse(args[0], out long id))
        {
            return CommandResult.Fail("Usage: algos toggle-debug <id>");
        }

        AlgorithmData? algo = conn.AlgoStore.FindById(id);
        if (algo == null)
        {
            return CommandResult.Fail($"[{conn.Name}] Algorithm {id} not found.");
        }

        NotificationMessageData? notification = conn.SendAlgorithmRequest(algo, AlgoActionType.TOGGLE_DEBUG);

        if (notification == null)
        {
            return VendorReply.Unconfirmed(
                $"[{conn.Name}] Algorithm {id}: TOGGLE_DEBUG",
                new { Server = conn.Name, id, algo.name, Action = "TOGGLE_DEBUG" });
        }

        return notification.IsOk
            ? CommandResult.Ok($"[{conn.Name}] Algorithm {id} ({algo.name}): debug toggled ✓",
                new { Server = conn.Name, id, algo.name, WasProfiling = algo.isProfilingOn })
            : CommandResult.Fail($"[{conn.Name}] Algorithm {id}: TOGGLE_DEBUG FAILED — {notification.notificationCode}: {notification.msgString}");
    }

    #endregion

    #region Rename

    private CommandResult RenameAlgo(string[] args, string? targetProfile)
    {
        CoreConnection? conn = ResolveConnection(targetProfile, out CommandResult? error);
        if (conn == null)
        {
            return error!;
        }

        if (args.Length < 2 || !long.TryParse(args[0], out long id))
        {
            return CommandResult.Fail("Usage: algos rename <id> <new-name>");
        }

        AlgorithmData? algo = conn.AlgoStore.FindById(id);
        if (algo == null)
        {
            return CommandResult.Fail($"[{conn.Name}] Algorithm {id} not found.");
        }

        string? newName = string.Join(" ", args, 1, args.Length - 1);
        if (IsReservedDisplayName(newName))
            return CommandResult.Fail(ReservedDisplayNameError(newName));
        // Shared resolver with create: description unless it is a localization
        // key, else a legacy (non-canonical) name, else the type name itself.
        string? oldName = AlgoTypeNames.DisplayNameOf(algo) ?? algo.name;

        // BUG FIX: Core uses AlgorithmData.name as the algorithm type identifier
        // (e.g. "Shot", "Shots Group") in a switch statement. Overwriting it with a
        // user display name causes the algo to silently fail to start. The label
        // goes in description + the info argument; name is re-canonicalised.
        AlgorithmData request = BuildRenameRequest(algo, newName);

        NotificationMessageData? notification = conn.SendAlgorithmRequest(request, AlgoActionType.SAVE);

        if (notification == null)
        {
            return VendorReply.Unconfirmed(
                $"[{conn.Name}] Algorithm {id}: rename '{oldName}' → '{newName}'",
                new { Server = conn.Name, id, OldName = oldName, NewName = newName });
        }

        return notification.IsOk
            ? CommandResult.Ok($"[{conn.Name}] Algorithm {id}: renamed '{oldName}' → '{newName}' ✓",
                new { Server = conn.Name, id, OldName = oldName, NewName = newName })
            : CommandResult.Fail($"[{conn.Name}] Algorithm {id}: rename FAILED — {notification.notificationCode}: {notification.msgString}");
    }

    #endregion

    #region Config View / Edit

    private CommandResult HandleConfig(string[] args, string? targetProfile)
    {
        if (args.Length < 1 || !long.TryParse(args[0], out long id))
        {
            return CommandResult.Fail("Usage: algos config <id> [set <key> <value>]");
        }

        CoreConnection? conn = ResolveConnection(targetProfile, out CommandResult? error);
        if (conn == null)
        {
            return error!;
        }

        AlgorithmData? algo = conn.AlgoStore.FindById(id);
        if (algo == null)
        {
            return CommandResult.Fail($"[{conn.Name}] Algorithm {id} not found.");
        }

        // algos config <id> set <key> <value>
        if (args.Length >= 4 && args[1].Equals("set", StringComparison.OrdinalIgnoreCase))
        {
            string? paramKey = args[2];
            string? paramValue = string.Join(" ", args, 3, args.Length - 3);
            return SetConfigParam(conn, algo, paramKey, paramValue);
        }

        // algos config <id> — view config
        return ViewConfig(conn, algo);
    }

    private CommandResult ViewConfig(CoreConnection conn, AlgorithmData algo)
    {
        AlgorithmConfig? config = AlgorithmStore.ParseConfig(algo);
        if (config == null)
        {
            return CommandResult.Fail($"[{conn.Name}] Algorithm {algo.id}: no configuration data (argsJson empty or unparseable).");
        }

        var data = new List<object>(config.Parameters.Count);
        foreach (AlgorithmParameter p in config.Parameters)
        {
            data.Add(new
            {
                p.Key,
                p.Label,
                Value = p.DisplayValue,
                Type = p.ValueType,
                p.Unit,
                p.Group,
                Positive = p.UseOnlyPositiveValue ? "yes" : ""
            });
        }

        return CommandResult.Ok(
            $"[{conn.Name}] Algorithm {algo.id} ({algo.name}) — {config.Signature}: {config.Parameters.Count} parameter(s).",
            data);
    }

    private CommandResult SetConfigParam(CoreConnection conn, AlgorithmData algo, string paramKey, string paramValue)
    {
        (bool success, string? error) = AlgorithmStore.UpdateParameter(algo, paramKey, paramValue);
        if (!success)
        {
            return CommandResult.Fail($"[{conn.Name}] {error}");
        }

        return CommandResult.Ok(
            $"[{conn.Name}] Algorithm {algo.id} ({algo.name}): parameter '{paramKey}' set to '{paramValue}'.\n" +
            $"  Changes are LOCAL only. Use 'algos save {algo.id}' to persist to Core.",
            new { Server = conn.Name, algo.id, algo.name, ParameterKey = paramKey, NewValue = paramValue, Persisted = false });
    }

    #endregion

    #region Group Management

    private CommandResult ListGroups(string? targetProfile)
    {
        CoreConnection? conn = ResolveConnection(targetProfile, out CommandResult? error);
        if (conn == null)
        {
            return error!;
        }

        IReadOnlyList<AlgorithmGroupData>? groups = conn.AlgoStore.GetAllGroups();
        if (groups.Count == 0)
        {
            conn.ForceRefreshAlgos();
            groups = conn.AlgoStore.GetAllGroups();
        }
        if (groups.Count == 0)
        {
            return CommandResult.Ok($"[{conn.Name}] No algorithm groups loaded.");
        }

        var data = new List<object>(groups.Count);
        foreach (AlgorithmGroupData g in groups)
        {
            IReadOnlyList<AlgorithmData> algosInGroup = conn.AlgoStore.GetByGroup(g.id);
            int running = 0;
            foreach (AlgorithmData a in algosInGroup)
            {
                if (a.isRunning)
                {
                    running++;
                }
            }

            data.Add(new
            {
                g.id,
                g.name,
                GroupType = g.groupType.ToString(),
                AlgoCount = algosInGroup.Count,
                Running = running,
                Stopped = algosInGroup.Count - running
            });
        }

        return CommandResult.Ok($"[{conn.Name}] {groups.Count} group(s).", data);
    }

    private CommandResult ListGroupAlgos(string[] args, string? targetProfile)
    {
        CoreConnection? conn = ResolveConnection(targetProfile, out CommandResult? error);
        if (conn == null)
        {
            return error!;
        }

        if (args.Length < 1 || !long.TryParse(args[0], out long groupId))
        {
            return CommandResult.Fail("Usage: algos group <groupId>");
        }

        AlgorithmGroupData? group = conn.AlgoStore.FindGroupById(groupId);
        string? groupName = group?.name ?? $"(group {groupId})";

        IReadOnlyList<AlgorithmData>? algos = conn.AlgoStore.GetByGroup(groupId);
        if (algos.Count == 0)
        {
            return CommandResult.Ok($"[{conn.Name}] Group '{groupName}' ({groupId}): no algorithms.");
        }

        int running = 0;
        foreach (AlgorithmData a in algos)
        {
            if (a.isRunning)
            {
                running++;
            }
        }

        var data = new List<object>(algos.Count);
        foreach (AlgorithmData a in algos)
        {
            data.Add(new
            {
                a.id,
                name = ResolveDisplayName(a),
                CoreName = a.name,
                a.signature,
                Running = a.isRunning ? "YES" : "no",
                Market = a.marketType.ToString(),
                isRunning = a.isRunning,
                a.symbol
            });
        }

        return CommandResult.Ok(
            $"[{conn.Name}] Group '{groupName}' ({groupId}): {algos.Count} algo(s), {running} running.",
            data);
    }

    private CommandResult CloneGroup(string[] args, string? targetProfile)
    {
        CoreConnection? conn = ResolveConnection(targetProfile, out CommandResult? error);
        if (conn == null)
        {
            return error!;
        }

        if (args.Length < 1 || !long.TryParse(args[0], out long groupId))
        {
            return CommandResult.Fail("Usage: algos clone-group <groupId>");
        }

        AlgorithmGroupData? group = conn.AlgoStore.FindGroupById(groupId);
        if (group == null)
        {
            return CommandResult.Fail($"[{conn.Name}] Group {groupId} not found.");
        }

        NotificationMessageData? notification =
            conn.SendAlgorithmGroupRequest(group, AlgoActionType.CLONE_GROUP);

        if (notification == null)
        {
            return VendorReply.Unconfirmed(
                $"[{conn.Name}] Group '{group.name}' ({groupId}): CLONE",
                new { Server = conn.Name, GroupId = groupId, GroupName = group.name, Action = "CLONE_GROUP" });
        }

        return notification.IsOk
            ? CommandResult.Ok($"[{conn.Name}] Group '{group.name}' ({groupId}): CLONED ✓",
                new { Server = conn.Name, GroupId = groupId, GroupName = group.name, Action = "CLONE_GROUP" })
            : CommandResult.Fail($"[{conn.Name}] Group '{group.name}' ({groupId}): CLONE FAILED — {notification.notificationCode}: {notification.msgString}");
    }

    /// <summary>
    /// Delete a folder (algorithm group) and everything in it. Since MTCore
    /// 0.7.25589 this is AlgorithmFolderRemoveRequestData over ALGORITHMS_REQUEST;
    /// the old AlgorithmData-vs-AlgorithmListData routing split is gone.
    /// </summary>
    private CommandResult DeleteGroup(string[] args, string? targetProfile, bool confirmed)
    {
        CoreConnection? conn = ResolveConnection(targetProfile, out CommandResult? error);
        if (conn == null)
        {
            return error!;
        }

        if (args.Length < 1 || !long.TryParse(args[0], out long groupId))
        {
            return CommandResult.Fail("Usage: algos delete-group <groupId> --confirm");
        }

        AlgorithmGroupData? group = conn.AlgoStore.FindGroupById(groupId);
        if (group == null)
        {
            return CommandResult.Ok($"[{conn.Name}] Group {groupId}: already deleted (not found).",
                new { Server = conn.Name, GroupId = groupId, Status = "already_deleted" });
        }

        IReadOnlyList<AlgorithmData>? algosInGroup = conn.AlgoStore.GetByGroup(groupId);
        int runningCount = 0;
        foreach (AlgorithmData a in algosInGroup)
        {
            if (a.isRunning)
            {
                runningCount++;
            }
        }

        // Safety gate
        if (!confirmed)
        {
            return CommandResult.Fail(
                $"[{conn.Name}] ⚠ DELETE group '{group.name}' ({groupId}) containing {algosInGroup.Count} algorithm(s)?\n" +
                (runningCount > 0 ? $"  WARNING: {runningCount} algorithm(s) are currently RUNNING!\n" : "") +
                $"  This is IRREVERSIBLE. Re-run with --confirm flag:\n" +
                $"  algos delete-group {groupId} --confirm");
        }

        // AlgorithmFolderRemoveRequestData carries the folder id; the core
        // removes the folder and everything in it.
        NotificationMessageData? notification =
            conn.SendAlgorithmGroupRequest(group, AlgoActionType.DELETE_GROUP);

        if (notification == null)
        {
            return VendorReply.Unconfirmed(
                $"[{conn.Name}] Group '{group.name}' ({groupId}): DELETE",
                new { Server = conn.Name, GroupId = groupId, GroupName = group.name, AlgosRemoved = algosInGroup.Count });
        }

        return notification.IsOk
            ? CommandResult.Ok($"[{conn.Name}] Group '{group.name}' ({groupId}): DELETED ✓ ({algosInGroup.Count} algos removed)",
                new { Server = conn.Name, GroupId = groupId, GroupName = group.name, AlgosRemoved = algosInGroup.Count })
            : CommandResult.Fail($"[{conn.Name}] Group '{group.name}' ({groupId}): DELETE FAILED — {notification.notificationCode}: {notification.msgString}");
    }

    #endregion

    #region Utilities

    private static string SafeFromUnixMs(long unixMs)
    {
        try
        {
            if (unixMs <= 0 || unixMs > 253402300799000L)
            {
                return "(not set)";
            }

            return DateTimeOffset.FromUnixTimeMilliseconds(unixMs).ToString("yyyy-MM-dd HH:mm:ss");
        }
        catch
        {
            return "(invalid)";
        }
    }

    #endregion

    #region Cross-Server Copy / Export

    /// <summary>
    /// Export an algorithm as portable JSON that can be imported on another server.
    /// Usage: algos export &lt;id&gt; [@source]
    /// </summary>
    private CommandResult ExportAlgo(string[] args, string? sourceProfile)
    {
        CoreConnection? conn = ResolveConnection(sourceProfile, out CommandResult? error);
        if (conn == null)
        {
            return error!;
        }

        if (args.Length < 1 || !long.TryParse(args[0], out long id))
        {
            return CommandResult.Fail("Usage: algos export <id>");
        }

        AlgorithmData? algo = conn.AlgoStore.FindById(id);
        if (algo == null)
        {
            return CommandResult.Fail($"[{conn.Name}] Algorithm {id} not found.");
        }

        // Build portable export object
        AlgorithmConfig? config = AlgorithmStore.ParseConfig(algo);
        var exportData = new
        {
            algo.name,
            algo.signature,
            algo.description,
            symbol = algo.symbol,
            market = algo.marketType.ToString(),
            marketTypeInt = (int)algo.marketType,
            groupType = algo.groupType.ToString(),
            groupTypeInt = (int)algo.groupType,
            algo.isTradingAlgo,
            algo.version,
            algo.argsJson,
            parameters = FormatExportParams(config),
            exportedFrom = conn.Name,
            exportedAt = DateTime.UtcNow.ToString("yyyy-MM-dd HH:mm:ss UTC")
        };

        return CommandResult.Ok(
            $"[{conn.Name}] Algorithm {id} ({algo.name}) exported. Use the data field for cross-server import.",
            exportData);
    }

    /// <summary>
    /// Copy an algorithm from one server to another.
    /// The source is determined by @profile (or active connection).
    /// The destination is the LAST @-prefixed arg found in subArgs (after the id).
    /// 
    /// Usage patterns:
    ///   algos copy &lt;id&gt; @destination --confirm           (source = active)
    ///   algos copy &lt;id&gt; @source @destination --confirm   (explicit source)
    ///   
    /// In MCP mode, source_profile and destination_profile are explicit parameters.
    /// </summary>
    private CommandResult CopyAlgo(string[] args, string? sourceProfile, bool confirmed)
    {
        // Parse: we need an ID and a to:destination from args.
        // @profile (sourceProfile) was already extracted by ExecuteAsync as the source server.
        // Destination uses "to:profileName" syntax to avoid conflict with @ parsing.
        // In MCP mode: "algos copy 123 to:profile_B @profile_A --confirm"
        // In REPL mode: "algos copy 123 @destination --confirm" (source = active)
        string? destinationProfile = null;
        var cleanedArgs = new List<string>();

        foreach (string arg in args)
        {
            if (arg.StartsWith("to:", StringComparison.OrdinalIgnoreCase))
            {
                destinationProfile = arg[3..];
            }
            else if (arg.StartsWith('@'))
            {
                destinationProfile = arg[1..];  // REPL-mode: @dest also works
            }
            else
            {
                cleanedArgs.Add(arg);
            }
        }

        if (cleanedArgs.Count < 1 || !long.TryParse(cleanedArgs[0], out long algoId))
        {
            return CommandResult.Fail(
                "Usage: algos copy <id> @destination [--confirm]\n" +
                "  Copies from active server (or @source if specified before subcommand) to @destination.\n" +
                "  Example: algos copy 123456 @profile_A --confirm");
        }

        if (destinationProfile == null)
        {
            return CommandResult.Fail("Missing destination. Usage: algos copy <id> @destination --confirm");
        }

        // Source connection
        CoreConnection? sourceConn = ResolveConnection(sourceProfile, out CommandResult? srcError);
        if (sourceConn == null)
        {
            return srcError!;
        }

        // Destination connection
        CoreConnection? destConn = _manager.Get(destinationProfile);
        if (destConn == null)
        {
            return CommandResult.Fail($"Destination '{destinationProfile}' not found. Use 'status' to see connections.");
        }

        if (!destConn.IsConnected)
        {
            return CommandResult.Fail($"Destination '{destinationProfile}' is not connected.");
        }

        if (sourceConn.Name == destConn.Name)
        {
            return CommandResult.Fail("Source and destination are the same server. Use 'algos clone-group' for same-server cloning.");
        }

        // Find algo on source
        AlgorithmData? algo = sourceConn.AlgoStore.FindById(algoId);
        if (algo == null)
        {
            return CommandResult.Fail($"[{sourceConn.Name}] Algorithm {algoId} not found.");
        }

        if (algo.isRunning)
        {
            return CommandResult.Fail($"[{sourceConn.Name}] Algorithm {algoId} ({algo.name}) is running. Stop it first.");
        }

        // Preview
        if (!confirmed)
        {
            AlgorithmConfig? config = AlgorithmStore.ParseConfig(algo);
            int paramCount = config?.Parameters?.Count ?? 0;

            return CommandResult.Ok(
                $"COPY PREVIEW — DRY RUN\n" +
                $"  Source:      {sourceConn.Name} ({sourceConn.Profile.Exchange})\n" +
                $"  Destination: {destConn.Name} ({destConn.Profile.Exchange})\n" +
                $"  Algorithm:   {algo.name} ({algo.signature})\n" +
                $"  Symbol:      {algo.symbol} ({algo.marketType})\n" +
                $"  Parameters:  {paramCount}\n" +
                $"  ArgsJson:    {algo.argsJson?.Length ?? 0} chars\n\n" +
                $"Add --confirm to execute: algos copy {algoId} @{destinationProfile} --confirm",
                new
                {
                    Source = sourceConn.Name,
                    Destination = destConn.Name,
                    algo.name,
                    algo.signature,
                    algo.symbol,
                    Market = algo.marketType.ToString(),
                    ParameterCount = paramCount,
                    DryRun = true
                });
        }

        // Create copy for destination
        var newAlgo = new AlgorithmData(algo)
        {
            id = -1,  // Signal new algorithm
            isRunning = false,
            isProcessing = false,
            groupID = 0  // No group on destination (different server)
        };

        NotificationMessageData? notification = destConn.SendAlgorithmRequest(newAlgo, AlgoActionType.SAVE);

        if (notification == null)
        {
            return VendorReply.Unconfirmed(
                $"[{sourceConn.Name} → {destConn.Name}] Algorithm '{algo.name}' copy",
                new { Source = sourceConn.Name, Destination = destConn.Name, AlgorithmName = algo.name, Signature = algo.signature });
        }

        return notification.IsOk
            ? CommandResult.Ok(
                $"[{sourceConn.Name} → {destConn.Name}] Algorithm '{algo.name}' ({algo.signature}) COPIED ✓",
                new { Source = sourceConn.Name, Destination = destConn.Name, algo.name, algo.signature, Success = true })
            : CommandResult.Fail(
                $"[{sourceConn.Name} → {destConn.Name}] Copy FAILED — {notification.notificationCode}: {notification.msgString}");
    }

    #endregion

    #region File-backed Clipboard (copy-to-clipboard / paste / import-json)

    /// <summary>
    /// Serialise an algorithm to the schema-versioned clipboard.
    /// Read-only: never mutates the source profile.
    /// </summary>
    private CommandResult CopyToClipboard(string[] args, string? sourceProfile)
    {
        CoreConnection? conn = ResolveConnection(sourceProfile, out CommandResult? error);
        if (conn == null) return error!;
        if (args.Length < 1 || !long.TryParse(args[0], out long id))
            return CommandResult.Fail("Usage: algos copy-to-clipboard <id> [@profile]");
        AlgorithmData? algo = conn.AlgoStore.FindById(id);
        if (algo == null) return CommandResult.Fail($"[{conn.Name}] Algorithm {id} not found.");

        var payload = BuildExportPayload(conn, algo);
        string json = payload.ToString(Newtonsoft.Json.Formatting.None);
        AlgorithmClipboard.Save(json);
        return CommandResult.Ok(
            $"[{conn.Name}] Algorithm {id} ({algo.name}) → clipboard. " +
            $"Schema={AlgorithmClipboard.CurrentSchemaVersion}, exchange={conn.Profile.Exchange}, " +
            $"symbol={algo.symbol}, market={algo.marketType}.",
            new
            {
                Source = conn.Name,
                Exchange = conn.Profile.Exchange.ToString(),
                AlgorithmId = id,
                algo.name,
                algo.signature,
                algo.symbol,
                Market = algo.marketType.ToString(),
                SchemaVersion = AlgorithmClipboard.CurrentSchemaVersion,
                ClipboardFile = AlgorithmClipboard.ClipboardFile,
                JsonBytes = json.Length,
            });
    }

    /// <summary>
    /// Read the clipboard JSON, validate schema, run edge-case
    /// pre-flight (symbol/market/duplicate/blacklist), and dispatch to the
    /// target connection.  Optional <c>--override-symbol</c> / <c>--override-market</c>
    /// flags let the caller force the paste through a known mismatch.
    /// </summary>
    private CommandResult PasteFromClipboard(string[] args, string? targetProfile, bool confirmed)
    {
        string? json = AlgorithmClipboard.Load();
        if (json == null) return CommandResult.Fail("Clipboard is empty. Run 'algos copy-to-clipboard <id>' first.");
        return ApplyPayload(json, args, targetProfile, confirmed, sourceLabel: "clipboard");
    }

    /// <summary>
    /// Direct inline JSON paste (the automation-friendly form;
    /// avoids the clipboard-file hop).  Same edge-case pre-flight as paste.
    /// </summary>
    private CommandResult ImportFromJson(string[] args, string? targetProfile, bool confirmed)
    {
        var flags = ParseFlagsList(args);
        if (!flags.TryGetValue("--payload", out string? payload) || string.IsNullOrWhiteSpace(payload))
            return CommandResult.Fail(
                "Usage: algos import-json --payload <json|b64> [@destination] [--override-symbol X] [--override-market FUTURES] --confirm");
        // The MCP dispatcher base64-encodes the payload to avoid the REPL splitter
        // mangling raw JSON spaces/quotes; the REPL form accepts either base64 or
        // raw JSON.  Detect by trying base64 first.
        string decoded = TryDecodeBase64Utf8(payload) ?? payload;
        return ApplyPayload(decoded, args, targetProfile, confirmed, sourceLabel: "import-json");
    }

    private static string? TryDecodeBase64Utf8(string s)
    {
        if (string.IsNullOrWhiteSpace(s) || s.TrimStart().StartsWith("{")) return null;
        try
        {
            byte[] bytes = Convert.FromBase64String(s.Trim());
            string str = System.Text.Encoding.UTF8.GetString(bytes);
            if (str.TrimStart().StartsWith("{")) return str;
            return null;
        }
        catch { return null; }
    }

    private CommandResult ApplyPayload(string json, string[] args, string? targetProfile, bool confirmed, string sourceLabel)
    {
        // Parse override flags + force flag.
        var flags = ParseFlagsList(args);
        string? overrideSymbol = flags.GetValueOrDefault("--override-symbol");
        string? overrideMarketRaw = flags.GetValueOrDefault("--override-market");
        bool force = flags.ContainsKey("--force");

        // Resolve destination connection BEFORE accepting the JSON — fail fast
        // on disconnected destination rather than after a wasted parse.
        CoreConnection? destConn = ResolveConnection(targetProfile, out CommandResult? error);
        if (destConn == null) return error!;

        JObject payload;
        try { payload = JObject.Parse(json); }
        catch (Exception ex) { return CommandResult.Fail($"Clipboard ({sourceLabel}) JSON unparseable: {ex.Message}"); }

        // Schema-version gate — refuse to silently apply a payload from a
        // different MTCore generation.  The caller can re-export with the
        // current schema or update the importing client.
        string? schemaErr = AlgorithmClipboard.ValidateSchema(payload);
        if (schemaErr != null) return CommandResult.Fail(schemaErr);

        string sourceExchangeName = payload[AlgorithmClipboard.ExportedFromExchangeField]?.Value<string>() ?? "UNKNOWN";
        string sourceProfileName = payload[AlgorithmClipboard.ExportedFromProfileField]?.Value<string>() ?? "?";
        JObject? algoObj = payload[AlgorithmClipboard.AlgorithmField] as JObject;
        if (algoObj == null) return CommandResult.Fail(
            $"Payload ({sourceLabel}) missing '{AlgorithmClipboard.AlgorithmField}' block. Re-export with current schema.");

        string sourceSymbol = algoObj["symbol"]?.Value<string>() ?? "";
        string sourceMarketName = algoObj["market"]?.Value<string>() ?? "FUTURES";
        string sourceName = algoObj["name"]?.Value<string>() ?? "?";
        string sourceSignature = algoObj["signature"]?.Value<string>() ?? "?";

        // Pre-flight 1: symbol-mismatch detection across exchanges.
        Enum.TryParse<ExchangeType>(sourceExchangeName, ignoreCase: true, out var srcExEnum);
        ExchangeType dstExEnum = destConn.Profile.Exchange;
        string destSymbol = overrideSymbol ?? sourceSymbol;
        string? symbolWarning = null;
        if (overrideSymbol == null && srcExEnum != dstExEnum && !ExchangeSymbolMap.SameFormat(srcExEnum, dstExEnum))
        {
            string? suggested = ExchangeSymbolMap.Suggest(sourceSymbol, srcExEnum, dstExEnum,
                ParseMarket(sourceMarketName));
            return CommandResult.Fail(
                "symbol_mismatch: cross-exchange paste requires override_symbol.\n" +
                $"  source_symbol:        {sourceSymbol}\n" +
                $"  source_exchange:      {srcExEnum}\n" +
                $"  destination_exchange: {dstExEnum}\n" +
                $"  suggested_symbol:     {suggested ?? "(no automatic mapping; specify --override-symbol)"}\n" +
                $"  retry:                algos paste-from-clipboard @{destConn.Name} " +
                $"--override-symbol {suggested ?? "<symbol>"} --confirm");
        }

        // Pre-flight 2: market-type override sanity check.
        MarketType destMarket = ParseMarket(sourceMarketName);
        if (overrideMarketRaw != null)
        {
            if (!Enum.TryParse<MarketType>(overrideMarketRaw, ignoreCase: true, out var parsedMt) ||
                !Enum.IsDefined(typeof(MarketType), parsedMt))
                return CommandResult.Fail($"Invalid --override-market '{overrideMarketRaw}'. " +
                    "Allowed: SPOT, MARGIN, FUTURES, DELIVERY.");
            destMarket = parsedMt;
        }
        bool marketMismatch = destMarket != ParseMarket(sourceMarketName);

        // Pre-flight 3: duplicate detection on destination (same name + symbol + market).
        AlgorithmData? duplicate = null;
        foreach (var existing in destConn.AlgoStore.GetAll())
        {
            if (string.Equals(existing.name, sourceName, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(existing.symbol, destSymbol, StringComparison.OrdinalIgnoreCase) &&
                existing.marketType == destMarket)
            {
                duplicate = existing;
                break;
            }
        }

        // Pre-flight 4: dry-run preview if not --confirm.  Returns warnings + suggested
        // command WITHOUT touching the destination.
        if (!confirmed)
        {
            var warnings = new List<string>();
            if (marketMismatch) warnings.Add($"market_type_changed: {sourceMarketName} → {destMarket} " +
                "(MTCore will validate compatibility server-side)");
            if (duplicate != null) warnings.Add($"duplicate_detected: existing algorithm id={duplicate.id} on " +
                $"{destConn.Name} matches name + symbol + market (paste will create a separate copy)");
            // Blacklist check is best-effort: only fires if profile-settings store has loaded.
            string? blacklistWarn = TryDetectBlacklistConflict(destConn, destSymbol, destMarket);
            if (blacklistWarn != null) warnings.Add(blacklistWarn);

            return CommandResult.Ok(
                $"PASTE PREVIEW — DRY RUN ({sourceLabel})\n" +
                $"  Source:       {sourceProfileName} ({sourceExchangeName})\n" +
                $"  Destination:  {destConn.Name} ({destConn.Profile.Exchange})\n" +
                $"  Algorithm:    {sourceName} ({sourceSignature})\n" +
                $"  Symbol:       {sourceSymbol} → {destSymbol}\n" +
                $"  Market:       {sourceMarketName} → {destMarket}\n" +
                $"  Warnings:     {(warnings.Count == 0 ? "(none)" : string.Join("; ", warnings))}\n" +
                $"\nAdd --confirm to execute.",
                new
                {
                    DryRun = true,
                    SourceLabel = sourceLabel,
                    Source = sourceProfileName,
                    SourceExchange = sourceExchangeName,
                    Destination = destConn.Name,
                    DestinationExchange = destConn.Profile.Exchange.ToString(),
                    AlgorithmName = sourceName,
                    AlgorithmSignature = sourceSignature,
                    SourceSymbol = sourceSymbol,
                    DestinationSymbol = destSymbol,
                    SourceMarket = sourceMarketName,
                    DestinationMarket = destMarket.ToString(),
                    Warnings = warnings,
                    DuplicateAlgorithmId = duplicate?.id,
                });
        }

        // Build the destination AlgorithmData and dispatch.  We rebuild it
        // from the parsed JSON rather than from a source connection so the
        // paste works even when the source bench is offline.
        var newAlgo = BuildAlgorithmDataFromPayload(algoObj, destSymbol, destMarket, destConn);
        NotificationMessageData? notification =
            destConn.SendAlgorithmRequest(newAlgo, AlgoActionType.SAVE);
        var resultWarnings = new List<string>();
        if (marketMismatch) resultWarnings.Add($"market_type_changed: {sourceMarketName} → {destMarket}");
        if (duplicate != null) resultWarnings.Add($"duplicate_detected: existing id={duplicate.id}");
        string? blacklistApplied = TryDetectBlacklistConflict(destConn, destSymbol, destMarket);
        if (blacklistApplied != null) resultWarnings.Add(blacklistApplied);

        if (notification == null)
        {
            return VendorReply.Unconfirmed(
                $"[{sourceProfileName} → {destConn.Name}] Paste '{sourceName}'",
                new { Destination = destConn.Name, AlgorithmName = sourceName, Warnings = resultWarnings });
        }

        if (!notification.IsOk)
            return CommandResult.Fail(
                $"[{sourceProfileName} → {destConn.Name}] Paste FAILED — {notification.notificationCode}: {notification.msgString}");

        return CommandResult.Ok(
            $"[{sourceProfileName} → {destConn.Name}] Algorithm '{sourceName}' ({sourceSignature}) PASTED ✓ " +
            $"symbol={destSymbol} market={destMarket}" +
            (resultWarnings.Count == 0 ? "" : " | warnings: " + string.Join("; ", resultWarnings)),
            new
            {
                Source = sourceProfileName,
                SourceExchange = sourceExchangeName,
                Destination = destConn.Name,
                DestinationExchange = destConn.Profile.Exchange.ToString(),
                AlgorithmName = sourceName,
                AlgorithmSignature = sourceSignature,
                DestinationSymbol = destSymbol,
                DestinationMarket = destMarket.ToString(),
                Success = true,
                Warnings = resultWarnings,
            });
    }

    private static JObject BuildExportPayload(CoreConnection conn, AlgorithmData algo)
    {
        var algoJson = new JObject
        {
            ["name"] = algo.name,
            ["signature"] = algo.signature,
            ["description"] = algo.description,
            ["symbol"] = algo.symbol,
            ["market"] = algo.marketType.ToString(),
            ["marketTypeInt"] = (int)algo.marketType,
            ["groupType"] = algo.groupType.ToString(),
            ["groupTypeInt"] = (int)algo.groupType,
            ["isTradingAlgo"] = algo.isTradingAlgo,
            ["version"] = algo.version,
            ["argsJson"] = algo.argsJson ?? "",
        };
        return new JObject
        {
            [AlgorithmClipboard.SchemaVersionField] = AlgorithmClipboard.CurrentSchemaVersion,
            [AlgorithmClipboard.ExportedFromExchangeField] = conn.Profile.Exchange.ToString(),
            [AlgorithmClipboard.ExportedFromProfileField] = conn.Name,
            ["exported_at"] = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ"),
            [AlgorithmClipboard.AlgorithmField] = algoJson,
        };
    }

    private static AlgorithmData BuildAlgorithmDataFromPayload(JObject algoObj, string destSymbol, MarketType destMarket, CoreConnection destConn)
    {
        var algo = new AlgorithmData
        {
            id = -1,
            name = algoObj["name"]?.Value<string>() ?? "",
            signature = algoObj["signature"]?.Value<string>() ?? "",
            description = algoObj["description"]?.Value<string>() ?? "",
            symbol = destSymbol,
            marketType = destMarket,
            isTradingAlgo = algoObj["isTradingAlgo"]?.Value<bool>() ?? true,
            argsJson = algoObj["argsJson"]?.Value<string>() ?? "",
            isRunning = false,
            isProcessing = false,
            groupID = 0,
            version = algoObj["version"]?.Value<int>() ?? 0,
        };
        if (algoObj["groupTypeInt"] is JValue gt && gt.Type == JTokenType.Integer)
        {
            try { algo.groupType = (AlgorithmGroupType)gt.Value<int>(); }
            catch { /* leave default */ }
        }
        return algo;
    }

    private static MarketType ParseMarket(string s)
    {
        if (Enum.TryParse<MarketType>(s, ignoreCase: true, out var mt) && Enum.IsDefined(typeof(MarketType), mt))
            return mt;
        return MarketType.FUTURES;
    }

    private static string? TryDetectBlacklistConflict(CoreConnection conn, string symbol, MarketType market)
    {
        if (!conn.ProfileSettingsStore.HasData) return null;
        string? raw = conn.ProfileSettingsStore.GetValue("BlackList");
        if (string.IsNullOrWhiteSpace(raw)) return null;
        try
        {
            var arr = JArray.Parse(raw);
            foreach (var entry in arr)
            {
                if (entry is not JObject o) continue;
                int? entryMarket = (int?)o["MarketType"];
                string? entrySymbol = (string?)o["Symbol"];
                if (entryMarket == (int)market && string.Equals(entrySymbol, symbol, StringComparison.OrdinalIgnoreCase))
                    return $"blacklist_conflict: {symbol} ({market}) is blacklisted on {conn.Name}; paste will land but MTCore may refuse to run it";
            }
        }
        catch { return null; }
        return null;
    }

    private static Dictionary<string, string> ParseFlagsList(string[] args)
    {
        var d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < args.Length; i++)
        {
            if (!args[i].StartsWith("--")) continue;
            if (i + 1 < args.Length && !args[i + 1].StartsWith("--"))
            {
                d[args[i]] = args[i + 1];
                i++;
            }
            else
            {
                d[args[i]] = "true";
            }
        }
        return d;
    }

    // ── bulk-edit ──────────────────────────────────────────────

    /// <summary>
    /// Fan out a single field-level mutation across many algos
    /// in one call.  Dry-run by default (no <c>--confirm</c>) returns a
    /// per-algo diff preview.  With <c>--confirm</c> each affected algo is
    /// saved via <see cref="CoreConnection.SendAlgorithmRequest"/>; failures
    /// are tolerated and surfaced in a per-row <c>partial_result</c>
    /// structure (we never abort the batch on first failure).
    ///
    /// CLI:
    ///   algos bulk-edit [@profile]
    ///       --filter <base64 JSON: {"ids":[...]} | {"group_id":N} | {"all":true}>
    ///       --mutation <base64 JSON: {"whitelist_add":[...]} | {"whitelist_remove":[...]} | {"set":{k:v}}>
    ///       --confirm
    /// </summary>
    private CommandResult BulkEdit(string[] args, string? targetProfile, bool confirmed)
    {
        CoreConnection? conn = ResolveConnection(targetProfile, out CommandResult? error);
        if (conn == null) return error!;

        var flags = ParseFlagsList(args);
        if (!flags.TryGetValue("--filter", out string? filterRaw))
            return CommandResult.Fail("Usage: algos bulk-edit --filter <JSON|b64> --mutation <JSON|b64> [--confirm]");
        if (!flags.TryGetValue("--mutation", out string? mutationRaw))
            return CommandResult.Fail("Missing --mutation. " +
                "Examples: {\"whitelist_add\":[\"ETHUSDT\"]}, {\"whitelist_remove\":[\"XRPUSDT\"]}, {\"set\":{\"key\":\"value\"}}.");

        string filterJson = TryDecodeBase64Utf8(filterRaw) ?? filterRaw;
        string mutationJson = TryDecodeBase64Utf8(mutationRaw) ?? mutationRaw;

        JObject filter, mutation;
        try { filter = JObject.Parse(filterJson); }
        catch (Exception ex) { return CommandResult.Fail($"--filter JSON unparseable: {ex.Message}"); }
        try { mutation = JObject.Parse(mutationJson); }
        catch (Exception ex) { return CommandResult.Fail($"--mutation JSON unparseable: {ex.Message}"); }

        var (mtype, err) = ValidateMutation(mutation);
        if (err != null) return CommandResult.Fail($"mutation_schema_error: {err}");

        var matched = ResolveFilter(conn, filter, out string? filterErr);
        if (filterErr != null) return CommandResult.Fail($"filter_error: {filterErr}");
        if (matched.Count == 0)
        {
            return CommandResult.Ok(
                $"[{conn.Name}] bulk-edit matched 0 algorithms (filter={filterJson}).",
                new { Server = conn.Name, Matched = 0, DryRun = !confirmed, Algos = new List<object>() });
        }

        // Per-algo plan: compute current → proposed, record warnings.
        var plan = new List<BulkEditPlanEntry>(matched.Count);
        foreach (var algo in matched)
            plan.Add(BuildPlanEntry(algo, mtype, mutation));

        if (!confirmed)
        {
            // Dry-run preview — no wire calls.
            var preview = plan.Select(e => new
            {
                e.AlgorithmId,
                e.Name,
                e.Signature,
                CurrentValue = e.CurrentValue,
                ProposedValue = e.ProposedValue,
                Warnings = e.Warnings,
                WillMutate = e.WillMutate,
                SchemaMismatch = e.SchemaMismatch,
            }).ToList<object>();
            int wouldMutate = plan.Count(e => e.WillMutate);
            int schemaIssues = plan.Count(e => e.SchemaMismatch);
            return CommandResult.Ok(
                $"BULK-EDIT PREVIEW (DRY RUN) — {plan.Count} algorithm(s) matched; " +
                $"{wouldMutate} would mutate, {schemaIssues} schema-mismatch.\n" +
                $"Add --confirm to apply.",
                new
                {
                    Server = conn.Name,
                    DryRun = true,
                    Matched = plan.Count,
                    WouldMutate = wouldMutate,
                    SchemaMismatches = schemaIssues,
                    Algos = preview,
                });
        }

        // Commit path — for each algo with WillMutate=true, mutate a COPY of the
        // cached row, then send SAVE. The cache is updated only when the core
        // confirms the write; a refused, timed-out or rejected row must not
        // leave the local view claiming a state the core never accepted.
        int applied = 0;
        int unconfirmed = 0;
        int rejected = 0;
        int unchanged = 0;
        var rows = new List<object>(plan.Count);
        foreach (var entry in plan)
        {
            if (entry.SchemaMismatch)
            {
                rows.Add(new
                {
                    entry.AlgorithmId,
                    entry.Name,
                    entry.Signature,
                    Success = false,
                    Reason = "schema_mismatch",
                    entry.Warnings,
                });
                // A row the mutation cannot be applied to is a refusal, not an
                // idempotent no-op. Counting it as unchanged let an all-
                // mismatch batch report "no change" success.
                rejected++;
                continue;
            }

            if (!entry.WillMutate)
            {
                rows.Add(new
                {
                    entry.AlgorithmId,
                    entry.Name,
                    entry.Signature,
                    Success = false,
                    Reason = "no_change_needed",
                    entry.Warnings,
                });
                unchanged++;
                continue;
            }

            // Cannot mutate a running algo. Refuse before touching a copy.
            if (entry.AlgoRef.isRunning)
            {
                rows.Add(new { entry.AlgorithmId, entry.Name, entry.Signature,
                    Success = false, Error = "algorithm_running: stop it first", entry.Warnings });
                rejected++;
                continue;
            }

            var request = new AlgorithmData(entry.AlgoRef);
            var (mutOk, mutErr) = ApplyMutation(request, mtype, mutation);
            if (!mutOk)
            {
                rows.Add(new { entry.AlgorithmId, entry.Name, entry.Signature,
                    Success = false, Error = mutErr, entry.Warnings });
                rejected++;
                continue;
            }

            NotificationMessageData? notif = conn.SendAlgorithmRequest(
                request, AlgoActionType.SAVE, timeoutMs: 15_000);
            if (notif == null)
            {
                rows.Add(new { entry.AlgorithmId, entry.Name, entry.Signature,
                    Success = false,
                    Error = "unconfirmed: sent, no reply — read back before retrying",
                    entry.Warnings });
                unconfirmed++;
                continue;
            }
            if (!notif.IsOk)
            {
                rows.Add(new { entry.AlgorithmId, entry.Name, entry.Signature,
                    Success = false,
                    Error = $"mtcore_rejected: {notif.notificationCode} {notif.msgString}",
                    entry.Warnings });
                rejected++;
                continue;
            }
            // Confirmed by the core: keep the local row in step with what was sent.
            entry.AlgoRef.argsJson = request.argsJson;
            entry.AlgoRef.description = request.description;
            rows.Add(new
            {
                entry.AlgorithmId,
                entry.Name,
                entry.Signature,
                Success = true,
                CurrentValue = entry.CurrentValue,
                NewValue = entry.ProposedValue,
                entry.Warnings,
            });
            applied++;
        }

        BulkWriteSummary summary = BulkWriteSummary.Create(
            requested: plan.Count,
            applied: applied,
            unconfirmed: unconfirmed,
            rejected: rejected,
            unchanged: unchanged);
        return summary.ToResult(
            $"[{conn.Name}] bulk-edit",
            new { Server = conn.Name, Matched = plan.Count, Rows = rows });
    }

    private List<AlgorithmData> ResolveFilter(CoreConnection conn, JObject filter, out string? error)
    {
        error = null;
        var all = conn.AlgoStore.GetAll();

        if (filter["all"]?.Value<bool>() == true)
            return all.ToList();

        if (filter["group_id"] is JValue gv && gv.Type == JTokenType.Integer)
        {
            long gid = gv.Value<long>();
            return all.Where(a => a.groupID == gid).ToList();
        }

        if (filter["ids"] is JArray ids)
        {
            var idSet = new HashSet<long>();
            foreach (var t in ids)
            {
                if (t.Type == JTokenType.Integer) idSet.Add(t.Value<long>());
                else if (t.Type == JTokenType.String && long.TryParse(t.Value<string>(), out long parsed)) idSet.Add(parsed);
            }
            return all.Where(a => idSet.Contains(a.id)).ToList();
        }

        error = "filter must specify one of: {\"all\":true}, {\"group_id\":N}, {\"ids\":[...]}";
        return new List<AlgorithmData>();
    }

    private enum BulkMutationKind { Unknown, WhitelistAdd, WhitelistRemove, Set }

    private static (BulkMutationKind, string? err) ValidateMutation(JObject mutation)
    {
        if (mutation["whitelist_add"] is JArray)   return (BulkMutationKind.WhitelistAdd, null);
        if (mutation["whitelist_remove"] is JArray)return (BulkMutationKind.WhitelistRemove, null);
        if (mutation["set"] is JObject)            return (BulkMutationKind.Set, null);
        return (BulkMutationKind.Unknown,
            "mutation must declare exactly one of: whitelist_add (array), whitelist_remove (array), set (object).");
    }

    private sealed class BulkEditPlanEntry
    {
        public required AlgorithmData AlgoRef;
        public required long AlgorithmId;
        public required string Name;
        public required string Signature;
        public string? CurrentValue;
        public string? ProposedValue;
        public bool WillMutate;
        public bool SchemaMismatch;
        public List<string> Warnings { get; } = new();
    }

    private BulkEditPlanEntry BuildPlanEntry(AlgorithmData algo, BulkMutationKind mtype, JObject mutation)
    {
        var entry = new BulkEditPlanEntry
        {
            AlgoRef = algo,
            AlgorithmId = algo.id,
            Name = algo.name ?? "",
            Signature = algo.signature ?? "",
        };

        switch (mtype)
        {
            case BulkMutationKind.WhitelistAdd:
            case BulkMutationKind.WhitelistRemove:
            {
                string? current = ReadArgValue(algo, "whiteList");
                if (current == null)
                {
                    entry.SchemaMismatch = true;
                    entry.Warnings.Add("schema_mismatch: argsJson has no 'whiteList' parameter (signature " + entry.Signature + ")");
                    return entry;
                }
                entry.CurrentValue = current;
                var values = (mutation[mtype == BulkMutationKind.WhitelistAdd ? "whitelist_add" : "whitelist_remove"] as JArray)!
                    .Where(t => t.Type == JTokenType.String)
                    .Select(t => t.Value<string>()!.Trim())
                    .Where(s => s.Length > 0)
                    .ToList();
                var currentSet = SplitCsv(current).ToList();
                List<string> nextList;
                if (mtype == BulkMutationKind.WhitelistAdd)
                {
                    nextList = currentSet.ToList();
                    foreach (string v in values)
                        if (!nextList.Any(x => string.Equals(x, v, StringComparison.OrdinalIgnoreCase)))
                            nextList.Add(v);
                }
                else
                {
                    nextList = currentSet
                        .Where(x => !values.Any(v => string.Equals(x, v, StringComparison.OrdinalIgnoreCase)))
                        .ToList();
                }
                string proposed = string.Join(",", nextList);
                entry.ProposedValue = proposed;
                entry.WillMutate = proposed != current;
                if (!entry.WillMutate) entry.Warnings.Add("no_change: whiteList already in desired state");
                if (entry.WillMutate)
                {
                    string? blacklistConflict = DetectBlacklistConflict(algo, values);
                    if (blacklistConflict != null) entry.Warnings.Add(blacklistConflict);
                }
                return entry;
            }

            case BulkMutationKind.Set:
            {
                var kvBlock = (JObject)mutation["set"]!;
                if (kvBlock.Count == 0)
                {
                    entry.SchemaMismatch = true;
                    entry.Warnings.Add("schema_mismatch: 'set' block is empty");
                    return entry;
                }
                // Pre-check every key in the set block exists on the algo's argsJson.
                var diffs = new List<string>();
                foreach (var prop in kvBlock.Properties())
                {
                    string? cur = ReadArgValue(algo, prop.Name);
                    if (cur == null)
                    {
                        entry.SchemaMismatch = true;
                        entry.Warnings.Add($"schema_mismatch: argsJson has no '{prop.Name}' parameter on {entry.Signature}");
                        return entry;
                    }
                    string newVal = prop.Value.Type switch
                    {
                        JTokenType.String => prop.Value.Value<string>() ?? "",
                        JTokenType.Boolean => prop.Value.Value<bool>() ? "ON" : "OFF",
                        _ => prop.Value.ToString(),
                    };
                    diffs.Add($"{prop.Name}: {cur} → {newVal}");
                    if (newVal != cur) entry.WillMutate = true;
                }
                entry.CurrentValue = "—";
                entry.ProposedValue = string.Join(" | ", diffs);
                if (!entry.WillMutate) entry.Warnings.Add("no_change: all set keys already in desired state");
                return entry;
            }
        }
        entry.SchemaMismatch = true;
        return entry;
    }

    private static (bool, string?) ApplyMutation(AlgorithmData algo, BulkMutationKind mtype, JObject mutation)
    {
        switch (mtype)
        {
            case BulkMutationKind.WhitelistAdd:
            case BulkMutationKind.WhitelistRemove:
            {
                string? current = ReadArgValue(algo, "whiteList");
                if (current == null) return (false, "schema_mismatch_at_apply: whiteList vanished");
                var values = (mutation[mtype == BulkMutationKind.WhitelistAdd ? "whitelist_add" : "whitelist_remove"] as JArray)!
                    .Where(t => t.Type == JTokenType.String)
                    .Select(t => t.Value<string>()!.Trim())
                    .Where(s => s.Length > 0)
                    .ToList();
                var currentSet = SplitCsv(current).ToList();
                List<string> nextList;
                if (mtype == BulkMutationKind.WhitelistAdd)
                {
                    nextList = currentSet.ToList();
                    foreach (string v in values)
                        if (!nextList.Any(x => string.Equals(x, v, StringComparison.OrdinalIgnoreCase)))
                            nextList.Add(v);
                }
                else
                {
                    nextList = currentSet
                        .Where(x => !values.Any(v => string.Equals(x, v, StringComparison.OrdinalIgnoreCase)))
                        .ToList();
                }
                string proposed = string.Join(",", nextList);
                var (ok, e) = AlgorithmStore.UpdateParameter(algo, "whiteList", proposed);
                return (ok, e);
            }
            case BulkMutationKind.Set:
            {
                var kv = (JObject)mutation["set"]!;
                foreach (var prop in kv.Properties())
                {
                    string newVal = prop.Value.Type switch
                    {
                        JTokenType.String => prop.Value.Value<string>() ?? "",
                        JTokenType.Boolean => prop.Value.Value<bool>() ? "ON" : "OFF",
                        _ => prop.Value.ToString(),
                    };
                    var (ok, e) = AlgorithmStore.UpdateParameter(algo, prop.Name, newVal);
                    if (!ok) return (false, $"set[{prop.Name}]: {e}");
                }
                return (true, null);
            }
        }
        return (false, "unknown_mutation_kind");
    }

    private static string? ReadArgValue(AlgorithmData algo, string key)
    {
        if (string.IsNullOrWhiteSpace(algo.argsJson)) return null;
        try
        {
            JObject root = JObject.Parse(algo.argsJson);
            JObject? args = root["Arguments"] as JObject;
            if (args == null) return null;
            if (args[key] is not JObject argObj) return null;
            JToken? val = argObj["value"];
            return val?.ToString() ?? "";
        }
        catch { return null; }
    }

    private static IEnumerable<string> SplitCsv(string s) =>
        (s ?? "").Split(new[] { ',', ';', ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries)
                  .Select(x => x.Trim())
                  .Where(x => x.Length > 0);

    /// <summary>
    /// Detect whitelist values that collide with the algo's blackList parameter.
    /// Returns a single warning string listing the conflicts, or null if none.
    /// </summary>
    private static string? DetectBlacklistConflict(AlgorithmData algo, List<string> values)
    {
        string? bl = ReadArgValue(algo, "blackList");
        if (string.IsNullOrWhiteSpace(bl)) return null;
        var blSet = SplitCsv(bl)
            .Select(x => x.ToUpperInvariant())
            .ToHashSet();
        var collisions = values
            .Where(v => blSet.Contains(v.ToUpperInvariant()))
            .ToList();
        if (collisions.Count == 0) return null;
        return $"blacklist_conflict: {string.Join(",", collisions)} also in this algo's blackList";
    }

    #endregion

    #region Algorithm creation (clone-from-source w/ 3-layer resilience)

    /// <summary>
    /// Schema-version stamp embedded in created algorithms' argsJson.
    /// Bump on any change to the metadata shape or the clone-merge contract.
    /// </summary>
    public const string AlgoCreateSchemaVersion = "algo-create-v1";

    /// <summary>
    /// Create a new algorithm on a target profile by cloning a source
    /// algorithm's argsJson and applying user overrides on top.
    ///
    /// <para>Strategy: MTCore exposes no preset / template RPC.  The only viable
    /// creation path is clone-from-source.  A user-pinned <c>--source-id</c>
    /// takes precedence; otherwise the handler auto-discovers a source on the
    /// target profile matching the <c>--algo-type</c> (group_type) and optional
    /// <c>--signature</c>.</para>
    ///
    /// <para><b>Three-layer resilience against MoonTrader-update drift:</b></para>
    /// <list type="number">
    ///   <item><b>Layer 1 — preset from a live algorithm, not from MCP-side
    ///   hardcoded constants.</b>  The argsJson template is whatever MTCore
    ///   carries on the source algorithm at this moment.  New fields shipped
    ///   in a future MTCore binary flow through to the new algorithm because
    ///   we copy the whole argsJson verbatim.</item>
    ///   <item><b>Layer 2 — unknown-field count.</b>  The created algorithm's
    ///   argument names are compared against the small set the MCP layer knows;
    ///   the count of unrecognised (passed-through) arguments is reported in the
    ///   dry-run preview as evidence that nothing was dropped. (Earlier builds
    ///   also injected a synthetic <c>_mcp_metadata</c> block into
    ///   <c>argsJson.Arguments</c>; that was removed because MTCore 0.7.24554's
    ///   stricter argument parser rejects unknown synthetic keys and the
    ///   resulting algorithm could not be started — see issue #44.)</item>
    ///   <item><b>Layer 3 — unknown-field passthrough.</b>  Overrides flow
    ///   through <see cref="AlgorithmStore.UpdateParameter"/> which touches
    ///   only <c>Arguments.&lt;key&gt;.value</c>; every other field
    ///   (argumentType, useOnlyPositiveValue, label, group, order, AND any
    ///   future field the MCP layer doesn't recognise) is preserved
    ///   verbatim.  Unknown override keys are warned but accepted — a
    ///   caller may know about a new MT field before MCP does.</item>
    /// </list>
    ///
    /// CLI:
    ///   algos create [@profile]
    ///       --algo-type SHOTS|SHOT_DETECT|AVERAGES|WATCHERS|SIGNALS|SAVER|DEPTHSHOTS|VECTOR
    ///       [--signature SG]
    ///       [--source-id N]                        (pin a specific source)
    ///       [--new-name "..."]                     (default: <source>_copy_<ts>)
    ///       [--overrides &lt;b64-json&gt;]               (flat {key:newValue} map)
    ///       [--force]                              (accept duplicate_name)
    ///       [--no-dry-run]                         (commit; default is dry-run)
    ///       [--confirm]
    /// </summary>
    private CommandResult CreateAlgo(string[] args, string? targetProfile, bool confirmed)
    {
        CoreConnection? conn = ResolveConnection(targetProfile, out CommandResult? error);
        if (conn == null) return error!;

        // Defence in depth for the MCP gateway check: ParseFlagsList reads
        // `--new-name --no-dry-run` as a boolean --new-name plus a real
        // --no-dry-run, turning a dry run into a commit. A --new-name / --signature / --source-id
        // without a value, or whose value is flag-shaped, is refused here.
        for (int i = 0; i < args.Length; i++)
        {
            if (!args[i].Equals("--new-name", StringComparison.OrdinalIgnoreCase)
                && !args[i].Equals("--signature", StringComparison.OrdinalIgnoreCase)
                && !args[i].Equals("--source-id", StringComparison.OrdinalIgnoreCase))
                continue;
            if (i + 1 >= args.Length || AlgoTypeNames.IsFlagShaped(args[i + 1]))
                return CommandResult.Fail(
                    $"flag_value_required: {args[i]} must be followed by a value that does not start with '-' " +
                    "or contain '--' (a flag-shaped value would be parsed as a separate flag).");
        }

        var flags = ParseFlagsList(args);
        string? algoTypeRaw = flags.GetValueOrDefault("--algo-type");
        string? sigFilter = flags.GetValueOrDefault("--signature");
        string? sourceIdRaw = flags.GetValueOrDefault("--source-id");
        string? newName = flags.GetValueOrDefault("--new-name");
        string? overridesRaw = flags.GetValueOrDefault("--overrides");
        bool force = flags.ContainsKey("--force");
        bool dryRun = !flags.ContainsKey("--no-dry-run");  // dry-run is the default
        bool confirmFlag = confirmed || flags.ContainsKey("--confirm");

        if (!dryRun && !confirmFlag)
            return CommandResult.Fail("algos create --no-dry-run requires --confirm.");

        // A present --source-id must be a usable positive id; otherwise a typo
        // silently falls through to auto-discovery and clones the wrong type.
        if (flags.ContainsKey("--source-id") &&
            (!long.TryParse(sourceIdRaw, System.Globalization.NumberStyles.None,
                    System.Globalization.CultureInfo.InvariantCulture, out long parsedSourceId)
             || parsedSourceId <= 0))
        {
            return CommandResult.Fail(
                $"source_algo_id_invalid: '{sourceIdRaw}' must be a positive numeric algorithm id.");
        }

        if (flags.ContainsKey("--new-name") && string.IsNullOrWhiteSpace(newName))
            return CommandResult.Fail("new_name_invalid: --new-name requires a non-blank value.");

        // Resolve overrides JSON (base64 or raw).
        JObject overrides = new();
        if (!string.IsNullOrWhiteSpace(overridesRaw))
        {
            string ovJson = TryDecodeBase64Utf8(overridesRaw) ?? overridesRaw;
            try { overrides = JObject.Parse(ovJson); }
            catch (Exception ex) { return CommandResult.Fail($"--overrides JSON unparseable: {ex.Message}"); }
        }

        // Locate the source algorithm.
        AlgorithmData? source = null;
        string presetSource = "(unset)";
        if (long.TryParse(sourceIdRaw, out long sourceId))
        {
            source = conn.AlgoStore.FindById(sourceId);
            if (source == null)
                return CommandResult.Fail($"template_not_available: source_algo_id={sourceId} not on {conn.Name}.");
            presetSource = $"clone_from_id:{sourceId}";
        }
        else
        {
            // Auto-discover by --algo-type (group_type) and optional --signature.
            if (string.IsNullOrWhiteSpace(algoTypeRaw))
                return CommandResult.Fail(
                    "algo_type_required: specify --algo-type SHOTS|SHOT_DETECT|AVERAGES|WATCHERS|SIGNALS|SAVER|DEPTHSHOTS|VECTOR " +
                    "OR specify --source-id N to clone a specific algorithm.");
            if (!Enum.TryParse<AlgorithmGroupType>(algoTypeRaw.ToUpperInvariant(), out var wantGroupType) ||
                !Enum.IsDefined(typeof(AlgorithmGroupType), wantGroupType) ||
                wantGroupType == AlgorithmGroupType.UNKNOWN)
            {
                var known = string.Join("|", Enum.GetNames(typeof(AlgorithmGroupType))
                    .Where(n => n != "UNKNOWN"));
                return CommandResult.Fail($"algo_type_unknown: '{algoTypeRaw}'. Known types: {known}.");
            }
            // Never pick the first row of a type that has both a single and a
            // group variant (VA/VG, AV/AG, SA/SG, BA/BG, DS/DG) — require the
            // signature, and reject one that does not belong to the type
            // rather than falling back to auto-discovery.
            IReadOnlyList<string> validSigs = AlgoTypeNames.SignaturesFor(wantGroupType);
            if (string.IsNullOrWhiteSpace(sigFilter))
            {
                if (AlgoTypeNames.RequiresSignature(wantGroupType))
                    return CommandResult.Fail(
                        $"signature_required: group_type={wantGroupType} has both single and group variants " +
                        $"({string.Join(", ", validSigs)}); specify --signature (MCP: preset_name) as one of " +
                        $"{string.Join("|", validSigs)}, or --source-id N.");
                sigFilter = null;
            }
            else if (!AlgoTypeNames.IsSignatureOf(wantGroupType, sigFilter))
            {
                return CommandResult.Fail(
                    $"signature_invalid: '{sigFilter}' is not a signature of group_type={wantGroupType}. " +
                    $"Valid: {(validSigs.Count > 0 ? string.Join("|", validSigs) : "(none known)")}.");
            }

            // Scan the bench for a match (exact signature when one was given).
            foreach (var a in conn.AlgoStore.GetAll())
            {
                if (a.groupType != wantGroupType) continue;
                if (sigFilter != null && !string.Equals(a.signature, sigFilter, StringComparison.OrdinalIgnoreCase))
                    continue;
                source = a;
                break;
            }
            if (source != null)
            {
                presetSource = $"auto_discover_on_target_profile (group_type={wantGroupType}, signature={sigFilter ?? source.signature ?? "?"}, sample_id={source.id})";
            }
            else if (conn.AlgoStore.FindConfigTemplate(wantGroupType, sigFilter) is { } coreTemplate)
            {
                // Prefer the core's own default template for this type (broadcast
                // as the isConfigList AlgorithmListData — the same set the vendor
                // GUI's "add new algorithm" dialog seeds from). It always carries
                // the connected core's CURRENT-version argument set, so the
                // created algorithm is startable, and it needs no bundled file.
                source = coreTemplate;
                presetSource = $"clone_from_core_config_template (group_type={wantGroupType}, signature={source.signature ?? "?"})";
            }
            else
            {
                // Last resort (offline / config-list not yet received): the
                // bundled algoConfigs.json. Its argument set may predate the
                // connected core, so a created algorithm may not be startable
                // until the core broadcasts its config-list (issue #44).
                source = TryLoadAlgoTemplateFromConfig(BundledTemplatePaths, wantGroupType, sigFilter, out var templatePath);
                if (source == null)
                {
                    return CommandResult.Fail(
                        $"template_not_available: no algorithm of group_type={wantGroupType}" +
                        (sigFilter != null ? $" + signature={sigFilter}" : "") +
                        $" found on {conn.Name}, no core config-list template received yet, and no matching bundled template. " +
                        "Either (a) specify --source-id N to clone a specific algorithm, " +
                        "(b) ensure the profile is connected so the core broadcasts its default templates, " +
                        "or (c) create at least one algorithm of this type manually via the GUI / paste-from-clipboard first.");
                }
                presetSource = $"clone_from_bundled_template_file (path={templatePath}, group_type={wantGroupType}, signature={source.signature ?? "?"})";
            }
        }

        // A pinned source must still agree with any explicit selectors; do not
        // silently ignore --algo-type/--signature when --source-id is used.
        if (!string.IsNullOrWhiteSpace(algoTypeRaw))
        {
            if (!Enum.TryParse<AlgorithmGroupType>(algoTypeRaw.ToUpperInvariant(), out var pinnedGroup) ||
                !Enum.IsDefined(typeof(AlgorithmGroupType), pinnedGroup) ||
                pinnedGroup == AlgorithmGroupType.UNKNOWN)
                return CommandResult.Fail($"algo_type_unknown: '{algoTypeRaw}'.");
            if (source.groupType != pinnedGroup)
                return CommandResult.Fail(
                    $"source_selector_mismatch: source id={source.id} has group_type={source.groupType}, " +
                    $"requested {algoTypeRaw}.");
        }
        if (!string.IsNullOrWhiteSpace(sigFilter) &&
            !string.Equals(source.signature, sigFilter.Trim(), StringComparison.OrdinalIgnoreCase))
        {
            return CommandResult.Fail(
                $"source_selector_mismatch: source id={source.id} has signature={source.signature ?? "?"}, " +
                $"requested {sigFilter}.");
        }

        // A selected source with no real argument values cannot produce a
        // startable algorithm. This applies to every path: a pinned source, a
        // core config-list template, or a bundled template. Checking only the
        // bundled file left empty core/pinned sources reaching SAVE.
        if (!TryGetUsableArgumentPayload(source, out _))
        {
            return CommandResult.Fail(
                $"source_no_usable_arguments: source (id={source.id}, signature='{source.signature}', " +
                $"name='{source.name}') has empty, null-only, or malformed Arguments; refusing to create " +
                "an algorithm the core could not start. Choose a source with real parameter values.");
        }

        // Clone the source — preserves whole argsJson verbatim (Layer 1 + 3).
        var fresh = new AlgorithmData(source)
        {
            id = -1,
            isRunning = false,
            isProcessing = false,
            groupID = 0,
        };
        // `name` is the core type identifier the core's algorithm factory
        // switches on ("Vector", "Vector Group", "Averages", "Averages Group",
        // ...). Refuse any source whose signature cannot be canonicalised:
        // falling back to a core-looking name would preserve an invalid
        // signature and misclassify the row for the signature-keyed scanner.
        string? coreTypeName = AlgoTypeNames.Resolve(source.signature);
        if (coreTypeName == null)
            return CommandResult.Fail(
                $"source_signature_unknown: source (id={source.id}, signature='{source.signature}', name='{source.name}') " +
                "has no canonical core type name; refusing to create an algorithm the core could not instantiate. " +
                "Use a source with a known signature.");
        fresh.name = coreTypeName;
        if (newName != null && IsReservedDisplayName(newName))
            return CommandResult.Fail(ReservedDisplayNameError(newName));
        string finalName = newName ?? $"{fresh.name}_copy_{DateTimeOffset.UtcNow.ToUnixTimeSeconds()}";
        // Label goes in BOTH description and the info argument (when the
        // template has one): the resolver reads info first, so a cloned
        // non-empty info would otherwise shadow the new label.
        SetDisplayLabel(fresh, finalName);

        // Duplicate-name check on destination — compares resolved display
        // names (info, then description, then a legacy label in name; never a
        // canonical type name or an mt-algo- value), the same resolver the list
        // view uses. --force bypasses only the refusal: the duplicate is still
        // reported in the result.
        AlgorithmData? duplicate = AlgoTypeNames.FindByDisplayName(conn.AlgoStore.GetAll(), finalName);
        if (duplicate != null && !force)
        {
            return CommandResult.Fail(
                $"duplicate_name: '{finalName}' already exists on {conn.Name} (id={duplicate.id}). " +
                "Specify a unique --new-name, or pass --force to create a separate row anyway.");
        }

        // Apply overrides via UpdateParameter (Layer 3: touches only
        // Arguments.<key>.value; everything else preserved verbatim).
        var appliedOverrides = new List<string>();
        var unknownOverrides = new List<string>();
        if (overrides.Count > 0)
        {
            foreach (var prop in overrides.Properties())
            {
                string key = prop.Name;
                if (string.Equals(key, "info", StringComparison.OrdinalIgnoreCase))
                    return CommandResult.Fail(
                        "override_reserved: 'info' is the display label; use --new-name / new_name instead.");
                string newVal = prop.Value.Type switch
                {
                    JTokenType.String => prop.Value.Value<string>() ?? "",
                    JTokenType.Boolean => prop.Value.Value<bool>() ? "ON" : "OFF",
                    _ => prop.Value.ToString(),
                };
                var (ok, err) = AlgorithmStore.UpdateParameter(fresh, key, newVal);
                if (ok) appliedOverrides.Add(key);
                else
                {
                    // Treat "Parameter not found" as unknown-override (warn but accept).
                    if ((err ?? "").Contains("not found", StringComparison.OrdinalIgnoreCase))
                        unknownOverrides.Add(key);
                    else
                        return CommandResult.Fail($"override_apply_failed[{key}]: {err}");
                }
            }
        }

        // Layer 2 evidence: count passthrough (unknown-to-MCP) arguments. Does
        // NOT mutate argsJson — synthetic keys in the wire arguments break
        // start on MTCore 0.7.24554 (issue #44).
        int unknownFieldsPreserved = CountTemplateUnknownArgs(fresh);

        // A requested override that cannot be applied must never reach SAVE;
        // otherwise the persisted row silently diverges from the request.
        // Dry-run keeps the list as a preview, the commit fails closed.
        if (!dryRun && unknownOverrides.Count > 0)
        {
            return CommandResult.Fail(
                $"override_unknown: {string.Join(", ", unknownOverrides)} not found in the source argsJson; " +
                "refusing to SAVE a partially applied override set. Fix the keys or remove them.");
        }

        // Dry-run preview (default).
        if (dryRun)
        {
            return CommandResult.Ok(
                $"ALGO CREATE PREVIEW (DRY RUN) on {conn.Name}\n" +
                $"  preset_source:           {presetSource}\n" +
                $"  source_algo_id:          {source.id}\n" +
                $"  source_name:             {source.name}\n" +
                $"  source_signature:        {source.signature}\n" +
                $"  source_group_type:       {source.groupType}\n" +
                $"  new_name:                {finalName}\n" +
                $"  core_type_name:          {fresh.name}\n" +
                $"  display_name_readback:   {AlgoTypeNames.DisplayNameOf(fresh)}\n" +
                $"  overridden_fields ({appliedOverrides.Count}): {string.Join(", ", appliedOverrides)}\n" +
                $"  unknown_override_fields ({unknownOverrides.Count}): {string.Join(", ", unknownOverrides)}\n" +
                $"  unknown_fields_preserved: {unknownFieldsPreserved}\n" +
                $"  schema_version:          {AlgoCreateSchemaVersion}\n" +
                $"  duplicate_name:          {(duplicate != null ? $"WARN id={duplicate.id} (forced)" : "no")}\n" +
                "Add --no-dry-run --confirm to commit.",
                new
                {
                    Server = conn.Name,
                    DryRun = true,
                    PresetSource = presetSource,
                    SourceAlgoId = source.id,
                    SourceName = source.name,
                    SourceSignature = source.signature,
                    SourceGroupType = source.groupType.ToString(),
                    NewName = finalName,
                    CoreTypeName = fresh.name,
                    Description = fresh.description,
                    // What list / duplicate detection will read back for the new row.
                    DisplayNameReadback = AlgoTypeNames.DisplayNameOf(fresh),
                    OverriddenFields = appliedOverrides,
                    UnknownOverrideFields = unknownOverrides,
                    UnknownFieldsPreserved = unknownFieldsPreserved,
                    SchemaVersion = AlgoCreateSchemaVersion,
                    DuplicateName = duplicate?.id,
                    ResolvedArgsJsonBytes = fresh.argsJson?.Length ?? 0,
                });
        }

        // Commit path — dispatch via SendAlgorithmRequest (same wire as paste).
        NotificationMessageData? notif = conn.SendAlgorithmRequest(
            fresh, AlgoActionType.SAVE, timeoutMs: 15_000);
        if (notif == null)
        {
            return VendorReply.Unconfirmed(
                $"[{conn.Name}] algos create '{finalName}'",
                new { Server = conn.Name, NewName = finalName });
        }
        if (!notif.IsOk)
            return CommandResult.Fail(
                $"[{conn.Name}] algos create '{finalName}' FAILED — {notif.notificationCode}: {notif.msgString}");
        return CommandResult.Ok(
            $"[{conn.Name}] algos create '{finalName}' ✓ (preset_source={presetSource}, " +
            $"overrides={appliedOverrides.Count}, unknown_overrides={unknownOverrides.Count}, schema={AlgoCreateSchemaVersion})",
            new
            {
                Server = conn.Name,
                Success = true,
                NewName = finalName,
                CoreTypeName = fresh.name,
                DuplicateName = duplicate?.id,
                PresetSource = presetSource,
                SourceAlgoId = source.id,
                OverriddenFields = appliedOverrides,
                UnknownOverrideFields = unknownOverrides,
                UnknownFieldsPreserved = unknownFieldsPreserved,
                SchemaVersion = AlgoCreateSchemaVersion,
                Notification = notif.msgString,
            });
    }

    /// <summary>
    /// A display name the client would not treat as a label: an
    /// <c>mt-algo-*-lbl</c> localization key (ignored by
    /// <see cref="AlgoTypeNames.DisplayNameOf"/>) or any other <c>mt-algo-</c>
    /// literal (hidden by the list view's ResolveDisplayName). Stored in
    /// description it would be invisible, so duplicate detection and listing
    /// could not see it.
    /// </summary>
    private static bool IsReservedDisplayName(string name)
        => AlgoTypeNames.IsHiddenLabel(name)
           || AlgoTypeNames.IsCoreTypeNameIgnoreCase(name)
           || AlgoTypeNames.IsFlagShaped(name);

    /// <summary>
    /// Write a user label so <see cref="AlgoTypeNames.DisplayNameOf"/> reads it
    /// back: sets <c>description</c>, and the <c>info</c> argument when the
    /// row's argsJson already has one (info outranks description, so a stale
    /// info would shadow the label). Never adds an <c>info</c> key that is not
    /// there — synthetic argument keys break start on MTCore 0.7.24554 (#44).
    /// </summary>
    private static void SetDisplayLabel(AlgorithmData algo, string label)
    {
        algo.description = label;
        string? infoKey = AlgorithmStore.ParseConfig(algo)?.Parameters?
            .FirstOrDefault(p => string.Equals(p.Key, "info", StringComparison.OrdinalIgnoreCase))?.Key;
        if (infoKey != null)
            AlgorithmStore.UpdateParameter(algo, infoKey, label);
    }

    /// <summary>
    /// The SAVE request <c>algos rename</c> sends: a copy of <paramref name="algo"/>
    /// whose label (description + existing info argument) is <paramref name="newName"/>
    /// and whose <c>name</c> is re-canonicalised to the core type name for its
    /// signature (repairs a row whose name was overwritten by an old rename).
    /// Public for handler-level tests (no InternalsVisibleTo).
    /// </summary>
    public static AlgorithmData BuildRenameRequest(AlgorithmData algo, string newName)
    {
        var request = new AlgorithmData(algo);
        // UpdateParameter refuses a running algo; the label lives in the
        // request copy only, so clear the flag for the edit and restore it.
        bool wasRunning = request.isRunning;
        request.isRunning = false;
        SetDisplayLabel(request, newName);
        request.isRunning = wasRunning;

        string? typeName = AlgoTypeNames.Resolve(algo.signature);
        if (typeName != null)
            request.name = typeName;
        return request;
    }

    private static string ReservedDisplayNameError(string name)
        => $"reserved_name: '{name}' is reserved (an mt-algo-* localization/synthetic value, a core type name, " +
           "or a flag-shaped value); choose a user label.";

    /// <summary>
    /// Count the arguments in <paramref name="fresh"/>'s argsJson whose names
    /// the MCP layer does not recognise (passthrough fields preserved verbatim
    /// from the source/template — Layer 2 evidence, shown in the dry-run
    /// preview). Read-only: it does NOT mutate argsJson. Synthetic keys in the
    /// wire arguments break algorithm start on MTCore 0.7.24554's stricter
    /// argument parser (issue #44), so nothing is injected.
    /// </summary>
    private static int CountTemplateUnknownArgs(AlgorithmData fresh)
    {
        if (string.IsNullOrWhiteSpace(fresh.argsJson)) return 0;
        try
        {
            JObject root = JObject.Parse(fresh.argsJson);
            if (root["Arguments"] is JObject args)
            {
                return CountUnknownArgs(args);
            }
        }
        catch { /* best-effort evidence; never block creation on a JSON quirk */ }
        return 0;
    }

    /// <summary>
    /// Conservative heuristic: how many parameters in Arguments are NOT in our
    /// small static list of names the MCP layer knows about?  This number is
    /// purely informational (every entry is preserved verbatim in any case).
    /// </summary>
    private static readonly HashSet<string> KnownArgKeys = new(StringComparer.OrdinalIgnoreCase)
    {
        "isEmulated", "isPreset", "namingRule", "info", "autoStart",
        "stopIfTradeLatencyGreaterThan", "stopIfOrderLatencyGreaterThan",
        "autoRestart", "shotRestartDelay", "openGraphOnOrderFill",
        "openGraphOnDealComplete", "filterCheckFrequency",
        "criticalErrorRestartDelay", "whiteList", "blackList",
        "quoteAssets", "useListingOnly",
        "coinDeltaFilterList", "deltaFilterList", "autoStopFilterList",
        "triggerList",
    };

    private static int CountUnknownArgs(JObject args)
    {
        int count = 0;
        foreach (var p in args.Properties())
            if (!KnownArgKeys.Contains(p.Name)) count++;
        return count;
    }

    // Bundled-template fallback for mt_algos_create. Searches the same
    // paths as Commands.ImportCommand.FindAlgoConfigs, accepting either
    // `algorithms.json` (canonical) or `algoConfigs.json` (legacy):
    //   1. <app-dir>/algorithms.json or algoConfigs.json   — shipped via .csproj
    //   2. ~/Documents/algorithms.json or algoConfigs.json — operator override
    //   3. <temp>/algorithms.json or algoConfigs.json      — ad-hoc location
    // Returns an AlgorithmData populated from the template's groupType/signature/
    // name and argsJson (the latter serialized verbatim from the template's args
    // object). Caller treats the returned AlgorithmData exactly like a source
    // cloned from AlgoStore — same downstream pipeline.
    /// <summary>
    /// Bundled-template search paths; null means the default candidates above.
    /// Settable so handler tests can point create at a synthetic (stale /
    /// partial) template file instead of whatever is on the machine.
    /// </summary>
    public IReadOnlyList<string>? BundledTemplatePaths { get; set; }

    private static IReadOnlyList<string> DefaultBundledTemplatePaths() => new[]
    {
        System.IO.Path.Combine(AppContext.BaseDirectory, "algorithms.json"),
        System.IO.Path.Combine(AppContext.BaseDirectory, "algoConfigs.json"),
        System.IO.Path.Combine(HomePaths.UserProfile, "Documents", "algorithms.json"),
        System.IO.Path.Combine(HomePaths.UserProfile, "Documents", "algoConfigs.json"),
        System.IO.Path.Combine(System.IO.Path.GetTempPath(), "algorithms.json"),
        System.IO.Path.Combine(System.IO.Path.GetTempPath(), "algoConfigs.json"),
    };

    /// <summary>
    /// True when <paramref name="arguments"/> contains at least one real
    /// parameter value. A template with only an empty object, an
    /// <c>Arguments</c> property whose values are all null, or only the
    /// display-label <c>info</c> entry has nothing the core can start.
    /// </summary>
    private static bool HasUsableArgumentPayload(JObject arguments)
    {
        foreach (JProperty prop in arguments.Properties())
        {
            if (string.Equals(prop.Name, "info", StringComparison.OrdinalIgnoreCase)) continue;
            // Only Arguments.<key> objects are parameters; a scalar is not a
            // parameter the config parser can consume.
            if (prop.Value is not JObject field) continue;
            int argumentType = field["argumentType"]?.Type == JTokenType.Integer
                ? field["argumentType"]!.Value<int>()
                : 0;
            // Layout separators / group headers are excluded by ParseConfig
            // and do not make a template executable.
            if (argumentType is 98 or 99 or 100) continue;
            JToken? value = field["value"];
            if (value == null || value.Type == JTokenType.Null) continue;
            if (value.Type == JTokenType.String && string.IsNullOrWhiteSpace(value.Value<string>())) continue;
            return true;
        }
        return false;
    }

    /// <summary>
    /// Parses a source's argsJson and returns whether it has a usable
    /// Arguments payload. A malformed argsJson is not usable.
    /// </summary>
    private static bool TryGetUsableArgumentPayload(AlgorithmData source, out JObject? arguments)
    {
        arguments = null;
        if (string.IsNullOrWhiteSpace(source.argsJson)) return false;
        try
        {
            if (JObject.Parse(source.argsJson)["Arguments"] is not JObject parsed) return false;
            arguments = parsed;
            return HasUsableArgumentPayload(parsed);
        }
        catch
        {
            return false;
        }
    }

    private static AlgorithmData? TryLoadAlgoTemplateFromConfig(
        IReadOnlyList<string>? paths, AlgorithmGroupType wantGroupType, string? sigFilter, out string? configPath)
    {
        configPath = null;
        string? found = null;
        foreach (var c in paths ?? DefaultBundledTemplatePaths()) { if (System.IO.File.Exists(c)) { found = c; break; } }
        if (found == null) { return null; }

        try
        {
            AlgorithmData? data = SelectBundledTemplate(JObject.Parse(System.IO.File.ReadAllText(found)), wantGroupType, sigFilter);
            if (data != null) configPath = found;
            return data;
        }
        catch
        {
            // Best-effort. If the file is corrupt the caller falls through to
            // its existing template_not_available error.
            return null;
        }
    }

    /// <summary>
    /// Pick the bundled template for <paramref name="wantGroupType"/> (and
    /// <paramref name="sigFilter"/> when given) from a parsed algoConfigs /
    /// algorithms JSON root. Fails closed: an entry whose signature is missing
    /// or unknown, or whose name is missing, the "Template" placeholder, or not
    /// the exact core type name for its signature, is never used — a stale or
    /// partial file yields null (template_not_available), never a fabricated
    /// template. Public for tests (no InternalsVisibleTo).
    /// </summary>
    public static AlgorithmData? SelectBundledTemplate(JObject root, AlgorithmGroupType wantGroupType, string? sigFilter)
    {
        if (root["algorithms"] is not JArray algos) return null;

        foreach (JToken token in algos)
        {
            if (token is not JObject t) continue;
            int groupTypeInt = t["groupType"]?.Type == JTokenType.Integer ? t["groupType"]!.Value<int>() : -1;
            if ((int)wantGroupType != groupTypeInt) continue;

            string? signature = t["signature"]?.Type == JTokenType.String ? t["signature"]!.Value<string>()?.Trim() : null;
            string? name = t["name"]?.Type == JTokenType.String ? t["name"]!.Value<string>()?.Trim() : null;
            if (string.IsNullOrEmpty(signature) || string.IsNullOrEmpty(name)) continue;
            if (string.Equals(name, "Template", StringComparison.OrdinalIgnoreCase)) continue;
            if (sigFilter != null && !string.Equals(signature, sigFilter, StringComparison.OrdinalIgnoreCase)) continue;
            if (!AlgoTypeNames.IsSignatureOf(wantGroupType, signature)) continue;
            if (!string.Equals(AlgoTypeNames.Resolve(signature), name, StringComparison.Ordinal)) continue;
            // A template with no usable argument payload is not a template:
            // materialising it as "{}" would reach SAVE and create a row the
            // core cannot start. Fail closed and let the caller use --source-id.
            if (t["args"] is not JObject templateArgs ||
                templateArgs["Arguments"] is not JObject templateArguments ||
                !HasUsableArgumentPayload(templateArguments)) continue;

            // Materialise as AlgorithmData. argsJson is the serialized form
            // of the template's 'args' object; AlgorithmDialogVE in the
            // vendor UI deserializes the same shape via JsonConvert.
            return new AlgorithmData
            {
                id = -1,
                name = name,
                signature = signature,
                groupType = (AlgorithmGroupType)groupTypeInt,
                isTradingAlgo = t["isTradingAlgo"]?.Value<bool>() ?? false,
                description = t["description"]?.Value<string>() ?? "",
                argsJson = templateArgs.ToString(Newtonsoft.Json.Formatting.None),
                isRunning = false,
                isProcessing = false,
            };
        }
        return null;
    }

    #endregion

    private static List<object>? FormatExportParams(AlgorithmConfig? config)
    {
        if (config?.Parameters == null)
        {
            return null;
        }

        var result = new List<object>(config.Parameters.Count);
        foreach (AlgorithmParameter p in config.Parameters)
        {
            result.Add(new
            {
                p.Key,
                p.Label,
                p.ValueType,
                Value = p.DisplayValue,
                p.Unit,
                p.Group
            });
        }
        return result;
    }


    #region Algo Verification (Silent Init Failure Detection)

    /// <summary>
    /// Start an algorithm then verify it initialized successfully.
    ///
    /// Silent Init Failure: MTCore may report isRunning=true even when the
    /// algo's Init() failed. Running algos should have a non-empty symbol and a known
    /// marketType. This method detects that pattern after a configurable wait.
    ///
    /// Usage: algos start-verify <id> [wait_seconds=4] [@profile]
    /// </summary>
    private CommandResult StartAndVerify(string[] args, string? targetProfile)
    {
        if (args.Length < 1 || !long.TryParse(args[0], out long id))
            return CommandResult.Fail("Usage: algos start-verify <id> [wait_seconds=4]");

        int waitSeconds = 4;
        if (args.Length >= 2 && int.TryParse(args[1], out int customWait))
            waitSeconds = Math.Clamp(customWait, 1, 30);

        // Start the algo (reuse existing AlgoAction)
        CommandResult startResult = AlgoAction(new[] { id.ToString() }, AlgoActionType.START, targetProfile);

        // Wait for initialization window
        Thread.Sleep(waitSeconds * 1_000);

        // Re-read algo state
        CoreConnection? conn = ResolveConnection(targetProfile, out _);
        AlgorithmData? postStart = conn?.AlgoStore.FindById(id);

        return EvaluateVerification(conn?.Name ?? "?", id, postStart, waitSeconds, startResult.Message);
    }

    /// <summary>
    /// Verify current state of an already-started algo (silent init failure spot check).
    /// Does not start the algo — just evaluates the current AlgoStore state.
    ///
    /// Usage: algos verify <id> [@profile]
    /// </summary>
    private CommandResult VerifyAlgo(string[] args, string? targetProfile)
    {
        if (args.Length < 1 || !long.TryParse(args[0], out long id))
            return CommandResult.Fail("Usage: algos verify <id>");

        CoreConnection? conn = ResolveConnection(targetProfile, out CommandResult? error);
        if (conn == null) return error!;

        return EvaluateVerification(conn.Name, id, conn.AlgoStore.FindById(id), 0, "verify check");
    }

    /// <summary>
    /// Evaluate algo state data for silent-init-failure patterns and produce a structured report.
    ///
    /// Heuristic: trading algo shows isRunning=true but symbol is empty and
    /// marketType is still UNKNOWN (0). This indicates Init() failed silently.
    /// </summary>
    private static CommandResult EvaluateVerification(string server, long id, AlgorithmData? algo, int waitedSecs, string startMsg)
    {
        if (algo == null)
            return CommandResult.Fail($"[{server}] Algorithm {id} not found after operation.");

        // MTCore leaves the row's symbol/marketType unset for shot algos (SA, and
        // others) even while they run — the configured values live in argsJson.
        // AlgoSymbolMarket falls back to the config before we call it a silent init
        // failure; an algo whose config is ALSO missing them is still flagged.
        AlgoSymbolMarket resolved = AlgoSymbolMarket.Resolve(algo);
        string symbol        = resolved.Symbol;
        string marketStr     = resolved.MarketName(algo);
        bool   symEmpty      = !resolved.SymbolResolved;
        bool   mktUnknown    = !resolved.MarketResolved;
        bool   symFromConfig = resolved.SymbolFromConfig;
        bool   mktFromConfig = resolved.MarketFromConfig;
        bool   isTradingAlgo = algo.isTradingAlgo;

        // Group signatures (SG/VG/AG/BG/DG, legacy DSG) are market scanners. The parent
        // algo row can stay symbol-less while the per-market work happens
        // underneath the group, so do not apply the single-symbol silent-init
        // heuristic to them. Keyed on signature, not groupType: single VA/AV/
        // BA/SA share their group's groupType and must still be checked.
        bool isShotGroup = AlgoTypeNames.IsScannerSignature(algo.signature);

        // Silent init failure pattern: a single-market trading algo reports
        // running, but no symbol/market resolved (Init failed).
        bool bug13Detected = algo.isRunning && isTradingAlgo && !isShotGroup && symEmpty && mktUnknown;

        // Verified: running AND (not a trading algo, a group scanner, or has a
        // resolved single symbol+market).
        bool verified = algo.isRunning && (!isTradingAlgo || isShotGroup || (!symEmpty && !mktUnknown));

        string status = bug13Detected      ? "BUG13_SUSPECTED"
                      : verified           ? "VERIFIED"
                      : algo.isRunning     ? "RUNNING_UNCONFIRMED"
                                           : "NOT_RUNNING";

        var evidence = new List<string>();
        if (algo.isRunning)                      evidence.Add("isRunning=true");
        if (algo.isProcessing)                   evidence.Add("isProcessing=true");
        if (!symEmpty)                           evidence.Add(symFromConfig ? $"symbol={symbol} (from config)" : $"symbol={symbol}");
        if (!mktUnknown && !symEmpty)            evidence.Add(mktFromConfig ? $"market={marketStr} (from config)" : $"market={marketStr}");
        if (algo.isRunning && isShotGroup && (symEmpty || mktUnknown))
                                                  evidence.Add($"{algo.signature} scanner: parent row may stay symbol/market unresolved while running");
        if (bug13Detected)                       evidence.Add("WARN: isRunning=true but symbol/market unresolved — silent init failure pattern");
        if (!algo.isRunning)                     evidence.Add("isRunning=false — algo is not running");

        string msg = $"[{server}] Algo {id} ({algo.name}) — {status} (waited {waitedSecs}s). {startMsg}";

        return (bug13Detected || !algo.isRunning)
            ? new CommandResult { Success = false, Message = msg, Data = new { server, id, name = algo.name, verified, status, isRunning = algo.isRunning, bug13Detected, symbol, market = marketStr, waitedSecs, evidence } }
            : CommandResult.Ok(msg, new { server, id, name = algo.name, verified, status, isRunning = algo.isRunning, bug13Detected, symbol, market = marketStr, waitedSecs, evidence });
    }

    #endregion

}
