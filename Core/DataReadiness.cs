using System;
using System.Collections.Generic;
using System.Linq;

namespace MTTextClient.Core;

/// <summary>
/// Per-domain readiness for one connection generation.
///
/// <para>"Connected" is transport state, not data state: the socket can be up
/// while balances are still syncing and neither says anything about orders. Each
/// domain therefore reports its own phase, and a reconnect starts a new
/// generation so a value observed before the restart cannot be presented as
/// current.</para>
///
/// <para>A fresh snapshot with zero rows is <see cref="DomainPhase.Empty"/> —
/// an authoritative empty account is a known state, not a missing one. Data whose
/// timestamp predates the generation is <see cref="DomainPhase.Stale"/>. A
/// request with no snapshot yet is <see cref="DomainPhase.Syncing"/>; nothing
/// requested and nothing cached is <see cref="DomainPhase.Unknown"/>, and that
/// uncertainty is surfaced rather than guessed.</para>
/// </summary>
public enum DomainPhase
{
    Unknown,
    Syncing,
    Ready,
    Empty,
    Stale,
}

/// <summary>What a store can say about itself: data flag, timestamp, item count.</summary>
public readonly record struct StoreObservation(bool HasData, DateTime? LastUpdateUtc, int? Items);

public sealed record DomainReadiness(
    string Domain,
    int Generation,
    DomainPhase Phase,
    DateTime? LastUpdateUtc,
    int? Items,
    string Detail);

/// <summary>
/// Generation counter that outlives one connection instance: a reconnect can
/// build a new CoreConnection, but the profile's data generation must keep
/// counting so "observed before the restart" stays distinguishable.
/// </summary>
public sealed class GenerationClock
{
    private readonly object _gate = new();
    private int _generation;
    private DateTime _startedUtc = DateTime.MinValue;
    private string _reason = "session-start";

    public (int Generation, DateTime StartedUtc, string Reason) Snapshot()
    {
        lock (_gate) { return (_generation, _startedUtc, _reason); }
    }

    public (int Generation, DateTime StartedUtc, string Reason) Bump(string reason)
    {
        lock (_gate)
        {
            _generation++;
            _startedUtc = DateTime.UtcNow;
            _reason = reason;
            return (_generation, _startedUtc, _reason);
        }
    }
}

public sealed class DataReadinessTracker
{
    public static readonly IReadOnlyList<string> Domains = new[]
    {
        "status", "account", "balances", "orders", "positions", "tpsl", "algos", "exchange", "settings",
    };

    private readonly object _gate = new();
    private readonly HashSet<string> _requested = new(StringComparer.OrdinalIgnoreCase);
    private readonly GenerationClock _clock;

    public DataReadinessTracker(GenerationClock? clock = null)
    {
        _clock = clock ?? new GenerationClock();
    }

    public int Generation => _clock.Snapshot().Generation;

    public DateTime GenerationStartedUtc => _clock.Snapshot().StartedUtc;

    public string GenerationReason => _clock.Snapshot().Reason;

    /// <summary>A new generation starts on connect and on every observed Core restart.</summary>
    public void StartGeneration(string reason)
    {
        _clock.Bump(reason);
        lock (_gate)
        {
            _requested.Clear();
        }
    }

    /// <summary>Record that this domain was asked for in the current generation.</summary>
    public void MarkRequested(string domain)
    {
        lock (_gate)
        {
            _requested.Add(domain);
        }
    }

    public IReadOnlyList<DomainReadiness> Evaluate(Func<string, StoreObservation> probe)
    {
        (int generation, DateTime startedUtc, string reason) clock = _clock.Snapshot();
        int generation = clock.generation;
        DateTime startedUtc = clock.startedUtc;
        HashSet<string> requested;
        lock (_gate)
        {
            requested = new HashSet<string>(_requested, StringComparer.OrdinalIgnoreCase);
        }

        var result = new List<DomainReadiness>(Domains.Count);
        foreach (string domain in Domains)
        {
            StoreObservation obs;
            try
            {
                obs = probe(domain);
            }
            catch
            {
                obs = default;
            }

            bool observedThisGeneration =
                obs.HasData && obs.LastUpdateUtc.HasValue && obs.LastUpdateUtc.Value >= startedUtc;

            DomainPhase phase;
            string detail;

            if (observedThisGeneration)
            {
                bool hasItems = (obs.Items ?? 1) > 0;
                phase = hasItems ? DomainPhase.Ready : DomainPhase.Empty;
                detail = hasItems
                    ? $"{obs.Items?.ToString() ?? "some"} item(s) received in generation {generation}"
                    : $"fresh snapshot in generation {generation} is empty (authoritative zero)";
            }
            else if (obs.HasData && obs.LastUpdateUtc.HasValue)
            {
                phase = DomainPhase.Stale;
                detail = $"value from {obs.LastUpdateUtc.Value:HH:mm:ss}Z predates generation {generation} " +
                         $"({clock.reason} at {startedUtc:HH:mm:ss}Z) — re-read before relying on it";
            }
            else if (requested.Contains(domain))
            {
                phase = DomainPhase.Syncing;
                detail = $"requested, no data received yet in generation {generation} " +
                         "(request acknowledged: unknown on this wire)";
            }
            else
            {
                phase = DomainPhase.Unknown;
                detail = $"no snapshot and no request in generation {generation} — completeness unknown";
            }

            result.Add(new DomainReadiness(domain, generation, phase, obs.LastUpdateUtc, obs.Items, detail));
        }

        return result;
    }
}
