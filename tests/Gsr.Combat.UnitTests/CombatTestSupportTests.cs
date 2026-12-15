using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Messages;
using Gsr.Abstractions.Numerics;
using Gsr.Abstractions.Results;
using Gsr.Domains.Combat.Contracts;
using Gsr.Domains.Combat.Runtime;
using Gsr.Events.Contracts;
using Xunit;

namespace Gsr.Combat.UnitTests;

internal static class CombatTestSupport
{
    internal static readonly WorldId World = new(1, 2);
    internal static readonly WorldId OtherWorld = new(3, 4);
    internal static readonly ObjectKindId UnitKind = ObjectKindId.Create("unit").Value;
    internal static readonly CausalityId DefaultCausality = new(new StableId(900, 1));

    internal static Fixed64 Fixed(long value) => Fixed64.FromInt64(value);

    internal static Fixed64 Fraction(long numerator, long denominator)
        => FixedMath.Divide(
            Fixed64.FromInt64(numerator),
            Fixed64.FromInt64(denominator),
            FixedRoundingMode.ToEven);

    internal static DamageTypeId Type(string value) => new(value);

    internal static ObjectRef Unit(ulong stableId) => Unit(World, stableId);

    internal static ObjectRef Unit(WorldId world, ulong stableId)
        => ObjectRef.Create(world, UnitKind, new StableId(stableId, stableId + 100)).Value;

    internal static CausalityId CausalityFor(ulong id) => new(new StableId(1000 + id, 1));

    internal static DamageComponent Component(
        string type,
        Fixed64 rawAmount,
        Fixed64? penetration = null)
        => new(new DamageTypeId(type), rawAmount, penetration ?? Fixed64.Zero);

    internal static DamagePacket Packet(
        ObjectRef source,
        ObjectRef target,
        IReadOnlyList<DamageComponent> components,
        CausalityId? causality = null,
        ObjectRef? attackSource = null,
        int transferDepth = 0)
        => new(
            source,
            target,
            components,
            causality ?? DefaultCausality,
            attackSource,
            transferDepth);

    internal static CombatReadContext Read(long tick = 1, CausalityId? causality = null)
        => new(tick, causality ?? DefaultCausality);

    internal static HealthResourceStore Store()
    {
        return new HealthResourceStore();
    }

    internal static HealthResourceStore StoreWith(
        ObjectRef target,
        long current,
        long max,
        long shield = 0)
    {
        HealthResourceStore store = new();
        Result<Unit> created = store.Create(target, Fixed(current), Fixed(max), Fixed(shield));
        Assert.True(created.IsSuccess, created.Error.Message);
        return store;
    }

    internal static HealthResourceStore StoreWith(
        (ObjectRef Target, long Current, long Max, long Shield) first,
        params (ObjectRef Target, long Current, long Max, long Shield)[] rest)
    {
        HealthResourceStore store = new();
        CreateInStore(store, first);
        foreach ((ObjectRef Target, long Current, long Max, long Shield) entry in rest)
        {
            CreateInStore(store, entry);
        }

        return store;
    }

    internal static HealthResourceState StateOf(HealthResourceStore store, ObjectRef target)
    {
        Result<HealthResourceState> result = store.Get(target);
        Assert.True(result.IsSuccess, result.Error.Message);
        return result.Value;
    }

    internal static void AssertState(
        HealthResourceStore store,
        ObjectRef target,
        long current,
        long max,
        long shield,
        bool isDead,
        bool isDestroyed,
        long version)
    {
        HealthResourceState state = StateOf(store, target);
        Assert.Equal(target, state.Target);
        Assert.Equal(Fixed(current), state.Current);
        Assert.Equal(Fixed(max), state.Max);
        Assert.Equal(Fixed(shield), state.Shield);
        Assert.Equal(isDead, state.IsDead);
        Assert.Equal(isDestroyed, state.IsDestroyed);
        Assert.Equal(version, state.Version);
    }

    internal static void AssertSuccess(DamageResult result)
    {
        Assert.True(result.Succeeded, result.Reason);
        Assert.Equal(ErrorCode.None, result.ErrorCode);
        Assert.Null(result.Reason);
        Assert.NotNull(result.Breakdown);
        Assert.NotEmpty(result.Breakdowns);
        Assert.Equal(result.Breakdown, result.Breakdowns[0]);
    }

    internal static void AssertFailure(
        DamageResult result,
        ErrorCode expectedCode,
        string? reasonContains = null)
    {
        Assert.False(result.Succeeded);
        Assert.Equal(expectedCode, result.ErrorCode);
        Assert.Null(result.Breakdown);
        Assert.Empty(result.Breakdowns);
        Assert.Empty(result.DamageEvents);
        Assert.Empty(result.DeathEvents);
        Assert.Empty(result.Events);
        Assert.False(string.IsNullOrWhiteSpace(result.Reason));
        if (reasonContains is not null)
        {
            Assert.Contains(reasonContains, result.Reason!, StringComparison.Ordinal);
        }
    }

    internal static void AssertSnapshotsEqual(
        HealthResourceStoreSnapshot expected,
        HealthResourceStoreSnapshot actual)
    {
        Assert.Equal(expected.Schema, actual.Schema);
        Assert.Equal(expected.SchemaVersion, actual.SchemaVersion);
        Assert.Equal(expected.Entries.ToArray(), actual.Entries.ToArray());
    }

    internal static void AssertBreakdownsEqual(DamageBreakdown expected, DamageBreakdown actual)
    {
        Assert.Equal(expected.Target, actual.Target);
        Assert.Equal(expected.TotalBeforeMitigation, actual.TotalBeforeMitigation);
        Assert.Equal(expected.TotalAfterMitigation, actual.TotalAfterMitigation);
        Assert.Equal(expected.HealthDelta, actual.HealthDelta);
        Assert.Equal(expected.ShieldAbsorbed, actual.ShieldAbsorbed);
        Assert.Equal(expected.ReflectedAmount, actual.ReflectedAmount);
        Assert.Equal(expected.TargetVersion, actual.TargetVersion);
        Assert.Equal(expected.Stages.ToArray(), actual.Stages.ToArray());
    }

    internal static void AssertResultsEqual(DamageResult expected, DamageResult actual)
    {
        Assert.Equal(expected.Succeeded, actual.Succeeded);
        Assert.Equal(expected.ErrorCode, actual.ErrorCode);
        Assert.Equal(expected.Reason, actual.Reason);
        Assert.Equal(expected.Breakdowns.Count, actual.Breakdowns.Count);
        for (int index = 0; index < expected.Breakdowns.Count; index++)
        {
            AssertBreakdownsEqual(expected.Breakdowns[index], actual.Breakdowns[index]);
        }

        Assert.Equal(expected.DamageEvents.ToArray(), actual.DamageEvents.ToArray());
        Assert.Equal(expected.DeathEvents.ToArray(), actual.DeathEvents.ToArray());
        Assert.Equal(expected.Events.ToArray(), actual.Events.ToArray());
    }

    internal static IDamageStageHook Hook(
        string hookId,
        DamageStage stage,
        int priority,
        Func<DamageResolutionContext, Result<Unit>> apply)
        => new DelegateHook(hookId, stage, priority, apply);

    internal static IDamageStageHook SuccessHook(
        string hookId,
        DamageStage stage,
        int priority,
        Action<DamageResolutionContext>? action = null)
        => new DelegateHook(
            hookId,
            stage,
            priority,
            context =>
            {
                action?.Invoke(context);
                return Result<Unit>.Success(default);
            });

    private static void CreateInStore(
        HealthResourceStore store,
        (ObjectRef Target, long Current, long Max, long Shield) entry)
    {
        Result<Unit> created = store.Create(
            entry.Target,
            Fixed(entry.Current),
            Fixed(entry.Max),
            Fixed(entry.Shield));
        Assert.True(created.IsSuccess, created.Error.Message);
    }
}

internal sealed class DelegateHook : IDamageStageHook
{
    private readonly Func<DamageResolutionContext, Result<Unit>> _apply;

    internal DelegateHook(
        string hookId,
        DamageStage stage,
        int priority,
        Func<DamageResolutionContext, Result<Unit>> apply)
    {
        HookId = hookId;
        Stage = stage;
        Priority = priority;
        _apply = apply;
    }

    public string HookId { get; }

    public DamageStage Stage { get; }

    public int Priority { get; }

    public Result<Unit> Apply(DamageResolutionContext context) => _apply(context);
}

internal sealed class DelegateResistanceQuery : IDamageResistanceQuery
{
    private readonly Func<ObjectRef, DamageTypeId, Result<Fixed64>> _query;

    internal DelegateResistanceQuery(Fixed64 resistance)
        : this((_, _) => Result<Fixed64>.Success(resistance))
    {
    }

    internal DelegateResistanceQuery(Func<ObjectRef, DamageTypeId, Result<Fixed64>> query)
    {
        _query = query;
    }

    public Result<Fixed64> GetResistance(ObjectRef target, DamageTypeId damageType)
        => _query(target, damageType);
}

internal sealed class DelegateImmunityQuery : IDamageImmunityQuery
{
    private readonly Func<ObjectRef, DamageTypeId, Result<bool>> _query;

    internal DelegateImmunityQuery(bool immune)
        : this((_, _) => Result<bool>.Success(immune))
    {
    }

    internal DelegateImmunityQuery(Func<ObjectRef, DamageTypeId, Result<bool>> query)
    {
        _query = query;
    }

    public Result<bool> IsImmune(ObjectRef target, DamageTypeId damageType)
        => _query(target, damageType);
}

internal sealed class DelegateReflectionQuery : IShieldReflectionQuery
{
    private readonly Func<ObjectRef, DamageTypeId, Result<Fixed64>> _query;

    internal DelegateReflectionQuery(Fixed64 fraction)
        : this((_, _) => Result<Fixed64>.Success(fraction))
    {
    }

    internal DelegateReflectionQuery(Func<ObjectRef, DamageTypeId, Result<Fixed64>> query)
    {
        _query = query;
    }

    public Result<Fixed64> GetReflectionFraction(ObjectRef target, DamageTypeId damageType)
        => _query(target, damageType);
}

internal sealed class DelegateTargetQuery : ICombatTargetQuery
{
    private readonly Func<ObjectRef, Result<CombatTargetQueryResult>> _query;

    internal DelegateTargetQuery(bool exists, bool destroyed)
        : this(_ => Result<CombatTargetQueryResult>.Success(
            new CombatTargetQueryResult(exists, destroyed)))
    {
    }

    internal DelegateTargetQuery(Func<ObjectRef, Result<CombatTargetQueryResult>> query)
    {
        _query = query;
    }

    public Result<CombatTargetQueryResult> Query(ObjectRef target) => _query(target);
}

internal sealed class DelegateVersionSource : ICombatTargetVersionSource
{
    private readonly Func<ObjectRef, Result<long>> _query;

    internal DelegateVersionSource(long version)
        : this(_ => Result<long>.Success(version))
    {
    }

    internal DelegateVersionSource(Func<ObjectRef, Result<long>> query)
    {
        _query = query;
    }

    public Result<long> GetVersion(ObjectRef target) => _query(target);
}

internal sealed class CheatDeathHook : IDamageStageHook
{
    private bool _used;

    public CheatDeathHook(Fixed64 remainingHealth)
    {
        RemainingHealth = remainingHealth;
    }

    public string HookId => "test.cheat-death";

    public DamageStage Stage => DamageStage.LethalIntercept;

    public int Priority => 0;

    public Fixed64 RemainingHealth { get; }

    public int Calls { get; private set; }

    public Result<Unit> Apply(DamageResolutionContext context)
    {
        Calls++;
        if (!context.IsLethalPending || _used)
        {
            return Result<Unit>.Success(default);
        }

        _used = true;
        return context.PreventDeath(RemainingHealth);
    }
}
