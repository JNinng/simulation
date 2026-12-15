using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Messages;
using Gsr.Abstractions.Results;
using Gsr.Domains.Skills.Contracts;
using Gsr.Time.Contracts;
using Xunit;

namespace Gsr.Skills.UnitTests;

public sealed class SkillCastStateMachineTests
{
    [Fact]
    public void RequestCast_ZeroDurations_CompletesImmediatelyAndCommitsResources()
    {
        SkillCastTestHarness harness = new();
        SkillDefinition definition = harness.AddDefinition(SkillCastTestIds.Definition(
            SkillCastTestIds.DefinitionRef(),
            windup: 0,
            channeling: 0,
            recovery: 0,
            costs: new[] { ("mana", 2L) }));
        harness.Reservations.SetAvailable("mana", 5);
        harness.FakeClock.SetTime(1, 0);
        ObjectRef caster = SkillCastTestIds.Object(1);
        ObjectRef target = SkillCastTestIds.Object(2);
        CastRequest request = SkillCastTestIds.Request(
            definition.Definition,
            caster,
            SkillCastTestIds.Causality(3),
            target);

        Result<StableId> result = harness.Machine.RequestCast(request);

        Assert.True(result.IsSuccess, result.Error.Message);
        CastInstance cast = harness.Machine.GetCast(result.Value).Value;
        Assert.Equal(CastState.Completed, cast.State);
        Assert.Equal(1, cast.StartedTick);
        Assert.Equal(1, cast.StateSinceTick);
        Assert.Null(cast.CompletionDue);
        Assert.Single(cast.ResourceReservations);
        Assert.Equal(1, cast.StateSchemaVersion);
        Assert.Single(harness.Reservations.ReserveCalls);
        Assert.Single(harness.Reservations.CommitCalls);
        Assert.Empty(harness.Reservations.ReleaseCalls);
        Assert.Equal(Gsr.Abstractions.Numerics.Fixed64.FromInt64(3), harness.Reservations.Available("mana"));
        Assert.Equal(Gsr.Abstractions.Numerics.Fixed64.FromInt64(2), harness.Reservations.Committed("mana"));
        IReadOnlyList<ISkillCastEvent> events = harness.DrainEvents();
        Assert.IsType<CastRequested>(events[0]);
        Assert.IsType<CastValidating>(events[1]);
        Assert.IsType<CastResourceCommitted>(events[2]);
        Assert.IsType<CastReleased>(events[3]);
        Assert.IsType<CastCompleted>(events[4]);
        Assert.Equal(new long[] { 1, 2, 3, 3, 4 }, events.Select(item => item.PhaseOrdinal).ToArray());
        Assert.Equal(new long[] { 1, 2, 3, 4, 5 }, events.Select(item => item.EventSequence).ToArray());
    }

    [Fact]
    public void RequestCast_WindupSkill_StartsWindupAndSchedulesOneShotTimer()
    {
        SkillCastTestHarness harness = new();
        SkillDefinition definition = harness.AddDefinition(SkillCastTestIds.Definition(
            SkillCastTestIds.DefinitionRef(),
            windup: 10,
            costs: new[] { ("mana", 2L) }));
        harness.Reservations.SetAvailable("mana", 5);
        harness.FakeClock.SetTime(3, 0);
        ObjectRef caster = SkillCastTestIds.Object(1);
        ObjectRef target = SkillCastTestIds.Object(2);

        Result<StableId> result = harness.Machine.RequestCast(
            SkillCastTestIds.Request(definition.Definition, caster, SkillCastTestIds.Causality(3), target));

        Assert.True(result.IsSuccess, result.Error.Message);
        CastInstance cast = harness.Machine.GetCast(result.Value).Value;
        Assert.Equal(CastState.Windup, cast.State);
        Assert.Equal(3, cast.StartedTick);
        Assert.Equal(3, cast.StateSinceTick);
        Assert.Equal(new TimePoint(SkillCastTestIds.GameDomain, 10), cast.CompletionDue);
        Assert.Single(cast.ResourceReservations);
        Assert.Single(harness.Reservations.ReserveCalls);
        Assert.Empty(harness.Reservations.CommitCalls);
        Assert.Empty(harness.Reservations.ReleaseCalls);
        Assert.Equal(Gsr.Abstractions.Numerics.Fixed64.FromInt64(3), harness.Reservations.Available("mana"));
        IReadOnlyList<ISkillCastEvent> events = harness.DrainEvents();
        Assert.IsType<CastRequested>(events[0]);
        Assert.IsType<CastValidating>(events[1]);
        Assert.IsType<CastWindupStarted>(events[2]);
        SkillCastSnapshot snapshot = harness.Machine.ExportSnapshot();
        Assert.Single(snapshot.Timers);
        SkillCastTimerSnapshot timer = snapshot.Timers[0];
        Assert.Equal(cast.CastId, timer.CastId);
        Assert.Equal(CastState.Windup, timer.ExpectedState);
        Assert.Equal(new TimePoint(SkillCastTestIds.GameDomain, 10), timer.Due);
        Assert.Equal(10, timer.RemainingUnits);
        Assert.Equal(caster, timer.Record.Owner);
        Assert.Equal(SkillCastSchemas.TimerKind, timer.Record.TimerKind);
        Assert.Equal(SkillCastTestIds.GameDomain, timer.Record.Domain);
        Assert.Equal(10, timer.Record.DueUnits);
        Assert.Null(timer.Record.PeriodUnits);
        Assert.Equal(TimerRepeatPolicy.OneShot, timer.Record.RepeatPolicy);
        Assert.Equal(SkillCastSchemas.TimerPayloadSchema, timer.Record.Schema);
        Assert.Equal(SkillCastSchemas.TimerPayloadSchemaVersion, timer.Record.SchemaVersion);
        Assert.False(timer.Record.PauseWithOwner);
        Assert.Empty(harness.PopDue(9));
    }

    [Fact]
    public void TimerFire_WindupChannelingRecovery_AdvancesThroughEveryPhase()
    {
        SkillCastTestHarness harness = new();
        SkillDefinition definition = harness.AddDefinition(SkillCastTestIds.Definition(
            SkillCastTestIds.DefinitionRef(),
            windup: 10,
            channeling: 20,
            recovery: 5,
            costs: new[] { ("mana", 2L) }));
        harness.Reservations.SetAvailable("mana", 5);
        harness.FakeClock.SetTime(1, 0);
        ObjectRef caster = SkillCastTestIds.Object(1);
        ObjectRef target = SkillCastTestIds.Object(2);
        Result<StableId> requested = harness.Machine.RequestCast(
            SkillCastTestIds.Request(definition.Definition, caster, SkillCastTestIds.Causality(3), target));
        Assert.True(requested.IsSuccess, requested.Error.Message);
        _ = harness.DrainEvents();

        Result<SkillCastTimerBatchResult> windupFire = harness.FireDue(nowUnits: 10, tick: 5);

        Assert.True(windupFire.IsSuccess, windupFire.Error.Message);
        Assert.Equal(1, windupFire.Value.ProcessedCount);
        Assert.Equal(1, windupFire.Value.TransitionedCount);
        CastInstance channeling = harness.Machine.GetCast(requested.Value).Value;
        Assert.Equal(CastState.Channeling, channeling.State);
        Assert.Equal(5, channeling.StateSinceTick);
        Assert.Equal(new TimePoint(SkillCastTestIds.GameDomain, 30), channeling.CompletionDue);
        Assert.Empty(harness.Reservations.CommitCalls);
        IReadOnlyList<ISkillCastEvent> channelingEvents = harness.DrainEvents();
        Assert.Single(channelingEvents);
        CastChannelingStarted started = Assert.IsType<CastChannelingStarted>(channelingEvents[0]);
        Assert.Equal(4, started.EventSequence);
        Assert.Equal(4, started.PhaseOrdinal);
        Assert.Equal(5, started.Tick);
        Assert.Equal(new TimePoint(SkillCastTestIds.GameDomain, 30), started.CompletionDue);

        Result<SkillCastTimerBatchResult> earlyFire = harness.FireDue(nowUnits: 29, tick: 10);
        Assert.True(earlyFire.IsSuccess, earlyFire.Error.Message);
        Assert.Equal(0, earlyFire.Value.ProcessedCount);
        Assert.Equal(CastState.Channeling, harness.Machine.GetCast(requested.Value).Value.State);

        Result<SkillCastTimerBatchResult> channelingFire = harness.FireDue(nowUnits: 30, tick: 12);

        Assert.True(channelingFire.IsSuccess, channelingFire.Error.Message);
        Assert.Equal(1, channelingFire.Value.TransitionedCount);
        CastInstance recovery = harness.Machine.GetCast(requested.Value).Value;
        Assert.Equal(CastState.Recovery, recovery.State);
        Assert.Equal(12, recovery.StateSinceTick);
        Assert.Equal(new TimePoint(SkillCastTestIds.GameDomain, 35), recovery.CompletionDue);
        Assert.Single(harness.Reservations.CommitCalls);
        Assert.Equal(
            Gsr.Abstractions.Numerics.Fixed64.FromInt64(2),
            harness.Reservations.Committed("mana"));
        IReadOnlyList<ISkillCastEvent> releaseEvents = harness.DrainEvents();
        Assert.IsType<CastResourceCommitted>(releaseEvents[0]);
        Assert.IsType<CastReleased>(releaseEvents[1]);
        Assert.IsType<CastRecoveryStarted>(releaseEvents[2]);
        Assert.Equal(new long[] { 5, 5, 6 }, releaseEvents.Select(item => item.PhaseOrdinal).ToArray());
        Assert.Equal(new long[] { 5, 6, 7 }, releaseEvents.Select(item => item.EventSequence).ToArray());

        Result<SkillCastTimerBatchResult> recoveryFire = harness.FireDue(nowUnits: 35, tick: 15);

        Assert.True(recoveryFire.IsSuccess, recoveryFire.Error.Message);
        CastInstance completed = harness.Machine.GetCast(requested.Value).Value;
        Assert.Equal(CastState.Completed, completed.State);
        Assert.Equal(15, completed.StateSinceTick);
        Assert.Null(completed.CompletionDue);
        IReadOnlyList<ISkillCastEvent> completedEvents = harness.DrainEvents();
        CastCompleted completedEvent = Assert.IsType<CastCompleted>(completedEvents.Single());
        Assert.Equal(8, completedEvent.EventSequence);
        Assert.Equal(7, completedEvent.PhaseOrdinal);
        Assert.Equal(15, completedEvent.Tick);
        Assert.Empty(harness.PopDue(100));
    }

    [Fact]
    public void RequestCast_ChannelingOnly_StartsChannelingAndSkipsWindup()
    {
        SkillCastTestHarness harness = new();
        SkillDefinition definition = harness.AddDefinition(SkillCastTestIds.Definition(
            SkillCastTestIds.DefinitionRef(),
            windup: 0,
            channeling: 10,
            recovery: 0,
            costs: new[] { ("mana", 1L) }));
        harness.Reservations.SetAvailable("mana", 3);
        harness.FakeClock.SetTime(2, 5);
        ObjectRef caster = SkillCastTestIds.Object(1);
        ObjectRef target = SkillCastTestIds.Object(2);

        Result<StableId> result = harness.Machine.RequestCast(
            SkillCastTestIds.Request(definition.Definition, caster, SkillCastTestIds.Causality(3), target));

        Assert.True(result.IsSuccess, result.Error.Message);
        CastInstance cast = harness.Machine.GetCast(result.Value).Value;
        Assert.Equal(CastState.Channeling, cast.State);
        Assert.Equal(new TimePoint(SkillCastTestIds.GameDomain, 15), cast.CompletionDue);
        IReadOnlyList<ISkillCastEvent> events = harness.DrainEvents();
        Assert.Equal(3, events.Count);
        Assert.IsType<CastRequested>(events[0]);
        Assert.IsType<CastValidating>(events[1]);
        Assert.IsType<CastChannelingStarted>(events[2]);
        Assert.Empty(harness.Reservations.CommitCalls);

        Result<SkillCastTimerBatchResult> fire = harness.FireDue(nowUnits: 15, tick: 4);

        Assert.True(fire.IsSuccess, fire.Error.Message);
        CastInstance completed = harness.Machine.GetCast(result.Value).Value;
        Assert.Equal(CastState.Completed, completed.State);
        Assert.Single(harness.Reservations.CommitCalls);
        IReadOnlyList<ISkillCastEvent> completionEvents = harness.DrainEvents();
        Assert.IsType<CastResourceCommitted>(completionEvents[0]);
        Assert.IsType<CastReleased>(completionEvents[1]);
        Assert.IsType<CastCompleted>(completionEvents[2]);
    }

    [Fact]
    public void RequestCast_RecoveryOnly_StartsRecoveryWithCommittedResources()
    {
        SkillCastTestHarness harness = new();
        SkillDefinition definition = harness.AddDefinition(SkillCastTestIds.Definition(
            SkillCastTestIds.DefinitionRef(),
            windup: 0,
            channeling: 0,
            recovery: 10,
            costs: new[] { ("mana", 2L) }));
        harness.Reservations.SetAvailable("mana", 5);
        harness.FakeClock.SetTime(2, 5);
        ObjectRef caster = SkillCastTestIds.Object(1);
        ObjectRef target = SkillCastTestIds.Object(2);

        Result<StableId> result = harness.Machine.RequestCast(
            SkillCastTestIds.Request(definition.Definition, caster, SkillCastTestIds.Causality(3), target));

        Assert.True(result.IsSuccess, result.Error.Message);
        CastInstance cast = harness.Machine.GetCast(result.Value).Value;
        Assert.Equal(CastState.Recovery, cast.State);
        Assert.Equal(new TimePoint(SkillCastTestIds.GameDomain, 15), cast.CompletionDue);
        Assert.Single(harness.Reservations.CommitCalls);
        IReadOnlyList<ISkillCastEvent> events = harness.DrainEvents();
        Assert.IsType<CastRequested>(events[0]);
        Assert.IsType<CastValidating>(events[1]);
        Assert.IsType<CastResourceCommitted>(events[2]);
        Assert.IsType<CastReleased>(events[3]);
        Assert.IsType<CastRecoveryStarted>(events[4]);
        Assert.Equal(new long[] { 1, 2, 3, 3, 4 }, events.Select(item => item.PhaseOrdinal).ToArray());

        Result<SkillCastTimerBatchResult> fire = harness.FireDue(nowUnits: 15, tick: 7);

        Assert.True(fire.IsSuccess, fire.Error.Message);
        Assert.Equal(CastState.Completed, harness.Machine.GetCast(result.Value).Value.State);
    }

    [Fact]
    public void Cancel_WindupCast_ReleasesReservationsCancelsTimerAndEmitsDeterministicEvents()
    {
        SkillCastTestHarness harness = new();
        SkillDefinition definition = harness.AddDefinition(SkillCastTestIds.Definition(
            SkillCastTestIds.DefinitionRef(),
            windup: 10,
            costs: new[] { ("mana", 2L) }));
        harness.Reservations.SetAvailable("mana", 5);
        harness.FakeClock.SetTime(1, 0);
        ObjectRef caster = SkillCastTestIds.Object(1);
        ObjectRef target = SkillCastTestIds.Object(2);
        Result<StableId> requested = harness.Machine.RequestCast(
            SkillCastTestIds.Request(definition.Definition, caster, SkillCastTestIds.Causality(3), target));
        Assert.True(requested.IsSuccess, requested.Error.Message);
        _ = harness.DrainEvents();
        harness.FakeClock.SetTime(4, 0);

        Result<Unit> cancelResult = harness.Machine.Cancel(requested.Value, "player-cancel");

        Assert.True(cancelResult.IsSuccess, cancelResult.Error.Message);
        CastInstance cast = harness.Machine.GetCast(requested.Value).Value;
        Assert.Equal(CastState.Cancelled, cast.State);
        Assert.Equal(4, cast.StateSinceTick);
        Assert.Null(cast.CompletionDue);
        Assert.Equal(FakeReservationTokenState.Released, harness.Reservations.StateOf(cast.ResourceReservations[0]));
        Assert.Empty(harness.Reservations.CommitCalls);
        Assert.Single(harness.Reservations.ReleaseCalls);
        Assert.Equal(Gsr.Abstractions.Numerics.Fixed64.FromInt64(5), harness.Reservations.Available("mana"));
        Assert.Empty(harness.PopDue(100));
        IReadOnlyList<ISkillCastEvent> events = harness.DrainEvents();
        Assert.Equal(2, events.Count);
        CastResourceReleased released = Assert.IsType<CastResourceReleased>(events[0]);
        Assert.Equal("mana", released.ResourceKind.Value);
        Assert.Equal("player-cancel", released.Reason);
        Assert.Equal(4, released.Tick);
        Assert.Equal(4, released.PhaseOrdinal);
        Assert.Equal(4, released.EventSequence);
        CastCancelled cancelled = Assert.IsType<CastCancelled>(events[1]);
        Assert.Equal("player-cancel", cancelled.Reason);
        Assert.Equal(CastState.Cancelled, cancelled.State);
        Assert.Equal(4, cancelled.PhaseOrdinal);
        Assert.Equal(5, cancelled.EventSequence);
    }

    [Fact]
    public void Cancel_ChannelingCast_TransitionsCancelledAndReleasesReservations()
    {
        SkillCastTestHarness harness = new();
        SkillDefinition definition = harness.AddDefinition(SkillCastTestIds.Definition(
            SkillCastTestIds.DefinitionRef(),
            windup: 0,
            channeling: 10,
            costs: new[] { ("mana", 1L) }));
        harness.Reservations.SetAvailable("mana", 2);
        harness.FakeClock.SetTime(1, 0);
        Result<StableId> requested = harness.Machine.RequestCast(SkillCastTestIds.Request(
            definition.Definition,
            SkillCastTestIds.Object(1),
            SkillCastTestIds.Causality(2),
            SkillCastTestIds.Object(3)));
        Assert.True(requested.IsSuccess);
        _ = harness.DrainEvents();

        Result<Unit> cancelResult = harness.Machine.Cancel(requested.Value, "stop");

        Assert.True(cancelResult.IsSuccess, cancelResult.Error.Message);
        Assert.Equal(CastState.Cancelled, harness.Machine.GetCast(requested.Value).Value.State);
        Assert.Single(harness.Reservations.ReleaseCalls);
        Assert.IsType<CastResourceReleased>(harness.DrainEvents()[0]);
    }

    [Fact]
    public void Interrupt_WindupCast_TransitionsInterruptedAndReleasesReservations()
    {
        SkillCastTestHarness harness = new();
        SkillDefinition definition = harness.AddDefinition(SkillCastTestIds.Definition(
            SkillCastTestIds.DefinitionRef(),
            windup: 10,
            costs: new[] { ("mana", 2L) }));
        harness.Reservations.SetAvailable("mana", 5);
        harness.FakeClock.SetTime(1, 0);
        Result<StableId> requested = harness.Machine.RequestCast(SkillCastTestIds.Request(
            definition.Definition,
            SkillCastTestIds.Object(1),
            SkillCastTestIds.Causality(2),
            SkillCastTestIds.Object(3)));
        Assert.True(requested.IsSuccess);
        _ = harness.DrainEvents();

        Result<Unit> interruptResult = harness.Machine.Interrupt(requested.Value, "stunned");

        Assert.True(interruptResult.IsSuccess, interruptResult.Error.Message);
        CastInstance cast = harness.Machine.GetCast(requested.Value).Value;
        Assert.Equal(CastState.Interrupted, cast.State);
        Assert.Equal(FakeReservationTokenState.Released, harness.Reservations.StateOf(cast.ResourceReservations[0]));
        Assert.Single(harness.Reservations.ReleaseCalls);
        Assert.Empty(harness.PopDue(100));
        IReadOnlyList<ISkillCastEvent> events = harness.DrainEvents();
        CastInterrupted interrupted = Assert.IsType<CastInterrupted>(events[1]);
        Assert.Equal("stunned", interrupted.Reason);
        Assert.Equal(CastState.Interrupted, interrupted.State);
    }

    [Fact]
    public void Interrupt_ChannelingCast_TransitionsInterruptedAndReleasesReservations()
    {
        SkillCastTestHarness harness = new();
        SkillDefinition definition = harness.AddDefinition(SkillCastTestIds.Definition(
            SkillCastTestIds.DefinitionRef(),
            windup: 0,
            channeling: 10,
            costs: new[] { ("mana", 1L) }));
        harness.Reservations.SetAvailable("mana", 2);
        harness.FakeClock.SetTime(1, 0);
        Result<StableId> requested = harness.Machine.RequestCast(SkillCastTestIds.Request(
            definition.Definition,
            SkillCastTestIds.Object(1),
            SkillCastTestIds.Causality(2),
            SkillCastTestIds.Object(3)));
        Assert.True(requested.IsSuccess);
        _ = harness.DrainEvents();

        Result<Unit> interruptResult = harness.Machine.Interrupt(requested.Value, "stunned");

        Assert.True(interruptResult.IsSuccess, interruptResult.Error.Message);
        Assert.Equal(CastState.Interrupted, harness.Machine.GetCast(requested.Value).Value.State);
        Assert.Single(harness.Reservations.ReleaseCalls);
    }

    [Fact]
    public void Interrupt_RecoveryCast_TransitionsInterruptedWithoutReleasingCommittedResources()
    {
        SkillCastTestHarness harness = new();
        SkillDefinition definition = harness.AddDefinition(SkillCastTestIds.Definition(
            SkillCastTestIds.DefinitionRef(),
            windup: 0,
            channeling: 0,
            recovery: 10,
            costs: new[] { ("mana", 2L) }));
        harness.Reservations.SetAvailable("mana", 5);
        harness.FakeClock.SetTime(1, 0);
        Result<StableId> requested = harness.Machine.RequestCast(SkillCastTestIds.Request(
            definition.Definition,
            SkillCastTestIds.Object(1),
            SkillCastTestIds.Causality(2),
            SkillCastTestIds.Object(3)));
        Assert.True(requested.IsSuccess);
        _ = harness.DrainEvents();
        harness.FakeClock.SetTime(4, 0);

        Result<Unit> interruptResult = harness.Machine.Interrupt(requested.Value, "stunned");

        Assert.True(interruptResult.IsSuccess, interruptResult.Error.Message);
        CastInstance cast = harness.Machine.GetCast(requested.Value).Value;
        Assert.Equal(CastState.Interrupted, cast.State);
        Assert.Null(cast.CompletionDue);
        Assert.Equal(FakeReservationTokenState.Committed, harness.Reservations.StateOf(cast.ResourceReservations[0]));
        Assert.Empty(harness.Reservations.ReleaseCalls);
        Assert.Equal(Gsr.Abstractions.Numerics.Fixed64.FromInt64(2), harness.Reservations.Committed("mana"));
        Assert.Empty(harness.PopDue(100));
        CastInterrupted interrupted = Assert.IsType<CastInterrupted>(harness.DrainEvents().Single());
        Assert.Equal("stunned", interrupted.Reason);
    }

    [Fact]
    public void Cancel_RecoveryCast_ReturnsInvalidStateAndPreservesStateAndTimer()
    {
        SkillCastTestHarness harness = new();
        SkillDefinition definition = harness.AddDefinition(SkillCastTestIds.Definition(
            SkillCastTestIds.DefinitionRef(),
            windup: 0,
            channeling: 0,
            recovery: 10,
            costs: new[] { ("mana", 1L) }));
        harness.Reservations.SetAvailable("mana", 2);
        harness.FakeClock.SetTime(1, 0);
        Result<StableId> requested = harness.Machine.RequestCast(SkillCastTestIds.Request(
            definition.Definition,
            SkillCastTestIds.Object(1),
            SkillCastTestIds.Causality(2),
            SkillCastTestIds.Object(3)));
        Assert.True(requested.IsSuccess);
        _ = harness.DrainEvents();
        CastInstance before = harness.Machine.GetCast(requested.Value).Value;

        Result<Unit> cancelResult = harness.Machine.Cancel(requested.Value, "late");

        Assert.False(cancelResult.IsSuccess);
        Assert.Equal(ErrorCode.InvalidState, cancelResult.Error.Code);
        SkillCastAssert.InstancesEqual(before, harness.Machine.GetCast(requested.Value).Value);
        Assert.Empty(harness.Reservations.ReleaseCalls);
        Assert.Empty(harness.DrainEvents());
        Assert.Single(harness.PopDue(10));
    }

    [Fact]
    public void Cancel_CompletedCast_ReturnsInvalidStateAndNoEvents()
    {
        SkillCastTestHarness harness = new();
        SkillDefinition definition = harness.AddDefinition(SkillCastTestIds.Definition(
            SkillCastTestIds.DefinitionRef(),
            windup: 0,
            channeling: 0,
            recovery: 0));
        Result<StableId> requested = harness.Machine.RequestCast(SkillCastTestIds.Request(
            definition.Definition,
            SkillCastTestIds.Object(1),
            SkillCastTestIds.Causality(2),
            SkillCastTestIds.Object(3)));
        Assert.True(requested.IsSuccess);
        _ = harness.DrainEvents();

        Result<Unit> cancelResult = harness.Machine.Cancel(requested.Value, "late");

        Assert.False(cancelResult.IsSuccess);
        Assert.Equal(ErrorCode.InvalidState, cancelResult.Error.Code);
        Assert.Equal(CastState.Completed, harness.Machine.GetCast(requested.Value).Value.State);
        Assert.Empty(harness.DrainEvents());
    }

    [Fact]
    public void Interrupt_CompletedCast_ReturnsInvalidState()
    {
        SkillCastTestHarness harness = new();
        SkillDefinition definition = harness.AddDefinition(SkillCastTestIds.Definition(
            SkillCastTestIds.DefinitionRef(),
            windup: 0,
            channeling: 0,
            recovery: 0));
        Result<StableId> requested = harness.Machine.RequestCast(SkillCastTestIds.Request(
            definition.Definition,
            SkillCastTestIds.Object(1),
            SkillCastTestIds.Causality(2),
            SkillCastTestIds.Object(3)));
        Assert.True(requested.IsSuccess);
        _ = harness.DrainEvents();

        Result<Unit> interruptResult = harness.Machine.Interrupt(requested.Value, "late");

        Assert.False(interruptResult.IsSuccess);
        Assert.Equal(ErrorCode.InvalidState, interruptResult.Error.Code);
        Assert.Empty(harness.DrainEvents());
    }

    [Fact]
    public void Cancel_CancelledCast_IsIdempotentNoOp()
    {
        SkillCastTestHarness harness = new();
        SkillDefinition definition = harness.AddDefinition(SkillCastTestIds.Definition(
            SkillCastTestIds.DefinitionRef(),
            windup: 10,
            costs: new[] { ("mana", 1L) }));
        harness.Reservations.SetAvailable("mana", 2);
        Result<StableId> requested = harness.Machine.RequestCast(SkillCastTestIds.Request(
            definition.Definition,
            SkillCastTestIds.Object(1),
            SkillCastTestIds.Causality(2),
            SkillCastTestIds.Object(3)));
        Assert.True(requested.IsSuccess);
        Assert.True(harness.Machine.Cancel(requested.Value, "first").IsSuccess);
        _ = harness.DrainEvents();
        int releaseCalls = harness.Reservations.ReleaseCalls.Count;

        Result<Unit> second = harness.Machine.Cancel(requested.Value, "second");

        Assert.True(second.IsSuccess, second.Error.Message);
        Assert.Equal(CastState.Cancelled, harness.Machine.GetCast(requested.Value).Value.State);
        Assert.Equal(releaseCalls, harness.Reservations.ReleaseCalls.Count);
        Assert.Empty(harness.DrainEvents());
    }

    [Fact]
    public void Interrupt_InterruptedCast_IsIdempotentNoOp()
    {
        SkillCastTestHarness harness = new();
        SkillDefinition definition = harness.AddDefinition(SkillCastTestIds.Definition(
            SkillCastTestIds.DefinitionRef(),
            windup: 10,
            costs: new[] { ("mana", 1L) }));
        harness.Reservations.SetAvailable("mana", 2);
        Result<StableId> requested = harness.Machine.RequestCast(SkillCastTestIds.Request(
            definition.Definition,
            SkillCastTestIds.Object(1),
            SkillCastTestIds.Causality(2),
            SkillCastTestIds.Object(3)));
        Assert.True(requested.IsSuccess);
        Assert.True(harness.Machine.Interrupt(requested.Value, "first").IsSuccess);
        _ = harness.DrainEvents();
        int releaseCalls = harness.Reservations.ReleaseCalls.Count;

        Result<Unit> second = harness.Machine.Interrupt(requested.Value, "second");

        Assert.True(second.IsSuccess, second.Error.Message);
        Assert.Equal(CastState.Interrupted, harness.Machine.GetCast(requested.Value).Value.State);
        Assert.Equal(releaseCalls, harness.Reservations.ReleaseCalls.Count);
        Assert.Empty(harness.DrainEvents());
    }

    [Fact]
    public void Cancel_InterruptedCast_ReturnsInvalidState()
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
        Assert.True(harness.Machine.Interrupt(requested.Value, "stop").IsSuccess);
        _ = harness.DrainEvents();

        Result<Unit> result = harness.Machine.Cancel(requested.Value, "stop");

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.InvalidState, result.Error.Code);
    }

    [Fact]
    public void Interrupt_CancelledCast_ReturnsInvalidState()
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
        Assert.True(harness.Machine.Cancel(requested.Value, "stop").IsSuccess);
        _ = harness.DrainEvents();

        Result<Unit> result = harness.Machine.Interrupt(requested.Value, "stop");

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.InvalidState, result.Error.Code);
    }

    [Fact]
    public void Cancel_FailedCast_ReturnsInvalidState()
    {
        SkillCastTestHarness harness = new();
        SkillDefinition definition = harness.AddDefinition(SkillCastTestIds.Definition(
            SkillCastTestIds.DefinitionRef(),
            windup: 10,
            ownerLostPolicy: SkillOwnerLostPolicy.Failed));
        ObjectRef caster = SkillCastTestIds.Object(1);
        Result<StableId> requested = harness.Machine.RequestCast(SkillCastTestIds.Request(
            definition.Definition,
            caster,
            SkillCastTestIds.Causality(2),
            SkillCastTestIds.Object(3)));
        Assert.True(requested.IsSuccess);
        harness.OwnerValidator.Dead.Add(caster);
        Assert.True(harness.Machine.ProcessOwnerLifecycle().IsSuccess);
        _ = harness.DrainEvents();

        Result<Unit> result = harness.Machine.Cancel(requested.Value, "stop");

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.InvalidState, result.Error.Code);
        Assert.Equal(CastState.Failed, harness.Machine.GetCast(requested.Value).Value.State);
    }

    [Fact]
    public void Cancel_Interrupt_UnknownCastId_ReturnsNotFound()
    {
        SkillCastTestHarness harness = new();

        Result<Unit> cancelResult = harness.Machine.Cancel(SkillCastTestIds.Id(100), "stop");
        Result<Unit> interruptResult = harness.Machine.Interrupt(SkillCastTestIds.Id(101), "stop");

        Assert.Equal(ErrorCode.NotFound, cancelResult.Error.Code);
        Assert.Equal(ErrorCode.NotFound, interruptResult.Error.Code);
    }

    [Fact]
    public void Cancel_EmptyCastId_ReturnsInvalidArgument()
    {
        SkillCastTestHarness harness = new();

        Result<Unit> result = harness.Machine.Cancel(default, "stop");

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.InvalidArgument, result.Error.Code);
    }

    [Fact]
    public void Cancel_NullReason_ReturnsInvalidArgument()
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

        Result<Unit> result = harness.Machine.Cancel(requested.Value, null!);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.InvalidArgument, result.Error.Code);
        Assert.Equal(CastState.Windup, harness.Machine.GetCast(requested.Value).Value.State);
    }

    [Fact]
    public void Interrupt_WhitespaceReason_ReturnsValidationFailed()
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

        Result<Unit> result = harness.Machine.Interrupt(requested.Value, "   ");

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
        Assert.Equal(CastState.Windup, harness.Machine.GetCast(requested.Value).Value.State);
    }

    [Fact]
    public void GetCast_UnknownCast_ReturnsNotFound()
    {
        SkillCastTestHarness harness = new();

        Result<CastInstance> result = harness.Machine.GetCast(SkillCastTestIds.Id(500));

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.NotFound, result.Error.Code);
    }

    [Fact]
    public void GetCast_EmptyCastId_ReturnsInvalidArgument()
    {
        SkillCastTestHarness harness = new();

        Result<CastInstance> result = harness.Machine.GetCast(default);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.InvalidArgument, result.Error.Code);
    }
}
