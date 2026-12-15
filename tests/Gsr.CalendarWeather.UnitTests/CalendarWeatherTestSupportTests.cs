using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Messages;
using Gsr.Abstractions.Numerics;
using Gsr.Abstractions.Random;
using Gsr.Abstractions.Results;
using Gsr.Domains.CalendarWeather.Contracts;
using Gsr.Domains.CalendarWeather.Runtime;
using Gsr.Time.Contracts;
using Gsr.Time.Runtime;
using Xunit;

namespace Gsr.CalendarWeather.UnitTests;

internal static class CalendarWeatherTestSupport
{
    internal static readonly TimeDomainId GameDomain = new("gsr.time.game");
    internal static readonly TimeDomainId OtherDomain = new("gsr.time.other");
    internal static readonly WorldId TestWorld = new(7, 8);
    internal static readonly StableId TestOwner = new(9, 10);
    internal static readonly RngStreamKey WeatherStreamKey = new(
        TestWorld,
        TestOwner,
        "gsr.test.weather",
        1);

    internal static CalendarId CalendarId(string value) => new(value);

    internal static SeasonId SeasonId(string value) => new(value);

    internal static Fixed64 Fixed(long value) => Fixed64.FromInt64(value);

    internal static Fixed64 Raw(long raw) => Fixed64.FromRaw(raw);

    internal static CalendarDefinition Definition(
        string id,
        int daysPerYear,
        int ticksPerDay,
        params (string Season, int StartDay)[] seasons)
    {
        List<(SeasonId Season, int StartDay)> entries = new();
        foreach ((string season, int startDay) in seasons)
        {
            entries.Add((new SeasonId(season), startDay));
        }

        return new CalendarDefinition(new CalendarId(id), daysPerYear, entries, ticksPerDay);
    }

    internal static CalendarRegistrationOptions Options(
        CalendarDefinition definition,
        params CalendarYearRule[] rules)
        => new(definition, rules);

    internal static TimeDomainService TimeService(
        long elapsedUnits = 0,
        RationalRate? rate = null,
        bool paused = false)
    {
        RationalRate effectiveRate = rate ?? new RationalRate(1, 1);
        TimeDomainState state = new(
            GameDomain,
            elapsedUnits,
            0,
            effectiveRate,
            paused,
            TimeDomainPausePolicy.Freeze,
            0);
        return new TimeDomainService(new SimulationTick(0), new[] { state });
    }

    internal static CalendarService CreateService(
        TimeDomainService timeService,
        params CalendarDefinition[] definitions)
    {
        CalendarService service = new(timeService, GameDomain);
        foreach (CalendarDefinition definition in definitions)
        {
            Result<Unit> registered = service.RegisterCalendar(definition);
            Assert.True(registered.IsSuccess, registered.Error.Message);
        }

        return service;
    }

    internal static CalendarService CreateServiceWithOptions(
        TimeDomainService timeService,
        params CalendarRegistrationOptions[] options)
    {
        CalendarService service = new(timeService, GameDomain);
        foreach (CalendarRegistrationOptions option in options)
        {
            Result<Unit> registered = service.RegisterCalendar(option);
            Assert.True(registered.IsSuccess, registered.Error.Message);
        }

        return service;
    }

    internal static CalendarDefinition StandardCalendar(string id = "cal.a")
        => Definition(
            id,
            daysPerYear: 10,
            ticksPerDay: 2,
            ("spring", 0),
            ("summer", 5));

    internal static WeatherEvolutionProcessor CreateWeatherProcessor(
        WeatherTestRandomStream? stream = null,
        long interval = 10,
        CalendarId? calendar = null,
        WeatherZoneId? zone = null)
    {
        CalendarId effectiveCalendar = calendar ?? new CalendarId("cal.a");
        WeatherZoneId effectiveZone = zone ?? new WeatherZoneId("zone.a");
        return new WeatherEvolutionProcessor(
            effectiveCalendar,
            effectiveZone,
            interval,
            stream ?? new WeatherTestRandomStream(WeatherStreamKey));
    }

    internal static WeatherTestRandomStream RestoredWeatherStream(WeatherSnapshot snapshot)
        => new(snapshot.StreamKey, snapshot.RngState);
}

internal sealed class WeatherTestRandomStream : IRandomStream
{
    internal const string AlgorithmIdValue = "test.deterministic";
    internal const string SeedDerivationIdValue = "test.seed";

    private readonly int _conditionIndex;
    private readonly long _unitRaw;

    internal WeatherTestRandomStream(
        RngStreamKey key,
        RngStateDto? restoredState = null,
        int conditionIndex = 2,
        long unitRaw = 3L << 30)
    {
        Key = key;
        _conditionIndex = conditionIndex;
        _unitRaw = unitRaw;
        DrawCount = restoredState is null ? 0 : restoredState.DrawCount;
    }

    public RngStreamKey Key { get; }

    public ulong DrawCount { get; private set; }

    public ulong NextUInt64()
    {
        DrawCount++;
        return (ulong)_conditionIndex;
    }

    public int NextInt32(int exclusiveUpperBound)
    {
        if (exclusiveUpperBound <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(exclusiveUpperBound));
        }

        DrawCount++;
        return _conditionIndex % exclusiveUpperBound;
    }

    public Fixed64 NextUnitFixed64()
    {
        NextUInt64();
        return Fixed64.FromRaw(_unitRaw);
    }

    public RngStateDto Capture() => new(
        AlgorithmIdValue,
        1,
        SeedDerivationIdValue,
        1,
        101,
        202,
        303,
        404,
        DrawCount);
}
