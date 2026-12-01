using System;
using System.Collections.Generic;
using MTTextClient.Core;
namespace MTTextClient.Commands;

/// <summary>
/// Connect to one or more MT-Core servers.
/// Supports: connect <profile>, connect <p1> <p2> ..., connect all
/// </summary>
public sealed class ConnectCommand : ICommand
{
    private readonly ConnectionManager _manager;

    public ConnectCommand(ConnectionManager manager)
    {
        _manager = manager;
    }

    public string Name => "connect";
    public string Description => "Connect to MT-Core server(s) and wait until the link is usable";
    public string Usage => "connect <profile> [--wait <ms> | --no-wait] | connect <p1> <p2> ... | connect all";

    /// <summary>Default readiness deadline: a scripted connect returns only after the link is usable.</summary>
    private const int DefaultWaitMs = 8000;
    private const int MultiWaitMs = 15000;

    public CommandResult Execute(string[] args)
    {
        if (args.Length < 1)
        {
            return CommandResult.Fail(Usage);
        }

        // --wait <ms> asks for an explicit readiness deadline; --no-wait restores the old fire-and-forget.
        int waitMs = -1;
        var names = new List<string>();
        for (int i = 0; i < args.Length; i++)
        {
            if (args[i].Equals("--no-wait", StringComparison.OrdinalIgnoreCase))
            {
                waitMs = 0;
            }
            else if (args[i].Equals("--wait", StringComparison.OrdinalIgnoreCase))
            {
                if (i + 1 < args.Length && int.TryParse(args[i + 1], out int parsed) && parsed >= 0)
                {
                    waitMs = parsed;
                    i++;
                }
                else
                {
                    return CommandResult.Fail("--wait needs a millisecond value, e.g. connect my_profile --wait 8000");
                }
            }
            else if (!args[i].StartsWith("--", StringComparison.Ordinal))
            {
                names.Add(args[i]);
            }
        }

        if (names.Count == 0)
        {
            return CommandResult.Fail(Usage);
        }

        if (waitMs < 0)
        {
            waitMs = names.Count > 1 || names[0].Equals("all", StringComparison.OrdinalIgnoreCase)
                ? MultiWaitMs
                : DefaultWaitMs;
        }

        List<ServerProfile>? profiles = ProfileManager.LoadProfiles();

        // "connect all" — connect to every profile
        if (names[0].Equals("all", StringComparison.OrdinalIgnoreCase))
        {
            if (profiles.Count == 0)
            {
                return CommandResult.Fail("No profiles configured.");
            }

            return ConnectMultiple(profiles, waitMs);
        }

        // Single or multiple profile names
        var targetProfiles = new List<ServerProfile>();
        var notFound = new List<string>();

        foreach (string name in names)
        {
            ServerProfile? p = ProfileManager.FindProfile(profiles, name);
            if (p != null)
            {
                targetProfiles.Add(p);
            }
            else
            {
                notFound.Add(name);
            }
        }

        if (targetProfiles.Count == 0)
        {
            return CommandResult.Fail(
                $"No profiles found for: {string.Join(", ", notFound)}. Use 'profile list'.");
        }

        CommandResult result = ConnectMultiple(targetProfiles, waitMs);
        if (notFound.Count > 0)
        {
            string note = $"\n⚠ Not found: {string.Join(", ", notFound)}";
            result = result.Success
                ? CommandResult.Ok(result.Message + note, result.Data)
                : CommandResult.Fail(result.Message + note, data: result.Data);
        }

        return result;
    }

    private CommandResult ConnectMultiple(List<ServerProfile> profiles, int waitMs)
    {
        var initiated = new List<(ServerProfile Profile, CoreConnection Conn)>();
        var failed = new List<ServerProfile>();

        foreach (ServerProfile profile in profiles)
        {
            CoreConnection? conn = _manager.Connect(profile);
            if (conn != null)
            {
                initiated.Add((profile, conn));
            }
            else
            {
                failed.Add(profile);
            }
        }

        // Wait for the link to become usable. Without this, a caller on a slower
        // platform (Windows) loses the race and every follow-up call answers
        // "Connection '<name>' is not connected." while the handshake is still in flight.
        var sw = System.Diagnostics.Stopwatch.StartNew();
        if (waitMs > 0 && initiated.Count > 0)
        {
            while (sw.ElapsedMilliseconds < waitMs)
            {
                bool allUp = true;
                foreach ((ServerProfile _, CoreConnection conn) in initiated)
                {
                    if (!conn.IsConnected) { allUp = false; break; }
                }

                if (allUp) break;
                System.Threading.Thread.Sleep(25);
            }
        }

        long elapsed = sw.ElapsedMilliseconds;

        // Link up is not data-ready: the first core-status snapshot can arrive a
        // few hundred ms later. Wait for it inside the same deadline so a scripted
        // connect is followed by a status call that actually has data.
        bool dataPending = false;
        if (waitMs > 0 && initiated.Count > 0)
        {
            int dataBudget = (int)Math.Min(Math.Max(waitMs - elapsed, 0), 3000);
            if (dataBudget > 0)
            {
                long dataStart = sw.ElapsedMilliseconds;
                while (sw.ElapsedMilliseconds - dataStart < dataBudget)
                {
                    bool allHaveStatus = true;
                    foreach ((ServerProfile _, CoreConnection conn) in initiated)
                    {
                        if (conn.IsConnected && conn.CoreStatusStore.GetStatus() == null) { allHaveStatus = false; break; }
                    }

                    if (allHaveStatus) break;
                    System.Threading.Thread.Sleep(25);
                }

                foreach ((ServerProfile _, CoreConnection conn) in initiated)
                {
                    if (conn.IsConnected && conn.CoreStatusStore.GetStatus() == null) dataPending = true;
                }

                elapsed = sw.ElapsedMilliseconds;
            }
        }
        var results = new List<object>();
        var timedOut = new List<string>();

        foreach ((ServerProfile profile, CoreConnection conn) in initiated)
        {
            bool up = conn.IsConnected;
            if (!up) timedOut.Add(profile.Name);
            results.Add(new
            {
                profile.Name,
                profile.Address,
                profile.Port,
                Exchange = profile.Exchange.ToString(),
                Status = up ? "connected" : (waitMs > 0 ? "timeout" : "connecting"),
                DataReady = up && conn.CoreStatusStore.GetStatus() != null,
                ElapsedMs = elapsed
            });
        }

        foreach (ServerProfile profile in failed)
        {
            results.Add(new
            {
                profile.Name,
                profile.Address,
                profile.Port,
                Exchange = profile.Exchange.ToString(),
                Status = "FAILED",
                ElapsedMs = elapsed
            });
        }

        object? data = results.Count == 1 ? null : results;

        if (timedOut.Count > 0 || failed.Count > 0)
        {
            // Do not leave a half-open connection behind: the manager would keep
            // retrying in the background with nobody watching the outcome.
            foreach ((ServerProfile profile, CoreConnection conn) in initiated)
            {
                if (!conn.IsConnected)
                {
                    try { _manager.Disconnect(profile.Name); } catch { /* best effort */ }
                }
            }

            var parts = new List<string>();
            if (timedOut.Count > 0)
            {
                parts.Add($"no connection established within {waitMs} ms for: {string.Join(", ", timedOut)}. " +
                          "Check the address/relay and the core log, then retry or use --wait <ms>.");
            }
            if (failed.Count > 0)
            {
                parts.Add($"could not start: {string.Join(", ", failed.ConvertAll(p => p.Name))}");
            }

            return CommandResult.Fail(string.Join(" | ", parts), data: data);
        }

        if (initiated.Count == 0)
        {
            return CommandResult.Fail("No connections could be started.", data: data);
        }

        string okMsg = initiated.Count == 1
            ? $"Connected to {initiated[0].Profile.Name} in {elapsed} ms."
            : $"Connected {initiated.Count}/{profiles.Count} in {elapsed} ms.";
        if (dataPending)
        {
            okMsg += " Link is up; the first core-status snapshot has not arrived yet (data readiness pending).";
        }

        return CommandResult.Ok(okMsg, initiated.Count == 1 ? null : data);
    }
}

/// <summary>
/// Disconnect from server(s).
/// disconnect — disconnect active, disconnect <name>, disconnect all
/// </summary>
public sealed class DisconnectCommand : ICommand
{
    private readonly ConnectionManager _manager;

    public DisconnectCommand(ConnectionManager manager)
    {
        _manager = manager;
    }

    public string Name => "disconnect";
    public string Description => "Disconnect from server(s)";
    public string Usage => "disconnect [profile-name | all]";

    public CommandResult Execute(string[] args)
    {
        if (args.Length > 0 && args[0].Equals("all", StringComparison.OrdinalIgnoreCase))
        {
            int count = _manager.ConnectedCount;
            _manager.DisconnectAll();
            return CommandResult.Ok($"Disconnected from {count} server(s).");
        }

        if (args.Length > 0)
        {
            string? name = args[0];
            if (_manager.Disconnect(name))
            {
                return CommandResult.Ok($"Disconnected from '{name}'.");
            }

            return CommandResult.Fail($"No connection named '{name}'.");
        }

        // Disconnect active
        string? active = _manager.ActiveConnectionName;
        if (string.IsNullOrEmpty(active))
        {
            return CommandResult.Fail("Not connected to any server.");
        }

        _manager.Disconnect(active);
        return CommandResult.Ok($"Disconnected from '{active}'.");
    }
}

/// <summary>
/// Show status of all connections or a specific one.
/// </summary>
public sealed class StatusCommand : ICommand
{
    private readonly ConnectionManager _manager;

    public StatusCommand(ConnectionManager manager)
    {
        _manager = manager;
    }

    public string Name => "status";
    public string Description => "Show connection status (all servers)";
    public string Usage => "status [profile-name]";

    public CommandResult Execute(string[] args)
    {
        if (args.Length > 0)
        {
            CoreConnection? conn = _manager.Get(args[0]);
            if (conn == null)
            {
                return CommandResult.Fail($"No connection '{args[0]}'.");
            }

            return FormatSingle(conn);
        }

        IReadOnlyList<CoreConnection>? all = _manager.GetAll();
        if (all.Count == 0)
        {
            return CommandResult.Ok("No connections. Use 'connect <profile>' to connect.");
        }

        var data = new List<object>();
        for (int i = 0; i < all.Count; i++)
        {
            CoreConnection? c = all[i];
            int running = 0;
            IReadOnlyList<MTShared.Network.AlgorithmData>? cAlgos = c.AlgoStore.GetAll();
            for (int j = 0; j < cAlgos.Count; j++)
            {
                if (cAlgos[j].isRunning)
                {
                    running++;
                }
            }

            // Distinguish "connected but stale" from healthy CONNECTED.
            // The UDP socket can stay open silently after MTCore stops talking; we mark it
            // STALE if no message has been seen for >60s (matches ConnectionHealthRecord.IsHealthy window).
            ConnectionHealthRecord? hRow = _manager.GetHealthRecord(c.Name);
            TimeSpan idleRow = hRow != null ? DateTime.UtcNow - hRow.LastSeen : TimeSpan.Zero;
            bool staleRow = c.IsConnected && hRow != null && idleRow > TimeSpan.FromSeconds(60);
            string statusLabel = c.IsConnected
                ? (staleRow ? $"⚠ STALE ({(int)idleRow.TotalSeconds}s idle)" : "✓ CONNECTED")
                : "✗ DISCONNECTED";

            data.Add(new
            {
                c.Name,
                Status = statusLabel,
                Active = c.Name.Equals(_manager.ActiveConnectionName, StringComparison.OrdinalIgnoreCase) ? "◄" : "",
                Address = $"{c.Profile.Address}:{c.Profile.Port}",
                Exchange = c.Profile.Exchange.ToString(),
                Algos = c.AlgoStore.Count,
                Running = running,
                Uptime = c.IsConnected ? FormatUptime(c.Uptime) : "-",
                IdleSeconds = hRow != null ? (int)idleRow.TotalSeconds : -1,
                Stale = staleRow
            });
        }

        int connected = 0;
        for (int i = 0; i < all.Count; i++)
        {
            if (all[i].IsConnected)
            {
                connected++;
            }
        }
        int totalAlgos = 0;
        int totalRunning = 0;
        for (int i = 0; i < all.Count; i++)
        {
            totalAlgos += all[i].AlgoStore.Count;
            IReadOnlyList<MTShared.Network.AlgorithmData>? aList = all[i].AlgoStore.GetAll();
            for (int j = 0; j < aList.Count; j++)
            {
                if (aList[j].isRunning)
                {
                    totalRunning++;
                }
            }
        }

        return CommandResult.Ok(
            $"{connected}/{all.Count} connected | {totalAlgos} algos ({totalRunning} running) | active: {_manager.ActiveConnectionName}",
            data);
    }

    private CommandResult FormatSingle(CoreConnection conn)
    {
        int algoCount = conn.AlgoStore.Count;
        int runningCount = 0;
        IReadOnlyList<MTShared.Network.AlgorithmData>? algosAll = conn.AlgoStore.GetAll();
        for (int i = 0; i < algosAll.Count; i++)
        {
            if (algosAll[i].isRunning)
            {
                runningCount++;
            }
        }

        // Same staleness check as list view.
        ConnectionHealthRecord? h = _manager.GetHealthRecord(conn.Name);
        TimeSpan idle = h != null ? DateTime.UtcNow - h.LastSeen : TimeSpan.Zero;
        bool stale = conn.IsConnected && h != null && idle > TimeSpan.FromSeconds(60);

        var data = new
        {
            conn.Name,
            Connected = conn.IsConnected,
            Stale = stale,
            IdleSeconds = h != null ? (int)idle.TotalSeconds : -1,
            Address = $"{conn.Profile.Address}:{conn.Profile.Port}",
            Exchange = conn.Profile.Exchange.ToString(),
            Algos = algoCount,
            Running = runningCount,
            Uptime = conn.IsConnected ? FormatUptime(conn.Uptime) : "-"
        };

        string? status = conn.IsConnected
            ? (stale
                ? $"[{conn.Name}] STALE — connected to {conn.Profile.Address}:{conn.Profile.Port} but no MTCore messages for {(int)idle.TotalSeconds}s | {algoCount} algos ({runningCount} running)"
                : $"[{conn.Name}] Connected to {conn.Profile.Address}:{conn.Profile.Port} | {algoCount} algos ({runningCount} running)")
            : $"[{conn.Name}] Disconnected";

        return CommandResult.Ok(status, data);
    }

    private static string FormatUptime(TimeSpan ts)
    {
        if (ts.TotalHours >= 1)
        {
            return $"{ts.Hours}h {ts.Minutes}m";
        }

        if (ts.TotalMinutes >= 1)
        {
            return $"{ts.Minutes}m {ts.Seconds}s";
        }

        return $"{ts.Seconds}s";
    }
}

/// <summary>
/// Switch the active connection context.
/// </summary>
public sealed class UseCommand : ICommand
{
    private readonly ConnectionManager _manager;

    public UseCommand(ConnectionManager manager)
    {
        _manager = manager;
    }

    public string Name => "use";
    public string Description => "Switch active connection (context for commands)";
    public string Usage => "use <profile-name>";

    public CommandResult Execute(string[] args)
    {
        if (args.Length < 1)
        {
            string? current = _manager.ActiveConnectionName;
            return string.IsNullOrEmpty(current)
                ? CommandResult.Fail("No active connection. Use 'connect <profile>' first.")
                : CommandResult.Ok($"Active connection: {current}. Use 'use <name>' to switch.");
        }

        string? name = args[0];
        CoreConnection? conn = _manager.SwitchTo(name);

        if (conn == null)
        {
            return CommandResult.Fail(
                $"No connection '{name}'. Use 'status' to see connections.");
        }

        return CommandResult.Ok(
            $"Switched to '{name}' ({conn.Profile.Address}:{conn.Profile.Port})",
            new { conn.Name, conn.Profile.Address, conn.Profile.Port, Connected = conn.IsConnected });
    }
}

/// <summary>
/// Set or list runtime tags on connection profiles for fleet orchestration.
/// tag                            — list tags for all connections
/// tag <profile>                  — list tags for one connection
/// tag <profile> <key> <value>   — set a tag (key/value pair) on a connection
///
/// Tags persist for the lifetime of the connection — useful for AI agent
/// routing: role=coordinator, strategy=scalper, group=us-east, region=prod.
/// </summary>
public sealed class TagCommand : ICommand
{
    private readonly ConnectionManager _manager;

    public TagCommand(ConnectionManager manager) => _manager = manager;

    public string Name => "tag";
    public string Description => "Set or list fleet orchestration tags on connection profiles";
    public string Usage => "tag [<profile> [<key> <value>]]";

    public CommandResult Execute(string[] args)
    {
        if (args.Length == 0)
            return ListAll();

        string profileName = args[0];
        CoreConnection? conn = _manager.Get(profileName);
        if (conn == null)
            return CommandResult.Fail($"No connection '{profileName}'. Use 'status' to list connections.");

        if (args.Length == 1)
        {
            return CommandResult.Ok(
                $"Tags for '{profileName}' ({conn.Profile.Tags.Count} tag(s)):",
                new { profile = profileName, tags = conn.Profile.Tags });
        }

        if (args.Length == 3)
        {
            string key = args[1];
            string value = args[2];
            conn.Profile.Tags[key] = value;
            return CommandResult.Ok(
                $"Tag set: {profileName} [{key}] = \"{value}\"",
                new { profile = profileName, key, value, action = "set" });
        }

        return CommandResult.Fail("Usage: tag [<profile> [<key> <value>]]");
    }

    private CommandResult ListAll()
    {
        IReadOnlyList<CoreConnection> all = _manager.GetAll();
        var items = new List<object>(all.Count);
        foreach (CoreConnection c in all)
            items.Add(new { profile = c.Name, tags = c.Profile.Tags });
        return CommandResult.Ok(
            $"Fleet tags: {all.Count} connection(s) listed",
            items);
    }
}
