using Gsr.Abstractions.Results;
using Gsr.Domains.CalendarWeather.Contracts;
using Gsr.Domains.CalendarWeather.Runtime;
using Gsr.Time.Runtime;
using Xunit;

namespace Gsr.CalendarWeather.UnitTests;

public sealed class CalendarServiceDateTests
{
    private static readonly CalendarId CalendarA = new("cal.a");
    private static readonly CalendarId CalendarB = new("cal.b");

    [Theory]
    [InlineData(0, 0, 0, 0)]
    [InlineData(9, 0, 4, 1)]
    [InlineData(10, 0, 5, 0)]
    [InlineData(11, 0, 5, 1)]
    [InlineData(19, 0, 9, 1)]
    [InlineData(20, 1, 0, 0)]
    [InlineData(39, 1, 9, 1)]
    [InlineData(40, 2, 0, 0)]
    public void GetDate_StandardCalendar_ReturnsExactZeroBasedDate(
        long elapsed,
        long expectedYear,
        int expectedDayOfYear,
        int expectedTickOfDay)
    {
        TimeDomainService timeService = CalendarWeatherTestSupport.TimeService(elapsed);
        CalendarService service = CalendarWeatherTestSupport.CreateService(
            timeService,
            CalendarWeatherTestSupport.StandardCalendar("cal.a"));

        CalendarDate date = service.GetDate(CalendarA);

        Assert.Equal(new CalendarDate(expectedYear, expectedDayOfYear, expectedTickOfDay), date);
    }

    [Fact]
    public void GetDate_LeapYearRule_AddsExtraDayOnConfiguredYears()
    {
        CalendarService service = CalendarWeatherTestSupport.CreateServiceWithOptions(
            CalendarWeatherTestSupport.TimeService(),
            new CalendarRegistrationOptions(
                CalendarWeatherTestSupport.Definition(
                    "cal.a",
                    4,
                    1,
                    ("winter", 0),
                    ("spring", 2)),
                new[] { CalendarYearRule.EveryNYears(2, 1) }));

        Assert.Equal(new CalendarDate(1, 0, 0), service.ComputeDate(CalendarA, 5).Value);
        Assert.Equal(new CalendarDate(1, 3, 0), service.ComputeDate(CalendarA, 8).Value);
        Assert.Equal(new CalendarDate(2, 0, 0), service.ComputeDate(CalendarA, 9).Value);
        Assert.Equal(new CalendarDate(2, 4, 0), service.ComputeDate(CalendarA, 13).Value);
        Assert.Equal(new CalendarDate(3, 0, 0), service.ComputeDate(CalendarA, 14).Value);
    }

    [Fact]
    public void EnumerateBoundariesInRange_LeapYearRule_ReturnsShiftedBoundariesWithStableOrdinals()
    {
        CalendarService service = CalendarWeatherTestSupport.CreateServiceWithOptions(
            CalendarWeatherTestSupport.TimeService(),
            new CalendarRegistrationOptions(
                CalendarWeatherTestSupport.Definition(
                    "cal.a",
                    4,
                    1,
                    ("winter", 0),
                    ("spring", 2)),
                new[] { CalendarYearRule.EveryNYears(2, 1) }));

        Result<IReadOnlyList<SeasonBoundaryOccurrence>> result = service.EnumerateBoundariesInRange(
            CalendarA,
            fromGameTimeExclusive: 0,
            toGameTimeInclusive: 14,
            maxCount: 10);

        Assert.True(result.IsSuccess, result.Error.Message);
        Assert.Equal(
            [
                new SeasonBoundaryOccurrence(CalendarA, new SeasonId("spring"), 1, 2),
                new SeasonBoundaryOccurrence(CalendarA, new SeasonId("winter"), 2, 5),
                new SeasonBoundaryOccurrence(CalendarA, new SeasonId("spring"), 3, 7),
                new SeasonBoundaryOccurrence(CalendarA, new SeasonId("winter"), 4, 9),
                new SeasonBoundaryOccurrence(CalendarA, new SeasonId("spring"), 5, 11),
                new SeasonBoundaryOccurrence(CalendarA, new SeasonId("winter"), 6, 14),
            ],
            result.Value.ToArray());
    }

    [Fact]
    public void GetUpcomingBoundaryOccurrences_LeapYearRuleInclusiveStart_ReturnsBoundaryAtCurrentTime()
    {
        CalendarService service = CalendarWeatherTestSupport.CreateServiceWithOptions(
            CalendarWeatherTestSupport.TimeService(),
            new CalendarRegistrationOptions(
                CalendarWeatherTestSupport.Definition(
                    "cal.a",
                    4,
                    1,
                    ("winter", 0),
                    ("spring", 2)),
                new[] { CalendarYearRule.EveryNYears(2, 1) }));

        Result<IReadOnlyList<SeasonBoundaryOccurrence>> result =
            service.GetUpcomingBoundaryOccurrences(CalendarA, fromGameTimeInclusive: 14, maxCount: 2);

        Assert.True(result.IsSuccess, result.Error.Message);
        Assert.Equal(
            [
                new SeasonBoundaryOccurrence(CalendarA, new SeasonId("winter"), 6, 14),
                new SeasonBoundaryOccurrence(CalendarA, new SeasonId("spring"), 7, 16),
            ],
            result.Value.ToArray());
    }

    [Fact]
    public void EnumerateBoundariesInRange_MultipleLeapRules_AddsExtraDaysAdditively()
    {
        CalendarService service = CalendarWeatherTestSupport.CreateServiceWithOptions(
            CalendarWeatherTestSupport.TimeService(),
            new CalendarRegistrationOptions(
                CalendarWeatherTestSupport.Definition("cal.a", 4, 1, ("only", 0)),
                new[]
                {
                    CalendarYearRule.EveryNYears(2, 1),
                    CalendarYearRule.EveryNYears(3, 2),
                }));

        Result<IReadOnlyList<SeasonBoundaryOccurrence>> result = service.EnumerateBoundariesInRange(
            CalendarA,
            fromGameTimeExclusive: 0,
            toGameTimeInclusive: 31,
            maxCount: 10);

        Assert.True(result.IsSuccess, result.Error.Message);
        Assert.Equal(
            [
                new SeasonBoundaryOccurrence(CalendarA, new SeasonId("only"), 1, 7),
                new SeasonBoundaryOccurrence(CalendarA, new SeasonId("only"), 2, 11),
                new SeasonBoundaryOccurrence(CalendarA, new SeasonId("only"), 3, 16),
                new SeasonBoundaryOccurrence(CalendarA, new SeasonId("only"), 4, 22),
                new SeasonBoundaryOccurrence(CalendarA, new SeasonId("only"), 5, 27),
                new SeasonBoundaryOccurrence(CalendarA, new SeasonId("only"), 6, 31),
            ],
            result.Value.ToArray());
    }

    [Fact]
    public void GetUpcomingBoundaries_AtBoundary_InclusiveAndAscending()
    {
        TimeDomainService timeService = CalendarWeatherTestSupport.TimeService(elapsedUnits: 10);
        CalendarService service = CalendarWeatherTestSupport.CreateService(
            timeService,
            CalendarWeatherTestSupport.StandardCalendar("cal.a"));

        IReadOnlyList<SeasonBoundary> boundaries = service.GetUpcomingBoundaries(CalendarA, 3);

        Assert.Equal(
            [
                new SeasonBoundary(CalendarA, new SeasonId("summer"), 10),
                new SeasonBoundary(CalendarA, new SeasonId("spring"), 20),
                new SeasonBoundary(CalendarA, new SeasonId("summer"), 30),
            ],
            boundaries.ToArray());
    }

    [Fact]
    public void GetUpcomingBoundaries_JustAfterBoundary_SkipsPastBoundary()
    {
        TimeDomainService timeService = CalendarWeatherTestSupport.TimeService(elapsedUnits: 11);
        CalendarService service = CalendarWeatherTestSupport.CreateService(
            timeService,
            CalendarWeatherTestSupport.StandardCalendar("cal.a"));

        IReadOnlyList<SeasonBoundary> boundaries = service.GetUpcomingBoundaries(CalendarA, 2);

        Assert.Equal(
            [
                new SeasonBoundary(CalendarA, new SeasonId("spring"), 20),
                new SeasonBoundary(CalendarA, new SeasonId("summer"), 30),
            ],
            boundaries.ToArray());
    }

    [Fact]
    public void GetUpcomingBoundaries_JustBeforeBoundary_ReturnsPendingBoundary()
    {
        TimeDomainService timeService = CalendarWeatherTestSupport.TimeService(elapsedUnits: 9);
        CalendarService service = CalendarWeatherTestSupport.CreateService(
            timeService,
            CalendarWeatherTestSupport.StandardCalendar("cal.a"));

        IReadOnlyList<SeasonBoundary> boundaries = service.GetUpcomingBoundaries(CalendarA, 1);

        Assert.Equal(
            [new SeasonBoundary(CalendarA, new SeasonId("summer"), 10)],
            boundaries.ToArray());
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(CalendarService.MaxBoundaryCount + 1)]
    public void GetUpcomingBoundaries_InvalidMaxCount_ThrowsArgumentOutOfRangeException(int maxCount)
    {
        CalendarService service = CalendarWeatherTestSupport.CreateService(
            CalendarWeatherTestSupport.TimeService(),
            CalendarWeatherTestSupport.StandardCalendar("cal.a"));

        Assert.Throws<ArgumentOutOfRangeException>(
            () => service.GetUpcomingBoundaries(CalendarA, maxCount));
    }

    [Fact]
    public void GetUpcomingBoundaries_UnknownCalendar_ThrowsKeyNotFoundException()
    {
        CalendarService service = CalendarWeatherTestSupport.CreateService(
            CalendarWeatherTestSupport.TimeService());

        Assert.Throws<KeyNotFoundException>(() => service.GetUpcomingBoundaries(CalendarA, 1));
    }

    [Fact]
    public void GetUpcomingBoundaries_BoundaryAfterInt64Max_ThrowsOverflowException()
    {
        TimeDomainService timeService = CalendarWeatherTestSupport.TimeService(
            elapsedUnits: long.MaxValue);
        CalendarService service = CalendarWeatherTestSupport.CreateService(
            timeService,
            CalendarWeatherTestSupport.Definition("cal.a", 1, 1, ("only", 0)));

        Assert.Throws<OverflowException>(() => service.GetUpcomingBoundaries(CalendarA, 2));
    }

    [Fact]
    public void GetUpcomingBoundaryOccurrences_BoundaryAfterInt64Max_ReturnsBudgetExceeded()
    {
        TimeDomainService timeService = CalendarWeatherTestSupport.TimeService(
            elapsedUnits: long.MaxValue);
        CalendarService service = CalendarWeatherTestSupport.CreateService(
            timeService,
            CalendarWeatherTestSupport.Definition("cal.a", 1, 1, ("only", 0)));

        Result<IReadOnlyList<SeasonBoundaryOccurrence>> result =
            service.GetUpcomingBoundaryOccurrences(CalendarA, long.MaxValue, 2);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.BudgetExceeded, result.Error.Code);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(CalendarService.MaxBoundaryCount + 1)]
    public void GetUpcomingBoundaryOccurrences_InvalidMaxCount_ReturnsValidationFailed(int maxCount)
    {
        CalendarService service = CalendarWeatherTestSupport.CreateService(
            CalendarWeatherTestSupport.TimeService(),
            CalendarWeatherTestSupport.StandardCalendar("cal.a"));

        Result<IReadOnlyList<SeasonBoundaryOccurrence>> result =
            service.GetUpcomingBoundaryOccurrences(CalendarA, 0, maxCount);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Fact]
    public void GetUpcomingBoundaryOccurrences_NegativeTime_ReturnsValidationFailed()
    {
        CalendarService service = CalendarWeatherTestSupport.CreateService(
            CalendarWeatherTestSupport.TimeService(),
            CalendarWeatherTestSupport.StandardCalendar("cal.a"));

        Result<IReadOnlyList<SeasonBoundaryOccurrence>> result =
            service.GetUpcomingBoundaryOccurrences(CalendarA, -1, 1);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Fact]
    public void GetUpcomingBoundaryOccurrences_UnknownCalendar_ReturnsNotFound()
    {
        CalendarService service = CalendarWeatherTestSupport.CreateService(
            CalendarWeatherTestSupport.TimeService());

        Result<IReadOnlyList<SeasonBoundaryOccurrence>> result =
            service.GetUpcomingBoundaryOccurrences(CalendarA, 0, 1);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.NotFound, result.Error.Code);
    }

    [Fact]
    public void GetUpcomingBoundaryOccurrences_InvalidCalendarId_ReturnsInvalidArgument()
    {
        CalendarService service = CalendarWeatherTestSupport.CreateService(
            CalendarWeatherTestSupport.TimeService());

        Result<IReadOnlyList<SeasonBoundaryOccurrence>> result =
            service.GetUpcomingBoundaryOccurrences(new CalendarId(" "), 0, 1);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.InvalidArgument, result.Error.Code);
    }

    [Fact]
    public void EnumerateBoundariesInRange_SingleCalendar_UsesExclusiveLowerInclusiveUpper()
    {
        CalendarService service = CalendarWeatherTestSupport.CreateService(
            CalendarWeatherTestSupport.TimeService(),
            CalendarWeatherTestSupport.StandardCalendar("cal.a"));

        Result<IReadOnlyList<SeasonBoundaryOccurrence>> result = service.EnumerateBoundariesInRange(
            CalendarA,
            fromGameTimeExclusive: 10,
            toGameTimeInclusive: 20,
            maxCount: 10);

        Assert.True(result.IsSuccess, result.Error.Message);
        Assert.Equal(
            [new SeasonBoundaryOccurrence(CalendarA, new SeasonId("spring"), 2, 20)],
            result.Value.ToArray());
    }

    [Fact]
    public void EnumerateBoundariesInRange_AllCalendars_SortsByCalendarIdThenStartTime()
    {
        TimeDomainService timeService = CalendarWeatherTestSupport.TimeService();
        CalendarDefinition calendarA = CalendarWeatherTestSupport.Definition(
            "cal.a",
            4,
            1,
            ("a0", 0),
            ("a1", 2));
        CalendarDefinition calendarB = CalendarWeatherTestSupport.Definition(
            "cal.b",
            3,
            1,
            ("b0", 0),
            ("b1", 1));
        CalendarService service = CalendarWeatherTestSupport.CreateService(
            timeService);
        Assert.True(service.RegisterCalendar(calendarB).IsSuccess);
        Assert.True(service.RegisterCalendar(calendarA).IsSuccess);

        Result<IReadOnlyList<SeasonBoundaryOccurrence>> result =
            service.EnumerateBoundariesInRange(0, 6, 20);

        Assert.True(result.IsSuccess, result.Error.Message);
        Assert.Equal(
            [
                new SeasonBoundaryOccurrence(CalendarA, new SeasonId("a1"), 1, 2),
                new SeasonBoundaryOccurrence(CalendarA, new SeasonId("a0"), 2, 4),
                new SeasonBoundaryOccurrence(CalendarA, new SeasonId("a1"), 3, 6),
                new SeasonBoundaryOccurrence(CalendarB, new SeasonId("b1"), 1, 1),
                new SeasonBoundaryOccurrence(CalendarB, new SeasonId("b0"), 2, 3),
                new SeasonBoundaryOccurrence(CalendarB, new SeasonId("b1"), 3, 4),
                new SeasonBoundaryOccurrence(CalendarB, new SeasonId("b0"), 4, 6),
            ],
            result.Value.ToArray());
    }

    [Fact]
    public void EnumerateBoundariesInRange_MultipleCalendarsSameTime_OrdersByCalendarIdOrdinal()
    {
        CalendarService service = CalendarWeatherTestSupport.CreateService(
            CalendarWeatherTestSupport.TimeService());
        Assert.True(service.RegisterCalendar(CalendarWeatherTestSupport.Definition(
            "cal.b",
            2,
            1,
            ("only", 0))).IsSuccess);
        Assert.True(service.RegisterCalendar(CalendarWeatherTestSupport.Definition(
            "cal.a",
            2,
            1,
            ("only", 0))).IsSuccess);

        Result<IReadOnlyList<SeasonBoundaryOccurrence>> result =
            service.EnumerateBoundariesInRange(1, 2, 10);

        Assert.True(result.IsSuccess, result.Error.Message);
        Assert.Equal(
            [
                new SeasonBoundaryOccurrence(CalendarA, new SeasonId("only"), 1, 2),
                new SeasonBoundaryOccurrence(CalendarB, new SeasonId("only"), 1, 2),
            ],
            result.Value.ToArray());
    }

    [Fact]
    public void EnumerateBoundariesInRange_MaxCountExceeded_ReturnsBudgetExceeded()
    {
        CalendarService service = CalendarWeatherTestSupport.CreateService(
            CalendarWeatherTestSupport.TimeService(),
            CalendarWeatherTestSupport.StandardCalendar("cal.a"));

        Result<IReadOnlyList<SeasonBoundaryOccurrence>> result =
            service.EnumerateBoundariesInRange(CalendarA, 0, 100, maxCount: 2);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.BudgetExceeded, result.Error.Code);
    }

    [Fact]
    public void EnumerateBoundariesInRange_AllCalendarsMaxCountExceeded_ReturnsBudgetExceeded()
    {
        CalendarService service = CalendarWeatherTestSupport.CreateService(
            CalendarWeatherTestSupport.TimeService(),
            CalendarWeatherTestSupport.StandardCalendar("cal.a"),
            CalendarWeatherTestSupport.StandardCalendar("cal.b"));

        Result<IReadOnlyList<SeasonBoundaryOccurrence>> result =
            service.EnumerateBoundariesInRange(0, 100, maxCount: 3);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.BudgetExceeded, result.Error.Code);
    }

    [Fact]
    public void EnumerateBoundariesInRange_ReversedRange_ReturnsValidationFailed()
    {
        CalendarService service = CalendarWeatherTestSupport.CreateService(
            CalendarWeatherTestSupport.TimeService(),
            CalendarWeatherTestSupport.StandardCalendar("cal.a"));

        Result<IReadOnlyList<SeasonBoundaryOccurrence>> result =
            service.EnumerateBoundariesInRange(CalendarA, 20, 10, 10);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Fact]
    public void EnumerateBoundariesInRange_NegativeTime_ReturnsValidationFailed()
    {
        CalendarService service = CalendarWeatherTestSupport.CreateService(
            CalendarWeatherTestSupport.TimeService(),
            CalendarWeatherTestSupport.StandardCalendar("cal.a"));

        Result<IReadOnlyList<SeasonBoundaryOccurrence>> result =
            service.EnumerateBoundariesInRange(CalendarA, -1, 10, 10);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(CalendarService.MaxBoundaryCount + 1)]
    public void EnumerateBoundariesInRange_InvalidMaxCount_ReturnsValidationFailed(int maxCount)
    {
        CalendarService service = CalendarWeatherTestSupport.CreateService(
            CalendarWeatherTestSupport.TimeService(),
            CalendarWeatherTestSupport.StandardCalendar("cal.a"));

        Result<IReadOnlyList<SeasonBoundaryOccurrence>> result =
            service.EnumerateBoundariesInRange(CalendarA, 0, 10, maxCount);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Fact]
    public void EnumerateBoundariesInRange_UnknownCalendar_ReturnsNotFound()
    {
        CalendarService service = CalendarWeatherTestSupport.CreateService(
            CalendarWeatherTestSupport.TimeService());

        Result<IReadOnlyList<SeasonBoundaryOccurrence>> result =
            service.EnumerateBoundariesInRange(CalendarA, 0, 10, 10);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.NotFound, result.Error.Code);
    }

    [Fact]
    public void ComputeDate_NegativeGameTime_ReturnsValidationFailed()
    {
        CalendarService service = CalendarWeatherTestSupport.CreateService(
            CalendarWeatherTestSupport.TimeService(),
            CalendarWeatherTestSupport.StandardCalendar("cal.a"));

        Result<CalendarDate> result = service.ComputeDate(CalendarA, -1);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Fact]
    public void ComputeDate_UnknownCalendar_ReturnsNotFound()
    {
        CalendarService service = CalendarWeatherTestSupport.CreateService(
            CalendarWeatherTestSupport.TimeService());

        Result<CalendarDate> result = service.ComputeDate(CalendarA, 0);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.NotFound, result.Error.Code);
    }

    [Fact]
    public void ComputeDate_InvalidCalendarId_ReturnsInvalidArgument()
    {
        CalendarService service = CalendarWeatherTestSupport.CreateService(
            CalendarWeatherTestSupport.TimeService());

        Result<CalendarDate> result = service.ComputeDate(new CalendarId(" "), 0);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.InvalidArgument, result.Error.Code);
    }

    [Theory]
    [InlineData(0, 1)]
    [InlineData(9, 1)]
    [InlineData(10, 2)]
    [InlineData(19, 2)]
    public void GetNextBoundaryOccurrence_ExclusiveAfterBoundary_ReturnsStrictlyNext(
        long afterGameTime,
        long expectedOrdinal)
    {
        CalendarService service = CalendarWeatherTestSupport.CreateService(
            CalendarWeatherTestSupport.TimeService(),
            CalendarWeatherTestSupport.StandardCalendar("cal.a"));

        Result<SeasonBoundaryOccurrence> result =
            service.GetNextBoundaryOccurrence(CalendarA, afterGameTime);

        Assert.True(result.IsSuccess, result.Error.Message);
        Assert.Equal(expectedOrdinal, result.Value.SeasonOrdinal);
        Assert.Equal(expectedOrdinal * 10, result.Value.StartGameTime);
    }

    [Fact]
    public void GetNextBoundaryOccurrence_NegativeTime_ReturnsValidationFailed()
    {
        CalendarService service = CalendarWeatherTestSupport.CreateService(
            CalendarWeatherTestSupport.TimeService(),
            CalendarWeatherTestSupport.StandardCalendar("cal.a"));

        Result<SeasonBoundaryOccurrence> result = service.GetNextBoundaryOccurrence(CalendarA, -1);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Fact]
    public void GetBoundaryOccurrence_ValidOrdinal_ReturnsExactBoundary()
    {
        CalendarService service = CalendarWeatherTestSupport.CreateService(
            CalendarWeatherTestSupport.TimeService(),
            CalendarWeatherTestSupport.StandardCalendar("cal.a"));

        Result<SeasonBoundaryOccurrence> result = service.GetBoundaryOccurrence(CalendarA, 3);

        Assert.True(result.IsSuccess, result.Error.Message);
        Assert.Equal(
            new SeasonBoundaryOccurrence(CalendarA, new SeasonId("summer"), 3, 30),
            result.Value);
    }

    [Fact]
    public void GetBoundaryOccurrence_NegativeOrdinal_ReturnsValidationFailed()
    {
        CalendarService service = CalendarWeatherTestSupport.CreateService(
            CalendarWeatherTestSupport.TimeService(),
            CalendarWeatherTestSupport.StandardCalendar("cal.a"));

        Result<SeasonBoundaryOccurrence> result = service.GetBoundaryOccurrence(CalendarA, -1);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Fact]
    public void GetBoundaryOccurrence_StartTimeOverflow_ReturnsBudgetExceeded()
    {
        CalendarService service = CalendarWeatherTestSupport.CreateService(
            CalendarWeatherTestSupport.TimeService(),
            CalendarWeatherTestSupport.Definition("cal.a", 1, 2, ("only", 0)));

        Result<SeasonBoundaryOccurrence> result = service.GetBoundaryOccurrence(
            CalendarA,
            long.MaxValue);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.BudgetExceeded, result.Error.Code);
    }

    [Fact]
    public void GetBoundaryOccurrence_UnknownCalendar_ReturnsNotFound()
    {
        CalendarService service = CalendarWeatherTestSupport.CreateService(
            CalendarWeatherTestSupport.TimeService());

        Result<SeasonBoundaryOccurrence> result = service.GetBoundaryOccurrence(CalendarA, 0);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.NotFound, result.Error.Code);
    }
}
