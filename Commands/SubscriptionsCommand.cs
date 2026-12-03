using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using MTTextClient.Core;

namespace MTTextClient.Commands;

/// <summary>
/// Subscription request state.
///
/// <para>Every subscription this connection holds is listed with its own
/// identity (the id the SDK allocated), its phase and the last event it
/// produced. The point is to keep three different facts apart: nothing requested,
/// requested with no data yet (a quiet feed), and data on hand (live or
/// retained after unsubscribe).</para>
/// </summary>
public sealed class SubscriptionsCommand : ICommand
{
    private readonly ConnectionManager _manager;

    public string Name => "subscriptions";
    public string Description => "Show subscription request state per key (requested / streaming / not subscribed)";
    public string Usage => "subscriptions [status|list] [@profile]";

    public SubscriptionsCommand(ConnectionManager manager)
    {
        _manager = manager;
    }

    public CommandResult Execute(string[] args)
    {
        string? targetProfile = null;
        var cleanArgs = new List<string>();
        foreach (string arg in args)
        {
            if (arg.StartsWith('@')) targetProfile = arg[1..];
            else cleanArgs.Add(arg);
        }

        string subcommand = cleanArgs.Count > 0 ? cleanArgs[0].ToLowerInvariant() : "status";
        if (subcommand is not ("status" or "list" or "ls"))
        {
            return CommandResult.Fail($"Unknown subcommand: '{subcommand}'. Use: status, list");
        }

        CoreConnection? conn = ResolveConnection(targetProfile, out CommandResult? error);
        if (conn == null)
        {
            return error!;
        }

        IReadOnlyList<SubscriptionState> states = conn.GetSubscriptions();

        var sb = new StringBuilder();
        sb.AppendLine($"## Subscriptions — {conn.Name} ({states.Count})");
        sb.AppendLine();
        sb.AppendLine("| Key | Phase | Id | Last event | Cached |");
        sb.AppendLine("|-----|-------|----|------------|--------|");

        foreach (SubscriptionState state in states.OrderBy(s => s.Key, StringComparer.OrdinalIgnoreCase))
        {
            string last = state.LastEventUtc is null ? "never" : $"{state.LastEventUtc.Value:HH:mm:ss}Z";
            string cached = state.CachedCount is null ? "?" : state.CachedCount.Value.ToString();
            string id = state.RequestId == 0 ? "-" : state.RequestId.ToString();
            sb.AppendLine($"| {state.Key} | {state.Phase} | {id} | {last} | {cached} |");
        }

        List<SubscriptionState> pending = states.Where(s => s.Phase != SubscriptionPhase.Streaming).ToList();
        if (pending.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine("Detail for keys without live data:");
            foreach (SubscriptionState state in pending)
            {
                sb.AppendLine($"  {state.Key}: {state.Detail}");
            }
        }

        return CommandResult.Ok(sb.ToString(), new
        {
            count = states.Count,
            streaming = states.Count(s => s.Phase == SubscriptionPhase.Streaming),
            requested = states.Count(s => s.Phase == SubscriptionPhase.Requested),
            not_subscribed = states.Count(s => s.Phase == SubscriptionPhase.NotSubscribed),
            subscriptions = states,
        });
    }

    private CoreConnection? ResolveConnection(string? targetProfile, out CommandResult? error)
    {
        error = null;
        CoreConnection? conn = targetProfile != null ? _manager.Get(targetProfile) : _manager.ActiveConnection;
        if (conn == null)
        {
            error = CommandResult.Fail(
                targetProfile != null
                    ? $"Connection '{targetProfile}' not found."
                    : "No active connection. Use 'connect <profile>' first.");
            return null;
        }
        if (!conn.IsConnected)
        {
            error = CommandResult.Fail($"Connection '{conn.Name}' is not connected.");
            return null;
        }
        return conn;
    }
}
