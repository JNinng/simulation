using Gsr.Abstractions.Messages;
using Gsr.Abstractions.Numerics;
using Gsr.Abstractions.Random;
using Gsr.Abstractions.Results;
using Gsr.Abstractions.Serialization;
using Gsr.Events.Contracts;
using Gsr.Time.Contracts;

namespace Gsr.Domains.CalendarWeather.Contracts;

/// <summary>
/// Stable identifier of one registered game calendar. Comparison is culture-independent ordinal.
/// </summary>
public readonly record struct CalendarId(string Value) : IComparable<CalendarId>
{
    public bool IsValid => !string.IsNullOrWhiteSpace(Value);

    public int CompareTo(CalendarId other) => string.CompareOrdinal(Value, other.Value);
}

/// <summary>
/// Stable identifier of a season within a calendar. Comparison is culture-independent ordinal.
/// </summary>
public readonly record struct SeasonId(string Value) : IComparable<SeasonId>
{
    public bool IsValid => !string.IsNullOrWhiteSpace(Value);

    public int CompareTo(SeasonId other) => string.CompareOrdinal(Value, other.Value);
}

/// <summary>
/// Calendar date projected from non-negative integer game time. <see cref="Year"/>, <see cref="DayOfYear"/>,
/// and <see cref="TickOfDay"/> are all zero-based: game time zero maps to year 0, day 0, tick 0.
/// </summary>
public sealed record CalendarDate(long Year, int DayOfYear, int TickOfDay);

/// <summary>
/// Immutable calendar definition. <see cref="DaysPerYear"/> is the base number of days per year before any
/// configured leap-year rule adds extra days. <see cref="Seasons"/> is defensively copied into a read-only list
/// preserving the caller's order; registration validates and normalizes it by ascending <c>StartDay</c>.
/// </summary>
public sealed record CalendarDefinition(
    CalendarId Id,
    int DaysPerYear,
    IReadOnlyList<(SeasonId Season, int StartDay)> Seasons,
    int TicksPerDay)
{
    /// <summary>Read-only defensive copy of the supplied season starts.</summary>
    public IReadOnlyList<(SeasonId Season, int StartDay)> Seasons { get; } = CopySeasons(Seasons);

    private static IReadOnlyList<(SeasonId Season, int StartDay)> CopySeasons(
        IReadOnlyList<(SeasonId Season, int StartDay)>? source)
    {
        if (source is null || source.Count == 0)
        {
            return Array.Empty<(SeasonId Season, int StartDay)>();
        }

        (SeasonId Season, int StartDay)[] copy = new (SeasonId Season, int StartDay)[source.Count];
        for (int index = 0; index < copy.Length; index++)
        {
            copy[index] = source[index];
        }

        return Array.AsReadOnly(copy);
    }
}

/// <summary>
/// Public season boundary without its ordinal. <see cref="StartGameTime"/> is an integer game-time unit on the
/// calendar service's configured game time domain.
/// </summary>
public sealed record SeasonBoundary(CalendarId Calendar, SeasonId Season, long StartGameTime);

/// <summary>
/// Stable season boundary occurrence including its zero-based ordinal. Ordinals start at 0 for the first season
/// of year 0 at game time 0 and increase by one for every season boundary in calendar order.
/// </summary>
public sealed record SeasonBoundaryOccurrence(
    CalendarId Calendar,
    SeasonId Season,
    long SeasonOrdinal,
    long StartGameTime);

/// <summary>
/// Committed season boundary fact. <see cref="TypeId"/> is the stable event type identifier
/// <c>gsr.calendar.season-started</c>. A processor emits it as a typed intent after the boundary is committed;
/// processors never publish directly to an event queue.
/// </summary>
public sealed record SeasonStarted(
    CalendarId Calendar,
    SeasonId Season,
    long SeasonOrdinal,
    long StartGameTime) : IGameEvent
{
    public EventTypeId TypeId => new("gsr.calendar.season-started");
}

/// <summary>
/// Public calendar query and registration port (API-DOMAIN-004). All times are integer game-time units mapped
/// from the injected logical time source, never wall-clock dates.
/// </summary>
public interface ICalendarService
{
    CalendarDate GetDate(CalendarId calendar);

    Result<Unit> RegisterCalendar(CalendarDefinition definition);

    IReadOnlyList<SeasonBoundary> GetUpcomingBoundaries(CalendarId calendar, int maxCount);
}

/// <summary>Deterministic leap-year rule kinds. Values are persisted and must not be renumbered.</summary>
public enum CalendarYearRuleKind : byte
{
    /// <summary>Adds <see cref="CalendarYearRule.ExtraDays"/> when the year matches the interval and anchor.</summary>
    EveryNYears = 1,
}

/// <summary>
/// Optional strong-typed leap-year rule for a calendar. A year <c>y</c> matches when
/// <c>y &gt;= AnchorYear</c> and <c>(y - AnchorYear) % IntervalYears == 0</c>. Multiple rules are additive and
/// evaluated deterministically in ascending year order; no rule means fixed <c>DaysPerYear</c>.
/// </summary>
public sealed record CalendarYearRule(
    CalendarYearRuleKind Kind,
    long IntervalYears,
    int ExtraDays,
    long AnchorYear = 0)
{
    public static CalendarYearRule EveryNYears(long intervalYears, int extraDays, long anchorYear = 0)
        => new(CalendarYearRuleKind.EveryNYears, intervalYears, extraDays, anchorYear);
}

/// <summary>
/// Registration options carrying a calendar definition and its optional leap-year rules. The rule list is
/// defensively copied into a read-only collection.
/// </summary>
public sealed record CalendarRegistrationOptions
{
    public CalendarRegistrationOptions(
        CalendarDefinition definition,
        IReadOnlyList<CalendarYearRule>? yearRules = null)
    {
        Definition = definition;
        YearRules = CopyRules(yearRules);
    }

    public CalendarDefinition Definition { get; }

    public IReadOnlyList<CalendarYearRule> YearRules { get; }

    private static IReadOnlyList<CalendarYearRule> CopyRules(IReadOnlyList<CalendarYearRule>? source)
    {
        if (source is null || source.Count == 0)
        {
            return Array.Empty<CalendarYearRule>();
        }

        CalendarYearRule[] copy = new CalendarYearRule[source.Count];
        for (int index = 0; index < copy.Length; index++)
        {
            copy[index] = source[index];
        }

        return Array.AsReadOnly(copy);
    }
}

/// <summary>Schema identities and versions for persisted calendar/weather DTOs.</summary>
public static class CalendarWeatherSnapshotSchema
{
    public const string CalendarServiceSchemaIdValue = "gsr.calendar-weather.calendar-service.snapshot";
    public const int CalendarServiceSchemaVersion = 1;
    public const string WeatherSchemaIdValue = "gsr.calendar-weather.weather.snapshot";
    public const int WeatherSchemaVersion = 1;
    public const string ProcessorSchemaIdValue = "gsr.calendar-weather.processor.snapshot";
    public const int ProcessorSchemaVersion = 1;

    public static SchemaId CalendarServiceSchema => new(CalendarServiceSchemaIdValue);

    public static SchemaId WeatherSchema => new(WeatherSchemaIdValue);

    public static SchemaId ProcessorSchema => new(ProcessorSchemaIdValue);
}

/// <summary>Stable timer kind and schema constants for pre-scheduled calendar boundary timers.</summary>
public static class CalendarBoundaryTimerContract
{
    public const string TimerKindIdValue = "gsr.calendar-weather.season-boundary-timer";
    public const string PayloadSchemaIdValue = "gsr.calendar-weather.season-boundary-timer.payload";
    public const int PayloadSchemaVersion = 1;

    public static TimerKindId TimerKind => new(TimerKindIdValue);

    public static SchemaId PayloadSchema => new(PayloadSchemaIdValue);
}

/// <summary>Persisted registration of one calendar definition and its leap-year rules.</summary>
public sealed record CalendarRegistrationSnapshot(
    CalendarDefinition Definition,
    IReadOnlyList<CalendarYearRule> YearRules);

/// <summary>
/// Persisted snapshot of calendar service registrations. <see cref="GameTimeDomain"/> is persisted so restore
/// cannot silently bind calendar units to a different time domain.
/// </summary>
public sealed record CalendarServiceSnapshot(
    SchemaId Schema,
    int SchemaVersion,
    TimeDomainId GameTimeDomain,
    IReadOnlyList<CalendarRegistrationSnapshot> Calendars);

/// <summary>Stable ordinal-keyed identifier of a weather zone.</summary>
public readonly record struct WeatherZoneId(string Value) : IComparable<WeatherZoneId>
{
    public bool IsValid => !string.IsNullOrWhiteSpace(Value);

    public int CompareTo(WeatherZoneId other) => string.CompareOrdinal(Value, other.Value);
}

/// <summary>Persistence-stable coarse weather condition. Values are not renumbered.</summary>
public enum WeatherCondition : byte
{
    Clear = 1,
    Cloudy = 2,
    Rain = 3,
    Storm = 4,
}

/// <summary>
/// Immutable weather state for one calendar and zone. Numeric values use <see cref="Fixed64"/>; time is integer
/// game time and <see cref="EvolutionStep"/> counts deterministic evolution steps. It contains no crop semantics,
/// runtime handles, wall-clock timestamps, or delegates.
/// </summary>
public sealed record WeatherState(
    CalendarId Calendar,
    WeatherZoneId Zone,
    long GameTime,
    Fixed64 Temperature,
    Fixed64 Humidity,
    Fixed64 WindSpeed,
    Fixed64 Precipitation,
    WeatherCondition Condition,
    long EvolutionStep);

/// <summary>Result of advancing weather evolution to a target logical game time.</summary>
public sealed record WeatherEvolutionResult(
    long FromGameTime,
    long ToGameTime,
    long StepsAdvanced,
    WeatherState PreviousState,
    WeatherState State);

/// <summary>
/// Dedicated persisted snapshot of one <c>WeatherEvolutionProcessor</c>. It stores the deterministic stream
/// identity and full RNG state together with the weather state, evolution interval, and cursor.
/// </summary>
public sealed record WeatherSnapshot(
    SchemaId Schema,
    int SchemaVersion,
    RngStreamKey StreamKey,
    WeatherState State,
    RngStateDto RngState,
    long EvolutionInterval,
    long LastAdvancedGameTime);

/// <summary>Persisted per-calendar boundary progress: the next season ordinal that has not been processed yet.</summary>
public sealed record CalendarProgressSnapshot(CalendarId Calendar, long NextSeasonOrdinal);

/// <summary>Schema-versioned logical payload of a calendar boundary timer.</summary>
public sealed record CalendarBoundaryTimerPayload(
    CalendarId Calendar,
    SeasonId Season,
    long SeasonOrdinal,
    long StartGameTime);

/// <summary>
/// Strong-typed result of processing logical time. <see cref="EventIntents"/> contains one
/// <see cref="SeasonStarted"/> per newly committed boundary in deterministic order; <see cref="Boundaries"/>
/// mirrors those occurrences with ordinals. No events are published to an event queue by the processor.
/// </summary>
public sealed record SeasonBoundaryProcessResult(
    long FromGameTime,
    long ToGameTime,
    IReadOnlyList<SeasonStarted> EventIntents,
    IReadOnlyList<SeasonBoundaryOccurrence> Boundaries,
    WeatherEvolutionResult? WeatherEvolution);

/// <summary>
/// Dedicated persisted snapshot of the calendar/weather processor. It stores registered calendar definitions,
/// processed boundary cursors, attached weather processor state/RNG state, and boundary timer bindings. It
/// contains no delegates, threads, wall-clock values, or runtime handles.
/// </summary>
public sealed record CalendarWeatherProcessorSnapshot(
    SchemaId Schema,
    int SchemaVersion,
    CalendarServiceSnapshot Calendars,
    long CurrentGameTime,
    bool Started,
    IReadOnlyList<CalendarProgressSnapshot> Progress,
    IReadOnlyList<TimerRecord> ScheduledTimers,
    WeatherSnapshot? Weather);
