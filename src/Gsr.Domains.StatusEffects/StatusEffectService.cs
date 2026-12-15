using System.Globalization;
using System.Text;
using Gsr.Abstractions.Commands;
using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Lifecycle;
using Gsr.Abstractions.Messages;
using Gsr.Abstractions.Results;
using Gsr.Domains.StatusEffects.Contracts;

namespace Gsr.Domains.StatusEffects.Runtime;

/// <summary>
/// Deterministic, thread-safe status effect lifecycle service implementing API-DOMAIN-008 and
/// <see cref="IStatusEffectEventSource"/>. A single logical committer lock serializes all operations.
/// <para>
/// Apply validates request/definition/time/immunity, resolves the deterministic stacking policy, invokes the effect
/// kind handler through an <see cref="IEffectResourceInstallTransaction"/>, and commits the effect instance mutation
/// together with all staged resources through an injected <see cref="IEffectTransactionCommitPort"/>. Stage never
/// mutates authoritative state; Prepare failure rolls back all staged intentions; commit failure restores the
/// previous effect state and compensates resources, while unrecoverable compensation failure records a WorldFaulted
/// diagnostic and rejects subsequent mutations with <see cref="ErrorCode.CoreInvariantViolation"/>.
/// </para>
/// <para>
/// Stacking semantics (one active instance per target and effect kind unless a Replace* policy is full):
/// <see cref="EffectStackPolicy.Stack"/> increments StackCount up to MaximumStacks and refreshes ExpiresAt; at the
/// cap it refreshes without incrementing. <see cref="EffectStackPolicy.RefreshDuration"/> refreshes ExpiresAt without
/// changing StackCount. <see cref="EffectStackPolicy.ReplaceWeakest"/> and
/// <see cref="EffectStackPolicy.ReplaceOldest"/> allow up to MaximumStacks concurrent active instances and replace
/// one existing instance when full; weakness is fewer stacks, then lower Version, then earlier AppliedAt, then
/// EffectInstanceId, while oldest is earlier AppliedAt, then lower Version, then EffectInstanceId. Replacement
/// transitions the removed instance to Retiring in the same commit then cleans its owned resources in canonical
/// resource-kind order. <see cref="EffectStackPolicy.Ignore"/> returns an existing active instance without mutating
/// state, resources, idempotency, or events. <see cref="EffectStackPolicy.MergePayload"/> increments StackCount up
/// to MaximumStacks, refreshes ExpiresAt, and merges the existing payload with the incoming payload using the
/// handler's <see cref="IEffectPayloadMergeHandler"/> when implemented or byte concatenation
/// (existing followed by incoming) otherwise.
/// </para>
/// <para>
/// Removal follows Active/RepairRequired -> Retiring -> canonical owned-resource cleanup -> Removed. Cleanup uses
/// only <see cref="IEffectResourceCleanup"/>; any failure retains the instance in RepairRequired with the remaining
/// owned resource keys so retries continue from the failed resource. Events are buffered only after successful state
/// commit/removal and returned through <see cref="DrainCommittedEvents"/>; nothing is published directly.
/// </para>
/// </summary>
public sealed class StatusEffectService : IStatusEffectService, IStatusEffectEventSource
{
    private const string InstanceDerivationNamespace = "gsr.status-effect.instance";
    private const string EffectStateParticipantId = "gsr.status-effect.effect-state";
    private const string EffectResourcesParticipantId = "gsr.status-effect.resources";

    private readonly object _sync = new();
    private readonly IStatusEffectDefinitionProvider _definitions;
    private readonly IStatusEffectHandlerRegistry _handlers;
    private readonly IEffectResourceInstaller _installer;
    private readonly IEffectResourceCleanup _cleanup;
    private readonly IEffectTransactionCommitPort _commitPort;
    private readonly IEffectTimeProvider _timeProvider;
    private readonly IEffectImmunityPolicy? _immunityPolicy;
    private readonly List<EffectApplied> _committedApplied = new();
    private readonly List<EffectRemoved> _committedRemoved = new();
    private ServiceState _state = ServiceState.CreateEmpty();
    private EffectFaultDiagnostic? _fault;

    public StatusEffectService(
        IStatusEffectDefinitionProvider definitions,
        IStatusEffectHandlerRegistry handlers,
        IEffectResourceInstaller installer,
        IEffectResourceCleanup cleanup,
        IEffectTransactionCommitPort? commitPort,
        IEffectTimeProvider timeProvider,
        IEffectImmunityPolicy? immunityPolicy = null)
    {
        ArgumentNullException.ThrowIfNull(definitions);
        ArgumentNullException.ThrowIfNull(handlers);
        ArgumentNullException.ThrowIfNull(installer);
        ArgumentNullException.ThrowIfNull(cleanup);
        ArgumentNullException.ThrowIfNull(timeProvider);
        _definitions = definitions;
        _handlers = handlers;
        _installer = installer;
        _cleanup = cleanup;
        _commitPort = commitPort ?? new EffectTransactionCommitPort();
        _timeProvider = timeProvider;
        _immunityPolicy = immunityPolicy;
    }

    /// <summary>Last transaction/commit diagnostic recorded by this service, if any.</summary>
    public EffectFaultDiagnostic? FaultDiagnostic
    {
        get
        {
            lock (_sync)
            {
                return _fault;
            }
        }
    }

    /// <summary>True when a World Fault has been recorded; further mutations fail with CoreInvariantViolation.</summary>
    public bool IsWorldFaulted
    {
        get
        {
            lock (_sync)
            {
                return IsWorldFaultedLocked();
            }
        }
    }

    public Result<StatusEffectInstance> Apply(in ApplyStatusEffectRequest request)
    {
        if (request is null)
        {
            return Result<StatusEffectInstance>.Failure(new GsrError(
                ErrorCode.InvalidArgument,
                "Apply status effect request is null."));
        }

        lock (_sync)
        {
            if (IsWorldFaultedLocked())
            {
                return Result<StatusEffectInstance>.Failure(WorldFaultedError());
            }

            return ApplyLocked(request);
        }
    }

    public Result<Unit> Remove(EffectInstanceId effectId, string reason)
    {
        lock (_sync)
        {
            if (IsWorldFaultedLocked())
            {
                return Result<Unit>.Failure(WorldFaultedError());
            }

            if (effectId.Value.IsEmpty)
            {
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.InvalidArgument,
                    "Effect instance identifier is empty."));
            }

            if (reason is null)
            {
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.InvalidArgument,
                    "Effect removal reason is null."));
            }

            if (string.IsNullOrWhiteSpace(reason))
            {
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.ValidationFailed,
                    "Effect removal reason is empty."));
            }

            if (!_state.Instances.TryGetValue(effectId, out StatusEffectInstance? instance))
            {
                return Result<Unit>.Success(Unit.Value);
            }

            if (instance.State == EffectInstanceState.Removed)
            {
                if (instance.OwnedResources.Count != 0)
                {
                    return Result<Unit>.Failure(new GsrError(
                        ErrorCode.CoreInvariantViolation,
                        "Removed status effect instance still references owned resources.",
                        FormatInstanceId(effectId)));
                }

                return Result<Unit>.Success(Unit.Value);
            }

            Result<TimePoint> nowResult = GetNowLocked();
            if (!nowResult.IsSuccess)
            {
                return Result<Unit>.Failure(nowResult.Error);
            }

            TimePoint now = nowResult.Value;
            if (instance.AppliedAt.Domain != now.Domain)
            {
                return Result<Unit>.Failure(CrossDomainError(effectId, instance.AppliedAt.Domain, now.Domain));
            }

            Result<Unit> timeResult = EnsureTimeNotRolledBackLocked(now);
            if (!timeResult.IsSuccess)
            {
                return Result<Unit>.Failure(timeResult.Error);
            }

            return RemoveInstanceLocked(effectId, reason, now, updateWatermark: true);
        }
    }

    public Result<int> Dispel(ObjectRef target, IReadOnlyList<string> matchingTags, int maximumCount)
    {
        lock (_sync)
        {
            if (IsWorldFaultedLocked())
            {
                return Result<int>.Failure(WorldFaultedError());
            }

            if (!StatusEffectValidation.IsValidObjectRef(target))
            {
                return Result<int>.Failure(new GsrError(
                    ErrorCode.ValidationFailed,
                    "Dispel target reference is invalid."));
            }

            if (matchingTags is null)
            {
                return Result<int>.Failure(new GsrError(
                    ErrorCode.InvalidArgument,
                    "Dispel matching tag list is null."));
            }

            if (maximumCount <= 0)
            {
                return Result<int>.Failure(new GsrError(
                    ErrorCode.InvalidArgument,
                    "Dispel maximum count must be positive.",
                    string.Create(CultureInfo.InvariantCulture, $"MaximumCount={maximumCount}.")));
            }

            Result<IReadOnlyList<string>> tagsResult =
                StatusEffectValidation.NormalizeTags(matchingTags, "matching tags");
            if (!tagsResult.IsSuccess)
            {
                return Result<int>.Failure(tagsResult.Error);
            }

            IReadOnlyList<string> normalizedTags = tagsResult.Value;
            if (normalizedTags.Count == 0)
            {
                return Result<int>.Success(0);
            }

            List<ResolvedActive> matches = new();
            foreach (StatusEffectInstance instance in _state.Instances.Values)
            {
                if (instance.Target != target || instance.State != EffectInstanceState.Active)
                {
                    continue;
                }

                Result<StatusEffectDefinition> definitionResult = ResolveDefinitionLocked(instance.Definition);
                if (!definitionResult.IsSuccess)
                {
                    return Result<int>.Failure(definitionResult.Error);
                }

                if (!ContainsAny(definitionResult.Value.DispelTags, normalizedTags))
                {
                    continue;
                }

                matches.Add(new ResolvedActive(instance, definitionResult.Value));
            }

            if (matches.Count == 0)
            {
                return Result<int>.Success(0);
            }

            matches.Sort(CompareResolvedActive);
            int take = Math.Min(maximumCount, matches.Count);
            Result<TimePoint> nowResult = GetNowLocked();
            if (!nowResult.IsSuccess)
            {
                return Result<int>.Failure(nowResult.Error);
            }

            TimePoint now = nowResult.Value;
            for (int index = 0; index < take; index++)
            {
                StatusEffectInstance selected = matches[index].Instance;
                if (selected.AppliedAt.Domain != now.Domain)
                {
                    return Result<int>.Failure(
                        CrossDomainError(selected.Id, selected.AppliedAt.Domain, now.Domain));
                }
            }

            Result<Unit> timeResult = EnsureTimeNotRolledBackLocked(now);
            if (!timeResult.IsSuccess)
            {
                return Result<int>.Failure(timeResult.Error);
            }

            int removedCount = 0;
            for (int index = 0; index < take; index++)
            {
                EffectInstanceId effectId = matches[index].Instance.Id;
                Result<Unit> removeResult = RemoveInstanceLocked(effectId, "dispel", now, updateWatermark: true);
                if (!removeResult.IsSuccess)
                {
                    return Result<int>.Failure(WithRemovalDiagnostic(
                        removeResult.Error,
                        "dispel",
                        removedCount,
                        effectId));
                }

                removedCount++;
            }

            return Result<int>.Success(removedCount);
        }
    }

    public Result<int> ExpireDue(TimeDomainId domain, long nowUnits, int maximumCount)
    {
        lock (_sync)
        {
            if (IsWorldFaultedLocked())
            {
                return Result<int>.Failure(WorldFaultedError());
            }

            if (!StatusEffectValidation.IsValidDomainId(domain))
            {
                return Result<int>.Failure(new GsrError(
                    ErrorCode.ValidationFailed,
                    "ExpireDue time domain identifier is invalid.",
                    $"Domain='{domain.Value}'."));
            }

            if (nowUnits < 0)
            {
                return Result<int>.Failure(new GsrError(
                    ErrorCode.ValidationFailed,
                    "ExpireDue time units must be non-negative.",
                    string.Create(CultureInfo.InvariantCulture, $"NowUnits={nowUnits}.")));
            }

            if (maximumCount <= 0)
            {
                return Result<int>.Failure(new GsrError(
                    ErrorCode.InvalidArgument,
                    "ExpireDue maximum count must be positive.",
                    string.Create(CultureInfo.InvariantCulture, $"MaximumCount={maximumCount}.")));
            }

            if (_state.Watermarks.TryGetValue(domain, out long watermark) && nowUnits < watermark)
            {
                return Result<int>.Failure(new GsrError(
                    ErrorCode.DomainRejected,
                    "ExprDue time moved backwards for the time domain.",
                    string.Create(
                        CultureInfo.InvariantCulture,
                        $"Domain='{domain.Value}'; LastUnits={watermark}; NowUnits={nowUnits}.")));
            }

            List<StatusEffectInstance> due = new();
            foreach (StatusEffectInstance instance in _state.Instances.Values)
            {
                if (instance.State != EffectInstanceState.Active ||
                    instance.ExpiresAt is not { } expiresAt ||
                    expiresAt.Domain != domain ||
                    expiresAt.Units > nowUnits)
                {
                    continue;
                }

                due.Add(instance);
            }

            if (due.Count == 0)
            {
                if (nowUnits > (_state.Watermarks.TryGetValue(domain, out long existingWatermark)
                        ? existingWatermark
                        : -1))
                {
                    _state.Watermarks[domain] = nowUnits;
                }

                return Result<int>.Success(0);
            }

            due.Sort(CompareByExpiryThenId);
            int take = Math.Min(maximumCount, due.Count);
            TimePoint now = new(domain, nowUnits);
            for (int index = 0; index < take; index++)
            {
                StatusEffectInstance selected = due[index];
                if (selected.AppliedAt.Domain != domain)
                {
                    return Result<int>.Failure(new GsrError(
                        ErrorCode.CoreInvariantViolation,
                        "Active status effect expiry domain does not match its application domain.",
                        FormatInstanceId(selected.Id)));
                }
            }

            int removedCount = 0;
            for (int index = 0; index < take; index++)
            {
                EffectInstanceId effectId = due[index].Id;
                Result<Unit> removeResult = RemoveInstanceLocked(effectId, "expired", now, updateWatermark: true);
                if (!removeResult.IsSuccess)
                {
                    return Result<int>.Failure(WithRemovalDiagnostic(
                        removeResult.Error,
                        "expired",
                        removedCount,
                        effectId));
                }

                removedCount++;
            }

            return Result<int>.Success(removedCount);
        }
    }

    public Result<StatusEffectInstance> Get(EffectInstanceId effectId)
    {
        lock (_sync)
        {
            if (effectId.Value.IsEmpty)
            {
                return Result<StatusEffectInstance>.Failure(new GsrError(
                    ErrorCode.InvalidArgument,
                    "Effect instance identifier is empty."));
            }

            if (_state.Instances.TryGetValue(effectId, out StatusEffectInstance? instance))
            {
                return Result<StatusEffectInstance>.Success(CopyInstance(instance));
            }

            return Result<StatusEffectInstance>.Failure(new GsrError(
                ErrorCode.NotFound,
                "Status effect instance was not found.",
                FormatInstanceId(effectId)));
        }
    }

    public StatusEffectCommittedEvents DrainCommittedEvents()
    {
        lock (_sync)
        {
            EffectApplied[] applied = _committedApplied.ToArray();
            EffectRemoved[] removed = _committedRemoved.ToArray();
            _committedApplied.Clear();
            _committedRemoved.Clear();
            return new StatusEffectCommittedEvents(
                Array.AsReadOnly(applied),
                Array.AsReadOnly(removed));
        }
    }

    /// <summary>Exports a deeply copied, deterministically ordered snapshot DTO including registered definitions,
    /// all instances (including RepairRequired remaining resources and Removed tombstones), idempotency records,
    /// next instance ordinal, and time watermarks.</summary>
    public StatusEffectSnapshot ExportSnapshot()
    {
        lock (_sync)
        {
            List<StatusEffectDefinition> definitions = new();
            IReadOnlyList<StatusEffectDefinition> providerDefinitions = _definitions.Enumerate();
            if (providerDefinitions is null)
            {
                throw new InvalidOperationException("Status effect definition provider returned a null enumeration.");
            }

            for (int index = 0; index < providerDefinitions.Count; index++)
            {
                StatusEffectDefinition? raw = providerDefinitions[index];
                Result<StatusEffectDefinition> canonical =
                    StatusEffectValidation.CanonicalizeDefinition(raw);
                if (!canonical.IsSuccess)
                {
                    throw new InvalidOperationException(
                        $"Status effect definition provider returned an invalid definition: {canonical.Error.Message}");
                }

                definitions.Add(StatusEffectValidation.CopyDefinition(canonical.Value));
            }

            definitions.Sort(static (left, right) =>
                StatusEffectValidation.CompareDefinitionRefs(left.Definition, right.Definition));

            List<StatusEffectInstance> instances = new(_state.Instances.Count);
            List<EffectInstanceId> instanceIds = new(_state.Instances.Keys);
            instanceIds.Sort(static (left, right) => left.Value.CompareTo(right.Value));
            for (int index = 0; index < instanceIds.Count; index++)
            {
                instances.Add(CopyInstance(_state.Instances[instanceIds[index]]));
            }

            List<EffectInstanceId> tombstones = new();
            foreach (StableId tombstone in _state.RemovedTombstones)
            {
                EffectInstanceId id = new(tombstone);
                if (!_state.Instances.TryGetValue(id, out StatusEffectInstance? removed) ||
                    removed.State != EffectInstanceState.Removed)
                {
                    throw new InvalidOperationException(
                        "Status effect removed tombstone does not match a Removed instance.");
                }

                tombstones.Add(id);
            }

            tombstones.Sort(static (left, right) => left.Value.CompareTo(right.Value));

            List<StatusEffectIdempotencySnapshot> idempotency = new(_state.Idempotency.Count);
            List<string> idempotencyKeys = new(_state.Idempotency.Keys);
            idempotencyKeys.Sort(StringComparer.Ordinal);
            for (int index = 0; index < idempotencyKeys.Count; index++)
            {
                ApplyIdempotencyEntry entry = _state.Idempotency[idempotencyKeys[index]];
                idempotency.Add(new StatusEffectIdempotencySnapshot(
                    entry.Key,
                    entry.Definition,
                    entry.Source,
                    entry.Target,
                    StatusEffectValidation.CopyPayload(entry.Payload),
                    entry.Causality,
                    CopyInstance(entry.Result)));
            }

            List<StatusEffectTimeWatermark> watermarks = new(_state.Watermarks.Count);
            foreach (KeyValuePair<TimeDomainId, long> pair in _state.Watermarks)
            {
                watermarks.Add(new StatusEffectTimeWatermark(pair.Key, pair.Value));
            }

            watermarks.Sort(static (left, right) => left.Domain.CompareTo(right.Domain));
            return new StatusEffectSnapshot(
                StatusEffectSnapshotSchema.ServiceSchema,
                StatusEffectSnapshotSchema.ServiceSchemaVersion,
                _state.NextInstanceOrdinal,
                Array.AsReadOnly(definitions.ToArray()),
                Array.AsReadOnly(instances.ToArray()),
                Array.AsReadOnly(tombstones.ToArray()),
                Array.AsReadOnly(idempotency.ToArray()),
                Array.AsReadOnly(watermarks.ToArray()));
        }
    }

    /// <summary>
    /// Validates a snapshot completely before replacing in-memory state; any schema, definition, duplicate, or
    /// structural corruption returns an explicit failure while leaving current state and diagnostics untouched.
    /// </summary>
    public Result<Unit> RestoreSnapshot(StatusEffectSnapshot? snapshot)
    {
        lock (_sync)
        {
            Result<ServiceState> restored = BuildRestoredStateLocked(snapshot);
            if (!restored.IsSuccess)
            {
                return Result<Unit>.Failure(restored.Error);
            }

            _state = restored.Value;
            _fault = null;
            return Result<Unit>.Success(Unit.Value);
        }
    }

    private Result<StatusEffectInstance> ApplyLocked(ApplyStatusEffectRequest request)
    {
        Result<Unit> requestResult = ValidateApplyRequest(request);
        if (!requestResult.IsSuccess)
        {
            return Result<StatusEffectInstance>.Failure(requestResult.Error);
        }

        if (_state.Idempotency.TryGetValue(request.IdempotencyKey.Value, out ApplyIdempotencyEntry? entry))
        {
            if (entry.MatchesRequest(request))
            {
                return Result<StatusEffectInstance>.Success(CopyInstance(entry.Result));
            }

            return Result<StatusEffectInstance>.Failure(new GsrError(
                ErrorCode.DuplicateIdentity,
                "Idempotency key was already used for a different status effect application.",
                $"IdempotencyKey='{request.IdempotencyKey.Value}'; {FormatDefinitionRef(request.Definition)}"));
        }

        Result<StatusEffectDefinition> definitionResult = ResolveDefinitionLocked(request.Definition);
        if (!definitionResult.IsSuccess)
        {
            return Result<StatusEffectInstance>.Failure(definitionResult.Error);
        }

        StatusEffectDefinition definition = definitionResult.Value;
        Result<IStatusEffectHandler> handlerResult = _handlers.Get(definition.EffectKindId);
        if (!handlerResult.IsSuccess)
        {
            return Result<StatusEffectInstance>.Failure(handlerResult.Error);
        }

        IStatusEffectHandler handler = handlerResult.Value;
        Result<TimePoint> nowResult = GetNowLocked();
        if (!nowResult.IsSuccess)
        {
            return Result<StatusEffectInstance>.Failure(nowResult.Error);
        }

        TimePoint now = nowResult.Value;
        if (definition.Duration.HasValue && definition.Duration.Value.Domain != now.Domain)
        {
            return Result<StatusEffectInstance>.Failure(new GsrError(
                ErrorCode.ValidationFailed,
                "Status effect definition duration domain does not match the current time domain.",
                $"NowDomain='{now.Domain.Value}'; DurationDomain='{definition.Duration.Value.Domain.Value}'."));
        }

        Result<Unit> timeResult = EnsureTimeNotRolledBackLocked(now);
        if (!timeResult.IsSuccess)
        {
            return Result<StatusEffectInstance>.Failure(timeResult.Error);
        }

        Result<List<ResolvedActive>> activeResult = GetActiveInstancesLocked(request.Target);
        if (!activeResult.IsSuccess)
        {
            return Result<StatusEffectInstance>.Failure(activeResult.Error);
        }

        List<ResolvedActive> activeOnTarget = activeResult.Value;
        List<ResolvedActive> sameKind = new();
        for (int index = 0; index < activeOnTarget.Count; index++)
        {
            if (string.Equals(
                    activeOnTarget[index].Definition.EffectKindId,
                    definition.EffectKindId,
                    StringComparison.Ordinal))
            {
                sameKind.Add(activeOnTarget[index]);
            }
        }

        for (int index = 0; index < sameKind.Count; index++)
        {
            StatusEffectInstance existing = sameKind[index].Instance;
            if (existing.AppliedAt.Domain != now.Domain)
            {
                return Result<StatusEffectInstance>.Failure(
                    CrossDomainError(existing.Id, existing.AppliedAt.Domain, now.Domain));
            }
        }

        Result<Unit> immunityResult = CheckImmunityLocked(request, definition, activeOnTarget);
        if (!immunityResult.IsSuccess)
        {
            return Result<StatusEffectInstance>.Failure(immunityResult.Error);
        }

        switch (definition.StackPolicy)
        {
            case EffectStackPolicy.Ignore:
                if (sameKind.Count > 1)
                {
                    return Result<StatusEffectInstance>.Failure(SingleInstanceInvariantError(request.Target, definition));
                }

                if (sameKind.Count == 1)
                {
                    return Result<StatusEffectInstance>.Success(CopyInstance(sameKind[0].Instance));
                }

                return ApplyNewInstanceLocked(request, definition, handler, now, replaced: null);

            case EffectStackPolicy.Stack:
            case EffectStackPolicy.RefreshDuration:
            case EffectStackPolicy.MergePayload:
                if (sameKind.Count > 1)
                {
                    return Result<StatusEffectInstance>.Failure(SingleInstanceInvariantError(request.Target, definition));
                }

                if (sameKind.Count == 1)
                {
                    return ApplyUpdatedInstanceLocked(request, definition, handler, now, sameKind[0]);
                }

                return ApplyNewInstanceLocked(request, definition, handler, now, replaced: null);

            case EffectStackPolicy.ReplaceWeakest:
            case EffectStackPolicy.ReplaceOldest:
                if (sameKind.Count > definition.MaximumStacks)
                {
                    return Result<StatusEffectInstance>.Failure(new GsrError(
                        ErrorCode.CoreInvariantViolation,
                        "Active status effect instances exceed the definition maximum.",
                        $"Target={FormatObjectRef(request.Target)}; EffectKindId='{definition.EffectKindId}'; " +
                        $"ActiveCount={sameKind.Count}; MaximumStacks={definition.MaximumStacks}."));
                }

                if (sameKind.Count == definition.MaximumStacks)
                {
                    ResolvedActive victim = definition.StackPolicy == EffectStackPolicy.ReplaceOldest
                        ? SelectOldest(sameKind)
                        : SelectWeakest(sameKind);
                    return ApplyNewInstanceLocked(request, definition, handler, now, victim);
                }

                return ApplyNewInstanceLocked(request, definition, handler, now, replaced: null);

            default:
                return Result<StatusEffectInstance>.Failure(new GsrError(
                    ErrorCode.ValidationFailed,
                    "Status effect stacking policy is not defined.",
                    $"StackPolicy={(byte)definition.StackPolicy}."));
        }
    }

    private Result<StatusEffectInstance> ApplyNewInstanceLocked(
        ApplyStatusEffectRequest request,
        StatusEffectDefinition definition,
        IStatusEffectHandler handler,
        TimePoint now,
        ResolvedActive? replaced)
    {
        ulong nextOrdinal = _state.NextInstanceOrdinal;
        if (nextOrdinal == ulong.MaxValue)
        {
            return Result<StatusEffectInstance>.Failure(new GsrError(
                ErrorCode.ValidationFailed,
                "Status effect instance ordinal space is exhausted."));
        }

        Result<StableId> derivedId = StableIdDerivation.Derive(
            request.Target.Id,
            InstanceDerivationNamespace,
            nextOrdinal);
        if (!derivedId.IsSuccess)
        {
            return Result<StatusEffectInstance>.Failure(derivedId.Error);
        }

        EffectInstanceId instanceId = new(derivedId.Value);
        if (_state.Instances.ContainsKey(instanceId) || _state.RemovedTombstones.Contains(derivedId.Value))
        {
            return Result<StatusEffectInstance>.Failure(new GsrError(
                ErrorCode.CoreInvariantViolation,
                "Derived status effect instance identifier collided with an existing identifier or tombstone.",
                FormatInstanceId(instanceId)));
        }

        Result<TimePoint?> expiryResult = StatusEffectValidation.ComputeExpiry(now, definition.Duration);
        if (!expiryResult.IsSuccess)
        {
            return Result<StatusEffectInstance>.Failure(expiryResult.Error);
        }

        long retiringVersion = 0;
        if (replaced.HasValue)
        {
            Result<long> versionResult = NextVersion(replaced.Value.Instance.Version);
            if (!versionResult.IsSuccess)
            {
                return Result<StatusEffectInstance>.Failure(versionResult.Error);
            }

            retiringVersion = versionResult.Value;
        }

        StatusEffectInstance tentative = new(
            instanceId,
            request.Definition,
            request.Source,
            request.Target,
            now,
            expiryResult.Value,
            EffectInstanceState.Active,
            1,
            definition.PayloadSchema,
            definition.PayloadSchemaVersion,
            StatusEffectValidation.CopyPayload(request.Payload),
            Array.AsReadOnly(Array.Empty<OwnedResourceKey>()),
            1);
        Result<InstallCompletion> completionResult = ExecuteHandlerInstallLocked(
            tentative,
            definition,
            handler,
            now,
            request.Causality,
            request.IdempotencyKey);
        if (!completionResult.IsSuccess)
        {
            return Result<StatusEffectInstance>.Failure(completionResult.Error);
        }

        InstallCompletion completion = completionResult.Value;
        StatusEffectInstance finalInstance = tentative with
        {
            StatePayload = StatusEffectValidation.CopyPayload(completion.Result.StatePayload),
            StateSchemaVersion = completion.Result.StateSchemaVersion,
            OwnedResources = completion.Keys,
        };

        ServiceState nextState = _state.Clone();
        nextState.Instances.Add(instanceId, CopyInstance(finalInstance));
        nextState.NextInstanceOrdinal = nextOrdinal + 1;
        nextState.Idempotency.Add(
            request.IdempotencyKey.Value,
            CreateIdempotencyEntry(request, finalInstance));
        nextState.Watermarks[now.Domain] = now.Units;

        EffectInstanceId? retiredId = null;
        if (replaced.HasValue)
        {
            StatusEffectInstance old = replaced.Value.Instance;
            nextState.Instances[old.Id] = old with
            {
                State = EffectInstanceState.Retiring,
                Version = retiringVersion,
            };
            retiredId = old.Id;
        }

        Result<Unit> commitResult = CommitInstallLocked(
            _state,
            nextState,
            completion.Transaction,
            completion.Keys,
            "Apply");
        if (!commitResult.IsSuccess)
        {
            return Result<StatusEffectInstance>.Failure(commitResult.Error);
        }

        _committedApplied.Add(new EffectApplied(
            finalInstance.Id,
            finalInstance.Definition,
            finalInstance.Source,
            finalInstance.Target,
            finalInstance.AppliedAt,
            finalInstance.ExpiresAt,
            finalInstance.State,
            finalInstance.StackCount,
            finalInstance.Version,
            request.Causality));

        if (retiredId.HasValue)
        {
            Result<Unit> cleanupResult = RemoveInstanceLocked(
                retiredId.Value,
                "replaced",
                now,
                updateWatermark: false);
            if (!cleanupResult.IsSuccess)
            {
                RecordRecoverableFailure("ReplaceCleanup", cleanupResult.Error);
            }
        }

        return Result<StatusEffectInstance>.Success(CopyInstance(finalInstance));
    }

    private Result<StatusEffectInstance> ApplyUpdatedInstanceLocked(
        ApplyStatusEffectRequest request,
        StatusEffectDefinition definition,
        IStatusEffectHandler handler,
        TimePoint now,
        ResolvedActive existing)
    {
        StatusEffectInstance current = existing.Instance;
        if (current.StackCount > definition.MaximumStacks)
        {
            return Result<StatusEffectInstance>.Failure(new GsrError(
                ErrorCode.ValidationFailed,
                "Existing status effect stack count exceeds the new definition maximum.",
                $"{FormatInstanceId(current.Id)}; StackCount={current.StackCount}; " +
                $"MaximumStacks={definition.MaximumStacks}."));
        }

        int newStackCount;
        switch (definition.StackPolicy)
        {
            case EffectStackPolicy.Stack:
                newStackCount = current.StackCount < definition.MaximumStacks
                    ? current.StackCount + 1
                    : definition.MaximumStacks;
                break;
            case EffectStackPolicy.RefreshDuration:
                newStackCount = current.StackCount;
                break;
            case EffectStackPolicy.MergePayload:
                newStackCount = current.StackCount < definition.MaximumStacks
                    ? current.StackCount + 1
                    : definition.MaximumStacks;
                break;
            default:
                return Result<StatusEffectInstance>.Failure(new GsrError(
                    ErrorCode.CoreInvariantViolation,
                    "Updated instance reached a non-update stacking policy."));
        }

        Result<TimePoint?> expiryResult = StatusEffectValidation.ComputeExpiry(now, definition.Duration);
        if (!expiryResult.IsSuccess)
        {
            return Result<StatusEffectInstance>.Failure(expiryResult.Error);
        }

        Result<long> versionResult = NextVersion(current.Version);
        if (!versionResult.IsSuccess)
        {
            return Result<StatusEffectInstance>.Failure(versionResult.Error);
        }

        ReadOnlyMemory<byte> tentativePayload = StatusEffectValidation.CopyPayload(current.StatePayload);
        if (definition.StackPolicy == EffectStackPolicy.MergePayload)
        {
            Result<ReadOnlyMemory<byte>> mergeResult = MergePayloadLocked(
                definition,
                handler,
                current,
                request.Payload,
                current.StackCount,
                newStackCount,
                now);
            if (!mergeResult.IsSuccess)
            {
                return Result<StatusEffectInstance>.Failure(mergeResult.Error);
            }

            tentativePayload = mergeResult.Value;
        }

        StatusEffectInstance tentative = current with
        {
            Definition = request.Definition,
            Source = request.Source,
            ExpiresAt = expiryResult.Value,
            State = EffectInstanceState.Active,
            StackCount = newStackCount,
            StateSchema = definition.PayloadSchema,
            StateSchemaVersion = definition.PayloadSchemaVersion,
            StatePayload = tentativePayload,
            OwnedResources = SortOwnedResourcesCopy(current.OwnedResources),
            Version = versionResult.Value,
        };
        Result<InstallCompletion> completionResult = ExecuteHandlerInstallLocked(
            tentative,
            definition,
            handler,
            now,
            request.Causality,
            request.IdempotencyKey);
        if (!completionResult.IsSuccess)
        {
            return Result<StatusEffectInstance>.Failure(completionResult.Error);
        }

        InstallCompletion completion = completionResult.Value;
        Result<IReadOnlyList<OwnedResourceKey>> ownedResult =
            UnionOwnedResources(current.OwnedResources, completion.Keys);
        if (!ownedResult.IsSuccess)
        {
            return FailureAfterRollback<StatusEffectInstance>(completion.Transaction, ownedResult.Error);
        }

        StatusEffectInstance finalInstance = tentative with
        {
            StatePayload = StatusEffectValidation.CopyPayload(completion.Result.StatePayload),
            StateSchemaVersion = completion.Result.StateSchemaVersion,
            OwnedResources = ownedResult.Value,
        };

        ServiceState nextState = _state.Clone();
        nextState.Instances[current.Id] = CopyInstance(finalInstance);
        nextState.Idempotency.Add(
            request.IdempotencyKey.Value,
            CreateIdempotencyEntry(request, finalInstance));
        nextState.Watermarks[now.Domain] = now.Units;

        Result<Unit> commitResult = CommitInstallLocked(
            _state,
            nextState,
            completion.Transaction,
            completion.Keys,
            "Apply");
        if (!commitResult.IsSuccess)
        {
            return Result<StatusEffectInstance>.Failure(commitResult.Error);
        }

        _committedApplied.Add(new EffectApplied(
            finalInstance.Id,
            finalInstance.Definition,
            finalInstance.Source,
            finalInstance.Target,
            finalInstance.AppliedAt,
            finalInstance.ExpiresAt,
            finalInstance.State,
            finalInstance.StackCount,
            finalInstance.Version,
            request.Causality));
        return Result<StatusEffectInstance>.Success(CopyInstance(finalInstance));
    }

    private Result<InstallCompletion> ExecuteHandlerInstallLocked(
        StatusEffectInstance tentative,
        StatusEffectDefinition definition,
        IStatusEffectHandler handler,
        TimePoint now,
        CausalityId causality,
        IdempotencyKey idempotencyKey)
    {
        Result<IEffectResourceInstallTransaction> beginResult =
            _installer.Begin(tentative.Id.Value, idempotencyKey);
        if (!beginResult.IsSuccess)
        {
            return Result<InstallCompletion>.Failure(beginResult.Error);
        }

        IEffectResourceInstallTransaction? transaction = beginResult.Value;
        if (transaction is null)
        {
            return Result<InstallCompletion>.Failure(new GsrError(
                ErrorCode.InternalError,
                "Status effect resource installer returned a null transaction."));
        }

        try
        {
            Result<EffectInstallResult> applyResult;
            try
            {
                EffectApplyContext context = new(
                    CopyInstance(tentative),
                    now,
                    causality,
                    transaction);
                applyResult = handler.Apply(in context);
            }
            catch (Exception exception) when (exception is not OutOfMemoryException)
            {
                applyResult = Result<EffectInstallResult>.Failure(new GsrError(
                    ErrorCode.InternalError,
                    "Status effect handler Apply threw an exception.",
                    $"EffectKindId='{definition.EffectKindId}'; {exception.GetType().Name}: {exception.Message}"));
            }

            if (!applyResult.IsSuccess)
            {
                return FailureAfterRollback<InstallCompletion>(transaction, applyResult.Error);
            }

            EffectInstallResult? installResult = applyResult.Value;
            if (installResult is null)
            {
                return FailureAfterRollback<InstallCompletion>(
                    transaction,
                    new GsrError(
                        ErrorCode.ValidationFailed,
                        "Status effect handler returned a null install result."));
            }

            if (installResult.StateSchemaVersion != definition.PayloadSchemaVersion)
            {
                return FailureAfterRollback<InstallCompletion>(
                    transaction,
                    new GsrError(
                        ErrorCode.SchemaMismatch,
                        "Status effect handler state schema version does not match the definition payload schema version.",
                        $"EffectKindId='{definition.EffectKindId}'; ExpectedVersion={definition.PayloadSchemaVersion}; " +
                        $"ActualVersion={installResult.StateSchemaVersion}."));
            }

            Result<IReadOnlyList<OwnedResourceKey>> prepareResult;
            try
            {
                prepareResult = transaction.Prepare();
            }
            catch (Exception exception) when (exception is not OutOfMemoryException)
            {
                prepareResult = Result<IReadOnlyList<OwnedResourceKey>>.Failure(new GsrError(
                    ErrorCode.InternalError,
                    "Status effect resource transaction Prepare threw an exception.",
                    $"{exception.GetType().Name}: {exception.Message}"));
            }

            if (!prepareResult.IsSuccess)
            {
                return FailureAfterRollback<InstallCompletion>(transaction, prepareResult.Error);
            }

            Result<IReadOnlyList<OwnedResourceKey>> keysResult =
                ValidatePreparedKeys(prepareResult.Value, tentative.Id.Value);
            if (!keysResult.IsSuccess)
            {
                return FailureAfterRollback<InstallCompletion>(transaction, keysResult.Error);
            }

            EffectInstallResult copiedInstall = installResult with
            {
                StatePayload = StatusEffectValidation.CopyPayload(installResult.StatePayload),
            };
            return Result<InstallCompletion>.Success(new InstallCompletion(
                copiedInstall,
                keysResult.Value,
                transaction));
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            return FailureAfterRollback<InstallCompletion>(
                transaction,
                new GsrError(
                    ErrorCode.InternalError,
                    "Status effect resource installation failed unexpectedly.",
                    $"{exception.GetType().Name}: {exception.Message}"));
        }
    }

    private Result<Unit> CommitInstallLocked(
        ServiceState previousState,
        ServiceState nextState,
        IEffectResourceInstallTransaction transaction,
        IReadOnlyList<OwnedResourceKey> preparedKeys,
        string operation)
    {
        List<IEffectCommitParticipant> participants = new()
        {
            new StateCommitParticipant(this, previousState, nextState),
            new ResourceTransactionCommitParticipant(transaction),
        };
        Result<EffectCommitOutcome> portResult;
        try
        {
            portResult = _commitPort.Commit(participants);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            portResult = Result<EffectCommitOutcome>.Failure(new GsrError(
                ErrorCode.InternalError,
                "Status effect transaction commit port threw an exception.",
                $"{exception.GetType().Name}: {exception.Message}"));
        }

        if (!portResult.IsSuccess)
        {
            _state = previousState;
            Result<Unit> rollbackResult = SafeRollbackTransaction(transaction);
            EffectFaultDiagnostic? portTransactionFault = GetTransactionFault(transaction);
            DisposeTransaction(transaction);
            bool portWorldFaulted = portResult.Error.Code == ErrorCode.CoreInvariantViolation
                || !rollbackResult.IsSuccess
                || (portTransactionFault?.WorldFaulted ?? false);
            IReadOnlyList<OwnedResourceKey> unresolved = !rollbackResult.IsSuccess
                ? preparedKeys
                : portTransactionFault?.UnresolvedResources ?? Array.AsReadOnly(Array.Empty<OwnedResourceKey>());
            EffectFaultDiagnostic diagnostic = new(
                portWorldFaulted,
                operation,
                portWorldFaulted ? ErrorCode.CoreInvariantViolation : portResult.Error.Code,
                portResult.Error.Message,
                portResult.Error.Detail,
                CopyOwnedResources(unresolved));
            _fault = diagnostic;
            return portWorldFaulted
                ? Result<Unit>.Failure(new GsrError(
                    ErrorCode.CoreInvariantViolation,
                    "Status effect commit coordination failed; world fault diagnostic recorded.",
                    diagnostic.Detail))
                : Result<Unit>.Failure(portResult.Error);
        }

        EffectCommitOutcome? outcome = portResult.Value;
        if (outcome is null)
        {
            _state = previousState;
            Result<Unit> rollbackResult = SafeRollbackTransaction(transaction);
            DisposeTransaction(transaction);
            EffectFaultDiagnostic diagnostic = new(
                !rollbackResult.IsSuccess,
                operation,
                !rollbackResult.IsSuccess ? ErrorCode.CoreInvariantViolation : ErrorCode.InternalError,
                "Status effect transaction commit port returned a null outcome.",
                rollbackResult.IsSuccess ? null : rollbackResult.Error.Message,
                !rollbackResult.IsSuccess
                    ? CopyOwnedResources(preparedKeys)
                    : Array.AsReadOnly(Array.Empty<OwnedResourceKey>()));
            _fault = diagnostic;
            return diagnostic.WorldFaulted
                ? Result<Unit>.Failure(new GsrError(
                    ErrorCode.CoreInvariantViolation,
                    "Status effect commit coordination failed; world fault diagnostic recorded.",
                    diagnostic.Detail))
                : Result<Unit>.Failure(new GsrError(
                    ErrorCode.InternalError,
                    "Status effect transaction commit port returned a null outcome."));
        }

        if (outcome.Succeeded)
        {
            DisposeTransaction(transaction);
            _fault = null;
            return Result<Unit>.Success(Unit.Value);
        }

        _state = previousState;
        EffectFaultDiagnostic? transactionFault = GetTransactionFault(transaction);
        GsrError outcomeError = outcome.Error.Code == ErrorCode.None
            ? new GsrError(ErrorCode.InternalError, "Status effect commit failed without an error.")
            : outcome.Error;
        bool worldFaulted = outcome.WorldFaulted
            || outcomeError.Code == ErrorCode.CoreInvariantViolation
            || (transactionFault?.WorldFaulted ?? false);
        IReadOnlyList<OwnedResourceKey> unresolvedResources =
            transactionFault is { UnresolvedResources.Count: > 0 }
                ? transactionFault.UnresolvedResources
                : worldFaulted
                    ? preparedKeys
                    : Array.AsReadOnly(Array.Empty<OwnedResourceKey>());
        DisposeTransaction(transaction);
        EffectFaultDiagnostic faultDiagnostic = new(
            worldFaulted,
            operation,
            worldFaulted ? ErrorCode.CoreInvariantViolation : outcomeError.Code,
            outcomeError.Message,
            outcomeError.Detail,
            CopyOwnedResources(unresolvedResources));
        _fault = faultDiagnostic;
        if (worldFaulted)
        {
            return Result<Unit>.Failure(new GsrError(
                ErrorCode.CoreInvariantViolation,
                "Status effect commit failed and requires world fault.",
                outcomeError.Detail ?? outcomeError.Message));
        }

        return Result<Unit>.Failure(outcomeError);
    }

    private Result<ReadOnlyMemory<byte>> MergePayloadLocked(
        StatusEffectDefinition definition,
        IStatusEffectHandler handler,
        StatusEffectInstance current,
        ReadOnlyMemory<byte> incomingPayload,
        int existingStackCount,
        int newStackCount,
        TimePoint now)
    {
        if (handler is IEffectPayloadMergeHandler mergeHandler)
        {
            try
            {
                EffectPayloadMergeContext context = new(
                    definition,
                    StatusEffectValidation.CopyPayload(current.StatePayload),
                    StatusEffectValidation.CopyPayload(incomingPayload),
                    existingStackCount,
                    newStackCount,
                    now);
                Result<ReadOnlyMemory<byte>> mergeResult = mergeHandler.Merge(in context);
                if (!mergeResult.IsSuccess)
                {
                    return mergeResult;
                }

                return Result<ReadOnlyMemory<byte>>.Success(
                    StatusEffectValidation.CopyPayload(mergeResult.Value));
            }
            catch (Exception exception) when (exception is not OutOfMemoryException)
            {
                return Result<ReadOnlyMemory<byte>>.Failure(new GsrError(
                    ErrorCode.InternalError,
                    "Status effect payload merge handler threw an exception.",
                    $"{exception.GetType().Name}: {exception.Message}"));
            }
        }

        byte[] existing = current.StatePayload.ToArray();
        byte[] incoming = incomingPayload.ToArray();
        byte[] combined = new byte[existing.Length + incoming.Length];
        Array.Copy(existing, combined, existing.Length);
        Array.Copy(incoming, 0, combined, existing.Length, incoming.Length);
        return Result<ReadOnlyMemory<byte>>.Success(new ReadOnlyMemory<byte>(combined));
    }

    private Result<IReadOnlyList<OwnedResourceKey>> ValidatePreparedKeys(
        IReadOnlyList<OwnedResourceKey>? keys,
        StableId ownerInstanceId)
    {
        if (keys is null)
        {
            return Result<IReadOnlyList<OwnedResourceKey>>.Failure(new GsrError(
                ErrorCode.ValidationFailed,
                "Status effect resource transaction Prepare returned a null key list."));
        }

        HashSet<OwnedResourceKey> seen = new();
        OwnedResourceKey[] copied = new OwnedResourceKey[keys.Count];
        for (int index = 0; index < keys.Count; index++)
        {
            OwnedResourceKey key = keys[index];
            if (key.OwnerInstanceId != ownerInstanceId)
            {
                return Result<IReadOnlyList<OwnedResourceKey>>.Failure(new GsrError(
                    ErrorCode.OwnershipConflict,
                    "Prepared owned resource key does not belong to the effect instance.",
                    $"ExpectedOwner={ownerInstanceId.High:x16}:{ownerInstanceId.Low:x16}; " +
                    $"ActualOwner={key.OwnerInstanceId.High:x16}:{key.OwnerInstanceId.Low:x16}."));
            }

            if (string.IsNullOrWhiteSpace(key.ResourceKindId) ||
                !string.Equals(key.ResourceKindId, key.ResourceKindId.Trim(), StringComparison.Ordinal) ||
                key.ResourceId.IsEmpty)
            {
                return Result<IReadOnlyList<OwnedResourceKey>>.Failure(new GsrError(
                    ErrorCode.ValidationFailed,
                    "Prepared owned resource key is malformed."));
            }

            if (!IsKnownResourceKind(key.ResourceKindId))
            {
                return Result<IReadOnlyList<OwnedResourceKey>>.Failure(new GsrError(
                    ErrorCode.ValidationFailed,
                    "Prepared owned resource key uses an unsupported resource kind.",
                    $"ResourceKindId='{key.ResourceKindId}'."));
            }

            if (!seen.Add(key))
            {
                return Result<IReadOnlyList<OwnedResourceKey>>.Failure(new GsrError(
                    ErrorCode.DuplicateIdentity,
                    "Prepared owned resource key list contains a duplicate key.",
                    $"ResourceKindId='{key.ResourceKindId}'."));
            }

            copied[index] = key;
        }

        Array.Sort(copied, CompareOwnedResources);
        return Result<IReadOnlyList<OwnedResourceKey>>.Success(Array.AsReadOnly(copied));
    }

    private Result<IReadOnlyList<OwnedResourceKey>> UnionOwnedResources(
        IReadOnlyList<OwnedResourceKey> existing,
        IReadOnlyList<OwnedResourceKey> added)
    {
        HashSet<OwnedResourceKey> seen = new();
        List<OwnedResourceKey> combined = new(existing.Count + added.Count);
        for (int index = 0; index < existing.Count; index++)
        {
            OwnedResourceKey key = existing[index];
            if (!seen.Add(key))
            {
                return Result<IReadOnlyList<OwnedResourceKey>>.Failure(new GsrError(
                    ErrorCode.CoreInvariantViolation,
                    "Stored owned resource list contains a duplicate key.",
                    $"ResourceKindId='{key.ResourceKindId}'."));
            }

            combined.Add(key);
        }

        for (int index = 0; index < added.Count; index++)
        {
            OwnedResourceKey key = added[index];
            if (!seen.Add(key))
            {
                return Result<IReadOnlyList<OwnedResourceKey>>.Failure(new GsrError(
                    ErrorCode.DuplicateIdentity,
                    "Handler staged an owned resource key that is already registered on the effect instance.",
                    $"ResourceKindId='{key.ResourceKindId}'."));
            }

            combined.Add(key);
        }

        OwnedResourceKey[] sorted = combined.ToArray();
        Array.Sort(sorted, CompareOwnedResources);
        return Result<IReadOnlyList<OwnedResourceKey>>.Success(Array.AsReadOnly(sorted));
    }

    private Result<Unit> CheckImmunityLocked(
        ApplyStatusEffectRequest request,
        StatusEffectDefinition definition,
        List<ResolvedActive> activeOnTarget)
    {
        HashSet<string> targetImmunityTags = new(StringComparer.Ordinal);
        HashSet<string> targetActiveTags = new(StringComparer.Ordinal);
        for (int index = 0; index < activeOnTarget.Count; index++)
        {
            ResolvedActive active = activeOnTarget[index];
            if (string.Equals(
                    active.Definition.EffectKindId,
                    definition.EffectKindId,
                    StringComparison.Ordinal))
            {
                continue;
            }

            for (int tagIndex = 0; tagIndex < active.Definition.ImmunityTags.Count; tagIndex++)
            {
                targetImmunityTags.Add(active.Definition.ImmunityTags[tagIndex]);
            }

            for (int tagIndex = 0; tagIndex < active.Definition.DispelTags.Count; tagIndex++)
            {
                targetActiveTags.Add(active.Definition.DispelTags[tagIndex]);
            }
        }

        for (int index = 0; index < definition.DispelTags.Count; index++)
        {
            string tag = definition.DispelTags[index];
            if (targetImmunityTags.Contains(tag))
            {
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.DomainRejected,
                    "Target is immune to the status effect due to an existing immunity tag.",
                    $"Target={FormatObjectRef(request.Target)}; Tag='{tag}'."));
            }
        }

        for (int index = 0; index < definition.ImmunityTags.Count; index++)
        {
            string tag = definition.ImmunityTags[index];
            if (targetActiveTags.Contains(tag))
            {
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.DomainRejected,
                    "Target carries a tag to which the status effect definition declares immunity.",
                    $"Target={FormatObjectRef(request.Target)}; Tag='{tag}'."));
            }
        }

        if (_immunityPolicy is not null)
        {
            StatusEffectInstance[] activeCopies = new StatusEffectInstance[activeOnTarget.Count];
            for (int index = 0; index < activeOnTarget.Count; index++)
            {
                activeCopies[index] = CopyInstance(activeOnTarget[index].Instance);
            }

            Result<bool> policyResult;
            try
            {
                EffectImmunityContext context = new(
                    request.Target,
                    definition,
                    Array.AsReadOnly(activeCopies));
                policyResult = _immunityPolicy.IsImmune(in context);
            }
            catch (Exception exception) when (exception is not OutOfMemoryException)
            {
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.InternalError,
                    "Status effect immunity policy threw an exception.",
                    $"{exception.GetType().Name}: {exception.Message}"));
            }

            if (!policyResult.IsSuccess)
            {
                return Result<Unit>.Failure(policyResult.Error);
            }

            if (policyResult.Value)
            {
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.DomainRejected,
                    "Status effect application was rejected by the immunity policy.",
                    $"Target={FormatObjectRef(request.Target)}; EffectKindId='{definition.EffectKindId}'."));
            }
        }

        return Result<Unit>.Success(Unit.Value);
    }

    private Result<List<ResolvedActive>> GetActiveInstancesLocked(ObjectRef target)
    {
        List<ResolvedActive> active = new();
        foreach (StatusEffectInstance instance in _state.Instances.Values)
        {
            if (instance.Target != target || instance.State != EffectInstanceState.Active)
            {
                continue;
            }

            Result<StatusEffectDefinition> definitionResult = ResolveDefinitionLocked(instance.Definition);
            if (!definitionResult.IsSuccess)
            {
                return Result<List<ResolvedActive>>.Failure(definitionResult.Error);
            }

            active.Add(new ResolvedActive(instance, definitionResult.Value));
        }

        active.Sort(CompareResolvedActive);
        return Result<List<ResolvedActive>>.Success(active);
    }

    private Result<StatusEffectDefinition> ResolveDefinitionLocked(DefinitionRef reference)
    {
        Result<StatusEffectDefinition> rawResult = _definitions.Get(reference);
        if (!rawResult.IsSuccess)
        {
            return rawResult;
        }

        Result<StatusEffectDefinition> canonicalResult =
            StatusEffectValidation.CanonicalizeDefinition(rawResult.Value);
        if (!canonicalResult.IsSuccess)
        {
            return canonicalResult;
        }

        if (canonicalResult.Value.Definition != reference)
        {
            return Result<StatusEffectDefinition>.Failure(new GsrError(
                ErrorCode.ValidationFailed,
                "Status effect definition provider returned a definition with a different reference.",
                $"Requested={FormatDefinitionRef(reference)}; Returned={FormatDefinitionRef(canonicalResult.Value.Definition)}."));
        }

        return Result<StatusEffectDefinition>.Success(canonicalResult.Value);
    }

    private Result<TimePoint> GetNowLocked()
    {
        Result<TimePoint> nowResult;
        try
        {
            nowResult = _timeProvider.GetNow();
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            return Result<TimePoint>.Failure(new GsrError(
                ErrorCode.InternalError,
                "Status effect time provider threw an exception.",
                $"{exception.GetType().Name}: {exception.Message}"));
        }

        if (!nowResult.IsSuccess)
        {
            return nowResult;
        }

        Result<Unit> validation = StatusEffectValidation.ValidateTimePoint(nowResult.Value, "current time");
        if (!validation.IsSuccess)
        {
            return Result<TimePoint>.Failure(validation.Error);
        }

        return Result<TimePoint>.Success(nowResult.Value);
    }

    private Result<Unit> EnsureTimeNotRolledBackLocked(TimePoint now)
    {
        if (_state.Watermarks.TryGetValue(now.Domain, out long watermark) && now.Units < watermark)
        {
            return Result<Unit>.Failure(new GsrError(
                ErrorCode.DomainRejected,
                "Status effect time moved backwards for the time domain.",
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"Domain='{now.Domain.Value}'; LastUnits={watermark}; NowUnits={now.Units}.")));
        }

        return Result<Unit>.Success(Unit.Value);
    }

    private void UpdateWatermarkLocked(TimePoint now)
    {
        if (!_state.Watermarks.TryGetValue(now.Domain, out long existing) || now.Units > existing)
        {
            _state.Watermarks[now.Domain] = now.Units;
        }
    }

    private Result<Unit> RemoveInstanceLocked(
        EffectInstanceId effectId,
        string reason,
        TimePoint now,
        bool updateWatermark)
    {
        if (!_state.Instances.TryGetValue(effectId, out StatusEffectInstance? original))
        {
            return Result<Unit>.Success(Unit.Value);
        }

        if (original.State == EffectInstanceState.Removed)
        {
            return Result<Unit>.Success(Unit.Value);
        }

        if (original.State is not (EffectInstanceState.Active
            or EffectInstanceState.Retiring
            or EffectInstanceState.RepairRequired))
        {
            return Result<Unit>.Failure(new GsrError(
                ErrorCode.CoreInvariantViolation,
                "Status effect instance has an undefined lifecycle state.",
                $"{FormatInstanceId(effectId)}; State={(byte)original.State}."));
        }

        if (original.AppliedAt.Domain != now.Domain)
        {
            return Result<Unit>.Failure(CrossDomainError(effectId, original.AppliedAt.Domain, now.Domain));
        }

        Result<Unit> timeResult = EnsureTimeNotRolledBackLocked(now);
        if (!timeResult.IsSuccess)
        {
            return Result<Unit>.Failure(timeResult.Error);
        }

        Result<StatusEffectDefinition> definitionResult = ResolveDefinitionLocked(original.Definition);
        if (!definitionResult.IsSuccess)
        {
            return Result<Unit>.Failure(definitionResult.Error);
        }

        Result<IStatusEffectHandler> handlerResult = _handlers.Get(definitionResult.Value.EffectKindId);
        if (!handlerResult.IsSuccess)
        {
            return Result<Unit>.Failure(handlerResult.Error);
        }

        IStatusEffectHandler handler = handlerResult.Value;
        StatusEffectInstance current = original;
        if (current.State != EffectInstanceState.Retiring)
        {
            Result<long> versionResult = NextVersion(current.Version);
            if (!versionResult.IsSuccess)
            {
                return Result<Unit>.Failure(versionResult.Error);
            }

            current = current with
            {
                State = EffectInstanceState.Retiring,
                Version = versionResult.Value,
            };
            _state.Instances[effectId] = current;
            if (updateWatermark)
            {
                UpdateWatermarkLocked(now);
            }
        }

        OwnedResourceKey[] owned = SortOwnedResources(current.OwnedResources);
        InstanceCleanupSession session = new(_cleanup, effectId.Value, owned);
        Result<Unit> handlerRemoveResult;
        try
        {
            EffectRemoveContext context = new(
                CopyInstance(current),
                now,
                reason,
                session);
            handlerRemoveResult = handler.Remove(in context);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            handlerRemoveResult = Result<Unit>.Failure(new GsrError(
                ErrorCode.InternalError,
                "Status effect handler Remove threw an exception.",
                $"EffectKindId='{definitionResult.Value.EffectKindId}'; {exception.GetType().Name}: {exception.Message}"));
        }

        if (!handlerRemoveResult.IsSuccess)
        {
            OwnedResourceKey[] remaining = RemainingAfterRemoved(owned, session);
            return MarkRepairRequiredLocked(
                effectId,
                current,
                remaining,
                now,
                updateWatermark,
                handlerRemoveResult.Error);
        }

        for (int index = 0; index < owned.Length; index++)
        {
            OwnedResourceKey key = owned[index];
            if (session.IsRemoved(key))
            {
                continue;
            }

            Result<Unit> cleanupResult = session.Remove(key);
            if (!cleanupResult.IsSuccess)
            {
                List<OwnedResourceKey> remainingList = new(owned.Length - index);
                for (int remainingIndex = index; remainingIndex < owned.Length; remainingIndex++)
                {
                    if (!session.IsRemoved(owned[remainingIndex]))
                    {
                        remainingList.Add(owned[remainingIndex]);
                    }
                }

                OwnedResourceKey[] remaining = remainingList.ToArray();
                return MarkRepairRequiredLocked(
                    effectId,
                    current,
                    remaining,
                    now,
                    updateWatermark,
                    WithRemainingDiagnostic(cleanupResult.Error, remaining));
            }
        }

        return FinalizeRemovedLocked(effectId, current, reason, now, updateWatermark);
    }

    private Result<Unit> MarkRepairRequiredLocked(
        EffectInstanceId effectId,
        StatusEffectInstance current,
        OwnedResourceKey[] remaining,
        TimePoint now,
        bool updateWatermark,
        GsrError error)
    {
        Result<long> versionResult = NextVersion(current.Version);
        if (!versionResult.IsSuccess)
        {
            return Result<Unit>.Failure(versionResult.Error);
        }

        OwnedResourceKey[] sortedRemaining = SortOwnedResourcesCopy(remaining);
        StatusEffectInstance repairing = current with
        {
            State = EffectInstanceState.RepairRequired,
            OwnedResources = Array.AsReadOnly(sortedRemaining),
            Version = versionResult.Value,
        };
        _state.Instances[effectId] = repairing;
        if (updateWatermark)
        {
            UpdateWatermarkLocked(now);
        }

        return Result<Unit>.Failure(error);
    }

    private Result<Unit> FinalizeRemovedLocked(
        EffectInstanceId effectId,
        StatusEffectInstance current,
        string reason,
        TimePoint now,
        bool updateWatermark)
    {
        Result<long> versionResult = NextVersion(current.Version);
        if (!versionResult.IsSuccess)
        {
            return Result<Unit>.Failure(versionResult.Error);
        }

        StatusEffectInstance removed = current with
        {
            State = EffectInstanceState.Removed,
            OwnedResources = Array.AsReadOnly(Array.Empty<OwnedResourceKey>()),
            Version = versionResult.Value,
        };
        _state.Instances[effectId] = removed;
        _state.RemovedTombstones.Add(effectId.Value);
        if (updateWatermark)
        {
            UpdateWatermarkLocked(now);
        }

        _committedRemoved.Add(new EffectRemoved(
            removed.Id,
            removed.Definition,
            removed.Target,
            reason,
            EffectInstanceState.Removed,
            removed.Version));
        return Result<Unit>.Success(Unit.Value);
    }

    private static OwnedResourceKey[] RemainingAfterRemoved(
        OwnedResourceKey[] owned,
        InstanceCleanupSession session)
    {
        List<OwnedResourceKey> remaining = new(owned.Length);
        for (int index = 0; index < owned.Length; index++)
        {
            if (!session.IsRemoved(owned[index]))
            {
                remaining.Add(owned[index]);
            }
        }

        return remaining.ToArray();
    }

    private Result<T> FailureAfterRollback<T>(
        IEffectResourceInstallTransaction transaction,
        GsrError error)
    {
        Result<Unit> rollbackResult = SafeRollbackTransaction(transaction);
        EffectFaultDiagnostic? transactionFault = GetTransactionFault(transaction);
        DisposeTransaction(transaction);
        if (!rollbackResult.IsSuccess)
        {
            EffectFaultDiagnostic diagnostic = transactionFault is { WorldFaulted: true }
                ? transactionFault
                : new EffectFaultDiagnostic(
                    true,
                    "Rollback",
                    ErrorCode.CoreInvariantViolation,
                    "Status effect resource rollback failed after installation failure.",
                    rollbackResult.Error.Message,
                    Array.AsReadOnly(Array.Empty<OwnedResourceKey>()));
            _fault = diagnostic;
            return Result<T>.Failure(new GsrError(
                ErrorCode.CoreInvariantViolation,
                "Status effect resource rollback failed; world fault diagnostic recorded.",
                diagnostic.Detail));
        }

        if (transactionFault is { WorldFaulted: true })
        {
            _fault = transactionFault;
            return Result<T>.Failure(new GsrError(
                ErrorCode.CoreInvariantViolation,
                "Status effect resource installation failed and requires world fault.",
                transactionFault.Detail));
        }

        return Result<T>.Failure(error);
    }

    private Result<Unit> SafeRollbackTransaction(IEffectResourceInstallTransaction transaction)
    {
        try
        {
            return transaction.Rollback();
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            return Result<Unit>.Failure(new GsrError(
                ErrorCode.InternalError,
                "Status effect resource transaction Rollback threw an exception.",
                $"{exception.GetType().Name}: {exception.Message}"));
        }
    }

    private static EffectFaultDiagnostic? GetTransactionFault(IEffectResourceInstallTransaction transaction)
    {
        return transaction is IEffectResourceInstallTransactionDiagnostics diagnostics
            ? diagnostics.Fault
            : null;
    }

    private void DisposeTransaction(IEffectResourceInstallTransaction transaction)
    {
        try
        {
            transaction.Dispose();
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            _fault = new EffectFaultDiagnostic(
                true,
                "Dispose",
                ErrorCode.CoreInvariantViolation,
                "Status effect resource transaction Dispose threw an exception.",
                $"{exception.GetType().Name}: {exception.Message}",
                Array.AsReadOnly(Array.Empty<OwnedResourceKey>()));
        }
    }

    private void RecordRecoverableFailure(string operation, GsrError error)
    {
        if (_fault is null)
        {
            _fault = new EffectFaultDiagnostic(
                false,
                operation,
                error.Code,
                error.Message,
                error.Detail,
                Array.AsReadOnly(Array.Empty<OwnedResourceKey>()));
        }
    }

    private Result<ServiceState> BuildRestoredStateLocked(StatusEffectSnapshot? snapshot)
    {
        if (snapshot is null)
        {
            return Result<ServiceState>.Failure(new GsrError(
                ErrorCode.InvalidArgument,
                "Status effect snapshot is null."));
        }

        if (snapshot.Schema != StatusEffectSnapshotSchema.ServiceSchema ||
            snapshot.SchemaVersion != StatusEffectSnapshotSchema.ServiceSchemaVersion)
        {
            return Result<ServiceState>.Failure(new GsrError(
                ErrorCode.SchemaMismatch,
                "Status effect snapshot schema or version is not supported.",
                $"Schema='{snapshot.Schema.Value}'; SchemaVersion={snapshot.SchemaVersion}."));
        }

        if (snapshot.Definitions is null ||
            snapshot.Instances is null ||
            snapshot.RemovedTombstones is null ||
            snapshot.IdempotencyRecords is null ||
            snapshot.TimeWatermarks is null)
        {
            return Result<ServiceState>.Failure(new GsrError(
                ErrorCode.CorruptData,
                "Status effect snapshot contains a null collection."));
        }

        Dictionary<DefinitionRef, StatusEffectDefinition> definitions = new();
        HashSet<(DefinitionId Id, DefinitionVersion Version)> definitionVersions = new();
        for (int index = 0; index < snapshot.Definitions.Count; index++)
        {
            StatusEffectDefinition? raw = snapshot.Definitions[index];
            if (raw is null)
            {
                return Result<ServiceState>.Failure(new GsrError(
                    ErrorCode.CorruptData,
                    "Status effect snapshot contains a null definition.",
                    string.Create(CultureInfo.InvariantCulture, $"Index={index}.")));
            }

            Result<StatusEffectDefinition> canonical = StatusEffectValidation.CanonicalizeDefinition(raw);
            if (!canonical.IsSuccess)
            {
                return Result<ServiceState>.Failure(new GsrError(
                    ErrorCode.CorruptData,
                    "Status effect snapshot contains an invalid definition.",
                    $"{canonical.Error.Message}; Detail={canonical.Error.Detail}"));
            }

            StatusEffectDefinition definition = canonical.Value;
            if (definitions.ContainsKey(definition.Definition))
            {
                return Result<ServiceState>.Failure(new GsrError(
                    ErrorCode.DuplicateIdentity,
                    "Status effect snapshot contains a duplicate definition reference.",
                    FormatDefinitionRef(definition.Definition)));
            }

            if (!definitionVersions.Add((definition.Definition.Id, definition.Definition.Version)))
            {
                return Result<ServiceState>.Failure(new GsrError(
                    ErrorCode.DuplicateIdentity,
                    "Status effect snapshot contains duplicate definition versions.",
                    FormatDefinitionRef(definition.Definition)));
            }

            Result<StatusEffectDefinition> providerResult = _definitions.Get(definition.Definition);
            if (!providerResult.IsSuccess)
            {
                return Result<ServiceState>.Failure(providerResult.Error);
            }

            Result<StatusEffectDefinition> providerCanonical =
                StatusEffectValidation.CanonicalizeDefinition(providerResult.Value);
            if (!providerCanonical.IsSuccess)
            {
                return Result<ServiceState>.Failure(providerCanonical.Error);
            }

            if (!StatusEffectValidation.DefinitionsEqual(definition, providerCanonical.Value))
            {
                return Result<ServiceState>.Failure(new GsrError(
                    ErrorCode.ValidationFailed,
                    "Status effect snapshot definition does not match the registered definition.",
                    FormatDefinitionRef(definition.Definition)));
            }

            definitions.Add(definition.Definition, definition);
        }

        ServiceState state = ServiceState.CreateEmpty();
        state.NextInstanceOrdinal = snapshot.NextInstanceOrdinal;

        for (int index = 0; index < snapshot.Instances.Count; index++)
        {
            StatusEffectInstance? rawInstance = snapshot.Instances[index];
            if (rawInstance is null)
            {
                return Result<ServiceState>.Failure(new GsrError(
                    ErrorCode.CorruptData,
                    "Status effect snapshot contains a null instance.",
                    string.Create(CultureInfo.InvariantCulture, $"Index={index}.")));
            }

            if (state.Instances.ContainsKey(rawInstance.Id))
            {
                return Result<ServiceState>.Failure(new GsrError(
                    ErrorCode.DuplicateIdentity,
                    "Status effect snapshot contains duplicate instance identifiers.",
                    FormatInstanceId(rawInstance.Id)));
            }

            if (!definitions.TryGetValue(rawInstance.Definition, out StatusEffectDefinition? definition))
            {
                return Result<ServiceState>.Failure(new GsrError(
                    ErrorCode.CorruptData,
                    "Status effect snapshot instance references a definition not present in the snapshot.",
                    FormatInstanceId(rawInstance.Id)));
            }

            Result<StatusEffectInstance> instanceResult = ValidateSnapshotInstance(
                rawInstance,
                definition,
                string.Create(CultureInfo.InvariantCulture, $"Instances[{index}]"));
            if (!instanceResult.IsSuccess)
            {
                return Result<ServiceState>.Failure(instanceResult.Error);
            }

            state.Instances.Add(instanceResult.Value.Id, instanceResult.Value);
        }

        Result<Unit> groupResult = ValidateActiveGroupsLocked(state, definitions);
        if (!groupResult.IsSuccess)
        {
            return Result<ServiceState>.Failure(groupResult.Error);
        }

        HashSet<EffectInstanceId> tombstoneSet = new();
        for (int index = 0; index < snapshot.RemovedTombstones.Count; index++)
        {
            EffectInstanceId tombstone = snapshot.RemovedTombstones[index];
            if (tombstone.Value.IsEmpty)
            {
                return Result<ServiceState>.Failure(new GsrError(
                    ErrorCode.CorruptData,
                    "Status effect snapshot contains an empty removed tombstone.",
                    string.Create(CultureInfo.InvariantCulture, $"Index={index}.")));
            }

            if (!tombstoneSet.Add(tombstone))
            {
                return Result<ServiceState>.Failure(new GsrError(
                    ErrorCode.DuplicateIdentity,
                    "Status effect snapshot contains a duplicate removed tombstone.",
                    FormatInstanceId(tombstone)));
            }

            if (!state.Instances.TryGetValue(tombstone, out StatusEffectInstance? removed) ||
                removed.State != EffectInstanceState.Removed)
            {
                return Result<ServiceState>.Failure(new GsrError(
                    ErrorCode.CorruptData,
                    "Status effect snapshot tombstone does not match a Removed instance.",
                    FormatInstanceId(tombstone)));
            }

            state.RemovedTombstones.Add(tombstone.Value);
        }

        foreach (StatusEffectInstance instance in state.Instances.Values)
        {
            if (instance.State == EffectInstanceState.Removed &&
                !state.RemovedTombstones.Contains(instance.Id.Value))
            {
                return Result<ServiceState>.Failure(new GsrError(
                    ErrorCode.CorruptData,
                    "Status effect snapshot Removed instance is missing from removed tombstones.",
                    FormatInstanceId(instance.Id)));
            }
        }

        for (int index = 0; index < snapshot.IdempotencyRecords.Count; index++)
        {
            StatusEffectIdempotencySnapshot? rawEntry = snapshot.IdempotencyRecords[index];
            if (rawEntry is null)
            {
                return Result<ServiceState>.Failure(new GsrError(
                    ErrorCode.CorruptData,
                    "Status effect snapshot contains a null idempotency record.",
                    string.Create(CultureInfo.InvariantCulture, $"Index={index}.")));
            }

            Result<Unit> entryResult = ValidateSnapshotIdempotencyEntry(
                rawEntry,
                definitions,
                state,
                index);
            if (!entryResult.IsSuccess)
            {
                return Result<ServiceState>.Failure(entryResult.Error);
            }
        }

        for (int index = 0; index < snapshot.TimeWatermarks.Count; index++)
        {
            StatusEffectTimeWatermark? watermark = snapshot.TimeWatermarks[index];
            if (watermark is null)
            {
                return Result<ServiceState>.Failure(new GsrError(
                    ErrorCode.CorruptData,
                    "Status effect snapshot contains a null time watermark.",
                    string.Create(CultureInfo.InvariantCulture, $"Index={index}.")));
            }

            if (!StatusEffectValidation.IsValidDomainId(watermark.Domain) || watermark.Units < 0)
            {
                return Result<ServiceState>.Failure(new GsrError(
                    ErrorCode.CorruptData,
                    "Status effect snapshot contains an invalid time watermark.",
                    $"Domain='{watermark.Domain.Value}'; Units={watermark.Units}."));
            }

            if (state.Watermarks.ContainsKey(watermark.Domain))
            {
                return Result<ServiceState>.Failure(new GsrError(
                    ErrorCode.DuplicateIdentity,
                    "Status effect snapshot contains duplicate time watermarks.",
                    $"Domain='{watermark.Domain.Value}'."));
            }

            state.Watermarks.Add(watermark.Domain, watermark.Units);
        }

        return Result<ServiceState>.Success(state);
    }

    private Result<Unit> ValidateSnapshotIdempotencyEntry(
        StatusEffectIdempotencySnapshot rawEntry,
        Dictionary<DefinitionRef, StatusEffectDefinition> definitions,
        ServiceState state,
        int index)
    {
        if (string.IsNullOrWhiteSpace(rawEntry.IdempotencyKey))
        {
            return Result<Unit>.Failure(new GsrError(
                ErrorCode.CorruptData,
                "Status effect snapshot idempotency key is empty.",
                string.Create(CultureInfo.InvariantCulture, $"Index={index}.")));
        }

        if (state.Idempotency.ContainsKey(rawEntry.IdempotencyKey))
        {
            return Result<Unit>.Failure(new GsrError(
                ErrorCode.DuplicateIdentity,
                "Status effect snapshot contains a duplicate idempotency key.",
                $"IdempotencyKey='{rawEntry.IdempotencyKey}'."));
        }

        if (!StatusEffectValidation.ValidateDefinitionRef(rawEntry.Definition, "idempotency record").IsSuccess)
        {
            return Result<Unit>.Failure(new GsrError(
                ErrorCode.CorruptData,
                "Status effect snapshot idempotency record definition reference is invalid.",
                string.Create(CultureInfo.InvariantCulture, $"Index={index}.")));
        }

        if (!definitions.TryGetValue(rawEntry.Definition, out StatusEffectDefinition? definition))
        {
            return Result<Unit>.Failure(new GsrError(
                ErrorCode.CorruptData,
                "Status effect snapshot idempotency record references an unknown definition.",
                string.Create(CultureInfo.InvariantCulture, $"Index={index}.")));
        }

        if (!StatusEffectValidation.IsValidObjectRef(rawEntry.Source) ||
            !StatusEffectValidation.IsValidObjectRef(rawEntry.Target) ||
            rawEntry.Source.World != rawEntry.Target.World)
        {
            return Result<Unit>.Failure(new GsrError(
                ErrorCode.CorruptData,
                "Status effect snapshot idempotency record references are invalid.",
                string.Create(CultureInfo.InvariantCulture, $"Index={index}.")));
        }

        if (rawEntry.Result is null)
        {
            return Result<Unit>.Failure(new GsrError(
                ErrorCode.CorruptData,
                "Status effect snapshot idempotency record result is null.",
                string.Create(CultureInfo.InvariantCulture, $"Index={index}.")));
        }

        Result<StatusEffectInstance> resultValidation = ValidateSnapshotInstance(
            rawEntry.Result,
            definition,
            string.Create(CultureInfo.InvariantCulture, $"IdempotencyRecords[{index}].Result"));
        if (!resultValidation.IsSuccess)
        {
            return Result<Unit>.Failure(resultValidation.Error);
        }

        StatusEffectInstance result = resultValidation.Value;
        if (result.State != EffectInstanceState.Active ||
            result.Definition != rawEntry.Definition ||
            result.Source != rawEntry.Source ||
            result.Target != rawEntry.Target)
        {
            return Result<Unit>.Failure(new GsrError(
                ErrorCode.CorruptData,
                "Status effect snapshot idempotency result does not match its recorded request.",
                string.Create(CultureInfo.InvariantCulture, $"Index={index}.")));
        }

        state.Idempotency.Add(
            rawEntry.IdempotencyKey,
            new ApplyIdempotencyEntry(
                rawEntry.IdempotencyKey,
                rawEntry.Definition,
                rawEntry.Source,
                rawEntry.Target,
                StatusEffectValidation.CopyPayload(rawEntry.Payload),
                rawEntry.Causality,
                result));
        return Result<Unit>.Success(Unit.Value);
    }

    private static Result<StatusEffectInstance> ValidateSnapshotInstance(
        StatusEffectInstance rawInstance,
        StatusEffectDefinition definition,
        string location)
    {
        if (rawInstance.Id.Value.IsEmpty)
        {
            return CorruptInstance(location, "instance identifier is empty");
        }

        if (rawInstance.Definition != definition.Definition)
        {
            return CorruptInstance(location, "instance definition reference does not match its definition");
        }

        if (!StatusEffectValidation.IsValidObjectRef(rawInstance.Source) ||
            !StatusEffectValidation.IsValidObjectRef(rawInstance.Target))
        {
            return CorruptInstance(location, "instance source or target reference is invalid");
        }

        if (rawInstance.Source.World != rawInstance.Target.World)
        {
            return CorruptInstance(location, "instance source and target belong to different worlds");
        }

        if (!StatusEffectValidation.ValidateTimePoint(rawInstance.AppliedAt, "applied time").IsSuccess)
        {
            return CorruptInstance(location, "instance applied time point is invalid");
        }

        if (rawInstance.ExpiresAt is { } expiresAt)
        {
            if (!StatusEffectValidation.IsValidDomainId(expiresAt.Domain) ||
                expiresAt.Domain != rawInstance.AppliedAt.Domain ||
                expiresAt.Units <= rawInstance.AppliedAt.Units)
            {
                return CorruptInstance(location, "instance expiry time point is invalid");
            }
        }

        if (!StatusEffectValidation.IsDefinedState(rawInstance.State))
        {
            return CorruptInstance(location, "instance state is not defined");
        }

        if (rawInstance.StackCount < 1 || rawInstance.StackCount > definition.MaximumStacks)
        {
            return CorruptInstance(location, "instance stack count is outside the definition range");
        }

        if (rawInstance.StateSchema != definition.PayloadSchema ||
            rawInstance.StateSchemaVersion != definition.PayloadSchemaVersion)
        {
            return CorruptInstance(location, "instance state schema does not match its definition");
        }

        if (rawInstance.Version < 1)
        {
            return CorruptInstance(location, "instance version must be positive");
        }

        if (rawInstance.OwnedResources is null)
        {
            return CorruptInstance(location, "instance owned resource list is null");
        }

        if (rawInstance.State == EffectInstanceState.Removed && rawInstance.OwnedResources.Count != 0)
        {
            return CorruptInstance(location, "removed instance still references owned resources");
        }

        HashSet<OwnedResourceKey> seen = new();
        OwnedResourceKey[] owned = new OwnedResourceKey[rawInstance.OwnedResources.Count];
        for (int index = 0; index < owned.Length; index++)
        {
            OwnedResourceKey key = rawInstance.OwnedResources[index];
            if (key.OwnerInstanceId != rawInstance.Id.Value ||
                string.IsNullOrWhiteSpace(key.ResourceKindId) ||
                !string.Equals(key.ResourceKindId, key.ResourceKindId.Trim(), StringComparison.Ordinal) ||
                !IsKnownResourceKind(key.ResourceKindId) ||
                key.ResourceId.IsEmpty)
            {
                return CorruptInstance(location, "instance owned resource key is malformed or has a wrong owner");
            }

            if (!seen.Add(key))
            {
                return CorruptInstance(location, "instance owned resource list contains a duplicate key");
            }

            owned[index] = key;
        }

        Array.Sort(owned, CompareOwnedResources);
        StatusEffectInstance copied = rawInstance with
        {
            StatePayload = StatusEffectValidation.CopyPayload(rawInstance.StatePayload),
            OwnedResources = Array.AsReadOnly(owned),
        };
        return Result<StatusEffectInstance>.Success(copied);
    }

    private Result<Unit> ValidateActiveGroupsLocked(
        ServiceState state,
        Dictionary<DefinitionRef, StatusEffectDefinition> definitions)
    {
        Dictionary<ActiveGroupKey, List<StatusEffectDefinition>> groups = new();
        foreach (StatusEffectInstance instance in state.Instances.Values)
        {
            if (instance.State != EffectInstanceState.Active)
            {
                continue;
            }

            StatusEffectDefinition definition = definitions[instance.Definition];
            ActiveGroupKey groupKey = new(instance.Target, definition.EffectKindId);
            if (!groups.TryGetValue(groupKey, out List<StatusEffectDefinition>? groupDefinitions))
            {
                groupDefinitions = new List<StatusEffectDefinition>();
                groups.Add(groupKey, groupDefinitions);
            }

            groupDefinitions.Add(definition);
        }

        foreach (KeyValuePair<ActiveGroupKey, List<StatusEffectDefinition>> pair in groups)
        {
            List<StatusEffectDefinition> groupDefinitions = pair.Value;
            bool hasSingleInstancePolicy = false;
            int maximumAllowed = 0;
            for (int index = 0; index < groupDefinitions.Count; index++)
            {
                StatusEffectDefinition definition = groupDefinitions[index];
                if (definition.StackPolicy is EffectStackPolicy.ReplaceWeakest
                    or EffectStackPolicy.ReplaceOldest)
                {
                    if (definition.MaximumStacks > maximumAllowed)
                    {
                        maximumAllowed = definition.MaximumStacks;
                    }
                }
                else
                {
                    hasSingleInstancePolicy = true;
                    if (definition.MaximumStacks > maximumAllowed)
                    {
                        maximumAllowed = definition.MaximumStacks;
                    }
                }
            }

            if ((hasSingleInstancePolicy && groupDefinitions.Count > 1) ||
                groupDefinitions.Count > maximumAllowed)
            {
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.CorruptData,
                    "Status effect snapshot active instances violate stacking uniqueness bounds.",
                    $"Target={FormatObjectRef(pair.Key.Target)}; EffectKindId='{pair.Key.EffectKindId}'; " +
                    $"ActiveCount={groupDefinitions.Count}."));
            }
        }

        return Result<Unit>.Success(Unit.Value);
    }

    private static Result<StatusEffectInstance> CorruptInstance(string location, string reason)
    {
        return Result<StatusEffectInstance>.Failure(new GsrError(
            ErrorCode.CorruptData,
            "Status effect snapshot contains an invalid instance.",
            $"{location}: {reason}."));
    }

    private static Result<Unit> ValidateApplyRequest(ApplyStatusEffectRequest request)
    {
        Result<Unit> definitionRefResult =
            StatusEffectValidation.ValidateDefinitionRef(request.Definition, "request");
        if (!definitionRefResult.IsSuccess)
        {
            return definitionRefResult;
        }

        if (!StatusEffectValidation.IsValidObjectRef(request.Source))
        {
            return Result<Unit>.Failure(new GsrError(
                ErrorCode.ValidationFailed,
                "Apply status effect source reference is invalid."));
        }

        if (!StatusEffectValidation.IsValidObjectRef(request.Target))
        {
            return Result<Unit>.Failure(new GsrError(
                ErrorCode.ValidationFailed,
                "Apply status effect target reference is invalid."));
        }

        if (request.Source.World != request.Target.World)
        {
            return Result<Unit>.Failure(new GsrError(
                ErrorCode.DomainRejected,
                "Apply status effect source and target must belong to the same world.",
                $"SourceWorld={request.Source.World.High:x16}:{request.Source.World.Low:x16}; " +
                $"TargetWorld={request.Target.World.High:x16}:{request.Target.World.Low:x16}."));
        }

        if (string.IsNullOrWhiteSpace(request.IdempotencyKey.Value))
        {
            return Result<Unit>.Failure(new GsrError(
                ErrorCode.InvalidArgument,
                "Apply status effect idempotency key is empty."));
        }

        return Result<Unit>.Success(Unit.Value);
    }

    private static ApplyIdempotencyEntry CreateIdempotencyEntry(
        ApplyStatusEffectRequest request,
        StatusEffectInstance result)
    {
        return new ApplyIdempotencyEntry(
            request.IdempotencyKey.Value,
            request.Definition,
            request.Source,
            request.Target,
            StatusEffectValidation.CopyPayload(request.Payload),
            request.Causality,
            CopyInstance(result));
    }

    private static ResolvedActive SelectOldest(List<ResolvedActive> existing)
    {
        ResolvedActive best = existing[0];
        for (int index = 1; index < existing.Count; index++)
        {
            if (CompareOldest(existing[index].Instance, best.Instance) < 0)
            {
                best = existing[index];
            }
        }

        return best;
    }

    private static ResolvedActive SelectWeakest(List<ResolvedActive> existing)
    {
        ResolvedActive best = existing[0];
        for (int index = 1; index < existing.Count; index++)
        {
            if (CompareWeakness(existing[index].Instance, best.Instance) < 0)
            {
                best = existing[index];
            }
        }

        return best;
    }

    private static int CompareOldest(StatusEffectInstance left, StatusEffectInstance right)
    {
        int comparison = string.CompareOrdinal(left.AppliedAt.Domain.Value, right.AppliedAt.Domain.Value);
        if (comparison != 0)
        {
            return comparison;
        }

        comparison = left.AppliedAt.Units.CompareTo(right.AppliedAt.Units);
        if (comparison != 0)
        {
            return comparison;
        }

        comparison = left.Version.CompareTo(right.Version);
        return comparison != 0 ? comparison : left.Id.Value.CompareTo(right.Id.Value);
    }

    private static int CompareWeakness(StatusEffectInstance left, StatusEffectInstance right)
    {
        int comparison = left.StackCount.CompareTo(right.StackCount);
        if (comparison != 0)
        {
            return comparison;
        }

        comparison = left.Version.CompareTo(right.Version);
        if (comparison != 0)
        {
            return comparison;
        }

        return CompareOldest(left, right);
    }

    private static int CompareResolvedActive(ResolvedActive left, ResolvedActive right)
        => CompareOldest(left.Instance, right.Instance);

    private static int CompareByExpiryThenId(StatusEffectInstance left, StatusEffectInstance right)
    {
        TimePoint leftExpiry = left.ExpiresAt!.Value;
        TimePoint rightExpiry = right.ExpiresAt!.Value;
        int comparison = string.CompareOrdinal(leftExpiry.Domain.Value, rightExpiry.Domain.Value);
        if (comparison != 0)
        {
            return comparison;
        }

        comparison = leftExpiry.Units.CompareTo(rightExpiry.Units);
        return comparison != 0 ? comparison : left.Id.Value.CompareTo(right.Id.Value);
    }

    private static bool ContainsAny(IReadOnlyList<string> source, IReadOnlyList<string> candidates)
    {
        for (int sourceIndex = 0; sourceIndex < source.Count; sourceIndex++)
        {
            string tag = source[sourceIndex];
            for (int candidateIndex = 0; candidateIndex < candidates.Count; candidateIndex++)
            {
                if (string.Equals(tag, candidates[candidateIndex], StringComparison.Ordinal))
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static bool IsKnownResourceKind(string resourceKindId)
        => string.Equals(resourceKindId, StatusEffectResourceKinds.Modifier, StringComparison.Ordinal)
            || string.Equals(resourceKindId, StatusEffectResourceKinds.Timer, StringComparison.Ordinal)
            || string.Equals(resourceKindId, StatusEffectResourceKinds.Subscription, StringComparison.Ordinal);

    private static int CompareOwnedResources(OwnedResourceKey left, OwnedResourceKey right)
    {
        int comparison = string.CompareOrdinal(left.ResourceKindId, right.ResourceKindId);
        if (comparison != 0)
        {
            return comparison;
        }

        comparison = left.ResourceId.CompareTo(right.ResourceId);
        return comparison != 0 ? comparison : left.OwnerInstanceId.CompareTo(right.OwnerInstanceId);
    }

    private static OwnedResourceKey[] SortOwnedResources(IReadOnlyList<OwnedResourceKey>? resources)
    {
        if (resources is null || resources.Count == 0)
        {
            return Array.Empty<OwnedResourceKey>();
        }

        OwnedResourceKey[] sorted = new OwnedResourceKey[resources.Count];
        for (int index = 0; index < sorted.Length; index++)
        {
            sorted[index] = resources[index];
        }

        Array.Sort(sorted, CompareOwnedResources);
        return sorted;
    }

    private static OwnedResourceKey[] SortOwnedResourcesCopy(OwnedResourceKey[] resources)
    {
        OwnedResourceKey[] sorted = (OwnedResourceKey[])resources.Clone();
        Array.Sort(sorted, CompareOwnedResources);
        return sorted;
    }

    private static IReadOnlyList<OwnedResourceKey> SortOwnedResourcesCopy(IReadOnlyList<OwnedResourceKey> resources)
        => Array.AsReadOnly(SortOwnedResources(resources));

    private static IReadOnlyList<OwnedResourceKey> CopyOwnedResources(IReadOnlyList<OwnedResourceKey> resources)
    {
        if (resources is null || resources.Count == 0)
        {
            return Array.AsReadOnly(Array.Empty<OwnedResourceKey>());
        }

        OwnedResourceKey[] copy = new OwnedResourceKey[resources.Count];
        for (int index = 0; index < copy.Length; index++)
        {
            copy[index] = resources[index];
        }

        return Array.AsReadOnly(copy);
    }

    private static StatusEffectInstance CopyInstance(StatusEffectInstance instance)
    {
        return instance with
        {
            StatePayload = StatusEffectValidation.CopyPayload(instance.StatePayload),
            OwnedResources = SortOwnedResourcesCopy(instance.OwnedResources),
        };
    }

    private static Result<long> NextVersion(long version)
    {
        if (version < 0)
        {
            return Result<long>.Failure(new GsrError(
                ErrorCode.CoreInvariantViolation,
                "Status effect instance version is negative.",
                string.Create(CultureInfo.InvariantCulture, $"Version={version}.")));
        }

        if (version == long.MaxValue)
        {
            return Result<long>.Failure(new GsrError(
                ErrorCode.ValidationFailed,
                "Status effect instance version overflowed Int64.",
                string.Create(CultureInfo.InvariantCulture, $"Version={version}.")));
        }

        return Result<long>.Success(version + 1);
    }

    private bool IsWorldFaultedLocked() => _fault is { WorldFaulted: true };

    private static GsrError WorldFaultedError()
        => new(
            ErrorCode.CoreInvariantViolation,
            "Status effect service is unavailable because a world fault was recorded.");

    private static GsrError CrossDomainError(
        EffectInstanceId effectId,
        TimeDomainId instanceDomain,
        TimeDomainId operationDomain)
        => new(
            ErrorCode.DomainRejected,
            "Status effect operation time domain does not match the instance domain.",
            $"{FormatInstanceId(effectId)}; InstanceDomain='{instanceDomain.Value}'; " +
            $"OperationDomain='{operationDomain.Value}'.");

    private static GsrError SingleInstanceInvariantError(
        ObjectRef target,
        StatusEffectDefinition definition)
        => new(
            ErrorCode.CoreInvariantViolation,
            "Multiple active status effect instances exist for a single-instance stacking policy.",
            $"Target={FormatObjectRef(target)}; EffectKindId='{definition.EffectKindId}'; " +
            $"StackPolicy={definition.StackPolicy}.");

    private static GsrError WithRemovalDiagnostic(
        GsrError error,
        string operation,
        int removedCount,
        EffectInstanceId failedId)
        => new(
            error.Code,
            error.Message,
            $"{error.Detail}; Operation={operation}; RemovedCount={removedCount}; FailedEffectId={failedId.Value.High:x16}:{failedId.Value.Low:x16}.");

    private static GsrError WithRemainingDiagnostic(GsrError error, OwnedResourceKey[] remaining)
    {
        StringBuilder builder = new();
        if (!string.IsNullOrEmpty(error.Detail))
        {
            builder.Append(error.Detail);
            builder.Append("; ");
        }

        builder.Append("RemainingOwnedResources=[");
        for (int index = 0; index < remaining.Length; index++)
        {
            if (index > 0)
            {
                builder.Append(';');
            }

            OwnedResourceKey key = remaining[index];
            builder.Append(key.ResourceKindId);
            builder.Append('/');
            builder.Append(CultureInfo.InvariantCulture, $"{key.ResourceId.High:x16}:{key.ResourceId.Low:x16}");
        }

        builder.Append("].");
        return new GsrError(error.Code, error.Message, builder.ToString());
    }

    private static string FormatDefinitionRef(DefinitionRef reference)
        => StatusEffectValidation.FormatDefinitionRef(reference);

    private static string FormatObjectRef(ObjectRef value)
        => $"{value.World.High:x16}:{value.World.Low:x16}/{value.Kind.Value}/{value.Id.High:x16}:{value.Id.Low:x16}";

    private static string FormatInstanceId(EffectInstanceId id)
        => string.Create(CultureInfo.InvariantCulture, $"EffectId={id.Value.High:x16}:{id.Value.Low:x16}.");

    private sealed class ApplyIdempotencyEntry
    {
        public ApplyIdempotencyEntry(
            string key,
            DefinitionRef definition,
            ObjectRef source,
            ObjectRef target,
            ReadOnlyMemory<byte> payload,
            CausalityId causality,
            StatusEffectInstance result)
        {
            Key = key;
            Definition = definition;
            Source = source;
            Target = target;
            Payload = payload;
            Causality = causality;
            Result = result;
        }

        public string Key { get; }

        public DefinitionRef Definition { get; }

        public ObjectRef Source { get; }

        public ObjectRef Target { get; }

        public ReadOnlyMemory<byte> Payload { get; }

        public CausalityId Causality { get; }

        public StatusEffectInstance Result { get; }

        public bool MatchesRequest(ApplyStatusEffectRequest request)
            => Definition == request.Definition
                && Source == request.Source
                && Target == request.Target
                && Causality == request.Causality
                && Payload.Span.SequenceEqual(request.Payload.Span);
    }

    private sealed class ServiceState
    {
        private ServiceState()
        {
        }

        public Dictionary<EffectInstanceId, StatusEffectInstance> Instances { get; } = new();

        public HashSet<StableId> RemovedTombstones { get; } = new();

        public Dictionary<string, ApplyIdempotencyEntry> Idempotency { get; } =
            new(StringComparer.Ordinal);

        public ulong NextInstanceOrdinal { get; set; }

        public Dictionary<TimeDomainId, long> Watermarks { get; } = new();

        public static ServiceState CreateEmpty() => new();

        public ServiceState Clone()
        {
            ServiceState clone = new()
            {
                NextInstanceOrdinal = NextInstanceOrdinal,
            };
            foreach (KeyValuePair<EffectInstanceId, StatusEffectInstance> pair in Instances)
            {
                clone.Instances.Add(pair.Key, pair.Value);
            }

            foreach (StableId tombstone in RemovedTombstones)
            {
                clone.RemovedTombstones.Add(tombstone);
            }

            foreach (KeyValuePair<string, ApplyIdempotencyEntry> pair in Idempotency)
            {
                clone.Idempotency.Add(pair.Key, pair.Value);
            }

            foreach (KeyValuePair<TimeDomainId, long> pair in Watermarks)
            {
                clone.Watermarks.Add(pair.Key, pair.Value);
            }

            return clone;
        }
    }

    private readonly record struct ResolvedActive(
        StatusEffectInstance Instance,
        StatusEffectDefinition Definition);

    private readonly record struct ActiveGroupKey(
        ObjectRef Target,
        string EffectKindId);

    private sealed record InstallCompletion(
        EffectInstallResult Result,
        IReadOnlyList<OwnedResourceKey> Keys,
        IEffectResourceInstallTransaction Transaction);

    private sealed class StateCommitParticipant : IEffectCommitParticipant
    {
        private readonly StatusEffectService _service;
        private readonly ServiceState _previous;
        private readonly ServiceState _next;

        public StateCommitParticipant(
            StatusEffectService service,
            ServiceState previous,
            ServiceState next)
        {
            _service = service;
            _previous = previous;
            _next = next;
        }

        public string ParticipantId => EffectStateParticipantId;

        public Result<Unit> Commit()
        {
            _service._state = _next;
            return Result<Unit>.Success(Unit.Value);
        }

        public Result<Unit> Undo()
        {
            _service._state = _previous;
            return Result<Unit>.Success(Unit.Value);
        }

        public Result<Unit> Rollback() => Result<Unit>.Success(Unit.Value);
    }

    private sealed class ResourceTransactionCommitParticipant : IEffectCommitParticipant
    {
        private readonly IEffectResourceInstallTransaction _transaction;

        public ResourceTransactionCommitParticipant(IEffectResourceInstallTransaction transaction)
        {
            _transaction = transaction;
        }

        public string ParticipantId => EffectResourcesParticipantId;

        public Result<Unit> Commit() => _transaction.Commit();

        public Result<Unit> Undo()
        {
            Result<Unit> rollback = _transaction.Rollback();
            if (rollback.IsSuccess)
            {
                return rollback;
            }

            return Result<Unit>.Failure(new GsrError(
                ErrorCode.CoreInvariantViolation,
                "Committed status effect resource transaction cannot be undone.",
                rollback.Error.Message));
        }

        public Result<Unit> Rollback() => _transaction.Rollback();
    }

    private sealed class InstanceCleanupSession : IEffectResourceCleanup
    {
        private readonly IEffectResourceCleanup _inner;
        private readonly StableId _ownerInstanceId;
        private readonly HashSet<OwnedResourceKey> _owned;
        private readonly HashSet<OwnedResourceKey> _removed = new();

        public InstanceCleanupSession(
            IEffectResourceCleanup inner,
            StableId ownerInstanceId,
            OwnedResourceKey[] owned)
        {
            _inner = inner;
            _ownerInstanceId = ownerInstanceId;
            _owned = new HashSet<OwnedResourceKey>(owned);
        }

        public bool IsRemoved(OwnedResourceKey key) => _removed.Contains(key);

        public Result<Unit> Remove(OwnedResourceKey key)
        {
            if (key.OwnerInstanceId != _ownerInstanceId)
            {
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.OwnershipConflict,
                    "Effect cleanup cannot remove a resource owned by another instance.",
                    $"Owner={key.OwnerInstanceId.High:x16}:{key.OwnerInstanceId.Low:x16}."));
            }

            if (key.ResourceId.IsEmpty ||
                string.IsNullOrWhiteSpace(key.ResourceKindId) ||
                !IsKnownResourceKind(key.ResourceKindId))
            {
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.ValidationFailed,
                    "Effect cleanup resource key is malformed."));
            }

            if (_removed.Contains(key))
            {
                return Result<Unit>.Success(Unit.Value);
            }

            if (!_owned.Contains(key))
            {
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.OwnershipConflict,
                    "Effect cleanup cannot remove a resource that is not in the instance owned resource list.",
                    $"ResourceKindId='{key.ResourceKindId}'."));
            }

            Result<Unit> result;
            try
            {
                result = _inner.Remove(key);
            }
            catch (Exception exception) when (exception is not OutOfMemoryException)
            {
                result = Result<Unit>.Failure(new GsrError(
                    ErrorCode.InternalError,
                    "Effect resource cleanup port threw an exception.",
                    $"ResourceKindId='{key.ResourceKindId}'; {exception.GetType().Name}: {exception.Message}"));
            }

            if (result.IsSuccess)
            {
                _removed.Add(key);
            }

            return result;
        }
    }
}
