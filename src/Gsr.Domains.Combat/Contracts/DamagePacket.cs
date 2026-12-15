using Gsr.Abstractions.Commands;
using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Messages;
using Gsr.Abstractions.Numerics;
using Gsr.Abstractions.Results;
using Gsr.Abstractions.Serialization;
using Gsr.Events.Contracts;

namespace Gsr.Domains.Combat.Contracts;

/// <summary>
/// Stable identifier of a damage type such as <c>fire</c> or <c>physical</c>. Identifier validation is deliberately
/// independent from any content definition registry; ordering is culture-independent ordinal.
/// </summary>
public readonly record struct DamageTypeId(string Value) : IComparable<DamageTypeId>
{
    public bool IsValid => CombatContractValidation.IsValidIdentifier(Value);

    public int CompareTo(DamageTypeId other) => string.CompareOrdinal(Value, other.Value);

    public static Result<DamageTypeId> Create(string? value)
    {
        if (!CombatContractValidation.IsValidIdentifier(value))
        {
            return Result<DamageTypeId>.Failure(new GsrError(
                ErrorCode.InvalidArgument,
                "DamageTypeId is empty or contains invalid characters.",
                $"Value: '{value}'."));
        }

        return Result<DamageTypeId>.Success(new DamageTypeId(value!));
    }
}

/// <summary>
/// Stable event type and payload schema identities published by the Combat domain.
/// </summary>
public static class CombatEventSchemas
{
    public static SchemaId DamageResolved { get; } = new("gsr.combat.damage-resolved");

    public const int DamageResolvedVersion = 1;

    public static SchemaId DeathCommitted { get; } = new("gsr.combat.death-committed");

    public const int DeathCommittedVersion = 1;
}

/// <summary>
/// Committed fact for one positive damage component applied to a target's health resource. Each target transaction
/// emits at most one event per component ordinal, in stable input component order; components whose actual committed
/// health damage is zero do not emit an event. <see cref="AmountApplied"/> is the positive health damage committed
/// by this component after mitigation, shield absorption, lethal interception and remaining-health capping.
/// <see cref="HealthDelta"/> is the signed health resource change attributed to the component and always equals
/// <c>-AmountApplied</c>. <see cref="TargetVersion"/> is the post-commit version of the target health resource.
/// </summary>
public sealed record DamageResolved(
    ObjectRef Source,
    ObjectRef Target,
    DamageTypeId DamageType,
    Fixed64 AmountApplied,
    Fixed64 HealthDelta,
    ushort ComponentOrdinal,
    long TargetVersion,
    CausalityId Causality) : IGameEvent
{
    public EventTypeId TypeId => new("gsr.combat.damage-resolved");
}

/// <summary>
/// Committed fact for the single alive-to-dead transition of a target. A target emits at most one DeathCommitted
/// event in a damage transaction and at most once over its lifetime.
/// </summary>
public sealed record DeathCommitted(
    ObjectRef Source,
    ObjectRef Target,
    CausalityId Causality,
    long TargetVersion) : IGameEvent
{
    public EventTypeId TypeId => new("gsr.combat.death-committed");
}

/// <summary>
/// One typed damage component. <see cref="RawAmount"/> is non-negative damage before mitigation;
/// <see cref="Penetration"/> is a non-negative resistance fraction subtracted from target resistance in the
/// Mitigation stage.
/// </summary>
public sealed record DamageComponent(DamageTypeId Type, Fixed64 RawAmount, Fixed64 Penetration);

/// <summary>
/// Immutable input damage packet. <see cref="Components"/> order defines stable <c>ComponentOrdinal</c> values;
/// redirected child packets share <see cref="Causality"/> and increment <see cref="TransferDepth"/>.
/// </summary>
public sealed record DamagePacket(
    ObjectRef Source,
    ObjectRef Target,
    IReadOnlyList<DamageComponent> Components,
    CausalityId Causality,
    ObjectRef? AttackSource,
    int TransferDepth);

/// <summary>
/// Mutable per-stage component buffer exposed to hooks. Mutations validate identifiers and non-negative
/// <see cref="Fixed64"/> amounts without clamping, preserve stable ordinal order (insertion order), and return
/// read-only defensive copies from <see cref="Items"/>. A rejected mutation marks the buffer so the pipeline rolls
/// back the whole damage transaction even when the hook ignores the failed result.
/// </summary>
public sealed class DamageComponentsBuffer
{
    private readonly List<DamageComponent> _items;

    public DamageComponentsBuffer()
    {
        _items = new List<DamageComponent>();
    }

    public DamageComponentsBuffer(IReadOnlyList<DamageComponent> components)
    {
        ArgumentNullException.ThrowIfNull(components);
        _items = new List<DamageComponent>(components.Count);
        foreach (DamageComponent? component in components)
        {
            Result<Unit> validation = ValidateComponent(component);
            if (!validation.IsSuccess)
            {
                throw new ArgumentException(validation.Error.Message, nameof(components));
            }

            _items.Add(component!);
        }
    }

    public IReadOnlyList<DamageComponent> Items => Array.AsReadOnly(_items.ToArray());

    internal bool HadInvalidMutation { get; private set; }

    public Result<Unit> Replace(DamageTypeId type, Fixed64 amount)
    {
        if (!type.IsValid)
        {
            return InvalidMutation(
                ErrorCode.ValidationFailed,
                "Replacement damage type is invalid.",
                $"Type: '{type.Value}'.");
        }

        if (amount.Raw < 0)
        {
            return InvalidMutation(
                ErrorCode.ValidationFailed,
                "Replacement damage amount must be non-negative.",
                $"RawAmount: {amount.Raw}.");
        }

        for (int index = 0; index < _items.Count; index++)
        {
            DamageComponent existing = _items[index];
            if (existing.Type == type)
            {
                _items[index] = existing with { RawAmount = amount };
                return Result<Unit>.Success(Unit.Value);
            }
        }

        return InvalidMutation(
            ErrorCode.NotFound,
            "No damage component with the requested type exists.",
            $"Type: '{type.Value}'.");
    }

    public Result<Unit> Add(DamageComponent component)
    {
        Result<Unit> validation = ValidateComponent(component);
        if (!validation.IsSuccess)
        {
            return InvalidMutation(validation.Error.Code, validation.Error.Message, validation.Error.Detail);
        }

        _items.Add(component);
        return Result<Unit>.Success(Unit.Value);
    }

    internal Result<Fixed64> ComputeTotal()
    {
        try
        {
            Fixed64 total = Fixed64.Zero;
            foreach (DamageComponent component in _items)
            {
                total = FixedMath.Add(total, component.RawAmount);
            }

            return Result<Fixed64>.Success(total);
        }
        catch (OverflowException exception)
        {
            return Result<Fixed64>.Failure(new GsrError(
                ErrorCode.DomainRejected,
                "Damage component total overflowed Fixed64.",
                exception.Message));
        }
    }

    internal void SetAmounts(IReadOnlyList<Fixed64> amounts)
    {
        if (amounts.Count != _items.Count)
        {
            throw new InvalidOperationException("Amount list does not match component count.");
        }

        for (int index = 0; index < _items.Count; index++)
        {
            Fixed64 amount = amounts[index];
            if (amount.Raw < 0)
            {
                throw new InvalidOperationException("Component amount must be non-negative.");
            }

            _items[index] = _items[index] with { RawAmount = amount };
        }
    }

    internal void ZeroAll()
    {
        for (int index = 0; index < _items.Count; index++)
        {
            _items[index] = _items[index] with { RawAmount = Fixed64.Zero };
        }
    }

    private Result<Unit> InvalidMutation(ErrorCode code, string message, string? detail = null)
    {
        HadInvalidMutation = true;
        return Result<Unit>.Failure(new GsrError(code, message, detail));
    }

    private static Result<Unit> ValidateComponent(DamageComponent? component)
    {
        if (component is null)
        {
            return Result<Unit>.Failure(new GsrError(
                ErrorCode.InvalidArgument,
                "Damage component is null."));
        }

        if (!component.Type.IsValid)
        {
            return Result<Unit>.Failure(new GsrError(
                ErrorCode.ValidationFailed,
                "Damage component type is invalid.",
                $"Type: '{component.Type.Value}'."));
        }

        if (component.RawAmount.Raw < 0)
        {
            return Result<Unit>.Failure(new GsrError(
                ErrorCode.ValidationFailed,
                "Damage component raw amount must be non-negative.",
                $"RawAmount: {component.RawAmount.Raw}."));
        }

        if (component.Penetration.Raw < 0)
        {
            return Result<Unit>.Failure(new GsrError(
                ErrorCode.ValidationFailed,
                "Damage component penetration must be non-negative.",
                $"Penetration: {component.Penetration.Raw}."));
        }

        return Result<Unit>.Success(Unit.Value);
    }
}

/// <summary>
/// Deterministic redirect/share request recorded by a RedirectAndShare hook. Fraction is a portion of the current
/// packet's components redirected to <see cref="Target"/>; the parent keeps the remaining fraction. Sum of all
/// fractions must not exceed one and allocation never amplifies total damage.
/// </summary>
public sealed record DamageRedirectShare(ObjectRef Target, Fixed64 Fraction);

/// <summary>
/// Fixed public Combat pipeline stage ordinals. Values are persisted in logs/breakdowns and must not be renumbered.
/// </summary>
public enum DamageStage : byte
{
    TargetValidation = 0,
    HitResolution = 10,
    PreDamage = 20,
    RedirectAndShare = 30,
    Mitigation = 40,
    ShieldAbsorbReflect = 50,
    HealthResourceCommit = 60,
    LethalIntercept = 70,
    DeathCommit = 80,
    PublishEvents = 90,
}

/// <summary>
/// One recorded stage decision. For damage-flow stages <see cref="Before"/> and <see cref="After"/> are the stage's
/// primary damage total in <see cref="Fixed64"/> units; HealthResourceCommit, LethalIntercept and DeathCommit use
/// health values; PublishEvents records the total positive applied damage. See XML docs on the pipeline for exact
/// stage semantics.
/// </summary>
public sealed record DamageStageResult(DamageStage Stage, Fixed64 Before, Fixed64 After, string Decision);

/// <summary>
/// Read-only invocation context supplied by the caller. <see cref="ExpectedTargetVersion"/> is an optional
/// optimistic concurrency guard (added as an init-only extension property; the positional contract is unchanged):
/// when set, every target's health resource version must equal this value or the transaction fails with
/// <see cref="ErrorCode.ConcurrencyConflict"/>.
/// </summary>
public sealed record CombatReadContext(long Tick, CausalityId Causality)
{
    public long? ExpectedTargetVersion { get; init; }
}

/// <summary>
/// Result of one damage resolution. The positional four-field contract is unchanged; successful resolutions attach
/// strongly typed event and multi-target breakdown outputs through init-only properties. On failure
/// <see cref="Breakdown"/> and all event lists are null/empty and <see cref="Reason"/> carries the diagnostic.
/// </summary>
public sealed record DamageResult(bool Succeeded, DamageBreakdown? Breakdown, ErrorCode ErrorCode, string? Reason)
{
    public IReadOnlyList<DamageBreakdown> Breakdowns { get; init; } = Array.Empty<DamageBreakdown>();

    public IReadOnlyList<DamageResolved> DamageEvents { get; init; } = Array.Empty<DamageResolved>();

    public IReadOnlyList<DeathCommitted> DeathEvents { get; init; } = Array.Empty<DeathCommitted>();

    public IReadOnlyList<IGameEvent> Events { get; init; } = Array.Empty<IGameEvent>();
}

/// <summary>
/// Synchronous domain interception hook restricted to one fixed stage. Hooks receive only
/// <see cref="DamageResolutionContext"/> and may mutate only stage-authorized state; they never receive a store,
/// world, event queue or commit authority.
/// </summary>
public interface IDamageStageHook
{
    string HookId { get; }

    DamageStage Stage { get; }

    int Priority { get; }

    Result<Unit> Apply(DamageResolutionContext context);
}

/// <summary>
/// Exact public Combat damage entry point (API-DOMAIN-001). Events are returned in <see cref="DamageResult"/> only
/// after the transaction commits; they are never written directly to an event queue.
/// </summary>
public interface ICombatService
{
    DamageResult Resolve(DamagePacket packet, in CombatReadContext context);
}

/// <summary>
/// Optional explicit-idempotency entry point implemented by <c>DamagePipeline</c> without changing the exact
/// <see cref="ICombatService"/> signature. Repeating an equal key and equal content returns the originally committed
/// result without re-applying health changes or duplicating events.
/// </summary>
public interface IIdempotentCombatService
{
    DamageResult Resolve(DamagePacket packet, in CombatReadContext context, IdempotencyKey idempotencyKey);
}

/// <summary>
/// Mutable state shared by the per-stage <see cref="DamageResolutionContext"/> wrappers of one target packet.
/// It is internal so hooks can only reach it through authorized context methods and read-only properties.
/// </summary>
internal sealed class DamageResolutionState
{
    public bool IsCancelled { get; set; }

    public string? CancelReason { get; set; }

    public List<DamageRedirectShare> Shares { get; } = new();

    public Fixed64? ResistanceOverride { get; set; }

    public Fixed64? ReflectionFractionOverride { get; set; }

    public bool DeathPrevented { get; set; }

    public Fixed64 PreventedHealth { get; set; }

    public Fixed64 TargetHealthBefore { get; set; }

    public Fixed64 TargetHealthAfterDamage { get; set; }

    public Fixed64 TargetMaxHealth { get; set; }

    public Fixed64 TargetShieldBefore { get; set; }

    public bool IsLethalPending { get; set; }

    public GsrError? IllegalError { get; private set; }

    public void MarkIllegal(GsrError error)
    {
        IllegalError ??= error;
    }
}

/// <summary>
/// Context handed to one stage hook invocation. <see cref="StageIndex"/> is the fixed numeric <see cref="DamageStage"/>
/// ordinal; <see cref="Stage"/> exposes the typed value. All mutation methods verify that the current stage
/// authorizes them; a rejected or out-of-stage mutation is recorded and causes the pipeline to roll back the entire
/// damage transaction. The context exposes no store, world, event queue or arbitrary write access.
/// </summary>
public sealed record DamageResolutionContext(
    DamagePacket Packet,
    DamageComponentsBuffer Components,
    int StageIndex,
    int MaxTransferDepth)
{
    internal DamageResolutionState State { get; init; } = new();

    public DamageStage Stage => (DamageStage)StageIndex;

    public bool IsCancelled => State.IsCancelled;

    public string? CancelReason => State.CancelReason;

    public IReadOnlyList<DamageRedirectShare> RedirectShares =>
        Array.AsReadOnly(State.Shares.ToArray());

    public Fixed64? ResistanceOverride => State.ResistanceOverride;

    public Fixed64? ReflectionFractionOverride => State.ReflectionFractionOverride;

    public bool DeathPrevented => State.DeathPrevented;

    public Fixed64 PreventedHealth => State.PreventedHealth;

    public bool IsLethalPending => State.IsLethalPending;

    public Fixed64 TargetHealthBefore => State.TargetHealthBefore;

    public Fixed64 TargetHealthAfterDamage => State.TargetHealthAfterDamage;

    public Fixed64 TargetMaxHealth => State.TargetMaxHealth;

    public Fixed64 TargetShieldBefore => State.TargetShieldBefore;

    public bool HasIllegalMutation => State.IllegalError.HasValue;

    public GsrError? IllegalMutationError => State.IllegalError;

    /// <summary>
    /// Cancels the remaining damage (for example a miss or block). Authorized only in HitResolution and PreDamage;
    /// components are zeroed preserving their ordinals and no positive damage or event can result.
    /// </summary>
    public Result<Unit> Cancel(string? reason)
    {
        if (StageIndex != (int)DamageStage.HitResolution && StageIndex != (int)DamageStage.PreDamage)
        {
            return Illegal(
                ErrorCode.PermissionDenied,
                "Cancel is only authorized in HitResolution and PreDamage stages.",
                $"StageIndex: {StageIndex}.");
        }

        if (string.IsNullOrWhiteSpace(reason))
        {
            return Illegal(ErrorCode.ValidationFailed, "Cancel reason must be non-empty.");
        }

        if (State.IsCancelled)
        {
            return Illegal(ErrorCode.InvalidState, "Damage packet is already cancelled.");
        }

        State.IsCancelled = true;
        State.CancelReason = reason;
        return Result<Unit>.Success(Unit.Value);
    }

    /// <summary>
    /// Requests a deterministic share of the current packet's damage be redirected to <paramref name="target"/>.
    /// Authorized only in RedirectAndShare. Fractions must be in (0, 1], targets must be same-world and distinct,
    /// and the total fraction must not exceed one.
    /// </summary>
    public Result<Unit> AddRedirectShare(ObjectRef target, Fixed64 fraction)
    {
        if (StageIndex != (int)DamageStage.RedirectAndShare)
        {
            return Illegal(
                ErrorCode.PermissionDenied,
                "Redirect shares are only authorized in the RedirectAndShare stage.",
                $"StageIndex: {StageIndex}.");
        }

        if (!CombatContractValidation.IsValidObjectRef(target))
        {
            return Illegal(ErrorCode.ValidationFailed, "Redirect target reference is invalid.");
        }

        if (target.World != Packet.Target.World)
        {
            return Illegal(
                ErrorCode.WrongWorld,
                "Redirect target belongs to a different world.",
                $"TargetWorld: '{target.World.High}:{target.World.Low}'.");
        }

        if (target == Packet.Target)
        {
            return Illegal(
                ErrorCode.DomainRejected,
                "Redirect target must differ from the current target.");
        }

        if (fraction.Raw <= 0 || fraction.Raw > Fixed64.One.Raw)
        {
            return Illegal(
                ErrorCode.ValidationFailed,
                "Redirect share fraction must be in (0, 1].",
                $"FractionRaw: {fraction.Raw}.");
        }

        Fixed64 sum = fraction;
        try
        {
            foreach (DamageRedirectShare share in State.Shares)
            {
                if (share.Target == target)
                {
                    return Illegal(
                        ErrorCode.ValidationFailed,
                        "Duplicate redirect target share in one damage packet.");
                }

                sum = FixedMath.Add(sum, share.Fraction);
            }
        }
        catch (OverflowException exception)
        {
            return Illegal(
                ErrorCode.ValidationFailed,
                "Total redirect share fraction overflowed.",
                exception.Message);
        }

        if (sum.Raw > Fixed64.One.Raw)
        {
            return Illegal(
                ErrorCode.ValidationFailed,
                "Total redirect share fraction must not exceed one.",
                $"TotalFractionRaw: {sum.Raw}.");
        }

        State.Shares.Add(new DamageRedirectShare(target, fraction));
        return Result<Unit>.Success(Unit.Value);
    }

    /// <summary>
    /// Overrides the resistance fraction for all components of this packet. Authorized only in Mitigation; fraction
    /// must be in [0, 1] and is applied with the same penetration formula as queried resistance.
    /// </summary>
    public Result<Unit> OverrideResistance(Fixed64 resistance)
    {
        if (StageIndex != (int)DamageStage.Mitigation)
        {
            return Illegal(
                ErrorCode.PermissionDenied,
                "Resistance override is only authorized in the Mitigation stage.",
                $"StageIndex: {StageIndex}.");
        }

        if (resistance.Raw < 0 || resistance.Raw > Fixed64.One.Raw)
        {
            return Illegal(
                ErrorCode.ValidationFailed,
                "Resistance fraction must be in [0, 1].",
                $"ResistanceRaw: {resistance.Raw}.");
        }

        State.ResistanceOverride = resistance;
        return Result<Unit>.Success(Unit.Value);
    }

    /// <summary>
    /// Overrides the shield reflection fraction for all components of this packet. Authorized only in
    /// ShieldAbsorbReflect; fraction must be in [0, 1].
    /// </summary>
    public Result<Unit> OverrideReflectionFraction(Fixed64 fraction)
    {
        if (StageIndex != (int)DamageStage.ShieldAbsorbReflect)
        {
            return Illegal(
                ErrorCode.PermissionDenied,
                "Reflection fraction override is only authorized in the ShieldAbsorbReflect stage.",
                $"StageIndex: {StageIndex}.");
        }

        if (fraction.Raw < 0 || fraction.Raw > Fixed64.One.Raw)
        {
            return Illegal(
                ErrorCode.ValidationFailed,
                "Reflection fraction must be in [0, 1].",
                $"FractionRaw: {fraction.Raw}.");
        }

        State.ReflectionFractionOverride = fraction;
        return Result<Unit>.Success(Unit.Value);
    }

    /// <summary>
    /// Prevents the pending lethal transition and leaves the target at <paramref name="remainingHealth"/>.
    /// Authorized only in LethalIntercept when the current packet actually drove health to zero. The restored value
    /// must be positive, at most maximum health, and no greater than health before this damage transaction.
    /// </summary>
    public Result<Unit> PreventDeath(Fixed64 remainingHealth)
    {
        if (StageIndex != (int)DamageStage.LethalIntercept)
        {
            return Illegal(
                ErrorCode.PermissionDenied,
                "PreventDeath is only authorized in the LethalIntercept stage.",
                $"StageIndex: {StageIndex}.");
        }

        if (!State.IsLethalPending)
        {
            return Illegal(
                ErrorCode.InvalidState,
                "PreventDeath requires a pending lethal transition.");
        }

        if (State.DeathPrevented)
        {
            return Illegal(
                ErrorCode.InvalidState,
                "Lethal transition was already prevented in this stage.");
        }

        if (remainingHealth.Raw <= 0 ||
            remainingHealth.Raw > State.TargetMaxHealth.Raw ||
            remainingHealth.Raw > State.TargetHealthBefore.Raw)
        {
            return Illegal(
                ErrorCode.ValidationFailed,
                "Remaining health after death interception is out of range.",
                $"RemainingHealthRaw: {remainingHealth.Raw}; " +
                $"MaxHealthRaw: {State.TargetMaxHealth.Raw}; " +
                $"HealthBeforeRaw: {State.TargetHealthBefore.Raw}.");
        }

        State.DeathPrevented = true;
        State.PreventedHealth = remainingHealth;
        return Result<Unit>.Success(Unit.Value);
    }

    public Result<Unit> PreventDeath() => PreventDeath(Fixed64.One);

    private Result<Unit> Illegal(ErrorCode code, string message, string? detail = null)
    {
        GsrError error = new(code, message, detail);
        State.MarkIllegal(error);
        return Result<Unit>.Failure(error);
    }
}

/// <summary>Schema identities for persisted Combat domain snapshots.</summary>
public static class CombatSnapshotSchemas
{
    public static SchemaId HealthStore { get; } = new("gsr.combat.health-store");

    public const int HealthStoreVersion = 1;
}

/// <summary>
/// Immutable health resource state for one object. <see cref="Max"/> must be positive, <see cref="Current"/> and
/// <see cref="Shield"/> non-negative, and <see cref="Current"/> not greater than <see cref="Max"/>; values are never
/// clamped. <see cref="Version"/> starts at 1 and increments once per successful state-changing transaction.
/// </summary>
public sealed record HealthResourceState(
    ObjectRef Target,
    Fixed64 Current,
    Fixed64 Max,
    Fixed64 Shield,
    bool IsDead,
    bool IsDestroyed,
    long Version);

/// <summary>
/// Versioned explicit snapshot of the health resource store. Entries are ordered deterministically by canonical
/// <see cref="ObjectRef"/> identity and contain no runtime handles, delegates, locks or thread identifiers.
/// </summary>
public sealed record HealthResourceStoreSnapshot(
    SchemaId Schema,
    int SchemaVersion,
    IReadOnlyList<HealthResourceState> Entries);

/// <summary>
/// Authoritative Combat health resource store. It owns current/max health, shield absorption pool, dead and destroyed
/// lifecycle flags, and per-target version. All state is private and only exposed through validated operations and
/// immutable snapshots. Ranges are validated with checked semantics and never clamped. The pipeline stages mutations
/// transactionally and commits them through an internal atomic batch that verifies expected base states.
/// </summary>
public sealed class HealthResourceStore : ICombatTargetVersionSource
{
    private readonly object _sync = new();
    private Dictionary<ObjectRef, HealthResourceState> _states = new();

    public Result<Unit> Create(ObjectRef target, Fixed64 maxHealth)
        => Create(target, maxHealth, maxHealth, Fixed64.Zero);

    public Result<Unit> Create(ObjectRef target, Fixed64 currentHealth, Fixed64 maxHealth)
        => Create(target, currentHealth, maxHealth, Fixed64.Zero);

    public Result<Unit> Create(
        ObjectRef target,
        Fixed64 currentHealth,
        Fixed64 maxHealth,
        Fixed64 shield)
    {
        Result<Unit> validation = ValidateStateValues(target, currentHealth, maxHealth, shield, isDead: false);
        if (!validation.IsSuccess)
        {
            return validation;
        }

        lock (_sync)
        {
            if (_states.ContainsKey(target))
            {
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.DuplicateIdentity,
                    "Health resource already exists for target.",
                    $"Target: '{CombatContractValidation.FormatObjectRef(target)}'."));
            }

            _states.Add(
                target,
                new HealthResourceState(
                    target,
                    currentHealth,
                    maxHealth,
                    shield,
                    IsDead: false,
                    IsDestroyed: false,
                    Version: 1));
            return Result<Unit>.Success(Unit.Value);
        }
    }

    public Result<Unit> Set(
        ObjectRef target,
        Fixed64 currentHealth,
        Fixed64 maxHealth,
        Fixed64 shield)
    {
        Result<Unit> validation = ValidateStateValues(target, currentHealth, maxHealth, shield, isDead: false);
        if (!validation.IsSuccess)
        {
            return validation;
        }

        lock (_sync)
        {
            if (!_states.TryGetValue(target, out HealthResourceState? existing))
            {
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.NotFound,
                    "Health resource does not exist for target.",
                    $"Target: '{CombatContractValidation.FormatObjectRef(target)}'."));
            }

            if (existing.IsDestroyed)
            {
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.DomainRejected,
                    "Destroyed target health cannot be modified.",
                    $"Target: '{CombatContractValidation.FormatObjectRef(target)}'."));
            }

            if (existing.IsDead)
            {
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.DomainRejected,
                    "Dead target health cannot be modified.",
                    $"Target: '{CombatContractValidation.FormatObjectRef(target)}'."));
            }

            if (existing.Version == long.MaxValue)
            {
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.CoreInvariantViolation,
                    "Health resource version overflowed.",
                    $"Target: '{CombatContractValidation.FormatObjectRef(target)}'."));
            }

            _states[target] = new HealthResourceState(
                target,
                currentHealth,
                maxHealth,
                shield,
                IsDead: false,
                IsDestroyed: false,
                Version: existing.Version + 1);
            return Result<Unit>.Success(Unit.Value);
        }
    }

    public Result<HealthResourceState> Get(ObjectRef target)
    {
        if (!CombatContractValidation.IsValidObjectRef(target))
        {
            return Result<HealthResourceState>.Failure(new GsrError(
                ErrorCode.InvalidArgument,
                "Health target reference is invalid."));
        }

        lock (_sync)
        {
            if (!_states.TryGetValue(target, out HealthResourceState? state))
            {
                return Result<HealthResourceState>.Failure(new GsrError(
                    ErrorCode.NotFound,
                    "Health resource does not exist for target.",
                    $"Target: '{CombatContractValidation.FormatObjectRef(target)}'."));
            }

            return Result<HealthResourceState>.Success(state);
        }
    }

    public Result<long> GetVersion(ObjectRef target)
    {
        Result<HealthResourceState> state = Get(target);
        return state.IsSuccess
            ? Result<long>.Success(state.Value.Version)
            : Result<long>.Failure(state.Error);
    }

    public Result<Unit> Destroy(ObjectRef target)
    {
        if (!CombatContractValidation.IsValidObjectRef(target))
        {
            return Result<Unit>.Failure(new GsrError(
                ErrorCode.InvalidArgument,
                "Health target reference is invalid."));
        }

        lock (_sync)
        {
            if (!_states.TryGetValue(target, out HealthResourceState? existing))
            {
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.NotFound,
                    "Health resource does not exist for target.",
                    $"Target: '{CombatContractValidation.FormatObjectRef(target)}'."));
            }

            if (existing.IsDestroyed)
            {
                return Result<Unit>.Success(Unit.Value);
            }

            if (existing.Version == long.MaxValue)
            {
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.CoreInvariantViolation,
                    "Health resource version overflowed.",
                    $"Target: '{CombatContractValidation.FormatObjectRef(target)}'."));
            }

            _states[target] = existing with
            {
                IsDestroyed = true,
                Version = existing.Version + 1,
            };
            return Result<Unit>.Success(Unit.Value);
        }
    }

    public HealthResourceStoreSnapshot ExportSnapshot()
    {
        lock (_sync)
        {
            HealthResourceState[] entries = new HealthResourceState[_states.Count];
            _states.Values.CopyTo(entries, 0);
            Array.Sort(entries, CompareStates);
            return new HealthResourceStoreSnapshot(
                CombatSnapshotSchemas.HealthStore,
                CombatSnapshotSchemas.HealthStoreVersion,
                Array.AsReadOnly(entries));
        }
    }

    public static Result<HealthResourceStore> RestoreSnapshot(HealthResourceStoreSnapshot? snapshot)
    {
        HealthResourceStore store = new();
        Result<Unit> restored = store.Restore(snapshot);
        return restored.IsSuccess
            ? Result<HealthResourceStore>.Success(store)
            : Result<HealthResourceStore>.Failure(restored.Error);
    }

    public Result<Unit> Restore(HealthResourceStoreSnapshot? snapshot)
    {
        if (snapshot is null)
        {
            return Result<Unit>.Failure(new GsrError(
                ErrorCode.InvalidArgument,
                "Health snapshot is null."));
        }

        if (snapshot.Schema != CombatSnapshotSchemas.HealthStore ||
            snapshot.SchemaVersion != CombatSnapshotSchemas.HealthStoreVersion)
        {
            return Result<Unit>.Failure(new GsrError(
                ErrorCode.SchemaMismatch,
                "Health snapshot schema or version is not supported.",
                $"Schema: '{snapshot.Schema.Value}'; SchemaVersion: {snapshot.SchemaVersion}."));
        }

        if (snapshot.Entries is null)
        {
            return Result<Unit>.Failure(new GsrError(
                ErrorCode.CorruptData,
                "Health snapshot entries list is null."));
        }

        Dictionary<ObjectRef, HealthResourceState> restored = new();
        foreach (HealthResourceState? entry in snapshot.Entries)
        {
            if (entry is null)
            {
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.CorruptData,
                    "Health snapshot contains a null entry."));
            }

            Result<Unit> validation = ValidateSnapshotEntry(entry);
            if (!validation.IsSuccess)
            {
                return validation;
            }

            if (!restored.TryAdd(entry.Target, entry))
            {
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.DuplicateIdentity,
                    "Health snapshot contains duplicate target entries.",
                    $"Target: '{CombatContractValidation.FormatObjectRef(entry.Target)}'."));
            }
        }

        lock (_sync)
        {
            _states = restored;
            return Result<Unit>.Success(Unit.Value);
        }
    }

    internal bool TryGetStateCopy(ObjectRef target, out HealthResourceState state)
    {
        lock (_sync)
        {
            if (_states.TryGetValue(target, out HealthResourceState? found))
            {
                state = found;
                return true;
            }

            state = null!;
            return false;
        }
    }

    internal Result<Unit> CommitBatch(IReadOnlyList<HealthStateUpdate> updates)
    {
        if (updates is null || updates.Count == 0)
        {
            return Result<Unit>.Success(Unit.Value);
        }

        lock (_sync)
        {
            foreach (HealthStateUpdate update in updates)
            {
                if (!_states.TryGetValue(update.Updated.Target, out HealthResourceState? current))
                {
                    return Result<Unit>.Failure(new GsrError(
                        ErrorCode.ConcurrencyConflict,
                        "Target health resource disappeared during resolution.",
                        $"Target: '{CombatContractValidation.FormatObjectRef(update.Updated.Target)}'."));
                }

                if (!current.Equals(update.Expected))
                {
                    return Result<Unit>.Failure(new GsrError(
                        ErrorCode.ConcurrencyConflict,
                        "Target health resource changed during resolution.",
                        $"Target: '{CombatContractValidation.FormatObjectRef(update.Updated.Target)}'."));
                }

                Result<Unit> validation = ValidateFullState(update.Updated);
                if (!validation.IsSuccess)
                {
                    return validation;
                }
            }

            Dictionary<ObjectRef, HealthResourceState> next = new(_states);
            foreach (HealthStateUpdate update in updates)
            {
                next[update.Updated.Target] = update.Updated;
            }

            _states = next;
            return Result<Unit>.Success(Unit.Value);
        }
    }

    internal static Result<Unit> ValidateFullState(HealthResourceState? state)
    {
        if (state is null)
        {
            return Result<Unit>.Failure(new GsrError(
                ErrorCode.CorruptData,
                "Health state is null."));
        }

        if (state.Version <= 0)
        {
            return Result<Unit>.Failure(new GsrError(
                ErrorCode.CorruptData,
                "Health state version must be positive.",
                $"Target: '{CombatContractValidation.FormatObjectRef(state.Target)}'; Version: {state.Version}."));
        }

        Result<Unit> values = ValidateStateValues(
            state.Target,
            state.Current,
            state.Max,
            state.Shield,
            state.IsDead,
            ErrorCode.CorruptData);
        if (!values.IsSuccess)
        {
            return values;
        }

        if (state.IsDead && state.Current.Raw != 0)
        {
            return Result<Unit>.Failure(new GsrError(
                ErrorCode.CorruptData,
                "Dead health state must have zero current health.",
                $"Target: '{CombatContractValidation.FormatObjectRef(state.Target)}'; CurrentRaw: {state.Current.Raw}."));
        }

        return Result<Unit>.Success(Unit.Value);
    }

    private static Result<Unit> ValidateSnapshotEntry(HealthResourceState entry)
        => ValidateFullState(entry);

    private static Result<Unit> ValidateStateValues(
        ObjectRef target,
        Fixed64 currentHealth,
        Fixed64 maxHealth,
        Fixed64 shield,
        bool isDead,
        ErrorCode valueErrorCode = ErrorCode.ValidationFailed)
    {
        if (!CombatContractValidation.IsValidObjectRef(target))
        {
            return Result<Unit>.Failure(new GsrError(
                valueErrorCode == ErrorCode.CorruptData ? ErrorCode.CorruptData : ErrorCode.InvalidArgument,
                "Health target reference is invalid."));
        }

        if (maxHealth.Raw <= 0)
        {
            return Result<Unit>.Failure(new GsrError(
                valueErrorCode,
                "Maximum health must be positive.",
                $"Target: '{CombatContractValidation.FormatObjectRef(target)}'; MaxRaw: {maxHealth.Raw}."));
        }

        if (currentHealth.Raw < 0)
        {
            return Result<Unit>.Failure(new GsrError(
                valueErrorCode,
                "Current health must be non-negative.",
                $"Target: '{CombatContractValidation.FormatObjectRef(target)}'; CurrentRaw: {currentHealth.Raw}."));
        }

        if (currentHealth.Raw > maxHealth.Raw)
        {
            return Result<Unit>.Failure(new GsrError(
                valueErrorCode,
                "Current health must not exceed maximum health.",
                $"Target: '{CombatContractValidation.FormatObjectRef(target)}'; " +
                $"CurrentRaw: {currentHealth.Raw}; MaxRaw: {maxHealth.Raw}."));
        }

        if (shield.Raw < 0)
        {
            return Result<Unit>.Failure(new GsrError(
                valueErrorCode,
                "Shield value must be non-negative.",
                $"Target: '{CombatContractValidation.FormatObjectRef(target)}'; ShieldRaw: {shield.Raw}."));
        }

        if (isDead && currentHealth.Raw != 0)
        {
            return Result<Unit>.Failure(new GsrError(
                valueErrorCode,
                "Dead health state must have zero current health.",
                $"Target: '{CombatContractValidation.FormatObjectRef(target)}'; CurrentRaw: {currentHealth.Raw}."));
        }

        return Result<Unit>.Success(Unit.Value);
    }

    private static int CompareStates(HealthResourceState left, HealthResourceState right)
        => CombatContractValidation.CompareObjectRef(left.Target, right.Target);
}

internal readonly record struct HealthStateUpdate(
    HealthResourceState Expected,
    HealthResourceState Updated);

/// <summary>Optional target existence/destroyed query port used during TargetValidation.</summary>
public sealed record CombatTargetQueryResult(bool Exists, bool Destroyed);

public interface ICombatTargetQuery
{
    Result<CombatTargetQueryResult> Query(ObjectRef target);
}

/// <summary>
/// Optional target version source. When injected it must agree with the authoritative health resource version at
/// resolution start; disagreement fails the transaction with <see cref="ErrorCode.ConcurrencyConflict"/>.
/// </summary>
public interface ICombatTargetVersionSource
{
    Result<long> GetVersion(ObjectRef target);
}

/// <summary>Optional resistance fraction query. Fraction must be in [0, 1]; failures roll back the transaction.</summary>
public interface IDamageResistanceQuery
{
    Result<Fixed64> GetResistance(ObjectRef target, DamageTypeId damageType);
}

/// <summary>Optional immunity query. Any immune component rejects the whole packet with DomainRejected.</summary>
public interface IDamageImmunityQuery
{
    Result<bool> IsImmune(ObjectRef target, DamageTypeId damageType);
}

/// <summary>Optional shield reflection fraction query. Fraction must be in [0, 1].</summary>
public interface IShieldReflectionQuery
{
    Result<Fixed64> GetReflectionFraction(ObjectRef target, DamageTypeId damageType);
}

/// <summary>
/// Deterministic resolution budgets. Defaults are conservative and fixed; invalid options are rejected at pipeline
/// construction. Exceeding budgets during resolution rolls back the whole damage transaction with
/// <see cref="ErrorCode.BudgetExceeded"/>.
/// </summary>
public sealed record DamagePipelineOptions(
    int MaxTransferDepth = 8,
    int MaxComponentsPerPacket = 64,
    int MaxTransfersPerResolution = 32,
    int MaxHooksPerStage = 64)
{
    public static DamagePipelineOptions Default { get; } = new();

    public Result<Unit> Validate()
    {
        if (MaxTransferDepth < 0 || MaxTransferDepth > 1024)
        {
            return Result<Unit>.Failure(new GsrError(
                ErrorCode.ValidationFailed,
                "MaxTransferDepth must be in [0, 1024].",
                $"MaxTransferDepth: {MaxTransferDepth}."));
        }

        if (MaxComponentsPerPacket < 1 || MaxComponentsPerPacket > 4096)
        {
            return Result<Unit>.Failure(new GsrError(
                ErrorCode.ValidationFailed,
                "MaxComponentsPerPacket must be in [1, 4096].",
                $"MaxComponentsPerPacket: {MaxComponentsPerPacket}."));
        }

        if (MaxTransfersPerResolution < 0 || MaxTransfersPerResolution > 4096)
        {
            return Result<Unit>.Failure(new GsrError(
                ErrorCode.ValidationFailed,
                "MaxTransfersPerResolution must be in [0, 4096].",
                $"MaxTransfersPerResolution: {MaxTransfersPerResolution}."));
        }

        if (MaxHooksPerStage < 1 || MaxHooksPerStage > 1024)
        {
            return Result<Unit>.Failure(new GsrError(
                ErrorCode.ValidationFailed,
                "MaxHooksPerStage must be in [1, 1024].",
                $"MaxHooksPerStage: {MaxHooksPerStage}."));
        }

        return Result<Unit>.Success(Unit.Value);
    }
}

internal static class CombatContractValidation
{
    private const int MaxIdentifierLength = 128;

    internal static bool IsValidIdentifier(string? value)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length > MaxIdentifierLength)
        {
            return false;
        }

        if (!string.Equals(value, value.Trim(), StringComparison.Ordinal))
        {
            return false;
        }

        foreach (char character in value)
        {
            if (!(char.IsAsciiLetterOrDigit(character) || character is '.' or '_' or '-'))
            {
                return false;
            }
        }

        return true;
    }

    internal static bool IsValidObjectRef(ObjectRef target)
        => !target.World.IsEmpty && !string.IsNullOrEmpty(target.Kind.Value) && !target.Id.IsEmpty;

    internal static int CompareObjectRef(ObjectRef left, ObjectRef right)
    {
        int comparison = left.World.High.CompareTo(right.World.High);
        if (comparison != 0)
        {
            return comparison;
        }

        comparison = left.World.Low.CompareTo(right.World.Low);
        if (comparison != 0)
        {
            return comparison;
        }

        comparison = string.CompareOrdinal(left.Kind.Value, right.Kind.Value);
        if (comparison != 0)
        {
            return comparison;
        }

        comparison = left.Id.High.CompareTo(right.Id.High);
        if (comparison != 0)
        {
            return comparison;
        }

        return left.Id.Low.CompareTo(right.Id.Low);
    }

    internal static string FormatObjectRef(ObjectRef target)
        => string.Create(
            System.Globalization.CultureInfo.InvariantCulture,
            $"{target.World.High}:{target.World.Low}/{target.Kind.Value}/{target.Id.High}:{target.Id.Low}");
}
