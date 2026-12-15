using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Messages;
using Gsr.Time.Contracts;

namespace Gsr.Time.Runtime;

/// <summary>
/// Deterministic single-level timer queue. Timers are partitioned by time domain and each domain is ordered by the
/// stable tuple <c>(DueUnits, Sequence, TimerId)</c>. This is the temporary simple implementation allowed by the
/// roadmap; it can be replaced by hierarchical timing wheels while preserving <see cref="ITimerService"/> and
/// <see cref="TimerRecord"/> semantics.
/// </summary>
internal sealed class TimerQueue
{
    private readonly SortedDictionary<TimeDomainId, SortedSet<TimerRecord>> _byDomain = new();
    private readonly Dictionary<TimerId, TimerRecord> _byId = new();

    public int Count => _byId.Count;

    public bool TryAdd(TimerRecord timer)
    {
        if (_byId.ContainsKey(timer.Id))
        {
            return false;
        }

        if (!_byDomain.TryGetValue(timer.Domain, out SortedSet<TimerRecord>? entries))
        {
            entries = new SortedSet<TimerRecord>(EntryComparer.Instance);
            _byDomain.Add(timer.Domain, entries);
        }

        if (!entries.Add(timer))
        {
            return false;
        }

        _byId.Add(timer.Id, timer);
        return true;
    }

    public bool TryRemove(TimerId id, out TimerRecord? removed)
    {
        if (!_byId.Remove(id, out TimerRecord? timer))
        {
            removed = null;
            return false;
        }

        SortedSet<TimerRecord> entries = _byDomain[timer.Domain];
        if (!entries.Remove(timer))
        {
            throw new InvalidOperationException("Timer queue domain index invariant is violated.");
        }

        if (entries.Count == 0)
        {
            _byDomain.Remove(timer.Domain);
        }

        removed = timer;
        return true;
    }

    /// <summary>
    /// Removes the first timer in <paramref name="domain"/> whose due units are at or before
    /// <paramref name="nowUnits"/> and which is not withheld by a paused owner. Timers belonging to other domains
    /// or withheld timers are never selected. The caller must re-add the returned timer if it remains scheduled.
    /// </summary>
    public bool TryTakeNextDue(
        TimeDomainId domain,
        long nowUnits,
        IReadOnlySet<ObjectRef> pausedOwners,
        out TimerRecord? timer)
    {
        timer = null;
        if (string.IsNullOrWhiteSpace(domain.Value) ||
            !_byDomain.TryGetValue(domain, out SortedSet<TimerRecord>? entries))
        {
            return false;
        }

        TimerRecord? selected = null;
        foreach (TimerRecord candidate in entries)
        {
            if (candidate.DueUnits > nowUnits)
            {
                break;
            }

            if (candidate.PauseWithOwner &&
                candidate.Owner is ObjectRef owner &&
                pausedOwners.Contains(owner))
            {
                continue;
            }

            selected = candidate;
            break;
        }

        if (selected is null)
        {
            return false;
        }

        if (!entries.Remove(selected) || !_byId.Remove(selected.Id))
        {
            throw new InvalidOperationException("Timer queue active index invariant is violated.");
        }

        if (entries.Count == 0)
        {
            _byDomain.Remove(domain);
        }

        timer = selected;
        return true;
    }

    /// <summary>
    /// Returns all active timers in deterministic order: domain (ordinal), then <c>(DueUnits, Sequence, TimerId)</c>.
    /// The returned list is owned by the caller, but records share payload storage with the queue; callers that
    /// expose the list outside the service must copy payloads.
    /// </summary>
    public IReadOnlyList<TimerRecord> GetOrdered()
    {
        List<TimerRecord> result = new(_byId.Count);
        foreach (SortedSet<TimerRecord> entries in _byDomain.Values)
        {
            foreach (TimerRecord timer in entries)
            {
                result.Add(timer);
            }
        }

        return result;
    }

    private sealed class EntryComparer : IComparer<TimerRecord>
    {
        public static EntryComparer Instance { get; } = new();

        public int Compare(TimerRecord? x, TimerRecord? y)
        {
            if (ReferenceEquals(x, y))
            {
                return 0;
            }

            if (x is null)
            {
                return -1;
            }

            if (y is null)
            {
                return 1;
            }

            int comparison = x.DueUnits.CompareTo(y.DueUnits);
            if (comparison != 0)
            {
                return comparison;
            }

            comparison = x.Sequence.CompareTo(y.Sequence);
            return comparison != 0 ? comparison : x.Id.CompareTo(y.Id);
        }
    }
}
