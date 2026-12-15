using Gsr.Abstractions.Commands;
using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Lifecycle;
using Gsr.Abstractions.Messages;
using Gsr.Abstractions.Results;
using Gsr.Abstractions.Serialization;
using Gsr.Attributes.Contracts;
using Gsr.Time.Contracts;

namespace Gsr.Domains.StatusEffects.Contracts;

/// <summary>
/// Immutable persisted status effect instance. <see cref="StatePayload"/> is schema-versioned opaque state owned by
/// the effect handler; <see cref="OwnedResources"/> lists every modifier/timer/subscription installed by the effect
/// in canonical order. Runtime handlers, delegates, and caches are never stored here.
/// </summary>
public sealed record StatusEffectInstance(
    EffectInstanceId Id,
    DefinitionRef Definition,
    ObjectRef Source,
    ObjectRef Target,
    TimePoint AppliedAt,
    TimePoint? ExpiresAt,
    EffectInstanceState State,
    int StackCount,
    SchemaId StateSchema,
    int StateSchemaVersion,
    ReadOnlyMemory<byte> StatePayload,
    IReadOnlyList<OwnedResourceKey> OwnedResources,
    long Version);

/// <summary>Context passed to <see cref="IStatusEffectHandler.Apply"/> during a staged install transaction.</summary>
public sealed record EffectApplyContext(
    StatusEffectInstance Instance,
    TimePoint Now,
    CausalityId Causality,
    IEffectResourceInstallTransaction Resources);

/// <summary>Context passed to <see cref="IStatusEffectHandler.Remove"/> during idempotent resource cleanup.</summary>
public sealed record EffectRemoveContext(
    StatusEffectInstance Instance,
    TimePoint Now,
    string Reason,
    IEffectResourceCleanup Resources);

/// <summary>Handler-produced state payload and schema version for one applied status effect.</summary>
public sealed record EffectInstallResult(
    ReadOnlyMemory<byte> StatePayload,
    int StateSchemaVersion);

/// <summary>
/// Staged resource installation transaction. Stage* methods record deep-copied intentions and never mutate
/// authoritative resource stores. Prepare pre-validates every owning port and returns the resource keys that will
/// be registered. Commit applies all participants atomically or compensates; Rollback releases staged/prepared
/// resources idempotently.
/// </summary>
public interface IEffectResourceInstallTransaction : IDisposable
{
    Result<OwnedResourceKey> StageModifier(ModifierRecord modifier);

    Result<OwnedResourceKey> StageTimer(TimerRecord timer);

    Result<OwnedResourceKey> StageSubscription(EffectTriggerSubscription subscription);

    Result<IReadOnlyList<OwnedResourceKey>> Prepare();

    Result<Unit> Commit();

    Result<Unit> Rollback();
}

/// <summary>Creates a fresh staged resource installation transaction for one effect instance application.</summary>
public interface IEffectResourceInstaller
{
    Result<IEffectResourceInstallTransaction> Begin(StableId ownerInstanceId, IdempotencyKey idempotencyKey);
}

/// <summary>Idempotent cleanup port dispatching one owned resource key to its owning service by resource kind.</summary>
public interface IEffectResourceCleanup
{
    Result<Unit> Remove(OwnedResourceKey key);
}

/// <summary>Stateless runtime handler for one status effect kind. Handlers are registered by effect kind and rebuilt
/// after restore; no delegate or handler instance is persisted.</summary>
public interface IStatusEffectHandler
{
    string EffectKindId { get; }

    Result<EffectInstallResult> Apply(in EffectApplyContext context);

    Result<Unit> Remove(in EffectRemoveContext context);
}

/// <summary>Authoritative status effect lifecycle service (API-DOMAIN-008).</summary>
public interface IStatusEffectService
{
    Result<StatusEffectInstance> Apply(in ApplyStatusEffectRequest request);

    Result<Unit> Remove(EffectInstanceId effectId, string reason);

    Result<int> Dispel(ObjectRef target, IReadOnlyList<string> matchingTags, int maximumCount);

    Result<int> ExpireDue(TimeDomainId domain, long nowUnits, int maximumCount);

    Result<StatusEffectInstance> Get(EffectInstanceId effectId);
}

/// <summary>Reads committed status effect events without publishing directly to the event queue.</summary>
public interface IStatusEffectEventSource
{
    /// <summary>Returns and clears committed events buffered since the previous drain.</summary>
    StatusEffectCommittedEvents DrainCommittedEvents();
}

/// <summary>Explicit logical time source used by status effect operations that do not accept a time point.</summary>
public interface IEffectTimeProvider
{
    Result<TimePoint> GetNow();
}

/// <summary>Typed input to an injected immunity policy.</summary>
public sealed record EffectImmunityContext(
    ObjectRef Target,
    StatusEffectDefinition Definition,
    IReadOnlyList<StatusEffectInstance> ActiveEffects);

/// <summary>Optional domain-specific immunity policy evaluated after built-in dispel/immunity tag checks.</summary>
public interface IEffectImmunityPolicy
{
    /// <summary>Returns <c>true</c> when the target is immune to the definition.</summary>
    Result<bool> IsImmune(in EffectImmunityContext context);
}

/// <summary>Typed input to an optional payload merger for <see cref="EffectStackPolicy.MergePayload"/>.</summary>
public sealed record EffectPayloadMergeContext(
    StatusEffectDefinition Definition,
    ReadOnlyMemory<byte> ExistingPayload,
    ReadOnlyMemory<byte> IncomingPayload,
    int ExistingStackCount,
    int NewStackCount,
    TimePoint Now);

/// <summary>Optional handler capability providing schema-aware payload merging for MergePayload policies. When a
/// handler does not implement this interface the service concatenates existing bytes followed by incoming bytes.</summary>
public interface IEffectPayloadMergeHandler
{
    Result<ReadOnlyMemory<byte>> Merge(in EffectPayloadMergeContext context);
}
