using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System;
using System.Collections.Generic;
using MTShared.Types;
using MTTextClient.Core;
namespace MTTextClient.Commands;

/// <summary>
/// Core status commands — system metrics, license info, health dashboard.
/// Provides real-time monitoring of MT-Core instances.
///
/// Subcommands:
///   core status                    — current core metrics (CPU, memory, latency)
///   core license                   — license and version info
///   core health                    — health check (latency, UDS status, API loading)
///   core dashboard                 — all servers status at a glance
///
/// Supports @profile prefix:
///   core @bnc_001 status
///   core dashboard                 — always shows all servers
/// </summary>
public sealed class CoreStatusCommand : ICommand
{
    private readonly ConnectionManager _manager;

    public string Name => "core";
    public string Description => "Core status: metrics, license, health dashboard";
    public string Usage => "core [<@profile>] <status|license|health|dashboard>";

    public CoreStatusCommand(ConnectionManager manager)
    {
        _manager = manager;
    }

    public CommandResult Execute(string[] args)
    {
        if (args.Length == 0)
        {
            return CommandResult.Fail(
                "Usage: core <subcommand>\n" +
                "  status      — CPU, memory, latency metrics\n" +
                "  license     — license, version, OS info\n" +
                "  health      — latency, UDS, API loading health check\n" +
                "  dashboard   — all servers overview");
        }

        // Parse @profile from any position in args
        string? profileName = null;
        var argsList = new List<string>();
        foreach (string arg in args)
        {
            if (arg.StartsWith('@'))
            {
                profileName = arg[1..];
            }
            else
            {
                argsList.Add(arg);
            }
        }

        if (argsList.Count == 0)
        {
            return CommandResult.Fail("Missing subcommand. Use: status, license, health, dashboard");
        }

        bool confirmFlag = args.Any(a => a.Equals("--confirm", StringComparison.OrdinalIgnoreCase) || a.Equals("-y", StringComparison.OrdinalIgnoreCase));
        string? subcommand = argsList[0].ToLowerInvariant();

        // Dashboard always shows all servers
        if (subcommand is "dashboard" or "dash")
        {
            return HandleDashboard();
        }

        CoreConnection? conn = ResolveConnection(profileName);
        if (conn == null)
        {
            return CommandResult.Fail(
                profileName != null
                    ? $"Connection '{profileName}' not found."
                    : "No active connection. Use 'connect <profile>' first.");
        }

        if (!conn.IsConnected)
        {
            return CommandResult.Fail($"Connection '{conn.Name}' is not connected.");
        }

        return subcommand switch
        {
            "status" or "stat" => HandleStatus(conn),
            "license" or "lic" => HandleLicense(conn),
            "health" or "hp" => HandleHealth(conn),
            "readiness" or "ready" => HandleReadiness(conn),
            "restart" => HandleRestart(conn, argsList, confirmFlag),
            "restart-update" => HandleRestartUpdate(conn, argsList, confirmFlag),
            "clear-orders" => HandleClearOrders(conn, argsList, confirmFlag),
            "clear-archive" => HandleClearArchive(conn, confirmFlag),
            "advanced-restart" => HandleAdvancedRestart(conn, argsList, confirmFlag),
            _ => CommandResult.Fail($"Unknown subcommand: '{subcommand}'. Use: status, license, health, readiness, restart, restart-update, clear-orders, clear-archive, advanced-restart")
        };
    }

    // ── Status ───────────────────────────────────────────────

    private CommandResult HandleStatus(CoreConnection conn)
    {
        CoreStatusSnapshot? status = conn.CoreStatusStore.GetStatus();
        TimeSpan silence = Silence(conn);
        IReadOnlyList<DomainReadiness> readiness = conn.GetReadiness(silence);
        int readyDomains = readiness.Count(r => r.Phase is DomainPhase.Ready or DomainPhase.Empty);
        int syncingDomains = readiness.Count(r => r.Phase == DomainPhase.Syncing);
        string readinessLine =
            $"Data readiness: {readyDomains}/{readiness.Count} domains ready, {syncingDomains} syncing " +
            $"(generation {conn.Readiness.Generation}, {conn.Readiness.GenerationReason}); 'core readiness' for detail.";

        if (status == null)
        {
            // Transport connected is not data received: say which state this is.
            return CommandResult.Ok(
                $"[{conn.Name}] No core status data received yet in this generation. {readinessLine}",
                new { State = "awaiting_data", Server = conn.Name, Connected = conn.IsConnected, readiness, generation = conn.Readiness.Generation });
        }

        var data = new
        {
            Server = conn.Name,
            Exchange = conn.Profile.Exchange.ToString(),
            EndPoint = status.EndPoint,
            CoreCPU = $"{status.CoreCpuPercent}%",
            SystemCPU = $"{status.AvgCpuPercent}%",
            SystemRAM = $"{status.AvgMemoryMB} MB / {status.TotalSystemMemoryMB} MB ({status.MemoryUsagePercent}%)",
            CoreRAM = $"{status.CoreUsedMemoryMB} MB",
            FreeRAM = $"{status.FreeMemoryMB} MB",
            Threads = status.CoreThreadCount,
            ExchangeLatency = $"{status.AvgExchangeLatencyMs} ms",
            PeerLatency = $"{status.AvgPeerLatencyMs} ms",
            ApiLoading = status.ApiLoadingSummary,
            UdsStatus = status.UdsStatusSummary,
            LastUpdate = status.Timestamp.ToString("HH:mm:ss UTC"),
            Readiness = readinessLine,
            ReadinessDomains = readiness
        };

        return CommandResult.Ok($"[{conn.Name}] Core Status — {readinessLine}", data);
    }

    // ── License ──────────────────────────────────────────────

    private CommandResult HandleLicense(CoreConnection conn)
    {
        CoreLicenseSnapshot? license = conn.CoreStatusStore.GetLicense();

        if (license == null)
        {
            return CommandResult.Ok($"[{conn.Name}] No license data received yet (sent on initial status update).");
        }

        string? uptimeStr = FormatTimeSpan(license.CoreUptime);
        int licenseDays = license.LicenseDaysRemaining;
        int apiDays = license.ApiKeysDaysRemaining;

        var data = new
        {
            Server = conn.Name,
            LicenseId = license.LicenseId,
            LicenseName = license.LicenseName,
            BuildVersion = license.BuildVersion,
            BuildVersionMatch = conn.CoreStatusStore.BuildVersionMatches
                ? "OK"
                : $"MISMATCH — client built for {CoreStatusStore.ExpectedCoreBuild}; wire layouts may disagree",
            CoreOS = license.CoreOS,
            CoreUptime = license.CoreUptime > TimeSpan.Zero ? uptimeStr : "N/A",
            LicenseValid = licenseDays == int.MaxValue
                ? "Unlimited"
                : licenseDays >= 0
                    ? $"{licenseDays} days remaining"
                    : $"EXPIRED ({Math.Abs(licenseDays)} days ago)",
            ApiKeysValid = apiDays == int.MaxValue
                ? "No expiry set"
                : apiDays >= 0
                    ? $"{apiDays} days remaining"
                    : $"EXPIRED ({Math.Abs(apiDays)} days ago)",
            UserComment = string.IsNullOrEmpty(license.UserComment) ? "(none)" : license.UserComment,
            // 0.7.24554 license risk limits (Risk Limit feature). Empty/zero when
            // the core does not enforce per-account caps.
            ManualOrderLimits = license.ManualOrderLimits,
            AlgoOrderLimits = license.AlgoOrderLimits,
            BalanceLimit = license.BalanceLimitPercent > 0 || license.BalanceLimitFixed > 0
                ? $"{license.BalanceLimitPercent}% / {license.BalanceLimitFixed} {license.BalanceLimitAsset}".Trim()
                : "(none)",
            ExchangeUID = string.IsNullOrEmpty(license.ExchangeUID) ? "(none)" : license.ExchangeUID,
            ReceivedAt = license.Timestamp.ToString("yyyy-MM-dd HH:mm:ss UTC")
        };

        return CommandResult.Ok($"[{conn.Name}] License Info", data);
    }

    // ── Health ───────────────────────────────────────────────

    private CommandResult HandleHealth(CoreConnection conn)
    {
        CoreStatusSnapshot? status = conn.CoreStatusStore.GetStatus();
        CoreLicenseSnapshot? license = conn.CoreStatusStore.GetLicense();

        if (status == null)
        {
            return CommandResult.Ok($"[{conn.Name}] No status data yet — cannot assess health.");
        }

        var issues = new List<string>();

        // Wire-protocol handshake: a build mismatch means the client and core
        // may disagree on struct layouts (silent mis-deserialization).
        if (!conn.CoreStatusStore.BuildVersionMatches)
        {
            issues.Add($"⚠ Core build mismatch: client built for {CoreStatusStore.ExpectedCoreBuild}, " +
                $"core reports {conn.CoreStatusStore.GetLicense()?.BuildVersion ?? "?"} — wire layouts may disagree");
        }

        // Check critical metrics
        if (status.CoreCpuPercent > 90)
        {
            issues.Add($"⚠ Core CPU critical: {status.CoreCpuPercent}%");
        }
        else if (status.CoreCpuPercent > 70)
        {
            issues.Add($"⚡ Core CPU high: {status.CoreCpuPercent}%");
        }

        if (status.MemoryUsagePercent > 90)
        {
            issues.Add($"⚠ System RAM critical: {status.MemoryUsagePercent}% ({status.AvgMemoryMB} MB used)");
        }
        else if (status.MemoryUsagePercent > 80)
        {
            issues.Add($"⚡ System RAM high: {status.MemoryUsagePercent}% ({status.AvgMemoryMB} MB used)");
        }

        if (status.FreeMemoryMB < 100)
        {
            issues.Add($"⚠ Free RAM very low: {status.FreeMemoryMB} MB");
        }
        else if (status.FreeMemoryMB < 500)
        {
            issues.Add($"⚡ Free RAM low: {status.FreeMemoryMB} MB");
        }

        if (status.AvgExchangeLatencyMs > 1000)
        {
            issues.Add($"⚠ Exchange latency high: {status.AvgExchangeLatencyMs} ms");
        }
        else if (status.AvgExchangeLatencyMs > 500)
        {
            issues.Add($"⚡ Exchange latency elevated: {status.AvgExchangeLatencyMs} ms");
        }

        if (status.AvgPeerLatencyMs > 500)
        {
            issues.Add($"⚠ Peer latency high: {status.AvgPeerLatencyMs} ms");
        }

        // Check UDS status
        foreach (KeyValuePair<MarketType, bool> kvp in status.UdsStatus)
        {
            if (!kvp.Value)
            {
                issues.Add($"⚠ UDS disconnected for {kvp.Key}");
            }
        }

        // Check API loading
        foreach (KeyValuePair<MarketType, short> kvp in status.ApiLoading)
        {
            if (kvp.Value > 90)
            {
                issues.Add($"⚠ API rate limit near capacity for {kvp.Key}: {kvp.Value}%");
            }
            else if (kvp.Value > 70)
            {
                issues.Add($"⚡ API usage high for {kvp.Key}: {kvp.Value}%");
            }
        }

        // Check license
        if (license != null)
        {
            int licenseDays = license.LicenseDaysRemaining;
            if (licenseDays < 0 && licenseDays != int.MaxValue)
            {
                issues.Add("⚠ LICENSE EXPIRED!");
            }
            else if (licenseDays < 7 && licenseDays != int.MaxValue)
            {
                issues.Add($"⚡ License expires in {licenseDays} days");
            }

            int apiDays = license.ApiKeysDaysRemaining;
            if (apiDays < 0 && apiDays != int.MaxValue)
            {
                issues.Add("⚠ API keys expired!");
            }
            else if (apiDays < 7 && apiDays != int.MaxValue)
            {
                issues.Add($"⚡ API keys expire in {apiDays} days");
            }
        }

        string healthStatus;
        if (issues.Count == 0)
        {
            healthStatus = "✅ HEALTHY";
        }
        else
        {
            bool hasWarning = false;
            for (int i = 0; i < issues.Count; i++)
            {
                if (issues[i].StartsWith("⚠"))
                {
                    hasWarning = true;
                    break;
                }
            }
            healthStatus = hasWarning ? "❌ ISSUES DETECTED" : "⚡ WARNINGS";
        }

        string? report = $"[{conn.Name}] Health: {healthStatus}\n";
        if (issues.Count > 0)
        {
            string[]? issueParts = new string[issues.Count];
            for (int i = 0; i < issues.Count; i++)
            {
                issueParts[i] = $"  {issues[i]}";
            }
            report += string.Join("\n", issueParts);
        }
        else
        {
            report += $"  Core build: {license?.BuildVersion ?? "?"} | " +
                      $"CPU: {status.CoreCpuPercent}% | " +
                      $"RAM: {status.AvgMemoryMB} MB ({status.MemoryUsagePercent}%, {status.FreeMemoryMB} MB free) | " +
                      $"Exchange: {status.AvgExchangeLatencyMs}ms | " +
                      $"Peer: {status.AvgPeerLatencyMs}ms";
        }

        var healthData = new
        {
            server = conn.Name,
            status = healthStatus,
            healthy = issues.Count == 0,
            metrics = new
            {
                coreCpuPercent = status.CoreCpuPercent,
                memoryMB = status.AvgMemoryMB,
                memoryPercent = status.MemoryUsagePercent,
                freeMemoryMB = status.FreeMemoryMB,
                exchangeLatencyMs = status.AvgExchangeLatencyMs,
                peerLatencyMs = status.AvgPeerLatencyMs,
                coreThreadCount = status.CoreThreadCount,
                udsStatus = status.UdsStatus,
                apiLoading = status.ApiLoading
            },
            license = license != null ? new
            {
                daysRemaining = license.LicenseDaysRemaining,
                apiKeysDaysRemaining = license.ApiKeysDaysRemaining,
                version = license.BuildVersion
            } : null,
            issues = issues
        };

        return CommandResult.Ok(report, healthData);
    }

    // ── Dashboard ────────────────────────────────────────────

    private CommandResult HandleDashboard()
    {
        IReadOnlyList<CoreConnection>? connections = _manager.GetAll();

        if (connections.Count == 0)
        {
            return CommandResult.Ok("No connections. Use 'connect <profile>' to connect.");
        }

        var rows = new List<object>();
        Parallel.ForEach(connections, conn => conn.ForceRefreshOrders(timeoutMs: 1_000));
        for (int ci = 0; ci < connections.Count; ci++)
        {
            CoreConnection? conn = connections[ci];
            CoreStatusSnapshot? status = conn.CoreStatusStore.GetStatus();
            CoreLicenseSnapshot? license = conn.CoreStatusStore.GetLicense();
            AccountStore? acct = conn.AccountStore;

            int runningAlgos = 0;
            IReadOnlyList<MTShared.Network.AlgorithmData>? allAlgos = conn.AlgoStore.GetAll();
            for (int ai = 0; ai < allAlgos.Count; ai++)
            {
                if (allAlgos[ai].isRunning)
                {
                    runningAlgos++;
                }
            }

            rows.Add(new
            {
                Server = conn.Name + (_manager.ActiveConnectionName == conn.Name ? " *" : ""),
                Exchange = conn.Profile.Exchange.ToString(),
                Status = conn.IsConnected ? "ONLINE" : "OFFLINE",
                Uptime = FormatTimeSpan(conn.Uptime),
                CPU = status != null ? $"{status.CoreCpuPercent}%" : "?",
                RAM = status != null ? $"{status.AvgMemoryMB}MB" : "?",
                FreeRAM = status != null ? $"{status.FreeMemoryMB}MB" : "?",
                ExchLat = status != null ? $"{status.AvgExchangeLatencyMs}ms" : "?",
                Algos = $"{runningAlgos}/{conn.AlgoStore.Count}",
                Positions = $"{acct.OpenPositionCount}",
                Orders = $"{acct.ActiveOrderCount}",
                Balance = acct.GetTotalBalanceUSDT() > 0
                    ? $"${acct.GetTotalBalanceUSDT():N0}"
                    : "?",
                Version = license?.BuildVersion ?? "?",
                Pairs = conn.ExchangeInfoStore.TradePairCount > 0
                    ? $"{conn.ExchangeInfoStore.TradePairCount}"
                    : "?"
            });
        }

        int online = 0;
        for (int ci = 0; ci < connections.Count; ci++)
        {
            if (connections[ci].IsConnected)
            {
                online++;
            }
        }
        string? header = $"Core Dashboard — {online}/{connections.Count} servers online";
        return CommandResult.Ok(header, rows);
    }

    // ── Helpers ──────────────────────────────────────────────

    private CoreConnection? ResolveConnection(string? profileName)
    {
        if (profileName != null)
        {
            return _manager.Get(profileName);
        }

        return _manager.ActiveConnection;
    }

    private static string FormatTimeSpan(TimeSpan ts) =>
        ts.TotalDays >= 1 ? $"{(int)ts.TotalDays}d {ts.Hours}h"
        : ts.TotalHours >= 1 ? $"{(int)ts.TotalHours}h {ts.Minutes}m"
        : $"{ts.Minutes}m {ts.Seconds}s";

    private CommandResult HandleRestart(CoreConnection conn, List<string> argsList, bool confirmed)
    {
        if (!confirmed)
        {
            return CommandResult.Fail("Core restart requires --confirm flag. This will restart the trading core.");
        }
        return ExecuteRestartWithProbe(conn, "restart", argsList, () => conn.SendCoreRestart());
    }

    private CommandResult HandleRestartUpdate(CoreConnection conn, List<string> argsList, bool confirmed)
    {
        if (!confirmed)
        {
            return CommandResult.Fail("Core restart-update requires --confirm flag. This will restart with update.");
        }
        return ExecuteRestartWithProbe(conn, "restart-update", argsList, () => conn.SendCoreRestartWithUpdate());
    }

    private CommandResult HandleClearOrders(CoreConnection conn, List<string> argsList, bool confirmed)
    {
        if (!confirmed)
        {
            return CommandResult.Fail("Core clear-orders requires --confirm flag. This will clear orders cache and restart.");
        }
        return ExecuteRestartWithProbe(conn, "clear-orders", argsList, () => conn.SendCoreClearOrdersCache());
    }

    /// <summary>
    /// Send a restart-class command and observe recovery for a bounded window.
    ///
    /// <para>What this can and cannot say: within the window it can report that
    /// a new connection generation appeared (recovery observed), that the socket
    /// stayed reachable without a restart event, or that no recovery was
    /// observed by the deadline. It cannot diagnose <em>why</em> — a timeout is
    /// "not observed yet", never "the Core crashed". The default window is 12s
    /// (p95 cold start); <c>--wait N</c> extends it up to 120s for a host known
    /// to cold-start slower.</para>
    /// </summary>
    private CommandResult ExecuteRestartWithProbe(
        CoreConnection conn, string label, List<string> argsList, Action sendCommand)
    {
        TimeSpan timeout = TimeSpan.FromSeconds(ReadWaitSeconds(argsList));
        int generationBefore = conn.Readiness.Generation;

        TaskCompletionSource<bool> restartedTcs =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        Action<CoreConnection> handler = _ => restartedTcs.TrySetResult(true);

        DateTime preSendUtc = DateTime.UtcNow;
        conn.OnCoreRestarted += handler;
        try
        {
            sendCommand();

            // Recovery can arrive two ways: the same socket sees a new
            // connectionId (OnCoreRestarted), or the peer goes silent long
            // enough for the liveness watchdog to reconnect — which builds a new
            // connection under the same profile and advances the shared
            // generation. Both count; neither is assumed.
            DateTime deadline = preSendUtc + timeout;
            bool gotEvent = false;
            string recoveredHow = "";
            while (DateTime.UtcNow < deadline)
            {
                if (restartedTcs.Task.IsCompleted)
                {
                    gotEvent = true;
                    recoveredHow = "restart event on the live socket";
                    break;
                }

                CoreConnection? current = _manager.Get(conn.Name);
                if (current != null && !ReferenceEquals(current, conn) && current.IsConnected &&
                    current.Readiness.Generation > generationBefore)
                {
                    gotEvent = true;
                    recoveredHow = "reconnect after silence";
                    break;
                }

                if (conn.IsConnected && conn.Readiness.Generation > generationBefore)
                {
                    gotEvent = true;
                    recoveredHow = "restart event on the live socket";
                    break;
                }

                Thread.Sleep(250);
            }
            TimeSpan elapsed = DateTime.UtcNow - preSendUtc;

            CoreConnection active = _manager.Get(conn.Name) ?? conn;
            IReadOnlyList<DomainReadiness> readiness = active.GetReadiness(Silence(active));
            int ready = readiness.Count(r => r.Phase == DomainPhase.Ready || r.Phase == DomainPhase.Empty);
            int syncing = readiness.Count(r => r.Phase == DomainPhase.Syncing);
            string dataState = $"generation {active.Readiness.Generation} ({active.Readiness.GenerationReason}), " +
                               $"{ready}/{readiness.Count} domains ready, {syncing} syncing";

            if (gotEvent)
            {
                return CommandResult.Ok(
                    $"[{conn.Name}] Core {label}: recovery observed after {elapsed.TotalSeconds:F1}s " +
                    $"via {recoveredHow} (target {timeout.TotalSeconds:F0}s). {dataState}. " +
                    "Any domain still syncing is listed by 'core readiness'.");
            }

            ConnectionHealthRecord? health = _manager.GetHealthRecord(conn.Name);
            string lastSeen = health is null ? "n/a" : $"{health.LastSeen:HH:mm:ss}Z ({FormatAge(DateTime.UtcNow - health.LastSeen)} ago)";

            if (health is not null && conn.IsConnected &&
                (DateTime.UtcNow - health.LastSeen) < TimeSpan.FromSeconds(15) &&
                health.LastSeen > preSendUtc)
            {
                return CommandResult.Ok(
                    $"[{conn.Name}] Core {label}: socket still reachable after {elapsed.TotalSeconds:F1}s " +
                    $"(LastSeen={lastSeen}) but no restart event observed within the {timeout.TotalSeconds:F0}s window. " +
                    $"That is not proof of a completed restart. {dataState}. " +
                    "Run 'core status' or 'core readiness' to see when fresh data arrives.");
            }

            return CommandResult.Fail(
                $"[{conn.Name}] Core {label}: recovery not observed within {timeout.TotalSeconds:F0}s " +
                $"(elapsed {elapsed.TotalSeconds:F1}s, IsConnected={active.IsConnected}, LastSeen={lastSeen}, " +
                $"generation {generationBefore} -> {active.Readiness.Generation}). {dataState}. " +
                "The restart may still be in progress; a longer wait is available with '--wait <seconds>' " +
                "(max 120). If the Core stays away, inspect its log directory for a start failure — on macOS " +
                "under Rosetta an x64 start failure is one known cause, not the only one.",
                "restart_unconfirmed");
        }
        finally
        {
            conn.OnCoreRestarted -= handler;
        }
    }

    private static int ReadWaitSeconds(List<string> argsList)
    {
        for (int i = 0; i < argsList.Count - 1; i++)
        {
            if (argsList[i] == "--wait" && int.TryParse(argsList[i + 1], out int seconds))
            {
                return Math.Clamp(seconds, 1, 120);
            }
        }
        return 12;
    }

    private TimeSpan Silence(CoreConnection conn)
        => _manager.GetHealthRecord(conn.Name) is ConnectionHealthRecord h ? DateTime.UtcNow - h.LastSeen : TimeSpan.Zero;

    private static string FormatAge(TimeSpan age)
        => age.TotalSeconds < 90 ? $"{age.TotalSeconds:F0}s" : $"{age.TotalMinutes:F1}m";

    /// <summary>
    /// Per-domain readiness: transport connection and data state are separate
    /// facts.
    /// </summary>
    private CommandResult HandleReadiness(CoreConnection conn)
    {
        TimeSpan silence = Silence(conn);
        IReadOnlyList<DomainReadiness> rows = conn.GetReadiness(silence);
        bool allKnown = rows.All(r => r.Phase is DomainPhase.Ready or DomainPhase.Empty);

        var lines = new List<string>
        {
            $"[{conn.Name}] Data readiness — generation {conn.Readiness.Generation} " +
            $"({conn.Readiness.GenerationReason} at {conn.Readiness.GenerationStartedUtc:HH:mm:ss}Z)",
            allKnown
                ? "Every domain has data from this generation."
                : "Transport is connected; data state is per domain (syncing/unknown is not empty).",
            "",
        };

        foreach (DomainReadiness row in rows)
        {
            string when = row.LastUpdateUtc is null ? "never" : $"{row.LastUpdateUtc.Value:HH:mm:ss}Z";
            string items = row.Items is null ? "" : $" items={row.Items}";
            lines.Add($"  {row.Domain,-10} {row.Phase,-8} last={when}{items}");
            if (row.Phase is not (DomainPhase.Ready or DomainPhase.Empty))
            {
                lines.Add($"             {row.Detail}");
            }
        }

        return CommandResult.Ok(string.Join(Environment.NewLine, lines), new { readiness = rows, generation = conn.Readiness.Generation });
    }

    private CommandResult HandleClearArchive(CoreConnection conn, bool confirmed)
    {
        if (!confirmed)
        {
            return CommandResult.Fail("Core clear-archive requires --confirm flag. This will clear archive data and restart.");
        }

        conn.SendCoreClearArchiveData();
        return CommandResult.Ok($"[{conn.Name}] Core clear-archive-data and restart command sent.");
    }

    /// <summary>
    /// Composite restart — mirrors vendor BotClient's CommandAdvancedRestart.
    /// Accepts three flag-style args (or no flags for "plain restart with no
    /// extras"):
    ///   --update            include RESTART_WITH_UPDATE in the cycle
    ///   --clear-orders      add RESTART_WITH_CLEAR_ORDERS_CACHE
    ///   --clear-archive     add RESTART_WITH_CLEAR_ARCHIVE_DATA
    /// Sends a single CoreServiceControllerData payload with the matching
    /// advancedCommands HashSet (vendor CommandType.CORE_ADVANCED_RESTART).
    /// </summary>
    private CommandResult HandleAdvancedRestart(CoreConnection conn, List<string> argsList, bool confirmed)
    {
        if (!confirmed)
        {
            return CommandResult.Fail(
                "Core advanced-restart requires --confirm flag. This will restart " +
                "with the combined options. Flags: --update, --clear-orders, --clear-archive.");
        }
        bool includeUpdate = argsList.Any(a => a.Equals("--update", StringComparison.OrdinalIgnoreCase));
        bool clearOrders   = argsList.Any(a => a.Equals("--clear-orders", StringComparison.OrdinalIgnoreCase));
        bool clearArchive  = argsList.Any(a => a.Equals("--clear-archive", StringComparison.OrdinalIgnoreCase));

        string descriptor = (includeUpdate ? "RESTART_WITH_UPDATE" : "RESTART")
            + (clearOrders ? " + CLEAR_ORDERS_CACHE" : string.Empty)
            + (clearArchive ? " + CLEAR_DATA_ARCHIVE" : string.Empty);

        return ExecuteRestartWithProbe(conn, $"advanced-restart [{descriptor}]", argsList,
            () => conn.SendCoreAdvancedRestart(includeUpdate, clearOrders, clearArchive));
    }

}
