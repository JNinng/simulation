using System.Globalization;
using Gsr.Abstractions.Commands;
using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Lifecycle;
using Gsr.Abstractions.Messages;
using Gsr.Abstractions.Numerics;
using Gsr.Abstractions.Results;
using Gsr.Abstractions.Serialization;
using Gsr.Attributes.Contracts;
using Gsr.Domains.StatusEffects.Contracts;
using Gsr.Domains.StatusEffects.Runtime;
using Gsr.Time.Contracts;
using Xunit;

namespace Gsr.StatusEffects.UnitTests;

internal static class StatusEffectTestIds
{
    public static readonly WorldId WorldA = new(1UL, 2UL);
    public static readonly WorldId WorldB = new(3UL, 4UL);
    public static readonly TimeDomainId GameDomain = new("gsr.time.game");
    public static readonly TimeDomainId OtherDomain = new("gsr.time.other");

    public static StableId Id(ulong seed) => new(seed, seed + 10_000UL);

    public static ObjectRef Unit(ulong seed, WorldId? world = null)
    {
        Result<ObjectRef> created = ObjectRef.Create(
            world ?? WorldA,
            ObjectKindId.Create("unit").Value,
            Id(seed));
        if (!created.IsSuccess)
        {
            throw new InvalidOperationException(created.Error.Message);
        }

        return created.Value;
    }

    public static DefinitionRef DefinitionRef(string name = "burn", int major = 1, string hash = "hash-1")
    {
        Result<DefinitionId> id = DefinitionId.Create("test.effects", name);
        if (!id.IsSuccess)
        {
            throw new InvalidOperationException(id.Error.Message);
        }

        return new DefinitionRef(id.Value, new DefinitionVersion(major, 0, 0), hash);
    }

    public static StatusEffectDefinition Definition(
        DefinitionRef reference,
        string effectKindId = "burn",
        TimeDuration? duration = null,
        EffectStackPolicy policy = EffectStackPolicy.Stack,
        int maximumStacks = 1,
        string[]? dispelTags = null,
        string[]? immunityTags = null,
        string payloadSchema = "gsr.test.effect-state",
        int payloadSchemaVersion = 1)
    {
        return new StatusEffectDefinition(
            reference,
            effectKindId,
            duration,
            policy,
            maximumStacks,
            dispelTags ?? Array.Empty<string>(),
            immunityTags ?? Array.Empty<string>(),
            new SchemaId(payloadSchema),
            payloadSchemaVersion);
    }

    public static TimeDuration Duration(long units = 100, TimeDomainId? domain = null)
        => new(domain ?? GameDomain, units);

    public static ApplyStatusEffectRequest Request(
        DefinitionRef definition,
        ObjectRef source,
        ObjectRef target,
        string idempotencyKey,
        byte[]? payload = null,
        CausalityId? causality = null)
    {
        return new ApplyStatusEffectRequest(
            definition,
            source,
            target,
            payload is null ? ReadOnlyMemory<byte>.Empty : new ReadOnlyMemory<byte>(payload),
            causality ?? new CausalityId(Id(999)),
            new IdempotencyKey(idempotencyKey));
    }

    public static ModifierRecord Modifier(
        ulong seed,
        ObjectRef target,
        ObjectRef? source,
        TimePoint createdAt,
        long amount = 5,
        long version = 1)
    {
        return new ModifierRecord(
            new ModifierId(Id(seed)),
            new AttributeKey(target, new AttributeId("health")),
            ModifierOperation.FlatAdd,
            Fixed64.FromInt64(amount),
            "effect",
            0,
            source,
            null,
            createdAt,
            null,
            true,
            version);
    }

    public static TimerRecord Timer(
        ulong seed,
        ObjectRef target,
        TimePoint now,
        long dueUnits = 100,
        byte[]? payload = null)
    {
        return new TimerRecord(
            new TimerId(Id(seed)),
            target,
            new TimerKindId("gsr.test.timer-kind"),
            now.Domain,
            dueUnits,
            null,
            TimerRepeatPolicy.OneShot,
            TimerCatchUpPolicy.CatchUp,
            new SchemaId("gsr.test.timer-payload"),
            1,
            payload is null ? ReadOnlyMemory<byte>.Empty : new ReadOnlyMemory<byte>(payload),
            false,
            0);
    }

    public static EffectTriggerSubscription Subscription(ulong seed = 1, byte[]? payload = null)
    {
        return new EffectTriggerSubscription(
            "gsr.test.trigger-" + seed.ToString(CultureInfo.InvariantCulture),
            new SchemaId("gsr.test.subscription-payload"),
            1,
            payload is null ? ReadOnlyMemory<byte>.Empty : new ReadOnlyMemory<byte>(payload));
    }

    public static Result<EffectInstallResult> EchoInstall(in EffectApplyContext context)
        => Result<EffectInstallResult>.Success(new EffectInstallResult(
            context.Instance.StatePayload,
            context.Instance.StateSchemaVersion));
}

internal sealed class TestClock : IEffectTimeProvider
{
    public TimePoint Now { get; private set; } = new(StatusEffectTestIds.GameDomain, 0);

    public GsrError? Failure { get; set; }

    public int GetNowCallCount { get; private set; }

    public void Set(long units, TimeDomainId? domain = null)
    {
        Now = new TimePoint(domain ?? StatusEffectTestIds.GameDomain, units);
    }

    public Result<TimePoint> GetNow()
    {
        GetNowCallCount++;
        if (Failure is { } error)
        {
            return Result<TimePoint>.Failure(error);
        }

        return Result<TimePoint>.Success(Now);
    }
}

internal sealed class FakeResourcePort<T> where T : class
{
    public List<OwnedResourceKey> PrepareCalls { get; } = new();

    public List<OwnedResourceKey> CommitCalls { get; } = new();

    public List<OwnedResourceKey> RollbackCalls { get; } = new();

    public Dictionary<OwnedResourceKey, T> Prepared { get; } = new();

    public Dictionary<OwnedResourceKey, T> Committed { get; } = new();

    public HashSet<OwnedResourceKey> FailPrepareKeys { get; } = new();

    public HashSet<OwnedResourceKey> FailCommitKeys { get; } = new();

    public HashSet<OwnedResourceKey> FailRollbackKeys { get; } = new();

    public bool FailAllPrepare { get; set; }

    public bool FailAllCommit { get; set; }

    public bool FailAllRollback { get; set; }

    public ErrorCode FailureCode { get; set; } = ErrorCode.InternalError;

    public string FailureMessage { get; set; } = "Fake resource port failure.";

    public Result<Unit> Prepare(OwnedResourceKey key, T resource)
    {
        PrepareCalls.Add(key);
        if (FailAllPrepare || FailPrepareKeys.Contains(key))
        {
            return Failure("prepare", key);
        }

        Prepared[key] = resource;
        return Result<Unit>.Success(Unit.Value);
    }

    public Result<Unit> Commit(OwnedResourceKey key, T resource)
    {
        CommitCalls.Add(key);
        if (FailAllCommit || FailCommitKeys.Contains(key))
        {
            return Failure("commit", key);
        }

        Prepared.Remove(key);
        Committed[key] = resource;
        return Result<Unit>.Success(Unit.Value);
    }

    public Result<Unit> Rollback(OwnedResourceKey key)
    {
        RollbackCalls.Add(key);
        if (FailAllRollback || FailRollbackKeys.Contains(key))
        {
            return Failure("rollback", key);
        }

        Prepared.Remove(key);
        Committed.Remove(key);
        return Result<Unit>.Success(Unit.Value);
    }

    private Result<Unit> Failure(string operation, OwnedResourceKey key)
    {
        return Result<Unit>.Failure(new GsrError(
            FailureCode,
            $"{FailureMessage} ({operation}).",
            $"ResourceKindId='{key.ResourceKindId}'."));
    }
}

internal sealed class FakeModifierPort : IEffectModifierResourcePort
{
    public FakeResourcePort<ModifierRecord> State { get; } = new();

    public Result<Unit> Prepare(OwnedResourceKey key, ModifierRecord modifier)
        => State.Prepare(key, modifier);

    public Result<Unit> Commit(OwnedResourceKey key, ModifierRecord modifier)
        => State.Commit(key, modifier);

    public Result<Unit> Rollback(OwnedResourceKey key) => State.Rollback(key);
}

internal sealed class FakeTimerPort : IEffectTimerResourcePort
{
    public FakeResourcePort<TimerRecord> State { get; } = new();

    public Result<Unit> Prepare(OwnedResourceKey key, TimerRecord timer)
        => State.Prepare(key, timer);

    public Result<Unit> Commit(OwnedResourceKey key, TimerRecord timer)
        => State.Commit(key, timer);

    public Result<Unit> Rollback(OwnedResourceKey key) => State.Rollback(key);
}

internal sealed class FakeSubscriptionPort : IEffectSubscriptionResourcePort
{
    public FakeResourcePort<EffectTriggerSubscription> State { get; } = new();

    public Result<Unit> Prepare(OwnedResourceKey key, EffectTriggerSubscription subscription)
        => State.Prepare(key, subscription);

    public Result<Unit> Commit(OwnedResourceKey key, EffectTriggerSubscription subscription)
        => State.Commit(key, subscription);

    public Result<Unit> Rollback(OwnedResourceKey key) => State.Rollback(key);
}

internal sealed class FakeEffectCleanup : IEffectResourceCleanup
{
    public List<OwnedResourceKey> Calls { get; } = new();

    public List<OwnedResourceKey> Removed { get; } = new();

    public HashSet<OwnedResourceKey> FailKeys { get; } = new();

    public bool FailAll { get; set; }

    public ErrorCode FailureCode { get; set; } = ErrorCode.InternalError;

    public string FailureMessage { get; set; } = "Fake cleanup failure.";

    public Result<Unit> Remove(OwnedResourceKey key)
    {
        Calls.Add(key);
        if (FailAll || FailKeys.Contains(key))
        {
            return Result<Unit>.Failure(new GsrError(
                FailureCode,
                FailureMessage,
                $"ResourceKindId='{key.ResourceKindId}'."));
        }

        Removed.Add(key);
        return Result<Unit>.Success(Unit.Value);
    }
}

internal sealed class FakeStatusEffectHandler : IStatusEffectHandler
{
    public FakeStatusEffectHandler(string effectKindId)
    {
        EffectKindId = effectKindId;
        ApplyBehavior = context => StatusEffectTestIds.EchoInstall(in context);
        RemoveBehavior = _ => Result<Unit>.Success(Unit.Value);
    }

    public string EffectKindId { get; }

    public Func<EffectApplyContext, Result<EffectInstallResult>> ApplyBehavior { get; set; }

    public Func<EffectRemoveContext, Result<Unit>> RemoveBehavior { get; set; }

    public bool ThrowOnApply { get; set; }

    public bool ThrowOnRemove { get; set; }

    public int ApplyCallCount { get; private set; }

    public int RemoveCallCount { get; private set; }

    public EffectApplyContext? LastApplyContext { get; private set; }

    public EffectRemoveContext? LastRemoveContext { get; private set; }

    public Result<EffectInstallResult> Apply(in EffectApplyContext context)
    {
        ApplyCallCount++;
        LastApplyContext = context;
        if (ThrowOnApply)
        {
            throw new InvalidOperationException("Fake handler apply failure.");
        }

        return ApplyBehavior(context);
    }

    public Result<Unit> Remove(in EffectRemoveContext context)
    {
        RemoveCallCount++;
        LastRemoveContext = context;
        if (ThrowOnRemove)
        {
            throw new InvalidOperationException("Fake handler remove failure.");
        }

        return RemoveBehavior(context);
    }
}

internal sealed class FakeImmunityPolicy : IEffectImmunityPolicy
{
    public bool Immune { get; set; }

    public bool Throw { get; set; }

    public Result<bool>? OverrideResult { get; set; }

    public EffectImmunityContext? LastContext { get; private set; }

    public Result<bool> IsImmune(in EffectImmunityContext context)
    {
        LastContext = context;
        if (Throw)
        {
            throw new InvalidOperationException("Fake immunity policy failure.");
        }

        return OverrideResult ?? Result<bool>.Success(Immune);
    }
}

internal sealed class ScriptedCommitPort : IEffectTransactionCommitPort
{
    private readonly EffectTransactionCommitPort _inner = new();

    public Func<IReadOnlyList<IEffectCommitParticipant>, Result<EffectCommitOutcome>>? Handler { get; set; }

    public IReadOnlyList<IEffectCommitParticipant>? LastParticipants { get; private set; }

    public Result<EffectCommitOutcome> Commit(IReadOnlyList<IEffectCommitParticipant> participants)
    {
        LastParticipants = participants;
        return Handler is null ? _inner.Commit(participants) : Handler(participants);
    }
}

internal sealed class StatusEffectTestHarness
{
    public StatusEffectTestHarness(
        IEffectImmunityPolicy? immunityPolicy = null,
        IEffectTransactionCommitPort? commitPort = null,
        IEffectResourceInstaller? installer = null)
    {
        CommitPort = commitPort ?? new EffectTransactionCommitPort();
        Installer = installer ?? new StatusEffectResourceInstaller(
            new EffectResourcePorts(ModifierPort, TimerPort, SubscriptionPort),
            CommitPort);
        Service = new StatusEffectService(
            Definitions,
            Handlers,
            Installer,
            Cleanup,
            CommitPort,
            Clock,
            immunityPolicy);
    }

    public StatusEffectDefinitionRegistry Definitions { get; } = new();

    public StatusEffectHandlerRegistry Handlers { get; } = new();

    public FakeModifierPort ModifierPort { get; } = new();

    public FakeTimerPort TimerPort { get; } = new();

    public FakeSubscriptionPort SubscriptionPort { get; } = new();

    public FakeEffectCleanup Cleanup { get; } = new();

    public TestClock Clock { get; } = new();

    public IEffectTransactionCommitPort CommitPort { get; }

    public IEffectResourceInstaller Installer { get; }

    public StatusEffectService Service { get; }

    public StatusEffectDefinition AddDefinition(StatusEffectDefinition definition)
    {
        Result<Unit> registered = Definitions.Register(definition);
        if (!registered.IsSuccess)
        {
            throw new InvalidOperationException(registered.Error.Message);
        }

        Result<StatusEffectDefinition> canonical = Definitions.Get(definition.Definition);
        if (!canonical.IsSuccess)
        {
            throw new InvalidOperationException(canonical.Error.Message);
        }

        return canonical.Value;
    }

    public FakeStatusEffectHandler AddHandler(
        string effectKindId,
        Func<EffectApplyContext, Result<EffectInstallResult>>? apply = null,
        Func<EffectRemoveContext, Result<Unit>>? remove = null)
    {
        FakeStatusEffectHandler handler = new(effectKindId);
        if (apply is not null)
        {
            handler.ApplyBehavior = apply;
        }

        if (remove is not null)
        {
            handler.RemoveBehavior = remove;
        }

        Result<Unit> registered = Handlers.Register(handler);
        if (!registered.IsSuccess)
        {
            throw new InvalidOperationException(registered.Error.Message);
        }

        return handler;
    }

    public void AddHandler(IStatusEffectHandler handler)
    {
        Result<Unit> registered = Handlers.Register(handler);
        if (!registered.IsSuccess)
        {
            throw new InvalidOperationException(registered.Error.Message);
        }
    }
}

internal static class StatusEffectAssert
{
    public static void InstanceEqual(StatusEffectInstance expected, StatusEffectInstance actual)
    {
        Assert.Equal(expected.Id, actual.Id);
        Assert.Equal(expected.Definition, actual.Definition);
        Assert.Equal(expected.Source, actual.Source);
        Assert.Equal(expected.Target, actual.Target);
        Assert.Equal(expected.AppliedAt, actual.AppliedAt);
        Assert.Equal(expected.ExpiresAt, actual.ExpiresAt);
        Assert.Equal(expected.State, actual.State);
        Assert.Equal(expected.StackCount, actual.StackCount);
        Assert.Equal(expected.StateSchema, actual.StateSchema);
        Assert.Equal(expected.StateSchemaVersion, actual.StateSchemaVersion);
        Assert.Equal(expected.StatePayload.ToArray(), actual.StatePayload.ToArray());
        Assert.Equal(expected.OwnedResources.ToArray(), actual.OwnedResources.ToArray());
        Assert.Equal(expected.Version, actual.Version);
    }

    public static void SnapshotEqual(StatusEffectSnapshot expected, StatusEffectSnapshot actual)
    {
        Assert.Equal(expected.Schema, actual.Schema);
        Assert.Equal(expected.SchemaVersion, actual.SchemaVersion);
        Assert.Equal(expected.NextInstanceOrdinal, actual.NextInstanceOrdinal);
        Assert.Equal(expected.Definitions.Count, actual.Definitions.Count);
        for (int index = 0; index < expected.Definitions.Count; index++)
        {
            StatusEffectDefinition left = expected.Definitions[index];
            StatusEffectDefinition right = actual.Definitions[index];
            Assert.Equal(left.Definition, right.Definition);
            Assert.Equal(left.EffectKindId, right.EffectKindId);
            Assert.Equal(left.Duration, right.Duration);
            Assert.Equal(left.StackPolicy, right.StackPolicy);
            Assert.Equal(left.MaximumStacks, right.MaximumStacks);
            Assert.Equal(left.DispelTags.ToArray(), right.DispelTags.ToArray());
            Assert.Equal(left.ImmunityTags.ToArray(), right.ImmunityTags.ToArray());
            Assert.Equal(left.PayloadSchema, right.PayloadSchema);
            Assert.Equal(left.PayloadSchemaVersion, right.PayloadSchemaVersion);
        }

        Assert.Equal(expected.Instances.Count, actual.Instances.Count);
        for (int index = 0; index < expected.Instances.Count; index++)
        {
            InstanceEqual(expected.Instances[index], actual.Instances[index]);
        }

        Assert.Equal(expected.RemovedTombstones.ToArray(), actual.RemovedTombstones.ToArray());
        Assert.Equal(expected.IdempotencyRecords.Count, actual.IdempotencyRecords.Count);
        for (int index = 0; index < expected.IdempotencyRecords.Count; index++)
        {
            StatusEffectIdempotencySnapshot left = expected.IdempotencyRecords[index];
            StatusEffectIdempotencySnapshot right = actual.IdempotencyRecords[index];
            Assert.Equal(left.IdempotencyKey, right.IdempotencyKey);
            Assert.Equal(left.Definition, right.Definition);
            Assert.Equal(left.Source, right.Source);
            Assert.Equal(left.Target, right.Target);
            Assert.Equal(left.Payload.ToArray(), right.Payload.ToArray());
            Assert.Equal(left.Causality, right.Causality);
            InstanceEqual(left.Result, right.Result);
        }

        Assert.Equal(expected.TimeWatermarks.ToArray(), actual.TimeWatermarks.ToArray());
    }
}
