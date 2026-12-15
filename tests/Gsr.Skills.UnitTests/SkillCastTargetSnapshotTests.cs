using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Results;
using Gsr.Domains.Skills.Contracts;
using Xunit;

namespace Gsr.Skills.UnitTests;

public sealed class SkillCastTargetSnapshotTests
{
    [Fact]
    public void RequestCast_RequestOrderPolicy_PreservesInputTargetOrder()
    {
        SkillCastTestHarness harness = new();
        SkillDefinition definition = harness.AddDefinition(SkillCastTestIds.Definition(
            SkillCastTestIds.DefinitionRef(),
            windup: 10,
            targetPolicy: SkillTargetSnapshotPolicy.RequestOrder));
        ObjectRef targetA = SkillCastTestIds.Object(20);
        ObjectRef targetB = SkillCastTestIds.Object(10);
        ObjectRef targetC = SkillCastTestIds.Object(30);

        Result<StableId> result = harness.Machine.RequestCast(SkillCastTestIds.Request(
            definition.Definition,
            SkillCastTestIds.Object(1),
            SkillCastTestIds.Causality(2),
            targetA,
            targetB,
            targetC));

        Assert.True(result.IsSuccess, result.Error.Message);
        CastInstance cast = harness.Machine.GetCast(result.Value).Value;
        Assert.Equal(new[] { targetA, targetB, targetC }, cast.TargetSnapshot.ToArray());
        CastRequested requested = Assert.IsType<CastRequested>(harness.DrainEvents()[0]);
        Assert.Equal(new[] { targetA, targetB, targetC }, requested.TargetSnapshot.ToArray());
    }

    [Fact]
    public void RequestCast_StableIdSortedPolicy_SortsTargetsDeterministically()
    {
        SkillCastTestHarness harness = new();
        SkillDefinition definition = harness.AddDefinition(SkillCastTestIds.Definition(
            SkillCastTestIds.DefinitionRef(),
            windup: 10,
            targetPolicy: SkillTargetSnapshotPolicy.StableIdSorted));
        ObjectRef targetA = SkillCastTestIds.Object(20);
        ObjectRef targetB = SkillCastTestIds.Object(10);
        ObjectRef targetC = SkillCastTestIds.Object(30);

        Result<StableId> result = harness.Machine.RequestCast(SkillCastTestIds.Request(
            definition.Definition,
            SkillCastTestIds.Object(1),
            SkillCastTestIds.Causality(2),
            targetA,
            targetB,
            targetC));

        Assert.True(result.IsSuccess, result.Error.Message);
        CastInstance cast = harness.Machine.GetCast(result.Value).Value;
        Assert.Equal(new[] { targetB, targetA, targetC }, cast.TargetSnapshot.ToArray());
    }

    [Fact]
    public void RequestCast_StableIdSortedPolicy_ReorderedTargetsReplayIdempotently()
    {
        SkillCastTestHarness harness = new();
        SkillDefinition definition = harness.AddDefinition(SkillCastTestIds.Definition(
            SkillCastTestIds.DefinitionRef(),
            windup: 10,
            targetPolicy: SkillTargetSnapshotPolicy.StableIdSorted));
        ObjectRef caster = SkillCastTestIds.Object(1);
        ObjectRef targetA = SkillCastTestIds.Object(20);
        ObjectRef targetB = SkillCastTestIds.Object(10);
        CastRequest original = SkillCastTestIds.Request(
            definition.Definition,
            caster,
            SkillCastTestIds.Causality(2),
            targetA,
            targetB);
        CastRequest reordered = SkillCastTestIds.Request(
            definition.Definition,
            caster,
            SkillCastTestIds.Causality(2),
            targetB,
            targetA);
        Assert.True(harness.Machine.RequestCast(original).IsSuccess);
        int reserveCalls = harness.Reservations.ReserveCalls.Count;

        Result<StableId> replay = harness.Machine.RequestCast(reordered);

        Assert.True(replay.IsSuccess, replay.Error.Message);
        Assert.Equal(reserveCalls, harness.Reservations.ReserveCalls.Count);
        Assert.Single(harness.Machine.ExportSnapshot().Casts);
    }

    [Fact]
    public void RequestCast_RequestOrderPolicy_ReorderedTargetsSameCausality_ReturnsDuplicateIdentity()
    {
        SkillCastTestHarness harness = new();
        SkillDefinition definition = harness.AddDefinition(SkillCastTestIds.Definition(
            SkillCastTestIds.DefinitionRef(),
            windup: 10,
            targetPolicy: SkillTargetSnapshotPolicy.RequestOrder));
        ObjectRef caster = SkillCastTestIds.Object(1);
        ObjectRef targetA = SkillCastTestIds.Object(20);
        ObjectRef targetB = SkillCastTestIds.Object(10);
        Assert.True(harness.Machine.RequestCast(SkillCastTestIds.Request(
            definition.Definition,
            caster,
            SkillCastTestIds.Causality(2),
            targetA,
            targetB)).IsSuccess);

        Result<StableId> conflict = harness.Machine.RequestCast(SkillCastTestIds.Request(
            definition.Definition,
            caster,
            SkillCastTestIds.Causality(2),
            targetB,
            targetA));

        Assert.False(conflict.IsSuccess);
        Assert.Equal(ErrorCode.DuplicateIdentity, conflict.Error.Code);
        Assert.Single(harness.Machine.ExportSnapshot().Casts);
    }

    [Fact]
    public void RequestCast_TargetListMutatedAfterConstruction_SnapshotUsesOriginalTargets()
    {
        SkillCastTestHarness harness = new();
        SkillDefinition definition = harness.AddDefinition(SkillCastTestIds.Definition(
            SkillCastTestIds.DefinitionRef(),
            windup: 10));
        ObjectRef caster = SkillCastTestIds.Object(1);
        ObjectRef target = SkillCastTestIds.Object(2);
        List<ObjectRef> targets = new() { target };
        CastRequest request = new(caster, definition.Definition, targets, SkillCastTestIds.Causality(3));
        targets[0] = SkillCastTestIds.Object(99);

        Result<StableId> result = harness.Machine.RequestCast(request);

        Assert.True(result.IsSuccess, result.Error.Message);
        CastInstance cast = harness.Machine.GetCast(result.Value).Value;
        Assert.Equal(new[] { target }, cast.TargetSnapshot.ToArray());
    }

    [Fact]
    public void TimerFire_TargetDestroyedAfterRequest_DoesNotReResolveTargetSnapshot()
    {
        SkillCastTestHarness harness = new();
        SkillDefinition definition = harness.AddDefinition(SkillCastTestIds.Definition(
            SkillCastTestIds.DefinitionRef(),
            windup: 10,
            costs: new[] { ("mana", 1L) }));
        harness.Reservations.SetAvailable("mana", 2);
        harness.FakeClock.SetTime(1, 0);
        ObjectRef caster = SkillCastTestIds.Object(1);
        ObjectRef target = SkillCastTestIds.Object(2);
        Result<StableId> requested = harness.Machine.RequestCast(SkillCastTestIds.Request(
            definition.Definition,
            caster,
            SkillCastTestIds.Causality(3),
            target));
        Assert.True(requested.IsSuccess);
        _ = harness.DrainEvents();
        CastInstance before = harness.Machine.GetCast(requested.Value).Value;
        harness.OwnerValidator.Dead.Add(target);

        Result<SkillCastTimerBatchResult> fire = harness.FireDue(nowUnits: 10, tick: 5);

        Assert.True(fire.IsSuccess, fire.Error.Message);
        CastInstance completed = harness.Machine.GetCast(requested.Value).Value;
        Assert.Equal(CastState.Completed, completed.State);
        Assert.Equal(before.TargetSnapshot.ToArray(), completed.TargetSnapshot.ToArray());
        CastReleased released = Assert.IsType<CastReleased>(harness.DrainEvents()[1]);
        Assert.Equal(new[] { target }, released.TargetSnapshot.ToArray());
        Assert.Contains(caster, harness.OwnerValidator.Calls);
        Assert.DoesNotContain(target, harness.OwnerValidator.Calls.Skip(2));
    }

    [Fact]
    public void GetCast_ReturnsDefensiveSnapshotIsolatedFromToObjectMutation()
    {
        SkillCastTestHarness harness = new();
        SkillDefinition definition = harness.AddDefinition(SkillCastTestIds.Definition(
            SkillCastTestIds.DefinitionRef(),
            windup: 10));
        Result<StableId> requested = harness.Machine.RequestCast(SkillCastTestIds.Request(
            definition.Definition,
            SkillCastTestIds.Object(1),
            SkillCastTestIds.Causality(2),
            SkillCastTestIds.Object(3)));
        Assert.True(requested.IsSuccess);

        CastInstance first = harness.Machine.GetCast(requested.Value).Value;
        CastInstance second = harness.Machine.GetCast(requested.Value).Value;

        Assert.NotSame(first, second);
        Assert.NotSame(first.TargetSnapshot, second.TargetSnapshot);
    }
}
