using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Messages;
using Gsr.Abstractions.Results;
using Gsr.Abstractions.Serialization;
using Gsr.Time.Contracts;
using Gsr.Time.Runtime;
using Xunit;

namespace Gsr.Time.UnitTests.Timers;

public sealed class TimerDeliveryPolicyTests
{
    private static readonly TimeDomainId GameDomain = new("gsr.time.game");
    private static readonly TimeDomainId WeatherDomain = new("gsr.time.weather");
    private static readonly TimerKindId KindId = new("gsr.test.timer");
    private static readonly TimerKindId RemoveKindId = new("gsr.test.remove");
    private static readonly TimerKindId TransferKindId = new("gsr.test.transfer");
    private static readonly TimerKindId KeepKindId = new("gsr.test.keep");
    private static readonly SchemaId PayloadSchema = new("gsr.test.timer.payload");
    private static readonly WorldId World = new(7, 8);
    private static readonly ObjectKindId OwnerKind = ObjectKindId.Create("gsr.test.owner").Value;

    [Fact]
    public void PopDue_OneShotBeforeDueAndAfterDue_FiresExactlyOnceAtStoredDue()
    {
        TimerService service = CreateService();
        Assert.True(service.Schedule(CreateRecord(TimerId(1), dueUnits: 10)).IsSuccess);

        IReadOnlyList<TimerRecord> before = service.PopDue(GameDomain, 9, 10);
        IReadOnlyList<TimerRecord> atDue = service.PopDue(GameDomain, 10, 10);
        IReadOnlyList<TimerRecord> after = service.PopDue(GameDomain, 100, 10);

        Assert.Empty(before);
        Assert.Single(atDue);
        Assert.Equal(10, atDue[0].DueUnits);
        Assert.Empty(after);
    }

    [Theory]
    [InlineData(TimerCatchUpPolicy.CatchUp)]
    [InlineData(TimerCatchUpPolicy.Skip)]
    [InlineData(TimerCatchUpPolicy.Coalesce)]
    public void PopDue_OneShotWithAnyCatchUpPolicy_FiresOnceAndRemoves(TimerCatchUpPolicy catchUp)
    {
        TimerService service = CreateService();
        Assert.True(service.Schedule(CreateRecord(
            TimerId(1),
            dueUnits: 5,
            catchUp: catchUp)).IsSuccess);

        IReadOnlyList<TimerRecord> due = service.PopDue(GameDomain, 50, 10);

        Assert.Single(due);
        Assert.Equal(5, due[0].DueUnits);
        Assert.Empty(service.PopDue(GameDomain, 50, 10));
    }

    [Fact]
    public void PopDue_FixedRateAtExactDue_FiresOnceAndSchedulesNextCadence()
    {
        TimerService service = CreateService();
        Assert.True(service.Schedule(CreateRecord(
            TimerId(1),
            dueUnits: 10,
            repeat: TimerRepeatPolicy.FixedRate,
            periodUnits: 5,
            catchUp: TimerCatchUpPolicy.CatchUp)).IsSuccess);

        IReadOnlyList<TimerRecord> first = service.PopDue(GameDomain, 10, 10);
        IReadOnlyList<TimerRecord> early = service.PopDue(GameDomain, 14, 10);
        IReadOnlyList<TimerRecord> second = service.PopDue(GameDomain, 15, 10);

        Assert.Single(first);
        Assert.Equal(10, first[0].DueUnits);
        Assert.Empty(early);
        Assert.Single(second);
        Assert.Equal(15, second[0].DueUnits);
    }

    [Fact]
    public void PopDue_FixedRateCatchUpIrregularCalls_PreservesOriginalCadenceWithoutDrift()
    {
        TimerService service = CreateService();
        Assert.True(service.Schedule(CreateRecord(
            TimerId(1),
            dueUnits: 0,
            repeat: TimerRepeatPolicy.FixedRate,
            periodUnits: 5,
            catchUp: TimerCatchUpPolicy.CatchUp)).IsSuccess);

        IReadOnlyList<TimerRecord> first = service.PopDue(GameDomain, 0, 10);
        IReadOnlyList<TimerRecord> lateBySeven = service.PopDue(GameDomain, 7, 10);
        IReadOnlyList<TimerRecord> noDueAtEight = service.PopDue(GameDomain, 8, 10);
        IReadOnlyList<TimerRecord> jumpToTwentyTwo = service.PopDue(GameDomain, 22, 10);
        IReadOnlyList<TimerRecord> repeatedAtTwentyTwo = service.PopDue(GameDomain, 22, 10);
        IReadOnlyList<TimerRecord> atTwentyFive = service.PopDue(GameDomain, 25, 10);

        Assert.Equal(new[] { 0L }, first.Select(record => record.DueUnits).ToArray());
        Assert.Equal(new[] { 5L }, lateBySeven.Select(record => record.DueUnits).ToArray());
        Assert.Empty(noDueAtEight);
        Assert.Equal(new[] { 10L, 15L, 20L }, jumpToTwentyTwo.Select(record => record.DueUnits).ToArray());
        Assert.Empty(repeatedAtTwentyTwo);
        Assert.Equal(new[] { 25L }, atTwentyFive.Select(record => record.DueUnits).ToArray());
    }

    [Fact]
    public void PopDue_FixedRateCatchUpTimeJump_EmitsEveryMissedOccurrence()
    {
        TimerService service = CreateService();
        Assert.True(service.Schedule(CreateRecord(
            TimerId(1),
            dueUnits: 0,
            repeat: TimerRepeatPolicy.FixedRate,
            periodUnits: 5,
            catchUp: TimerCatchUpPolicy.CatchUp)).IsSuccess);

        IReadOnlyList<TimerRecord> due = service.PopDue(GameDomain, 12, 10);
        IReadOnlyList<TimerRecord> repeatCall = service.PopDue(GameDomain, 12, 10);
        IReadOnlyList<TimerRecord> nextCadence = service.PopDue(GameDomain, 15, 10);

        Assert.Equal(new[] { 0L, 5L, 10L }, due.Select(record => record.DueUnits).ToArray());
        Assert.Empty(repeatCall);
        Assert.Equal(new[] { 15L }, nextCadence.Select(record => record.DueUnits).ToArray());
    }

    [Fact]
    public void PopDue_FixedRateCatchUpMaxCount_LeavesRemainingBacklogWithoutDuplicates()
    {
        TimerService service = CreateService();
        Assert.True(service.Schedule(CreateRecord(
            TimerId(1),
            dueUnits: 0,
            repeat: TimerRepeatPolicy.FixedRate,
            periodUnits: 5,
            catchUp: TimerCatchUpPolicy.CatchUp)).IsSuccess);

        IReadOnlyList<TimerRecord> firstBatch = service.PopDue(GameDomain, 12, 2);
        IReadOnlyList<TimerRecord> secondBatch = service.PopDue(GameDomain, 12, 2);
        IReadOnlyList<TimerRecord> exhausted = service.PopDue(GameDomain, 12, 10);
        IReadOnlyList<TimerRecord> nextCadence = service.PopDue(GameDomain, 15, 10);

        Assert.Equal(new[] { 0L, 5L }, firstBatch.Select(record => record.DueUnits).ToArray());
        Assert.Equal(new[] { 10L }, secondBatch.Select(record => record.DueUnits).ToArray());
        Assert.Empty(exhausted);
        Assert.Equal(new[] { 15L }, nextCadence.Select(record => record.DueUnits).ToArray());
    }

    [Fact]
    public void PopDue_FixedRateCatchUpInterleavesWithOtherTimersByDueUnits()
    {
        TimerService service = CreateService();
        Assert.True(service.Schedule(CreateRecord(
            TimerId(1),
            dueUnits: 0,
            repeat: TimerRepeatPolicy.FixedRate,
            periodUnits: 5,
            catchUp: TimerCatchUpPolicy.CatchUp)).IsSuccess);
        Assert.True(service.Schedule(CreateRecord(TimerId(2), dueUnits: 3)).IsSuccess);

        IReadOnlyList<TimerRecord> due = service.PopDue(GameDomain, 12, 10);

        Assert.Equal(
            new[] { TimerId(1), TimerId(2), TimerId(1), TimerId(1) },
            due.Select(record => record.Id).ToArray());
        Assert.Equal(new[] { 0L, 3L, 5L, 10L }, due.Select(record => record.DueUnits).ToArray());
    }

    [Fact]
    public void PopDue_FixedRateCoalesceTimeJump_EmitsOneAtStoredDueAndSchedulesNextCadence()
    {
        TimerService service = CreateService();
        Assert.True(service.Schedule(CreateRecord(
            TimerId(1),
            dueUnits: 0,
            repeat: TimerRepeatPolicy.FixedRate,
            periodUnits: 5,
            catchUp: TimerCatchUpPolicy.Coalesce)).IsSuccess);

        IReadOnlyList<TimerRecord> coalesced = service.PopDue(GameDomain, 12, 10);
        IReadOnlyList<TimerRecord> repeated = service.PopDue(GameDomain, 12, 10);
        IReadOnlyList<TimerRecord> nextCadence = service.PopDue(GameDomain, 15, 10);

        Assert.Single(coalesced);
        Assert.Equal(0, coalesced[0].DueUnits);
        Assert.Empty(repeated);
        Assert.Single(nextCadence);
        Assert.Equal(15, nextCadence[0].DueUnits);
    }

    [Fact]
    public void PopDue_FixedRateCoalesceAtExactDue_FiresOnce()
    {
        TimerService service = CreateService();
        Assert.True(service.Schedule(CreateRecord(
            TimerId(1),
            dueUnits: 0,
            repeat: TimerRepeatPolicy.FixedRate,
            periodUnits: 5,
            catchUp: TimerCatchUpPolicy.Coalesce)).IsSuccess);

        IReadOnlyList<TimerRecord> due = service.PopDue(GameDomain, 0, 10);

        Assert.Single(due);
        Assert.Equal(0, due[0].DueUnits);
        Assert.Empty(service.PopDue(GameDomain, 4, 10));
        Assert.Single(service.PopDue(GameDomain, 5, 10));
    }

    [Fact]
    public void PopDue_FixedRateSkipTimeJump_DropsOverdueOccurrencesAndReschedulesToNextCadence()
    {
        TimerService service = CreateService();
        Assert.True(service.Schedule(CreateRecord(
            TimerId(1),
            dueUnits: 0,
            repeat: TimerRepeatPolicy.FixedRate,
            periodUnits: 5,
            catchUp: TimerCatchUpPolicy.Skip)).IsSuccess);

        IReadOnlyList<TimerRecord> skipped = service.PopDue(GameDomain, 12, 10);
        IReadOnlyList<TimerRecord> stillBeforeNext = service.PopDue(GameDomain, 14, 10);
        IReadOnlyList<TimerRecord> nextCadence = service.PopDue(GameDomain, 15, 10);

        Assert.Empty(skipped);
        Assert.Empty(stillBeforeNext);
        Assert.Single(nextCadence);
        Assert.Equal(15, nextCadence[0].DueUnits);
    }

    [Fact]
    public void PopDue_FixedRateSkipAtExactDue_FiresOnce()
    {
        TimerService service = CreateService();
        Assert.True(service.Schedule(CreateRecord(
            TimerId(1),
            dueUnits: 0,
            repeat: TimerRepeatPolicy.FixedRate,
            periodUnits: 5,
            catchUp: TimerCatchUpPolicy.Skip)).IsSuccess);

        IReadOnlyList<TimerRecord> first = service.PopDue(GameDomain, 0, 10);
        IReadOnlyList<TimerRecord> second = service.PopDue(GameDomain, 5, 10);

        Assert.Single(first);
        Assert.Equal(0, first[0].DueUnits);
        Assert.Single(second);
        Assert.Equal(5, second[0].DueUnits);
    }

    [Fact]
    public void PopDue_FixedRateSkipAtLaterCadence_SkipsOverdueOccurrences()
    {
        TimerService service = CreateService();
        Assert.True(service.Schedule(CreateRecord(
            TimerId(1),
            dueUnits: 0,
            repeat: TimerRepeatPolicy.FixedRate,
            periodUnits: 5,
            catchUp: TimerCatchUpPolicy.Skip)).IsSuccess);

        IReadOnlyList<TimerRecord> atLaterCadence = service.PopDue(GameDomain, 10, 10);
        IReadOnlyList<TimerRecord> nextCadence = service.PopDue(GameDomain, 15, 10);

        Assert.Empty(atLaterCadence);
        Assert.Single(nextCadence);
        Assert.Equal(15, nextCadence[0].DueUnits);
    }

    [Fact]
    public void PopDue_FixedRateSkipDoesNotConsumeMaxCount()
    {
        TimerService service = CreateService();
        Assert.True(service.Schedule(CreateRecord(
            TimerId(1),
            dueUnits: 0,
            repeat: TimerRepeatPolicy.FixedRate,
            periodUnits: 5,
            catchUp: TimerCatchUpPolicy.Skip)).IsSuccess);
        Assert.True(service.Schedule(CreateRecord(TimerId(2), dueUnits: 3)).IsSuccess);

        IReadOnlyList<TimerRecord> firstBatch = service.PopDue(GameDomain, 12, 1);
        IReadOnlyList<TimerRecord> secondBatch = service.PopDue(GameDomain, 15, 1);

        Assert.Single(firstBatch);
        Assert.Equal(TimerId(2), firstBatch[0].Id);
        Assert.Single(secondBatch);
        Assert.Equal(TimerId(1), secondBatch[0].Id);
        Assert.Equal(15, secondBatch[0].DueUnits);
    }

    [Fact]
    public void PopDue_FixedDelayAtExactDue_SchedulesNextFromDue()
    {
        TimerService service = CreateService();
        Assert.True(service.Schedule(CreateRecord(
            TimerId(1),
            dueUnits: 10,
            repeat: TimerRepeatPolicy.FixedDelay,
            periodUnits: 7)).IsSuccess);

        IReadOnlyList<TimerRecord> first = service.PopDue(GameDomain, 10, 10);
        IReadOnlyList<TimerRecord> early = service.PopDue(GameDomain, 16, 10);
        IReadOnlyList<TimerRecord> second = service.PopDue(GameDomain, 17, 10);

        Assert.Single(first);
        Assert.Equal(10, first[0].DueUnits);
        Assert.Empty(early);
        Assert.Single(second);
        Assert.Equal(17, second[0].DueUnits);
    }

    [Fact]
    public void PopDue_FixedDelayLateDelivery_SchedulesNextFromDeliveryNow()
    {
        TimerService service = CreateService();
        Assert.True(service.Schedule(CreateRecord(
            TimerId(1),
            dueUnits: 10,
            repeat: TimerRepeatPolicy.FixedDelay,
            periodUnits: 7)).IsSuccess);

        IReadOnlyList<TimerRecord> late = service.PopDue(GameDomain, 25, 10);
        IReadOnlyList<TimerRecord> beforeNext = service.PopDue(GameDomain, 31, 10);
        IReadOnlyList<TimerRecord> next = service.PopDue(GameDomain, 32, 10);

        Assert.Single(late);
        Assert.Equal(10, late[0].DueUnits);
        Assert.Empty(beforeNext);
        Assert.Single(next);
        Assert.Equal(32, next[0].DueUnits);
    }

    [Theory]
    [InlineData(TimerCatchUpPolicy.CatchUp)]
    [InlineData(TimerCatchUpPolicy.Skip)]
    [InlineData(TimerCatchUpPolicy.Coalesce)]
    public void PopDue_FixedDelayWithAnyCatchUpPolicy_FiresOnceAndIgnoresBacklog(
        TimerCatchUpPolicy catchUp)
    {
        TimerService service = CreateService();
        Assert.True(service.Schedule(CreateRecord(
            TimerId(1),
            dueUnits: 10,
            repeat: TimerRepeatPolicy.FixedDelay,
            periodUnits: 7,
            catchUp: catchUp)).IsSuccess);

        IReadOnlyList<TimerRecord> late = service.PopDue(GameDomain, 25, 10);
        IReadOnlyList<TimerRecord> next = service.PopDue(GameDomain, 32, 10);

        Assert.Single(late);
        Assert.Equal(10, late[0].DueUnits);
        Assert.Single(next);
        Assert.Equal(32, next[0].DueUnits);
    }

    [Fact]
    public void PopDue_FixedDelayAtLongMax_TerminatesAfterLastRepresentableFiring()
    {
        TimerService service = CreateService();
        Assert.True(service.Schedule(CreateRecord(
            TimerId(1),
            dueUnits: long.MaxValue,
            repeat: TimerRepeatPolicy.FixedDelay,
            periodUnits: 1)).IsSuccess);

        IReadOnlyList<TimerRecord> first = service.PopDue(GameDomain, long.MaxValue, 10);
        IReadOnlyList<TimerRecord> second = service.PopDue(GameDomain, long.MaxValue, 10);

        Assert.Single(first);
        Assert.Equal(long.MaxValue, first[0].DueUnits);
        Assert.Empty(second);
    }

    [Fact]
    public void PopDue_FixedRateCatchUpNearLongMax_TerminatesWhenNextDueOverflows()
    {
        TimerService service = CreateService();
        Assert.True(service.Schedule(CreateRecord(
            TimerId(1),
            dueUnits: long.MaxValue - 1,
            repeat: TimerRepeatPolicy.FixedRate,
            periodUnits: 5,
            catchUp: TimerCatchUpPolicy.CatchUp)).IsSuccess);

        IReadOnlyList<TimerRecord> first = service.PopDue(GameDomain, long.MaxValue, 10);
        IReadOnlyList<TimerRecord> second = service.PopDue(GameDomain, long.MaxValue, 10);

        Assert.Single(first);
        Assert.Equal(long.MaxValue - 1, first[0].DueUnits);
        Assert.Empty(second);
    }

    [Fact]
    public void PopDue_WorldTimerWithNullOwner_Fires()
    {
        TimerService service = CreateService();
        Assert.True(service.Schedule(CreateRecord(
            TimerId(1),
            dueUnits: 5,
            owner: null,
            pauseWithOwner: false)).IsSuccess);

        IReadOnlyList<TimerRecord> due = service.PopDue(GameDomain, 5, 10);

        Assert.Single(due);
        Assert.Null(due[0].Owner);
    }

    [Fact]
    public void SetOwnerPaused_PauseWithOwnerTrue_WithholdsTimerUntilResumed()
    {
        TimerService service = CreateService();
        ObjectRef owner = Owner();
        Assert.True(service.Schedule(CreateRecord(
            TimerId(1),
            dueUnits: 5,
            owner: owner,
            pauseWithOwner: true)).IsSuccess);
        Assert.True(service.SetOwnerPaused(owner, true).IsSuccess);

        IReadOnlyList<TimerRecord> whilePaused = service.PopDue(GameDomain, 10, 10);
        Assert.True(service.SetOwnerPaused(owner, false).IsSuccess);
        IReadOnlyList<TimerRecord> afterResume = service.PopDue(GameDomain, 10, 10);

        Assert.Empty(whilePaused);
        Assert.Single(afterResume);
        Assert.Equal(5, afterResume[0].DueUnits);
    }

    [Fact]
    public void SetOwnerPaused_PauseWithOwnerFalse_StillFires()
    {
        TimerService service = CreateService();
        ObjectRef owner = Owner();
        Assert.True(service.Schedule(CreateRecord(
            TimerId(1),
            dueUnits: 5,
            owner: owner,
            pauseWithOwner: false)).IsSuccess);
        Assert.True(service.SetOwnerPaused(owner, true).IsSuccess);

        IReadOnlyList<TimerRecord> due = service.PopDue(GameDomain, 10, 10);

        Assert.Single(due);
        Assert.Equal(TimerId(1), due[0].Id);
    }

    [Fact]
    public void SetOwnerPaused_WithheldTimer_DoesNotBlockOtherDueTimers()
    {
        TimerService service = CreateService();
        ObjectRef owner = Owner();
        Assert.True(service.Schedule(CreateRecord(
            TimerId(1),
            dueUnits: 5,
            owner: owner,
            pauseWithOwner: true)).IsSuccess);
        Assert.True(service.Schedule(CreateRecord(TimerId(2), dueUnits: 6)).IsSuccess);
        Assert.True(service.SetOwnerPaused(owner, true).IsSuccess);

        IReadOnlyList<TimerRecord> due = service.PopDue(GameDomain, 10, 10);
        Assert.True(service.SetOwnerPaused(owner, false).IsSuccess);
        IReadOnlyList<TimerRecord> resumed = service.PopDue(GameDomain, 10, 10);

        Assert.Single(due);
        Assert.Equal(TimerId(2), due[0].Id);
        Assert.Single(resumed);
        Assert.Equal(TimerId(1), resumed[0].Id);
    }

    [Fact]
    public void SetOwnerPaused_DefaultOwner_ReturnsInvalidArgument()
    {
        TimerService service = CreateService();

        Result<Unit> result = service.SetOwnerPaused(default, true);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.InvalidArgument, result.Error.Code);
    }

    [Fact]
    public void SetDomainPaused_PausedDomain_ReturnsEmptyWithoutConsumingThenResumes()
    {
        TimerService service = CreateService();
        Assert.True(service.Schedule(CreateRecord(TimerId(1), dueUnits: 5)).IsSuccess);
        Assert.True(service.SetDomainPaused(GameDomain, true).IsSuccess);

        IReadOnlyList<TimerRecord> paused = service.PopDue(GameDomain, 100, 10);
        Assert.True(service.SetDomainPaused(GameDomain, false).IsSuccess);
        IReadOnlyList<TimerRecord> resumed = service.PopDue(GameDomain, 5, 10);
        IReadOnlyList<TimerRecord> repeated = service.PopDue(GameDomain, 5, 10);

        Assert.Empty(paused);
        Assert.Single(resumed);
        Assert.Equal(TimerId(1), resumed[0].Id);
        Assert.Empty(repeated);
    }

    [Fact]
    public void SetDomainPaused_OtherDomain_StillDelivers()
    {
        TimerService service = CreateService();
        Assert.True(service.Schedule(CreateRecord(TimerId(1), dueUnits: 5)).IsSuccess);
        Assert.True(service.Schedule(CreateRecord(
            TimerId(2),
            dueUnits: 5,
            domain: WeatherDomain)).IsSuccess);
        Assert.True(service.SetDomainPaused(GameDomain, true).IsSuccess);

        IReadOnlyList<TimerRecord> weatherDue = service.PopDue(WeatherDomain, 10, 10);
        IReadOnlyList<TimerRecord> gameDue = service.PopDue(GameDomain, 10, 10);
        Assert.True(service.SetDomainPaused(GameDomain, false).IsSuccess);
        IReadOnlyList<TimerRecord> gameResumed = service.PopDue(GameDomain, 10, 10);

        Assert.Single(weatherDue);
        Assert.Equal(TimerId(2), weatherDue[0].Id);
        Assert.Empty(gameDue);
        Assert.Single(gameResumed);
        Assert.Equal(TimerId(1), gameResumed[0].Id);
    }

    [Fact]
    public void SetDomainPaused_DefaultDomain_ReturnsInvalidArgument()
    {
        TimerService service = CreateService();

        Result<Unit> result = service.SetDomainPaused(default, true);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.InvalidArgument, result.Error.Code);
    }

    [Fact]
    public void PopDue_TimeDomainFreezePaused_DoesNotDeliverTimerEarly()
    {
        TimeDomainState initialState = new(
            GameDomain,
            ElapsedUnits: 0,
            Remainder: 0,
            new RationalRate(1, 1),
            IsPaused: false,
            TimeDomainPausePolicy.Freeze,
            LastAdvancedTick: 0);
        TimeDomainService time = new(new SimulationTick(0), new[] { initialState });
        TimerService timers = CreateService();
        Assert.True(timers.Schedule(CreateRecord(TimerId(1), dueUnits: 5)).IsSuccess);

        Assert.True(time.AdvanceTo(new SimulationTick(2)).IsSuccess);
        TimeDomainState beforePause = time.GetDomain(GameDomain).Value;
        IReadOnlyList<TimerRecord> early = timers.PopDue(GameDomain, beforePause.ElapsedUnits, 10);

        Assert.True(time.SetPaused(GameDomain, true).IsSuccess);
        Assert.True(timers.SetDomainPaused(GameDomain, true).IsSuccess);
        Assert.True(time.AdvanceTo(new SimulationTick(10)).IsSuccess);
        TimeDomainState frozen = time.GetDomain(GameDomain).Value;
        IReadOnlyList<TimerRecord> whileFrozen = timers.PopDue(GameDomain, frozen.ElapsedUnits, 10);
        IReadOnlyList<TimerRecord> evenWithLargeNow = timers.PopDue(GameDomain, 100, 10);

        Assert.True(time.SetPaused(GameDomain, false).IsSuccess);
        Assert.True(timers.SetDomainPaused(GameDomain, false).IsSuccess);
        Assert.True(time.AdvanceTo(new SimulationTick(13)).IsSuccess);
        TimeDomainState resumed = time.GetDomain(GameDomain).Value;
        IReadOnlyList<TimerRecord> delivered = timers.PopDue(GameDomain, resumed.ElapsedUnits, 10);

        Assert.Empty(early);
        Assert.Equal(2, frozen.ElapsedUnits);
        Assert.Empty(whileFrozen);
        Assert.Empty(evenWithLargeNow);
        Assert.Equal(5, resumed.ElapsedUnits);
        Assert.Single(delivered);
        Assert.Equal(5, delivered[0].DueUnits);
    }

    [Fact]
    public void HandleOwnerMissing_RemovePolicy_RemovesOwnedTimersAndReportsCounts()
    {
        TimerService service = CreateService(new TimerKindDescriptor(RemoveKindId, OwnerMissingPolicy.Remove));
        ObjectRef owner = Owner();
        Assert.True(service.Schedule(CreateRecord(TimerId(1), dueUnits: 5, owner: owner, kind: RemoveKindId)).IsSuccess);
        Assert.True(service.Schedule(CreateRecord(
            TimerId(2),
            dueUnits: 6,
            owner: owner,
            kind: RemoveKindId,
            repeat: TimerRepeatPolicy.FixedRate,
            periodUnits: 4)).IsSuccess);
        Assert.True(service.Schedule(CreateRecord(TimerId(3), dueUnits: 7, kind: RemoveKindId)).IsSuccess);

        Result<OwnerMissingReport> result = service.HandleOwnerMissing(owner);
        Result<OwnerMissingReport> repeated = service.HandleOwnerMissing(owner);
        IReadOnlyList<TimerRecord> due = service.PopDue(GameDomain, 100, 10);

        Assert.True(result.IsSuccess);
        Assert.Equal(2, result.Value.RemovedCount);
        Assert.Equal(0, result.Value.TransferredCount);
        Assert.Equal(0, result.Value.KeptCount);
        Assert.Equal(2, result.Value.TotalCount);
        Assert.Equal(0, repeated.Value.TotalCount);
        Assert.Single(due);
        Assert.Equal(TimerId(3), due[0].Id);
    }

    [Fact]
    public void HandleOwnerMissing_TransferToWorldPolicy_ClearsOwnerAndPauseWithOwner()
    {
        TimerService service = CreateService(
            new TimerKindDescriptor(TransferKindId, OwnerMissingPolicy.TransferToWorld));
        ObjectRef owner = Owner();
        Assert.True(service.Schedule(CreateRecord(
            TimerId(1),
            dueUnits: 5,
            owner: owner,
            pauseWithOwner: true,
            kind: TransferKindId,
            sequence: 3,
            payload: [4, 5])).IsSuccess);

        Result<OwnerMissingReport> result = service.HandleOwnerMissing(owner);
        IReadOnlyList<TimerRecord> due = service.PopDue(GameDomain, 10, 10);

        Assert.True(result.IsSuccess);
        Assert.Equal(1, result.Value.TransferredCount);
        Assert.Single(due);
        Assert.Null(due[0].Owner);
        Assert.False(due[0].PauseWithOwner);
        Assert.Equal(5, due[0].DueUnits);
        Assert.Equal(3, due[0].Sequence);
        Assert.Equal(new byte[] { 4, 5 }, due[0].Payload.ToArray());
    }

    [Fact]
    public void HandleOwnerMissing_KeepPolicy_RetainsOwnedTimer()
    {
        TimerService service = CreateService(new TimerKindDescriptor(KeepKindId, OwnerMissingPolicy.Keep));
        ObjectRef owner = Owner();
        Assert.True(service.Schedule(CreateRecord(
            TimerId(1),
            dueUnits: 5,
            owner: owner,
            kind: KeepKindId)).IsSuccess);

        Result<OwnerMissingReport> result = service.HandleOwnerMissing(owner);
        IReadOnlyList<TimerRecord> due = service.PopDue(GameDomain, 10, 10);

        Assert.True(result.IsSuccess);
        Assert.Equal(1, result.Value.KeptCount);
        Assert.Equal(0, result.Value.RemovedCount);
        Assert.Equal(0, result.Value.TransferredCount);
        Assert.Single(due);
        Assert.Equal(owner, due[0].Owner);
    }

    [Fact]
    public void HandleOwnerMissing_MixedKinds_AppliesEachPolicyAndIgnoresWorldTimers()
    {
        TimerService service = CreateService(
            new TimerKindDescriptor(RemoveKindId, OwnerMissingPolicy.Remove),
            new TimerKindDescriptor(TransferKindId, OwnerMissingPolicy.TransferToWorld),
            new TimerKindDescriptor(KeepKindId, OwnerMissingPolicy.Keep));
        ObjectRef owner = Owner();
        Assert.True(service.Schedule(CreateRecord(TimerId(1), dueUnits: 5, owner: owner, kind: RemoveKindId)).IsSuccess);
        Assert.True(service.Schedule(CreateRecord(TimerId(2), dueUnits: 5, owner: owner, kind: TransferKindId)).IsSuccess);
        Assert.True(service.Schedule(CreateRecord(TimerId(3), dueUnits: 5, owner: owner, kind: KeepKindId)).IsSuccess);
        Assert.True(service.Schedule(CreateRecord(TimerId(4), dueUnits: 5, owner: null, kind: KeepKindId)).IsSuccess);

        Result<OwnerMissingReport> result = service.HandleOwnerMissing(owner);
        IReadOnlyList<TimerRecord> due = service.PopDue(GameDomain, 10, 10);

        Assert.Equal(1, result.Value.RemovedCount);
        Assert.Equal(1, result.Value.TransferredCount);
        Assert.Equal(1, result.Value.KeptCount);
        Assert.Equal(3, due.Count);
        Assert.Equal(new[] { TimerId(2), TimerId(3), TimerId(4) }, due.Select(record => record.Id).ToArray());
        Assert.Null(due[0].Owner);
        Assert.Equal(owner, due[1].Owner);
        Assert.Null(due[2].Owner);
    }

    [Fact]
    public void HandleOwnerMissing_ClearsPausedOwnerState()
    {
        TimerService service = CreateService(new TimerKindDescriptor(KeepKindId, OwnerMissingPolicy.Keep));
        ObjectRef owner = Owner();
        Assert.True(service.Schedule(CreateRecord(
            TimerId(1),
            dueUnits: 5,
            owner: owner,
            pauseWithOwner: true,
            kind: KeepKindId)).IsSuccess);
        Assert.True(service.SetOwnerPaused(owner, true).IsSuccess);

        Result<OwnerMissingReport> result = service.HandleOwnerMissing(owner);
        IReadOnlyList<TimerRecord> due = service.PopDue(GameDomain, 10, 10);

        Assert.True(result.IsSuccess);
        Assert.Equal(1, result.Value.KeptCount);
        Assert.Single(due);
        Assert.Equal(TimerId(1), due[0].Id);
    }

    [Fact]
    public void HandleOwnerMissing_UnknownOwner_ReturnsZeroReport()
    {
        TimerService service = CreateService();

        Result<OwnerMissingReport> result = service.HandleOwnerMissing(Owner(42));

        Assert.True(result.IsSuccess);
        Assert.Equal(0, result.Value.TotalCount);
    }

    [Fact]
    public void HandleOwnerMissing_DefaultOwner_ReturnsInvalidArgument()
    {
        TimerService service = CreateService();

        Result<OwnerMissingReport> result = service.HandleOwnerMissing(default);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.InvalidArgument, result.Error.Code);
    }

    private static TimerService CreateService(params TimerKindDescriptor[] descriptors)
    {
        TimerService service = new();
        if (descriptors.Length == 0)
        {
            Assert.True(service.RegisterTimerKind(
                new TimerKindDescriptor(KindId, OwnerMissingPolicy.Remove)).IsSuccess);
            return service;
        }

        foreach (TimerKindDescriptor descriptor in descriptors)
        {
            Assert.True(service.RegisterTimerKind(descriptor).IsSuccess);
        }

        return service;
    }

    private static TimerId TimerId(ulong low) => new(new StableId(1, low));

    private static ObjectRef Owner(ulong low = 1) =>
        ObjectRef.Create(World, OwnerKind, new StableId(2, low)).Value;

    private static TimerRecord CreateRecord(
        TimerId id,
        long dueUnits = 10,
        TimerRepeatPolicy repeat = TimerRepeatPolicy.OneShot,
        long? periodUnits = null,
        TimeDomainId? domain = null,
        ObjectRef? owner = null,
        bool pauseWithOwner = false,
        TimerCatchUpPolicy catchUp = TimerCatchUpPolicy.CatchUp,
        TimerKindId? kind = null,
        SchemaId? schema = null,
        int schemaVersion = 1,
        int sequence = 0,
        byte[]? payload = null)
    {
        return new TimerRecord(
            id,
            owner,
            kind ?? KindId,
            domain ?? GameDomain,
            dueUnits,
            periodUnits,
            repeat,
            catchUp,
            schema ?? PayloadSchema,
            schemaVersion,
            payload is null ? ReadOnlyMemory<byte>.Empty : new ReadOnlyMemory<byte>(payload),
            pauseWithOwner,
            sequence);
    }
}
