using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Numerics;
using Gsr.Abstractions.Results;
using Gsr.Abstractions.Transactions;
using Gsr.Domains.Skills.Contracts;
using Gsr.Time.Contracts;
using Xunit;

namespace Gsr.Skills.UnitTests;

public sealed class SkillCastResourceTests
{
    private static SkillCastTestHarness MultiCostHarness(
        out SkillDefinition definition,
        long windup = 10,
        long recovery = 0,
        SkillOwnerLostPolicy ownerLostPolicy = SkillOwnerLostPolicy.Interrupt)
    {
        SkillCastTestHarness harness = new();
        definition = harness.AddDefinition(SkillCastTestIds.Definition(
            SkillCastTestIds.DefinitionRef(),
            windup: windup,
            recovery: recovery,
            ownerLostPolicy: ownerLostPolicy,
            costs: new[] { ("alpha", 2L), ("mana", 3L) }));
        harness.Reservations.SetAvailable("alpha", 5);
        harness.Reservations.SetAvailable("mana", 5);
        harness.FakeClock.SetTime(1, 0);
        return harness;
    }

    [Fact]
    public void RequestCast_SecondResourceInsufficient_ReleasesFirstReservationWithNoResidual()
    {
        SkillCastTestHarness harness = MultiCostHarness(out SkillDefinition definition);
        harness.Reservations.SetAvailable("mana", 2);
        CastRequest request = SkillCastTestIds.Request(
            definition.Definition,
            SkillCastTestIds.Object(1),
            SkillCastTestIds.Causality(2),
            SkillCastTestIds.Object(3));

        Result<StableId> result = harness.Machine.RequestCast(request);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.DomainRejected, result.Error.Code);
        Assert.Equal(new[] { "alpha", "mana" }, harness.Reservations.ReserveCalls.Select(call => call.ResourceKind).ToArray());
        CastResourceCall released = new(
            harness.Reservations.ReleaseCalls.Single().ResourceKind,
            harness.Reservations.ReleaseCalls.Single().Token);
        Assert.Equal("alpha", released.ResourceKind);
        Assert.Equal(Fixed64.FromInt64(5), harness.Reservations.Available("alpha"));
        Assert.Equal(Fixed64.FromInt64(2), harness.Reservations.Available("mana"));
        Assert.Empty(harness.Reservations.CommitCalls);
        Assert.Equal(FakeReservationTokenState.Released, harness.Reservations.StateOf(released.Token));
        Assert.Empty(harness.DrainEvents());
        Assert.Empty(harness.Machine.ExportSnapshot().Casts);
        Assert.False(harness.Machine.IsWorldFaulted);
        Assert.Null(harness.Machine.FaultDiagnostic);
    }

    [Fact]
    public void RequestCast_MultipleCosts_ReservesInCanonicalOrderAndStoresTokensInSameOrder()
    {
        SkillCastTestHarness harness = new();
        SkillDefinition definition = harness.AddDefinition(SkillCastTestIds.Definition(
            SkillCastTestIds.DefinitionRef(),
            windup: 10,
            costs: new[] { ("zeta", 1L), ("alpha", 2L), ("mana", 3L) }));
        harness.Reservations.SetAvailable("zeta", 5);
        harness.Reservations.SetAvailable("alpha", 5);
        harness.Reservations.SetAvailable("mana", 5);
        harness.FakeClock.SetTime(1, 0);

        Result<StableId> result = harness.Machine.RequestCast(SkillCastTestIds.Request(
            definition.Definition,
            SkillCastTestIds.Object(1),
            SkillCastTestIds.Causality(2),
            SkillCastTestIds.Object(3)));

        Assert.True(result.IsSuccess, result.Error.Message);
        CastInstance cast = harness.Machine.GetCast(result.Value).Value;
        Assert.Equal(new[] { "alpha", "mana", "zeta" }, harness.Reservations.ReserveCalls.Select(call => call.ResourceKind).ToArray());
        Assert.Equal(
            harness.Reservations.ReserveCalls.Select(call => call.Token).ToArray(),
            cast.ResourceReservations.ToArray());
        SkillCastSnapshot snapshot = harness.Machine.ExportSnapshot();
        SkillCastReservationSnapshot[] reservations = snapshot.Casts.Single().Reservations.ToArray();
        Assert.Equal(new[] { "alpha", "mana", "zeta" }, reservations.Select(item => item.ResourceKind.Value).ToArray());
        Assert.All(reservations, item => Assert.Equal(SkillReservationState.Reserved, item.State));
        Assert.All(reservations, item => Assert.StartsWith("gsr.skills.cast.reserve:", item.ReserveKey.Value, StringComparison.Ordinal));
        Assert.All(reservations, item => Assert.StartsWith("gsr.skills.cast.commit:", item.CommitKey.Value, StringComparison.Ordinal));
        Assert.All(reservations, item => Assert.StartsWith("gsr.skills.cast.release:", item.ReleaseKey.Value, StringComparison.Ordinal));
    }

    [Fact]
    public void Cancel_MultipleCosts_ReleasesInCanonicalOrderWithReleasedEvents()
    {
        SkillCastTestHarness harness = MultiCostHarness(out SkillDefinition definition);
        Result<StableId> requested = harness.Machine.RequestCast(SkillCastTestIds.Request(
            definition.Definition,
            SkillCastTestIds.Object(1),
            SkillCastTestIds.Causality(2),
            SkillCastTestIds.Object(3)));
        Assert.True(requested.IsSuccess);
        _ = harness.DrainEvents();

        Result<Unit> cancelled = harness.Machine.Cancel(requested.Value, "stop");

        Assert.True(cancelled.IsSuccess, cancelled.Error.Message);
        Assert.Equal(new[] { "alpha", "mana" }, harness.Reservations.ReleaseCalls.Select(call => call.ResourceKind).ToArray());
        IReadOnlyList<ISkillCastEvent> events = harness.DrainEvents();
        Assert.IsType<CastResourceReleased>(events[0]);
        Assert.Equal("alpha", ((CastResourceReleased)events[0]).ResourceKind.Value);
        Assert.IsType<CastResourceReleased>(events[1]);
        Assert.Equal("mana", ((CastResourceReleased)events[1]).ResourceKind.Value);
        Assert.IsType<CastCancelled>(events[2]);
        Assert.Equal(Fixed64.FromInt64(5), harness.Reservations.Available("alpha"));
        Assert.Equal(Fixed64.FromInt64(5), harness.Reservations.Available("mana"));
    }

    [Fact]
    public void TimerFire_WindupCast_CommitsAllReservationsOnlyAtRelease()
    {
        SkillCastTestHarness harness = MultiCostHarness(out SkillDefinition definition);
        Result<StableId> requested = harness.Machine.RequestCast(SkillCastTestIds.Request(
            definition.Definition,
            SkillCastTestIds.Object(1),
            SkillCastTestIds.Causality(2),
            SkillCastTestIds.Object(3)));
        Assert.True(requested.IsSuccess);
        _ = harness.DrainEvents();
        Assert.Empty(harness.Reservations.CommitCalls);
        Assert.Equal(Fixed64.FromInt64(3), harness.Reservations.Available("alpha"));
        Assert.Equal(Fixed64.FromInt64(2), harness.Reservations.Available("mana"));

        Result<SkillCastTimerBatchResult> fire = harness.FireDue(nowUnits: 10, tick: 4);

        Assert.True(fire.IsSuccess, fire.Error.Message);
        Assert.Equal(new[] { "alpha", "mana" }, harness.Reservations.CommitCalls.Select(call => call.ResourceKind).ToArray());
        Assert.Equal(Fixed64.FromInt64(2), harness.Reservations.Committed("alpha"));
        Assert.Equal(Fixed64.FromInt64(3), harness.Reservations.Committed("mana"));
        Assert.Empty(harness.Reservations.ReleaseCalls);
        CastInstance completed = harness.Machine.GetCast(requested.Value).Value;
        Assert.Equal(CastState.Completed, completed.State);
        Assert.All(
            completed.ResourceReservations,
            token => Assert.Equal(FakeReservationTokenState.Committed, harness.Reservations.StateOf(token)));
    }

    [Fact]
    public void OwnerDestroyed_InterruptPolicy_ReleasesReservationsAndIsIdempotent()
    {
        SkillCastTestHarness harness = MultiCostHarness(out SkillDefinition definition);
        ObjectRef caster = SkillCastTestIds.Object(1);
        Result<StableId> requested = harness.Machine.RequestCast(SkillCastTestIds.Request(
            definition.Definition,
            caster,
            SkillCastTestIds.Causality(2),
            SkillCastTestIds.Object(3)));
        Assert.True(requested.IsSuccess);
        _ = harness.DrainEvents();
        harness.OwnerValidator.Dead.Add(caster);

        Result<SkillCastOwnerLifecycleResult> lifecycle = harness.Machine.ProcessOwnerLifecycle();

        Assert.True(lifecycle.IsSuccess, lifecycle.Error.Message);
        Assert.Equal(1, lifecycle.Value.CheckedCount);
        Assert.Equal(1, lifecycle.Value.TransitionedCount);
        Assert.Equal(new[] { requested.Value }, lifecycle.Value.TransitionedCastIds.ToArray());
        CastInstance cast = harness.Machine.GetCast(requested.Value).Value;
        Assert.Equal(CastState.Interrupted, cast.State);
        Assert.All(
            cast.ResourceReservations,
            token => Assert.Equal(FakeReservationTokenState.Released, harness.Reservations.StateOf(token)));
        Assert.Empty(harness.Reservations.CommitCalls);
        Assert.Equal(2, harness.Reservations.ReleaseCalls.Count);
        IReadOnlyList<ISkillCastEvent> events = harness.DrainEvents();
        Assert.IsType<CastResourceReleased>(events[0]);
        CastInterrupted interrupted = Assert.IsType<CastInterrupted>(events[2]);
        Assert.Equal("owner-lost", interrupted.Reason);
        Result<SkillCastOwnerLifecycleResult> repeat = harness.Machine.ProcessOwnerLifecycle();
        Assert.True(repeat.IsSuccess);
        Assert.Equal(0, repeat.Value.CheckedCount);
        Assert.Equal(0, repeat.Value.TransitionedCount);
        Assert.Equal(2, harness.Reservations.ReleaseCalls.Count);
        Assert.Empty(harness.DrainEvents());
    }

    [Fact]
    public void OwnerDestroyed_FailedPolicy_ReleasesReservationsAndTransitionsFailed()
    {
        SkillCastTestHarness harness = MultiCostHarness(
            out SkillDefinition definition,
            ownerLostPolicy: SkillOwnerLostPolicy.Failed);
        ObjectRef caster = SkillCastTestIds.Object(1);
        Result<StableId> requested = harness.Machine.RequestCast(SkillCastTestIds.Request(
            definition.Definition,
            caster,
            SkillCastTestIds.Causality(2),
            SkillCastTestIds.Object(3)));
        Assert.True(requested.IsSuccess);
        _ = harness.DrainEvents();
        harness.OwnerValidator.Dead.Add(caster);

        Result<SkillCastOwnerLifecycleResult> lifecycle = harness.Machine.ProcessOwnerLifecycle();

        Assert.True(lifecycle.IsSuccess, lifecycle.Error.Message);
        CastInstance cast = harness.Machine.GetCast(requested.Value).Value;
        Assert.Equal(CastState.Failed, cast.State);
        Assert.All(
            cast.ResourceReservations,
            token => Assert.Equal(FakeReservationTokenState.Released, harness.Reservations.StateOf(token)));
        CastFailed failed = Assert.IsType<CastFailed>(harness.DrainEvents()[2]);
        Assert.Equal("owner-lost", failed.Reason);
    }

    [Fact]
    public void OwnerDestroyed_DuringRecovery_KeepsCommittedResourcesAndEmitsOnlyTerminalEvent()
    {
        SkillCastTestHarness harness = MultiCostHarness(
            out SkillDefinition definition,
            windup: 0,
            recovery: 10,
            ownerLostPolicy: SkillOwnerLostPolicy.Interrupt);
        ObjectRef caster = SkillCastTestIds.Object(1);
        Result<StableId> requested = harness.Machine.RequestCast(SkillCastTestIds.Request(
            definition.Definition,
            caster,
            SkillCastTestIds.Causality(2),
            SkillCastTestIds.Object(3)));
        Assert.True(requested.IsSuccess);
        CastInstance recovery = harness.Machine.GetCast(requested.Value).Value;
        Assert.Equal(CastState.Recovery, recovery.State);
        _ = harness.DrainEvents();
        harness.OwnerValidator.Dead.Add(caster);

        Result<SkillCastOwnerLifecycleResult> lifecycle = harness.Machine.ProcessOwnerLifecycle();

        Assert.True(lifecycle.IsSuccess, lifecycle.Error.Message);
        CastInstance terminal = harness.Machine.GetCast(requested.Value).Value;
        Assert.Equal(CastState.Interrupted, terminal.State);
        Assert.All(
            terminal.ResourceReservations,
            token => Assert.Equal(FakeReservationTokenState.Committed, harness.Reservations.StateOf(token)));
        Assert.Empty(harness.Reservations.ReleaseCalls);
        Assert.IsType<CastInterrupted>(harness.DrainEvents().Single());
        Assert.Empty(harness.PopDue(100));
    }

    [Fact]
    public void OwnerLifecycle_ValidatorInfrastructureError_ReturnsFailureWithoutTransition()
    {
        SkillCastTestHarness harness = MultiCostHarness(out SkillDefinition definition);
        ObjectRef caster = SkillCastTestIds.Object(1);
        Result<StableId> requested = harness.Machine.RequestCast(SkillCastTestIds.Request(
            definition.Definition,
            caster,
            SkillCastTestIds.Causality(2),
            SkillCastTestIds.Object(3)));
        Assert.True(requested.IsSuccess);
        _ = harness.DrainEvents();
        harness.OwnerValidator.Failure = new GsrError(ErrorCode.IoFailure, "validator unavailable");

        Result<SkillCastOwnerLifecycleResult> lifecycle = harness.Machine.ProcessOwnerLifecycle();

        Assert.False(lifecycle.IsSuccess);
        Assert.Equal(ErrorCode.IoFailure, lifecycle.Error.Code);
        Assert.Equal(CastState.Windup, harness.Machine.GetCast(requested.Value).Value.State);
        Assert.Empty(harness.Reservations.ReleaseCalls);
        Assert.Empty(harness.DrainEvents());
    }

    [Fact]
    public void TimerFire_OwnerDestroyed_AppliesOwnerLostPolicyWithoutCommitting()
    {
        SkillCastTestHarness harness = MultiCostHarness(out SkillDefinition definition);
        ObjectRef caster = SkillCastTestIds.Object(1);
        Result<StableId> requested = harness.Machine.RequestCast(SkillCastTestIds.Request(
            definition.Definition,
            caster,
            SkillCastTestIds.Causality(2),
            SkillCastTestIds.Object(3)));
        Assert.True(requested.IsSuccess);
        _ = harness.DrainEvents();
        harness.OwnerValidator.Dead.Add(caster);

        Result<SkillCastTimerBatchResult> fire = harness.FireDue(nowUnits: 10, tick: 4);

        Assert.True(fire.IsSuccess, fire.Error.Message);
        Assert.Equal(1, fire.Value.OwnerLostCount);
        Assert.Equal(0, fire.Value.TransitionedCount);
        Assert.Equal(CastState.Interrupted, harness.Machine.GetCast(requested.Value).Value.State);
        Assert.Empty(harness.Reservations.CommitCalls);
        Assert.Equal(2, harness.Reservations.ReleaseCalls.Count);
        IReadOnlyList<ISkillCastEvent> events = harness.DrainEvents();
        Assert.Equal(3, events.Count);
        Assert.IsType<CastResourceReleased>(events[0]);
        Assert.IsType<CastResourceReleased>(events[1]);
        Assert.Equal("owner-lost", Assert.IsType<CastInterrupted>(events[2]).Reason);
    }

    [Fact]
    public void Cancel_ReleaseFailureOnFirstToken_ReturnsErrorStateUnchangedAndRetrySucceeds()
    {
        SkillCastTestHarness harness = MultiCostHarness(out SkillDefinition definition);
        Result<StableId> requested = harness.Machine.RequestCast(SkillCastTestIds.Request(
            definition.Definition,
            SkillCastTestIds.Object(1),
            SkillCastTestIds.Causality(2),
            SkillCastTestIds.Object(3)));
        Assert.True(requested.IsSuccess);
        _ = harness.DrainEvents();
        harness.Reservations.FailReleaseAtCall = 1;
        harness.Reservations.ReleaseFailureCode = ErrorCode.InternalError;

        Result<Unit> first = harness.Machine.Cancel(requested.Value, "stop");

        Assert.False(first.IsSuccess);
        Assert.Equal(ErrorCode.InternalError, first.Error.Code);
        CastInstance afterFailure = harness.Machine.GetCast(requested.Value).Value;
        Assert.Equal(CastState.Windup, afterFailure.State);
        Assert.False(harness.Machine.IsWorldFaulted);
        Assert.NotNull(harness.Machine.FaultDiagnostic);
        Assert.False(harness.Machine.FaultDiagnostic!.WorldFaulted);
        Assert.Equal(ErrorCode.InternalError, harness.Machine.FaultDiagnostic.Code);
        Assert.Empty(harness.DrainEvents());
        Assert.All(
            afterFailure.ResourceReservations,
            token => Assert.Equal(FakeReservationTokenState.Reserved, harness.Reservations.StateOf(token)));

        Result<Unit> second = harness.Machine.Cancel(requested.Value, "stop");

        Assert.True(second.IsSuccess, second.Error.Message);
        Assert.Equal(CastState.Cancelled, harness.Machine.GetCast(requested.Value).Value.State);
        Assert.Equal(3, harness.Reservations.ReleaseCalls.Count);
        Assert.Equal(
            harness.Reservations.ReleaseCalls[0].Key,
            harness.Reservations.ReleaseCalls[1].Key);
        Assert.Equal(new[] { "alpha", "mana" }, harness.Reservations.ReleaseCalls.Skip(1).Select(call => call.ResourceKind).ToArray());
        IReadOnlyList<ISkillCastEvent> events = harness.DrainEvents();
        Assert.Equal(3, events.Count);
        Assert.IsType<CastResourceReleased>(events[0]);
        Assert.IsType<CastResourceReleased>(events[1]);
        Assert.IsType<CastCancelled>(events[2]);
        Assert.Equal(Fixed64.FromInt64(5), harness.Reservations.Available("alpha"));
        Assert.Equal(Fixed64.FromInt64(5), harness.Reservations.Available("mana"));
    }

    [Fact]
    public void Cancel_ReleaseFailureOnSecondToken_ReturnsCoreInvariantAndWorldFaults()
    {
        SkillCastTestHarness harness = MultiCostHarness(out SkillDefinition definition);
        Result<StableId> requested = harness.Machine.RequestCast(SkillCastTestIds.Request(
            definition.Definition,
            SkillCastTestIds.Object(1),
            SkillCastTestIds.Causality(2),
            SkillCastTestIds.Object(3)));
        Assert.True(requested.IsSuccess);
        _ = harness.DrainEvents();
        CastInstance before = harness.Machine.GetCast(requested.Value).Value;
        harness.Reservations.FailReleaseAtCall = 2;
        harness.Reservations.ReleaseFailureCode = ErrorCode.InternalError;

        Result<Unit> result = harness.Machine.Cancel(requested.Value, "stop");

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.CoreInvariantViolation, result.Error.Code);
        Assert.True(harness.Machine.IsWorldFaulted);
        Assert.NotNull(harness.Machine.FaultDiagnostic);
        Assert.True(harness.Machine.FaultDiagnostic!.WorldFaulted);
        Assert.Equal(ErrorCode.CoreInvariantViolation, harness.Machine.FaultDiagnostic.Code);
        Assert.Equal(
            new[] { before.ResourceReservations[1] },
            harness.Machine.FaultDiagnostic.UnresolvedReservations.ToArray());
        SkillCastAssert.InstancesEqual(before, harness.Machine.GetCast(requested.Value).Value);
        Assert.Equal(FakeReservationTokenState.Released, harness.Reservations.StateOf(before.ResourceReservations[0]));
        Assert.Equal(FakeReservationTokenState.Reserved, harness.Reservations.StateOf(before.ResourceReservations[1]));
        Assert.Empty(harness.DrainEvents());
        Result<Unit> blocked = harness.Machine.Interrupt(requested.Value, "stop");
        Assert.False(blocked.IsSuccess);
        Assert.Equal(ErrorCode.CoreInvariantViolation, blocked.Error.Code);
    }

    [Fact]
    public void Cancel_ReleaseReturnsCoreInvariantOnFirstToken_WorldFaultsWithoutEvents()
    {
        SkillCastTestHarness harness = MultiCostHarness(out SkillDefinition definition);
        Result<StableId> requested = harness.Machine.RequestCast(SkillCastTestIds.Request(
            definition.Definition,
            SkillCastTestIds.Object(1),
            SkillCastTestIds.Causality(2),
            SkillCastTestIds.Object(3)));
        Assert.True(requested.IsSuccess);
        _ = harness.DrainEvents();
        harness.Reservations.FailReleaseAtCall = 1;
        harness.Reservations.ReleaseFailureCode = ErrorCode.CoreInvariantViolation;

        Result<Unit> result = harness.Machine.Cancel(requested.Value, "stop");

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.CoreInvariantViolation, result.Error.Code);
        Assert.True(harness.Machine.IsWorldFaulted);
        Assert.Equal(CastState.Windup, harness.Machine.GetCast(requested.Value).Value.State);
        Assert.Empty(harness.DrainEvents());
        Result<StableId> blocked = harness.Machine.RequestCast(SkillCastTestIds.Request(
            definition.Definition,
            SkillCastTestIds.Object(10),
            SkillCastTestIds.Causality(11),
            SkillCastTestIds.Object(12)));
        Assert.Equal(ErrorCode.CoreInvariantViolation, blocked.Error.Code);
    }

    [Fact]
    public void RequestCast_ReserveReturnsCoreInvariant_WorldFaultsAndReleasesEarlierReservations()
    {
        SkillCastTestHarness harness = MultiCostHarness(out SkillDefinition definition);
        harness.Reservations.FailReserveAtCall = 2;
        harness.Reservations.ReserveFailureCode = ErrorCode.CoreInvariantViolation;

        Result<StableId> result = harness.Machine.RequestCast(SkillCastTestIds.Request(
            definition.Definition,
            SkillCastTestIds.Object(1),
            SkillCastTestIds.Causality(2),
            SkillCastTestIds.Object(3)));

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.CoreInvariantViolation, result.Error.Code);
        Assert.True(harness.Machine.IsWorldFaulted);
        Assert.NotNull(harness.Machine.FaultDiagnostic);
        Assert.True(harness.Machine.FaultDiagnostic!.WorldFaulted);
        Assert.Single(harness.Reservations.ReleaseCalls);
        Assert.Equal("alpha", harness.Reservations.ReleaseCalls[0].ResourceKind);
        Assert.Equal(Fixed64.FromInt64(5), harness.Reservations.Available("alpha"));
        Assert.Empty(harness.Machine.ExportSnapshot().Casts);
        Assert.Empty(harness.DrainEvents());
    }

    [Fact]
    public void RequestCast_ReservationCleanupFailure_WorldFaultsAndReportsUnresolvedToken()
    {
        SkillCastTestHarness harness = MultiCostHarness(out SkillDefinition definition);
        harness.Reservations.FailReserveAtCall = 2;
        harness.Reservations.ReserveFailureCode = ErrorCode.DomainRejected;
        harness.Reservations.FailReleaseAtCall = 1;
        harness.Reservations.ReleaseFailureCode = ErrorCode.InternalError;

        Result<StableId> result = harness.Machine.RequestCast(SkillCastTestIds.Request(
            definition.Definition,
            SkillCastTestIds.Object(1),
            SkillCastTestIds.Causality(2),
            SkillCastTestIds.Object(3)));

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.CoreInvariantViolation, result.Error.Code);
        Assert.True(harness.Machine.IsWorldFaulted);
        Assert.NotNull(harness.Machine.FaultDiagnostic);
        Assert.True(harness.Machine.FaultDiagnostic!.WorldFaulted);
        Assert.Single(harness.Machine.FaultDiagnostic.UnresolvedReservations);
        Assert.Equal(
            harness.Reservations.ReserveCalls[0].Token,
            harness.Machine.FaultDiagnostic.UnresolvedReservations[0]);
        Assert.Equal(FakeReservationTokenState.Reserved, harness.Reservations.StateOf(harness.Reservations.ReserveCalls[0].Token));
        Assert.Empty(harness.Machine.ExportSnapshot().Casts);
        Assert.Empty(harness.DrainEvents());
    }

    [Fact]
    public void RequestCast_ImmediateCommitFailureFirstToken_RollsBackReservationsWithoutCreatingCast()
    {
        SkillCastTestHarness harness = MultiCostHarness(out SkillDefinition definition, windup: 0, recovery: 0);
        harness.Reservations.FailCommitAtCall = 1;
        harness.Reservations.CommitFailureCode = ErrorCode.InternalError;

        Result<StableId> result = harness.Machine.RequestCast(SkillCastTestIds.Request(
            definition.Definition,
            SkillCastTestIds.Object(1),
            SkillCastTestIds.Causality(2),
            SkillCastTestIds.Object(3)));

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.InternalError, result.Error.Code);
        Assert.False(harness.Machine.IsWorldFaulted);
        Assert.NotNull(harness.Machine.FaultDiagnostic);
        Assert.False(harness.Machine.FaultDiagnostic!.WorldFaulted);
        Assert.Single(harness.Reservations.CommitCalls);
        Assert.Equal(2, harness.Reservations.ReleaseCalls.Count);
        Assert.Equal(Fixed64.FromInt64(5), harness.Reservations.Available("alpha"));
        Assert.Equal(Fixed64.FromInt64(5), harness.Reservations.Available("mana"));
        Assert.Empty(harness.DrainEvents());
        Assert.Empty(harness.Machine.ExportSnapshot().Casts);
        Assert.Equal(Fixed64.Zero, harness.Reservations.Committed("alpha"));
    }

    [Fact]
    public void TimerFire_CommitFailureFirstToken_TransitionsExistingCastToFailedAndReleasesAll()
    {
        SkillCastTestHarness harness = MultiCostHarness(out SkillDefinition definition, windup: 10, recovery: 17);
        Result<StableId> requested = harness.Machine.RequestCast(SkillCastTestIds.Request(
            definition.Definition,
            SkillCastTestIds.Object(1),
            SkillCastTestIds.Causality(2),
            SkillCastTestIds.Object(3)));
        Assert.True(requested.IsSuccess);
        _ = harness.DrainEvents();
        harness.Reservations.FailCommitAtCall = 1;
        harness.Reservations.CommitFailureCode = ErrorCode.InternalError;

        Result<SkillCastTimerBatchResult> fire = harness.FireDue(nowUnits: 10, tick: 4);

        Assert.False(fire.IsSuccess);
        Assert.Equal(ErrorCode.InternalError, fire.Error.Code);
        CastInstance cast = harness.Machine.GetCast(requested.Value).Value;
        Assert.Equal(CastState.Failed, cast.State);
        Assert.Null(cast.CompletionDue);
        Assert.All(
            cast.ResourceReservations,
            token => Assert.Equal(FakeReservationTokenState.Released, harness.Reservations.StateOf(token)));
        Assert.Single(harness.Reservations.CommitCalls);
        Assert.Equal(2, harness.Reservations.ReleaseCalls.Count);
        Assert.Equal(Fixed64.FromInt64(5), harness.Reservations.Available("alpha"));
        Assert.Equal(Fixed64.FromInt64(5), harness.Reservations.Available("mana"));
        Assert.False(harness.Machine.IsWorldFaulted);
        Assert.NotNull(harness.Machine.FaultDiagnostic);
        Assert.False(harness.Machine.FaultDiagnostic!.WorldFaulted);
        Assert.Equal(ErrorCode.InternalError, harness.Machine.FaultDiagnostic.Code);
        IReadOnlyList<ISkillCastEvent> events = harness.DrainEvents();
        Assert.Equal(3, events.Count);
        Assert.IsType<CastResourceReleased>(events[0]);
        Assert.IsType<CastResourceReleased>(events[1]);
        CastFailed failed = Assert.IsType<CastFailed>(events[2]);
        Assert.Equal("commit-failed:InternalError", failed.Reason);
        Assert.Empty(harness.PopDue(100));
    }

    [Fact]
    public void TimerFire_CommitFailureSecondToken_ReturnsCoreInvariantAndWorldFaultsWithoutStateChange()
    {
        SkillCastTestHarness harness = MultiCostHarness(out SkillDefinition definition);
        Result<StableId> requested = harness.Machine.RequestCast(SkillCastTestIds.Request(
            definition.Definition,
            SkillCastTestIds.Object(1),
            SkillCastTestIds.Causality(2),
            SkillCastTestIds.Object(3)));
        Assert.True(requested.IsSuccess);
        _ = harness.DrainEvents();
        CastInstance before = harness.Machine.GetCast(requested.Value).Value;
        harness.Reservations.FailCommitAtCall = 2;
        harness.Reservations.CommitFailureCode = ErrorCode.InternalError;

        Result<SkillCastTimerBatchResult> fire = harness.FireDue(nowUnits: 10, tick: 4);

        Assert.False(fire.IsSuccess);
        Assert.Equal(ErrorCode.CoreInvariantViolation, fire.Error.Code);
        Assert.True(harness.Machine.IsWorldFaulted);
        Assert.NotNull(harness.Machine.FaultDiagnostic);
        Assert.True(harness.Machine.FaultDiagnostic!.WorldFaulted);
        Assert.Equal(ErrorCode.CoreInvariantViolation, harness.Machine.FaultDiagnostic.Code);
        SkillCastAssert.InstancesEqual(before, harness.Machine.GetCast(requested.Value).Value);
        Assert.Equal(FakeReservationTokenState.Committed, harness.Reservations.StateOf(before.ResourceReservations[0]));
        Assert.Equal(FakeReservationTokenState.Reserved, harness.Reservations.StateOf(before.ResourceReservations[1]));
        Assert.Equal(2, harness.Reservations.CommitCalls.Count);
        Assert.Empty(harness.Reservations.ReleaseCalls);
        Assert.Empty(harness.DrainEvents());
    }

    [Fact]
    public void TimerFire_CommitReturnsCoreInvariantOnFirstToken_WorldFaultsWithoutEvents()
    {
        SkillCastTestHarness harness = MultiCostHarness(out SkillDefinition definition);
        Result<StableId> requested = harness.Machine.RequestCast(SkillCastTestIds.Request(
            definition.Definition,
            SkillCastTestIds.Object(1),
            SkillCastTestIds.Causality(2),
            SkillCastTestIds.Object(3)));
        Assert.True(requested.IsSuccess);
        _ = harness.DrainEvents();
        CastInstance before = harness.Machine.GetCast(requested.Value).Value;
        harness.Reservations.FailCommitAtCall = 1;
        harness.Reservations.CommitFailureCode = ErrorCode.CoreInvariantViolation;

        Result<SkillCastTimerBatchResult> fire = harness.FireDue(nowUnits: 10, tick: 4);

        Assert.False(fire.IsSuccess);
        Assert.Equal(ErrorCode.CoreInvariantViolation, fire.Error.Code);
        Assert.True(harness.Machine.IsWorldFaulted);
        SkillCastAssert.InstancesEqual(before, harness.Machine.GetCast(requested.Value).Value);
        Assert.Empty(harness.DrainEvents());
    }

    private sealed record CastResourceCall(string ResourceKind, ReservationToken Token);
}
