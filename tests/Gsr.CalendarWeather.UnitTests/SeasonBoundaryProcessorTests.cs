using Gsr.Abstractions.Messages;
using Gsr.Abstractions.Results;
using Gsr.Domains.CalendarWeather.Contracts;
using Gsr.Domains.CalendarWeather.Runtime;
using Gsr.Time.Contracts;
using Gsr.Time.Runtime;
using Xunit;

namespace Gsr.CalendarWeather.UnitTests;

public sealed class SeasonBoundaryProcessorTests
{
    private static readonly CalendarId CalendarA = new("cal.a");
    private static readonly CalendarId CalendarB = new("cal.b");

    [Fact]
    public void AdvanceTo_FirstAdvance_EmitsEpochBoundaryAndStartsProcessor()
    {
        CalendarService calendarService = CalendarWeatherTestSupport.CreateService(
            CalendarWeatherTestSupport.TimeService(),
            CalendarWeatherTestSupport.StandardCalendar("cal.a"));
        SeasonBoundaryProcessor processor = new(calendarService);

        Result<SeasonBoundaryProcessResult> result = processor.AdvanceTo(9);

        Assert.True(result.IsSuccess, result.Error.Message);
        Assert.True(processor.Started);
        Assert.Equal(9, processor.CurrentGameTime);
        Assert.Equal(0, result.Value.FromGameTime);
        Assert.Equal(9, result.Value.ToGameTime);
        Assert.Equal(
            [new SeasonStarted(CalendarA, new SeasonId("spring"), 0, 0)],
            result.Value.EventIntents.ToArray());
        Assert.Equal(
            [new SeasonBoundaryOccurrence(CalendarA, new SeasonId("spring"), 0, 0)],
            result.Value.Boundaries.ToArray());
        Assert.Null(result.Value.WeatherEvolution);
    }

    [Fact]
    public void AdvanceTo_EpochBoundaryTwice_SecondCallIsIdempotent()
    {
        CalendarService calendarService = CalendarWeatherTestSupport.CreateService(
            CalendarWeatherTestSupport.TimeService(),
            CalendarWeatherTestSupport.StandardCalendar("cal.a"));
        SeasonBoundaryProcessor processor = new(calendarService);
        Assert.True(processor.AdvanceTo(0).IsSuccess);

        Result<SeasonBoundaryProcessResult> second = processor.AdvanceTo(0);

        Assert.True(second.IsSuccess, second.Error.Message);
        Assert.Empty(second.Value.EventIntents);
        Assert.Empty(second.Value.Boundaries);
        Assert.Equal(0, second.Value.FromGameTime);
        Assert.Equal(0, second.Value.ToGameTime);
    }

    [Fact]
    public void AdvanceTo_OfflineJumpAcrossYears_EmitsEveryBoundaryInStableOrder()
    {
        CalendarService calendarService = CalendarWeatherTestSupport.CreateService(
            CalendarWeatherTestSupport.TimeService(),
            CalendarWeatherTestSupport.StandardCalendar("cal.a"));
        SeasonBoundaryProcessor processor = new(calendarService);

        Result<SeasonBoundaryProcessResult> result = processor.AdvanceTo(45);

        Assert.True(result.IsSuccess, result.Error.Message);
        Assert.Equal(
            [
                new SeasonStarted(CalendarA, new SeasonId("spring"), 0, 0),
                new SeasonStarted(CalendarA, new SeasonId("summer"), 1, 10),
                new SeasonStarted(CalendarA, new SeasonId("spring"), 2, 20),
                new SeasonStarted(CalendarA, new SeasonId("summer"), 3, 30),
                new SeasonStarted(CalendarA, new SeasonId("spring"), 4, 40),
            ],
            result.Value.EventIntents.ToArray());
        Assert.Equal(
            [
                new SeasonBoundaryOccurrence(CalendarA, new SeasonId("spring"), 0, 0),
                new SeasonBoundaryOccurrence(CalendarA, new SeasonId("summer"), 1, 10),
                new SeasonBoundaryOccurrence(CalendarA, new SeasonId("spring"), 2, 20),
                new SeasonBoundaryOccurrence(CalendarA, new SeasonId("summer"), 3, 30),
                new SeasonBoundaryOccurrence(CalendarA, new SeasonId("spring"), 4, 40),
            ],
            result.Value.Boundaries.ToArray());
    }

    [Fact]
    public void AdvanceTo_JumpAcrossLeapYears_EmitsEveryLeapShiftedBoundary()
    {
        CalendarService calendarService = CalendarWeatherTestSupport.CreateServiceWithOptions(
            CalendarWeatherTestSupport.TimeService(),
            new CalendarRegistrationOptions(
                CalendarWeatherTestSupport.Definition(
                    "cal.a",
                    4,
                    1,
                    ("winter", 0),
                    ("spring", 2)),
                new[] { CalendarYearRule.EveryNYears(2, 1) }));
        SeasonBoundaryProcessor processor = new(calendarService);

        Result<SeasonBoundaryProcessResult> result = processor.AdvanceTo(14);

        Assert.True(result.IsSuccess, result.Error.Message);
        Assert.Equal(
            [
                new SeasonStarted(CalendarA, new SeasonId("winter"), 0, 0),
                new SeasonStarted(CalendarA, new SeasonId("spring"), 1, 2),
                new SeasonStarted(CalendarA, new SeasonId("winter"), 2, 5),
                new SeasonStarted(CalendarA, new SeasonId("spring"), 3, 7),
                new SeasonStarted(CalendarA, new SeasonId("winter"), 4, 9),
                new SeasonStarted(CalendarA, new SeasonId("spring"), 5, 11),
                new SeasonStarted(CalendarA, new SeasonId("winter"), 6, 14),
            ],
            result.Value.EventIntents.ToArray());
    }

    [Fact]
    public void AdvanceTo_MultipleCalendarsSameTime_SortsByCalendarIdThenTime()
    {
        CalendarService calendarService = CalendarWeatherTestSupport.CreateService(
            CalendarWeatherTestSupport.TimeService());
        Assert.True(calendarService.RegisterCalendar(
            CalendarWeatherTestSupport.Definition("cal.b", 2, 1, ("only", 0))).IsSuccess);
        Assert.True(calendarService.RegisterCalendar(
            CalendarWeatherTestSupport.Definition("cal.a", 2, 1, ("only", 0))).IsSuccess);
        SeasonBoundaryProcessor processor = new(calendarService);

        Result<SeasonBoundaryProcessResult> result = processor.AdvanceTo(4);

        Assert.True(result.IsSuccess, result.Error.Message);
        Assert.Equal(
            [
                new SeasonStarted(CalendarA, new SeasonId("only"), 0, 0),
                new SeasonStarted(CalendarA, new SeasonId("only"), 1, 2),
                new SeasonStarted(CalendarA, new SeasonId("only"), 2, 4),
                new SeasonStarted(CalendarB, new SeasonId("only"), 0, 0),
                new SeasonStarted(CalendarB, new SeasonId("only"), 1, 2),
                new SeasonStarted(CalendarB, new SeasonId("only"), 2, 4),
            ],
            result.Value.EventIntents.ToArray());
    }

    [Fact]
    public void AdvanceTo_TimeRollback_ReturnsValidationFailedAndLeavesStateUnchanged()
    {
        CalendarService calendarService = CalendarWeatherTestSupport.CreateService(
            CalendarWeatherTestSupport.TimeService(),
            CalendarWeatherTestSupport.StandardCalendar("cal.a"));
        SeasonBoundaryProcessor processor = new(calendarService);
        Assert.True(processor.AdvanceTo(20).IsSuccess);
        CalendarWeatherProcessorSnapshot before = processor.ExportSnapshot();

        Result<SeasonBoundaryProcessResult> result = processor.AdvanceTo(19);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
        Assert.Equal(20, processor.CurrentGameTime);
        CalendarWeatherProcessorSnapshot after = processor.ExportSnapshot();
        Assert.Equal(before.CurrentGameTime, after.CurrentGameTime);
        Assert.Equal(before.Started, after.Started);
        Assert.Equal(before.Progress.ToArray(), after.Progress.ToArray());
    }

    [Fact]
    public void AdvanceTo_NegativeTime_ReturnsValidationFailed()
    {
        CalendarService calendarService = CalendarWeatherTestSupport.CreateService(
            CalendarWeatherTestSupport.TimeService(),
            CalendarWeatherTestSupport.StandardCalendar("cal.a"));
        SeasonBoundaryProcessor processor = new(calendarService);

        Result<SeasonBoundaryProcessResult> result = processor.AdvanceTo(-1);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
        Assert.False(processor.Started);
    }

    [Fact]
    public void AdvanceTo_BudgetExceeded_DoesNotMutateProcessorOrWeather()
    {
        TimeDomainService timeService = CalendarWeatherTestSupport.TimeService();
        CalendarService calendarService = CalendarWeatherTestSupport.CreateService(
            timeService,
            CalendarWeatherTestSupport.StandardCalendar("cal.a"));
        WeatherTestRandomStream stream = new(CalendarWeatherTestSupport.WeatherStreamKey);
        WeatherEvolutionProcessor weather =
            CalendarWeatherTestSupport.CreateWeatherProcessor(stream);
        SeasonBoundaryProcessor processor = new(calendarService, weather);
        WeatherSnapshot weatherBefore = weather.ExportSnapshot();

        Result<SeasonBoundaryProcessResult> result = processor.AdvanceTo(45, maxCount: 2);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.BudgetExceeded, result.Error.Code);
        Assert.False(processor.Started);
        Assert.Equal(0, processor.CurrentGameTime);
        Assert.Equal(weatherBefore, weather.ExportSnapshot());
        Assert.Equal(0UL, stream.DrawCount);
    }

    [Fact]
    public void AdvanceTo_AttachedWeather_AdvancesDeterministicallyAndReturnsResult()
    {
        CalendarService calendarService = CalendarWeatherTestSupport.CreateService(
            CalendarWeatherTestSupport.TimeService(),
            CalendarWeatherTestSupport.StandardCalendar("cal.a"));
        WeatherTestRandomStream stream = new(CalendarWeatherTestSupport.WeatherStreamKey);
        WeatherEvolutionProcessor weather =
            CalendarWeatherTestSupport.CreateWeatherProcessor(stream);
        SeasonBoundaryProcessor processor = new(calendarService, weather);

        Result<SeasonBoundaryProcessResult> result = processor.AdvanceTo(20);

        Assert.True(result.IsSuccess, result.Error.Message);
        WeatherEvolutionResult evolution = result.Value.WeatherEvolution!;
        Assert.Equal(0, evolution.FromGameTime);
        Assert.Equal(20, evolution.ToGameTime);
        Assert.Equal(2, evolution.StepsAdvanced);
        Assert.Equal(
            new WeatherState(
                CalendarA,
                new WeatherZoneId("zone.a"),
                20,
                CalendarWeatherTestSupport.Fixed(2),
                CalendarWeatherTestSupport.Fixed(1),
                CalendarWeatherTestSupport.Fixed(5),
                CalendarWeatherTestSupport.Fixed(1),
                WeatherCondition.Rain,
                2),
            evolution.State);
        Assert.Equal(evolution.State, weather.CurrentState);
        Assert.Equal(10UL, stream.DrawCount);
    }

    [Fact]
    public void AdvanceToCurrentTime_PausedTimeDomain_DoesNotAdvanceOrEmit()
    {
        TimeDomainService timeService = CalendarWeatherTestSupport.TimeService(elapsedUnits: 9);
        CalendarService calendarService = CalendarWeatherTestSupport.CreateService(
            timeService,
            CalendarWeatherTestSupport.StandardCalendar("cal.a"));
        WeatherEvolutionProcessor weather =
            CalendarWeatherTestSupport.CreateWeatherProcessor();
        SeasonBoundaryProcessor processor = new(calendarService, weather);
        Result<SeasonBoundaryProcessResult> initial = processor.AdvanceToCurrentTime();
        Assert.True(initial.IsSuccess, initial.Error.Message);
        Assert.Single(initial.Value.EventIntents);
        WeatherSnapshot weatherBefore = weather.ExportSnapshot();
        Assert.True(timeService.SetPaused(CalendarWeatherTestSupport.GameDomain, true).IsSuccess);
        Assert.True(timeService.AdvanceTo(new SimulationTick(100)).IsSuccess);

        Result<SeasonBoundaryProcessResult> paused = processor.AdvanceToCurrentTime();

        Assert.True(paused.IsSuccess, paused.Error.Message);
        Assert.Empty(paused.Value.EventIntents);
        Assert.Equal(9, processor.CurrentGameTime);
        Assert.Equal(weatherBefore, weather.ExportSnapshot());
        Assert.True(timeService.SetPaused(CalendarWeatherTestSupport.GameDomain, false).IsSuccess);
        Assert.True(timeService.AdvanceTo(new SimulationTick(101)).IsSuccess);
        Result<SeasonBoundaryProcessResult> resumed = processor.AdvanceToCurrentTime();

        Assert.True(resumed.IsSuccess, resumed.Error.Message);
        Assert.Equal(
            [new SeasonStarted(CalendarA, new SeasonId("summer"), 1, 10)],
            resumed.Value.EventIntents.ToArray());
    }

    [Fact]
    public void AdvanceToCurrentTime_DoubleSpeed_MatchesNormalSpeedResults()
    {
        TimeDomainService normalTime = CalendarWeatherTestSupport.TimeService(
            rate: new RationalRate(1, 1));
        TimeDomainService doubleTime = CalendarWeatherTestSupport.TimeService(
            rate: new RationalRate(2, 1));
        CalendarService normalCalendars = CalendarWeatherTestSupport.CreateService(
            normalTime,
            CalendarWeatherTestSupport.StandardCalendar("cal.a"));
        CalendarService doubleCalendars = CalendarWeatherTestSupport.CreateService(
            doubleTime,
            CalendarWeatherTestSupport.StandardCalendar("cal.a"));
        WeatherEvolutionProcessor normalWeather =
            CalendarWeatherTestSupport.CreateWeatherProcessor();
        WeatherEvolutionProcessor doubleWeather =
            CalendarWeatherTestSupport.CreateWeatherProcessor();
        SeasonBoundaryProcessor normalProcessor = new(normalCalendars, normalWeather);
        SeasonBoundaryProcessor doubleProcessor = new(doubleCalendars, doubleWeather);
        Assert.True(normalTime.AdvanceTo(new SimulationTick(20)).IsSuccess);
        Assert.True(doubleTime.AdvanceTo(new SimulationTick(10)).IsSuccess);

        Result<SeasonBoundaryProcessResult> normalResult = normalProcessor.AdvanceToCurrentTime();
        Result<SeasonBoundaryProcessResult> doubleResult = doubleProcessor.AdvanceToCurrentTime();

        Assert.True(normalResult.IsSuccess, normalResult.Error.Message);
        Assert.True(doubleResult.IsSuccess, doubleResult.Error.Message);
        Assert.Equal(
            normalResult.Value.EventIntents.ToArray(),
            doubleResult.Value.EventIntents.ToArray());
        Assert.Equal(
            normalResult.Value.Boundaries.ToArray(),
            doubleResult.Value.Boundaries.ToArray());
        Assert.Equal(normalWeather.CurrentState, doubleWeather.CurrentState);
        Assert.Equal(20, doubleProcessor.CurrentGameTime);
    }

    [Fact]
    public void SeasonStarted_TypeId_IsStable()
    {
        SeasonStarted started = new(CalendarA, new SeasonId("spring"), 0, 0);

        Assert.Equal(new EventTypeId("gsr.calendar.season-started"), started.TypeId);
    }

    [Fact]
    public void SeasonBoundaryProcessor_NullCalendars_ThrowsArgumentNullException()
    {
        Assert.Throws<ArgumentNullException>(() => new SeasonBoundaryProcessor(null!));
    }
}
