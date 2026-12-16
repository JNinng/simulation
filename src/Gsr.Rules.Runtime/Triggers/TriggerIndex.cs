using System.Runtime.CompilerServices;
using System.Buffers.Binary;
using System.Globalization;
using Gsr.Abstractions.Definitions;
using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Lifecycle;
using Gsr.Abstractions.Messages;
using Gsr.Abstractions.Results;
using Gsr.Abstractions.Serialization;
using Gsr.Rules.Abstractions;
using Gsr.Rules.Runtime.Instances;

namespace Gsr.Rules.Runtime.Triggers;

/// <summary>
/// Strongly typed resolver for rule definitions used when rebuilding trigger indexes from persisted rule
/// instances. Implementations return the exact typed definition pinned by <see cref="DefinitionRef"/> or an
/// explicit failure; they are consulted only during restore/reindex operations and are never stored by the index.
/// </summary>
public interface IRuleDefinitionLookup
{
    Result<RuleDefinition> Get(DefinitionRef definition);
}

/// <summary>
/// Stable trigger kind identifiers for the built-in non-event trigger sources. Any other kind identifier,
/// including <see cref="EventType"/>, is treated as an event trigger kind routed by kind, payload schema, and
/// payload schema version.
/// </summary>
public static class RuleTriggerKinds
{
    public const string EventType = "gsr.events.event-type";
    public const string DependencyPrefix = "gsr.rule.dependency.";
    public const string RelationType = "gsr.relations.relation-type";
    public const string SpatialPlan = "gsr.spatial.plan";
    public const string Timer = "gsr.time.timer";
    public const string Explicit = "gsr.rule.explicit";

    /// <summary>Maps a dependency kind to its namespace-qualified trigger kind identifier.</summary>
    public static TriggerKindId ForDependency(RuleDependencyKind kind)
    {
        string suffix = kind switch
        {
            RuleDependencyKind.Attribute => "attribute",
            RuleDependencyKind.Field => "field",
            RuleDependencyKind.Relation => "relation",
            RuleDependencyKind.Tag => "tag",
            RuleDependencyKind.Spatial => "spatial",
            RuleDependencyKind.Event => "event",
            RuleDependencyKind.Timer => "timer",
            RuleDependencyKind.Global => "global",
            _ => ((byte)kind).ToString(CultureInfo.InvariantCulture),
        };
        return new TriggerKindId(DependencyPrefix + suffix);
    }

    /// <summary>Recognizes one of the built-in dependency trigger kind identifiers.</summary>
    public static bool TryGetDependencyKind(TriggerKindId kind, out RuleDependencyKind dependencyKind)
    {
        switch (kind.Value)
        {
            case DependencyPrefix + "attribute":
                dependencyKind = RuleDependencyKind.Attribute;
                return true;
            case DependencyPrefix + "field":
                dependencyKind = RuleDependencyKind.Field;
                return true;
            case DependencyPrefix + "relation":
                dependencyKind = RuleDependencyKind.Relation;
                return true;
            case DependencyPrefix + "tag":
                dependencyKind = RuleDependencyKind.Tag;
                return true;
            case DependencyPrefix + "spatial":
                dependencyKind = RuleDependencyKind.Spatial;
                return true;
            case DependencyPrefix + "event":
                dependencyKind = RuleDependencyKind.Event;
                return true;
            case DependencyPrefix + "timer":
                dependencyKind = RuleDependencyKind.Timer;
                return true;
            case DependencyPrefix + "global":
                dependencyKind = RuleDependencyKind.Global;
                return true;
            default:
                dependencyKind = default;
                return false;
        }
    }
}

/// <summary>
/// Strongly typed canonical factories for built-in trigger plans. Timer plans encode a single little-endian
/// 64-bit due-units value in <see cref="TriggerPlan.Parameters"/> and carry the time domain in
/// <see cref="TriggerPlan.Schema"/>; other non-event plans carry their namespaced key in
/// <see cref="TriggerPlan.Schema"/>.
/// </summary>
public static class RuleTriggerPlans
{
    public static TriggerPlan Event(
        TriggerKindId kind,
        SchemaId payloadSchema,
        int payloadSchemaVersion,
        ReadOnlyMemory<byte> parameters = default)
    {
        return new TriggerPlan(kind, payloadSchema, payloadSchemaVersion, parameters);
    }

    public static TriggerPlan Event(
        SchemaId payloadSchema,
        int payloadSchemaVersion,
        ReadOnlyMemory<byte> parameters = default)
    {
        return Event(
            new TriggerKindId(RuleTriggerKinds.EventType),
            payloadSchema,
            payloadSchemaVersion,
            parameters);
    }

    public static TriggerPlan Dependency(
        RuleDependencyKey dependency,
        ReadOnlyMemory<byte> parameters = default)
    {
        return new TriggerPlan(
            RuleTriggerKinds.ForDependency(dependency.Kind),
            new SchemaId(dependency.NamespacedKey),
            1,
            parameters);
    }

    public static TriggerPlan RelationType(
        string relationTypeId,
        ReadOnlyMemory<byte> parameters = default)
    {
        return new TriggerPlan(
            new TriggerKindId(RuleTriggerKinds.RelationType),
            new SchemaId(relationTypeId),
            1,
            parameters);
    }

    public static TriggerPlan SpatialPlan(
        string spatialPlanId,
        ReadOnlyMemory<byte> parameters = default)
    {
        return new TriggerPlan(
            new TriggerKindId(RuleTriggerKinds.SpatialPlan),
            new SchemaId(spatialPlanId),
            1,
            parameters);
    }

    public static TriggerPlan Timer(TimeDomainId domain, long dueUnits)
    {
        byte[] parameters = new byte[sizeof(long)];
        BinaryPrimitives.WriteInt64LittleEndian(parameters, dueUnits);
        return new TriggerPlan(
            new TriggerKindId(RuleTriggerKinds.Timer),
            new SchemaId(domain.Value),
            1,
            parameters);
    }

    public static TriggerPlan Explicit(
        string explicitTriggerKey,
        ReadOnlyMemory<byte> parameters = default)
    {
        return new TriggerPlan(
            new TriggerKindId(RuleTriggerKinds.Explicit),
            new SchemaId(explicitTriggerKey),
            1,
            parameters);
    }
}

/// <summary>Strongly typed canonical factories for built-in trigger signals.</summary>
public static class RuleTriggerSignals
{
    public static TriggerSignal Event(
        TriggerKindId kind,
        long simulationTick,
        TimePoint? time,
        EventId? eventId,
        SchemaId payloadSchema,
        int payloadSchemaVersion,
        ReadOnlyMemory<byte> payload,
        ObjectRef? subject,
        CausalityId causality)
    {
        return new TriggerSignal(
            kind,
            simulationTick,
            time,
            eventId,
            payloadSchema,
            payloadSchemaVersion,
            payload,
            subject,
            causality);
    }

    public static TriggerSignal Dependency(
        RuleDependencyKey dependency,
        long simulationTick,
        ObjectRef? subject = null,
        CausalityId causality = default)
    {
        return new TriggerSignal(
            RuleTriggerKinds.ForDependency(dependency.Kind),
            simulationTick,
            null,
            null,
            new SchemaId(dependency.NamespacedKey),
            1,
            ReadOnlyMemory<byte>.Empty,
            subject,
            causality);
    }

    public static TriggerSignal RelationType(
        string relationTypeId,
        long simulationTick,
        ObjectRef? subject = null,
        CausalityId causality = default)
    {
        return new TriggerSignal(
            new TriggerKindId(RuleTriggerKinds.RelationType),
            simulationTick,
            null,
            null,
            new SchemaId(relationTypeId),
            1,
            ReadOnlyMemory<byte>.Empty,
            subject,
            causality);
    }

    public static TriggerSignal SpatialPlan(
        string spatialPlanId,
        long simulationTick,
        ObjectRef? subject = null,
        CausalityId causality = default)
    {
        return new TriggerSignal(
            new TriggerKindId(RuleTriggerKinds.SpatialPlan),
            simulationTick,
            null,
            null,
            new SchemaId(spatialPlanId),
            1,
            ReadOnlyMemory<byte>.Empty,
            subject,
            causality);
    }

    public static TriggerSignal Timer(
        TimeDomainId domain,
        long dueUnits,
        long simulationTick,
        ObjectRef? subject = null,
        CausalityId causality = default)
    {
        return new TriggerSignal(
            new TriggerKindId(RuleTriggerKinds.Timer),
            simulationTick,
            new TimePoint(domain, dueUnits),
            null,
            new SchemaId(domain.Value),
            1,
            ReadOnlyMemory<byte>.Empty,
            subject,
            causality);
    }

    public static TriggerSignal Explicit(
        string explicitTriggerKey,
        long simulationTick,
        ObjectRef? subject = null,
        CausalityId causality = default)
    {
        return new TriggerSignal(
            new TriggerKindId(RuleTriggerKinds.Explicit),
            simulationTick,
            null,
            null,
            new SchemaId(explicitTriggerKey),
            1,
            ReadOnlyMemory<byte>.Empty,
            subject,
            causality);
    }
}

/// <summary>
/// Thread-safe multi-source trigger index. Subscriptions are indexed by event kind/schema/version, dependency
/// key (dependency kind and namespaced key), relation type identifier, spatial plan identifier, timer
/// domain and due units, or explicit trigger key. <see cref="FindCandidates"/> returns a deterministically
/// sorted, deduplicated read-only list of <see cref="StableId"/> values and never mutates the signal.
/// <para>
/// The index is derived state: it stores only strongly typed routing keys, stable subscription keys, and trigger
/// plan metadata, never delegates. When constructed with a rule instance store and optional definition provider,
/// <see cref="Subscribe"/> validates that the subscriber exists, is active, and is not pinned to a stale
/// definition, and <see cref="ValidateConsistency"/> verifies index state against the store.
/// </para>
/// </summary>
public sealed class TriggerIndex : ITriggerIndex
{
    private static readonly IReadOnlyList<StableId> EmptyCandidates =
        Array.AsReadOnly(Array.Empty<StableId>());

    private readonly object _sync = new();
    private readonly IRuleInstanceStore? _instanceStore;
    private readonly IDefinitionProvider? _definitionProvider;
    private IndexState _state = new();

    /// <summary>
    /// Creates an index. Optional <paramref name="instanceStore"/> and <paramref name="definitionProvider"/>
    /// enable subscriber existence, active-state, and stale-definition diagnostics plus consistency validation.
    /// </summary>
    public TriggerIndex(
        IRuleInstanceStore? instanceStore = null,
        IDefinitionProvider? definitionProvider = null)
    {
        _instanceStore = instanceStore;
        _definitionProvider = definitionProvider;
    }

    /// <summary>
    /// Registers one trigger subscription for a rule instance. Re-registering the identical stable subscription
    /// key and plan is idempotent; reusing a stable subscription key with a different plan fails with
    /// <see cref="ErrorCode.DuplicateIdentity"/>. All validation completes before the index is mutated.
    /// </summary>
    public Result<Unit> Subscribe(StableId ruleInstanceId, TriggerSubscription subscription)
    {
        if (ruleInstanceId.IsEmpty)
        {
            return Result<Unit>.Failure(new GsrError(
                ErrorCode.InvalidArgument,
                "Rule instance identifier is empty."));
        }

        if (subscription is null)
        {
            return Result<Unit>.Failure(new GsrError(
                ErrorCode.InvalidArgument,
                "Trigger subscription is null."));
        }

        if (subscription.Plan is null)
        {
            return Result<Unit>.Failure(new GsrError(
                ErrorCode.InvalidArgument,
                "Trigger subscription plan is null."));
        }

        if (string.IsNullOrWhiteSpace(subscription.StableSubscriptionKey))
        {
            return Result<Unit>.Failure(new GsrError(
                ErrorCode.ValidationFailed,
                "Stable subscription key is empty."));
        }

        Result<TriggerRoute> routeResult = ResolveRoute(subscription.Plan);
        if (!routeResult.IsSuccess)
        {
            return Result<Unit>.Failure(routeResult.Error);
        }

        Result<Unit> subscriberResult = ValidateSubscriber(ruleInstanceId);
        if (!subscriberResult.IsSuccess)
        {
            return subscriberResult;
        }

        lock (_sync)
        {
            SubscriptionAddResult addResult = _state.AddSubscription(
                ruleInstanceId,
                subscription,
                routeResult.Value,
                isActiveWhenNew: true);
            switch (addResult)
            {
                case SubscriptionAddResult.Added:
                case SubscriptionAddResult.AlreadyPresent:
                    return Result<Unit>.Success(Unit.Value);
                case SubscriptionAddResult.DuplicateConflict:
                    return Result<Unit>.Failure(new GsrError(
                        ErrorCode.DuplicateIdentity,
                        "Stable subscription key is already registered with a different trigger plan.",
                        $"InstanceId={ruleInstanceId.High}:{ruleInstanceId.Low}; " +
                        $"StableSubscriptionKey={subscription.StableSubscriptionKey}."));
                default:
                    return Result<Unit>.Failure(new GsrError(
                        ErrorCode.CoreInvariantViolation,
                        "Trigger subscription add result is not defined."));
            }
        }
    }

    /// <summary>
    /// Removes one subscription by its instance-scoped stable key. Removing an unknown instance or key is
    /// idempotent and succeeds without side effects.
    /// </summary>
    public Result<Unit> Unsubscribe(StableId ruleInstanceId, string stableSubscriptionKey)
    {
        if (ruleInstanceId.IsEmpty)
        {
            return Result<Unit>.Failure(new GsrError(
                ErrorCode.InvalidArgument,
                "Rule instance identifier is empty."));
        }

        if (string.IsNullOrWhiteSpace(stableSubscriptionKey))
        {
            return Result<Unit>.Failure(new GsrError(
                ErrorCode.InvalidArgument,
                "Stable subscription key is empty."));
        }

        lock (_sync)
        {
            _state.RemoveSubscription(ruleInstanceId, stableSubscriptionKey);
        }

        return Result<Unit>.Success(Unit.Value);
    }

    /// <summary>
    /// Returns candidate rule instance identifiers for the supplied trigger signal in ascending
    /// <see cref="StableId"/> order without duplicates. Unknown trigger kinds, empty identifiers, malformed
    /// signals, or unmatched keys return an empty list without throwing.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public IReadOnlyList<StableId> FindCandidates(in TriggerSignal signal)
    {
        if (signal is null)
        {
            return EmptyCandidates;
        }

        if (!TryResolveSignalRoute(signal, out TriggerRoute? route) || route is null)
        {
            return EmptyCandidates;
        }

        lock (_sync)
        {
            switch (route)
            {
                case EventRoute eventRoute:
                    return FindCandidates(_state.EventIndex, eventRoute.Key);
                case DependencyRoute dependencyRoute:
                    return FindCandidates(_state.DependencyIndex, dependencyRoute.Key);
                case RelationTypeRoute relationRoute:
                    return FindCandidates(_state.RelationTypeIndex, relationRoute.RelationTypeId);
                case SpatialPlanRoute spatialRoute:
                    return FindCandidates(_state.SpatialPlanIndex, spatialRoute.SpatialPlanId);
                case TimerRoute timerRoute:
                    return FindCandidates(_state.TimerIndex, timerRoute.Key);
                case ExplicitRoute explicitRoute:
                    return FindCandidates(_state.ExplicitIndex, explicitRoute.ExplicitTriggerKey);
                default:
                    return EmptyCandidates;
            }
        }
    }

    /// <summary>
    /// Temporarily removes all active subscriptions for an instance from route lookup while retaining their
    /// metadata so <see cref="ResumeInstance"/> can deterministically restore them. Idempotent.
    /// </summary>
    public Result<Unit> SuspendInstance(StableId ruleInstanceId)
    {
        if (ruleInstanceId.IsEmpty)
        {
            return Result<Unit>.Failure(new GsrError(
                ErrorCode.InvalidArgument,
                "Rule instance identifier is empty."));
        }

        lock (_sync)
        {
            _state.SuspendInstance(ruleInstanceId);
        }

        return Result<Unit>.Success(Unit.Value);
    }

    /// <summary>Restores route indexing for a suspended instance. Idempotent.</summary>
    public Result<Unit> ResumeInstance(StableId ruleInstanceId)
    {
        if (ruleInstanceId.IsEmpty)
        {
            return Result<Unit>.Failure(new GsrError(
                ErrorCode.InvalidArgument,
                "Rule instance identifier is empty."));
        }

        lock (_sync)
        {
            _state.ResumeInstance(ruleInstanceId);
        }

        return Result<Unit>.Success(Unit.Value);
    }

    /// <summary>
    /// Permanently removes an instance and all of its subscription metadata from the index. Idempotent.
    /// </summary>
    public Result<Unit> RemoveInstance(StableId ruleInstanceId)
    {
        if (ruleInstanceId.IsEmpty)
        {
            return Result<Unit>.Failure(new GsrError(
                ErrorCode.InvalidArgument,
                "Rule instance identifier is empty."));
        }

        lock (_sync)
        {
            _state.RemoveInstance(ruleInstanceId);
        }

        return Result<Unit>.Success(Unit.Value);
    }

    /// <summary>
    /// Atomically rebuilds the entire index from active and suspended rule instances in the supplied store.
    /// Trigger subscriptions are derived deterministically from each resolved definition's trigger list, and the
    /// persisted subscription owned-resource keys on each record are verified to match exactly. Validation
    /// failures leave the previous index untouched; success replaces the previous index completely.
    /// </summary>
    public Result<Unit> RestoreFromInstances(
        RuleInstanceStore instances,
        IRuleDefinitionLookup definitions)
    {
        if (instances is null)
        {
            return Result<Unit>.Failure(new GsrError(
                ErrorCode.InvalidArgument,
                "Rule instance store is null."));
        }

        if (definitions is null)
        {
            return Result<Unit>.Failure(new GsrError(
                ErrorCode.InvalidArgument,
                "Rule definition lookup is null."));
        }

        IReadOnlyList<RuleInstanceRecord> records = instances.GetAll();
        IndexState restored = new();
        for (int recordIndex = 0; recordIndex < records.Count; recordIndex++)
        {
            RuleInstanceRecord record = records[recordIndex];
            if (record.State != RuleInstanceState.Active &&
                record.State != RuleInstanceState.Suspended)
            {
                continue;
            }

            Result<RuleInstanceState> restoredState = RestoreInstance(
                record,
                definitions,
                restored);
            if (!restoredState.IsSuccess)
            {
                return Result<Unit>.Failure(restoredState.Error);
            }
        }

        lock (_sync)
        {
            _state = restored;
        }

        return Result<Unit>.Success(Unit.Value);
    }

    /// <summary>
    /// Validates internal route invariants and, when a store/definition provider is injected, verifies that
    /// indexed instances still exist with matching active/suspended states and fresh definitions.
    /// </summary>
    public Result<Unit> ValidateConsistency()
    {
        lock (_sync)
        {
            foreach (KeyValuePair<StableId, InstanceSubscriptions> pair in _state.Instances)
            {
                StableId instanceId = pair.Key;
                InstanceSubscriptions instance = pair.Value;
                if (_instanceStore is not null)
                {
                    Result<RuleInstanceRecord> get = _instanceStore.Get(instanceId);
                    if (!get.IsSuccess)
                    {
                        return Result<Unit>.Failure(new GsrError(
                            ErrorCode.ValidationFailed,
                            "Trigger index references a rule instance that is missing from the store.",
                            $"InstanceId={instanceId.High}:{instanceId.Low}."));
                    }

                    RuleInstanceRecord record = get.Value;
                    RuleInstanceState expectedState = instance.IsActive
                        ? RuleInstanceState.Active
                        : RuleInstanceState.Suspended;
                    if (record.State != expectedState)
                    {
                        return Result<Unit>.Failure(new GsrError(
                            ErrorCode.InvalidState,
                            "Trigger index active state does not match the rule instance state.",
                            $"InstanceId={instanceId.High}:{instanceId.Low}; " +
                            $"IndexActive={instance.IsActive}; InstanceState={record.State}."));
                    }

                    Result<Unit> definitionResult = ValidateDefinitionFresh(record.Definition);
                    if (!definitionResult.IsSuccess)
                    {
                        return definitionResult;
                    }
                }
            }

            long expectedEvent = CountActiveSubscriptions(RouteSourceKind.Event);
            long expectedDependency = CountActiveSubscriptions(RouteSourceKind.Dependency);
            long expectedRelation = CountActiveSubscriptions(RouteSourceKind.RelationType);
            long expectedSpatial = CountActiveSubscriptions(RouteSourceKind.SpatialPlan);
            long expectedTimer = CountActiveSubscriptions(RouteSourceKind.Timer);
            long expectedExplicit = CountActiveSubscriptions(RouteSourceKind.Explicit);

            Result<long> eventResult = ValidateRouteTable(_state.EventIndex, _state.Instances);
            Result<long> dependencyResult = ValidateRouteTable(_state.DependencyIndex, _state.Instances);
            Result<long> relationResult = ValidateRouteTable(_state.RelationTypeIndex, _state.Instances);
            Result<long> spatialResult = ValidateRouteTable(_state.SpatialPlanIndex, _state.Instances);
            Result<long> timerResult = ValidateRouteTable(_state.TimerIndex, _state.Instances);
            Result<long> explicitResult = ValidateRouteTable(_state.ExplicitIndex, _state.Instances);
            if (!eventResult.IsSuccess)
            {
                return Result<Unit>.Failure(eventResult.Error);
            }

            if (!dependencyResult.IsSuccess)
            {
                return Result<Unit>.Failure(dependencyResult.Error);
            }

            if (!relationResult.IsSuccess)
            {
                return Result<Unit>.Failure(relationResult.Error);
            }

            if (!spatialResult.IsSuccess)
            {
                return Result<Unit>.Failure(spatialResult.Error);
            }

            if (!timerResult.IsSuccess)
            {
                return Result<Unit>.Failure(timerResult.Error);
            }

            if (!explicitResult.IsSuccess)
            {
                return Result<Unit>.Failure(explicitResult.Error);
            }

            if (eventResult.Value != expectedEvent ||
                dependencyResult.Value != expectedDependency ||
                relationResult.Value != expectedRelation ||
                spatialResult.Value != expectedSpatial ||
                timerResult.Value != expectedTimer ||
                explicitResult.Value != expectedExplicit)
            {
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.CoreInvariantViolation,
                    "Trigger index route totals do not match subscription metadata.",
                    string.Create(
                        CultureInfo.InvariantCulture,
                        $"Event={eventResult.Value}/{expectedEvent}; Dependency={dependencyResult.Value}/{expectedDependency}; " +
                        $"Relation={relationResult.Value}/{expectedRelation}; Spatial={spatialResult.Value}/{expectedSpatial}; " +
                        $"Timer={timerResult.Value}/{expectedTimer}; Explicit={explicitResult.Value}/{expectedExplicit}.")));
            }
        }

        return Result<Unit>.Success(Unit.Value);
    }

    private static Result<RuleInstanceState> RestoreInstance(
        RuleInstanceRecord record,
        IRuleDefinitionLookup definitions,
        IndexState restored)
    {
        Result<RuleDefinition> definitionResult = definitions.Get(record.Definition);
        if (!definitionResult.IsSuccess)
        {
            return Result<RuleInstanceState>.Failure(definitionResult.Error);
        }

        RuleDefinition? definition = definitionResult.Value;
        if (definition is null)
        {
            return Result<RuleInstanceState>.Failure(new GsrError(
                ErrorCode.NotFound,
                "Rule definition lookup returned a null definition.",
                FormatInstance(record.InstanceId)));
        }

        if (definition.Definition != record.Definition)
        {
            return Result<RuleInstanceState>.Failure(new GsrError(
                ErrorCode.ValidationFailed,
                "Rule definition lookup returned a stale or mismatched definition reference.",
                $"{FormatInstance(record.InstanceId)} Expected={FormatDefinition(record.Definition)}; " +
                $"Actual={FormatDefinition(definition.Definition)}."));
        }

        IReadOnlyList<TriggerPlan>? triggers = definition.Triggers;
        if (triggers is null)
        {
            return Result<RuleInstanceState>.Failure(new GsrError(
                ErrorCode.CorruptData,
                "Rule definition trigger list is null.",
                FormatInstance(record.InstanceId)));
        }

        List<OwnedResourceKey> expectedOwned = new();
        List<TriggerSubscription> subscriptions = new();
        List<TriggerRoute> routes = new();
        for (int ordinal = 0; ordinal < triggers.Count; ordinal++)
        {
            TriggerPlan? plan = triggers[ordinal];
            if (plan is null)
            {
                return Result<RuleInstanceState>.Failure(new GsrError(
                    ErrorCode.CorruptData,
                    "Rule definition contains a null trigger plan.",
                    string.Create(
                        CultureInfo.InvariantCulture,
                        $"{FormatInstance(record.InstanceId)} Ordinal={ordinal}.")));
            }

            Result<string> stableKeyResult =
                RuleOwnedResourceKeys.CreateStableTriggerSubscriptionKey(ordinal, plan);
            if (!stableKeyResult.IsSuccess)
            {
                return Result<RuleInstanceState>.Failure(new GsrError(
                    ErrorCode.CorruptData,
                    "Rule definition trigger plan cannot produce a stable subscription key.",
                    stableKeyResult.Error.Message));
            }

            Result<TriggerRoute> routeResult = ResolveRoute(plan);
            if (!routeResult.IsSuccess)
            {
                return Result<RuleInstanceState>.Failure(new GsrError(
                    ErrorCode.CorruptData,
                    "Rule definition trigger plan is invalid for trigger indexing.",
                    routeResult.Error.Message));
            }

            Result<OwnedResourceKey> ownedResult =
                RuleOwnedResourceKeys.CreateSubscriptionKey(record.InstanceId, stableKeyResult.Value);
            if (!ownedResult.IsSuccess)
            {
                return Result<RuleInstanceState>.Failure(new GsrError(
                    ErrorCode.CorruptData,
                    "Rule definition trigger subscription cannot produce an owned resource key.",
                    ownedResult.Error.Message));
            }

            subscriptions.Add(new TriggerSubscription(plan, stableKeyResult.Value));
            routes.Add(routeResult.Value);
            expectedOwned.Add(ownedResult.Value);
        }

        Result<Unit> ledgerResult = ValidateSubscriptionLedger(record, expectedOwned);
        if (!ledgerResult.IsSuccess)
        {
            return Result<RuleInstanceState>.Failure(ledgerResult.Error);
        }

        if (subscriptions.Count == 0)
        {
            return Result<RuleInstanceState>.Success(record.State);
        }

        bool isActive = record.State == RuleInstanceState.Active;
        restored.EnsureInstance(record.InstanceId, isActive);
        for (int index = 0; index < subscriptions.Count; index++)
        {
            SubscriptionAddResult addResult = restored.AddSubscription(
                record.InstanceId,
                subscriptions[index],
                routes[index],
                isActiveWhenNew: isActive);
            if (addResult == SubscriptionAddResult.DuplicateConflict)
            {
                return Result<RuleInstanceState>.Failure(new GsrError(
                    ErrorCode.CorruptData,
                    "Rule definition produces duplicate stable subscription keys.",
                    FormatInstance(record.InstanceId)));
            }
        }

        return Result<RuleInstanceState>.Success(record.State);
    }

    private static Result<Unit> ValidateSubscriptionLedger(
        RuleInstanceRecord record,
        IReadOnlyList<OwnedResourceKey> expectedOwned)
    {
        HashSet<OwnedResourceKey> expected = new(expectedOwned.Count);
        for (int index = 0; index < expectedOwned.Count; index++)
        {
            expected.Add(expectedOwned[index]);
        }

        HashSet<OwnedResourceKey> actual = new();
        IReadOnlyList<OwnedResourceKey> resources = record.OwnedResources;
        for (int index = 0; index < resources.Count; index++)
        {
            OwnedResourceKey resource = resources[index];
            if (string.Equals(
                    resource.ResourceKindId,
                    RuleOwnedResourceKeys.SubscriptionResourceKindId,
                    StringComparison.Ordinal))
            {
                actual.Add(resource);
            }
        }

        if (actual.Count != expected.Count || !actual.SetEquals(expected))
        {
            return Result<Unit>.Failure(new GsrError(
                ErrorCode.CorruptData,
                "Rule instance owned subscription resources do not match its definition triggers.",
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"{FormatInstance(record.InstanceId)} ExpectedCount={expected.Count}; ActualCount={actual.Count}.")));
        }

        return Result<Unit>.Success(Unit.Value);
    }

    private Result<Unit> ValidateSubscriber(StableId ruleInstanceId)
    {
        if (_instanceStore is null)
        {
            return Result<Unit>.Success(Unit.Value);
        }

        Result<RuleInstanceRecord> get = _instanceStore.Get(ruleInstanceId);
        if (!get.IsSuccess)
        {
            return Result<Unit>.Failure(get.Error);
        }

        RuleInstanceRecord record = get.Value;
        if (record.State != RuleInstanceState.Active)
        {
            return Result<Unit>.Failure(new GsrError(
                ErrorCode.InvalidState,
                "Rule instance must be active before trigger subscriptions are registered.",
                $"{FormatInstance(ruleInstanceId)} State={record.State}."));
        }

        return ValidateDefinitionFresh(record.Definition);
    }

    private Result<Unit> ValidateDefinitionFresh(DefinitionRef definition)
    {
        if (_definitionProvider is null)
        {
            return Result<Unit>.Success(Unit.Value);
        }

        Result<DefinitionRef> active = _definitionProvider.Resolve(definition.Id);
        if (!active.IsSuccess)
        {
            return Result<Unit>.Failure(active.Error);
        }

        if (active.Value != definition)
        {
            return Result<Unit>.Failure(new GsrError(
                ErrorCode.ValidationFailed,
                "Rule instance definition is stale.",
                $"Expected={FormatDefinition(definition)}; Active={FormatDefinition(active.Value)}."));
        }

        return Result<Unit>.Success(Unit.Value);
    }

    private static Result<TriggerRoute> ResolveRoute(TriggerPlan plan)
    {
        if (plan is null)
        {
            return Result<TriggerRoute>.Failure(new GsrError(
                ErrorCode.InvalidArgument,
                "Trigger plan is null."));
        }

        string kindValue = plan.Kind.Value;
        if (string.IsNullOrWhiteSpace(kindValue))
        {
            return Result<TriggerRoute>.Failure(new GsrError(
                ErrorCode.ValidationFailed,
                "Trigger plan kind is empty."));
        }

        if (string.IsNullOrWhiteSpace(plan.Schema.Value))
        {
            return Result<TriggerRoute>.Failure(new GsrError(
                ErrorCode.ValidationFailed,
                "Trigger plan schema or key is empty.",
                $"Kind={kindValue}."));
        }

        if (plan.SchemaVersion <= 0)
        {
            return Result<TriggerRoute>.Failure(new GsrError(
                ErrorCode.ValidationFailed,
                "Trigger plan schema version must be positive.",
                $"Kind={kindValue}; SchemaVersion={plan.SchemaVersion}."));
        }

        if (string.Equals(kindValue, RuleTriggerKinds.Timer, StringComparison.Ordinal))
        {
            if (plan.Parameters.Length != sizeof(long))
            {
                return Result<TriggerRoute>.Failure(new GsrError(
                    ErrorCode.ValidationFailed,
                    "Timer trigger plan parameters must encode exactly one 64-bit due-units value.",
                    $"Length={plan.Parameters.Length}."));
            }

            long dueUnits = BinaryPrimitives.ReadInt64LittleEndian(plan.Parameters.Span);
            if (dueUnits < 0)
            {
                return Result<TriggerRoute>.Failure(new GsrError(
                    ErrorCode.ValidationFailed,
                    "Timer trigger plan due units must be non-negative.",
                    string.Create(CultureInfo.InvariantCulture, $"DueUnits={dueUnits}.")));
            }

            return Result<TriggerRoute>.Success(new TimerRoute(
                new TimerRouteKey(new TimeDomainId(plan.Schema.Value), dueUnits)));
        }

        if (string.Equals(kindValue, RuleTriggerKinds.RelationType, StringComparison.Ordinal))
        {
            return Result<TriggerRoute>.Success(new RelationTypeRoute(plan.Schema.Value));
        }

        if (string.Equals(kindValue, RuleTriggerKinds.SpatialPlan, StringComparison.Ordinal))
        {
            return Result<TriggerRoute>.Success(new SpatialPlanRoute(plan.Schema.Value));
        }

        if (string.Equals(kindValue, RuleTriggerKinds.Explicit, StringComparison.Ordinal))
        {
            return Result<TriggerRoute>.Success(new ExplicitRoute(plan.Schema.Value));
        }

        if (RuleTriggerKinds.TryGetDependencyKind(plan.Kind, out RuleDependencyKind dependencyKind))
        {
            return Result<TriggerRoute>.Success(new DependencyRoute(
                new DependencyRouteKey(dependencyKind, plan.Schema.Value)));
        }

        if (kindValue.StartsWith(RuleTriggerKinds.DependencyPrefix, StringComparison.Ordinal))
        {
            return Result<TriggerRoute>.Failure(new GsrError(
                ErrorCode.ValidationFailed,
                "Dependency trigger kind is not defined.",
                $"Kind={kindValue}."));
        }

        return Result<TriggerRoute>.Success(new EventRoute(
            new EventRouteKey(plan.Kind, plan.Schema, plan.SchemaVersion)));
    }

    private static bool TryResolveSignalRoute(TriggerSignal signal, out TriggerRoute? route)
    {
        route = null;
        string kindValue = signal.Kind.Value;
        if (string.IsNullOrWhiteSpace(kindValue))
        {
            return false;
        }

        if (string.Equals(kindValue, RuleTriggerKinds.Timer, StringComparison.Ordinal))
        {
            if (signal.Time is not { } time ||
                string.IsNullOrWhiteSpace(time.Domain.Value) ||
                time.Units < 0)
            {
                return false;
            }

            route = new TimerRoute(new TimerRouteKey(time.Domain, time.Units));
            return true;
        }

        if (string.IsNullOrWhiteSpace(signal.PayloadSchema.Value) ||
            signal.PayloadSchemaVersion <= 0)
        {
            return false;
        }

        if (string.Equals(kindValue, RuleTriggerKinds.RelationType, StringComparison.Ordinal))
        {
            route = new RelationTypeRoute(signal.PayloadSchema.Value);
            return true;
        }

        if (string.Equals(kindValue, RuleTriggerKinds.SpatialPlan, StringComparison.Ordinal))
        {
            route = new SpatialPlanRoute(signal.PayloadSchema.Value);
            return true;
        }

        if (string.Equals(kindValue, RuleTriggerKinds.Explicit, StringComparison.Ordinal))
        {
            route = new ExplicitRoute(signal.PayloadSchema.Value);
            return true;
        }

        if (RuleTriggerKinds.TryGetDependencyKind(signal.Kind, out RuleDependencyKind dependencyKind))
        {
            route = new DependencyRoute(
                new DependencyRouteKey(dependencyKind, signal.PayloadSchema.Value));
            return true;
        }

        if (kindValue.StartsWith(RuleTriggerKinds.DependencyPrefix, StringComparison.Ordinal))
        {
            return false;
        }

        route = new EventRoute(
            new EventRouteKey(signal.Kind, signal.PayloadSchema, signal.PayloadSchemaVersion));
        return true;
    }

    private long CountActiveSubscriptions(RouteSourceKind sourceKind)
    {
        long count = 0;
        foreach (InstanceSubscriptions instance in _state.Instances.Values)
        {
            if (!instance.IsActive)
            {
                continue;
            }

            foreach (SubscriptionEntry entry in instance.Subscriptions.Values)
            {
                if (GetSourceKind(entry.Route) == sourceKind)
                {
                    count++;
                }
            }
        }

        return count;
    }

    private static RouteSourceKind GetSourceKind(TriggerRoute route)
    {
        return route switch
        {
            EventRoute => RouteSourceKind.Event,
            DependencyRoute => RouteSourceKind.Dependency,
            RelationTypeRoute => RouteSourceKind.RelationType,
            SpatialPlanRoute => RouteSourceKind.SpatialPlan,
            TimerRoute => RouteSourceKind.Timer,
            ExplicitRoute => RouteSourceKind.Explicit,
            _ => RouteSourceKind.Event,
        };
    }

    private static Result<long> ValidateRouteTable<TKey>(
        Dictionary<TKey, RouteBucket> table,
        SortedDictionary<StableId, InstanceSubscriptions> instances)
        where TKey : notnull
    {
        long total = 0;
        foreach (KeyValuePair<TKey, RouteBucket> bucket in table)
        {
            if (bucket.Value.Count == 0)
            {
                return Result<long>.Failure(new GsrError(
                    ErrorCode.CoreInvariantViolation,
                    "Trigger index contains an empty route bucket."));
            }

            foreach (KeyValuePair<StableId, int> count in bucket.Value.Counts)
            {
                if (count.Value <= 0)
                {
                    return Result<long>.Failure(new GsrError(
                        ErrorCode.CoreInvariantViolation,
                        "Trigger index route bucket contains a non-positive instance count.",
                        $"InstanceId={count.Key.High}:{count.Key.Low}; Count={count.Value}."));
                }

                if (!instances.TryGetValue(count.Key, out InstanceSubscriptions? instance) ||
                    !instance.IsActive)
                {
                    return Result<long>.Failure(new GsrError(
                        ErrorCode.CoreInvariantViolation,
                        "Trigger index route bucket references a missing or suspended instance.",
                        $"InstanceId={count.Key.High}:{count.Key.Low}."));
                }

                total = checked(total + count.Value);
            }
        }

        return Result<long>.Success(total);
    }

    private static IReadOnlyList<StableId> FindCandidates<TKey>(
        Dictionary<TKey, RouteBucket> table,
        TKey key)
        where TKey : notnull
    {
        return table.TryGetValue(key, out RouteBucket? bucket)
            ? bucket.GetSnapshot()
            : EmptyCandidates;
    }

    private static string FormatInstance(StableId instanceId)
    {
        return string.Create(
            CultureInfo.InvariantCulture,
            $"InstanceId={instanceId.High}:{instanceId.Low}.");
    }

    private static string FormatDefinition(DefinitionRef definition)
    {
        return $"{definition.Id.Namespace}.{definition.Id.Name}@{definition.Version.Major}." +
            $"{definition.Version.Minor}.{definition.Version.Patch}#{definition.ContentHash}";
    }

    private enum SubscriptionAddResult : byte
    {
        Added = 1,
        AlreadyPresent = 2,
        DuplicateConflict = 3,
    }

    private enum RouteSourceKind : byte
    {
        Event = 1,
        Dependency = 2,
        RelationType = 3,
        SpatialPlan = 4,
        Timer = 5,
        Explicit = 6,
    }

    private readonly record struct EventRouteKey(
        TriggerKindId Kind,
        SchemaId Schema,
        int SchemaVersion);

    private readonly record struct DependencyRouteKey(
        RuleDependencyKind Kind,
        string NamespacedKey);

    private readonly record struct TimerRouteKey(
        TimeDomainId Domain,
        long DueUnits);

    private abstract record TriggerRoute;

    private sealed record EventRoute(EventRouteKey Key) : TriggerRoute;

    private sealed record DependencyRoute(DependencyRouteKey Key) : TriggerRoute;

    private sealed record RelationTypeRoute(string RelationTypeId) : TriggerRoute;

    private sealed record SpatialPlanRoute(string SpatialPlanId) : TriggerRoute;

    private sealed record TimerRoute(TimerRouteKey Key) : TriggerRoute;

    private sealed record ExplicitRoute(string ExplicitTriggerKey) : TriggerRoute;

    private sealed record SubscriptionEntry(TriggerSubscription Subscription, TriggerRoute Route);

    private sealed class InstanceSubscriptions
    {
        public InstanceSubscriptions(bool isActive)
        {
            IsActive = isActive;
        }

        public bool IsActive { get; set; }

        public SortedDictionary<string, SubscriptionEntry> Subscriptions { get; } =
            new(StringComparer.Ordinal);
    }

    private sealed class RouteBucket
    {
        private readonly Dictionary<StableId, int> _counts = new();
        private IReadOnlyList<StableId>? _snapshot;

        public int Count => _counts.Count;

        public Dictionary<StableId, int> Counts => _counts;

        public void Increment(StableId instanceId)
        {
            _counts.TryGetValue(instanceId, out int count);
            _counts[instanceId] = count + 1;
            _snapshot = null;
        }

        public bool Decrement(StableId instanceId)
        {
            if (!_counts.TryGetValue(instanceId, out int count) || count <= 0)
            {
                return false;
            }

            if (count == 1)
            {
                _counts.Remove(instanceId);
                _snapshot = null;
                return _counts.Count == 0;
            }

            _counts[instanceId] = count - 1;
            return false;
        }

        [MethodImpl(MethodImplOptions.AggressiveOptimization)]
        public IReadOnlyList<StableId> GetSnapshot()
        {
            if (_snapshot is not null)
            {
                return _snapshot;
            }

            if (_counts.Count == 0)
            {
                return EmptyCandidates;
            }

            StableId[] keys = new StableId[_counts.Count];
            int index = 0;
            foreach (KeyValuePair<StableId, int> pair in _counts)
            {
                if (pair.Value > 0)
                {
                    keys[index++] = pair.Key;
                }
            }

            if (index == 0)
            {
                return EmptyCandidates;
            }

            if (index != keys.Length)
            {
                Array.Resize(ref keys, index);
            }

            Array.Sort(keys);
            _snapshot = Array.AsReadOnly(keys);
            return _snapshot;
        }
    }

    private sealed class IndexState
    {
        public SortedDictionary<StableId, InstanceSubscriptions> Instances { get; } = new();

        public Dictionary<EventRouteKey, RouteBucket> EventIndex { get; } = new();

        public Dictionary<DependencyRouteKey, RouteBucket> DependencyIndex { get; } = new();

        public Dictionary<string, RouteBucket> RelationTypeIndex { get; } =
            new(StringComparer.Ordinal);

        public Dictionary<string, RouteBucket> SpatialPlanIndex { get; } =
            new(StringComparer.Ordinal);

        public Dictionary<TimerRouteKey, RouteBucket> TimerIndex { get; } = new();

        public Dictionary<string, RouteBucket> ExplicitIndex { get; } =
            new(StringComparer.Ordinal);

        public void EnsureInstance(StableId instanceId, bool isActive)
        {
            if (!Instances.ContainsKey(instanceId))
            {
                Instances.Add(instanceId, new InstanceSubscriptions(isActive));
            }
        }

        public SubscriptionAddResult AddSubscription(
            StableId instanceId,
            TriggerSubscription subscription,
            TriggerRoute route,
            bool isActiveWhenNew)
        {
            if (!Instances.TryGetValue(instanceId, out InstanceSubscriptions? instance))
            {
                instance = new InstanceSubscriptions(isActiveWhenNew);
                Instances.Add(instanceId, instance);
            }
            else if (instance.Subscriptions.TryGetValue(
                         subscription.StableSubscriptionKey,
                         out SubscriptionEntry? existing))
            {
                return existing.Subscription.Plan.Equals(subscription.Plan)
                    ? SubscriptionAddResult.AlreadyPresent
                    : SubscriptionAddResult.DuplicateConflict;
            }

            instance.Subscriptions.Add(
                subscription.StableSubscriptionKey,
                new SubscriptionEntry(subscription, route));
            if (instance.IsActive)
            {
                IncrementRoute(route, instanceId);
            }

            return SubscriptionAddResult.Added;
        }

        public void RemoveSubscription(StableId instanceId, string stableSubscriptionKey)
        {
            if (!Instances.TryGetValue(instanceId, out InstanceSubscriptions? instance))
            {
                return;
            }

            if (!instance.Subscriptions.Remove(
                    stableSubscriptionKey,
                    out SubscriptionEntry? entry))
            {
                return;
            }

            if (instance.IsActive)
            {
                DecrementRoute(entry.Route, instanceId);
            }

            if (instance.Subscriptions.Count == 0)
            {
                Instances.Remove(instanceId);
            }
        }

        public void SuspendInstance(StableId instanceId)
        {
            if (!Instances.TryGetValue(instanceId, out InstanceSubscriptions? instance) ||
                !instance.IsActive)
            {
                return;
            }

            foreach (SubscriptionEntry entry in instance.Subscriptions.Values)
            {
                DecrementRoute(entry.Route, instanceId);
            }

            instance.IsActive = false;
        }

        public void ResumeInstance(StableId instanceId)
        {
            if (!Instances.TryGetValue(instanceId, out InstanceSubscriptions? instance) ||
                instance.IsActive)
            {
                return;
            }

            foreach (SubscriptionEntry entry in instance.Subscriptions.Values)
            {
                IncrementRoute(entry.Route, instanceId);
            }

            instance.IsActive = true;
        }

        public void RemoveInstance(StableId instanceId)
        {
            if (!Instances.TryGetValue(instanceId, out InstanceSubscriptions? instance))
            {
                return;
            }

            if (instance.IsActive)
            {
                foreach (SubscriptionEntry entry in instance.Subscriptions.Values)
                {
                    DecrementRoute(entry.Route, instanceId);
                }
            }

            Instances.Remove(instanceId);
        }

        private void IncrementRoute(TriggerRoute route, StableId instanceId)
        {
            switch (route)
            {
                case EventRoute eventRoute:
                    IncrementBucket(EventIndex, eventRoute.Key, instanceId);
                    break;
                case DependencyRoute dependencyRoute:
                    IncrementBucket(DependencyIndex, dependencyRoute.Key, instanceId);
                    break;
                case RelationTypeRoute relationRoute:
                    IncrementBucket(RelationTypeIndex, relationRoute.RelationTypeId, instanceId);
                    break;
                case SpatialPlanRoute spatialRoute:
                    IncrementBucket(SpatialPlanIndex, spatialRoute.SpatialPlanId, instanceId);
                    break;
                case TimerRoute timerRoute:
                    IncrementBucket(TimerIndex, timerRoute.Key, instanceId);
                    break;
                case ExplicitRoute explicitRoute:
                    IncrementBucket(ExplicitIndex, explicitRoute.ExplicitTriggerKey, instanceId);
                    break;
                default:
                    throw new InvalidOperationException("Trigger route is not defined.");
            }
        }

        private void DecrementRoute(TriggerRoute route, StableId instanceId)
        {
            switch (route)
            {
                case EventRoute eventRoute:
                    DecrementBucket(EventIndex, eventRoute.Key, instanceId);
                    break;
                case DependencyRoute dependencyRoute:
                    DecrementBucket(DependencyIndex, dependencyRoute.Key, instanceId);
                    break;
                case RelationTypeRoute relationRoute:
                    DecrementBucket(RelationTypeIndex, relationRoute.RelationTypeId, instanceId);
                    break;
                case SpatialPlanRoute spatialRoute:
                    DecrementBucket(SpatialPlanIndex, spatialRoute.SpatialPlanId, instanceId);
                    break;
                case TimerRoute timerRoute:
                    DecrementBucket(TimerIndex, timerRoute.Key, instanceId);
                    break;
                case ExplicitRoute explicitRoute:
                    DecrementBucket(ExplicitIndex, explicitRoute.ExplicitTriggerKey, instanceId);
                    break;
                default:
                    throw new InvalidOperationException("Trigger route is not defined.");
            }
        }

        private static void IncrementBucket<TKey>(
            Dictionary<TKey, RouteBucket> table,
            TKey key,
            StableId instanceId)
            where TKey : notnull
        {
            if (!table.TryGetValue(key, out RouteBucket? bucket))
            {
                bucket = new RouteBucket();
                table.Add(key, bucket);
            }

            bucket.Increment(instanceId);
        }

        private static void DecrementBucket<TKey>(
            Dictionary<TKey, RouteBucket> table,
            TKey key,
            StableId instanceId)
            where TKey : notnull
        {
            if (!table.TryGetValue(key, out RouteBucket? bucket))
            {
                return;
            }

            if (bucket.Decrement(instanceId))
            {
                table.Remove(key);
            }
        }
    }
}
