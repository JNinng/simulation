using System.Buffers.Binary;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Messages;
using Gsr.Abstractions.Results;
using Gsr.Abstractions.Serialization;
using Gsr.Domains.CalendarWeather.Contracts;
using Gsr.Time.Contracts;

namespace Gsr.Domains.CalendarWeather.Runtime;

/// <summary>
/// Deterministic, thread-safe calendar service implementing <see cref="ICalendarService"/> (API-DOMAIN-004).
/// <para>
/// Game time is a non-negative integer unit count on the configured <see cref="GameTimeDomain"/> of the injected
/// <see cref="ITimeService"/>. Each day contains <see cref="CalendarDefinition.TicksPerDay"/> game-time units.
/// The calendar epoch is game time 0, mapped to year 0, day of year 0, tick of day 0 (all zero-based).
/// </para>
/// <para>
/// Seasons are defined by unique start days covering <c>[0, DaysPerYear)</c> and must include a season starting on
/// day 0; definitions with a leading annual gap are rejected instead of silently assigning those days to another
/// season. Days between a season's start day and the next season's start day belong to that season, and the final
/// season covers through the last day of the year. Optional <see cref="CalendarYearRule"/> values add leap days
/// deterministically by year; with no rules every year has exactly <see cref="CalendarDefinition.DaysPerYear"/>
/// days.
/// </para>
/// <para>
/// Season ordinals are zero-based boundary indices from the calendar epoch: for a calendar with <c>S</c> seasons,
/// the boundary for season index <c>k</c> in year <c>y</c> has ordinal <c>y * S + k</c>. Boundary game time uses
/// checked <see cref="Int128"/> intermediates and rejects values outside <see cref="long"/> rather than wrapping.
/// </para>
/// </summary>
public sealed class CalendarService : ICalendarService
{
    /// <summary>Maximum supported base days per year.</summary>
    public const int MaxDaysPerYear = 1_000_000;

    /// <summary>Maximum supported game-time ticks per day.</summary>
    public const int MaxTicksPerDay = 1_000_000_000;

    /// <summary>Maximum supported boundary count for one query or range enumeration.</summary>
    public const int MaxBoundaryCount = 1_000_000;

    /// <summary>Maximum supported leap-year rules per calendar.</summary>
    public const int MaxYearRules = 64;

    /// <summary>Maximum extra days any combination of leap-year rules may add in one year.</summary>
    public const int MaxExtraDaysPerYear = 366;

    /// <summary>Default logical time domain used for calendar game time.</summary>
    public static TimeDomainId DefaultGameTimeDomain { get; } = new("gsr.time.game");

    private readonly object _sync = new();
    private readonly ITimeService _timeService;
    private readonly TimeDomainId _gameTimeDomain;
    private Dictionary<CalendarId, RegisteredCalendar> _calendars = new();

    public CalendarService(ITimeService timeService)
        : this(timeService, DefaultGameTimeDomain)
    {
    }

    public CalendarService(ITimeService timeService, TimeDomainId gameTimeDomain)
    {
        ArgumentNullException.ThrowIfNull(timeService);
        if (string.IsNullOrWhiteSpace(gameTimeDomain.Value))
        {
            throw new ArgumentException("Game time domain identifier is empty.", nameof(gameTimeDomain));
        }

        _timeService = timeService;
        _gameTimeDomain = gameTimeDomain;
    }

    /// <summary>Logical time domain whose elapsed integer units are interpreted as calendar game time.</summary>
    public TimeDomainId GameTimeDomain => _gameTimeDomain;

    /// <summary>
    /// Maps the current logical game time from the injected time domain to the calendar date. Throws
    /// <see cref="ArgumentException"/> for an empty id, <see cref="KeyNotFoundException"/> for an unregistered
    /// calendar, and <see cref="InvalidOperationException"/> when the bound game time domain cannot be read.
    /// </summary>
    public CalendarDate GetDate(CalendarId calendar)
    {
        if (!calendar.IsValid)
        {
            throw new ArgumentException("Calendar identifier is empty.", nameof(calendar));
        }

        RegisteredCalendar registered = GetRegisteredOrThrow(calendar);
        Result<long> current = GetCurrentGameTime();
        if (!current.IsSuccess)
        {
            throw new InvalidOperationException(
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"Calendar '{calendar.Value}' cannot read game time: {current.Error.Message}"));
        }

        return MapGameTime(registered, current.Value);
    }

    /// <summary>Registers a fixed-length calendar with no leap-year rules.</summary>
    public Result<Unit> RegisterCalendar(CalendarDefinition definition)
        => RegisterCalendarCore(definition, Array.Empty<CalendarYearRule>());

    /// <summary>
    /// Registers a calendar with optional leap-year rules. Invalid definitions or rules return
    /// <see cref="ErrorCode.ValidationFailed"/> without changing the existing registrations; duplicate calendar ids
    /// return <see cref="ErrorCode.DuplicateIdentity"/>.
    /// </summary>
    public Result<Unit> RegisterCalendar(CalendarRegistrationOptions options)
    {
        if (options is null)
        {
            return Result<Unit>.Failure(new GsrError(
                ErrorCode.InvalidArgument,
                "Calendar registration options are null."));
        }

        return RegisterCalendarCore(options.Definition, options.YearRules);
    }

    /// <summary>
    /// Returns upcoming season boundaries from the current logical game time, inclusive of a boundary exactly at
    /// the current time, ordered ascending by start game time. Throws <see cref="ArgumentOutOfRangeException"/> for
    /// a non-positive or oversized <paramref name="maxCount"/>, <see cref="ArgumentException"/> for an empty id,
    /// <see cref="KeyNotFoundException"/> for an unregistered calendar, <see cref="InvalidOperationException"/> when
    /// game time cannot be read, and <see cref="OverflowException"/> when a requested boundary start overflows
    /// <see cref="long"/>.
    /// </summary>
    public IReadOnlyList<SeasonBoundary> GetUpcomingBoundaries(CalendarId calendar, int maxCount)
    {
        if (maxCount <= 0 || maxCount > MaxBoundaryCount)
        {
            throw new ArgumentOutOfRangeException(
                nameof(maxCount),
                maxCount,
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"maxCount must be in [1, {MaxBoundaryCount}]."));
        }

        if (!calendar.IsValid)
        {
            throw new ArgumentException("Calendar identifier is empty.", nameof(calendar));
        }

        GetRegisteredOrThrow(calendar);
        Result<long> current = GetCurrentGameTime();
        if (!current.IsSuccess)
        {
            throw new InvalidOperationException(
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"Calendar '{calendar.Value}' cannot read game time: {current.Error.Message}"));
        }

        Result<IReadOnlyList<SeasonBoundaryOccurrence>> occurrences =
            GetUpcomingBoundaryOccurrences(calendar, current.Value, maxCount);
        if (!occurrences.IsSuccess)
        {
            throw MapQueryFailure(occurrences.Error);
        }

        SeasonBoundary[] boundaries = new SeasonBoundary[occurrences.Value.Count];
        for (int index = 0; index < boundaries.Length; index++)
        {
            SeasonBoundaryOccurrence occurrence = occurrences.Value[index];
            boundaries[index] = new SeasonBoundary(
                occurrence.Calendar,
                occurrence.Season,
                occurrence.StartGameTime);
        }

        return Array.AsReadOnly(boundaries);
    }

    /// <summary>Returns the logical date for an explicit non-negative game-time value as a result.</summary>
    public Result<CalendarDate> ComputeDate(CalendarId calendar, long gameTime)
    {
        if (!calendar.IsValid)
        {
            return Result<CalendarDate>.Failure(new GsrError(
                ErrorCode.InvalidArgument,
                "Calendar identifier is empty."));
        }

        if (!TryGetRegistered(calendar, out RegisteredCalendar? registered))
        {
            return Result<CalendarDate>.Failure(CalendarNotFound(calendar));
        }

        if (gameTime < 0)
        {
            return Result<CalendarDate>.Failure(new GsrError(
                ErrorCode.ValidationFailed,
                "Game time must be non-negative.",
                string.Create(CultureInfo.InvariantCulture, $"GameTime={gameTime}.")));
        }

        return Result<CalendarDate>.Success(MapGameTime(registered, gameTime));
    }

    /// <summary>
    /// Enumerates up to <paramref name="maxCount"/> upcoming boundary occurrences starting at
    /// <paramref name="fromGameTimeInclusive"/> (inclusive). Failures return explicit error results: negative time
    /// or invalid count is <see cref="ErrorCode.ValidationFailed"/>, unknown calendar is
    /// <see cref="ErrorCode.NotFound"/>, and start-time overflow is <see cref="ErrorCode.BudgetExceeded"/>.
    /// </summary>
    public Result<IReadOnlyList<SeasonBoundaryOccurrence>> GetUpcomingBoundaryOccurrences(
        CalendarId calendar,
        long fromGameTimeInclusive,
        int maxCount)
    {
        if (!calendar.IsValid)
        {
            return Result<IReadOnlyList<SeasonBoundaryOccurrence>>.Failure(new GsrError(
                ErrorCode.InvalidArgument,
                "Calendar identifier is empty."));
        }

        if (!TryGetRegistered(calendar, out RegisteredCalendar? registered))
        {
            return Result<IReadOnlyList<SeasonBoundaryOccurrence>>.Failure(CalendarNotFound(calendar));
        }

        if (fromGameTimeInclusive < 0)
        {
            return Result<IReadOnlyList<SeasonBoundaryOccurrence>>.Failure(new GsrError(
                ErrorCode.ValidationFailed,
                "Game time must be non-negative.",
                string.Create(CultureInfo.InvariantCulture, $"FromGameTime={fromGameTimeInclusive}.")));
        }

        if (maxCount <= 0 || maxCount > MaxBoundaryCount)
        {
            return Result<IReadOnlyList<SeasonBoundaryOccurrence>>.Failure(new GsrError(
                ErrorCode.ValidationFailed,
                "Boundary count must be positive and within the supported maximum.",
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"MaxCount={maxCount}; Maximum={MaxBoundaryCount}.")));
        }

        Result<SeasonBoundaryOccurrence[]> occurrences =
            GetUpcomingOccurrencesCore(registered, fromGameTimeInclusive, maxCount);
        if (!occurrences.IsSuccess)
        {
            return Result<IReadOnlyList<SeasonBoundaryOccurrence>>.Failure(occurrences.Error);
        }

        return Result<IReadOnlyList<SeasonBoundaryOccurrence>>.Success(
            Array.AsReadOnly(occurrences.Value));
    }

    /// <summary>
    /// Enumerates every boundary for one calendar in the half-open interval
    /// <c>(fromGameTimeExclusive, toGameTimeInclusive]</c> in ascending start-time/ordinal order. Reversed time
    /// ranges are rejected. If the interval contains more than <paramref name="maxCount"/> boundaries the call
    /// fails with <see cref="ErrorCode.BudgetExceeded"/> instead of truncating.
    /// </summary>
    public Result<IReadOnlyList<SeasonBoundaryOccurrence>> EnumerateBoundariesInRange(
        CalendarId calendar,
        long fromGameTimeExclusive,
        long toGameTimeInclusive,
        int maxCount)
    {
        if (!calendar.IsValid)
        {
            return Result<IReadOnlyList<SeasonBoundaryOccurrence>>.Failure(new GsrError(
                ErrorCode.InvalidArgument,
                "Calendar identifier is empty."));
        }

        if (!TryGetRegistered(calendar, out RegisteredCalendar? registered))
        {
            return Result<IReadOnlyList<SeasonBoundaryOccurrence>>.Failure(CalendarNotFound(calendar));
        }

        Result<Unit> validation = ValidateRangeArguments(
            fromGameTimeExclusive,
            toGameTimeInclusive,
            maxCount);
        if (!validation.IsSuccess)
        {
            return Result<IReadOnlyList<SeasonBoundaryOccurrence>>.Failure(validation.Error);
        }

        Result<SeasonBoundaryOccurrence[]> occurrences = EnumerateCalendarRangeCore(
            registered,
            fromGameTimeExclusive,
            toGameTimeInclusive,
            includeFrom: false,
            maxCount);
        if (!occurrences.IsSuccess)
        {
            return Result<IReadOnlyList<SeasonBoundaryOccurrence>>.Failure(occurrences.Error);
        }

        return Result<IReadOnlyList<SeasonBoundaryOccurrence>>.Success(
            Array.AsReadOnly(occurrences.Value));
    }

    /// <summary>
    /// Enumerates every boundary across all registered calendars in the half-open interval
    /// <c>(fromGameTimeExclusive, toGameTimeInclusive]</c>. Results are sorted by
    /// <c>(CalendarId ordinal, StartGameTime, SeasonOrdinal)</c>. Exceeding <paramref name="maxCount"/> fails
    /// atomically with <see cref="ErrorCode.BudgetExceeded"/>; no boundary is silently skipped.
    /// </summary>
    public Result<IReadOnlyList<SeasonBoundaryOccurrence>> EnumerateBoundariesInRange(
        long fromGameTimeExclusive,
        long toGameTimeInclusive,
        int maxCount)
        => EnumerateAllCalendarsRangeCore(
            fromGameTimeExclusive,
            toGameTimeInclusive,
            includeFrom: false,
            maxCount);

    /// <summary>Returns the boundary occurrence for a zero-based global season ordinal.</summary>
    public Result<SeasonBoundaryOccurrence> GetBoundaryOccurrence(CalendarId calendar, long seasonOrdinal)
    {
        if (!calendar.IsValid)
        {
            return Result<SeasonBoundaryOccurrence>.Failure(new GsrError(
                ErrorCode.InvalidArgument,
                "Calendar identifier is empty."));
        }

        if (!TryGetRegistered(calendar, out RegisteredCalendar? registered))
        {
            return Result<SeasonBoundaryOccurrence>.Failure(CalendarNotFound(calendar));
        }

        if (seasonOrdinal < 0)
        {
            return Result<SeasonBoundaryOccurrence>.Failure(new GsrError(
                ErrorCode.ValidationFailed,
                "Season ordinal must be non-negative.",
                string.Create(CultureInfo.InvariantCulture, $"SeasonOrdinal={seasonOrdinal}.")));
        }

        int seasonCount = registered.Definition.Seasons.Count;
        long year = seasonOrdinal / seasonCount;
        int seasonIndex = (int)(seasonOrdinal % seasonCount);
        if (!TryCreateOccurrence(
                registered,
                year,
                seasonIndex,
                out SeasonBoundaryOccurrence occurrence,
                out GsrError error))
        {
            return Result<SeasonBoundaryOccurrence>.Failure(error);
        }

        return Result<SeasonBoundaryOccurrence>.Success(occurrence);
    }

    /// <summary>
    /// Returns the first boundary strictly after <paramref name="afterGameTimeExclusive"/>. Negative time is
    /// rejected and an unrepresentable next boundary fails with <see cref="ErrorCode.BudgetExceeded"/>.
    /// </summary>
    public Result<SeasonBoundaryOccurrence> GetNextBoundaryOccurrence(
        CalendarId calendar,
        long afterGameTimeExclusive)
    {
        if (!calendar.IsValid)
        {
            return Result<SeasonBoundaryOccurrence>.Failure(new GsrError(
                ErrorCode.InvalidArgument,
                "Calendar identifier is empty."));
        }

        if (!TryGetRegistered(calendar, out RegisteredCalendar? registered))
        {
            return Result<SeasonBoundaryOccurrence>.Failure(CalendarNotFound(calendar));
        }

        if (afterGameTimeExclusive < 0)
        {
            return Result<SeasonBoundaryOccurrence>.Failure(new GsrError(
                ErrorCode.ValidationFailed,
                "Game time must be non-negative.",
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"AfterGameTime={afterGameTimeExclusive}.")));
        }

        CalendarDate date = MapGameTime(registered, afterGameTimeExclusive);
        int seasonIndex = FindSeasonIndex(registered, date.DayOfYear);
        long year = date.Year;
        seasonIndex++;
        if (seasonIndex == registered.Definition.Seasons.Count)
        {
            seasonIndex = 0;
            if (year == long.MaxValue)
            {
                return Result<SeasonBoundaryOccurrence>.Failure(new GsrError(
                    ErrorCode.BudgetExceeded,
                    "Next calendar boundary start game time overflows Int64."));
            }

            year++;
        }

        if (!TryCreateOccurrence(
                registered,
                year,
                seasonIndex,
                out SeasonBoundaryOccurrence occurrence,
                out GsrError error))
        {
            return Result<SeasonBoundaryOccurrence>.Failure(error);
        }

        return Result<SeasonBoundaryOccurrence>.Success(occurrence);
    }

    /// <summary>Returns registered calendar ids sorted ascending by ordinal comparison.</summary>
    public IReadOnlyList<CalendarId> GetRegisteredCalendars()
    {
        lock (_sync)
        {
            CalendarId[] ids = new CalendarId[_calendars.Count];
            _calendars.Keys.CopyTo(ids, 0);
            Array.Sort(ids, static (left, right) => left.CompareTo(right));
            return Array.AsReadOnly(ids);
        }
    }

    /// <summary>Returns the normalized registered definition or InvalidArgument/NotFound.</summary>
    public Result<CalendarDefinition> GetDefinition(CalendarId calendar)
    {
        if (!calendar.IsValid)
        {
            return Result<CalendarDefinition>.Failure(new GsrError(
                ErrorCode.InvalidArgument,
                "Calendar identifier is empty."));
        }

        if (!TryGetRegistered(calendar, out RegisteredCalendar? registered))
        {
            return Result<CalendarDefinition>.Failure(CalendarNotFound(calendar));
        }

        return Result<CalendarDefinition>.Success(registered.Definition);
    }

    /// <summary>Returns whether a valid calendar identifier is registered.</summary>
    public bool IsRegistered(CalendarId calendar)
    {
        if (!calendar.IsValid)
        {
            return false;
        }

        lock (_sync)
        {
            return _calendars.ContainsKey(calendar);
        }
    }

    /// <summary>Reads the current non-negative game time from the injected logical time domain.</summary>
    public Result<long> GetCurrentGameTime()
    {
        Result<TimeDomainState> state = _timeService.GetDomain(_gameTimeDomain);
        if (!state.IsSuccess)
        {
            return Result<long>.Failure(state.Error);
        }

        long gameTime = state.Value.ElapsedUnits;
        if (gameTime < 0)
        {
            return Result<long>.Failure(new GsrError(
                ErrorCode.ValidationFailed,
                "Game time must be non-negative.",
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"GameTimeDomain='{_gameTimeDomain.Value}'; ElapsedUnits={gameTime}.")));
        }

        return Result<long>.Success(gameTime);
    }

    /// <summary>
    /// Exports a deterministic immutable registration snapshot sorted by calendar id ordinal. Leap-year rule lists
    /// are isolated read-only copies.
    /// </summary>
    public CalendarServiceSnapshot ExportSnapshot()
    {
        lock (_sync)
        {
            CalendarId[] ids = new CalendarId[_calendars.Count];
            _calendars.Keys.CopyTo(ids, 0);
            Array.Sort(ids, static (left, right) => left.CompareTo(right));
            CalendarRegistrationSnapshot[] registrations = new CalendarRegistrationSnapshot[ids.Length];
            for (int index = 0; index < ids.Length; index++)
            {
                RegisteredCalendar registered = _calendars[ids[index]];
                IReadOnlyList<CalendarYearRule> rules = registered.YearRules;
                CalendarYearRule[] ruleCopy = new CalendarYearRule[rules.Count];
                for (int ruleIndex = 0; ruleIndex < ruleCopy.Length; ruleIndex++)
                {
                    ruleCopy[ruleIndex] = rules[ruleIndex];
                }

                registrations[index] = new CalendarRegistrationSnapshot(
                    registered.Definition,
                    Array.AsReadOnly(ruleCopy));
            }

            return new CalendarServiceSnapshot(
                CalendarWeatherSnapshotSchema.CalendarServiceSchema,
                CalendarWeatherSnapshotSchema.CalendarServiceSchemaVersion,
                _gameTimeDomain,
                Array.AsReadOnly(registrations));
        }
    }

    /// <summary>
    /// Replaces this service's registrations from a validated snapshot bound to this service's game time domain.
    /// Staging validation completes before the swap; failures leave the existing registrations unchanged.
    /// </summary>
    public Result<Unit> RebuildSnapshot(CalendarServiceSnapshot? snapshot)
    {
        Result<Dictionary<CalendarId, RegisteredCalendar>> staged =
            BuildSnapshotState(snapshot, _gameTimeDomain);
        if (!staged.IsSuccess)
        {
            return Result<Unit>.Failure(staged.Error);
        }

        lock (_sync)
        {
            _calendars = staged.Value;
        }

        return Result<Unit>.Success(Unit.Value);
    }

    /// <summary>
    /// Validates a snapshot in staging and creates a new calendar service bound to the supplied time service.
    /// The snapshot's persisted game time domain must equal <paramref name="expectedGameTimeDomain"/>; mismatches
    /// return <see cref="ErrorCode.ValidationFailed"/>.
    /// </summary>
    public static Result<CalendarService> RestoreSnapshot(
        CalendarServiceSnapshot? snapshot,
        ITimeService? timeService,
        TimeDomainId expectedGameTimeDomain)
    {
        if (timeService is null)
        {
            return Result<CalendarService>.Failure(new GsrError(
                ErrorCode.InvalidArgument,
                "Time service is null."));
        }

        if (string.IsNullOrWhiteSpace(expectedGameTimeDomain.Value))
        {
            return Result<CalendarService>.Failure(new GsrError(
                ErrorCode.ValidationFailed,
                "Expected game time domain identifier is empty."));
        }

        Result<Dictionary<CalendarId, RegisteredCalendar>> staged =
            BuildSnapshotState(snapshot, expectedGameTimeDomain);
        if (!staged.IsSuccess)
        {
            return Result<CalendarService>.Failure(staged.Error);
        }

        CalendarService service = new(timeService, expectedGameTimeDomain)
        {
            _calendars = staged.Value,
        };
        return Result<CalendarService>.Success(service);
    }

    internal Result<IReadOnlyList<SeasonBoundaryOccurrence>> EnumerateBoundariesInRangeInternal(
        long fromGameTimeExclusive,
        long toGameTimeInclusive,
        int maxCount)
        => EnumerateAllCalendarsRangeCore(
            fromGameTimeExclusive,
            toGameTimeInclusive,
            includeFrom: false,
            maxCount);

    internal Result<IReadOnlyList<SeasonBoundaryOccurrence>> EnumerateBoundariesInInclusiveRangeInternal(
        long fromGameTimeInclusive,
        long toGameTimeInclusive,
        int maxCount)
        => EnumerateAllCalendarsRangeCore(
            fromGameTimeInclusive,
            toGameTimeInclusive,
            includeFrom: true,
            maxCount);

    private Result<Unit> RegisterCalendarCore(
        CalendarDefinition? definition,
        IReadOnlyList<CalendarYearRule>? rules)
    {
        if (!TryValidateDefinition(definition, rules, out RegisteredCalendar? registered, out GsrError error))
        {
            return Result<Unit>.Failure(error);
        }

        lock (_sync)
        {
            if (_calendars.ContainsKey(registered.Definition.Id))
            {
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.DuplicateIdentity,
                    "Calendar identifier is already registered.",
                    string.Create(
                        CultureInfo.InvariantCulture,
                        $"CalendarId='{registered.Definition.Id.Value}'.")));
            }

            _calendars.Add(registered.Definition.Id, registered);
        }

        return Result<Unit>.Success(Unit.Value);
    }

    private RegisteredCalendar GetRegisteredOrThrow(CalendarId calendar)
    {
        lock (_sync)
        {
            if (_calendars.TryGetValue(calendar, out RegisteredCalendar? registered))
            {
                return registered;
            }
        }

        throw new KeyNotFoundException(string.Create(
            CultureInfo.InvariantCulture,
            $"Calendar '{calendar.Value}' is not registered."));
    }

    private bool TryGetRegistered(CalendarId calendar, [NotNullWhen(true)] out RegisteredCalendar? registered)
    {
        lock (_sync)
        {
            return _calendars.TryGetValue(calendar, out registered);
        }
    }

    private static GsrError CalendarNotFound(CalendarId calendar) => new(
        ErrorCode.NotFound,
        "Calendar is not registered.",
        string.Create(CultureInfo.InvariantCulture, $"CalendarId='{calendar.Value}'."));

    private static Exception MapQueryFailure(GsrError error)
    {
        return error.Code switch
        {
            ErrorCode.BudgetExceeded => new OverflowException(error.Message + (error.Detail is null ? string.Empty : " " + error.Detail)),
            ErrorCode.NotFound => new KeyNotFoundException(error.Message),
            ErrorCode.InvalidArgument => new ArgumentException(error.Message),
            _ => new InvalidOperationException(error.Message + (error.Detail is null ? string.Empty : " " + error.Detail)),
        };
    }

    private static Result<Unit> ValidateRangeArguments(
        long fromGameTimeExclusive,
        long toGameTimeInclusive,
        int maxCount)
    {
        if (fromGameTimeExclusive < 0 || toGameTimeInclusive < 0)
        {
            return Result<Unit>.Failure(new GsrError(
                ErrorCode.ValidationFailed,
                "Game time range must be non-negative.",
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"FromGameTime={fromGameTimeExclusive}; ToGameTime={toGameTimeInclusive}.")));
        }

        if (toGameTimeInclusive < fromGameTimeExclusive)
        {
            return Result<Unit>.Failure(new GsrError(
                ErrorCode.ValidationFailed,
                "Game time range must not move backwards.",
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"FromGameTime={fromGameTimeExclusive}; ToGameTime={toGameTimeInclusive}.")));
        }

        if (maxCount <= 0 || maxCount > MaxBoundaryCount)
        {
            return Result<Unit>.Failure(new GsrError(
                ErrorCode.ValidationFailed,
                "Boundary count must be positive and within the supported maximum.",
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"MaxCount={maxCount}; Maximum={MaxBoundaryCount}.")));
        }

        return Result<Unit>.Success(Unit.Value);
    }

    private Result<IReadOnlyList<SeasonBoundaryOccurrence>> EnumerateAllCalendarsRangeCore(
        long fromGameTime,
        long toGameTime,
        bool includeFrom,
        int maxCount)
    {
        Result<Unit> validation = ValidateRangeArguments(fromGameTime, toGameTime, maxCount);
        if (!validation.IsSuccess)
        {
            return Result<IReadOnlyList<SeasonBoundaryOccurrence>>.Failure(validation.Error);
        }

        RegisteredCalendar[] calendars;
        lock (_sync)
        {
            CalendarId[] ids = new CalendarId[_calendars.Count];
            _calendars.Keys.CopyTo(ids, 0);
            Array.Sort(ids, static (left, right) => left.CompareTo(right));
            calendars = new RegisteredCalendar[ids.Length];
            for (int index = 0; index < ids.Length; index++)
            {
                calendars[index] = _calendars[ids[index]];
            }
        }

        List<SeasonBoundaryOccurrence> result = new();
        foreach (RegisteredCalendar calendar in calendars)
        {
            Result<SeasonBoundaryOccurrence[]> occurrences = EnumerateCalendarRangeCore(
                calendar,
                fromGameTime,
                toGameTime,
                includeFrom,
                maxCount);
            if (!occurrences.IsSuccess)
            {
                return Result<IReadOnlyList<SeasonBoundaryOccurrence>>.Failure(occurrences.Error);
            }

            if (result.Count > maxCount - occurrences.Value.Length)
            {
                return Result<IReadOnlyList<SeasonBoundaryOccurrence>>.Failure(new GsrError(
                    ErrorCode.BudgetExceeded,
                    "Time range contains more season boundaries than the supported maximum.",
                    string.Create(
                        CultureInfo.InvariantCulture,
                        $"FromGameTime={fromGameTime}; ToGameTime={toGameTime}; MaxCount={maxCount}.")));
            }

            for (int index = 0; index < occurrences.Value.Length; index++)
            {
                result.Add(occurrences.Value[index]);
            }
        }

        return Result<IReadOnlyList<SeasonBoundaryOccurrence>>.Success(
            Array.AsReadOnly(result.ToArray()));
    }

    private static Result<SeasonBoundaryOccurrence[]> EnumerateCalendarRangeCore(
        RegisteredCalendar calendar,
        long fromGameTime,
        long toGameTime,
        bool includeFrom,
        int maxCount)
    {
        CalendarDate fromDate = MapGameTime(calendar, fromGameTime);
        int seasonIndex = FindSeasonIndex(calendar, fromDate.DayOfYear);
        Int128 currentStartDay = calendar.DaysBeforeYear(fromDate.Year) +
            calendar.Definition.Seasons[seasonIndex].StartDay;
        Int128 currentBoundaryUnits = currentStartDay * calendar.Definition.TicksPerDay;
        bool startsAtCurrent = includeFrom && currentBoundaryUnits == fromGameTime;
        long year = fromDate.Year;
        if (!startsAtCurrent)
        {
            seasonIndex++;
            if (seasonIndex == calendar.Definition.Seasons.Count)
            {
                seasonIndex = 0;
                if (year == long.MaxValue)
                {
                    return Result<SeasonBoundaryOccurrence[]>.Success(Array.Empty<SeasonBoundaryOccurrence>());
                }

                year++;
            }
        }

        List<SeasonBoundaryOccurrence> result = new();
        while (true)
        {
            if (!TryCreateOccurrence(
                    calendar,
                    year,
                    seasonIndex,
                    out SeasonBoundaryOccurrence occurrence,
                    out _))
            {
                // A boundary that cannot be represented in Int64 lies beyond any valid toGameTime.
                break;
            }

            if (occurrence.StartGameTime > toGameTime)
            {
                break;
            }

            if (result.Count == maxCount)
            {
                return Result<SeasonBoundaryOccurrence[]>.Failure(new GsrError(
                    ErrorCode.BudgetExceeded,
                    "Time range contains more season boundaries than the supported maximum.",
                    string.Create(
                        CultureInfo.InvariantCulture,
                        $"CalendarId='{calendar.Definition.Id.Value}'; FromGameTime={fromGameTime}; ToGameTime={toGameTime}; MaxCount={maxCount}.")));
            }

            result.Add(occurrence);
            seasonIndex++;
            if (seasonIndex == calendar.Definition.Seasons.Count)
            {
                seasonIndex = 0;
                if (year == long.MaxValue)
                {
                    break;
                }

                year++;
            }
        }

        return Result<SeasonBoundaryOccurrence[]>.Success(result.ToArray());
    }

    private static Result<SeasonBoundaryOccurrence[]> GetUpcomingOccurrencesCore(
        RegisteredCalendar calendar,
        long fromGameTimeInclusive,
        int maxCount)
    {
        CalendarDate fromDate = MapGameTime(calendar, fromGameTimeInclusive);
        int seasonIndex = FindSeasonIndex(calendar, fromDate.DayOfYear);
        Int128 currentStartDay = calendar.DaysBeforeYear(fromDate.Year) +
            calendar.Definition.Seasons[seasonIndex].StartDay;
        Int128 currentBoundaryUnits = currentStartDay * calendar.Definition.TicksPerDay;
        bool atBoundary = currentBoundaryUnits == fromGameTimeInclusive;
        long year = fromDate.Year;
        if (!atBoundary)
        {
            seasonIndex++;
            if (seasonIndex == calendar.Definition.Seasons.Count)
            {
                seasonIndex = 0;
                if (year == long.MaxValue)
                {
                    return Result<SeasonBoundaryOccurrence[]>.Failure(new GsrError(
                        ErrorCode.BudgetExceeded,
                        "Calendar boundary start game time overflows Int64.",
                        string.Create(
                            CultureInfo.InvariantCulture,
                            $"CalendarId='{calendar.Definition.Id.Value}'; FromGameTime={fromGameTimeInclusive}.")));
                }

                year++;
            }
        }

        List<SeasonBoundaryOccurrence> result = new(maxCount);
        for (int count = 0; count < maxCount; count++)
        {
            if (!TryCreateOccurrence(
                    calendar,
                    year,
                    seasonIndex,
                    out SeasonBoundaryOccurrence occurrence,
                    out GsrError error))
            {
                return Result<SeasonBoundaryOccurrence[]>.Failure(error);
            }

            result.Add(occurrence);
            if (count == maxCount - 1)
            {
                break;
            }

            seasonIndex++;
            if (seasonIndex == calendar.Definition.Seasons.Count)
            {
                seasonIndex = 0;
                if (year == long.MaxValue)
                {
                    return Result<SeasonBoundaryOccurrence[]>.Failure(new GsrError(
                        ErrorCode.BudgetExceeded,
                        "Calendar boundary start game time overflows Int64.",
                        string.Create(
                            CultureInfo.InvariantCulture,
                            $"CalendarId='{calendar.Definition.Id.Value}'; FromGameTime={fromGameTimeInclusive}; MaxCount={maxCount}.")));
                }

                year++;
            }
        }

        return Result<SeasonBoundaryOccurrence[]>.Success(result.ToArray());
    }

    private static bool TryCreateOccurrence(
        RegisteredCalendar calendar,
        long year,
        int seasonIndex,
        out SeasonBoundaryOccurrence occurrence,
        out GsrError error)
    {
        (SeasonId season, int startDay) = calendar.Definition.Seasons[seasonIndex];
        Int128 dayIndex = calendar.DaysBeforeYear(year) + startDay;
        Int128 units = dayIndex * calendar.Definition.TicksPerDay;
        if (units < 0 || units > long.MaxValue)
        {
            occurrence = null!;
            error = new GsrError(
                ErrorCode.BudgetExceeded,
                "Calendar boundary start game time overflows Int64.",
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"CalendarId='{calendar.Definition.Id.Value}'; Year={year}; SeasonIndex={seasonIndex}; StartDay={startDay}."));
            return false;
        }

        Int128 ordinal = ((Int128)year * calendar.Definition.Seasons.Count) + seasonIndex;
        if (ordinal < 0 || ordinal > long.MaxValue)
        {
            occurrence = null!;
            error = new GsrError(
                ErrorCode.BudgetExceeded,
                "Calendar season ordinal overflows Int64.",
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"CalendarId='{calendar.Definition.Id.Value}'; Year={year}; SeasonIndex={seasonIndex}."));
            return false;
        }

        occurrence = new SeasonBoundaryOccurrence(
            calendar.Definition.Id,
            season,
            (long)ordinal,
            (long)units);
        error = default;
        return true;
    }

    private static CalendarDate MapGameTime(RegisteredCalendar calendar, long gameTime)
    {
        long ticksPerDay = calendar.Definition.TicksPerDay;
        long totalDays = gameTime / ticksPerDay;
        int tickOfDay = (int)(gameTime % ticksPerDay);
        long low = 0;
        long high = totalDays / calendar.Definition.DaysPerYear;
        long year = 0;
        while (low <= high)
        {
            long mid = low + ((high - low) / 2);
            if (calendar.DaysBeforeYear(mid) <= totalDays)
            {
                year = mid;
                if (mid == long.MaxValue)
                {
                    break;
                }

                low = mid + 1;
            }
            else
            {
                if (mid == 0)
                {
                    break;
                }

                high = mid - 1;
            }
        }

        Int128 dayOffset = (Int128)totalDays - calendar.DaysBeforeYear(year);
        return new CalendarDate(year, (int)dayOffset, tickOfDay);
    }

    private static int FindSeasonIndex(RegisteredCalendar calendar, int dayOfYear)
    {
        int low = 0;
        int high = calendar.Definition.Seasons.Count - 1;
        int result = 0;
        while (low <= high)
        {
            int mid = low + ((high - low) / 2);
            if (calendar.Definition.Seasons[mid].StartDay <= dayOfYear)
            {
                result = mid;
                low = mid + 1;
            }
            else
            {
                high = mid - 1;
            }
        }

        return result;
    }

    private static bool TryValidateDefinition(
        CalendarDefinition? definition,
        IReadOnlyList<CalendarYearRule>? rules,
        [NotNullWhen(true)] out RegisteredCalendar? registered,
        out GsrError error)
    {
        registered = null;
        if (definition is null)
        {
            error = new GsrError(ErrorCode.ValidationFailed, "Calendar definition is null.");
            return false;
        }

        if (!definition.Id.IsValid)
        {
            error = new GsrError(ErrorCode.ValidationFailed, "Calendar identifier is empty.");
            return false;
        }

        if (definition.DaysPerYear <= 0 || definition.DaysPerYear > MaxDaysPerYear)
        {
            error = new GsrError(
                ErrorCode.ValidationFailed,
                "Calendar days per year must be positive and within the supported maximum.",
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"CalendarId='{definition.Id.Value}'; DaysPerYear={definition.DaysPerYear}; Maximum={MaxDaysPerYear}."));
            return false;
        }

        if (definition.TicksPerDay <= 0 || definition.TicksPerDay > MaxTicksPerDay)
        {
            error = new GsrError(
                ErrorCode.ValidationFailed,
                "Calendar ticks per day must be positive and within the supported maximum.",
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"CalendarId='{definition.Id.Value}'; TicksPerDay={definition.TicksPerDay}; Maximum={MaxTicksPerDay}."));
            return false;
        }

        IReadOnlyList<(SeasonId Season, int StartDay)> seasons = definition.Seasons;
        if (seasons is null || seasons.Count == 0)
        {
            error = new GsrError(
                ErrorCode.ValidationFailed,
                "Calendar must define at least one season.",
                string.Create(CultureInfo.InvariantCulture, $"CalendarId='{definition.Id.Value}'."));
            return false;
        }

        if (seasons.Count > definition.DaysPerYear)
        {
            error = new GsrError(
                ErrorCode.ValidationFailed,
                "Calendar season count exceeds days per year.",
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"CalendarId='{definition.Id.Value}'; SeasonCount={seasons.Count}; DaysPerYear={definition.DaysPerYear}."));
            return false;
        }

        HashSet<SeasonId> seasonIds = new();
        HashSet<int> startDays = new();
        (SeasonId Season, int StartDay)[] sorted = new (SeasonId Season, int StartDay)[seasons.Count];
        for (int index = 0; index < seasons.Count; index++)
        {
            (SeasonId season, int startDay) = seasons[index];
            if (!season.IsValid)
            {
                error = new GsrError(
                    ErrorCode.ValidationFailed,
                    "Season identifier is empty.",
                    string.Create(
                        CultureInfo.InvariantCulture,
                        $"CalendarId='{definition.Id.Value}'; SeasonIndex={index}."));
                return false;
            }

            if (startDay < 0 || startDay >= definition.DaysPerYear)
            {
                error = new GsrError(
                    ErrorCode.ValidationFailed,
                    "Season start day is outside the calendar year.",
                    string.Create(
                        CultureInfo.InvariantCulture,
                        $"CalendarId='{definition.Id.Value}'; SeasonId='{season.Value}'; StartDay={startDay}; DaysPerYear={definition.DaysPerYear}."));
                return false;
            }

            if (!seasonIds.Add(season))
            {
                error = new GsrError(
                    ErrorCode.ValidationFailed,
                    "Season identifier is duplicated within the calendar.",
                    string.Create(
                        CultureInfo.InvariantCulture,
                        $"CalendarId='{definition.Id.Value}'; SeasonId='{season.Value}'."));
                return false;
            }

            if (!startDays.Add(startDay))
            {
                error = new GsrError(
                    ErrorCode.ValidationFailed,
                    "Season start day is duplicated within the calendar.",
                    string.Create(
                        CultureInfo.InvariantCulture,
                        $"CalendarId='{definition.Id.Value}'; StartDay={startDay}."));
                return false;
            }

            sorted[index] = (season, startDay);
        }

        Array.Sort(sorted, static (left, right) => left.StartDay.CompareTo(right.StartDay));
        if (sorted[0].StartDay != 0)
        {
            error = new GsrError(
                ErrorCode.ValidationFailed,
                "Calendar seasons must start at day 0 to cover the full year without a leading gap.",
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"CalendarId='{definition.Id.Value}'; FirstStartDay={sorted[0].StartDay}."));
            return false;
        }

        if (rules is null)
        {
            error = new GsrError(
                ErrorCode.ValidationFailed,
                "Calendar year rules are null.",
                string.Create(CultureInfo.InvariantCulture, $"CalendarId='{definition.Id.Value}'."));
            return false;
        }

        if (rules.Count > MaxYearRules)
        {
            error = new GsrError(
                ErrorCode.ValidationFailed,
                "Calendar has too many leap-year rules.",
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"CalendarId='{definition.Id.Value}'; RuleCount={rules.Count}; Maximum={MaxYearRules}."));
            return false;
        }

        CalendarYearRule[] ruleCopy = new CalendarYearRule[rules.Count];
        long extraDaysSum = 0;
        for (int index = 0; index < rules.Count; index++)
        {
            CalendarYearRule? rule = rules[index];
            if (rule is null)
            {
                error = new GsrError(
                    ErrorCode.ValidationFailed,
                    "Calendar leap-year rule is null.",
                    string.Create(
                        CultureInfo.InvariantCulture,
                        $"CalendarId='{definition.Id.Value}'; RuleIndex={index}."));
                return false;
            }

            if (rule.Kind != CalendarYearRuleKind.EveryNYears)
            {
                error = new GsrError(
                    ErrorCode.ValidationFailed,
                    "Calendar leap-year rule kind is not defined.",
                    string.Create(
                        CultureInfo.InvariantCulture,
                        $"CalendarId='{definition.Id.Value}'; RuleIndex={index}; Kind={(byte)rule.Kind}."));
                return false;
            }

            if (rule.IntervalYears <= 0)
            {
                error = new GsrError(
                    ErrorCode.ValidationFailed,
                    "Calendar leap-year rule interval must be positive.",
                    string.Create(
                        CultureInfo.InvariantCulture,
                        $"CalendarId='{definition.Id.Value}'; RuleIndex={index}; IntervalYears={rule.IntervalYears}."));
                return false;
            }

            if (rule.AnchorYear < 0)
            {
                error = new GsrError(
                    ErrorCode.ValidationFailed,
                    "Calendar leap-year rule anchor year must be non-negative.",
                    string.Create(
                        CultureInfo.InvariantCulture,
                        $"CalendarId='{definition.Id.Value}'; RuleIndex={index}; AnchorYear={rule.AnchorYear}."));
                return false;
            }

            if (rule.ExtraDays <= 0 || rule.ExtraDays > MaxExtraDaysPerYear)
            {
                error = new GsrError(
                    ErrorCode.ValidationFailed,
                    "Calendar leap-year rule extra days must be positive and bounded.",
                    string.Create(
                        CultureInfo.InvariantCulture,
                        $"CalendarId='{definition.Id.Value}'; RuleIndex={index}; ExtraDays={rule.ExtraDays}; Maximum={MaxExtraDaysPerYear}."));
                return false;
            }

            extraDaysSum += rule.ExtraDays;
            if (extraDaysSum > MaxExtraDaysPerYear)
            {
                error = new GsrError(
                    ErrorCode.ValidationFailed,
                    "Calendar leap-year rules add too many extra days per year.",
                    string.Create(
                        CultureInfo.InvariantCulture,
                        $"CalendarId='{definition.Id.Value}'; ExtraDaysSum={extraDaysSum}; Maximum={MaxExtraDaysPerYear}."));
                return false;
            }

            ruleCopy[index] = rule;
        }

        if ((long)definition.DaysPerYear + extraDaysSum > MaxDaysPerYear)
        {
            error = new GsrError(
                ErrorCode.ValidationFailed,
                "Calendar year length with leap days exceeds the supported maximum.",
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"CalendarId='{definition.Id.Value}'; DaysPerYear={definition.DaysPerYear}; ExtraDaysSum={extraDaysSum}; Maximum={MaxDaysPerYear}."));
            return false;
        }

        CalendarDefinition normalized = new(
            definition.Id,
            definition.DaysPerYear,
            sorted,
            definition.TicksPerDay);
        registered = new RegisteredCalendar(normalized, ruleCopy);
        error = default;
        return true;
    }

    private static Result<Dictionary<CalendarId, RegisteredCalendar>> BuildSnapshotState(
        CalendarServiceSnapshot? snapshot,
        TimeDomainId expectedGameTimeDomain)
    {
        if (snapshot is null)
        {
            return Result<Dictionary<CalendarId, RegisteredCalendar>>.Failure(new GsrError(
                ErrorCode.InvalidArgument,
                "Calendar service snapshot is null."));
        }

        if (!string.Equals(
                snapshot.Schema.Value,
                CalendarWeatherSnapshotSchema.CalendarServiceSchemaIdValue,
                StringComparison.Ordinal) ||
            snapshot.SchemaVersion != CalendarWeatherSnapshotSchema.CalendarServiceSchemaVersion)
        {
            return Result<Dictionary<CalendarId, RegisteredCalendar>>.Failure(new GsrError(
                ErrorCode.SchemaMismatch,
                "Calendar service snapshot schema or version is not supported.",
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"Schema='{snapshot.Schema.Value}'; Version={snapshot.SchemaVersion}.")));
        }

        if (string.IsNullOrWhiteSpace(snapshot.GameTimeDomain.Value))
        {
            return Result<Dictionary<CalendarId, RegisteredCalendar>>.Failure(new GsrError(
                ErrorCode.CorruptData,
                "Calendar service snapshot game time domain is empty."));
        }

        if (snapshot.GameTimeDomain != expectedGameTimeDomain)
        {
            return Result<Dictionary<CalendarId, RegisteredCalendar>>.Failure(new GsrError(
                ErrorCode.ValidationFailed,
                "Calendar service snapshot game time domain does not match the expected domain.",
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"SnapshotDomain='{snapshot.GameTimeDomain.Value}'; ExpectedDomain='{expectedGameTimeDomain.Value}'.")));
        }

        if (snapshot.Calendars is null)
        {
            return Result<Dictionary<CalendarId, RegisteredCalendar>>.Failure(new GsrError(
                ErrorCode.CorruptData,
                "Calendar service snapshot contains a null calendar collection."));
        }

        Dictionary<CalendarId, RegisteredCalendar> staged = new();
        foreach (CalendarRegistrationSnapshot? registration in snapshot.Calendars)
        {
            if (registration is null)
            {
                return Result<Dictionary<CalendarId, RegisteredCalendar>>.Failure(new GsrError(
                    ErrorCode.CorruptData,
                    "Calendar service snapshot contains a null calendar registration."));
            }

            if (registration.Definition is null)
            {
                return Result<Dictionary<CalendarId, RegisteredCalendar>>.Failure(new GsrError(
                    ErrorCode.CorruptData,
                    "Calendar service snapshot registration has a null definition."));
            }

            if (registration.YearRules is null)
            {
                return Result<Dictionary<CalendarId, RegisteredCalendar>>.Failure(new GsrError(
                    ErrorCode.CorruptData,
                    "Calendar service snapshot registration has a null rule collection."));
            }

            if (!TryValidateDefinition(
                    registration.Definition,
                    registration.YearRules,
                    out RegisteredCalendar? registered,
                    out GsrError error))
            {
                return Result<Dictionary<CalendarId, RegisteredCalendar>>.Failure(error);
            }

            if (!staged.TryAdd(registered.Definition.Id, registered))
            {
                return Result<Dictionary<CalendarId, RegisteredCalendar>>.Failure(new GsrError(
                    ErrorCode.DuplicateIdentity,
                    "Calendar service snapshot contains a duplicate calendar identifier.",
                    string.Create(
                        CultureInfo.InvariantCulture,
                        $"CalendarId='{registered.Definition.Id.Value}'.")));
            }
        }

        return Result<Dictionary<CalendarId, RegisteredCalendar>>.Success(staged);
    }

    private sealed class RegisteredCalendar
    {
        private readonly CalendarYearRule[] _yearRules;

        public RegisteredCalendar(CalendarDefinition definition, CalendarYearRule[] yearRules)
        {
            Definition = definition;
            _yearRules = yearRules;
        }

        public CalendarDefinition Definition { get; }

        public IReadOnlyList<CalendarYearRule> YearRules => _yearRules;

        public Int128 DaysBeforeYear(long year)
        {
            Int128 days = (Int128)year * Definition.DaysPerYear;
            for (int index = 0; index < _yearRules.Length; index++)
            {
                CalendarYearRule rule = _yearRules[index];
                if (year <= rule.AnchorYear)
                {
                    continue;
                }

                long span = year - 1 - rule.AnchorYear;
                long matchingYears = (span / rule.IntervalYears) + 1;
                days += (Int128)matchingYears * rule.ExtraDays;
            }

            return days;
        }
    }
}

internal static class CalendarBoundaryTimerPayloadCodec
{
    private static readonly UTF8Encoding StrictUtf8 = new(
        encoderShouldEmitUTF8Identifier: false,
        throwOnInvalidBytes: true);

    public static Result<byte[]> Encode(CalendarBoundaryTimerPayload? payload)
    {
        if (payload is null)
        {
            return Result<byte[]>.Failure(new GsrError(
                ErrorCode.InvalidArgument,
                "Calendar boundary timer payload is null."));
        }

        if (!payload.Calendar.IsValid || !payload.Season.IsValid)
        {
            return Result<byte[]>.Failure(new GsrError(
                ErrorCode.ValidationFailed,
                "Calendar boundary timer payload has an invalid calendar or season identifier."));
        }

        if (payload.SeasonOrdinal < 0 || payload.StartGameTime < 0)
        {
            return Result<byte[]>.Failure(new GsrError(
                ErrorCode.ValidationFailed,
                "Calendar boundary timer payload ordinal and start time must be non-negative."));
        }

        if (!TryEncodeText(payload.Calendar.Value, out byte[] calendarBytes) ||
            !TryEncodeText(payload.Season.Value, out byte[] seasonBytes))
        {
            return Result<byte[]>.Failure(new GsrError(
                ErrorCode.ValidationFailed,
                "Calendar boundary timer payload identifiers cannot be encoded as UTF-8."));
        }

        long totalLength = sizeof(int) + calendarBytes.Length + sizeof(int) + seasonBytes.Length +
            sizeof(long) + sizeof(long);
        if (totalLength > int.MaxValue)
        {
            return Result<byte[]>.Failure(new GsrError(
                ErrorCode.ValidationFailed,
                "Calendar boundary timer payload exceeds the supported size."));
        }

        byte[] bytes = new byte[(int)totalLength];
        int offset = 0;
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(offset, sizeof(int)), calendarBytes.Length);
        offset += sizeof(int);
        calendarBytes.CopyTo(bytes.AsSpan(offset));
        offset += calendarBytes.Length;
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(offset, sizeof(int)), seasonBytes.Length);
        offset += sizeof(int);
        seasonBytes.CopyTo(bytes.AsSpan(offset));
        offset += seasonBytes.Length;
        BinaryPrimitives.WriteInt64LittleEndian(bytes.AsSpan(offset, sizeof(long)), payload.SeasonOrdinal);
        offset += sizeof(long);
        BinaryPrimitives.WriteInt64LittleEndian(bytes.AsSpan(offset, sizeof(long)), payload.StartGameTime);
        return Result<byte[]>.Success(bytes);
    }

    public static Result<CalendarBoundaryTimerPayload> Decode(ReadOnlyMemory<byte> payload)
    {
        ReadOnlySpan<byte> span = payload.Span;
        int minimumLength = (sizeof(int) * 2) + (sizeof(long) * 2);
        if (span.Length < minimumLength)
        {
            return Result<CalendarBoundaryTimerPayload>.Failure(new GsrError(
                ErrorCode.CorruptData,
                "Calendar boundary timer payload is truncated."));
        }

        int offset = 0;
        if (!TryReadText(span, ref offset, out string calendarValue) ||
            !TryReadText(span, ref offset, out string seasonValue))
        {
            return Result<CalendarBoundaryTimerPayload>.Failure(new GsrError(
                ErrorCode.CorruptData,
                "Calendar boundary timer payload has an invalid identifier encoding."));
        }

        if (offset + (sizeof(long) * 2) != span.Length)
        {
            return Result<CalendarBoundaryTimerPayload>.Failure(new GsrError(
                ErrorCode.CorruptData,
                "Calendar boundary timer payload length does not match its schema."));
        }

        long seasonOrdinal = BinaryPrimitives.ReadInt64LittleEndian(span.Slice(offset, sizeof(long)));
        offset += sizeof(long);
        long startGameTime = BinaryPrimitives.ReadInt64LittleEndian(span.Slice(offset, sizeof(long)));
        var calendar = new CalendarId(calendarValue);
        var season = new SeasonId(seasonValue);
        if (!calendar.IsValid || !season.IsValid || seasonOrdinal < 0 || startGameTime < 0)
        {
            return Result<CalendarBoundaryTimerPayload>.Failure(new GsrError(
                ErrorCode.CorruptData,
                "Calendar boundary timer payload contains invalid field values."));
        }

        return Result<CalendarBoundaryTimerPayload>.Success(
            new CalendarBoundaryTimerPayload(calendar, season, seasonOrdinal, startGameTime));
    }

    public static bool TryEncodeText(string text, out byte[] bytes)
    {
        try
        {
            bytes = StrictUtf8.GetBytes(text);
            return true;
        }
        catch (EncoderFallbackException)
        {
            bytes = [];
            return false;
        }
    }

    private static bool TryReadText(ReadOnlySpan<byte> span, ref int offset, out string value)
    {
        value = string.Empty;
        if (offset + sizeof(int) > span.Length)
        {
            return false;
        }

        int byteLength = BinaryPrimitives.ReadInt32LittleEndian(span.Slice(offset, sizeof(int)));
        offset += sizeof(int);
        if (byteLength < 0 || offset + byteLength > span.Length)
        {
            return false;
        }

        ReadOnlySpan<byte> bytes = span.Slice(offset, byteLength);
        offset += byteLength;
        try
        {
            value = StrictUtf8.GetString(bytes);
            return true;
        }
        catch (DecoderFallbackException)
        {
            return false;
        }
    }
}

internal static class CalendarBoundaryTimerIdentity
{
    private static readonly byte[] DomainLabel = Encoding.ASCII.GetBytes("GSR-CALENDAR-ID:");
    private const string DerivationNamespace = "gsr.calendar-weather.boundary-timer";

    public static Result<TimerId> DeriveTimerId(CalendarId calendar, long seasonOrdinal)
    {
        if (!calendar.IsValid)
        {
            return Result<TimerId>.Failure(new GsrError(
                ErrorCode.InvalidArgument,
                "Calendar identifier is empty."));
        }

        if (seasonOrdinal < 0)
        {
            return Result<TimerId>.Failure(new GsrError(
                ErrorCode.ValidationFailed,
                "Season ordinal must be non-negative.",
                string.Create(CultureInfo.InvariantCulture, $"SeasonOrdinal={seasonOrdinal}.")));
        }

        if (!CalendarBoundaryTimerPayloadCodec.TryEncodeText(calendar.Value, out byte[] calendarBytes))
        {
            return Result<TimerId>.Failure(new GsrError(
                ErrorCode.ValidationFailed,
                "Calendar identifier cannot be encoded as UTF-8."));
        }

        byte[] input = new byte[DomainLabel.Length + calendarBytes.Length];
        DomainLabel.AsSpan().CopyTo(input);
        calendarBytes.CopyTo(input.AsSpan(DomainLabel.Length));
        byte[] hash = SHA256.HashData(input);
        ulong high = BinaryPrimitives.ReadUInt64LittleEndian(hash.AsSpan(0, sizeof(ulong)));
        ulong low = BinaryPrimitives.ReadUInt64LittleEndian(hash.AsSpan(sizeof(ulong), sizeof(ulong)));
        if (high == 0 && low == 0)
        {
            high = 1;
        }

        Result<StableId> derived = StableIdDerivation.Derive(
            new StableId(high, low),
            DerivationNamespace,
            (ulong)seasonOrdinal);
        if (!derived.IsSuccess)
        {
            return Result<TimerId>.Failure(derived.Error);
        }

        return Result<TimerId>.Success(new TimerId(derived.Value));
    }
}
