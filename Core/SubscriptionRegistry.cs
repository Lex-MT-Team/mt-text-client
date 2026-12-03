using System;
using System.Collections.Generic;

namespace MTTextClient.Core;

/// <summary>
/// Request state of a subscription, separate from the last sample it produced
/// <see cref="NotSubscribed"/> with cached data means "we hold
/// rows but nothing is live"; <see cref="Requested"/> means "the request went
/// out and no data has arrived" — a quiet feed, which is not the same as a
/// rejected request, and neither is the same as an empty result.
/// </summary>
public enum SubscriptionPhase
{
    NotSubscribed,
    Requested,
    Streaming,
}

public sealed record SubscriptionState(
    string Key,
    int RequestId,
    SubscriptionPhase Phase,
    DateTime? RequestedUtc,
    DateTime? LastEventUtc,
    int? CachedCount,
    string Detail);

/// <summary>
/// One subscription identity per key: a re-subscribe replaces the id for
/// that key instead of piling up entries, unsubscribe and disconnect remove the
/// entry, and the id recorded here is the one the SDK allocated.
/// </summary>
public sealed class SubscriptionRegistry
{
    private sealed class Entry
    {
        public int RequestId;
        public DateTime RequestedUtc;
        public string Note = "";
    }

    private readonly object _gate = new();
    private readonly Dictionary<string, Entry> _entries = new(StringComparer.OrdinalIgnoreCase);

    public void Set(string key, int requestId, string? note = null)
    {
        lock (_gate)
        {
            if (_entries.TryGetValue(key, out Entry? entry))
            {
                if (entry.RequestId != requestId)
                {
                    entry.RequestId = requestId;
                    entry.RequestedUtc = DateTime.UtcNow;
                }
                if (note != null) entry.Note = note;
            }
            else
            {
                _entries[key] = new Entry
                {
                    RequestId = requestId,
                    RequestedUtc = DateTime.UtcNow,
                    Note = note ?? "",
                };
            }
        }
    }

    public int GetRequestId(string key)
    {
        lock (_gate)
        {
            return _entries.TryGetValue(key, out Entry? entry) ? entry.RequestId : 0;
        }
    }

    public void Clear(string key)
    {
        lock (_gate)
        {
            _entries.Remove(key);
        }
    }

    public void ClearPrefix(string prefix)
    {
        lock (_gate)
        {
            var doomed = new List<string>();
            foreach (string key in _entries.Keys)
            {
                if (key.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) doomed.Add(key);
            }
            foreach (string key in doomed) _entries.Remove(key);
        }
    }

    public void ClearAll()
    {
        lock (_gate)
        {
            _entries.Clear();
        }
    }

    public SubscriptionState Describe(string key, StoreObservation obs)
        => DescribeCore(key, obs);

    public IReadOnlyList<SubscriptionState> DescribeAll(IEnumerable<(string Key, StoreObservation Obs)> probes)
    {
        var result = new List<SubscriptionState>();
        foreach ((string key, StoreObservation obs) in probes)
        {
            result.Add(DescribeCore(key, obs));
        }
        return result;
    }

    private SubscriptionState DescribeCore(string key, StoreObservation obs)
    {
        Entry? entry;
        lock (_gate)
        {
            _entries.TryGetValue(key, out entry);
        }

        string? last = obs.LastUpdateUtc is null ? null : $"{obs.LastUpdateUtc.Value:HH:mm:ss}Z";
        string items = obs.Items is null ? "" : $" ({obs.Items} cached)";

        if (entry is not null && entry.RequestId == 0 && !string.IsNullOrEmpty(entry.Note))
        {
            // Requested, but this wire revision allocated no id: acknowledgement
            // cannot be tracked, and saying "not subscribed" would be wrong.
            return new SubscriptionState(key, 0, SubscriptionPhase.Requested,
                entry.RequestedUtc, obs.LastUpdateUtc, obs.Items,
                $"{entry.Note}; requested at {entry.RequestedUtc:HH:mm:ss}Z" +
                (obs.HasData ? $", last event {last ?? "unknown"}{items}" : ", no data received yet"));
        }

        if (entry is null || entry.RequestId == 0)
        {
            string detail = obs.HasData
                ? $"not subscribed; data on hand is retained, last event {last ?? "unknown"}{items}"
                : "not subscribed";
            return new SubscriptionState(key, 0, SubscriptionPhase.NotSubscribed, null,
                obs.LastUpdateUtc, obs.Items, detail);
        }

        if (!obs.HasData)
        {
            return new SubscriptionState(key, entry.RequestId, SubscriptionPhase.Requested,
                entry.RequestedUtc, null, null,
                $"requested at {entry.RequestedUtc:HH:mm:ss}Z (id {entry.RequestId}); no data received yet — " +
                "this is a quiet feed, not a rejection and not an empty result");
        }

        return new SubscriptionState(key, entry.RequestId, SubscriptionPhase.Streaming,
            entry.RequestedUtc, obs.LastUpdateUtc, obs.Items,
            $"streaming (id {entry.RequestId}); last event {last ?? "unknown"}{items}");
    }
}
