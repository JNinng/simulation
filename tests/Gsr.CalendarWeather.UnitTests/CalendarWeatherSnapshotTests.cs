using Gsr.Abstractions.Results;
using Gsr.Domains.CalendarWeather.Contracts;
using Gsr.Domains.CalendarWeather.Runtime;
using Gsr.Time.Contracts;
using Gsr.Time.Runtime;
using Xunit;

namespace Gsr.CalendarWeather.UnitTests;

public sealed class CalendarWeatherSnapshotTests
{
    private static readonly CalendarId CalendarA = new("cal.a");

    [Fact]
    public void CalendarServiceSnapshot_ExportRestore_PreservesDefinitionsAndLeapRules()
    {
        CalendarService original = CalendarWeatherTestSupport.CreateServiceWithOptions(
            CalendarWeatherTestSupport.TimeService(),
            new CalendarRegistrationOptions(
                CalendarWeatherTestSupport.Definition(
                    "cal.a",
                    4,
                    1,
                    ("winter", 0),
                    ("spring", 2)),
                new[] { CalendarYearRule.EveryNYears(2, 1) }),
            new CalendarRegistrationOptions(
                CalendarWeatherTestSupport.StandardCalendar("cal.b")));
        CalendarServiceSnapshot snapshot = original.ExportSnapshot();
        Assert.Equal(CalendarWeatherSnapshotSchema.CalendarServiceSchema, snapshot.Schema);
        Assert.Equal(CalendarWeatherSnapshotSchema.CalendarServiceSchemaVersion, snapshot.SchemaVersion);
        Assert.Equal(CalendarWeatherTestSupport.GameDomain, snapshot.GameTimeDomain);
        Assert.Equal(
            [new CalendarId("cal.a"), new CalendarId("cal.b")],
            snapshot.Calendars.Select(entry => entry.Definition.Id).ToArray());
        Assert.Single(snapshot.Calendars[0].YearRules);
        TimeDomainService restoredTime = CalendarWeatherTestSupport.TimeService();

        Result<CalendarService> restoredResult = CalendarService.RestoreSnapshot(
            snapshot,
            restoredTime,
            CalendarWeatherTestSupport.GameDomain);

        Assert.True(restoredResult.IsSuccess, restoredResult.Error.Message);
        CalendarService restored = restoredResult.Value;
        Result<IReadOnlyList<SeasonBoundaryOccurrence>> originalRange =
            original.EnumerateBoundariesInRange(CalendarA, 0, 14, 10);
        Result<IReadOnlyList<SeasonBoundaryOccurrence>> restoredRange =
            restored.EnumerateBoundariesInRange(CalendarA, 0, 14, 10);
        Assert.Equal(originalRange.Value.ToArray(), restoredRange.Value.ToArray());
        Assert.Equal(
            original.GetRegisteredCalendars().ToArray(),
            restored.GetRegisteredCalendars().ToArray());
        Assert.Equal(
            original.GetDefinition(CalendarA).Value.Seasons.ToArray(),
            restored.GetDefinition(CalendarA).Value.Seasons.ToArray());
    }

    [Fact]
    public void CalendarServiceSnapshot_UnknownSchemaOrVersion_ReturnsSchemaMismatch()
    {
        CalendarService original = CalendarWeatherTestSupport.CreateService(
            CalendarWeatherTestSupport.TimeService(),
            CalendarWeatherTestSupport.StandardCalendar("cal.a"));
        CalendarServiceSnapshot snapshot = original.ExportSnapshot();
        CalendarServiceSnapshot unknownSchema = snapshot with { Schema = new("gsr.unknown") };
        CalendarServiceSnapshot unknownVersion = snapshot with { SchemaVersion = 2 };
        TimeDomainService timeService = CalendarWeatherTestSupport.TimeService();

        Result<CalendarService> schemaResult = CalendarService.RestoreSnapshot(
            unknownSchema,
            timeService,
            CalendarWeatherTestSupport.GameDomain);
        Result<CalendarService> versionResult = CalendarService.RestoreSnapshot(
            unknownVersion,
            timeService,
            CalendarWeatherTestSupport.GameDomain);

        Assert.False(schemaResult.IsSuccess);
        Assert.Equal(ErrorCode.SchemaMismatch, schemaResult.Error.Code);
        Assert.False(versionResult.IsSuccess);
        Assert.Equal(ErrorCode.SchemaMismatch, versionResult.Error.Code);
    }

    [Fact]
    public void CalendarServiceSnapshot_NullSnapshot_ReturnsInvalidArgument()
    {
        Result<CalendarService> result = CalendarService.RestoreSnapshot(
            null,
            CalendarWeatherTestSupport.TimeService(),
            CalendarWeatherTestSupport.GameDomain);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.InvalidArgument, result.Error.Code);
    }

    [Fact]
    public void CalendarServiceSnapshot_NullCalendars_ReturnsCorruptData()
    {
        CalendarService original = CalendarWeatherTestSupport.CreateService(
            CalendarWeatherTestSupport.TimeService(),
            CalendarWeatherTestSupport.StandardCalendar("cal.a"));
        CalendarServiceSnapshot corrupt = original.ExportSnapshot() with { Calendars = null! };

        Result<CalendarService> result = CalendarService.RestoreSnapshot(
            corrupt,
            CalendarWeatherTestSupport.TimeService(),
            CalendarWeatherTestSupport.GameDomain);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.CorruptData, result.Error.Code);
    }

    [Fact]
    public void CalendarServiceSnapshot_DuplicateCalendar_ReturnsDuplicateIdentity()
    {
        CalendarService original = CalendarWeatherTestSupport.CreateService(
            CalendarWeatherTestSupport.TimeService(),
            CalendarWeatherTestSupport.StandardCalendar("cal.a"));
        CalendarServiceSnapshot snapshot = original.ExportSnapshot();
        CalendarRegistrationSnapshot entry = snapshot.Calendars[0];
        CalendarServiceSnapshot duplicate = snapshot with
        {
            Calendars = new[] { entry, entry },
        };

        Result<CalendarService> result = CalendarService.RestoreSnapshot(
            duplicate,
            CalendarWeatherTestSupport.TimeService(),
            CalendarWeatherTestSupport.GameDomain);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.DuplicateIdentity, result.Error.Code);
    }

    [Fact]
    public void CalendarServiceSnapshot_InvalidDefinition_ReturnsValidationFailed()
    {
        CalendarService original = CalendarWeatherTestSupport.CreateService(
            CalendarWeatherTestSupport.TimeService(),
            CalendarWeatherTestSupport.StandardCalendar("cal.a"));
        CalendarServiceSnapshot snapshot = original.ExportSnapshot();
        CalendarDefinition invalid = CalendarWeatherTestSupport.Definition("cal.a", 0, 2, ("spring", 0));
        CalendarServiceSnapshot corrupt = snapshot with
        {
            Calendars = new[]
            {
                new CalendarRegistrationSnapshot(invalid, Array.Empty<CalendarYearRule>()),
            },
        };

        Result<CalendarService> result = CalendarService.RestoreSnapshot(
            corrupt,
            CalendarWeatherTestSupport.TimeService(),
            CalendarWeatherTestSupport.GameDomain);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Fact]
    public void CalendarServiceSnapshot_GameTimeDomainMismatch_ReturnsValidationFailed()
    {
        CalendarService original = CalendarWeatherTestSupport.CreateService(
            CalendarWeatherTestSupport.TimeService(),
            CalendarWeatherTestSupport.StandardCalendar("cal.a"));
        CalendarServiceSnapshot snapshot = original.ExportSnapshot();

        Result<CalendarService> result = CalendarService.RestoreSnapshot(
            snapshot,
            CalendarWeatherTestSupport.TimeService(),
            CalendarWeatherTestSupport.OtherDomain);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Fact]
    public void CalendarService_RebuildSnapshotInvalid_LeavesExistingRegistrations()
    {
        CalendarService service = CalendarWeatherTestSupport.CreateService(
            CalendarWeatherTestSupport.TimeService(),
            CalendarWeatherTestSupport.StandardCalendar("cal.a"));
        CalendarServiceSnapshot snapshot = service.ExportSnapshot();
        CalendarRegistrationSnapshot entry = snapshot.Calendars[0];
        CalendarServiceSnapshot duplicate = snapshot with
        {
            Calendars = new[] { entry, entry },
        };

        Result<Unit> rebuild = service.RebuildSnapshot(duplicate);

        Assert.False(rebuild.IsSuccess);
        Assert.Equal(ErrorCode.DuplicateIdentity, rebuild.Error.Code);
        Assert.Equal(
            [new CalendarId("cal.a")],
            service.GetRegisteredCalendars().ToArray());
        Assert.Equal(10, service.GetDefinition(CalendarA).Value.DaysPerYear);
    }

    [Fact]
    public void SeasonBoundaryProcessorSnapshot_ExportRestore_MatchesUninterruptedContinuation()
    {
        TimeDomainService timeService = CalendarWeatherTestSupport.TimeService();
        CalendarService calendarService = CalendarWeatherTestSupport.CreateService(
            timeService,
            CalendarWeatherTestSupport.StandardCalendar("cal.a"));
        WeatherEvolutionProcessor weather =
            CalendarWeatherTestSupport.CreateWeatherProcessor();
        SeasonBoundaryProcessor processor = new(calendarService, weather);
        Assert.True(processor.AdvanceTo(0).IsSuccess);
        Assert.True(processor.AdvanceTo(25).IsSuccess);
        TimerService timers = new();
        Assert.True(timers.RegisterTimerKind(new TimerKindDescriptor(
            CalendarBoundaryTimerContract.TimerKind,
            OwnerMissingPolicy.Remove)).IsSuccess);
        Assert.True(processor.ScheduleNextBoundaryTimer(timers, CalendarA).IsSuccess);
        CalendarWeatherProcessorSnapshot snapshot = processor.ExportSnapshot();

        Assert.Equal(CalendarWeatherSnapshotSchema.ProcessorSchema, snapshot.Schema);
        Assert.Equal(CalendarWeatherSnapshotSchema.ProcessorSchemaVersion, snapshot.SchemaVersion);
        Assert.Equal(25, snapshot.CurrentGameTime);
        Assert.True(snapshot.Started);
        Assert.Equal(
            [new CalendarProgressSnapshot(CalendarA, 3)],
            snapshot.Progress.ToArray());
        Assert.Single(snapshot.ScheduledTimers);
        Assert.NotNull(snapshot.Weather);
        Assert.Equal(2, snapshot.Weather.State.EvolutionStep);
        Assert.Equal(10UL, snapshot.Weather.RngState.DrawCount);

        TimeDomainService restoredTime = CalendarWeatherTestSupport.TimeService(elapsedUnits: 25);
        WeatherTestRandomStream restoredStream =
            CalendarWeatherTestSupport.RestoredWeatherStream(snapshot.Weather!);
        Result<SeasonBoundaryProcessor> restoredResult = SeasonBoundaryProcessor.RestoreSnapshot(
            snapshot,
            restoredTime,
            restoredStream);
        Assert.True(restoredResult.IsSuccess, restoredResult.Error.Message);
        SeasonBoundaryProcessor restored = restoredResult.Value;
        Assert.Equal(25, restored.CurrentGameTime);
        Assert.True(restored.Started);
        Assert.Equal(snapshot.Progress.ToArray(), restored.ExportSnapshot().Progress.ToArray());
        Assert.Equal(
            snapshot.ScheduledTimers.Select(timer => timer.Id).ToArray(),
            restored.ExportSnapshot().ScheduledTimers.Select(timer => timer.Id).ToArray());

        Result<SeasonBoundaryProcessResult> originalContinuation = processor.AdvanceTo(65);
        Result<SeasonBoundaryProcessResult> restoredContinuation = restored.AdvanceTo(65);

        Assert.True(originalContinuation.IsSuccess, originalContinuation.Error.Message);
        Assert.True(restoredContinuation.IsSuccess, restoredContinuation.Error.Message);
        Assert.Equal(
            originalContinuation.Value.EventIntents.ToArray(),
            restoredContinuation.Value.EventIntents.ToArray());
        Assert.Equal(
            originalContinuation.Value.Boundaries.ToArray(),
            restoredContinuation.Value.Boundaries.ToArray());
        Assert.Equal(
            originalContinuation.Value.WeatherEvolution,
            restoredContinuation.Value.WeatherEvolution);
        Assert.Equal(
            [3L, 4L, 5L, 6L],
            restoredContinuation.Value.Boundaries.Select(boundary => boundary.SeasonOrdinal).ToArray());
        Assert.Equal(processor.ExportSnapshot().Weather, restored.ExportSnapshot().Weather);
        Assert.Equal(65, restored.CurrentGameTime);
    }

    [Fact]
    public void SeasonBoundaryProcessorSnapshot_ExportIsolated_LaterAdvanceLeavesSnapshotUnchanged()
    {
        CalendarService calendarService = CalendarWeatherTestSupport.CreateService(
            CalendarWeatherTestSupport.TimeService(),
            CalendarWeatherTestSupport.StandardCalendar("cal.a"));
        WeatherEvolutionProcessor weather =
            CalendarWeatherTestSupport.CreateWeatherProcessor();
        SeasonBoundaryProcessor processor = new(calendarService, weather);
        Assert.True(processor.AdvanceTo(0).IsSuccess);
        CalendarWeatherProcessorSnapshot snapshot = processor.ExportSnapshot();

        Assert.True(processor.AdvanceTo(25).IsSuccess);

        Assert.Equal(0, snapshot.CurrentGameTime);
        Assert.Equal(
            [new CalendarProgressSnapshot(CalendarA, 1)],
            snapshot.Progress.ToArray());
        Assert.Equal(0, snapshot.Weather!.State.EvolutionStep);
        Assert.Equal(0UL, snapshot.Weather.RngState.DrawCount);
        Assert.True(processor.CurrentGameTime == 25);
        Assert.Throws<NotSupportedException>(() =>
            ((IList<CalendarProgressSnapshot>)snapshot.Progress)[0] =
                new CalendarProgressSnapshot(CalendarA, 99));
    }

    [Fact]
    public void SeasonBoundaryProcessorSnapshot_UnknownSchemaOrVersion_ReturnsSchemaMismatch()
    {
        SeasonBoundaryProcessor processor = CreateStartedProcessor();
        CalendarWeatherProcessorSnapshot snapshot = processor.ExportSnapshot();
        CalendarWeatherProcessorSnapshot unknownSchema = snapshot with { Schema = new("gsr.unknown") };
        CalendarWeatherProcessorSnapshot unknownVersion = snapshot with { SchemaVersion = 2 };
        TimeDomainService timeService = CalendarWeatherTestSupport.TimeService();

        Result<SeasonBoundaryProcessor> schemaResult = SeasonBoundaryProcessor.RestoreSnapshot(
            unknownSchema,
            timeService);
        Result<SeasonBoundaryProcessor> versionResult = SeasonBoundaryProcessor.RestoreSnapshot(
            unknownVersion,
            timeService);

        Assert.False(schemaResult.IsSuccess);
        Assert.Equal(ErrorCode.SchemaMismatch, schemaResult.Error.Code);
        Assert.False(versionResult.IsSuccess);
        Assert.Equal(ErrorCode.SchemaMismatch, versionResult.Error.Code);
    }

    [Fact]
    public void SeasonBoundaryProcessorSnapshot_NullSnapshot_ReturnsInvalidArgument()
    {
        Result<SeasonBoundaryProcessor> result = SeasonBoundaryProcessor.RestoreSnapshot(
            null,
            CalendarWeatherTestSupport.TimeService());

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.InvalidArgument, result.Error.Code);
    }

    [Fact]
    public void SeasonBoundaryProcessorSnapshot_DuplicateProgress_ReturnsDuplicateIdentity()
    {
        SeasonBoundaryProcessor processor = CreateStartedProcessor();
        CalendarWeatherProcessorSnapshot snapshot = processor.ExportSnapshot();
        CalendarProgressSnapshot progress = snapshot.Progress[0];
        CalendarWeatherProcessorSnapshot duplicate = snapshot with
        {
            Progress = new[] { progress, progress },
        };

        Result<SeasonBoundaryProcessor> result = SeasonBoundaryProcessor.RestoreSnapshot(
            duplicate,
            CalendarWeatherTestSupport.TimeService());

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.DuplicateIdentity, result.Error.Code);
    }

    [Fact]
    public void SeasonBoundaryProcessorSnapshot_NullProgress_ReturnsCorruptData()
    {
        SeasonBoundaryProcessor processor = CreateStartedProcessor();
        CalendarWeatherProcessorSnapshot corrupt = processor.ExportSnapshot() with
        {
            Progress = null!,
        };

        Result<SeasonBoundaryProcessor> result = SeasonBoundaryProcessor.RestoreSnapshot(
            corrupt,
            CalendarWeatherTestSupport.TimeService());

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.CorruptData, result.Error.Code);
    }

    [Fact]
    public void SeasonBoundaryProcessorSnapshot_StartedWithZeroProgress_ReturnsCorruptData()
    {
        SeasonBoundaryProcessor processor = CreateStartedProcessor();
        CalendarWeatherProcessorSnapshot snapshot = processor.ExportSnapshot();
        CalendarWeatherProcessorSnapshot corrupt = snapshot with
        {
            Progress = new[] { new CalendarProgressSnapshot(CalendarA, 0) },
        };

        Result<SeasonBoundaryProcessor> result = SeasonBoundaryProcessor.RestoreSnapshot(
            corrupt,
            CalendarWeatherTestSupport.TimeService());

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.CorruptData, result.Error.Code);
    }

    [Fact]
    public void SeasonBoundaryProcessorSnapshot_ProgressBeyondCursor_ReturnsCorruptData()
    {
        SeasonBoundaryProcessor processor = CreateStartedProcessor();
        CalendarWeatherProcessorSnapshot snapshot = processor.ExportSnapshot();
        CalendarWeatherProcessorSnapshot corrupt = snapshot with
        {
            Progress = new[] { new CalendarProgressSnapshot(CalendarA, 2) },
        };

        Result<SeasonBoundaryProcessor> result = SeasonBoundaryProcessor.RestoreSnapshot(
            corrupt,
            CalendarWeatherTestSupport.TimeService());

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.CorruptData, result.Error.Code);
    }

    [Fact]
    public void SeasonBoundaryProcessorSnapshot_InvalidScheduledTimer_ReturnsCorruptData()
    {
        SeasonBoundaryProcessor processor = CreateStartedProcessor();
        TimerService timers = CreateTimerService();
        Assert.True(processor.ScheduleNextBoundaryTimer(timers, CalendarA).IsSuccess);
        CalendarWeatherProcessorSnapshot snapshot = processor.ExportSnapshot();
        TimerRecord invalid = snapshot.ScheduledTimers[0] with
        {
            TimerKind = new TimerKindId("gsr.test.unknown"),
        };
        CalendarWeatherProcessorSnapshot corrupt = snapshot with
        {
            ScheduledTimers = new[] { invalid },
        };

        Result<SeasonBoundaryProcessor> result = SeasonBoundaryProcessor.RestoreSnapshot(
            corrupt,
            CalendarWeatherTestSupport.TimeService());

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.CorruptData, result.Error.Code);
    }

    [Fact]
    public void SeasonBoundaryProcessorSnapshot_DuplicateScheduledTimer_ReturnsDuplicateIdentity()
    {
        SeasonBoundaryProcessor processor = CreateStartedProcessor();
        TimerService timers = CreateTimerService();
        Assert.True(processor.ScheduleNextBoundaryTimer(timers, CalendarA).IsSuccess);
        CalendarWeatherProcessorSnapshot snapshot = processor.ExportSnapshot();
        TimerRecord timer = snapshot.ScheduledTimers[0];
        CalendarWeatherProcessorSnapshot duplicate = snapshot with
        {
            ScheduledTimers = new[] { timer, timer },
        };

        Result<SeasonBoundaryProcessor> result = SeasonBoundaryProcessor.RestoreSnapshot(
            duplicate,
            CalendarWeatherTestSupport.TimeService());

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.DuplicateIdentity, result.Error.Code);
    }

    [Fact]
    public void SeasonBoundaryProcessorSnapshot_WeatherWithoutStream_ReturnsValidationFailed()
    {
        SeasonBoundaryProcessor processor = CreateStartedProcessor(withWeather: true);
        CalendarWeatherProcessorSnapshot snapshot = processor.ExportSnapshot();

        Result<SeasonBoundaryProcessor> result = SeasonBoundaryProcessor.RestoreSnapshot(
            snapshot,
            CalendarWeatherTestSupport.TimeService());

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Fact]
    public void SeasonBoundaryProcessorSnapshot_StreamWithoutWeather_ReturnsValidationFailed()
    {
        SeasonBoundaryProcessor processor = CreateStartedProcessor();
        CalendarWeatherProcessorSnapshot snapshot = processor.ExportSnapshot();
        WeatherTestRandomStream stream =
            new(CalendarWeatherTestSupport.WeatherStreamKey);

        Result<SeasonBoundaryProcessor> result = SeasonBoundaryProcessor.RestoreSnapshot(
            snapshot,
            CalendarWeatherTestSupport.TimeService(),
            stream);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Fact]
    public void SeasonBoundaryProcessorSnapshot_InvalidWeatherState_ReturnsCorruptData()
    {
        SeasonBoundaryProcessor processor = CreateStartedProcessor(withWeather: true);
        CalendarWeatherProcessorSnapshot snapshot = processor.ExportSnapshot();
        WeatherSnapshot corruptWeather = snapshot.Weather! with
        {
            State = snapshot.Weather.State with { Humidity = CalendarWeatherTestSupport.Fixed(2) },
        };
        CalendarWeatherProcessorSnapshot corrupt = snapshot with { Weather = corruptWeather };
        WeatherTestRandomStream stream =
            CalendarWeatherTestSupport.RestoredWeatherStream(snapshot.Weather);

        Result<SeasonBoundaryProcessor> result = SeasonBoundaryProcessor.RestoreSnapshot(
            corrupt,
            CalendarWeatherTestSupport.TimeService(),
            stream);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.CorruptData, result.Error.Code);
    }

    [Fact]
    public void SeasonBoundaryProcessor_RestoreCorruptSnapshot_ExistingProcessorRemainsUsable()
    {
        SeasonBoundaryProcessor processor = CreateStartedProcessor();
        CalendarWeatherProcessorSnapshot before = processor.ExportSnapshot();
        CalendarWeatherProcessorSnapshot corrupt = before with { Schema = new("gsr.unknown") };

        Result<SeasonBoundaryProcessor> restore = SeasonBoundaryProcessor.RestoreSnapshot(
            corrupt,
            CalendarWeatherTestSupport.TimeService());
        Result<SeasonBoundaryProcessResult> advance = processor.AdvanceTo(10);

        Assert.False(restore.IsSuccess);
        Assert.Equal(ErrorCode.SchemaMismatch, restore.Error.Code);
        Assert.True(advance.IsSuccess, advance.Error.Message);
        Assert.Equal(
            [new SeasonStarted(CalendarA, new SeasonId("summer"), 1, 10)],
            advance.Value.EventIntents.ToArray());
        Assert.Equal(10, processor.CurrentGameTime);
    }

    private static SeasonBoundaryProcessor CreateStartedProcessor(bool withWeather = false)
    {
        CalendarService calendarService = CalendarWeatherTestSupport.CreateService(
            CalendarWeatherTestSupport.TimeService(),
            CalendarWeatherTestSupport.StandardCalendar("cal.a"));
        WeatherEvolutionProcessor? weather = withWeather
            ? CalendarWeatherTestSupport.CreateWeatherProcessor()
            : null;
        SeasonBoundaryProcessor processor = new(calendarService, weather);
        Assert.True(processor.AdvanceTo(0).IsSuccess);
        return processor;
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
}
