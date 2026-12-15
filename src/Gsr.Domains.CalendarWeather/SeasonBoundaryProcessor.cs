using System.Globalization;
using Gsr.Abstractions.Messages;
using Gsr.Abstractions.Numerics;
using Gsr.Abstractions.Random;
using Gsr.Abstractions.Results;
using Gsr.Domains.CalendarWeather.Contracts;
using Gsr.Time.Contracts;

namespace Gsr.Domains.CalendarWeather.Runtime;

/// <summary>
/// Deterministic weather evolution processor for one calendar and one weather zone. Evolution advances only by
/// logical time: each fixed <see cref="WeatherEvolutionProcessor.EvolutionInterval"/> of game-time units performs
/// one deterministic transition using the injected single-lane <see cref="IRandomStream"/>. No wall clock,
/// <see cref="DateTime"/>, <see cref="System.Random"/>, or mutable shared random stream is used.
/// <para>
/// A single transition consumes five draws in fixed order: one <c>NextInt32(4)</c> for the weather condition,
/// then four <c>NextUnitFixed64()</c> values for temperature, humidity, wind speed, and precipitation deltas.
/// Numeric values are bounded and clamped to fixed ranges after checked <see cref="Fixed64"/> arithmetic.
/// </para>
/// </summary>
public sealed class WeatherEvolutionProcessor
{
    /// <summary>Maximum number of transition steps allowed in one advance call.</summary>
    public const int MaxEvolutionStepsPerAdvance = 1_000_000;

    private static readonly Fixed64 MinTemperature = Fixed64.FromInt64(-50);
    private static readonly Fixed64 MaxTemperature = Fixed64.FromInt64(50);
    private static readonly Fixed64 MaxHumidity = Fixed64.One;
    private static readonly Fixed64 MaxWindSpeed = Fixed64.FromInt64(50);
    private static readonly Fixed64 MaxPrecipitation = Fixed64.FromInt64(5);
    private static readonly Fixed64 TemperatureRange = Fixed64.FromInt64(2);
    private static readonly Fixed64 WindRange = Fixed64.FromInt64(5);

    private readonly object _sync = new();
    private CalendarId _calendar;
    private WeatherZoneId _zone;
    private long _evolutionInterval;
    private IRandomStream _randomStream;
    private WeatherState _state;
    private long _lastAdvancedGameTime;

    /// <summary>
    /// Creates a weather evolution processor with an injected deterministic random stream. When
    /// <paramref name="initialState"/> is null the default state is Clear at game time 0 with zero values and step 0.
    /// </summary>
    public WeatherEvolutionProcessor(
        CalendarId calendar,
        WeatherZoneId zone,
        long evolutionInterval,
        IRandomStream randomStream,
        WeatherState? initialState = null)
    {
        ArgumentNullException.ThrowIfNull(randomStream);
        if (!calendar.IsValid)
        {
            throw new ArgumentException("Calendar identifier is empty.", nameof(calendar));
        }

        if (!zone.IsValid)
        {
            throw new ArgumentException("Weather zone identifier is empty.", nameof(zone));
        }

        if (evolutionInterval <= 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(evolutionInterval),
                evolutionInterval,
                "Weather evolution interval must be positive.");
        }

        if (!IsValidStreamKey(randomStream.Key))
        {
            throw new ArgumentException("Random stream key is invalid.", nameof(randomStream));
        }

        WeatherState state;
        if (initialState is null)
        {
            state = new WeatherState(
                calendar,
                zone,
                0,
                Fixed64.Zero,
                Fixed64.Zero,
                Fixed64.Zero,
                Fixed64.Zero,
                WeatherCondition.Clear,
                0);
        }
        else
        {
            if (initialState.Calendar != calendar || initialState.Zone != zone)
            {
                throw new ArgumentException(
                    "Initial weather state calendar or zone does not match the processor.",
                    nameof(initialState));
            }

            if (!TryValidateState(initialState, out GsrError error))
            {
                throw new ArgumentException(error.Message, nameof(initialState));
            }

            state = initialState;
        }

        _calendar = calendar;
        _zone = zone;
        _evolutionInterval = evolutionInterval;
        _randomStream = randomStream;
        _state = state;
        _lastAdvancedGameTime = state.GameTime;
    }

    private WeatherEvolutionProcessor(
        WeatherState state,
        long evolutionInterval,
        IRandomStream randomStream,
        long lastAdvancedGameTime)
    {
        _calendar = state.Calendar;
        _zone = state.Zone;
        _evolutionInterval = evolutionInterval;
        _randomStream = randomStream;
        _state = state;
        _lastAdvancedGameTime = lastAdvancedGameTime;
    }

    /// <summary>Current immutable weather state.</summary>
    public WeatherState CurrentState
    {
        get
        {
            lock (_sync)
            {
                return _state;
            }
        }
    }

    public CalendarId Calendar
    {
        get
        {
            lock (_sync)
            {
                return _calendar;
            }
        }
    }

    public WeatherZoneId Zone
    {
        get
        {
            lock (_sync)
            {
                return _zone;
            }
        }
    }

    /// <summary>
    /// Advances weather to the target logical game time. The call rejects negative time, backwards time, and
    /// excessive step counts with an explicit failure result without mutating state or drawing randomness.
    /// Intermediate advances and a single jump to the same target produce identical state and RNG consumption.
    /// </summary>
    public Result<WeatherEvolutionResult> AdvanceTo(long gameTime)
    {
        if (gameTime < 0)
        {
            return Result<WeatherEvolutionResult>.Failure(new GsrError(
                ErrorCode.ValidationFailed,
                "Game time must be non-negative.",
                string.Create(CultureInfo.InvariantCulture, $"GameTime={gameTime}.")));
        }

        lock (_sync)
        {
            if (gameTime < _lastAdvancedGameTime)
            {
                return Result<WeatherEvolutionResult>.Failure(new GsrError(
                    ErrorCode.ValidationFailed,
                    "Weather evolution cannot move backwards.",
                    string.Create(
                        CultureInfo.InvariantCulture,
                        $"LastAdvancedGameTime={_lastAdvancedGameTime}; RequestedGameTime={gameTime}.")));
            }

            WeatherState previous = _state;
            long fromGameTime = _lastAdvancedGameTime;
            long delta = gameTime - previous.GameTime;
            long steps = delta / _evolutionInterval;
            if (steps > MaxEvolutionStepsPerAdvance)
            {
                return Result<WeatherEvolutionResult>.Failure(new GsrError(
                    ErrorCode.BudgetExceeded,
                    "Weather evolution requested too many steps in one advance.",
                    string.Create(
                        CultureInfo.InvariantCulture,
                        $"Steps={steps}; Maximum={MaxEvolutionStepsPerAdvance}.")));
            }

            if (previous.EvolutionStep > long.MaxValue - steps)
            {
                return Result<WeatherEvolutionResult>.Failure(new GsrError(
                    ErrorCode.BudgetExceeded,
                    "Weather evolution step counter overflows Int64.",
                    string.Create(
                        CultureInfo.InvariantCulture,
                        $"EvolutionStep={previous.EvolutionStep}; Steps={steps}.")));
            }

            WeatherState current = previous;
            for (long step = 0; step < steps; step++)
            {
                current = EvolveStep(current);
            }

            _state = current;
            _lastAdvancedGameTime = gameTime;
            return Result<WeatherEvolutionResult>.Success(new WeatherEvolutionResult(
                fromGameTime,
                gameTime,
                steps,
                previous,
                current));
        }
    }

    /// <summary>
    /// Exports an isolated snapshot containing weather state, stream identity, captured RNG state, evolution
    /// interval, and logical cursor.
    /// </summary>
    public WeatherSnapshot ExportSnapshot()
    {
        lock (_sync)
        {
            return new WeatherSnapshot(
                CalendarWeatherSnapshotSchema.WeatherSchema,
                CalendarWeatherSnapshotSchema.WeatherSchemaVersion,
                _randomStream.Key,
                _state,
                _randomStream.Capture(),
                _evolutionInterval,
                _lastAdvancedGameTime);
        }
    }

    /// <summary>
    /// Validates a snapshot in staging and creates a new processor. The supplied stream must already be restored to
    /// the snapshot's captured state (for example through <see cref="IRandomService.Restore"/>); key or state
    /// mismatch fails without drawing randomness.
    /// </summary>
    public static Result<WeatherEvolutionProcessor> RestoreSnapshot(
        WeatherSnapshot? snapshot,
        IRandomStream? randomStream)
    {
        Result<WeatherEvolutionProcessor> staged = BuildFromSnapshot(snapshot, randomStream);
        return staged;
    }

    /// <summary>
    /// Replaces this processor's state from a fully validated snapshot. Failures leave existing state and stream
    /// untouched.
    /// </summary>
    public Result<Unit> RebuildSnapshot(WeatherSnapshot? snapshot, IRandomStream? randomStream)
    {
        Result<WeatherEvolutionProcessor> staged = BuildFromSnapshot(snapshot, randomStream);
        if (!staged.IsSuccess)
        {
            return Result<Unit>.Failure(staged.Error);
        }

        WeatherEvolutionProcessor replacement = staged.Value;
        lock (_sync)
        {
            _calendar = replacement._calendar;
            _zone = replacement._zone;
            _evolutionInterval = replacement._evolutionInterval;
            _randomStream = replacement._randomStream;
            _state = replacement._state;
            _lastAdvancedGameTime = replacement._lastAdvancedGameTime;
        }

        return Result<Unit>.Success(Unit.Value);
    }

    private static Result<WeatherEvolutionProcessor> BuildFromSnapshot(
        WeatherSnapshot? snapshot,
        IRandomStream? randomStream)
    {
        if (snapshot is null)
        {
            return Result<WeatherEvolutionProcessor>.Failure(new GsrError(
                ErrorCode.InvalidArgument,
                "Weather snapshot is null."));
        }

        if (randomStream is null)
        {
            return Result<WeatherEvolutionProcessor>.Failure(new GsrError(
                ErrorCode.InvalidArgument,
                "Random stream is null."));
        }

        if (!string.Equals(
                snapshot.Schema.Value,
                CalendarWeatherSnapshotSchema.WeatherSchemaIdValue,
                StringComparison.Ordinal) ||
            snapshot.SchemaVersion != CalendarWeatherSnapshotSchema.WeatherSchemaVersion)
        {
            return Result<WeatherEvolutionProcessor>.Failure(new GsrError(
                ErrorCode.SchemaMismatch,
                "Weather snapshot schema or version is not supported.",
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"Schema='{snapshot.Schema.Value}'; Version={snapshot.SchemaVersion}.")));
        }

        if (snapshot.State is null || snapshot.RngState is null)
        {
            return Result<WeatherEvolutionProcessor>.Failure(new GsrError(
                ErrorCode.CorruptData,
                "Weather snapshot contains a null state or RNG state."));
        }

        if (!TryValidateState(snapshot.State, out GsrError stateError))
        {
            return Result<WeatherEvolutionProcessor>.Failure(new GsrError(
                ErrorCode.CorruptData,
                "Weather snapshot state is invalid.",
                stateError.Message));
        }

        if (snapshot.EvolutionInterval <= 0)
        {
            return Result<WeatherEvolutionProcessor>.Failure(new GsrError(
                ErrorCode.CorruptData,
                "Weather snapshot evolution interval must be positive.",
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"EvolutionInterval={snapshot.EvolutionInterval}.")));
        }

        if (snapshot.LastAdvancedGameTime < 0 ||
            snapshot.LastAdvancedGameTime < snapshot.State.GameTime)
        {
            return Result<WeatherEvolutionProcessor>.Failure(new GsrError(
                ErrorCode.CorruptData,
                "Weather snapshot logical cursor is invalid.",
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"LastAdvancedGameTime={snapshot.LastAdvancedGameTime}; StateGameTime={snapshot.State.GameTime}.")));
        }

        if (!IsValidStreamKey(snapshot.StreamKey))
        {
            return Result<WeatherEvolutionProcessor>.Failure(new GsrError(
                ErrorCode.CorruptData,
                "Weather snapshot stream key is invalid."));
        }

        if (!IsValidRngStateShape(snapshot.RngState))
        {
            return Result<WeatherEvolutionProcessor>.Failure(new GsrError(
                ErrorCode.CorruptData,
                "Weather snapshot RNG state metadata is incomplete."));
        }

        if (randomStream.Key != snapshot.StreamKey)
        {
            return Result<WeatherEvolutionProcessor>.Failure(new GsrError(
                ErrorCode.ValidationFailed,
                "Random stream key does not match the weather snapshot.",
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"SnapshotStream='{snapshot.StreamKey.StreamName}'; Stream='{randomStream.Key.StreamName}'.")));
        }

        RngStateDto actualState = randomStream.Capture();
        if (actualState != snapshot.RngState)
        {
            return Result<WeatherEvolutionProcessor>.Failure(new GsrError(
                ErrorCode.ValidationFailed,
                "Random stream state does not match the weather snapshot.",
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"SnapshotDrawCount={snapshot.RngState.DrawCount}; StreamDrawCount={actualState.DrawCount}.")));
        }

        return Result<WeatherEvolutionProcessor>.Success(new WeatherEvolutionProcessor(
            snapshot.State,
            snapshot.EvolutionInterval,
            randomStream,
            snapshot.LastAdvancedGameTime));
    }

    private WeatherState EvolveStep(WeatherState state)
    {
        int conditionIndex = _randomStream.NextInt32(4);
        WeatherCondition condition = (WeatherCondition)(conditionIndex + 1);
        Fixed64 temperature = FixedMath.Clamp(
            FixedMath.Add(state.Temperature, NextSignedDelta(TemperatureRange)),
            MinTemperature,
            MaxTemperature);
        Fixed64 humidity = FixedMath.Clamp(
            FixedMath.Add(state.Humidity, NextSignedDelta(Fixed64.One)),
            Fixed64.Zero,
            MaxHumidity);
        Fixed64 windSpeed = FixedMath.Clamp(
            FixedMath.Add(state.WindSpeed, NextSignedDelta(WindRange)),
            Fixed64.Zero,
            MaxWindSpeed);
        Fixed64 precipitation = FixedMath.Clamp(
            FixedMath.Add(state.Precipitation, NextSignedDelta(Fixed64.One)),
            Fixed64.Zero,
            MaxPrecipitation);

        return new WeatherState(
            state.Calendar,
            state.Zone,
            state.GameTime + _evolutionInterval,
            temperature,
            humidity,
            windSpeed,
            precipitation,
            condition,
            state.EvolutionStep + 1);
    }

    private Fixed64 NextSignedDelta(Fixed64 range)
    {
        Fixed64 unit = _randomStream.NextUnitFixed64();
        if (unit.Raw < 0 || unit.Raw >= Fixed64.One.Raw)
        {
            throw new InvalidOperationException(
                "Random stream returned NextUnitFixed64 outside [0, 1).");
        }

        Fixed64 span = FixedMath.Multiply(
            unit,
            FixedMath.Add(range, range),
            FixedRoundingMode.TowardZero);
        return FixedMath.Subtract(span, range);
    }

    private static bool TryValidateState(WeatherState? state, out GsrError error)
    {
        if (state is null)
        {
            error = new GsrError(ErrorCode.ValidationFailed, "Weather state is null.");
            return false;
        }

        if (!state.Calendar.IsValid)
        {
            error = new GsrError(ErrorCode.ValidationFailed, "Weather state calendar identifier is empty.");
            return false;
        }

        if (!state.Zone.IsValid)
        {
            error = new GsrError(ErrorCode.ValidationFailed, "Weather state zone identifier is empty.");
            return false;
        }

        if (state.GameTime < 0)
        {
            error = new GsrError(ErrorCode.ValidationFailed, "Weather state game time must be non-negative.");
            return false;
        }

        if (state.EvolutionStep < 0)
        {
            error = new GsrError(ErrorCode.ValidationFailed, "Weather state evolution step must be non-negative.");
            return false;
        }

        if (!IsDefinedCondition(state.Condition))
        {
            error = new GsrError(ErrorCode.ValidationFailed, "Weather state condition is not defined.");
            return false;
        }

        if (state.Temperature.Raw < MinTemperature.Raw || state.Temperature.Raw > MaxTemperature.Raw)
        {
            error = new GsrError(ErrorCode.ValidationFailed, "Weather state temperature is out of range.");
            return false;
        }

        if (state.Humidity.Raw < Fixed64.Zero.Raw || state.Humidity.Raw > MaxHumidity.Raw)
        {
            error = new GsrError(ErrorCode.ValidationFailed, "Weather state humidity is out of range.");
            return false;
        }

        if (state.WindSpeed.Raw < Fixed64.Zero.Raw || state.WindSpeed.Raw > MaxWindSpeed.Raw)
        {
            error = new GsrError(ErrorCode.ValidationFailed, "Weather state wind speed is out of range.");
            return false;
        }

        if (state.Precipitation.Raw < Fixed64.Zero.Raw || state.Precipitation.Raw > MaxPrecipitation.Raw)
        {
            error = new GsrError(ErrorCode.ValidationFailed, "Weather state precipitation is out of range.");
            return false;
        }

        error = default;
        return true;
    }

    private static bool IsDefinedCondition(WeatherCondition condition)
        => condition is WeatherCondition.Clear or WeatherCondition.Cloudy
            or WeatherCondition.Rain or WeatherCondition.Storm;

    private static bool IsValidStreamKey(RngStreamKey key)
        => !key.WorldId.IsEmpty &&
            !key.OwnerId.IsEmpty &&
            !string.IsNullOrWhiteSpace(key.StreamName) &&
            key.StreamVersion > 0;

    private static bool IsValidRngStateShape(RngStateDto state)
        => !string.IsNullOrWhiteSpace(state.AlgorithmId) &&
            state.AlgorithmVersion > 0 &&
            !string.IsNullOrWhiteSpace(state.SeedDerivationId) &&
            state.SeedDerivationVersion > 0;
}

/// <summary>
/// Deterministic processor for season boundary commits and attached weather evolution. It never publishes events
/// to an event queue and never mutates other domains; successful advance calls return strongly typed
/// <see cref="SeasonStarted"/> intents plus the boundary occurrences they represent. Each
/// <c>(CalendarId, SeasonOrdinal)</c> is processed at most once, and boundary cursors are persisted in snapshots.
/// <para>
/// Calls process the half-open interval before the first advance as <c>[0, newGameTime]</c> (including the epoch
/// boundary at time 0) and subsequent intervals as <c>(CurrentGameTime, newGameTime]</c>. Offline jumps enumerate
/// every crossed boundary in <c>(CalendarId ordinal, StartGameTime, SeasonOrdinal)</c> order and fail atomically
/// with <see cref="ErrorCode.BudgetExceeded"/> when more than the requested maximum are crossed.
/// </para>
/// </summary>
public sealed class SeasonBoundaryProcessor
{
    private readonly object _sync = new();
    private readonly CalendarService _calendars;
    private WeatherEvolutionProcessor? _weather;
    private bool _started;
    private long _currentGameTime;
    private Dictionary<CalendarId, long> _nextOrdinals = new();
    private Dictionary<CalendarId, TimerRecord> _scheduledTimers = new();

    public SeasonBoundaryProcessor(CalendarService calendars, WeatherEvolutionProcessor? weather = null)
    {
        ArgumentNullException.ThrowIfNull(calendars);
        _calendars = calendars;
        _weather = weather;
    }

    public CalendarService Calendars => _calendars;

    public WeatherEvolutionProcessor? Weather
    {
        get
        {
            lock (_sync)
            {
                return _weather;
            }
        }
    }

    /// <summary>Last logical game time successfully processed by this processor.</summary>
    public long CurrentGameTime
    {
        get
        {
            lock (_sync)
            {
                return _currentGameTime;
            }
        }
    }

    /// <summary>Whether the initial epoch boundary interval has been processed at least once.</summary>
    public bool Started
    {
        get
        {
            lock (_sync)
            {
                return _started;
            }
        }
    }

    /// <summary>
    /// Advances processing to <paramref name="newGameTime"/>, emitting every crossed season boundary across all
    /// registered calendars exactly once in deterministic order and advancing attached weather to the same logical
    /// time. Negative time, backwards time, invalid counts, and boundary budget overflow fail without changing
    /// processor state or drawing weather randomness.
    /// </summary>
    public Result<SeasonBoundaryProcessResult> AdvanceTo(long newGameTime)
        => AdvanceTo(newGameTime, CalendarService.MaxBoundaryCount);

    /// <inheritdoc cref="AdvanceTo(long)"/>
    public Result<SeasonBoundaryProcessResult> AdvanceTo(long newGameTime, int maxCount)
    {
        lock (_sync)
        {
            return AdvanceToLocked(newGameTime, maxCount);
        }
    }

    /// <summary>Reads current logical game time from the calendar service's bound time domain and advances.</summary>
    public Result<SeasonBoundaryProcessResult> AdvanceToCurrentTime()
        => AdvanceToCurrentTime(CalendarService.MaxBoundaryCount);

    /// <inheritdoc cref="AdvanceToCurrentTime()"/>
    public Result<SeasonBoundaryProcessResult> AdvanceToCurrentTime(int maxCount)
    {
        Result<long> current = _calendars.GetCurrentGameTime();
        if (!current.IsSuccess)
        {
            return Result<SeasonBoundaryProcessResult>.Failure(current.Error);
        }

        return AdvanceTo(current.Value, maxCount);
    }

    /// <summary>
    /// Builds a deterministic one-shot timer record for a boundary occurrence. <see cref="TimerId"/> is derived from
    /// the calendar identifier and season ordinal, the payload uses
    /// <see cref="CalendarBoundaryTimerContract.PayloadSchema"/> version 1, and no delegate is stored.
    /// </summary>
    public static Result<TimerRecord> CreateBoundaryTimerRecord(
        TimeDomainId gameTimeDomain,
        SeasonBoundaryOccurrence? boundary)
    {
        if (string.IsNullOrWhiteSpace(gameTimeDomain.Value))
        {
            return Result<TimerRecord>.Failure(new GsrError(
                ErrorCode.InvalidArgument,
                "Game time domain identifier is empty."));
        }

        if (boundary is null)
        {
            return Result<TimerRecord>.Failure(new GsrError(
                ErrorCode.InvalidArgument,
                "Season boundary occurrence is null."));
        }

        if (!boundary.Calendar.IsValid || !boundary.Season.IsValid)
        {
            return Result<TimerRecord>.Failure(new GsrError(
                ErrorCode.ValidationFailed,
                "Season boundary occurrence has an invalid calendar or season identifier."));
        }

        if (boundary.SeasonOrdinal < 0 || boundary.StartGameTime < 0)
        {
            return Result<TimerRecord>.Failure(new GsrError(
                ErrorCode.ValidationFailed,
                "Season boundary occurrence ordinal and start time must be non-negative."));
        }

        Result<TimerId> timerId = CalendarBoundaryTimerIdentity.DeriveTimerId(
            boundary.Calendar,
            boundary.SeasonOrdinal);
        if (!timerId.IsSuccess)
        {
            return Result<TimerRecord>.Failure(timerId.Error);
        }

        Result<byte[]> payload = CalendarBoundaryTimerPayloadCodec.Encode(
            new CalendarBoundaryTimerPayload(
                boundary.Calendar,
                boundary.Season,
                boundary.SeasonOrdinal,
                boundary.StartGameTime));
        if (!payload.IsSuccess)
        {
            return Result<TimerRecord>.Failure(payload.Error);
        }

        TimerRecord record = new(
            timerId.Value,
            null,
            CalendarBoundaryTimerContract.TimerKind,
            gameTimeDomain,
            boundary.StartGameTime,
            null,
            TimerRepeatPolicy.OneShot,
            TimerCatchUpPolicy.CatchUp,
            CalendarBoundaryTimerContract.PayloadSchema,
            CalendarBoundaryTimerContract.PayloadSchemaVersion,
            new ReadOnlyMemory<byte>(payload.Value),
            false,
            0);
        return Result<TimerRecord>.Success(record);
    }

    /// <summary>
    /// Schedules the next unprocessed boundary timer for one registered calendar in the supplied timer service.
    /// Duplicate deterministic timer ids are treated as already scheduled. On failure no binding is recorded.
    /// </summary>
    public Result<TimerId> ScheduleNextBoundaryTimer(ITimerService timerService, CalendarId calendar)
    {
        if (timerService is null)
        {
            return Result<TimerId>.Failure(new GsrError(
                ErrorCode.InvalidArgument,
                "Timer service is null."));
        }

        if (!calendar.IsValid)
        {
            return Result<TimerId>.Failure(new GsrError(
                ErrorCode.InvalidArgument,
                "Calendar identifier is empty."));
        }

        lock (_sync)
        {
            if (!_calendars.IsRegistered(calendar))
            {
                return Result<TimerId>.Failure(new GsrError(
                    ErrorCode.NotFound,
                    "Calendar is not registered.",
                    string.Create(CultureInfo.InvariantCulture, $"CalendarId='{calendar.Value}'.")));
            }

            Result<SeasonBoundaryOccurrence> next;
            if (!_started)
            {
                next = _calendars.GetBoundaryOccurrence(calendar, 0);
            }
            else if (_nextOrdinals.TryGetValue(calendar, out long nextOrdinal))
            {
                next = _calendars.GetBoundaryOccurrence(calendar, nextOrdinal);
            }
            else
            {
                next = _calendars.GetNextBoundaryOccurrence(calendar, _currentGameTime);
            }

            if (!next.IsSuccess)
            {
                return Result<TimerId>.Failure(next.Error);
            }

            return ScheduleBoundaryTimerLocked(timerService, next.Value);
        }
    }

    /// <summary>Schedules next boundary timers for every registered calendar in calendar-id ordinal order.</summary>
    public Result<IReadOnlyList<TimerId>> ScheduleNextBoundaryTimers(ITimerService timerService)
    {
        if (timerService is null)
        {
            return Result<IReadOnlyList<TimerId>>.Failure(new GsrError(
                ErrorCode.InvalidArgument,
                "Timer service is null."));
        }

        IReadOnlyList<CalendarId> calendars = _calendars.GetRegisteredCalendars();
        List<TimerId> scheduled = new();
        for (int index = 0; index < calendars.Count; index++)
        {
            Result<TimerId> result = ScheduleNextBoundaryTimer(timerService, calendars[index]);
            if (!result.IsSuccess)
            {
                return Result<IReadOnlyList<TimerId>>.Failure(result.Error);
            }

            scheduled.Add(result.Value);
        }

        return Result<IReadOnlyList<TimerId>>.Success(Array.AsReadOnly(scheduled.ToArray()));
    }

    /// <summary>
    /// Processes one due boundary timer. The timer payload is validated against the registered calendar and its
    /// deterministic timer id, processing advances to <paramref name="nowGameTime"/> without skipping any crossed
    /// boundary, duplicate timer records for already processed ordinals emit no duplicate event, and the next
    /// boundary timer for the timer's calendar is scheduled after the advance commits.
    /// </summary>
    public Result<SeasonBoundaryProcessResult> ProcessDueBoundaryTimer(
        ITimerService? timerService,
        TimerRecord? dueTimer,
        long nowGameTime)
    {
        if (timerService is null)
        {
            return Result<SeasonBoundaryProcessResult>.Failure(new GsrError(
                ErrorCode.InvalidArgument,
                "Timer service is null."));
        }

        if (dueTimer is null)
        {
            return Result<SeasonBoundaryProcessResult>.Failure(new GsrError(
                ErrorCode.InvalidArgument,
                "Due timer record is null."));
        }

        if (nowGameTime < 0)
        {
            return Result<SeasonBoundaryProcessResult>.Failure(new GsrError(
                ErrorCode.ValidationFailed,
                "Game time must be non-negative.",
                string.Create(CultureInfo.InvariantCulture, $"NowGameTime={nowGameTime}.")));
        }

        lock (_sync)
        {
            Result<CalendarBoundaryTimerPayload> decoded = DecodeBoundaryTimer(
                dueTimer,
                _calendars.GameTimeDomain);
            if (!decoded.IsSuccess)
            {
                return Result<SeasonBoundaryProcessResult>.Failure(decoded.Error);
            }

            CalendarBoundaryTimerPayload payload = decoded.Value;
            if (!_calendars.IsRegistered(payload.Calendar))
            {
                return Result<SeasonBoundaryProcessResult>.Failure(new GsrError(
                    ErrorCode.NotFound,
                    "Calendar boundary timer references an unregistered calendar.",
                    string.Create(CultureInfo.InvariantCulture, $"CalendarId='{payload.Calendar.Value}'.")));
            }

            Result<SeasonBoundaryOccurrence> expected = _calendars.GetBoundaryOccurrence(
                payload.Calendar,
                payload.SeasonOrdinal);
            if (!expected.IsSuccess)
            {
                return Result<SeasonBoundaryProcessResult>.Failure(expected.Error);
            }

            if (expected.Value.Season != payload.Season ||
                expected.Value.StartGameTime != payload.StartGameTime)
            {
                return Result<SeasonBoundaryProcessResult>.Failure(new GsrError(
                    ErrorCode.ValidationFailed,
                    "Calendar boundary timer payload does not match the registered boundary.",
                    string.Create(
                        CultureInfo.InvariantCulture,
                        $"CalendarId='{payload.Calendar.Value}'; SeasonOrdinal={payload.SeasonOrdinal}.")));
            }

            if (payload.StartGameTime > nowGameTime)
            {
                return Result<SeasonBoundaryProcessResult>.Failure(new GsrError(
                    ErrorCode.ValidationFailed,
                    "Calendar boundary timer is not due at the supplied game time.",
                    string.Create(
                        CultureInfo.InvariantCulture,
                        $"DueGameTime={payload.StartGameTime}; NowGameTime={nowGameTime}.")));
            }

            Result<SeasonBoundaryProcessResult> advanced = AdvanceToLocked(
                nowGameTime,
                CalendarService.MaxBoundaryCount);
            if (!advanced.IsSuccess)
            {
                return advanced;
            }

            Result<TimerId> rescheduled = ScheduleNextBoundaryTimerLocked(
                timerService,
                payload.Calendar);
            if (!rescheduled.IsSuccess)
            {
                return Result<SeasonBoundaryProcessResult>.Failure(rescheduled.Error);
            }

            return advanced;
        }
    }

    /// <summary>
    /// Exports a deterministic snapshot of registered calendars, boundary cursors, attached weather state/RNG
    /// state, and scheduled timer bindings. Payload bytes are copied and all lists are read-only.
    /// </summary>
    public CalendarWeatherProcessorSnapshot ExportSnapshot()
    {
        lock (_sync)
        {
            CalendarServiceSnapshot calendars = _calendars.ExportSnapshot();
            WeatherSnapshot? weather = _weather?.ExportSnapshot();

            CalendarId[] progressIds = new CalendarId[_nextOrdinals.Count];
            _nextOrdinals.Keys.CopyTo(progressIds, 0);
            Array.Sort(progressIds, static (left, right) => left.CompareTo(right));
            CalendarProgressSnapshot[] progress = new CalendarProgressSnapshot[progressIds.Length];
            for (int index = 0; index < progressIds.Length; index++)
            {
                progress[index] = new CalendarProgressSnapshot(
                    progressIds[index],
                    _nextOrdinals[progressIds[index]]);
            }

            TimerRecord[] timerArray = new TimerRecord[_scheduledTimers.Count];
            int timerIndex = 0;
            foreach (TimerRecord timer in _scheduledTimers.Values)
            {
                timerArray[timerIndex] = CopyTimerRecord(timer);
                timerIndex++;
            }

            Array.Sort(timerArray, static (left, right) => left.Id.CompareTo(right.Id));
            return new CalendarWeatherProcessorSnapshot(
                CalendarWeatherSnapshotSchema.ProcessorSchema,
                CalendarWeatherSnapshotSchema.ProcessorSchemaVersion,
                calendars,
                _currentGameTime,
                _started,
                Array.AsReadOnly(progress),
                Array.AsReadOnly(timerArray),
                weather);
        }
    }

    /// <summary>
    /// Validates a processor snapshot in staging and creates a restored processor bound to
    /// <paramref name="timeService"/>. When the snapshot contains weather state, <paramref name="weatherStream"/>
    /// must be supplied already restored to the captured RNG state; otherwise it must be null. Invalid, corrupt,
    /// duplicate, domain-mismatched, or unknown-schema snapshots fail without creating or mutating a processor.
    /// </summary>
    public static Result<SeasonBoundaryProcessor> RestoreSnapshot(
        CalendarWeatherProcessorSnapshot? snapshot,
        ITimeService? timeService,
        IRandomStream? weatherStream = null)
    {
        if (timeService is null)
        {
            return Result<SeasonBoundaryProcessor>.Failure(new GsrError(
                ErrorCode.InvalidArgument,
                "Time service is null."));
        }

        if (snapshot is null)
        {
            return Result<SeasonBoundaryProcessor>.Failure(new GsrError(
                ErrorCode.InvalidArgument,
                "Calendar/weather processor snapshot is null."));
        }

        if (!string.Equals(
                snapshot.Schema.Value,
                CalendarWeatherSnapshotSchema.ProcessorSchemaIdValue,
                StringComparison.Ordinal) ||
            snapshot.SchemaVersion != CalendarWeatherSnapshotSchema.ProcessorSchemaVersion)
        {
            return Result<SeasonBoundaryProcessor>.Failure(new GsrError(
                ErrorCode.SchemaMismatch,
                "Calendar/weather processor snapshot schema or version is not supported.",
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"Schema='{snapshot.Schema.Value}'; Version={snapshot.SchemaVersion}.")));
        }

        if (snapshot.Calendars is null)
        {
            return Result<SeasonBoundaryProcessor>.Failure(new GsrError(
                ErrorCode.CorruptData,
                "Calendar/weather processor snapshot contains a null calendar snapshot."));
        }

        if (string.IsNullOrWhiteSpace(snapshot.Calendars.GameTimeDomain.Value))
        {
            return Result<SeasonBoundaryProcessor>.Failure(new GsrError(
                ErrorCode.CorruptData,
                "Calendar/weather processor snapshot game time domain is empty."));
        }

        Result<CalendarService> calendarsResult = CalendarService.RestoreSnapshot(
            snapshot.Calendars,
            timeService,
            snapshot.Calendars.GameTimeDomain);
        if (!calendarsResult.IsSuccess)
        {
            return Result<SeasonBoundaryProcessor>.Failure(calendarsResult.Error);
        }

        CalendarService calendars = calendarsResult.Value;

        WeatherEvolutionProcessor? weather = null;
        if (snapshot.Weather is not null)
        {
            if (weatherStream is null)
            {
                return Result<SeasonBoundaryProcessor>.Failure(new GsrError(
                    ErrorCode.ValidationFailed,
                    "Weather snapshot requires a restored random stream."));
            }

            Result<WeatherEvolutionProcessor> weatherResult = WeatherEvolutionProcessor.RestoreSnapshot(
                snapshot.Weather,
                weatherStream);
            if (!weatherResult.IsSuccess)
            {
                return Result<SeasonBoundaryProcessor>.Failure(weatherResult.Error);
            }

            weather = weatherResult.Value;
        }
        else if (weatherStream is not null)
        {
            return Result<SeasonBoundaryProcessor>.Failure(new GsrError(
                ErrorCode.ValidationFailed,
                "A random stream was supplied for a snapshot without weather state."));
        }

        if (snapshot.CurrentGameTime < 0)
        {
            return Result<SeasonBoundaryProcessor>.Failure(new GsrError(
                ErrorCode.CorruptData,
                "Calendar/weather processor snapshot round cursor must be non-negative."));
        }

        if (!snapshot.Started && snapshot.CurrentGameTime != 0)
        {
            return Result<SeasonBoundaryProcessor>.Failure(new GsrError(
                ErrorCode.CorruptData,
                "Unstarted calendar/weather processor snapshot must have zero current game time."));
        }

        if (snapshot.Progress is null || snapshot.ScheduledTimers is null)
        {
            return Result<SeasonBoundaryProcessor>.Failure(new GsrError(
                ErrorCode.CorruptData,
                "Calendar/weather processor snapshot contains a null collection."));
        }

        Dictionary<CalendarId, long> nextOrdinals = new();
        foreach (CalendarProgressSnapshot? progress in snapshot.Progress)
        {
            if (progress is null)
            {
                return Result<SeasonBoundaryProcessor>.Failure(new GsrError(
                    ErrorCode.CorruptData,
                    "Calendar/weather processor snapshot contains a null progress entry."));
            }

            if (!progress.Calendar.IsValid || !calendars.IsRegistered(progress.Calendar))
            {
                return Result<SeasonBoundaryProcessor>.Failure(new GsrError(
                    ErrorCode.CorruptData,
                    "Calendar/weather processor snapshot progress references an unknown calendar.",
                    string.Create(
                        CultureInfo.InvariantCulture,
                        $"CalendarId='{progress.Calendar.Value}'.")));
            }

            if (progress.NextSeasonOrdinal < 0)
            {
                return Result<SeasonBoundaryProcessor>.Failure(new GsrError(
                    ErrorCode.CorruptData,
                    "Calendar/weather processor snapshot progress ordinal is negative.",
                    string.Create(
                        CultureInfo.InvariantCulture,
                        $"CalendarId='{progress.Calendar.Value}'; NextSeasonOrdinal={progress.NextSeasonOrdinal}.")));
            }

            if (!nextOrdinals.TryAdd(progress.Calendar, progress.NextSeasonOrdinal))
            {
                return Result<SeasonBoundaryProcessor>.Failure(new GsrError(
                    ErrorCode.DuplicateIdentity,
                    "Calendar/weather processor snapshot contains duplicate progress entries.",
                    string.Create(
                        CultureInfo.InvariantCulture,
                        $"CalendarId='{progress.Calendar.Value}'.")));
            }

            if (!snapshot.Started)
            {
                if (progress.NextSeasonOrdinal != 0)
                {
                    return Result<SeasonBoundaryProcessor>.Failure(new GsrError(
                        ErrorCode.CorruptData,
                        "Unstarted processor progress must start at ordinal zero."));
                }

                continue;
            }

            if (progress.NextSeasonOrdinal == 0)
            {
                return Result<SeasonBoundaryProcessor>.Failure(new GsrError(
                    ErrorCode.CorruptData,
                    "Started processor progress must have processed at least one boundary."));
            }

            Result<SeasonBoundaryOccurrence> previousBoundary = calendars.GetBoundaryOccurrence(
                progress.Calendar,
                progress.NextSeasonOrdinal - 1);
            if (!previousBoundary.IsSuccess ||
                previousBoundary.Value.StartGameTime > snapshot.CurrentGameTime)
            {
                return Result<SeasonBoundaryProcessor>.Failure(new GsrError(
                    ErrorCode.CorruptData,
                    "Calendar/weather processor snapshot progress is inconsistent with the logical cursor.",
                    string.Create(
                        CultureInfo.InvariantCulture,
                        $"CalendarId='{progress.Calendar.Value}'; NextSeasonOrdinal={progress.NextSeasonOrdinal}.")));
            }
        }

        Dictionary<CalendarId, TimerRecord> scheduledTimers = new();
        HashSet<TimerId> seenTimerIds = new();
        foreach (TimerRecord? timer in snapshot.ScheduledTimers)
        {
            if (timer is null)
            {
                return Result<SeasonBoundaryProcessor>.Failure(new GsrError(
                    ErrorCode.CorruptData,
                    "Calendar/weather processor snapshot contains a null timer record."));
            }

            Result<CalendarBoundaryTimerPayload> decoded = DecodeBoundaryTimer(
                timer,
                calendars.GameTimeDomain);
            if (!decoded.IsSuccess)
            {
                return Result<SeasonBoundaryProcessor>.Failure(new GsrError(
                    ErrorCode.CorruptData,
                    "Calendar/weather processor snapshot contains an invalid boundary timer.",
                    decoded.Error.Message));
            }

            CalendarBoundaryTimerPayload payload = decoded.Value;
            if (!calendars.IsRegistered(payload.Calendar))
            {
                return Result<SeasonBoundaryProcessor>.Failure(new GsrError(
                    ErrorCode.CorruptData,
                    "Calendar/weather processor snapshot timer references an unknown calendar.",
                    string.Create(
                        CultureInfo.InvariantCulture,
                        $"CalendarId='{payload.Calendar.Value}'.")));
            }

            Result<SeasonBoundaryOccurrence> occurrence = calendars.GetBoundaryOccurrence(
                payload.Calendar,
                payload.SeasonOrdinal);
            if (!occurrence.IsSuccess ||
                occurrence.Value.Season != payload.Season ||
                occurrence.Value.StartGameTime != payload.StartGameTime)
            {
                return Result<SeasonBoundaryProcessor>.Failure(new GsrError(
                    ErrorCode.CorruptData,
                    "Calendar/weather processor snapshot timer payload does not match its calendar boundary."));
            }

            if (!seenTimerIds.Add(timer.Id))
            {
                return Result<SeasonBoundaryProcessor>.Failure(new GsrError(
                    ErrorCode.DuplicateIdentity,
                    "Calendar/weather processor snapshot contains duplicate boundary timer identifiers."));
            }

            if (!scheduledTimers.TryAdd(payload.Calendar, CopyTimerRecord(timer)))
            {
                return Result<SeasonBoundaryProcessor>.Failure(new GsrError(
                    ErrorCode.DuplicateIdentity,
                    "Calendar/weather processor snapshot contains multiple timers for one calendar.",
                    string.Create(
                        CultureInfo.InvariantCulture,
                        $"CalendarId='{payload.Calendar.Value}'.")));
            }

            if (nextOrdinals.TryGetValue(payload.Calendar, out long nextOrdinal) &&
                payload.SeasonOrdinal != nextOrdinal)
            {
                return Result<SeasonBoundaryProcessor>.Failure(new GsrError(
                    ErrorCode.CorruptData,
                    "Calendar/weather processor snapshot timer binding is inconsistent with progress.",
                    string.Create(
                        CultureInfo.InvariantCulture,
                        $"CalendarId='{payload.Calendar.Value}'; TimerOrdinal={payload.SeasonOrdinal}; NextOrdinal={nextOrdinal}.")));
            }
        }

        SeasonBoundaryProcessor processor = new(calendars, weather);
        processor._currentGameTime = snapshot.CurrentGameTime;
        processor._started = snapshot.Started;
        processor._nextOrdinals = nextOrdinals;
        processor._scheduledTimers = scheduledTimers;
        return Result<SeasonBoundaryProcessor>.Success(processor);
    }

    private Result<SeasonBoundaryProcessResult> AdvanceToLocked(long newGameTime, int maxCount)
    {
        if (newGameTime < 0)
        {
            return Result<SeasonBoundaryProcessResult>.Failure(new GsrError(
                ErrorCode.ValidationFailed,
                "Game time must be non-negative.",
                string.Create(CultureInfo.InvariantCulture, $"NewGameTime={newGameTime}.")));
        }

        if (maxCount <= 0 || maxCount > CalendarService.MaxBoundaryCount)
        {
            return Result<SeasonBoundaryProcessResult>.Failure(new GsrError(
                ErrorCode.ValidationFailed,
                "Boundary count must be positive and within the supported maximum.",
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"MaxCount={maxCount}; Maximum={CalendarService.MaxBoundaryCount}.")));
        }

        if (newGameTime < _currentGameTime)
        {
            return Result<SeasonBoundaryProcessResult>.Failure(new GsrError(
                ErrorCode.ValidationFailed,
                "Calendar/weather processing cannot move backwards in game time.",
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"CurrentGameTime={_currentGameTime}; NewGameTime={newGameTime}.")));
        }

        long fromGameTime = _currentGameTime;
        Result<IReadOnlyList<SeasonBoundaryOccurrence>> boundariesResult = _started
            ? _calendars.EnumerateBoundariesInRangeInternal(_currentGameTime, newGameTime, maxCount)
            : _calendars.EnumerateBoundariesInInclusiveRangeInternal(0, newGameTime, maxCount);
        if (!boundariesResult.IsSuccess)
        {
            return Result<SeasonBoundaryProcessResult>.Failure(boundariesResult.Error);
        }

        Dictionary<CalendarId, long> stagedNext = new(_nextOrdinals);
        List<SeasonStarted> events = new();
        List<SeasonBoundaryOccurrence> processed = new();
        HashSet<CalendarId> calendarsToClearBindings = new();
        foreach (SeasonBoundaryOccurrence occurrence in boundariesResult.Value)
        {
            if (!stagedNext.TryGetValue(occurrence.Calendar, out long nextOrdinal))
            {
                if (!_started)
                {
                    if (occurrence.SeasonOrdinal != 0)
                    {
                        return Result<SeasonBoundaryProcessResult>.Failure(new GsrError(
                            ErrorCode.CoreInvariantViolation,
                            "First processed season boundary must have ordinal zero.",
                            string.Create(
                                CultureInfo.InvariantCulture,
                                $"CalendarId='{occurrence.Calendar.Value}'; SeasonOrdinal={occurrence.SeasonOrdinal}.")));
                    }

                    nextOrdinal = 0;
                }
                else
                {
                    nextOrdinal = occurrence.SeasonOrdinal;
                }
            }

            if (occurrence.SeasonOrdinal < nextOrdinal)
            {
                continue;
            }

            if (occurrence.SeasonOrdinal > nextOrdinal)
            {
                return Result<SeasonBoundaryProcessResult>.Failure(new GsrError(
                    ErrorCode.CoreInvariantViolation,
                    "Season boundary sequence contains an ordinal gap.",
                    string.Create(
                        CultureInfo.InvariantCulture,
                        $"CalendarId='{occurrence.Calendar.Value}'; ExpectedOrdinal={nextOrdinal}; ActualOrdinal={occurrence.SeasonOrdinal}.")));
            }

            if (nextOrdinal == long.MaxValue)
            {
                return Result<SeasonBoundaryProcessResult>.Failure(new GsrError(
                    ErrorCode.BudgetExceeded,
                    "Season ordinal cursor overflows Int64."));
            }

            events.Add(new SeasonStarted(
                occurrence.Calendar,
                occurrence.Season,
                occurrence.SeasonOrdinal,
                occurrence.StartGameTime));
            processed.Add(occurrence);
            stagedNext[occurrence.Calendar] = nextOrdinal + 1;
            calendarsToClearBindings.Add(occurrence.Calendar);
        }

        WeatherEvolutionResult? weatherEvolution = null;
        if (_weather is not null)
        {
            Result<WeatherEvolutionResult> weatherResult = _weather.AdvanceTo(newGameTime);
            if (!weatherResult.IsSuccess)
            {
                return Result<SeasonBoundaryProcessResult>.Failure(weatherResult.Error);
            }

            weatherEvolution = weatherResult.Value;
        }

        _nextOrdinals = stagedNext;
        _started = true;
        _currentGameTime = newGameTime;
        foreach (CalendarId calendar in calendarsToClearBindings)
        {
            _scheduledTimers.Remove(calendar);
        }

        return Result<SeasonBoundaryProcessResult>.Success(new SeasonBoundaryProcessResult(
            fromGameTime,
            newGameTime,
            Array.AsReadOnly(events.ToArray()),
            Array.AsReadOnly(processed.ToArray()),
            weatherEvolution));
    }

    private Result<TimerId> ScheduleNextBoundaryTimerLocked(
        ITimerService timerService,
        CalendarId calendar)
    {
        Result<SeasonBoundaryOccurrence> next;
        if (!_started)
        {
            next = _calendars.GetBoundaryOccurrence(calendar, 0);
        }
        else if (_nextOrdinals.TryGetValue(calendar, out long nextOrdinal))
        {
            next = _calendars.GetBoundaryOccurrence(calendar, nextOrdinal);
        }
        else
        {
            next = _calendars.GetNextBoundaryOccurrence(calendar, _currentGameTime);
        }

        if (!next.IsSuccess)
        {
            return Result<TimerId>.Failure(next.Error);
        }

        return ScheduleBoundaryTimerLocked(timerService, next.Value);
    }

    private Result<TimerId> ScheduleBoundaryTimerLocked(
        ITimerService timerService,
        SeasonBoundaryOccurrence occurrence)
    {
        Result<TimerRecord> recordResult = CreateBoundaryTimerRecord(
            _calendars.GameTimeDomain,
            occurrence);
        if (!recordResult.IsSuccess)
        {
            return Result<TimerId>.Failure(recordResult.Error);
        }

        TimerRecord record = recordResult.Value;
        Result<TimerId> scheduled = timerService.Schedule(record);
        if (!scheduled.IsSuccess && scheduled.Error.Code != ErrorCode.DuplicateIdentity)
        {
            return Result<TimerId>.Failure(scheduled.Error);
        }

        _scheduledTimers[occurrence.Calendar] = CopyTimerRecord(record);
        return Result<TimerId>.Success(record.Id);
    }

    private static Result<CalendarBoundaryTimerPayload> DecodeBoundaryTimer(
        TimerRecord? timer,
        TimeDomainId expectedDomain)
    {
        if (timer is null)
        {
            return Result<CalendarBoundaryTimerPayload>.Failure(new GsrError(
                ErrorCode.InvalidArgument,
                "Boundary timer record is null."));
        }

        if (string.IsNullOrWhiteSpace(timer.Domain.Value) || timer.Domain != expectedDomain)
        {
            return Result<CalendarBoundaryTimerPayload>.Failure(new GsrError(
                ErrorCode.ValidationFailed,
                "Boundary timer belongs to a different time domain.",
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"TimerDomain='{timer.Domain.Value}'; ExpectedDomain='{expectedDomain.Value}'.")));
        }

        if (timer.TimerKind != CalendarBoundaryTimerContract.TimerKind)
        {
            return Result<CalendarBoundaryTimerPayload>.Failure(new GsrError(
                ErrorCode.ValidationFailed,
                "Boundary timer kind is not supported.",
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"TimerKind='{timer.TimerKind.Value}'.")));
        }

        if (timer.Schema != CalendarBoundaryTimerContract.PayloadSchema ||
            timer.SchemaVersion != CalendarBoundaryTimerContract.PayloadSchemaVersion)
        {
            return Result<CalendarBoundaryTimerPayload>.Failure(new GsrError(
                ErrorCode.ValidationFailed,
                "Boundary timer payload schema or version is not supported.",
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"Schema='{timer.Schema.Value}'; Version={timer.SchemaVersion}.")));
        }

        if (timer.Owner is not null || timer.PauseWithOwner)
        {
            return Result<CalendarBoundaryTimerPayload>.Failure(new GsrError(
                ErrorCode.ValidationFailed,
                "Boundary timer must be a world timer."));
        }

        if (timer.RepeatPolicy != TimerRepeatPolicy.OneShot || timer.PeriodUnits.HasValue)
        {
            return Result<CalendarBoundaryTimerPayload>.Failure(new GsrError(
                ErrorCode.ValidationFailed,
                "Boundary timer must be a one-shot timer without a period."));
        }

        if (timer.CatchUpPolicy != TimerCatchUpPolicy.CatchUp)
        {
            return Result<CalendarBoundaryTimerPayload>.Failure(new GsrError(
                ErrorCode.ValidationFailed,
                "Boundary timer must use the catch-up policy."));
        }

        if (timer.DueUnits < 0 || timer.Sequence < 0)
        {
            return Result<CalendarBoundaryTimerPayload>.Failure(new GsrError(
                ErrorCode.ValidationFailed,
                "Boundary timer due units and sequence must be non-negative."));
        }

        Result<CalendarBoundaryTimerPayload> decoded = CalendarBoundaryTimerPayloadCodec.Decode(
            timer.Payload);
        if (!decoded.IsSuccess)
        {
            return Result<CalendarBoundaryTimerPayload>.Failure(decoded.Error);
        }

        CalendarBoundaryTimerPayload payload = decoded.Value;
        if (payload.StartGameTime != timer.DueUnits)
        {
            return Result<CalendarBoundaryTimerPayload>.Failure(new GsrError(
                ErrorCode.ValidationFailed,
                "Boundary timer due units do not match its payload start game time.",
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"DueUnits={timer.DueUnits}; PayloadStartGameTime={payload.StartGameTime}.")));
        }

        Result<TimerId> expectedId = CalendarBoundaryTimerIdentity.DeriveTimerId(
            payload.Calendar,
            payload.SeasonOrdinal);
        if (!expectedId.IsSuccess)
        {
            return Result<CalendarBoundaryTimerPayload>.Failure(expectedId.Error);
        }

        if (expectedId.Value != timer.Id)
        {
            return Result<CalendarBoundaryTimerPayload>.Failure(new GsrError(
                ErrorCode.ValidationFailed,
                "Boundary timer identifier does not match its deterministic derivation."));
        }

        return Result<CalendarBoundaryTimerPayload>.Success(payload);
    }

    private static TimerRecord CopyTimerRecord(TimerRecord timer)
    {
        ReadOnlyMemory<byte> payload = timer.Payload.IsEmpty
            ? ReadOnlyMemory<byte>.Empty
            : new ReadOnlyMemory<byte>(timer.Payload.ToArray());
        return timer with { Payload = payload };
    }
}
