using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Messages;
using Gsr.Abstractions.Results;
using Gsr.Domains.CalendarWeather.Contracts;
using Gsr.Domains.CalendarWeather.Runtime;
using Gsr.Time.Contracts;
using Gsr.Time.Runtime;
using Xunit;

namespace Gsr.CalendarWeather.UnitTests;

public sealed class CalendarBoundaryTimerTests
{
    private static readonly CalendarId CalendarA = new("cal.a");

    [Fact]
    public void CreateBoundaryTimerRecord_SameOccurrence_ReturnsStableIdAndVersionedSchema()
    {
        SeasonBoundaryOccurrence occurrence = new(
            CalendarA,
            new SeasonId("summer"),
            1,
            10);

        Result<TimerRecord> first = SeasonBoundaryProcessor.CreateBoundaryTimerRecord(
            CalendarWeatherTestSupport.GameDomain,
            occurrence);
        Result<TimerRecord> second = SeasonBoundaryProcessor.CreateBoundaryTimerRecord(
            CalendarWeatherTestSupport.GameDomain,
            occurrence);

        Assert.True(first.IsSuccess, first.Error.Message);
        Assert.True(second.IsSuccess, second.Error.Message);
        TimerRecord record = first.Value;
        Assert.Equal(record.Id, second.Value.Id);
        Assert.False(record.Id.Value.IsEmpty);
        Assert.Equal(CalendarBoundaryTimerContract.TimerKind, record.TimerKind);
        Assert.Equal(CalendarWeatherTestSupport.GameDomain, record.Domain);
        Assert.Equal(10, record.DueUnits);
        Assert.Null(record.PeriodUnits);
        Assert.Equal(TimerRepeatPolicy.OneShot, record.RepeatPolicy);
        Assert.Equal(TimerCatchUpPolicy.CatchUp, record.CatchUpPolicy);
        Assert.Equal(CalendarBoundaryTimerContract.PayloadSchema, record.Schema);
        Assert.Equal(CalendarBoundaryTimerContract.PayloadSchemaVersion, record.SchemaVersion);
        Assert.False(record.Payload.IsEmpty);
        Assert.Null(record.Owner);
        Assert.False(record.PauseWithOwner);
        Assert.Equal(0, record.Sequence);
        Assert.Equal(record.Payload.ToArray(), second.Value.Payload.ToArray());
    }

    [Fact]
    public void CreateBoundaryTimerRecord_DifferentOrdinals_ReturnsDifferentTimerIds()
    {
        Result<TimerRecord> first = SeasonBoundaryProcessor.CreateBoundaryTimerRecord(
            CalendarWeatherTestSupport.GameDomain,
            new SeasonBoundaryOccurrence(CalendarA, new SeasonId("spring"), 0, 0));
        Result<TimerRecord> second = SeasonBoundaryProcessor.CreateBoundaryTimerRecord(
            CalendarWeatherTestSupport.GameDomain,
            new SeasonBoundaryOccurrence(CalendarA, new SeasonId("summer"), 1, 10));

        Assert.True(first.IsSuccess, first.Error.Message);
        Assert.True(second.IsSuccess, second.Error.Message);
        Assert.NotEqual(first.Value.Id, second.Value.Id);
    }

    [Fact]
    public void CreateBoundaryTimerRecord_NullOccurrence_ReturnsInvalidArgument()
    {
        Result<TimerRecord> result = SeasonBoundaryProcessor.CreateBoundaryTimerRecord(
            CalendarWeatherTestSupport.GameDomain,
            null);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.InvalidArgument, result.Error.Code);
    }

    [Fact]
    public void CreateBoundaryTimerRecord_EmptyDomain_ReturnsInvalidArgument()
    {
        Result<TimerRecord> result = SeasonBoundaryProcessor.CreateBoundaryTimerRecord(
            new TimeDomainId(" "),
            new SeasonBoundaryOccurrence(CalendarA, new SeasonId("spring"), 0, 0));

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.InvalidArgument, result.Error.Code);
    }

    [Fact]
    public void ScheduleNextBoundaryTimer_BeforeFirstAdvance_SchedulesEpochBoundaryTimer()
    {
        CalendarService calendarService = CalendarWeatherTestSupport.CreateService(
            CalendarWeatherTestSupport.TimeService(),
            CalendarWeatherTestSupport.StandardCalendar("cal.a"));
        SeasonBoundaryProcessor processor = new(calendarService);
        TimerService timers = CreateTimerService();

        Result<TimerId> scheduled = processor.ScheduleNextBoundaryTimer(timers, CalendarA);

        Assert.True(scheduled.IsSuccess, scheduled.Error.Message);
        IReadOnlyList<TimerRecord> due = timers.PopDue(CalendarWeatherTestSupport.GameDomain, 0, 10);
        Assert.Single(due);
        Assert.Equal(scheduled.Value, due[0].Id);
        Assert.Equal(0, due[0].DueUnits);
        Assert.Equal(CalendarBoundaryTimerContract.PayloadSchema, due[0].Schema);
        Assert.Equal(CalendarBoundaryTimerContract.PayloadSchemaVersion, due[0].SchemaVersion);
    }

    [Fact]
    public void ProcessDueBoundaryTimer_DueBoundary_EmitsEventAndReschedulesNextBoundary()
    {
        CalendarService calendarService = CalendarWeatherTestSupport.CreateService(
            CalendarWeatherTestSupport.TimeService(),
            CalendarWeatherTestSupport.StandardCalendar("cal.a"));
        SeasonBoundaryProcessor processor = new(calendarService);
        TimerService timers = CreateTimerService();
        Assert.True(processor.AdvanceTo(0).IsSuccess);
        Assert.True(processor.ScheduleNextBoundaryTimer(timers, CalendarA).IsSuccess);
        IReadOnlyList<TimerRecord> due = timers.PopDue(CalendarWeatherTestSupport.GameDomain, 10, 10);
        Assert.Single(due);

        Result<SeasonBoundaryProcessResult> result = processor.ProcessDueBoundaryTimer(
            timers,
            due[0],
            nowGameTime: 10);

        Assert.True(result.IsSuccess, result.Error.Message);
        Assert.Equal(
            [new SeasonStarted(CalendarA, new SeasonId("summer"), 1, 10)],
            result.Value.EventIntents.ToArray());
        Assert.Equal(10, processor.CurrentGameTime);
        IReadOnlyList<TimerRecord> nextDue = timers.PopDue(CalendarWeatherTestSupport.GameDomain, 20, 10);
        Assert.Single(nextDue);
        Assert.Equal(20, nextDue[0].DueUnits);
        Result<TimerRecord> expectedNext = SeasonBoundaryProcessor.CreateBoundaryTimerRecord(
            CalendarWeatherTestSupport.GameDomain,
            new SeasonBoundaryOccurrence(CalendarA, new SeasonId("spring"), 2, 20));
        Assert.True(expectedNext.IsSuccess, expectedNext.Error.Message);
        Assert.Equal(expectedNext.Value.Id, nextDue[0].Id);
    }

    [Fact]
    public void ProcessDueBoundaryTimer_DuplicateRecord_DoesNotEmitDuplicateEvent()
    {
        CalendarService calendarService = CalendarWeatherTestSupport.CreateService(
            CalendarWeatherTestSupport.TimeService(),
            CalendarWeatherTestSupport.StandardCalendar("cal.a"));
        SeasonBoundaryProcessor processor = new(calendarService);
        TimerService timers = CreateTimerService();
        Assert.True(processor.AdvanceTo(0).IsSuccess);
        Assert.True(processor.ScheduleNextBoundaryTimer(timers, CalendarA).IsSuccess);
        IReadOnlyList<TimerRecord> due = timers.PopDue(CalendarWeatherTestSupport.GameDomain, 10, 10);
        Assert.Single(due);
        Assert.True(processor.ProcessDueBoundaryTimer(timers, due[0], 10).IsSuccess);

        Result<SeasonBoundaryProcessResult> duplicate = processor.ProcessDueBoundaryTimer(
            timers,
            due[0],
            nowGameTime: 10);

        Assert.True(duplicate.IsSuccess, duplicate.Error.Message);
        Assert.Empty(duplicate.Value.EventIntents);
        Assert.Empty(duplicate.Value.Boundaries);
        Assert.Equal(10, processor.CurrentGameTime);
        Assert.Single(timers.PopDue(CalendarWeatherTestSupport.GameDomain, 20, 10));
    }

    [Fact]
    public void ProcessDueBoundaryTimer_UnknownTimerKind_ReturnsValidationFailed()
    {
        CalendarService calendarService = CalendarWeatherTestSupport.CreateService(
            CalendarWeatherTestSupport.TimeService(),
            CalendarWeatherTestSupport.StandardCalendar("cal.a"));
        SeasonBoundaryProcessor processor = new(calendarService);
        TimerService timers = CreateTimerService();
        TimerRecord valid = CreateTimerForOrdinal(1);
        TimerRecord tampered = valid with { TimerKind = new TimerKindId("gsr.test.unknown") };

        Result<SeasonBoundaryProcessResult> result = processor.ProcessDueBoundaryTimer(
            timers,
            tampered,
            nowGameTime: 10);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
        Assert.False(processor.Started);
    }

    [Fact]
    public void ProcessDueBoundaryTimer_MismatchedTimerId_ReturnsValidationFailed()
    {
        CalendarService calendarService = CalendarWeatherTestSupport.CreateService(
            CalendarWeatherTestSupport.TimeService(),
            CalendarWeatherTestSupport.StandardCalendar("cal.a"));
        SeasonBoundaryProcessor processor = new(calendarService);
        TimerService timers = CreateTimerService();
        TimerRecord tampered = CreateTimerForOrdinal(1) with
        {
            Id = new TimerId(new StableId(1, 2)),
        };

        Result<SeasonBoundaryProcessResult> result = processor.ProcessDueBoundaryTimer(
            timers,
            tampered,
            nowGameTime: 10);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
        Assert.False(processor.Started);
    }

    [Fact]
    public void ProcessDueBoundaryTimer_WrongTimeDomain_ReturnsValidationFailed()
    {
        CalendarService calendarService = CalendarWeatherTestSupport.CreateService(
            CalendarWeatherTestSupport.TimeService(),
            CalendarWeatherTestSupport.StandardCalendar("cal.a"));
        SeasonBoundaryProcessor processor = new(calendarService);
        TimerService timers = CreateTimerService();
        Result<TimerRecord> wrongDomain = SeasonBoundaryProcessor.CreateBoundaryTimerRecord(
            new TimeDomainId("gsr.time.other"),
            new SeasonBoundaryOccurrence(CalendarA, new SeasonId("summer"), 1, 10));
        Assert.True(wrongDomain.IsSuccess, wrongDomain.Error.Message);

        Result<SeasonBoundaryProcessResult> result = processor.ProcessDueBoundaryTimer(
            timers,
            wrongDomain.Value,
            nowGameTime: 10);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
        Assert.False(processor.Started);
    }

    [Fact]
    public void ProcessDueBoundaryTimer_NotDueYet_ReturnsValidationFailed()
    {
        CalendarService calendarService = CalendarWeatherTestSupport.CreateService(
            CalendarWeatherTestSupport.TimeService(),
            CalendarWeatherTestSupport.StandardCalendar("cal.a"));
        SeasonBoundaryProcessor processor = new(calendarService);
        TimerService timers = CreateTimerService();

        Result<SeasonBoundaryProcessResult> result = processor.ProcessDueBoundaryTimer(
            timers,
            CreateTimerForOrdinal(1),
            nowGameTime: 9);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
        Assert.False(processor.Started);
    }

    [Fact]
    public void ProcessDueBoundaryTimer_TamperedPayload_ReturnsCorruptData()
    {
        CalendarService calendarService = CalendarWeatherTestSupport.CreateService(
            CalendarWeatherTestSupport.TimeService(),
            CalendarWeatherTestSupport.StandardCalendar("cal.a"));
        SeasonBoundaryProcessor processor = new(calendarService);
        TimerService timers = CreateTimerService();
        TimerRecord tampered = CreateTimerForOrdinal(1) with
        {
            Payload = new ReadOnlyMemory<byte>(new byte[] { 1, 2, 3 }),
        };

        Result<SeasonBoundaryProcessResult> result = processor.ProcessDueBoundaryTimer(
            timers,
            tampered,
            nowGameTime: 10);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.CorruptData, result.Error.Code);
        Assert.False(processor.Started);
    }

    [Fact]
    public void ProcessDueBoundaryTimer_SeasonMismatch_ReturnsValidationFailed()
    {
        CalendarService calendarService = CalendarWeatherTestSupport.CreateService(
            CalendarWeatherTestSupport.TimeService(),
            CalendarWeatherTestSupport.StandardCalendar("cal.a"));
        SeasonBoundaryProcessor processor = new(calendarService);
        TimerService timers = CreateTimerService();
        Result<TimerRecord> mismatched = SeasonBoundaryProcessor.CreateBoundaryTimerRecord(
            CalendarWeatherTestSupport.GameDomain,
            new SeasonBoundaryOccurrence(CalendarA, new SeasonId("wrong"), 1, 10));
        Assert.True(mismatched.IsSuccess, mismatched.Error.Message);

        Result<SeasonBoundaryProcessResult> result = processor.ProcessDueBoundaryTimer(
            timers,
            mismatched.Value,
            nowGameTime: 10);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
        Assert.False(processor.Started);
    }

    [Fact]
    public void ScheduleNextBoundaryTimer_UnregisteredTimerKind_ReturnsNotFoundWithoutBinding()
    {
        CalendarService calendarService = CalendarWeatherTestSupport.CreateService(
            CalendarWeatherTestSupport.TimeService(),
            CalendarWeatherTestSupport.StandardCalendar("cal.a"));
        SeasonBoundaryProcessor processor = new(calendarService);
        Assert.True(processor.AdvanceTo(0).IsSuccess);
        TimerService timers = new();

        Result<TimerId> result = processor.ScheduleNextBoundaryTimer(timers, CalendarA);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.NotFound, result.Error.Code);
        Assert.Empty(processor.ExportSnapshot().ScheduledTimers);
    }

    [Fact]
    public void ScheduleNextBoundaryTimer_UnknownCalendar_ReturnsNotFound()
    {
        CalendarService calendarService = CalendarWeatherTestSupport.CreateService(
            CalendarWeatherTestSupport.TimeService(),
            CalendarWeatherTestSupport.StandardCalendar("cal.a"));
        SeasonBoundaryProcessor processor = new(calendarService);
        TimerService timers = CreateTimerService();

        Result<TimerId> result = processor.ScheduleNextBoundaryTimer(timers, new CalendarId("missing"));

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.NotFound, result.Error.Code);
    }

    [Fact]
    public void ProcessDueBoundaryTimer_PausedTimerDomain_DoesNotDeliverOrEmit()
    {
        CalendarService calendarService = CalendarWeatherTestSupport.CreateService(
            CalendarWeatherTestSupport.TimeService(),
            CalendarWeatherTestSupport.StandardCalendar("cal.a"));
        SeasonBoundaryProcessor processor = new(calendarService);
        TimerService timers = CreateTimerService();
        Assert.True(processor.AdvanceTo(0).IsSuccess);
        Assert.True(processor.ScheduleNextBoundaryTimer(timers, CalendarA).IsSuccess);
        Assert.True(timers.SetDomainPaused(CalendarWeatherTestSupport.GameDomain, true).IsSuccess);

        IReadOnlyList<TimerRecord> paused = timers.PopDue(
            CalendarWeatherTestSupport.GameDomain,
            10,
            10);

        Assert.Empty(paused);
        Assert.Equal(0, processor.CurrentGameTime);
        Assert.True(timers.SetDomainPaused(CalendarWeatherTestSupport.GameDomain, false).IsSuccess);
        IReadOnlyList<TimerRecord> resumed = timers.PopDue(
            CalendarWeatherTestSupport.GameDomain,
            10,
            10);
        Assert.Single(resumed);
        Assert.Equal(10, resumed[0].DueUnits);
    }

    [Fact]
    public void RestoreSnapshot_NextBoundaryRebuilt_SchedulesAndProcessesNextOrdinal()
    {
        TimeDomainService originalTime = CalendarWeatherTestSupport.TimeService();
        CalendarService calendarService = CalendarWeatherTestSupport.CreateService(
            originalTime,
            CalendarWeatherTestSupport.StandardCalendar("cal.a"));
        SeasonBoundaryProcessor processor = new(calendarService);
        TimerService originalTimers = CreateTimerService();
        Assert.True(processor.AdvanceTo(0).IsSuccess);
        Assert.True(processor.AdvanceTo(10).IsSuccess);
        Assert.True(processor.ScheduleNextBoundaryTimer(originalTimers, CalendarA).IsSuccess);
        CalendarWeatherProcessorSnapshot snapshot = processor.ExportSnapshot();
        Assert.Single(snapshot.ScheduledTimers);
        TimeDomainService restoredTime = CalendarWeatherTestSupport.TimeService(elapsedUnits: 10);

        Result<SeasonBoundaryProcessor> restoreResult = SeasonBoundaryProcessor.RestoreSnapshot(
            snapshot,
            restoredTime);
        Assert.True(restoreResult.IsSuccess, restoreResult.Error.Message);
        SeasonBoundaryProcessor restored = restoreResult.Value;
        Assert.Equal(10, restored.CurrentGameTime);
        Assert.True(restored.Started);
        TimerService freshTimers = CreateTimerService();
        Result<TimerId> rescheduled = restored.ScheduleNextBoundaryTimer(freshTimers, CalendarA);
        Assert.True(rescheduled.IsSuccess, rescheduled.Error.Message);
        IReadOnlyList<TimerRecord> due = freshTimers.PopDue(
            CalendarWeatherTestSupport.GameDomain,
            20,
            10);
        Assert.Single(due);
        Result<TimerRecord> expected = SeasonBoundaryProcessor.CreateBoundaryTimerRecord(
            CalendarWeatherTestSupport.GameDomain,
            new SeasonBoundaryOccurrence(CalendarA, new SeasonId("spring"), 2, 20));
        Assert.True(expected.IsSuccess, expected.Error.Message);
        Assert.Equal(expected.Value.Id, rescheduled.Value);
        Assert.Equal(expected.Value.Id, due[0].Id);

        Result<SeasonBoundaryProcessResult> processed = restored.ProcessDueBoundaryTimer(
            freshTimers,
            due[0],
            nowGameTime: 20);

        Assert.True(processed.IsSuccess, processed.Error.Message);
        Assert.Equal(
            [new SeasonStarted(CalendarA, new SeasonId("spring"), 2, 20)],
            processed.Value.EventIntents.ToArray());
        Result<SeasonBoundaryProcessResult> duplicate = restored.ProcessDueBoundaryTimer(
            freshTimers,
            due[0],
            nowGameTime: 20);
        Assert.True(duplicate.IsSuccess, duplicate.Error.Message);
        Assert.Empty(duplicate.Value.EventIntents);
        Assert.Single(freshTimers.PopDue(CalendarWeatherTestSupport.GameDomain, 30, 10));
    }

    private static TimerService CreateTimerService()
    {
        TimerService timers = new();
        Result<Unit> registered = timers.RegisterTimerKind(new TimerKindDescriptor(
            CalendarBoundaryTimerContract.TimerKind,
            OwnerMissingPolicy.Remove));
        Assert.True(registered.IsSuccess, registered.Error.Message);
        return timers;
    }

    private static TimerRecord CreateTimerForOrdinal(long seasonOrdinal)
    {
        long startGameTime = seasonOrdinal * 10;
        SeasonId season = seasonOrdinal % 2 == 0
            ? new SeasonId("spring")
            : new SeasonId("summer");
        Result<TimerRecord> record = SeasonBoundaryProcessor.CreateBoundaryTimerRecord(
            CalendarWeatherTestSupport.GameDomain,
            new SeasonBoundaryOccurrence(CalendarA, season, seasonOrdinal, startGameTime));
        Assert.True(record.IsSuccess, record.Error.Message);
        return record.Value;
    }
}
