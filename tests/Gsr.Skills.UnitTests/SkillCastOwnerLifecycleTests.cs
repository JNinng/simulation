using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Results;
using Gsr.Domains.Skills.Contracts;
using Gsr.Domains.Skills.Runtime;
using Xunit;

namespace Gsr.Skills.UnitTests;

public sealed class SkillCastOwnerLifecycleTests
{
    [Fact]
    public void OwnerDestroyed_FailedPolicyDuringRecovery_KeepsCommittedResourcesAndTransitionsFailed()
    {
        SkillCastTestHarness harness = new();
        SkillDefinition definition = harness.AddDefinition(SkillCastTestIds.Definition(
            SkillCastTestIds.DefinitionRef(),
            windup: 0,
            channeling: 0,
            recovery: 10,
            ownerLostPolicy: SkillOwnerLostPolicy.Failed,
            costs: new[] { ("mana", 2L) }));
        harness.Reservations.SetAvailable("mana", 5);
        harness.FakeClock.SetTime(1, 0);
        ObjectRef caster = SkillCastTestIds.Object(1);
        Result<StableId> requested = harness.Machine.RequestCast(SkillCastTestIds.Request(
            definition.Definition,
            caster,
            SkillCastTestIds.Causality(2),
            SkillCastTestIds.Object(3)));
        Assert.True(requested.IsSuccess);
        Assert.Equal(CastState.Recovery, harness.Machine.GetCast(requested.Value).Value.State);
        _ = harness.DrainEvents();
        harness.OwnerValidator.Dead.Add(caster);

        Result<SkillCastOwnerLifecycleResult> lifecycle = harness.Machine.ProcessOwnerLifecycle();

        Assert.True(lifecycle.IsSuccess, lifecycle.Error.Message);
        CastInstance cast = harness.Machine.GetCast(requested.Value).Value;
        Assert.Equal(CastState.Failed, cast.State);
        Assert.Null(cast.CompletionDue);
        Assert.All(
            cast.ResourceReservations,
            token => Assert.Equal(FakeReservationTokenState.Committed, harness.Reservations.StateOf(token)));
        Assert.Empty(harness.Reservations.ReleaseCalls);
        CastFailed failed = Assert.IsType<CastFailed>(harness.DrainEvents().Single());
        Assert.Equal("owner-lost", failed.Reason);
        Assert.Empty(harness.PopDue(100));
    }

    [Fact]
    public void ProcessOwnerLifecycle_MultipleLostOwners_ProcessesCastsInCastIdOrder()
    {
        SkillCastTestHarness harness = new();
        SkillDefinition definition = harness.AddDefinition(SkillCastTestIds.Definition(
            SkillCastTestIds.DefinitionRef(),
            windup: 10,
            costs: new[] { ("mana", 1L) }));
        harness.Reservations.SetAvailable("mana", 10);
        harness.FakeClock.SetTime(1, 0);
        ObjectRef casterA = SkillCastTestIds.Object(1);
        ObjectRef casterB = SkillCastTestIds.Object(2);
        Result<StableId> castA = harness.Machine.RequestCast(SkillCastTestIds.Request(
            definition.Definition,
            casterA,
            SkillCastTestIds.Causality(3),
            SkillCastTestIds.Object(4)));
        Result<StableId> castB = harness.Machine.RequestCast(SkillCastTestIds.Request(
            definition.Definition,
            casterB,
            SkillCastTestIds.Causality(5),
            SkillCastTestIds.Object(6)));
        Assert.True(castA.IsSuccess);
        Assert.True(castB.IsSuccess);
        _ = harness.DrainEvents();
        harness.OwnerValidator.Dead.Add(casterA);
        harness.OwnerValidator.Dead.Add(casterB);
        StableId[] expectedOrder = new[] { castA.Value, castB.Value }
            .OrderBy(id => id)
            .ToArray();

        Result<SkillCastOwnerLifecycleResult> lifecycle = harness.Machine.ProcessOwnerLifecycle();

        Assert.True(lifecycle.IsSuccess, lifecycle.Error.Message);
        Assert.Equal(2, lifecycle.Value.CheckedCount);
        Assert.Equal(2, lifecycle.Value.TransitionedCount);
        Assert.Equal(expectedOrder, lifecycle.Value.TransitionedCastIds.ToArray());
        IReadOnlyList<ISkillCastEvent> events = harness.DrainEvents();
        Assert.Equal(4, events.Count);
        Assert.Equal(expectedOrder[0], events[0].CastId);
        Assert.Equal(expectedOrder[1], events[2].CastId);
        Assert.Equal(CastState.Interrupted, harness.Machine.GetCast(castA.Value).Value.State);
        Assert.Equal(CastState.Interrupted, harness.Machine.GetCast(castB.Value).Value.State);
        Assert.Equal(2, harness.Reservations.ReleaseCalls.Count);
    }

    [Fact]
    public void SnapshotParticipant_CaptureAndRestore_DelegatesToStateMachine()
    {
        SkillCastTestHarness source = new();
        SkillDefinition definition = source.AddDefinition(SkillCastTestIds.Definition(
            SkillCastTestIds.DefinitionRef(),
            windup: 10,
            costs: new[] { ("mana", 1L) }));
        source.Reservations.SetAvailable("mana", 3);
        source.FakeClock.SetTime(1, 0);
        Result<StableId> requested = source.Machine.RequestCast(SkillCastTestIds.Request(
            definition.Definition,
            SkillCastTestIds.Object(1),
            SkillCastTestIds.Causality(2),
            SkillCastTestIds.Object(3)));
        Assert.True(requested.IsSuccess);
        SkillCastSnapshotParticipant sourceParticipant = new(source.Machine);

        SkillCastSnapshot captured = sourceParticipant.Capture();

        Assert.Equal("gsr.skills.cast", sourceParticipant.ParticipantId);
        Assert.Equal(410, sourceParticipant.CaptureOrder);
        SkillCastAssert.SnapshotsEqual(source.Machine.ExportSnapshot(), captured);
        SkillCastTestHarness restored = SkillCastTestFactory.CreateRestoredHarness(source, 1, 0);
        SkillCastSnapshotParticipant restoredParticipant = new(restored.Machine);
        Result<Unit> restoreResult = restoredParticipant.Restore(captured);
        Assert.True(restoreResult.IsSuccess, restoreResult.Error.Message);
        SkillCastAssert.InstancesEqual(
            source.Machine.GetCast(requested.Value).Value,
            restored.Machine.GetCast(requested.Value).Value);
    }
}
