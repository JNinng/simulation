using System.Globalization;
using Gsr.Abstractions.Messages;
using Gsr.Abstractions.Results;
using Gsr.Time.Contracts;

namespace Gsr.Time.Contracts
{
    /// <summary>
    /// Interprets <see cref="TimeDomainState.IsPaused"/> for one time domain.
    /// <see cref="Freeze"/> skips accumulation completely while paused; <see cref="Continue"/> keeps advancing
    /// while paused (for domains such as calendars that must keep running during a gameplay pause).
    /// </summary>
    public enum TimeDomainPausePolicy : byte
    {
        Freeze = 1,
        Continue = 2,
    }

    /// <summary>
    /// Observable time-domain accumulator state. <see cref="ElapsedUnits"/> and <see cref="Remainder"/> are
    /// integer domain units; <see cref="Remainder"/> is always in <c>[0, Rate.Denominator)</c> and preserves the
    /// sub-unit rational progress across ticks without floating-point drift.
    /// </summary>
    public sealed record TimeDomainState(
        TimeDomainId Id,
        long ElapsedUnits,
        long Remainder,
        RationalRate Rate,
        bool IsPaused,
        TimeDomainPausePolicy PausePolicy,
        long LastAdvancedTick);

    /// <summary>
    /// Authoritative integer tick and rational time-domain service.
    /// </summary>
    public interface ITimeService
    {
        SimulationTick CurrentTick { get; }

        Result<TimeDomainState> GetDomain(TimeDomainId id);

        Result<Unit> AdvanceTo(SimulationTick tick);

        Result<Unit> SetRate(TimeDomainId id, RationalRate rate);

        Result<Unit> SetPaused(TimeDomainId id, bool paused);

        long ConvertDurationToDomainUnits(TimeDomainId id, long durationUnits);
    }
}

namespace Gsr.Time.Runtime
{
    /// <summary>
    /// Deterministic implementation of <see cref="ITimeService"/> backed by integer tick counters and rational
    /// accumulators. Domains are configured at construction (including restored <see cref="TimeDomainState"/>
    /// snapshots). <see cref="AdvanceTo"/> is the only operation that advances time; callers are expected to invoke
    /// it during the TimeAdvance phase and never from a Processor worker.
    /// </summary>
    public sealed class TimeDomainService : ITimeService
    {
        private readonly object _sync = new();
        private readonly Dictionary<TimeDomainId, DomainAccumulator> _domainsById;
        private readonly List<DomainAccumulator> _domainsByOrder;
        private readonly long[] _pendingElapsedUnits;
        private readonly long[] _pendingRemainder;
        private readonly long[] _pendingLastAdvancedTick;
        private SimulationTick _currentTick;

        public TimeDomainService()
            : this(new SimulationTick(0), Array.Empty<TimeDomainState>())
        {
        }

        public TimeDomainService(IEnumerable<TimeDomainState> initialDomains)
            : this(new SimulationTick(0), initialDomains)
        {
        }

        public TimeDomainService(SimulationTick initialTick, IEnumerable<TimeDomainState> initialDomains)
        {
            ArgumentNullException.ThrowIfNull(initialDomains);

            _currentTick = initialTick;
            _domainsById = new Dictionary<TimeDomainId, DomainAccumulator>();
            _domainsByOrder = new List<DomainAccumulator>();

            foreach (TimeDomainState state in initialDomains)
            {
                if (state is null)
                {
                    throw new ArgumentException("Initial time domain state is null.", nameof(initialDomains));
                }

                ValidateInitialState(state);
                DomainAccumulator accumulator = new(state);
                if (!_domainsById.TryAdd(state.Id, accumulator))
                {
                    throw new ArgumentException(
                        string.Create(
                            CultureInfo.InvariantCulture,
                            $"Time domain '{state.Id.Value}' is registered more than once."),
                        nameof(initialDomains));
                }

                _domainsByOrder.Add(accumulator);
            }

            _domainsByOrder.Sort(static (left, right) => left.Id.CompareTo(right.Id));
            int domainCount = _domainsByOrder.Count;
            _pendingElapsedUnits = new long[domainCount];
            _pendingRemainder = new long[domainCount];
            _pendingLastAdvancedTick = new long[domainCount];
        }

        public SimulationTick CurrentTick
        {
            get
            {
                lock (_sync)
                {
                    return _currentTick;
                }
            }
        }

        public Result<TimeDomainState> GetDomain(TimeDomainId id)
        {
            lock (_sync)
            {
                if (!IsValidDomainId(id))
                {
                    return Result<TimeDomainState>.Failure(new GsrError(
                        ErrorCode.InvalidArgument,
                        "Time domain identifier is empty."));
                }

                if (!_domainsById.TryGetValue(id, out DomainAccumulator? domain))
                {
                    return Result<TimeDomainState>.Failure(new GsrError(
                        ErrorCode.NotFound,
                        "Time domain is not registered.",
                        string.Create(CultureInfo.InvariantCulture, $"TimeDomainId={id.Value}.")));
                }

                return Result<TimeDomainState>.Success(domain.ToState());
            }
        }

        public Result<Unit> AdvanceTo(SimulationTick tick)
        {
            lock (_sync)
            {
                if (tick.Value <= _currentTick.Value)
                {
                    return Result<Unit>.Failure(new GsrError(
                        ErrorCode.ValidationFailed,
                        "AdvanceTo requires a tick strictly greater than CurrentTick.",
                        string.Create(
                            CultureInfo.InvariantCulture,
                            $"CurrentTick={_currentTick.Value}; RequestedTick={tick.Value}.")));
                }

                Int128 deltaTicks = (Int128)tick.Value - _currentTick.Value;

                // First pass validates every domain and stages results. No authoritative state changes unless
                // all domains can advance, so overflow failures are atomic across the whole time service.
                for (int index = 0; index < _domainsByOrder.Count; index++)
                {
                    if (!TryComputeAdvance(
                            _domainsByOrder[index],
                            deltaTicks,
                            tick.Value,
                            out long elapsedUnits,
                            out long remainder,
                            out long lastAdvancedTick,
                            out GsrError error))
                    {
                        return Result<Unit>.Failure(error);
                    }

                    _pendingElapsedUnits[index] = elapsedUnits;
                    _pendingRemainder[index] = remainder;
                    _pendingLastAdvancedTick[index] = lastAdvancedTick;
                }

                for (int index = 0; index < _domainsByOrder.Count; index++)
                {
                    DomainAccumulator domain = _domainsByOrder[index];
                    domain.ElapsedUnits = _pendingElapsedUnits[index];
                    domain.Remainder = _pendingRemainder[index];
                    domain.LastAdvancedTick = _pendingLastAdvancedTick[index];
                }

                _currentTick = tick;
                return Result<Unit>.Success(Unit.Value);
            }
        }

        public Result<Unit> SetRate(TimeDomainId id, RationalRate rate)
        {
            lock (_sync)
            {
                if (!IsValidDomainId(id))
                {
                    return Result<Unit>.Failure(new GsrError(
                        ErrorCode.InvalidArgument,
                        "Time domain identifier is empty."));
                }

                if (!_domainsById.TryGetValue(id, out DomainAccumulator? domain))
                {
                    return Result<Unit>.Failure(new GsrError(
                        ErrorCode.NotFound,
                        "Time domain is not registered.",
                        string.Create(CultureInfo.InvariantCulture, $"TimeDomainId={id.Value}.")));
                }

                if (rate.Numerator < 0)
                {
                    return Result<Unit>.Failure(new GsrError(
                        ErrorCode.ValidationFailed,
                        "Time domain rate numerator must be non-negative.",
                        string.Create(CultureInfo.InvariantCulture, $"Numerator={rate.Numerator}.")));
                }

                if (rate.Denominator <= 0)
                {
                    return Result<Unit>.Failure(new GsrError(
                        ErrorCode.ValidationFailed,
                        "Time domain rate denominator must be positive.",
                        string.Create(CultureInfo.InvariantCulture, $"Denominator={rate.Denominator}.")));
                }

                if (domain.Rate.Numerator < 0 ||
                    domain.Rate.Denominator <= 0 ||
                    domain.Remainder < 0 ||
                    domain.Remainder >= domain.Rate.Denominator)
                {
                    return Result<Unit>.Failure(new GsrError(
                        ErrorCode.CoreInvariantViolation,
                        "Time domain accumulator invariant is violated.",
                        string.Create(
                            CultureInfo.InvariantCulture,
                            $"Remainder={domain.Remainder}; Denominator={domain.Rate.Denominator}.")));
                }

                RationalRate normalized = new(rate.Numerator, rate.Denominator);
                Int128 rebased = ((Int128)domain.Remainder * normalized.Denominator) /
                    domain.Rate.Denominator;
                long newRemainder = (long)rebased;

                domain.Rate = normalized;
                domain.Remainder = newRemainder;
                return Result<Unit>.Success(Unit.Value);
            }
        }

        public Result<Unit> SetPaused(TimeDomainId id, bool paused)
        {
            lock (_sync)
            {
                if (!IsValidDomainId(id))
                {
                    return Result<Unit>.Failure(new GsrError(
                        ErrorCode.InvalidArgument,
                        "Time domain identifier is empty."));
                }

                if (!_domainsById.TryGetValue(id, out DomainAccumulator? domain))
                {
                    return Result<Unit>.Failure(new GsrError(
                        ErrorCode.NotFound,
                        "Time domain is not registered.",
                        string.Create(CultureInfo.InvariantCulture, $"TimeDomainId={id.Value}.")));
                }

                domain.IsPaused = paused;
                return Result<Unit>.Success(Unit.Value);
            }
        }

        public long ConvertDurationToDomainUnits(TimeDomainId id, long durationUnits)
        {
            lock (_sync)
            {
                if (!IsValidDomainId(id))
                {
                    throw new ArgumentException("Time domain identifier is empty.", nameof(id));
                }

                if (!_domainsById.TryGetValue(id, out DomainAccumulator? domain))
                {
                    throw new KeyNotFoundException(string.Create(
                        CultureInfo.InvariantCulture,
                        $"Time domain '{id.Value}' is not registered."));
                }

                RationalRate rate = domain.Rate;
                if (rate.Numerator < 0 || rate.Denominator <= 0)
                {
                    throw new InvalidOperationException("Time domain rate invariant is violated.");
                }

                Int128 converted = ((Int128)durationUnits * rate.Numerator) / rate.Denominator;
                if (converted < long.MinValue || converted > long.MaxValue)
                {
                    throw new OverflowException(string.Create(
                        CultureInfo.InvariantCulture,
                        $"Converting duration {durationUnits} into time domain '{id.Value}' overflows Int64."));
                }

                return (long)converted;
            }
        }

        private static void ValidateInitialState(TimeDomainState state)
        {
            if (!IsValidDomainId(state.Id))
            {
                throw new ArgumentException("Time domain identifier is empty.", nameof(state));
            }

            RationalRate rate = state.Rate;
            if (rate.Numerator < 0 || rate.Denominator <= 0)
            {
                throw new ArgumentOutOfRangeException(
                    nameof(state),
                    "Time domain rate must have a non-negative numerator and a positive denominator.");
            }

            if (RationalRate.GreatestCommonDivisor(rate.Numerator, rate.Denominator) != 1)
            {
                throw new ArgumentException("Time domain rate must be reduced.", nameof(state));
            }

            if (state.Remainder < 0 || state.Remainder >= rate.Denominator)
            {
                throw new ArgumentOutOfRangeException(
                    nameof(state),
                    "Time domain remainder must be in [0, Rate.Denominator).");
            }

            if (state.PausePolicy != TimeDomainPausePolicy.Freeze &&
                state.PausePolicy != TimeDomainPausePolicy.Continue)
            {
                throw new ArgumentException("Time domain pause policy is not defined.", nameof(state));
            }
        }

        private static bool TryComputeAdvance(
            DomainAccumulator domain,
            Int128 deltaTicks,
            long tickValue,
            out long elapsedUnits,
            out long remainder,
            out long lastAdvancedTick,
            out GsrError error)
        {
            elapsedUnits = domain.ElapsedUnits;
            remainder = domain.Remainder;
            lastAdvancedTick = domain.LastAdvancedTick;
            error = default;

            RationalRate rate = domain.Rate;
            if (rate.Numerator < 0 || rate.Denominator <= 0)
            {
                error = new GsrError(
                    ErrorCode.CoreInvariantViolation,
                    "Time domain rate invariant is violated.",
                    string.Create(
                        CultureInfo.InvariantCulture,
                        $"Numerator={rate.Numerator}; Denominator={rate.Denominator}."));
                return false;
            }

            if (domain.Remainder < 0 || domain.Remainder >= rate.Denominator)
            {
                error = new GsrError(
                    ErrorCode.CoreInvariantViolation,
                    "Time domain remainder invariant is violated.",
                    string.Create(
                        CultureInfo.InvariantCulture,
                        $"Remainder={domain.Remainder}; Denominator={rate.Denominator}."));
                return false;
            }

            if (domain.IsPaused && domain.PausePolicy == TimeDomainPausePolicy.Freeze)
            {
                return true;
            }

            Int128 scaled;
            try
            {
                scaled = checked((Int128)domain.Remainder + (deltaTicks * rate.Numerator));
            }
            catch (OverflowException ex)
            {
                error = new GsrError(
                    ErrorCode.BudgetExceeded,
                    "Time domain accumulation overflowed the 128-bit intermediate range.",
                    ex.Message);
                return false;
            }

            Int128 advance = scaled / rate.Denominator;
            Int128 newElapsed = (Int128)domain.ElapsedUnits + advance;
            if (newElapsed < long.MinValue || newElapsed > long.MaxValue)
            {
                error = new GsrError(
                    ErrorCode.BudgetExceeded,
                    "Time domain elapsed units overflow Int64.",
                    string.Create(
                        CultureInfo.InvariantCulture,
                        $"ElapsedUnits={domain.ElapsedUnits}; Advance={advance}."));
                return false;
            }

            elapsedUnits = (long)newElapsed;
            remainder = (long)(scaled % rate.Denominator);
            lastAdvancedTick = tickValue;
            return true;
        }

        private static bool IsValidDomainId(TimeDomainId id) => !string.IsNullOrWhiteSpace(id.Value);

        private sealed class DomainAccumulator
        {
            public DomainAccumulator(TimeDomainState state)
            {
                Id = state.Id;
                ElapsedUnits = state.ElapsedUnits;
                Remainder = state.Remainder;
                Rate = state.Rate;
                IsPaused = state.IsPaused;
                PausePolicy = state.PausePolicy;
                LastAdvancedTick = state.LastAdvancedTick;
            }

            public TimeDomainId Id { get; }

            public long ElapsedUnits { get; set; }

            public long Remainder { get; set; }

            public RationalRate Rate { get; set; }

            public bool IsPaused { get; set; }

            public TimeDomainPausePolicy PausePolicy { get; }

            public long LastAdvancedTick { get; set; }

            public TimeDomainState ToState() => new(
                Id,
                ElapsedUnits,
                Remainder,
                Rate,
                IsPaused,
                PausePolicy,
                LastAdvancedTick);
        }
    }
}
