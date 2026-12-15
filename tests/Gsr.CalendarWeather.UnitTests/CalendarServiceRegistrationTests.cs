using Gsr.Abstractions.Results;
using Gsr.Domains.CalendarWeather.Contracts;
using Gsr.Domains.CalendarWeather.Runtime;
using Gsr.Time.Runtime;
using Xunit;

namespace Gsr.CalendarWeather.UnitTests;

public sealed class CalendarServiceRegistrationTests
{
    [Fact]
    public void CalendarDefinition_SeasonSourceMutated_DefinitionKeepsReadOnlyCopy()
    {
        List<(SeasonId Season, int StartDay)> source = new()
        {
            (new SeasonId("spring"), 0),
            (new SeasonId("summer"), 5),
        };

        CalendarDefinition definition = new(new CalendarId("cal.a"), 10, source, 2);
        source.Clear();

        Assert.Equal(2, definition.Seasons.Count);
        Assert.Equal(new SeasonId("spring"), definition.Seasons[0].Season);
        Assert.Throws<NotSupportedException>(() =>
            ((IList<(SeasonId Season, int StartDay)>)definition.Seasons)[0] =
                (new SeasonId("winter"), 1));
    }

    [Fact]
    public void RegisterCalendar_NullDefinition_ReturnsValidationFailed()
    {
        CalendarService service = CalendarWeatherTestSupport.CreateService(
            CalendarWeatherTestSupport.TimeService());

        Result<Unit> result = service.RegisterCalendar((CalendarDefinition)null!);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
        Assert.Empty(service.GetRegisteredCalendars());
    }

    [Fact]
    public void RegisterCalendar_EmptyCalendarId_ReturnsValidationFailed()
    {
        CalendarService service = CalendarWeatherTestSupport.CreateService(
            CalendarWeatherTestSupport.TimeService());
        CalendarDefinition definition = CalendarWeatherTestSupport.Definition(
            "   ",
            10,
            2,
            ("spring", 0));

        Result<Unit> result = service.RegisterCalendar(definition);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Fact]
    public void RegisterCalendar_EmptySeasonId_ReturnsValidationFailed()
    {
        CalendarService service = CalendarWeatherTestSupport.CreateService(
            CalendarWeatherTestSupport.TimeService());
        CalendarDefinition definition = CalendarWeatherTestSupport.Definition(
            "cal.a",
            10,
            2,
            (" ", 0));

        Result<Unit> result = service.RegisterCalendar(definition);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void RegisterCalendar_NonPositiveDaysPerYear_ReturnsValidationFailed(int daysPerYear)
    {
        CalendarService service = CalendarWeatherTestSupport.CreateService(
            CalendarWeatherTestSupport.TimeService());
        CalendarDefinition definition = CalendarWeatherTestSupport.Definition(
            "cal.a",
            daysPerYear,
            2,
            ("spring", 0));

        Result<Unit> result = service.RegisterCalendar(definition);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Fact]
    public void RegisterCalendar_DaysPerYearAboveMaximum_ReturnsValidationFailed()
    {
        CalendarService service = CalendarWeatherTestSupport.CreateService(
            CalendarWeatherTestSupport.TimeService());
        CalendarDefinition definition = CalendarWeatherTestSupport.Definition(
            "cal.a",
            CalendarService.MaxDaysPerYear + 1,
            2,
            ("spring", 0));

        Result<Unit> result = service.RegisterCalendar(definition);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void RegisterCalendar_NonPositiveTicksPerDay_ReturnsValidationFailed(int ticksPerDay)
    {
        CalendarService service = CalendarWeatherTestSupport.CreateService(
            CalendarWeatherTestSupport.TimeService());
        CalendarDefinition definition = CalendarWeatherTestSupport.Definition(
            "cal.a",
            10,
            ticksPerDay,
            ("spring", 0));

        Result<Unit> result = service.RegisterCalendar(definition);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Fact]
    public void RegisterCalendar_TicksPerDayAboveMaximum_ReturnsValidationFailed()
    {
        CalendarService service = CalendarWeatherTestSupport.CreateService(
            CalendarWeatherTestSupport.TimeService());
        CalendarDefinition definition = CalendarWeatherTestSupport.Definition(
            "cal.a",
            10,
            CalendarService.MaxTicksPerDay + 1,
            ("spring", 0));

        Result<Unit> result = service.RegisterCalendar(definition);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Fact]
    public void RegisterCalendar_EmptySeasons_ReturnsValidationFailed()
    {
        CalendarService service = CalendarWeatherTestSupport.CreateService(
            CalendarWeatherTestSupport.TimeService());
        CalendarDefinition definition = CalendarWeatherTestSupport.Definition(
            "cal.a",
            10,
            2);

        Result<Unit> result = service.RegisterCalendar(definition);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Fact]
    public void RegisterCalendar_NullSeasonList_ReturnsValidationFailed()
    {
        CalendarService service = CalendarWeatherTestSupport.CreateService(
            CalendarWeatherTestSupport.TimeService());
        CalendarDefinition definition = new(
            new CalendarId("cal.a"),
            10,
            null!,
            2);

        Result<Unit> result = service.RegisterCalendar(definition);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(10)]
    public void RegisterCalendar_StartDayOutsideYear_ReturnsValidationFailed(int startDay)
    {
        CalendarService service = CalendarWeatherTestSupport.CreateService(
            CalendarWeatherTestSupport.TimeService());
        CalendarDefinition definition = CalendarWeatherTestSupport.Definition(
            "cal.a",
            10,
            2,
            ("spring", 0),
            ("summer", startDay));

        Result<Unit> result = service.RegisterCalendar(definition);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Fact]
    public void RegisterCalendar_MissingDayZeroSeason_ReturnsValidationFailed()
    {
        CalendarService service = CalendarWeatherTestSupport.CreateService(
            CalendarWeatherTestSupport.TimeService());
        CalendarDefinition definition = CalendarWeatherTestSupport.Definition(
            "cal.a",
            10,
            2,
            ("summer", 5));

        Result<Unit> result = service.RegisterCalendar(definition);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Fact]
    public void RegisterCalendar_DuplicateSeasonId_ReturnsValidationFailed()
    {
        CalendarService service = CalendarWeatherTestSupport.CreateService(
            CalendarWeatherTestSupport.TimeService());
        CalendarDefinition definition = CalendarWeatherTestSupport.Definition(
            "cal.a",
            10,
            2,
            ("spring", 0),
            ("spring", 5));

        Result<Unit> result = service.RegisterCalendar(definition);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Fact]
    public void RegisterCalendar_DuplicateStartDay_ReturnsValidationFailed()
    {
        CalendarService service = CalendarWeatherTestSupport.CreateService(
            CalendarWeatherTestSupport.TimeService());
        CalendarDefinition definition = CalendarWeatherTestSupport.Definition(
            "cal.a",
            10,
            2,
            ("spring", 0),
            ("summer", 0));

        Result<Unit> result = service.RegisterCalendar(definition);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Fact]
    public void RegisterCalendar_UnsortedSeasons_NormalizesAscendingStartDay()
    {
        CalendarService service = CalendarWeatherTestSupport.CreateService(
            CalendarWeatherTestSupport.TimeService());
        CalendarDefinition definition = CalendarWeatherTestSupport.Definition(
            "cal.a",
            10,
            2,
            ("summer", 5),
            ("spring", 0));

        Result<Unit> result = service.RegisterCalendar(definition);

        Assert.True(result.IsSuccess, result.Error.Message);
        CalendarDefinition stored = service.GetDefinition(new CalendarId("cal.a")).Value;
        Assert.Equal(new SeasonId("spring"), stored.Seasons[0].Season);
        Assert.Equal(0, stored.Seasons[0].StartDay);
        Assert.Equal(new SeasonId("summer"), stored.Seasons[1].Season);
        Assert.Equal(5, stored.Seasons[1].StartDay);
    }

    [Fact]
    public void RegisterCalendar_ValidDefinition_GetDateReturnsZeroBasedEpoch()
    {
        CalendarService service = CalendarWeatherTestSupport.CreateService(
            CalendarWeatherTestSupport.TimeService(),
            CalendarWeatherTestSupport.StandardCalendar());

        CalendarDate date = service.GetDate(new CalendarId("cal.a"));

        Assert.Equal(new CalendarDate(0, 0, 0), date);
    }

    [Fact]
    public void RegisterCalendar_MultipleCalendars_KeepIndependentDefinitions()
    {
        TimeDomainService timeService = CalendarWeatherTestSupport.TimeService(elapsedUnits: 6);
        CalendarDefinition calendarA = CalendarWeatherTestSupport.StandardCalendar("cal.a");
        CalendarDefinition calendarB = CalendarWeatherTestSupport.Definition(
            "cal.b",
            4,
            1,
            ("only", 0));
        CalendarService service = CalendarWeatherTestSupport.CreateService(
            timeService,
            calendarA,
            calendarB);

        CalendarDate dateA = service.GetDate(new CalendarId("cal.a"));
        CalendarDate dateB = service.GetDate(new CalendarId("cal.b"));

        Assert.Equal(new CalendarDate(0, 3, 0), dateA);
        Assert.Equal(new CalendarDate(1, 2, 0), dateB);
    }

    [Fact]
    public void RegisterCalendar_DuplicateCalendarId_ReturnsDuplicateIdentityAndPreservesFirst()
    {
        CalendarService service = CalendarWeatherTestSupport.CreateService(
            CalendarWeatherTestSupport.TimeService(),
            CalendarWeatherTestSupport.StandardCalendar("cal.a"));
        CalendarDefinition replacement = CalendarWeatherTestSupport.Definition(
            "cal.a",
            4,
            1,
            ("only", 0));

        Result<Unit> result = service.RegisterCalendar(replacement);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.DuplicateIdentity, result.Error.Code);
        CalendarDefinition stored = service.GetDefinition(new CalendarId("cal.a")).Value;
        Assert.Equal(10, stored.DaysPerYear);
        Assert.Equal(2, stored.TicksPerDay);
        Assert.Single(service.GetRegisteredCalendars());
    }

    [Fact]
    public void RegisterCalendar_OptionsNull_ReturnsInvalidArgument()
    {
        CalendarService service = CalendarWeatherTestSupport.CreateService(
            CalendarWeatherTestSupport.TimeService());

        Result<Unit> result = service.RegisterCalendar((CalendarRegistrationOptions)null!);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.InvalidArgument, result.Error.Code);
    }

    [Fact]
    public void RegisterCalendar_ZeroRuleInterval_ReturnsValidationFailed()
    {
        CalendarService service = CalendarWeatherTestSupport.CreateService(
            CalendarWeatherTestSupport.TimeService());
        CalendarRegistrationOptions options = CalendarWeatherTestSupport.Options(
            CalendarWeatherTestSupport.StandardCalendar(),
            CalendarYearRule.EveryNYears(0, 1));

        Result<Unit> result = service.RegisterCalendar(options);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Fact]
    public void RegisterCalendar_NonPositiveRuleExtraDays_ReturnsValidationFailed()
    {
        CalendarService service = CalendarWeatherTestSupport.CreateService(
            CalendarWeatherTestSupport.TimeService());
        CalendarRegistrationOptions options = CalendarWeatherTestSupport.Options(
            CalendarWeatherTestSupport.StandardCalendar(),
            CalendarYearRule.EveryNYears(2, 0));

        Result<Unit> result = service.RegisterCalendar(options);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Fact]
    public void RegisterCalendar_NegativeRuleAnchorYear_ReturnsValidationFailed()
    {
        CalendarService service = CalendarWeatherTestSupport.CreateService(
            CalendarWeatherTestSupport.TimeService());
        CalendarRegistrationOptions options = CalendarWeatherTestSupport.Options(
            CalendarWeatherTestSupport.StandardCalendar(),
            CalendarYearRule.EveryNYears(2, 1, -1));

        Result<Unit> result = service.RegisterCalendar(options);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Fact]
    public void RegisterCalendar_UndefinedRuleKind_ReturnsValidationFailed()
    {
        CalendarService service = CalendarWeatherTestSupport.CreateService(
            CalendarWeatherTestSupport.TimeService());
        CalendarRegistrationOptions options = CalendarWeatherTestSupport.Options(
            CalendarWeatherTestSupport.StandardCalendar(),
            new CalendarYearRule((CalendarYearRuleKind)99, 2, 1));

        Result<Unit> result = service.RegisterCalendar(options);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Fact]
    public void RegisterCalendar_RuleExtraDaysAboveMaximum_ReturnsValidationFailed()
    {
        CalendarService service = CalendarWeatherTestSupport.CreateService(
            CalendarWeatherTestSupport.TimeService());
        CalendarRegistrationOptions options = CalendarWeatherTestSupport.Options(
            CalendarWeatherTestSupport.StandardCalendar(),
            CalendarYearRule.EveryNYears(2, CalendarService.MaxExtraDaysPerYear + 1));

        Result<Unit> result = service.RegisterCalendar(options);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Fact]
    public void RegisterCalendar_BasePlusLeapDaysAboveMaximum_ReturnsValidationFailed()
    {
        CalendarService service = CalendarWeatherTestSupport.CreateService(
            CalendarWeatherTestSupport.TimeService());
        CalendarDefinition definition = CalendarWeatherTestSupport.Definition(
            "cal.a",
            CalendarService.MaxDaysPerYear,
            1,
            ("only", 0));
        CalendarRegistrationOptions options = CalendarWeatherTestSupport.Options(
            definition,
            CalendarYearRule.EveryNYears(1, 1));

        Result<Unit> result = service.RegisterCalendar(options);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Fact]
    public void RegisterCalendar_OptionsRuleSourceMutated_RegistrationRetainsRuleCopy()
    {
        List<CalendarYearRule> rules = new()
        {
            CalendarYearRule.EveryNYears(2, 1),
        };
        CalendarRegistrationOptions options = new(
            CalendarWeatherTestSupport.StandardCalendar(),
            rules);
        rules.Clear();
        CalendarService service = CalendarWeatherTestSupport.CreateService(
            CalendarWeatherTestSupport.TimeService());

        Result<Unit> result = service.RegisterCalendar(options);

        Assert.True(result.IsSuccess, result.Error.Message);
        CalendarServiceSnapshot snapshot = service.ExportSnapshot();
        Assert.Single(snapshot.Calendars[0].YearRules);
        Assert.Equal(2, snapshot.Calendars[0].YearRules[0].IntervalYears);
    }

    [Fact]
    public void GetDate_UnknownCalendar_ThrowsKeyNotFoundException()
    {
        CalendarService service = CalendarWeatherTestSupport.CreateService(
            CalendarWeatherTestSupport.TimeService(),
            CalendarWeatherTestSupport.StandardCalendar());

        Assert.Throws<KeyNotFoundException>(() => service.GetDate(new CalendarId("missing")));
    }

    [Fact]
    public void GetDate_InvalidCalendarId_ThrowsArgumentException()
    {
        CalendarService service = CalendarWeatherTestSupport.CreateService(
            CalendarWeatherTestSupport.TimeService());

        Assert.Throws<ArgumentException>(() => service.GetDate(new CalendarId(" ")));
    }

    [Fact]
    public void GetDate_GameTimeDomainNotRegistered_ThrowsInvalidOperationException()
    {
        CalendarService service = new(
            new TimeDomainService(),
            CalendarWeatherTestSupport.GameDomain);
        Result<Unit> registered = service.RegisterCalendar(CalendarWeatherTestSupport.StandardCalendar());
        Assert.True(registered.IsSuccess, registered.Error.Message);

        Assert.Throws<InvalidOperationException>(() => service.GetDate(new CalendarId("cal.a")));
    }

    [Fact]
    public void GetDefinition_UnknownCalendar_ReturnsNotFound()
    {
        CalendarService service = CalendarWeatherTestSupport.CreateService(
            CalendarWeatherTestSupport.TimeService());

        Result<CalendarDefinition> result = service.GetDefinition(new CalendarId("missing"));

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.NotFound, result.Error.Code);
    }

    [Fact]
    public void GetDefinition_InvalidCalendarId_ReturnsInvalidArgument()
    {
        CalendarService service = CalendarWeatherTestSupport.CreateService(
            CalendarWeatherTestSupport.TimeService());

        Result<CalendarDefinition> result = service.GetDefinition(new CalendarId(" "));

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.InvalidArgument, result.Error.Code);
    }

    [Fact]
    public void GetRegisteredCalendars_MultipleRegistrations_ReturnsOrdinalSortedIds()
    {
        CalendarService service = CalendarWeatherTestSupport.CreateService(
            CalendarWeatherTestSupport.TimeService());
        Assert.True(
            service.RegisterCalendar(CalendarWeatherTestSupport.StandardCalendar("cal.b")).IsSuccess);
        Assert.True(
            service.RegisterCalendar(CalendarWeatherTestSupport.StandardCalendar("cal.a")).IsSuccess);

        IReadOnlyList<CalendarId> ids = service.GetRegisteredCalendars();

        Assert.Equal(
            [new CalendarId("cal.a"), new CalendarId("cal.b")],
            ids.ToArray());
    }
}
