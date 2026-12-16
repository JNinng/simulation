using System.Runtime.CompilerServices;
using System.Globalization;
using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Lifecycle;
using Gsr.Abstractions.Results;
using Gsr.Rules.Abstractions;
using Gsr.Rules.Runtime.Triggers;
using Gsr.Time.Contracts;

namespace Gsr.Rules.Runtime.Instances;

/// <summary>
/// Thread-safe authoritative store of persisted <see cref="RuleInstanceRecord"/> values keyed by
/// <see cref="StableId"/>. Records are copied on ingestion and exposed as immutable snapshots. Updates are
/// compare-and-update operations whose token is the complete current record (state, counters, time points,
/// schema-versioned payload bytes, and owned resource list), so stale or parallel updates fail with
/// <see cref="ErrorCode.ConcurrencyConflict"/> instead of overwriting newer state.
/// </summary>
public sealed class RuleInstanceStore : IRuleInstanceStore
{
    private readonly object _sync = new();
    private readonly Dictionary<StableId, RuleInstanceRecord> _instances = new();
    private readonly HashSet<StableId> _removedTombstones = new();

    /// <summary>Returns the immutable record stored for the identifier.</summary>
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public Result<RuleInstanceRecord> Get(StableId instanceId)
    {
        if (instanceId.IsEmpty)
        {
            return Result<RuleInstanceRecord>.Failure(new GsrError(
                ErrorCode.InvalidArgument,
                "Rule instance identifier is empty."));
        }

        lock (_sync)
        {
            if (_instances.TryGetValue(instanceId, out RuleInstanceRecord? instance))
            {
                return Result<RuleInstanceRecord>.Success(instance);
            }
        }

        return Result<RuleInstanceRecord>.Failure(new GsrError(
            ErrorCode.NotFound,
            "Rule instance is not registered.",
            FormatId(instanceId)));
    }

    /// <summary>
    /// Validates and adds a complete rule instance record. Duplicate identifiers, including identifiers removed
    /// from the store, fail with <see cref="ErrorCode.DuplicateIdentity"/>.
    /// </summary>
    public Result<Unit> Add(RuleInstanceRecord instance)
    {
        Result<Unit> validation = ValidateInstance(instance);
        if (!validation.IsSuccess)
        {
            return validation;
        }

        lock (_sync)
        {
            if (_instances.ContainsKey(instance.InstanceId))
            {
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.DuplicateIdentity,
                    "Rule instance identifier is already registered.",
                    FormatId(instance.InstanceId)));
            }

            if (_removedTombstones.Contains(instance.InstanceId))
            {
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.DuplicateIdentity,
                    "Rule instance identifier was previously removed and cannot be reused.",
                    FormatId(instance.InstanceId)));
            }

            _instances.Add(instance.InstanceId, instance);
        }

        return Result<Unit>.Success(Unit.Value);
    }

    /// <summary>
    /// Replaces the current record only when it exactly equals <paramref name="expected"/>. The updated record
    /// must pass structural validation, keep the instance identity unchanged, preserve owned resource ownership,
    /// and, when the state changes, follow an allowed transition from <see cref="RuleInstanceStateMachine"/>.
    /// Any failure leaves the stored record untouched.
    /// </summary>
    public Result<Unit> Update(RuleInstanceRecord expected, RuleInstanceRecord updated)
    {
        if (expected is null)
        {
            return Result<Unit>.Failure(new GsrError(
                ErrorCode.InvalidArgument,
                "Expected rule instance record is null."));
        }

        if (updated is null)
        {
            return Result<Unit>.Failure(new GsrError(
                ErrorCode.InvalidArgument,
                "Updated rule instance record is null."));
        }

        if (expected.InstanceId.IsEmpty)
        {
            return Result<Unit>.Failure(new GsrError(
                ErrorCode.ValidationFailed,
                "Expected rule instance identifier is empty."));
        }

        if (expected.InstanceId != updated.InstanceId)
        {
            return Result<Unit>.Failure(new GsrError(
                ErrorCode.ValidationFailed,
                "Rule instance identity is immutable.",
                $"Expected: {FormatId(expected.InstanceId)}; Updated: {FormatId(updated.InstanceId)}."));
        }

        Result<Unit> validation = ValidateInstance(updated);
        if (!validation.IsSuccess)
        {
            return validation;
        }

        return UpdateCore(expected, updated);
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    internal Result<Unit> UpdateValidated(RuleInstanceRecord expected, RuleInstanceRecord updated)
    {
        return UpdateCore(expected, updated);
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private Result<Unit> UpdateCore(RuleInstanceRecord expected, RuleInstanceRecord updated)
    {
        lock (_sync)
        {
            if (!_instances.TryGetValue(expected.InstanceId, out RuleInstanceRecord? current))
            {
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.NotFound,
                    "Rule instance is not registered.",
                    FormatId(expected.InstanceId)));
            }

            if (!ReferenceEquals(current, expected) && !current.Equals(expected))
            {
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.ConcurrencyConflict,
                    "Rule instance compare-and-update token does not match the current record.",
                    string.Create(
                        CultureInfo.InvariantCulture,
                        $"{FormatId(expected.InstanceId)} ExpectedState={expected.State}; " +
                        $"CurrentState={current.State}; ExpectedActivationCount={expected.ActivationCount}; " +
                        $"CurrentActivationCount={current.ActivationCount}.")));
            }

            if (current.State == updated.State)
            {
                if (current.State == RuleInstanceState.Removed)
                {
                    return Result<Unit>.Failure(new GsrError(
                        ErrorCode.InvalidState,
                        "Removed rule instance cannot be updated.",
                        FormatId(expected.InstanceId)));
                }
            }
            else
            {
                Result<RuleInstanceState> transition =
                    RuleInstanceStateMachine.Transition(current.State, updated.State);
                if (!transition.IsSuccess)
                {
                    return Result<Unit>.Failure(transition.Error);
                }
            }

            _instances[expected.InstanceId] = updated;
        }

        return Result<Unit>.Success(Unit.Value);
    }

    /// <summary>
    /// Removes an instance record idempotently. Removing an absent identifier succeeds without side effects;
    /// removing an existing identifier records a tombstone so the stable identity cannot be reused.
    /// </summary>
    public Result<Unit> Remove(StableId instanceId)
    {
        if (instanceId.IsEmpty)
        {
            return Result<Unit>.Failure(new GsrError(
                ErrorCode.InvalidArgument,
                "Rule instance identifier is empty."));
        }

        lock (_sync)
        {
            if (_instances.Remove(instanceId))
            {
                _removedTombstones.Add(instanceId);
            }
        }

        return Result<Unit>.Success(Unit.Value);
    }

    /// <summary>Returns all stored records in ascending <see cref="StableId"/> order as an immutable snapshot.</summary>
    public IReadOnlyList<RuleInstanceRecord> GetAll()
    {
        lock (_sync)
        {
            List<StableId> identifiers = new(_instances.Keys);
            identifiers.Sort(static (left, right) => left.CompareTo(right));
            RuleInstanceRecord[] records = new RuleInstanceRecord[identifiers.Count];
            for (int index = 0; index < identifiers.Count; index++)
            {
                records[index] = _instances[identifiers[index]];
            }

            return Array.AsReadOnly(records);
        }
    }

    /// <summary>
    /// Atomically moves a non-removed instance to <see cref="RuleInstanceState.Retiring"/> along a
    /// <see cref="RuleInstanceStateMachine"/>-valid path. Active and suspended instances pass through
    /// <see cref="RuleInstanceState.Completed"/> internally; every edge is validated before the record is replaced.
    /// </summary>
    internal Result<RuleInstanceRecord> TransitionToRetiring(StableId instanceId)
    {
        if (instanceId.IsEmpty)
        {
            return Result<RuleInstanceRecord>.Failure(new GsrError(
                ErrorCode.InvalidArgument,
                "Rule instance identifier is empty."));
        }

        lock (_sync)
        {
            if (!_instances.TryGetValue(instanceId, out RuleInstanceRecord? current))
            {
                return Result<RuleInstanceRecord>.Failure(new GsrError(
                    ErrorCode.NotFound,
                    "Rule instance is not registered.",
                    FormatId(instanceId)));
            }

            if (current.State == RuleInstanceState.Retiring)
            {
                return Result<RuleInstanceRecord>.Success(current);
            }

            if (current.State == RuleInstanceState.Removed)
            {
                return Result<RuleInstanceRecord>.Failure(new GsrError(
                    ErrorCode.InvalidState,
                    "Removed rule instance cannot enter Retiring.",
                    FormatId(instanceId)));
            }

            RuleInstanceState[] path = GetRetiringPath(current.State);
            if (path.Length == 0)
            {
                return Result<RuleInstanceRecord>.Failure(new GsrError(
                    ErrorCode.InvalidState,
                    "Rule instance state is not defined.",
                    string.Create(
                        CultureInfo.InvariantCulture,
                        $"{FormatId(instanceId)} State={(byte)current.State}.")));
            }

            RuleInstanceState previous = current.State;
            for (int index = 0; index < path.Length; index++)
            {
                Result<RuleInstanceState> transition =
                    RuleInstanceStateMachine.Transition(previous, path[index]);
                if (!transition.IsSuccess)
                {
                    return Result<RuleInstanceRecord>.Failure(transition.Error);
                }

                previous = path[index];
            }

            RuleInstanceRecord retrying = current with { State = RuleInstanceState.Retiring };
            _instances[instanceId] = retrying;
            return Result<RuleInstanceRecord>.Success(retrying);
        }
    }

    private static RuleInstanceState[] GetRetiringPath(RuleInstanceState state)
    {
        return state switch
        {
            RuleInstanceState.Created => new[]
            {
                RuleInstanceState.Installed,
                RuleInstanceState.Active,
                RuleInstanceState.Completed,
                RuleInstanceState.Retiring,
            },
            RuleInstanceState.Installed => new[]
            {
                RuleInstanceState.Active,
                RuleInstanceState.Completed,
                RuleInstanceState.Retiring,
            },
            RuleInstanceState.Active => new[]
            {
                RuleInstanceState.Completed,
                RuleInstanceState.Retiring,
            },
            RuleInstanceState.Suspended => new[]
            {
                RuleInstanceState.Completed,
                RuleInstanceState.Retiring,
            },
            RuleInstanceState.Completed or RuleInstanceState.Expired or RuleInstanceState.Faulted =>
                new[] { RuleInstanceState.Retiring },
            _ => Array.Empty<RuleInstanceState>(),
        };
    }

    private static Result<Unit> ValidateInstance(RuleInstanceRecord? instance)
    {
        Result<Unit> validation = RuleInstanceContractValidator.Validate(instance);
        if (!validation.IsSuccess)
        {
            return validation;
        }

        IReadOnlyList<OwnedResourceKey> resources = instance!.OwnedResources;
        for (int index = 0; index < resources.Count; index++)
        {
            OwnedResourceKey resource = resources[index];
            if (resource.OwnerInstanceId != instance.InstanceId)
            {
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.ValidationFailed,
                    "Owned resource owner must match the owning rule instance.",
                    string.Create(
                        CultureInfo.InvariantCulture,
                        $"InstanceId={instance.InstanceId.High}:{instance.InstanceId.Low}; " +
                        $"Owner={resource.OwnerInstanceId.High}:{resource.OwnerInstanceId.Low}; " +
                        $"ResourceKind={resource.ResourceKindId}.")));
            }
        }

        return Result<Unit>.Success(Unit.Value);
    }

    private static string FormatId(StableId instanceId)
    {
        return string.Create(
            CultureInfo.InvariantCulture,
            $"InstanceId={instanceId.High}:{instanceId.Low}.");
    }
}

/// <summary>
/// Strongly typed cleanup port invoked item by item by <see cref="RuleInstanceLifecycleService"/> for owned
/// resources that are not owned by the rule trigger index or timer service. Implementations must be idempotent
/// and dispatch by <see cref="OwnedResourceKey.ResourceKindId"/> to the owning domain service.
/// </summary>
public interface IRuleOwnedResourceCleaner
{
    /// <summary>Idempotently removes one owned resource identified by its stable key.</summary>
    Result<Unit> Remove(OwnedResourceKey key);
}

/// <summary>
/// Deterministic lifecycle commands for rule instances. Pause moves Active to Suspended and removes the instance
/// from trigger-index wakeups; Resume moves Suspended back to Active and restores its subscriptions; Revoke moves
/// an instance through Retiring to Removed while cleaning subscriptions, timers, and other owned resources in a
/// stable order. Repeated Revoke calls are idempotent, and a cleanup failure leaves the instance consistently
/// Retiring with only the remaining owned resource references.
/// </summary>
public sealed class RuleInstanceLifecycleService
{
    private readonly object _sync = new();
    private readonly RuleInstanceStore _store;
    private readonly TriggerIndex? _triggerIndex;
    private readonly IRuleOwnedResourceCleaner? _ownedResourceCleaner;
    private readonly ITimerService? _timerService;

    public RuleInstanceLifecycleService(
        RuleInstanceStore store,
        TriggerIndex? triggerIndex = null,
        IRuleOwnedResourceCleaner? ownedResourceCleaner = null,
        ITimerService? timerService = null)
    {
        ArgumentNullException.ThrowIfNull(store);
        _store = store;
        _triggerIndex = triggerIndex;
        _ownedResourceCleaner = ownedResourceCleaner;
        _timerService = timerService;
    }

    /// <summary>Transitions an Active instance to Suspended and suspends its trigger-index subscriptions.</summary>
    public Result<Unit> Pause(StableId instanceId)
    {
        if (instanceId.IsEmpty)
        {
            return Result<Unit>.Failure(new GsrError(
                ErrorCode.InvalidArgument,
                "Rule instance identifier is empty."));
        }

        lock (_sync)
        {
            Result<RuleInstanceRecord> get = _store.Get(instanceId);
            if (!get.IsSuccess)
            {
                return Result<Unit>.Failure(get.Error);
            }

            RuleInstanceRecord current = get.Value;
            Result<RuleInstanceState> transition =
                RuleInstanceStateMachine.Transition(current.State, RuleInstanceState.Suspended);
            if (!transition.IsSuccess)
            {
                return Result<Unit>.Failure(transition.Error);
            }

            RuleInstanceRecord suspended = current with { State = RuleInstanceState.Suspended };
            Result<Unit> update = _store.Update(current, suspended);
            if (!update.IsSuccess)
            {
                return update;
            }

            if (_triggerIndex is not null)
            {
                Result<Unit> indexResult = _triggerIndex.SuspendInstance(instanceId);
                if (!indexResult.IsSuccess)
                {
                    Result<Unit> rollback = _store.Update(suspended, current);
                    return rollback.IsSuccess
                        ? Result<Unit>.Failure(indexResult.Error)
                        : Result<Unit>.Failure(new GsrError(
                            ErrorCode.CoreInvariantViolation,
                            "Rule instance pause rollback failed after trigger index suspension failure.",
                            indexResult.Error.Message));
                }
            }

            return Result<Unit>.Success(Unit.Value);
        }
    }

    /// <summary>Transitions a Suspended instance to Active and restores its trigger-index subscriptions.</summary>
    public Result<Unit> Resume(StableId instanceId)
    {
        if (instanceId.IsEmpty)
        {
            return Result<Unit>.Failure(new GsrError(
                ErrorCode.InvalidArgument,
                "Rule instance identifier is empty."));
        }

        lock (_sync)
        {
            Result<RuleInstanceRecord> get = _store.Get(instanceId);
            if (!get.IsSuccess)
            {
                return Result<Unit>.Failure(get.Error);
            }

            RuleInstanceRecord current = get.Value;
            Result<RuleInstanceState> transition =
                RuleInstanceStateMachine.Transition(current.State, RuleInstanceState.Active);
            if (!transition.IsSuccess)
            {
                return Result<Unit>.Failure(transition.Error);
            }

            RuleInstanceRecord active = current with { State = RuleInstanceState.Active };
            Result<Unit> update = _store.Update(current, active);
            if (!update.IsSuccess)
            {
                return update;
            }

            if (_triggerIndex is not null)
            {
                Result<Unit> indexResult = _triggerIndex.ResumeInstance(instanceId);
                if (!indexResult.IsSuccess)
                {
                    Result<Unit> rollback = _store.Update(active, current);
                    return rollback.IsSuccess
                        ? Result<Unit>.Failure(indexResult.Error)
                        : Result<Unit>.Failure(new GsrError(
                            ErrorCode.CoreInvariantViolation,
                            "Rule instance resume rollback failed after trigger index resumption failure.",
                            indexResult.Error.Message));
                }
            }

            return Result<Unit>.Success(Unit.Value);
        }
    }

    /// <summary>
    /// Revokes an instance by moving it to Retiring, removing its trigger-index subscriptions, cleaning owned
    /// resources in stable order, and finally transitioning to Removed. Cleanup is idempotent; a failed cleanup
    /// keeps the Retiring state with the remaining owned resource references so it can be retried.
    /// </summary>
    public Result<Unit> Revoke(StableId instanceId)
    {
        if (instanceId.IsEmpty)
        {
            return Result<Unit>.Failure(new GsrError(
                ErrorCode.InvalidArgument,
                "Rule instance identifier is empty."));
        }

        lock (_sync)
        {
            Result<RuleInstanceRecord> get = _store.Get(instanceId);
            if (!get.IsSuccess)
            {
                return Result<Unit>.Failure(get.Error);
            }

            RuleInstanceRecord current = get.Value;
            if (current.State == RuleInstanceState.Removed)
            {
                Result<Unit> indexResult = RemoveFromIndex(instanceId);
                if (!indexResult.IsSuccess)
                {
                    return indexResult;
                }

                if (current.OwnedResources.Count > 0)
                {
                    return Result<Unit>.Failure(new GsrError(
                        ErrorCode.InvalidState,
                        "Removed rule instance still references owned resources.",
                        FormatInstance(instanceId)));
                }

                return Result<Unit>.Success(Unit.Value);
            }

            Result<RuleInstanceRecord> retryingResult = _store.TransitionToRetiring(instanceId);
            if (!retryingResult.IsSuccess)
            {
                return Result<Unit>.Failure(retryingResult.Error);
            }

            current = retryingResult.Value;
            Result<Unit> removeIndexResult = RemoveFromIndex(instanceId);
            if (!removeIndexResult.IsSuccess)
            {
                return removeIndexResult;
            }

            OwnedResourceKey[] orderedResources = SortOwnedResources(current.OwnedResources);
            if (_triggerIndex is not null)
            {
                orderedResources = ExcludeSubscriptionResources(orderedResources);
            }

            for (int index = 0; index < orderedResources.Length; index++)
            {
                OwnedResourceKey resource = orderedResources[index];
                Result<Unit> cleanupResult = CleanupOwnedResource(resource);
                if (!cleanupResult.IsSuccess)
                {
                    OwnedResourceKey[] remaining = new OwnedResourceKey[orderedResources.Length - index];
                    Array.Copy(orderedResources, index, remaining, 0, remaining.Length);
                    RuleInstanceRecord updated = current with
                    {
                        OwnedResources = Array.AsReadOnly(remaining),
                    };
                    Result<Unit> persist = _store.Update(current, updated);
                    if (!persist.IsSuccess)
                    {
                        return Result<Unit>.Failure(persist.Error);
                    }

                    return Result<Unit>.Failure(cleanupResult.Error);
                }
            }

            RuleInstanceRecord removed = current with
            {
                State = RuleInstanceState.Removed,
                OwnedResources = Array.AsReadOnly(Array.Empty<OwnedResourceKey>()),
            };
            return _store.Update(current, removed);
        }
    }

    private Result<Unit> CleanupOwnedResource(OwnedResourceKey resource)
    {
        if (string.Equals(
                resource.ResourceKindId,
                RuleOwnedResourceKeys.SubscriptionResourceKindId,
                StringComparison.Ordinal))
        {
            if (_triggerIndex is not null)
            {
                return Result<Unit>.Success(Unit.Value);
            }

            if (_ownedResourceCleaner is not null)
            {
                return _ownedResourceCleaner.Remove(resource);
            }

            return MissingCleaner(resource);
        }

        if (string.Equals(
                resource.ResourceKindId,
                RuleOwnedResourceKeys.TimerResourceKindId,
                StringComparison.Ordinal))
        {
            if (_timerService is not null)
            {
                if (resource.ResourceId.IsEmpty)
                {
                    return Result<Unit>.Failure(new GsrError(
                        ErrorCode.ValidationFailed,
                        "Owned timer resource identifier is empty.",
                        $"ResourceKind={resource.ResourceKindId}."));
                }

                return _timerService.Cancel(new TimerId(resource.ResourceId));
            }

            if (_ownedResourceCleaner is not null)
            {
                return _ownedResourceCleaner.Remove(resource);
            }

            return MissingCleaner(resource);
        }

        if (_ownedResourceCleaner is null)
        {
            return MissingCleaner(resource);
        }

        return _ownedResourceCleaner.Remove(resource);
    }

    private Result<Unit> RemoveFromIndex(StableId instanceId)
    {
        return _triggerIndex is null
            ? Result<Unit>.Success(Unit.Value)
            : _triggerIndex.RemoveInstance(instanceId);
    }

    private static OwnedResourceKey[] SortOwnedResources(IReadOnlyList<OwnedResourceKey> resources)
    {
        OwnedResourceKey[] ordered = new OwnedResourceKey[resources.Count];
        for (int index = 0; index < resources.Count; index++)
        {
            ordered[index] = resources[index];
        }

        Array.Sort(ordered, CompareOwnedResources);
        return ordered;
    }

    private static OwnedResourceKey[] ExcludeSubscriptionResources(OwnedResourceKey[] ordered)
    {
        List<OwnedResourceKey> filtered = new(ordered.Length);
        for (int index = 0; index < ordered.Length; index++)
        {
            if (!string.Equals(
                    ordered[index].ResourceKindId,
                    RuleOwnedResourceKeys.SubscriptionResourceKindId,
                    StringComparison.Ordinal))
            {
                filtered.Add(ordered[index]);
            }
        }

        return filtered.ToArray();
    }

    private static int CompareOwnedResources(OwnedResourceKey left, OwnedResourceKey right)
    {
        int kindComparison = string.CompareOrdinal(left.ResourceKindId, right.ResourceKindId);
        if (kindComparison != 0)
        {
            return kindComparison;
        }

        int resourceComparison = left.ResourceId.CompareTo(right.ResourceId);
        return resourceComparison != 0
            ? resourceComparison
            : left.OwnerInstanceId.CompareTo(right.OwnerInstanceId);
    }

    private static Result<Unit> MissingCleaner(OwnedResourceKey resource)
    {
        return Result<Unit>.Failure(new GsrError(
            ErrorCode.ValidationFailed,
            "No owned resource cleaner is registered for the resource kind.",
            $"ResourceKind={resource.ResourceKindId}."));
    }

    private static string FormatInstance(StableId instanceId)
    {
        return string.Create(
            CultureInfo.InvariantCulture,
            $"InstanceId={instanceId.High}:{instanceId.Low}.");
    }
}
