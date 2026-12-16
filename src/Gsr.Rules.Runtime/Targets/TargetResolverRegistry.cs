using System.Collections.ObjectModel;
using System.Globalization;
using System.Runtime.CompilerServices;
using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Results;
using Gsr.Rules.Abstractions;

namespace Gsr.Rules.Runtime.Targets;

/// <summary>
/// Policy applied when a resolver returns a reference that is not alive in the current world.
/// <see cref="Reject"/> fails the whole resolution; <see cref="Ignore"/> drops the reference and emits a
/// deterministic <see cref="TargetResolution.MissingTargetDiagnosticCode"/> warning.
/// </summary>
public enum TargetMissingPolicy : byte
{
    Reject = 1,
    Ignore = 2,
}

/// <summary>
/// Configuration for <see cref="TargetResolverRegistry"/>. <see cref="RegisteredKinds"/> is the explicit object
/// kind allow-list used for unified target kind validation; it is defensively copied.
/// </summary>
public sealed record TargetResolverOptions
{
    /// <summary>Default maximum value accepted for <see cref="TargetQueryPlan.MaxTargets"/>.</summary>
    public const int DefaultMaximumTargetBudget = 4096;

    /// <summary>Default maximum encoded size of <see cref="TargetQueryPlan.Parameters"/> in bytes.</summary>
    public const int DefaultMaximumParameterBytes = 64 * 1024;

    private static readonly IReadOnlySet<ObjectKindId> EmptyRegisteredKinds =
        new ReadOnlySet<ObjectKindId>(new HashSet<ObjectKindId>());

    private readonly IReadOnlySet<ObjectKindId>? _registeredKinds;

    public TargetResolverOptions()
    {
        _registeredKinds = EmptyRegisteredKinds;
    }

    /// <summary>Upper bound for plan MaxTargets and the effective target fan-out budget.</summary>
    public int MaximumTargetBudget { get; init; } = DefaultMaximumTargetBudget;

    /// <summary>Upper bound for encoded query plan parameter bytes.</summary>
    public int MaximumParameterBytes { get; init; } = DefaultMaximumParameterBytes;

    /// <summary>Policy for missing or non-alive target references.</summary>
    public TargetMissingPolicy MissingPolicy { get; init; } = TargetMissingPolicy.Reject;

    /// <summary>Explicit set of object kinds accepted in resolved target references.</summary>
    public IReadOnlySet<ObjectKindId> RegisteredKinds
    {
        get => _registeredKinds!;
        init => _registeredKinds = CopyKinds(value);
    }

    private static IReadOnlySet<ObjectKindId> CopyKinds(IReadOnlySet<ObjectKindId>? kinds)
    {
        if (kinds is null)
        {
            return EmptyRegisteredKinds;
        }

        HashSet<ObjectKindId> copy = new();
        foreach (ObjectKindId kind in kinds)
        {
            copy.Add(kind);
        }

        return new ReadOnlySet<ObjectKindId>(copy);
    }
}

/// <summary>
/// Optional companion contract for a resolver whose targets have semantic ordering beyond the registry default.
/// Comparisons must be pure and deterministic; equal semantic keys fall back to canonical StableId ordering.
/// </summary>
public interface ITargetResolverOrderComparer
{
    int CompareTargets(
        ObjectRef left,
        ObjectRef right,
        in TargetQueryPlan plan,
        in RuleScope scope,
        in RuleWakeup wakeup,
        IRuleQueryContext query);
}

/// <summary>Stable resolver kind identifiers for the built-in target resolvers.</summary>
public static class TargetResolverKinds
{
    /// <summary>Resolves the rule scope anchor as the single target.</summary>
    public const string ScopeAnchor = "gsr.rule.target.scope-anchor";

    /// <summary>Resolves the trigger signal subject as the single target.</summary>
    public const string TriggerSubject = "gsr.rule.target.trigger-subject";

    /// <summary>Resolves the rule's self object: scope anchor when present, otherwise trigger subject.</summary>
    public const string Self = "gsr.rule.target.self";
}

/// <summary>
/// Thread-safe registry of target resolvers keyed by <see cref="TargetResolverId"/> and unified resolution
/// pipeline. Registration rejects duplicate or invalid kind identifiers; enumeration is deterministically sorted
/// ordinal by kind identifier. Every resolution validates the query plan/scope/wakeup, rejects cross-world or
/// unregistered-kind references, checks liveness through <see cref="IRuleQueryContext.IsAlive"/>, applies
/// missing-target policy, deduplicates, sorts deterministically, truncates to MaxTargets with diagnostics, and
/// computes the canonical SHA-256 query plan hash.
/// </summary>
internal readonly struct TargetEvaluationResult
{
    private readonly IReadOnlyList<ObjectRef>? _targets;
    private readonly ObjectRef _singleTarget;

    public TargetEvaluationResult(ObjectRef singleTarget)
    {
        _targets = null;
        _singleTarget = singleTarget;
        Diagnostics = Array.Empty<RuleDiagnostic>();
        TargetCount = 1;
    }

    public TargetEvaluationResult(
        IReadOnlyList<ObjectRef> targets,
        IReadOnlyList<RuleDiagnostic> diagnostics)
    {
        _targets = targets;
        _singleTarget = default;
        Diagnostics = diagnostics;
        TargetCount = targets.Count;
    }

    public int TargetCount { get; }

    public IReadOnlyList<RuleDiagnostic> Diagnostics { get; }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public ObjectRef GetTarget(int index)
        => _targets is null ? _singleTarget : _targets[index];
}

public sealed class TargetResolverRegistry
{
    private readonly object _sync = new();
    private readonly Dictionary<TargetResolverId, ITargetResolver> _resolvers = new();
    private readonly ConditionalWeakTable<TargetQueryPlan, CachedPlanEntry> _planCache = new();
    private readonly int _maximumTargetBudget;
    private readonly int _maximumParameterBytes;
    private readonly TargetMissingPolicy _missingPolicy;
    private readonly HashSet<ObjectKindId> _registeredKinds;

    /// <summary>Creates a registry with default options and no registered resolvers or kinds.</summary>
    public TargetResolverRegistry()
        : this(null)
    {
    }

    /// <summary>Creates a registry from the supplied options.</summary>
    public TargetResolverRegistry(TargetResolverOptions? options)
    {
        TargetResolverOptions effective = options ?? new TargetResolverOptions();
        if (effective.MaximumTargetBudget <= 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(options),
                "Target resolver MaximumTargetBudget must be positive.");
        }

        if (effective.MaximumParameterBytes <= 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(options),
                "Target resolver MaximumParameterBytes must be positive.");
        }

        if (effective.MissingPolicy is not (TargetMissingPolicy.Reject or TargetMissingPolicy.Ignore))
        {
            throw new ArgumentException(
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"Target MissingPolicy is not defined: {(byte)effective.MissingPolicy}."),
                nameof(options));
        }

        HashSet<ObjectKindId> kinds = new();
        foreach (ObjectKindId kind in effective.RegisteredKinds)
        {
            if (string.IsNullOrWhiteSpace(kind.Value))
            {
                throw new ArgumentException(
                    "Target resolver registered kind identifier is empty.",
                    nameof(options));
            }

            kinds.Add(kind);
        }

        _maximumTargetBudget = effective.MaximumTargetBudget;
        _maximumParameterBytes = effective.MaximumParameterBytes;
        _missingPolicy = effective.MissingPolicy;
        _registeredKinds = kinds;
    }

    /// <summary>
    /// Validates and registers one resolver. Duplicate kind identifiers fail with
    /// <see cref="ErrorCode.DuplicateIdentity"/>; a null resolver fails with
    /// <see cref="ErrorCode.InvalidArgument"/> and an empty/invalid kind identifier fails with
    /// <see cref="ErrorCode.ValidationFailed"/>.
    /// </summary>
    public Result<Unit> Register(ITargetResolver resolver)
    {
        if (resolver is null)
        {
            return Result<Unit>.Failure(new GsrError(
                ErrorCode.InvalidArgument,
                "Target resolver is null."));
        }

        TargetResolverId resolverId = resolver.ResolverKindId;
        if (!TargetQueryPlanValidator.IsValidResolverKindId(resolverId))
        {
            return Result<Unit>.Failure(new GsrError(
                ErrorCode.ValidationFailed,
                "Target resolver kind identifier is empty or invalid.",
                $"Resolver: '{resolverId.Value}'."));
        }

        lock (_sync)
        {
            if (_resolvers.ContainsKey(resolverId))
            {
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.DuplicateIdentity,
                    "Target resolver kind identifier is already registered.",
                    $"Resolver: '{resolverId.Value}'."));
            }

            _resolvers.Add(resolverId, resolver);
        }

        return Result<Unit>.Success(Unit.Value);
    }

    /// <summary>
    /// Resolves one registered resolver by kind identifier. Empty/invalid identifiers fail with
    /// <see cref="ErrorCode.InvalidArgument"/>; unknown identifiers fail with <see cref="ErrorCode.NotFound"/>.
    /// </summary>
    public Result<ITargetResolver> Get(TargetResolverId resolverId)
    {
        if (!TargetQueryPlanValidator.IsValidResolverKindId(resolverId))
        {
            return Result<ITargetResolver>.Failure(new GsrError(
                ErrorCode.InvalidArgument,
                "Target resolver identifier is empty or invalid.",
                $"Resolver: '{resolverId.Value}'."));
        }

        lock (_sync)
        {
            if (_resolvers.TryGetValue(resolverId, out ITargetResolver? resolver))
            {
                return Result<ITargetResolver>.Success(resolver);
            }
        }

        return Result<ITargetResolver>.Failure(new GsrError(
            ErrorCode.NotFound,
            "Target resolver is not registered.",
            $"Resolver: '{resolverId.Value}'."));
    }

    /// <summary>Returns true when the resolver kind identifier is valid and registered.</summary>
    public bool IsRegistered(TargetResolverId resolverId)
    {
        if (!TargetQueryPlanValidator.IsValidResolverKindId(resolverId))
        {
            return false;
        }

        lock (_sync)
        {
            return _resolvers.ContainsKey(resolverId);
        }
    }

    /// <summary>Returns a snapshot of registered resolver identifiers sorted ordinal ascending.</summary>
    public IReadOnlyList<TargetResolverId> ResolverIds
    {
        get
        {
            lock (_sync)
            {
                TargetResolverId[] ids = new TargetResolverId[_resolvers.Count];
                _resolvers.Keys.CopyTo(ids, 0);
                Array.Sort(ids, static (left, right) => string.CompareOrdinal(left.Value, right.Value));
                return Array.AsReadOnly(ids);
            }
        }
    }

    /// <summary>Returns a snapshot of registered resolvers sorted ordinal ascending by kind identifier.</summary>
    public IReadOnlyList<ITargetResolver> Resolvers
    {
        get
        {
            lock (_sync)
            {
                List<TargetResolverId> ids = new(_resolvers.Keys);
                ids.Sort(static (left, right) => string.CompareOrdinal(left.Value, right.Value));
                ITargetResolver[] resolvers = new ITargetResolver[ids.Count];
                for (int index = 0; index < ids.Count; index++)
                {
                    resolvers[index] = _resolvers[ids[index]];
                }

                return Array.AsReadOnly(resolvers);
            }
        }
    }

    /// <summary>
    /// Runs the unified target resolution pipeline using the plan's declared binding mode at the wakeup signal
    /// tick. The returned snapshot is canonical (validated, alive, deduplicated, sorted, truncated) with the
    /// canonical query plan hash; warnings are returned in <see cref="TargetResolution.Diagnostics"/>.
    /// </summary>
    public Result<TargetResolution> Resolve(
        in TargetQueryPlan plan,
        in RuleScope scope,
        in RuleWakeup wakeup,
        IRuleQueryContext query)
    {
        Result<ResolutionRequest> request = CreateRequest(plan, scope, wakeup, query, forEvaluation: false);
        if (!request.IsSuccess)
        {
            return Result<TargetResolution>.Failure(request.Error);
        }

        return ResolveCore(request.Value, request.Value.Wakeup.Signal.SimulationTick);
    }

    /// <summary>
    /// Resolves a snapshot-at-trigger plan at the trigger signal tick. Plans declaring
    /// <see cref="TargetBindingMode.ResolveAtExecution"/> are rejected with
    /// <see cref="ErrorCode.ValidationFailed"/>.
    /// </summary>
    public Result<TargetResolution> ResolveForTrigger(
        in TargetQueryPlan plan,
        in RuleScope scope,
        in RuleWakeup wakeup,
        IRuleQueryContext query)
    {
        return ResolveForTriggerCore(plan, scope, wakeup, query, forEvaluation: false);
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    internal Result<TargetEvaluationResult> ResolveForTriggerForEvaluation(
        in TargetQueryPlan plan,
        in RuleScope scope,
        in RuleWakeup wakeup,
        IRuleQueryContext query)
    {
        Result<ResolutionRequest> request = CreateRequest(plan, scope, wakeup, query, forEvaluation: true);
        if (!request.IsSuccess)
        {
            return Result<TargetEvaluationResult>.Failure(request.Error);
        }

        if (request.Value.Plan.BindingMode != TargetBindingMode.SnapshotAtTrigger)
        {
            return Result<TargetEvaluationResult>.Failure(new GsrError(
                ErrorCode.ValidationFailed,
                "ResolveForTrigger requires TargetBindingMode.SnapshotAtTrigger.",
                $"Resolver: '{request.Value.Plan.Resolver.Value}'; " +
                $"BindingMode: {request.Value.Plan.BindingMode}."));
        }

        return ResolveCoreForEvaluation(request.Value, request.Value.Wakeup.Signal.SimulationTick);
    }

    private Result<TargetResolution> ResolveForTriggerCore(
        in TargetQueryPlan plan,
        in RuleScope scope,
        in RuleWakeup wakeup,
        IRuleQueryContext query,
        bool forEvaluation)
    {
        Result<ResolutionRequest> request = CreateRequest(plan, scope, wakeup, query, forEvaluation);
        if (!request.IsSuccess)
        {
            return Result<TargetResolution>.Failure(request.Error);
        }

        if (request.Value.Plan.BindingMode != TargetBindingMode.SnapshotAtTrigger)
        {
            return Result<TargetResolution>.Failure(new GsrError(
                ErrorCode.ValidationFailed,
                "ResolveForTrigger requires TargetBindingMode.SnapshotAtTrigger.",
                $"Resolver: '{request.Value.Plan.Resolver.Value}'; " +
                $"BindingMode: {request.Value.Plan.BindingMode}."));
        }

        return ResolveCore(request.Value, request.Value.Wakeup.Signal.SimulationTick);
    }

    /// <summary>
    /// Re-resolves a resolve-at-execution plan at the supplied execution tick, observing current liveness and
    /// target membership. Plans declaring <see cref="TargetBindingMode.SnapshotAtTrigger"/> are rejected with
    /// <see cref="ErrorCode.ValidationFailed"/>.
    /// </summary>
    public Result<TargetResolution> ResolveForExecution(
        in TargetQueryPlan plan,
        in RuleScope scope,
        in RuleWakeup wakeup,
        long executionTick,
        IRuleQueryContext query)
    {
        return ResolveForExecutionCore(plan, scope, wakeup, executionTick, query, forEvaluation: false);
    }

    internal Result<TargetEvaluationResult> ResolveForExecutionForEvaluation(
        in TargetQueryPlan plan,
        in RuleScope scope,
        in RuleWakeup wakeup,
        long executionTick,
        IRuleQueryContext query)
    {
        Result<ResolutionRequest> request = CreateRequest(plan, scope, wakeup, query, forEvaluation: true);
        if (!request.IsSuccess)
        {
            return Result<TargetEvaluationResult>.Failure(request.Error);
        }

        if (request.Value.Plan.BindingMode != TargetBindingMode.ResolveAtExecution)
        {
            return Result<TargetEvaluationResult>.Failure(new GsrError(
                ErrorCode.ValidationFailed,
                "ResolveForExecution requires TargetBindingMode.ResolveAtExecution.",
                $"Resolver: '{request.Value.Plan.Resolver.Value}'; " +
                $"BindingMode: {request.Value.Plan.BindingMode}."));
        }

        if (executionTick < 0)
        {
            return Result<TargetEvaluationResult>.Failure(new GsrError(
                ErrorCode.ValidationFailed,
                "Execution tick must be non-negative.",
                string.Create(CultureInfo.InvariantCulture, $"ExecutionTick: {executionTick}.")));
        }

        if (executionTick < request.Value.Wakeup.Signal.SimulationTick)
        {
            return Result<TargetEvaluationResult>.Failure(new GsrError(
                ErrorCode.ValidationFailed,
                "Execution tick must not precede the trigger signal tick.",
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"ExecutionTick: {executionTick}; TriggerTick: {request.Value.Wakeup.Signal.SimulationTick}.")));
        }

        return ResolveCoreForEvaluation(request.Value, executionTick);
    }

    private Result<TargetResolution> ResolveForExecutionCore(
        in TargetQueryPlan plan,
        in RuleScope scope,
        in RuleWakeup wakeup,
        long executionTick,
        IRuleQueryContext query,
        bool forEvaluation)
    {
        Result<ResolutionRequest> request = CreateRequest(plan, scope, wakeup, query, forEvaluation);
        if (!request.IsSuccess)
        {
            return Result<TargetResolution>.Failure(request.Error);
        }

        if (request.Value.Plan.BindingMode != TargetBindingMode.ResolveAtExecution)
        {
            return Result<TargetResolution>.Failure(new GsrError(
                ErrorCode.ValidationFailed,
                "ResolveForExecution requires TargetBindingMode.ResolveAtExecution.",
                $"Resolver: '{request.Value.Plan.Resolver.Value}'; " +
                $"BindingMode: {request.Value.Plan.BindingMode}."));
        }

        if (executionTick < 0)
        {
            return Result<TargetResolution>.Failure(new GsrError(
                ErrorCode.ValidationFailed,
                "Execution tick must be non-negative.",
                string.Create(CultureInfo.InvariantCulture, $"ExecutionTick: {executionTick}.")));
        }

        if (executionTick < request.Value.Wakeup.Signal.SimulationTick)
        {
            return Result<TargetResolution>.Failure(new GsrError(
                ErrorCode.ValidationFailed,
                "Execution tick must not precede the trigger signal tick.",
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"ExecutionTick: {executionTick}; TriggerTick: {request.Value.Wakeup.Signal.SimulationTick}.")));
        }

        return ResolveCore(request.Value, executionTick);
    }

    /// <summary>
    /// Revalidates a trigger-time snapshot at execution time without re-running the resolver: the snapshot keeps
    /// its captured target membership, but dead/missing targets follow <see cref="TargetMissingPolicy"/> and are
    /// diagnosed rather than accepted. The plan must declare <see cref="TargetBindingMode.SnapshotAtTrigger"/>,
    /// its query plan hash must match the canonical plan hash, and its captured tick must match the wakeup tick.
    /// </summary>
    public Result<TargetResolution> ValidateSnapshotForExecution(
        TargetSnapshot? snapshot,
        in TargetQueryPlan plan,
        in RuleScope scope,
        in RuleWakeup wakeup,
        IRuleQueryContext query)
    {
        Result<ResolutionRequest> request = CreateRequest(plan, scope, wakeup, query);
        if (!request.IsSuccess)
        {
            return Result<TargetResolution>.Failure(request.Error);
        }

        if (request.Value.Plan.BindingMode != TargetBindingMode.SnapshotAtTrigger)
        {
            return Result<TargetResolution>.Failure(new GsrError(
                ErrorCode.ValidationFailed,
                "ValidateSnapshotForExecution requires TargetBindingMode.SnapshotAtTrigger.",
                $"Resolver: '{request.Value.Plan.Resolver.Value}'; " +
                $"BindingMode: {request.Value.Plan.BindingMode}."));
        }

        if (snapshot is null)
        {
            return Result<TargetResolution>.Failure(new GsrError(
                ErrorCode.InvalidArgument,
                "Target snapshot is null."));
        }

        if (snapshot.Targets is null)
        {
            return Result<TargetResolution>.Failure(new GsrError(
                ErrorCode.ValidationFailed,
                "Target snapshot target list is null.",
                $"Resolver: '{request.Value.Plan.Resolver.Value}'."));
        }

        if (snapshot.CapturedTick != request.Value.Wakeup.Signal.SimulationTick)
        {
            return Result<TargetResolution>.Failure(new GsrError(
                ErrorCode.ValidationFailed,
                "Target snapshot captured tick does not match the trigger wakeup tick.",
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"SnapshotTick: {snapshot.CapturedTick}; " +
                    $"TriggerTick: {request.Value.Wakeup.Signal.SimulationTick}.")));
        }

        if (!string.Equals(snapshot.QueryPlanHash, request.Value.PlanHash, StringComparison.Ordinal))
        {
            return Result<TargetResolution>.Failure(new GsrError(
                ErrorCode.ValidationFailed,
                "Target snapshot query plan hash does not match the canonical query plan hash.",
                $"Resolver: '{request.Value.Plan.Resolver.Value}'; " +
                $"SnapshotHash: '{snapshot.QueryPlanHash}'; ExpectedHash: '{request.Value.PlanHash}'."));
        }

        return ProcessTargets(request.Value, snapshot.Targets, snapshot.CapturedTick);
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private Result<ResolutionRequest> CreateRequest(
        in TargetQueryPlan plan,
        in RuleScope scope,
        in RuleWakeup wakeup,
        IRuleQueryContext query,
        bool forEvaluation = false)
    {
        if (plan is null)
        {
            Result<Unit> nullValidation = TargetQueryPlanValidator.ValidateRequest(
                plan,
                scope,
                wakeup,
                query,
                _maximumTargetBudget,
                _maximumParameterBytes);
            return Result<ResolutionRequest>.Failure(nullValidation.Error);
        }

        ITargetResolver resolver;
        if (_planCache.TryGetValue(plan, out CachedPlanEntry? cached))
        {
            Result<Unit> validation = TargetQueryPlanValidator.ValidateScopeAndWakeup(
                plan,
                scope,
                wakeup,
                query);
            if (!validation.IsSuccess)
            {
                return Result<ResolutionRequest>.Failure(validation.Error);
            }

            resolver = cached.Resolver;
        }
        else
        {
            Result<Unit> validation = TargetQueryPlanValidator.ValidateRequest(
                plan,
                scope,
                wakeup,
                query,
                _maximumTargetBudget,
                _maximumParameterBytes);
            if (!validation.IsSuccess)
            {
                return Result<ResolutionRequest>.Failure(validation.Error);
            }

            Result<ITargetResolver> resolverResult = Get(plan.Resolver);
            if (!resolverResult.IsSuccess)
            {
                return Result<ResolutionRequest>.Failure(resolverResult.Error);
            }

            resolver = resolverResult.Value;
            cached = _planCache.GetValue(plan, _ => new CachedPlanEntry(resolver));
        }

        Result<WorldId?> expectedWorldResult = TargetQueryPlanValidator.ResolveExpectedWorld(scope, wakeup);
        if (!expectedWorldResult.IsSuccess)
        {
            return Result<ResolutionRequest>.Failure(expectedWorldResult.Error);
        }

        bool builtInResolver = resolver is
            TriggerSubjectTargetResolver or ScopeAnchorTargetResolver or SelfTargetResolver;
        string planHash = forEvaluation && builtInResolver
            ? string.Empty
            : TargetQueryPlanHashBuilder.Build(plan, scope, wakeup);
        return Result<ResolutionRequest>.Success(new ResolutionRequest(
            plan,
            scope,
            wakeup,
            query,
            resolver,
            expectedWorldResult.Value,
            planHash));
    }

    private sealed class CachedPlanEntry
    {
        public CachedPlanEntry(ITargetResolver resolver)
        {
            Resolver = resolver;
        }

        public ITargetResolver Resolver { get; }
    }

    private Result<TargetResolution> ResolveCore(ResolutionRequest request, long capturedTick)
    {
        if (request.Resolver is
            TriggerSubjectTargetResolver or ScopeAnchorTargetResolver or SelfTargetResolver)
        {
            ObjectRef target;
            if (request.Resolver is TriggerSubjectTargetResolver)
            {
                if (request.Wakeup.Signal.Subject is not { } subject)
                {
                    return Result<TargetResolution>.Failure(new GsrError(
                        ErrorCode.ValidationFailed,
                        "Trigger signal subject is not present."));
                }

                target = subject;
            }
            else if (request.Resolver is ScopeAnchorTargetResolver)
            {
                if (request.Scope.Anchor is not { } anchor)
                {
                    return Result<TargetResolution>.Failure(new GsrError(
                        ErrorCode.ValidationFailed,
                        "Rule scope anchor is not present."));
                }

                target = anchor;
            }
            else
            {
                ObjectRef? candidate = request.Scope.Anchor is { } anchor
                    ? anchor
                    : request.Wakeup.Signal.Subject;
                if (candidate is not { } self)
                {
                    return Result<TargetResolution>.Failure(new GsrError(
                        ErrorCode.ValidationFailed,
                        "Rule scope has neither an anchor nor a trigger subject."));
                }

                target = self;
            }

            return ProcessTargets(request, new[] { target }, capturedTick);
        }

        Result<TargetSnapshot> resolverResult = request.Resolver.Resolve(
            request.Plan,
            request.Scope,
            request.Wakeup,
            request.Query);
        if (!resolverResult.IsSuccess)
        {
            GsrError error = resolverResult.Error;
            if (error.Code == ErrorCode.None)
            {
                error = new GsrError(
                    ErrorCode.InternalError,
                    "Target resolver returned a failure without an error code.",
                    AppendResolverDetail(error.Detail, request.Plan.Resolver));
            }

            return Result<TargetResolution>.Failure(error);
        }

        TargetSnapshot? snapshot = resolverResult.Value;
        if (snapshot is null)
        {
            return Result<TargetResolution>.Failure(new GsrError(
                ErrorCode.ValidationFailed,
                "Target resolver returned a null snapshot.",
                $"Resolver: '{request.Plan.Resolver.Value}'."));
        }

        if (snapshot.Targets is null)
        {
            return Result<TargetResolution>.Failure(new GsrError(
                ErrorCode.ValidationFailed,
                "Target resolver returned a null target list.",
                $"Resolver: '{request.Plan.Resolver.Value}'."));
        }

        if (!string.IsNullOrEmpty(snapshot.QueryPlanHash) &&
            !string.Equals(snapshot.QueryPlanHash, request.PlanHash, StringComparison.Ordinal))
        {
            return Result<TargetResolution>.Failure(new GsrError(
                ErrorCode.ValidationFailed,
                "Target resolver returned a query plan hash that does not match the canonical plan hash.",
                $"Resolver: '{request.Plan.Resolver.Value}'; " +
                $"ReturnedHash: '{snapshot.QueryPlanHash}'; ExpectedHash: '{request.PlanHash}'."));
        }

        return ProcessTargets(request, snapshot.Targets, capturedTick);
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private Result<TargetEvaluationResult> ResolveCoreForEvaluation(
        ResolutionRequest request,
        long capturedTick)
    {
        if (request.Resolver is
            TriggerSubjectTargetResolver or ScopeAnchorTargetResolver or SelfTargetResolver)
        {
            ObjectRef target;
            if (request.Resolver is TriggerSubjectTargetResolver)
            {
                if (request.Wakeup.Signal.Subject is not { } subject)
                {
                    return Result<TargetEvaluationResult>.Failure(new GsrError(
                        ErrorCode.ValidationFailed,
                        "Trigger signal subject is not present."));
                }

                target = subject;
            }
            else if (request.Resolver is ScopeAnchorTargetResolver)
            {
                if (request.Scope.Anchor is not { } anchor)
                {
                    return Result<TargetEvaluationResult>.Failure(new GsrError(
                        ErrorCode.ValidationFailed,
                        "Rule scope anchor is not present."));
                }

                target = anchor;
            }
            else
            {
                ObjectRef? candidate = request.Scope.Anchor is { } anchor
                    ? anchor
                    : request.Wakeup.Signal.Subject;
                if (candidate is not { } self)
                {
                    return Result<TargetEvaluationResult>.Failure(new GsrError(
                        ErrorCode.ValidationFailed,
                        "Rule scope has neither an anchor nor a trigger subject."));
                }

                target = self;
            }

            return EvaluateSingleTargetCore(request, target);
        }

        Result<TargetResolution> resolved = ResolveCore(request, capturedTick);
        if (!resolved.IsSuccess)
        {
            return Result<TargetEvaluationResult>.Failure(resolved.Error);
        }

        TargetResolution resolution = resolved.Value;
        return Result<TargetEvaluationResult>.Success(new TargetEvaluationResult(
            resolution.Snapshot.Targets,
            resolution.Diagnostics));
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private Result<TargetEvaluationResult> EvaluateSingleTargetCore(
        ResolutionRequest request,
        ObjectRef target)
    {
        Result<Unit> validation = TargetQueryPlanValidator.ValidateObjectRef(target, "Target reference");
        if (!validation.IsSuccess)
        {
            return Result<TargetEvaluationResult>.Failure(validation.Error);
        }

        WorldId? worldConstraint = request.ExpectedWorld;
        if (!worldConstraint.HasValue)
        {
            worldConstraint = target.World;
        }

        if (worldConstraint.HasValue && target.World != worldConstraint.Value)
        {
            string formattedTarget = TargetQueryPlanValidator.FormatObjectRef(target);
            string detail = string.Create(
                CultureInfo.InvariantCulture,
                $"Resolver: '{request.Plan.Resolver.Value}'; ScopeKey: '{request.Scope.ScopeKey}'; " +
                $"ExpectedWorld: ({worldConstraint.Value.High},{worldConstraint.Value.Low}); {formattedTarget}");
            return Result<TargetEvaluationResult>.Failure(new GsrError(
                ErrorCode.WrongWorld,
                "Target reference belongs to a different world than the rule scope/wakeup context.",
                detail));
        }

        if (!_registeredKinds.Contains(target.Kind))
        {
            return Result<TargetEvaluationResult>.Failure(new GsrError(
                ErrorCode.ValidationFailed,
                "Target object kind is not registered.",
                $"Resolver: '{request.Plan.Resolver.Value}'; Kind: '{target.Kind.Value}'; " +
                $"ScopeKey: '{request.Scope.ScopeKey}'."));
        }

        Result<bool> aliveResult = request.Query.IsAlive(target);
        if (aliveResult.IsSuccess)
        {
            if (!aliveResult.Value)
            {
                return EvaluateSingleMissingTargetCore(
                    request,
                    target,
                    ErrorCode.NotFound,
                    "Target reference is not alive.");
            }

            return Result<TargetEvaluationResult>.Success(new TargetEvaluationResult(target));
        }

        GsrError error = aliveResult.Error;
        if (error.Code is ErrorCode.NotFound or ErrorCode.ObjectRetiring or ErrorCode.StaleHandle or ErrorCode.None)
        {
            return EvaluateSingleMissingTargetCore(
                request,
                target,
                error.Code == ErrorCode.None ? ErrorCode.NotFound : error.Code,
                string.IsNullOrWhiteSpace(error.Message)
                    ? "Target reference is not alive."
                    : error.Message);
        }

        return Result<TargetEvaluationResult>.Failure(error);
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private Result<TargetEvaluationResult> EvaluateSingleMissingTargetCore(
        ResolutionRequest request,
        ObjectRef target,
        ErrorCode errorCode,
        string reason)
    {
        if (_missingPolicy == TargetMissingPolicy.Reject)
        {
            return Result<TargetEvaluationResult>.Failure(new GsrError(
                errorCode,
                "Target reference is missing or not alive.",
                $"Resolver: '{request.Plan.Resolver.Value}'; ScopeKey: '{request.Scope.ScopeKey}'; " +
                $"Target: {TargetQueryPlanValidator.FormatObjectRef(target)}; " +
                $"Reason: {reason}"));
        }

        RuleDiagnostic diagnostic = new(
            TargetResolution.MissingTargetDiagnosticCode,
            "Target reference is missing or not alive and was ignored: " +
            TargetQueryPlanValidator.FormatObjectRef(target) +
            " (" + reason + ").",
            "/targets",
            false);
        return Result<TargetEvaluationResult>.Success(
            new TargetEvaluationResult(Array.Empty<ObjectRef>(), new[] { diagnostic }));
    }

    private Result<TargetResolution> ProcessTargets(
        ResolutionRequest request,
        IReadOnlyList<ObjectRef> rawTargets,
        long capturedTick)
    {
        if (rawTargets.Count == 0)
        {
            TargetSnapshot emptySnapshot = new(capturedTick, Array.Empty<ObjectRef>(), request.PlanHash);
            return Result<TargetResolution>.Success(new TargetResolution(emptySnapshot, Array.Empty<RuleDiagnostic>()));
        }

        if (rawTargets.Count == 1)
        {
            return ProcessSingleTarget(request, rawTargets[0], capturedTick);
        }

        List<RuleDiagnostic> diagnostics = new();
        List<ObjectRef> structurallyValid = new(rawTargets.Count);
        List<HardFailure> hardFailures = new();
        for (int index = 0; index < rawTargets.Count; index++)
        {
            ObjectRef target = rawTargets[index];
            Result<Unit> validation = TargetQueryPlanValidator.ValidateObjectRef(target, "Target reference");
            if (!validation.IsSuccess)
            {
                hardFailures.Add(new HardFailure(target, validation.Error));
                continue;
            }

            structurallyValid.Add(target);
        }

        WorldId? worldConstraint = request.ExpectedWorld;
        if (!worldConstraint.HasValue && structurallyValid.Count > 0)
        {
            WorldId minimumWorld = structurallyValid[0].World;
            for (int index = 1; index < structurallyValid.Count; index++)
            {
                if (structurallyValid[index].World.CompareTo(minimumWorld) < 0)
                {
                    minimumWorld = structurallyValid[index].World;
                }
            }

            worldConstraint = minimumWorld;
        }

        for (int index = 0; index < structurallyValid.Count; index++)
        {
            ObjectRef target = structurallyValid[index];
            if (worldConstraint.HasValue && target.World != worldConstraint.Value)
            {
                string formattedTarget = TargetQueryPlanValidator.FormatObjectRef(target);
                string detail = string.Create(
                    CultureInfo.InvariantCulture,
                    $"Resolver: '{request.Plan.Resolver.Value}'; ScopeKey: '{request.Scope.ScopeKey}'; " +
                    $"ExpectedWorld: ({worldConstraint.Value.High},{worldConstraint.Value.Low}); {formattedTarget}");
                hardFailures.Add(new HardFailure(
                    target,
                    new GsrError(
                        ErrorCode.WrongWorld,
                        "Target reference belongs to a different world than the rule scope/wakeup context.",
                        detail)));
                continue;
            }

            if (!_registeredKinds.Contains(target.Kind))
            {
                hardFailures.Add(new HardFailure(
                    target,
                    new GsrError(
                        ErrorCode.ValidationFailed,
                        "Target object kind is not registered.",
                        $"Resolver: '{request.Plan.Resolver.Value}'; Kind: '{target.Kind.Value}'; " +
                        $"ScopeKey: '{request.Scope.ScopeKey}'.")));
            }
        }

        if (hardFailures.Count > 0)
        {
            hardFailures.Sort(static (left, right) =>
            {
                int referenceComparison = TargetRefOrder.CompareCanonical(left.Reference, right.Reference);
                if (referenceComparison != 0)
                {
                    return referenceComparison;
                }

                int codeComparison = ((ushort)left.Error.Code).CompareTo((ushort)right.Error.Code);
                if (codeComparison != 0)
                {
                    return codeComparison;
                }

                int messageComparison = string.CompareOrdinal(left.Error.Message, right.Error.Message);
                return messageComparison != 0
                    ? messageComparison
                    : string.CompareOrdinal(left.Error.Detail, right.Error.Detail);
            });
            return Result<TargetResolution>.Failure(hardFailures[0].Error);
        }

        List<ObjectRef> candidates = new(structurallyValid.Count);
        HashSet<ObjectRef> seen = new();
        for (int index = 0; index < structurallyValid.Count; index++)
        {
            if (seen.Add(structurallyValid[index]))
            {
                candidates.Add(structurallyValid[index]);
            }
        }

        candidates.Sort(TargetRefOrder.CompareCanonical);

        List<ObjectRef> alive = new(candidates.Count);
        List<MissingTarget> missing = new();
        for (int index = 0; index < candidates.Count; index++)
        {
            ObjectRef candidate = candidates[index];
            Result<bool> aliveResult = request.Query.IsAlive(candidate);
            if (aliveResult.IsSuccess)
            {
                if (aliveResult.Value)
                {
                    alive.Add(candidate);
                }
                else
                {
                    missing.Add(new MissingTarget(
                        candidate,
                        ErrorCode.NotFound,
                        "Target reference is not alive."));
                }

                continue;
            }

            GsrError error = aliveResult.Error;
            if (error.Code is ErrorCode.NotFound or ErrorCode.ObjectRetiring or ErrorCode.StaleHandle or ErrorCode.None)
            {
                missing.Add(new MissingTarget(
                    candidate,
                    error.Code == ErrorCode.None ? ErrorCode.NotFound : error.Code,
                    string.IsNullOrWhiteSpace(error.Message)
                        ? "Target reference is not alive."
                        : error.Message));
                continue;
            }

            return Result<TargetResolution>.Failure(error);
        }

        if (missing.Count > 0)
        {
            if (_missingPolicy == TargetMissingPolicy.Reject)
            {
                MissingTarget first = missing[0];
                return Result<TargetResolution>.Failure(new GsrError(
                    first.ErrorCode,
                    "Target reference is missing or not alive.",
                    $"Resolver: '{request.Plan.Resolver.Value}'; ScopeKey: '{request.Scope.ScopeKey}'; " +
                    $"Target: {TargetQueryPlanValidator.FormatObjectRef(first.Reference)}; " +
                    $"Reason: {first.Reason}"));
            }

            for (int index = 0; index < missing.Count; index++)
            {
                MissingTarget missingTarget = missing[index];
                diagnostics.Add(new RuleDiagnostic(
                    TargetResolution.MissingTargetDiagnosticCode,
                    "Target reference is missing or not alive and was ignored: " +
                    TargetQueryPlanValidator.FormatObjectRef(missingTarget.Reference) +
                    " (" + missingTarget.Reason + ").",
                    "/targets",
                    false));
            }
        }

        if (alive.Count > 1 && request.Resolver is ITargetResolverOrderComparer comparer)
        {
            alive.Sort((left, right) =>
            {
                int semanticComparison = comparer.CompareTargets(
                    left,
                    right,
                    request.Plan,
                    request.Scope,
                    request.Wakeup,
                    request.Query);
                return semanticComparison != 0
                    ? semanticComparison
                    : TargetRefOrder.CompareCanonical(left, right);
            });
        }
        else
        {
            alive.Sort(TargetRefOrder.CompareCanonical);
        }

        List<ObjectRef> unique = new(alive.Count);
        for (int index = 0; index < alive.Count; index++)
        {
            ObjectRef target = alive[index];
            if (unique.Count == 0 || unique[unique.Count - 1] != target)
            {
                unique.Add(target);
            }
        }

        int effectiveLimit = Math.Min(request.Plan.MaxTargets, _maximumTargetBudget);
        if (unique.Count > effectiveLimit)
        {
            int matchingCount = unique.Count;
            unique.RemoveRange(effectiveLimit, unique.Count - effectiveLimit);
            diagnostics.Add(new RuleDiagnostic(
                TargetResolution.TruncatedDiagnosticCode,
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"Target list was truncated to {effectiveLimit} of {matchingCount} matching targets " +
                    $"for resolver '{request.Plan.Resolver.Value}'."),
                "/targets",
                false));
        }

        TargetSnapshot snapshot = new(capturedTick, unique, request.PlanHash);
        return Result<TargetResolution>.Success(new TargetResolution(snapshot, diagnostics));
    }

    private Result<TargetResolution> ProcessSingleTarget(
        ResolutionRequest request,
        ObjectRef target,
        long capturedTick)
    {
        Result<Unit> validation = TargetQueryPlanValidator.ValidateObjectRef(target, "Target reference");
        if (!validation.IsSuccess)
        {
            return Result<TargetResolution>.Failure(validation.Error);
        }

        WorldId? worldConstraint = request.ExpectedWorld;
        if (!worldConstraint.HasValue)
        {
            worldConstraint = target.World;
        }

        if (worldConstraint.HasValue && target.World != worldConstraint.Value)
        {
            string formattedTarget = TargetQueryPlanValidator.FormatObjectRef(target);
            string detail = string.Create(
                CultureInfo.InvariantCulture,
                $"Resolver: '{request.Plan.Resolver.Value}'; ScopeKey: '{request.Scope.ScopeKey}'; " +
                $"ExpectedWorld: ({worldConstraint.Value.High},{worldConstraint.Value.Low}); {formattedTarget}");
            return Result<TargetResolution>.Failure(new GsrError(
                ErrorCode.WrongWorld,
                "Target reference belongs to a different world than the rule scope/wakeup context.",
                detail));
        }

        if (!_registeredKinds.Contains(target.Kind))
        {
            return Result<TargetResolution>.Failure(new GsrError(
                ErrorCode.ValidationFailed,
                "Target object kind is not registered.",
                $"Resolver: '{request.Plan.Resolver.Value}'; Kind: '{target.Kind.Value}'; " +
                $"ScopeKey: '{request.Scope.ScopeKey}'."));
        }

        Result<bool> aliveResult = request.Query.IsAlive(target);
        if (aliveResult.IsSuccess)
        {
            if (!aliveResult.Value)
            {
                return ProcessSingleMissingTarget(
                    request,
                    target,
                    ErrorCode.NotFound,
                    "Target reference is not alive.",
                    capturedTick);
            }

            TargetSnapshot snapshot = new(capturedTick, new[] { target }, request.PlanHash);
            return Result<TargetResolution>.Success(
                new TargetResolution(snapshot, Array.Empty<RuleDiagnostic>()));
        }

        GsrError error = aliveResult.Error;
        if (error.Code is ErrorCode.NotFound or ErrorCode.ObjectRetiring or ErrorCode.StaleHandle or ErrorCode.None)
        {
            return ProcessSingleMissingTarget(
                request,
                target,
                error.Code == ErrorCode.None ? ErrorCode.NotFound : error.Code,
                string.IsNullOrWhiteSpace(error.Message)
                    ? "Target reference is not alive."
                    : error.Message,
                capturedTick);
        }

        return Result<TargetResolution>.Failure(error);
    }

    private Result<TargetResolution> ProcessSingleMissingTarget(
        ResolutionRequest request,
        ObjectRef target,
        ErrorCode errorCode,
        string reason,
        long capturedTick)
    {
        if (_missingPolicy == TargetMissingPolicy.Reject)
        {
            return Result<TargetResolution>.Failure(new GsrError(
                errorCode,
                "Target reference is missing or not alive.",
                $"Resolver: '{request.Plan.Resolver.Value}'; ScopeKey: '{request.Scope.ScopeKey}'; " +
                $"Target: {TargetQueryPlanValidator.FormatObjectRef(target)}; " +
                $"Reason: {reason}"));
        }

        RuleDiagnostic diagnostic = new(
            TargetResolution.MissingTargetDiagnosticCode,
            "Target reference is missing or not alive and was ignored: " +
            TargetQueryPlanValidator.FormatObjectRef(target) +
            " (" + reason + ").",
            "/targets",
            false);
        TargetSnapshot snapshot = new(capturedTick, Array.Empty<ObjectRef>(), request.PlanHash);
        return Result<TargetResolution>.Success(
            new TargetResolution(snapshot, new[] { diagnostic }));
    }

    private static string? AppendResolverDetail(string? detail, TargetResolverId resolver)
    {
        string resolverPart = $"Resolver: '{resolver.Value}'.";
        return string.IsNullOrWhiteSpace(detail) ? resolverPart : detail + " " + resolverPart;
    }

    private readonly record struct ResolutionRequest(
        TargetQueryPlan Plan,
        RuleScope Scope,
        RuleWakeup Wakeup,
        IRuleQueryContext Query,
        ITargetResolver Resolver,
        WorldId? ExpectedWorld,
        string PlanHash);

    private readonly record struct HardFailure(ObjectRef Reference, GsrError Error);

    private readonly record struct MissingTarget(ObjectRef Reference, ErrorCode ErrorCode, string Reason);
}

/// <summary>
/// Built-in resolver that resolves the rule's <see cref="RuleScope.Anchor"/> as its single target. A missing
/// anchor fails with <see cref="ErrorCode.ValidationFailed"/>; world and liveness validation remain enforced by
/// the registry pipeline and are also checked for identity/world consistency on direct calls.
/// </summary>
public sealed class ScopeAnchorTargetResolver : ITargetResolver
{
    public TargetResolverId ResolverKindId { get; } = new(TargetResolverKinds.ScopeAnchor);

    public Result<TargetSnapshot> Resolve(
        in TargetQueryPlan plan,
        in RuleScope scope,
        in RuleWakeup wakeup,
        IRuleQueryContext query)
    {
        Result<string> prepared = BuiltinTargetResolverSupport.Prepare(
            plan,
            scope,
            wakeup,
            query,
            ResolverKindId);
        if (!prepared.IsSuccess)
        {
            return Result<TargetSnapshot>.Failure(prepared.Error);
        }

        if (scope.Anchor is not { } anchor)
        {
            return Result<TargetSnapshot>.Failure(new GsrError(
                ErrorCode.ValidationFailed,
                "Rule scope anchor is not present."));
        }

        return Result<TargetSnapshot>.Success(new TargetSnapshot(
            wakeup.Signal.SimulationTick,
            new[] { anchor },
            prepared.Value));
    }
}

/// <summary>
/// Built-in resolver that resolves the trigger signal subject (<see cref="TriggerSignal.Subject"/>) as its
/// single target. A missing subject fails with <see cref="ErrorCode.ValidationFailed"/>.
/// </summary>
public sealed class TriggerSubjectTargetResolver : ITargetResolver
{
    public TargetResolverId ResolverKindId { get; } = new(TargetResolverKinds.TriggerSubject);

    public Result<TargetSnapshot> Resolve(
        in TargetQueryPlan plan,
        in RuleScope scope,
        in RuleWakeup wakeup,
        IRuleQueryContext query)
    {
        Result<string> prepared = BuiltinTargetResolverSupport.Prepare(
            plan,
            scope,
            wakeup,
            query,
            ResolverKindId);
        if (!prepared.IsSuccess)
        {
            return Result<TargetSnapshot>.Failure(prepared.Error);
        }

        if (wakeup.Signal.Subject is not { } subject)
        {
            return Result<TargetSnapshot>.Failure(new GsrError(
                ErrorCode.ValidationFailed,
                "Trigger signal subject is not present."));
        }

        return Result<TargetSnapshot>.Success(new TargetSnapshot(
            wakeup.Signal.SimulationTick,
            new[] { subject },
            prepared.Value));
    }
}

/// <summary>
/// Built-in resolver for the rule's self object: the scope anchor when present, otherwise the trigger signal
/// subject. When both are present the scope anchor is self and the worlds must match. If neither exists the
/// resolver fails with <see cref="ErrorCode.ValidationFailed"/>.
/// </summary>
public sealed class SelfTargetResolver : ITargetResolver
{
    public TargetResolverId ResolverKindId { get; } = new(TargetResolverKinds.Self);

    public Result<TargetSnapshot> Resolve(
        in TargetQueryPlan plan,
        in RuleScope scope,
        in RuleWakeup wakeup,
        IRuleQueryContext query)
    {
        Result<string> prepared = BuiltinTargetResolverSupport.Prepare(
            plan,
            scope,
            wakeup,
            query,
            ResolverKindId);
        if (!prepared.IsSuccess)
        {
            return Result<TargetSnapshot>.Failure(prepared.Error);
        }

        ObjectRef? candidate = scope.Anchor is { } anchor ? anchor : wakeup.Signal.Subject;
        if (candidate is not { } target)
        {
            return Result<TargetSnapshot>.Failure(new GsrError(
                ErrorCode.ValidationFailed,
                "Rule scope has neither an anchor nor a trigger subject."));
        }

        return Result<TargetSnapshot>.Success(new TargetSnapshot(
            wakeup.Signal.SimulationTick,
            new[] { target },
            prepared.Value));
    }
}

/// <summary>Shared validation and hash preparation for built-in resolvers.</summary>
internal static class BuiltinTargetResolverSupport
{
    public static Result<string> Prepare(
        TargetQueryPlan? plan,
        RuleScope? scope,
        RuleWakeup? wakeup,
        IRuleQueryContext? query,
        TargetResolverId expectedResolverId)
    {
        Result<Unit> validation = TargetQueryPlanValidator.ValidateRequest(
            plan,
            scope,
            wakeup,
            query,
            int.MaxValue,
            int.MaxValue);
        if (!validation.IsSuccess)
        {
            return Result<string>.Failure(validation.Error);
        }

        if (plan!.Resolver != expectedResolverId)
        {
            return Result<string>.Failure(new GsrError(
                ErrorCode.ValidationFailed,
                "Target query plan resolver does not match the built-in resolver kind.",
                $"PlanResolver: '{plan.Resolver.Value}'; BuiltInResolver: '{expectedResolverId.Value}'."));
        }

        Result<WorldId?> expectedWorld = TargetQueryPlanValidator.ResolveExpectedWorld(scope!, wakeup!);
        if (!expectedWorld.IsSuccess)
        {
            return Result<string>.Failure(expectedWorld.Error);
        }

        return Result<string>.Success(TargetQueryPlanHashBuilder.Build(plan, scope!, wakeup!));
    }
}
