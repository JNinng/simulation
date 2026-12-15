using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Messages;
using Gsr.Abstractions.Results;
using Gsr.Abstractions.Serialization;
using Gsr.Abstractions.Transactions;
using Gsr.Domains.Skills.Contracts;
using Gsr.Time.Contracts;
using Gsr.Time.Runtime;
using Xunit;

namespace Gsr.Skills.UnitTests;

public sealed class SkillCastTimerTests
{
    private static SkillCastTestHarness WindupHarness(
        out SkillDefinition definition,
        long windup = 10,
        long channeling = 0,
        long recovery = 0,
        bool registerTimerKind = true)
    {
        SkillCastTestHarness harness = new(registerTimerKind: registerTimerKind);
        definition = harness.AddDefinition(SkillCastTestIds.Definition(
            SkillCastTestIds.DefinitionRef(),
            windup: windup,
            channeling: channeling,
            recovery: recovery,
            costs: new[] { ("mana", 1L) }));
        harness.Reservations.SetAvailable("mana", 5);
        harness.FakeClock.SetTime(1, 0);
        return harness;
    }

    private static TimerRecord ActiveTimerRecord(SkillCastTestHarness harness)
    {
        return harness.Machine.ExportSnapshot().Timers.Single().Record;
    }

    [Fact]
    public void RequestCast_WithoutRegisteredTimerKind_ReleasesReservationsAndCreatesNoCast()
    {
        SkillCastTestHarness harness = WindupHarness(out SkillDefinition definition, registerTimerKind: false);

        Result<StableId> result = harness.Machine.RequestCast(SkillCastTestIds.Request(
            definition.Definition,
            SkillCastTestIds.Object(1),
            SkillCastTestIds.Causality(2),
            SkillCastTestIds.Object(3)));

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.NotFound, result.Error.Code);
        Assert.Single(harness.Reservations.ReserveCalls);
        Assert.Single(harness.Reservations.ReleaseCalls);
        Assert.Equal(Gsr.Abstractions.Numerics.Fixed64.FromInt64(5), harness.Reservations.Available("mana"));
        Assert.Empty(harness.DrainEvents());
        Assert.Empty(harness.Machine.ExportSnapshot().Casts);
        Assert.False(harness.Machine.IsWorldFaulted);
    }

    [Fact]
    public void TimerFire_BeforeDue_DoesNotAdvanceCast()
    {
        SkillCastTestHarness harness = WindupHarness(out SkillDefinition definition);
        Result<StableId> requested = harness.Machine.RequestCast(SkillCastTestIds.Request(
            definition.Definition,
            SkillCastTestIds.Object(1),
            SkillCastTestIds.Causality(2),
            SkillCastTestIds.Object(3)));
        Assert.True(requested.IsSuccess);
        _ = harness.DrainEvents();

        Result<SkillCastTimerBatchResult> early = harness.FireDue(nowUnits: 9, tick: 2);

        Assert.True(early.IsSuccess, early.Error.Message);
        Assert.Equal(0, early.Value.ProcessedCount);
        Assert.Equal(CastState.Windup, harness.Machine.GetCast(requested.Value).Value.State);
        Assert.Empty(harness.DrainEvents());
        Assert.Empty(harness.Reservations.CommitCalls);
    }

    [Fact]
    public void OnTimerFired_BeforeDueTime_ReturnsDomainRejectedAndKeepsState()
    {
        SkillCastTestHarness harness = WindupHarness(out SkillDefinition definition);
        Result<StableId> requested = harness.Machine.RequestCast(SkillCastTestIds.Request(
            definition.Definition,
            SkillCastTestIds.Object(1),
            SkillCastTestIds.Causality(2),
            SkillCastTestIds.Object(3)));
        Assert.True(requested.IsSuccess);
        CastInstance before = harness.Machine.GetCast(requested.Value).Value;
        _ = harness.DrainEvents();
        TimerRecord timer = ActiveTimerRecord(harness);
        harness.FakeClock.SetTime(1, 5);

        Result<SkillCastTimerOutcome> result = harness.Machine.OnTimerFired(timer);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.DomainRejected, result.Error.Code);
        SkillCastAssert.InstancesEqual(before, harness.Machine.GetCast(requested.Value).Value);
        Assert.Empty(harness.DrainEvents());
        Assert.Empty(harness.Reservations.CommitCalls);
        Assert.Single(harness.PopDue(10));
    }

    [Fact]
    public void OnTimerFired_DuplicateOldTimer_IsIgnoredStaleIdempotently()
    {
        SkillCastTestHarness harness = WindupHarness(out SkillDefinition definition, windup: 10, channeling: 20);
        Result<StableId> requested = harness.Machine.RequestCast(SkillCastTestIds.Request(
            definition.Definition,
            SkillCastTestIds.Object(1),
            SkillCastTestIds.Causality(2),
            SkillCastTestIds.Object(3)));
        Assert.True(requested.IsSuccess);
        _ = harness.DrainEvents();
        TimerRecord windupTimer = ActiveTimerRecord(harness);
        harness.FakeClock.SetTime(2, 10);
        Assert.True(harness.Machine.OnTimerFired(windupTimer).IsSuccess);
        _ = harness.DrainEvents();
        CastInstance channeling = harness.Machine.GetCast(requested.Value).Value;
        Assert.Equal(CastState.Channeling, channeling.State);

        Result<SkillCastTimerOutcome> duplicate = harness.Machine.OnTimerFired(windupTimer);

        Assert.True(duplicate.IsSuccess, duplicate.Error.Message);
        Assert.Equal(SkillCastTimerOutcome.IgnoredStale, duplicate.Value);
        SkillCastAssert.InstancesEqual(channeling, harness.Machine.GetCast(requested.Value).Value);
        Assert.Empty(harness.DrainEvents());
        Assert.Empty(harness.Reservations.CommitCalls);
    }

    [Fact]
    public void OnTimerFired_StaleTimerAfterCancel_IsIgnoredStale()
    {
        SkillCastTestHarness harness = WindupHarness(out SkillDefinition definition);
        Result<StableId> requested = harness.Machine.RequestCast(SkillCastTestIds.Request(
            definition.Definition,
            SkillCastTestIds.Object(1),
            SkillCastTestIds.Causality(2),
            SkillCastTestIds.Object(3)));
        Assert.True(requested.IsSuccess);
        TimerRecord timer = ActiveTimerRecord(harness);
        Assert.True(harness.Machine.Cancel(requested.Value, "stop").IsSuccess);
        _ = harness.DrainEvents();
        CastInstance cancelled = harness.Machine.GetCast(requested.Value).Value;
        int releaseCalls = harness.Reservations.ReleaseCalls.Count;

        Result<SkillCastTimerOutcome> result = harness.Machine.OnTimerFired(timer);

        Assert.True(result.IsSuccess, result.Error.Message);
        Assert.Equal(SkillCastTimerOutcome.IgnoredStale, result.Value);
        SkillCastAssert.InstancesEqual(cancelled, harness.Machine.GetCast(requested.Value).Value);
        Assert.Equal(releaseCalls, harness.Reservations.ReleaseCalls.Count);
        Assert.Empty(harness.DrainEvents());
    }

    [Fact]
    public void OnTimerFired_ForeignTimerKind_ReturnsValidationFailed()
    {
        SkillCastTestHarness harness = WindupHarness(out SkillDefinition definition);
        Result<StableId> requested = harness.Machine.RequestCast(SkillCastTestIds.Request(
            definition.Definition,
            SkillCastTestIds.Object(1),
            SkillCastTestIds.Causality(2),
            SkillCastTestIds.Object(3)));
        Assert.True(requested.IsSuccess);
        CastInstance before = harness.Machine.GetCast(requested.Value).Value;
        TimerRecord foreign = ActiveTimerRecord(harness) with { TimerKind = new TimerKindId("gsr.other.timer") };

        Result<SkillCastTimerOutcome> result = harness.Machine.OnTimerFired(foreign);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
        SkillCastAssert.InstancesEqual(before, harness.Machine.GetCast(requested.Value).Value);
    }

    [Fact]
    public void ProcessDueTimers_ForeignKind_IsCountedIgnoredAndSkillTimerStillProcesses()
    {
        SkillCastTestHarness harness = WindupHarness(out SkillDefinition definition);
        Result<StableId> requested = harness.Machine.RequestCast(SkillCastTestIds.Request(
            definition.Definition,
            SkillCastTestIds.Object(1),
            SkillCastTestIds.Causality(2),
            SkillCastTestIds.Object(3)));
        Assert.True(requested.IsSuccess);
        _ = harness.DrainEvents();
        TimerRecord foreign = ActiveTimerRecord(harness) with { TimerKind = new TimerKindId("gsr.other.timer") };
        harness.FakeClock.SetTime(2, 10);
        TimerRecord own = harness.PopDue(10).Single();

        Result<SkillCastTimerBatchResult> result = harness.Machine.ProcessDueTimers(new[] { foreign, own });

        Assert.True(result.IsSuccess, result.Error.Message);
        Assert.Equal(1, result.Value.ProcessedCount);
        Assert.Equal(1, result.Value.TransitionedCount);
        Assert.Equal(1, result.Value.IgnoredForeignCount);
        Assert.Equal(CastState.Completed, harness.Machine.GetCast(requested.Value).Value.State);
    }

    [Fact]
    public void OnTimerFired_WrongSchema_ReturnsSchemaMismatch()
    {
        SkillCastTestHarness harness = WindupHarness(out SkillDefinition definition);
        Result<StableId> requested = harness.Machine.RequestCast(SkillCastTestIds.Request(
            definition.Definition,
            SkillCastTestIds.Object(1),
            SkillCastTestIds.Causality(2),
            SkillCastTestIds.Object(3)));
        Assert.True(requested.IsSuccess);
        CastInstance before = harness.Machine.GetCast(requested.Value).Value;
        TimerRecord wrongSchema = ActiveTimerRecord(harness) with { Schema = new SchemaId("gsr.other.timer-schema") };

        Result<SkillCastTimerOutcome> result = harness.Machine.OnTimerFired(wrongSchema);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.SchemaMismatch, result.Error.Code);
        SkillCastAssert.InstancesEqual(before, harness.Machine.GetCast(requested.Value).Value);
    }

    [Fact]
    public void OnTimerFired_WrongSchemaVersion_ReturnsSchemaMismatch()
    {
        SkillCastTestHarness harness = WindupHarness(out SkillDefinition definition);
        Result<StableId> requested = harness.Machine.RequestCast(SkillCastTestIds.Request(
            definition.Definition,
            SkillCastTestIds.Object(1),
            SkillCastTestIds.Causality(2),
            SkillCastTestIds.Object(3)));
        Assert.True(requested.IsSuccess);
        TimerRecord wrongVersion = ActiveTimerRecord(harness) with { SchemaVersion = 2 };

        Result<SkillCastTimerOutcome> result = harness.Machine.OnTimerFired(wrongVersion);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.SchemaMismatch, result.Error.Code);
    }

    [Fact]
    public void OnTimerFired_CorruptPayload_ReturnsCorruptData()
    {
        SkillCastTestHarness harness = WindupHarness(out SkillDefinition definition);
        Result<StableId> requested = harness.Machine.RequestCast(SkillCastTestIds.Request(
            definition.Definition,
            SkillCastTestIds.Object(1),
            SkillCastTestIds.Causality(2),
            SkillCastTestIds.Object(3)));
        Assert.True(requested.IsSuccess);
        TimerRecord corrupt = ActiveTimerRecord(harness) with { Payload = new byte[3] };

        Result<SkillCastTimerOutcome> result = harness.Machine.OnTimerFired(corrupt);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.CorruptData, result.Error.Code);
    }

    [Fact]
    public void OnTimerFired_DomainMismatch_ReturnsValidationFailed()
    {
        SkillCastTestHarness harness = WindupHarness(out SkillDefinition definition);
        Result<StableId> requested = harness.Machine.RequestCast(SkillCastTestIds.Request(
            definition.Definition,
            SkillCastTestIds.Object(1),
            SkillCastTestIds.Causality(2),
            SkillCastTestIds.Object(3)));
        Assert.True(requested.IsSuccess);
        CastInstance before = harness.Machine.GetCast(requested.Value).Value;
        TimerRecord wrongDomain = ActiveTimerRecord(harness) with { Domain = SkillCastTestIds.OtherDomain };

        Result<SkillCastTimerOutcome> result = harness.Machine.OnTimerFired(wrongDomain);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
        SkillCastAssert.InstancesEqual(before, harness.Machine.GetCast(requested.Value).Value);
    }

    [Fact]
    public void OnTimerFired_OwnerMismatch_ReturnsValidationFailed()
    {
        SkillCastTestHarness harness = WindupHarness(out SkillDefinition definition);
        Result<StableId> requested = harness.Machine.RequestCast(SkillCastTestIds.Request(
            definition.Definition,
            SkillCastTestIds.Object(1),
            SkillCastTestIds.Causality(2),
            SkillCastTestIds.Object(3)));
        Assert.True(requested.IsSuccess);
        TimerRecord wrongOwner = ActiveTimerRecord(harness) with { Owner = SkillCastTestIds.Object(99) };

        Result<SkillCastTimerOutcome> result = harness.Machine.OnTimerFired(wrongOwner);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Fact]
    public void OnTimerFired_ActiveBindingDueMismatch_ReturnsCorruptData()
    {
        SkillCastTestHarness harness = WindupHarness(out SkillDefinition definition);
        Result<StableId> requested = harness.Machine.RequestCast(SkillCastTestIds.Request(
            definition.Definition,
            SkillCastTestIds.Object(1),
            SkillCastTestIds.Causality(2),
            SkillCastTestIds.Object(3)));
        Assert.True(requested.IsSuccess);
        TimerRecord wrongDue = ActiveTimerRecord(harness) with { DueUnits = 11 };

        Result<SkillCastTimerOutcome> result = harness.Machine.OnTimerFired(wrongDue);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.CorruptData, result.Error.Code);
    }

    [Fact]
    public void OnTimerFired_ActiveBindingPayloadMismatch_ReturnsCorruptData()
    {
        SkillCastTestHarness harness = WindupHarness(out SkillDefinition definition);
        Result<StableId> requested = harness.Machine.RequestCast(SkillCastTestIds.Request(
            definition.Definition,
            SkillCastTestIds.Object(1),
            SkillCastTestIds.Causality(2),
            SkillCastTestIds.Object(3)));
        Assert.True(requested.IsSuccess);
        TimerRecord original = ActiveTimerRecord(harness);
        SkillCastTimerPayload wrongPayload = new(requested.Value, 99, CastState.Windup);
        TimerRecord forged = original with
        {
            Payload = SkillCastTimerPayloadCodec.Encode(wrongPayload),
        };

        Result<SkillCastTimerOutcome> result = harness.Machine.OnTimerFired(forged);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.CorruptData, result.Error.Code);
    }

    [Fact]
    public void OnTimerFired_RepeatingTimerPolicy_ReturnsValidationFailed()
    {
        SkillCastTestHarness harness = WindupHarness(out SkillDefinition definition);
        Result<StableId> requested = harness.Machine.RequestCast(SkillCastTestIds.Request(
            definition.Definition,
            SkillCastTestIds.Object(1),
            SkillCastTestIds.Causality(2),
            SkillCastTestIds.Object(3)));
        Assert.True(requested.IsSuccess);
        TimerRecord repeating = ActiveTimerRecord(harness) with
        {
            RepeatPolicy = TimerRepeatPolicy.FixedRate,
            PeriodUnits = 5,
        };

        Result<SkillCastTimerOutcome> result = harness.Machine.OnTimerFired(repeating);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Fact]
    public void OnTimerFired_TimerForUnknownCast_IsIgnoredStale()
    {
        SkillCastTestHarness harness = new();
        harness.FakeClock.SetTime(2, 20);
        SkillCastTimerPayload payload = new(SkillCastTestIds.Id(777), 1, CastState.Windup);
        TimerRecord timer = new(
            new TimerId(SkillCastTestIds.Id(778)),
            SkillCastTestIds.Object(1),
            SkillCastSchemas.TimerKind,
            SkillCastTestIds.GameDomain,
            10,
            null,
            TimerRepeatPolicy.OneShot,
            TimerCatchUpPolicy.CatchUp,
            SkillCastSchemas.TimerPayloadSchema,
            SkillCastSchemas.TimerPayloadSchemaVersion,
            SkillCastTimerPayloadCodec.Encode(payload),
            false,
            0);

        Result<SkillCastTimerOutcome> result = harness.Machine.OnTimerFired(timer);

        Assert.True(result.IsSuccess, result.Error.Message);
        Assert.Equal(SkillCastTimerOutcome.IgnoredStale, result.Value);
        Assert.Empty(harness.DrainEvents());
        Assert.Empty(harness.Machine.ExportSnapshot().Casts);
    }

    [Fact]
    public void OnTimerFired_NullTimer_ReturnsInvalidArgument()
    {
        SkillCastTestHarness harness = new();

        Result<SkillCastTimerOutcome> result = harness.Machine.OnTimerFired(null!);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.InvalidArgument, result.Error.Code);
    }

    [Fact]
    public void ProcessDueTimers_NullListOrNullEntry_ReturnsInvalidArgument()
    {
        SkillCastTestHarness harness = new();

        Result<SkillCastTimerBatchResult> nullList = harness.Machine.ProcessDueTimers(null!);
        Result<SkillCastTimerBatchResult> nullEntry = harness.Machine.ProcessDueTimers(new TimerRecord[] { null! });

        Assert.Equal(ErrorCode.InvalidArgument, nullList.Error.Code);
        Assert.Equal(ErrorCode.InvalidArgument, nullEntry.Error.Code);
    }

    [Fact]
    public void TimeDomainPaused_TimerServiceSuppressesDeliveryUntilResumed()
    {
        SkillCastTestHarness harness = WindupHarness(out SkillDefinition definition);
        Result<StableId> requested = harness.Machine.RequestCast(SkillCastTestIds.Request(
            definition.Definition,
            SkillCastTestIds.Object(1),
            SkillCastTestIds.Causality(2),
            SkillCastTestIds.Object(3)));
        Assert.True(requested.IsSuccess);
        _ = harness.DrainEvents();
        Assert.True(harness.TimersConcrete.SetDomainPaused(SkillCastTestIds.GameDomain, true).IsSuccess);
        harness.FakeClock.SetTime(5, 25);

        IReadOnlyList<TimerRecord> whilePaused = harness.PopDue(25);
        Result<SkillCastTimerBatchResult> pausedResult = harness.Machine.ProcessDueTimers(whilePaused);

        Assert.Empty(whilePaused);
        Assert.True(pausedResult.IsSuccess);
        Assert.Equal(0, pausedResult.Value.ProcessedCount);
        Assert.Equal(CastState.Windup, harness.Machine.GetCast(requested.Value).Value.State);
        Assert.Empty(harness.DrainEvents());
        Assert.Empty(harness.Reservations.CommitCalls);

        Assert.True(harness.TimersConcrete.SetDomainPaused(SkillCastTestIds.GameDomain, false).IsSuccess);
        Result<SkillCastTimerBatchResult> resumedResult = harness.FireDue(nowUnits: 25, tick: 6);

        Assert.True(resumedResult.IsSuccess, resumedResult.Error.Message);
        Assert.Equal(1, resumedResult.Value.TransitionedCount);
        CastInstance completed = harness.Machine.GetCast(requested.Value).Value;
        Assert.Equal(CastState.Completed, completed.State);
        Assert.Equal(6, completed.StateSinceTick);
    }

    [Fact]
    public void TimeDomainFreeze_PausedDomainDoesNotAccumulateUnitsOrDeliverTimer()
    {
        TimeDomainId domain = SkillCastTestIds.GameDomain;
        TimeDomainService time = new(
            new SimulationTick(0),
            new[] { SkillCastTestIds.InitialDomainState(domain, new RationalRate(1, 1)) });
        SkillCastTestHarness harness = new(new TimeServiceClock(time, domain));
        SkillDefinition definition = harness.AddDefinition(SkillCastTestIds.Definition(
            SkillCastTestIds.DefinitionRef(),
            windup: 10,
            costs: new[] { ("mana", 1L) }));
        harness.Reservations.SetAvailable("mana", 5);
        Result<StableId> requested = harness.Machine.RequestCast(SkillCastTestIds.Request(
            definition.Definition,
            SkillCastTestIds.Object(1),
            SkillCastTestIds.Causality(2),
            SkillCastTestIds.Object(3)));
        Assert.True(requested.IsSuccess);
        _ = harness.DrainEvents();
        Assert.True(time.SetPaused(domain, true).IsSuccess);

        Assert.True(time.AdvanceTo(new SimulationTick(20)).IsSuccess);
        TimeDomainState pausedState = time.GetDomain(domain).Value;
        IReadOnlyList<TimerRecord> due = harness.TimersConcrete.PopDue(domain, pausedState.ElapsedUnits, 10);

        Assert.Equal(0, pausedState.ElapsedUnits);
        Assert.Empty(due);
        Assert.Equal(CastState.Windup, harness.Machine.GetCast(requested.Value).Value.State);
        Assert.True(time.SetPaused(domain, false).IsSuccess);
        Assert.True(time.AdvanceTo(new SimulationTick(31)).IsSuccess);
        TimeDomainState resumedState = time.GetDomain(domain).Value;
        Assert.Equal(11, resumedState.ElapsedUnits);
        TimerRecord fired = harness.TimersConcrete.PopDue(domain, resumedState.ElapsedUnits, 10).Single();
        Result<SkillCastTimerOutcome> outcome = harness.Machine.OnTimerFired(fired);
        Assert.True(outcome.IsSuccess, outcome.Error.Message);
        CastInstance completed = harness.Machine.GetCast(requested.Value).Value;
        Assert.Equal(CastState.Completed, completed.State);
        Assert.Equal(31, completed.StateSinceTick);
    }

    [Fact]
    public void TimeDomainRate_TwoX_AdvancesAtExactAcceleratedUnits()
    {
        TimeDomainId domain = SkillCastTestIds.GameDomain;
        TimeDomainService time = new(
            new SimulationTick(0),
            new[] { SkillCastTestIds.InitialDomainState(domain, new RationalRate(2, 1)) });
        SkillCastTestHarness harness = new(new TimeServiceClock(time, domain));
        SkillDefinition definition = harness.AddDefinition(SkillCastTestIds.Definition(
            SkillCastTestIds.DefinitionRef(),
            windup: 10,
            channeling: 20,
            recovery: 0,
            costs: new[] { ("mana", 1L) }));
        harness.Reservations.SetAvailable("mana", 5);
        Result<StableId> requested = harness.Machine.RequestCast(SkillCastTestIds.Request(
            definition.Definition,
            SkillCastTestIds.Object(1),
            SkillCastTestIds.Causality(2),
            SkillCastTestIds.Object(3)));
        Assert.True(requested.IsSuccess);
        _ = harness.DrainEvents();

        Assert.True(time.AdvanceTo(new SimulationTick(3)).IsSuccess);
        long unitsAtTick3 = time.GetDomain(domain).Value.ElapsedUnits;
        Assert.Equal(6, unitsAtTick3);
        Assert.Empty(harness.TimersConcrete.PopDue(domain, unitsAtTick3, 10));
        Assert.Equal(CastState.Windup, harness.Machine.GetCast(requested.Value).Value.State);

        Assert.True(time.AdvanceTo(new SimulationTick(5)).IsSuccess);
        long unitsAtTick5 = time.GetDomain(domain).Value.ElapsedUnits;
        Assert.Equal(10, unitsAtTick5);
        TimerRecord windupTimer = harness.TimersConcrete.PopDue(domain, unitsAtTick5, 10).Single();
        Assert.Equal(10, windupTimer.DueUnits);
        Assert.True(harness.Machine.OnTimerFired(windupTimer).IsSuccess);
        CastInstance channeling = harness.Machine.GetCast(requested.Value).Value;
        Assert.Equal(CastState.Channeling, channeling.State);
        Assert.Equal(new TimePoint(domain, 30), channeling.CompletionDue);
        Assert.Equal(5, channeling.StateSinceTick);

        Assert.True(time.AdvanceTo(new SimulationTick(10)).IsSuccess);
        long unitsAtTick10 = time.GetDomain(domain).Value.ElapsedUnits;
        Assert.Equal(20, unitsAtTick10);
        Assert.Empty(harness.TimersConcrete.PopDue(domain, unitsAtTick10, 10));

        Assert.True(time.AdvanceTo(new SimulationTick(15)).IsSuccess);
        long unitsAtTick15 = time.GetDomain(domain).Value.ElapsedUnits;
        Assert.Equal(30, unitsAtTick15);
        TimerRecord channelingTimer = harness.TimersConcrete.PopDue(domain, unitsAtTick15, 10).Single();
        Assert.Equal(30, channelingTimer.DueUnits);
        Assert.True(harness.Machine.OnTimerFired(channelingTimer).IsSuccess);
        CastInstance completed = harness.Machine.GetCast(requested.Value).Value;
        Assert.Equal(CastState.Completed, completed.State);
        Assert.Equal(15, completed.StateSinceTick);
    }

    [Fact]
    public void TimerFire_WindupToChanneling_SchedulesNewTimerBinding()
    {
        SkillCastTestHarness harness = WindupHarness(out SkillDefinition definition, windup: 10, channeling: 20);
        Result<StableId> requested = harness.Machine.RequestCast(SkillCastTestIds.Request(
            definition.Definition,
            SkillCastTestIds.Object(1),
            SkillCastTestIds.Causality(2),
            SkillCastTestIds.Object(3)));
        Assert.True(requested.IsSuccess);
        _ = harness.DrainEvents();
        SkillCastTimerSnapshot before = harness.Machine.ExportSnapshot().Timers.Single();

        Result<SkillCastTimerBatchResult> fire = harness.FireDue(nowUnits: 10, tick: 3);

        Assert.True(fire.IsSuccess, fire.Error.Message);
        SkillCastTimerSnapshot after = harness.Machine.ExportSnapshot().Timers.Single();
        Assert.NotEqual(before.TimerId, after.TimerId);
        Assert.Equal(CastState.Channeling, after.ExpectedState);
        Assert.Equal(2, after.TimerSequence);
        Assert.Equal(new TimePoint(SkillCastTestIds.GameDomain, 30), after.Due);
        Assert.Equal(20, after.RemainingUnits);
        SkillCastTimerPayload payload = SkillCastTimerPayloadCodec.Decode(
            after.Record.Payload,
            after.Record.SchemaVersion).Value;
        Assert.Equal(requested.Value, payload.CastId);
        Assert.Equal(2, payload.TimerSequence);
        Assert.Equal(CastState.Channeling, payload.ExpectedState);
    }

    [Fact]
    public void RequestCast_SameRequestAcrossHarnesses_DerivesSameTimerId()
    {
        SkillCastTestHarness first = WindupHarness(out SkillDefinition firstDefinition);
        SkillCastTestHarness second = WindupHarness(out SkillDefinition secondDefinition);
        CastRequest firstRequest = SkillCastTestIds.Request(
            firstDefinition.Definition,
            SkillCastTestIds.Object(1),
            SkillCastTestIds.Causality(2),
            SkillCastTestIds.Object(3));
        CastRequest secondRequest = SkillCastTestIds.Request(
            secondDefinition.Definition,
            SkillCastTestIds.Object(1),
            SkillCastTestIds.Causality(2),
            SkillCastTestIds.Object(3));
        Assert.True(first.Machine.RequestCast(firstRequest).IsSuccess);
        Assert.True(second.Machine.RequestCast(secondRequest).IsSuccess);

        SkillCastTimerSnapshot firstTimer = first.Machine.ExportSnapshot().Timers.Single();
        SkillCastTimerSnapshot secondTimer = second.Machine.ExportSnapshot().Timers.Single();

        Assert.Equal(firstTimer.TimerId, secondTimer.TimerId);
        Assert.Equal(firstTimer.Record.Payload.ToArray(), secondTimer.Record.Payload.ToArray());
    }
}
