using System.Globalization;
using Gsr.Abstractions.Commands;
using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Messages;
using Gsr.Abstractions.Numerics;
using Gsr.Abstractions.Results;
using Gsr.Abstractions.Serialization;
using Gsr.Abstractions.Transactions;
using Gsr.Domains.Skills.Contracts;
using Gsr.Domains.Skills.Runtime;
using Gsr.Time.Contracts;
using Gsr.Time.Runtime;
using Xunit;

namespace Gsr.Skills.UnitTests;

internal static class SkillCastTestIds
{
    public static readonly WorldId WorldA = new(1UL, 2UL);
    public static readonly WorldId WorldB = new(3UL, 4UL);
    public static readonly TimeDomainId GameDomain = new("gsr.time.game");
    public static readonly TimeDomainId OtherDomain = new("gsr.time.other");

    public static StableId Id(ulong seed) => new(seed, seed + 10_000UL);

    public static CausalityId Causality(ulong seed) => new(Id(seed));

    public static ObjectRef Object(ulong seed, WorldId? world = null, string kind = "unit")
    {
        Result<ObjectRef> created = ObjectRef.Create(
            world ?? WorldA,
            ObjectKindId.Create(kind).Value,
            Id(seed));
        if (!created.IsSuccess)
        {
            throw new InvalidOperationException(created.Error.Message);
        }

        return created.Value;
    }

    public static DefinitionRef DefinitionRef(
        string name = "fireball",
        int major = 1,
        int minor = 0,
        int patch = 0,
        string hash = "hash-1")
    {
        Result<DefinitionId> id = DefinitionId.Create("test.skills", name);
        if (!id.IsSuccess)
        {
            throw new InvalidOperationException(id.Error.Message);
        }

        return new DefinitionRef(id.Value, new DefinitionVersion(major, minor, patch), hash);
    }

    public static SkillResourceKindId ResourceKind(string value) => new(value);

    public static SkillResourceCost Cost(string kind, long amount)
        => new(new SkillResourceKindId(kind), Fixed64.FromInt64(amount));

    public static SkillReleaseConsequence Consequence(
        byte[]? payload = null,
        string kind = "test.release",
        string schema = "gsr.test.release",
        int schemaVersion = 1)
    {
        return new SkillReleaseConsequence(
            kind,
            new SchemaId(schema),
            schemaVersion,
            payload is null ? ReadOnlyMemory<byte>.Empty : new ReadOnlyMemory<byte>(payload));
    }

    public static SkillDefinition Definition(
        DefinitionRef reference,
        long windup = 10,
        long channeling = 0,
        long recovery = 0,
        SkillTargetSnapshotPolicy targetPolicy = SkillTargetSnapshotPolicy.RequestOrder,
        bool allowEmptyTargets = false,
        SkillOwnerLostPolicy ownerLostPolicy = SkillOwnerLostPolicy.Interrupt,
        (string Kind, long Amount)[]? costs = null,
        byte[]? releasePayload = null,
        string consequenceKind = "test.release",
        string releaseSchema = "gsr.test.release",
        int releaseSchemaVersion = 1,
        SchemaId? stateSchema = null,
        int stateSchemaVersion = SkillCastSchemas.StateSchemaVersion,
        TimeDomainId? domain = null)
    {
        SkillResourceCost[] costList = Array.Empty<SkillResourceCost>();
        if (costs is not null)
        {
            costList = new SkillResourceCost[costs.Length];
            for (int index = 0; index < costs.Length; index++)
            {
                costList[index] = Cost(costs[index].Kind, costs[index].Amount);
            }
        }

        TimeDomainId timeDomain = domain ?? GameDomain;
        return new SkillDefinition(
            reference,
            new SkillCastTiming(
                new TimeDuration(timeDomain, windup),
                new TimeDuration(timeDomain, channeling),
                new TimeDuration(timeDomain, recovery)),
            targetPolicy,
            allowEmptyTargets,
            ownerLostPolicy,
            costList,
            Consequence(releasePayload, consequenceKind, releaseSchema, releaseSchemaVersion),
            stateSchema ?? SkillCastSchemas.StateSchema,
            stateSchemaVersion);
    }

    public static CastRequest Request(
        DefinitionRef skill,
        ObjectRef caster,
        CausalityId causality,
        params ObjectRef[] targets)
    {
        return new CastRequest(caster, skill, targets, causality);
    }

    public static TimeDomainState InitialDomainState(TimeDomainId? domain = null, RationalRate? rate = null)
    {
        return new TimeDomainState(
            domain ?? GameDomain,
            0,
            0,
            rate ?? new RationalRate(1, 1),
            false,
            TimeDomainPausePolicy.Freeze,
            0);
    }
}

internal sealed class TestClock : ISkillCastClock
{
    public long Tick { get; private set; }

    public TimePoint Time { get; private set; } = new(SkillCastTestIds.GameDomain, 0);

    public GsrError? Failure { get; set; }

    public bool Throw { get; set; }

    public int CallCount { get; private set; }

    public void Set(long units, long? tick = null, TimeDomainId? domain = null)
    {
        Time = new TimePoint(domain ?? Time.Domain, units);
        if (tick.HasValue)
        {
            Tick = tick.Value;
        }
    }

    public void SetTime(long tick, long units, TimeDomainId? domain = null)
    {
        Tick = tick;
        Time = new TimePoint(domain ?? Time.Domain, units);
    }

    public Result<SkillCastClockReading> GetNow()
    {
        CallCount++;
        if (Throw)
        {
            throw new InvalidOperationException("Fake clock failure.");
        }

        if (Failure is { } error)
        {
            return Result<SkillCastClockReading>.Failure(error);
        }

        return Result<SkillCastClockReading>.Success(new SkillCastClockReading(Tick, Time));
    }
}

internal sealed class TimeServiceClock : ISkillCastClock
{
    private readonly ITimeService _time;
    private readonly TimeDomainId _domain;

    public TimeServiceClock(ITimeService time, TimeDomainId domain)
    {
        _time = time;
        _domain = domain;
    }

    public Result<SkillCastClockReading> GetNow()
    {
        Result<TimeDomainState> state = _time.GetDomain(_domain);
        if (!state.IsSuccess)
        {
            return Result<SkillCastClockReading>.Failure(state.Error);
        }

        return Result<SkillCastClockReading>.Success(new SkillCastClockReading(
            _time.CurrentTick.Value,
            new TimePoint(_domain, state.Value.ElapsedUnits)));
    }
}

internal sealed class FakeOwnerValidator : ISkillCastOwnerValidator
{
    public HashSet<ObjectRef> Dead { get; } = new();

    public ErrorCode DeadCode { get; set; } = ErrorCode.NotFound;

    public GsrError? Failure { get; set; }

    public bool Throw { get; set; }

    public List<ObjectRef> Calls { get; } = new();

    public Result<Unit> ValidateAlive(ObjectRef reference)
    {
        Calls.Add(reference);
        if (Throw)
        {
            throw new InvalidOperationException("Fake owner validator failure.");
        }

        if (Failure is { } failure)
        {
            return Result<Unit>.Failure(failure);
        }

        if (Dead.Contains(reference))
        {
            return Result<Unit>.Failure(new GsrError(
                DeadCode,
                "Object is not alive.",
                SkillCastTestIds.Id(0).High.ToString(CultureInfo.InvariantCulture)));
        }

        return Result<Unit>.Success(Unit.Value);
    }
}

internal sealed class FakeReservationContext : ISkillCastReservationContext
{
    public long ExpectedVersion { get; set; } = 1;

    public long LeaseTicks { get; set; } = 1_000;

    public GsrError? Failure { get; set; }

    public List<(ObjectRef Owner, SkillResourceKindId ResourceKind, long RequestTick)> Calls { get; } = new();

    public Result<SkillReservationTicket> GetTicket(
        ObjectRef owner,
        SkillResourceKindId resourceKind,
        long requestTick)
    {
        Calls.Add((owner, resourceKind, requestTick));
        if (Failure is { } error)
        {
            return Result<SkillReservationTicket>.Failure(error);
        }

        return Result<SkillReservationTicket>.Success(new SkillReservationTicket(
            ExpectedVersion,
            requestTick + LeaseTicks));
    }
}

internal enum FakeReservationTokenState : byte
{
    Reserved = 1,
    Committed = 2,
    Released = 3,
}

internal sealed class ReservationCall
{
    public string Operation { get; init; } = string.Empty;

    public ObjectRef Owner { get; init; }

    public string ResourceKind { get; init; } = string.Empty;

    public Fixed64 Amount { get; init; }

    public long ExpectedVersion { get; init; }

    public long ExpiryTick { get; init; }

    public IdempotencyKey Key { get; init; }

    public ReservationToken Token { get; set; }
}

internal sealed class FakeReservationService : IReservationService
{
    private sealed class TokenRecord
    {
        public ReservationToken Token { get; init; }

        public ObjectRef Owner { get; init; }

        public string ResourceKind { get; init; } = string.Empty;

        public Fixed64 Amount { get; init; }

        public FakeReservationTokenState State { get; set; }

        public IdempotencyKey ReserveKey { get; init; }

        public IdempotencyKey? CommitKey { get; set; }

        public IdempotencyKey? ReleaseKey { get; set; }
    }

    private sealed record ReserveKeyRecord(
        ObjectRef Owner,
        string ResourceKind,
        Fixed64 Amount,
        long ExpectedVersion,
        long ExpiryTick,
        ReservationToken Token);

    private readonly Dictionary<string, long> _availableRaw = new(StringComparer.Ordinal);
    private readonly Dictionary<string, long> _committedRaw = new(StringComparer.Ordinal);
    private readonly Dictionary<string, long> _releasedRaw = new(StringComparer.Ordinal);
    private readonly Dictionary<ReservationToken, TokenRecord> _tokens = new();
    private readonly Dictionary<string, ReserveKeyRecord> _reserveByKey = new(StringComparer.Ordinal);
    private ulong _nextToken = 1;

    public List<ReservationCall> ReserveCalls { get; } = new();

    public List<ReservationCall> CommitCalls { get; } = new();

    public List<ReservationCall> ReleaseCalls { get; } = new();

    public int? FailReserveAtCall { get; set; }

    public string? FailReserveResourceKind { get; set; }

    public ErrorCode ReserveFailureCode { get; set; } = ErrorCode.DomainRejected;

    public int? FailCommitAtCall { get; set; }

    public string? FailCommitResourceKind { get; set; }

    public ErrorCode CommitFailureCode { get; set; } = ErrorCode.InternalError;

    public int? FailReleaseAtCall { get; set; }

    public string? FailReleaseResourceKind { get; set; }

    public ErrorCode ReleaseFailureCode { get; set; } = ErrorCode.InternalError;

    public void SetAvailable(string resourceKind, long units)
    {
        Fixed64 amount = Fixed64.FromInt64(units);
        if (amount.Raw < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(units));
        }

        _availableRaw[resourceKind] = amount.Raw;
    }

    public Fixed64 Available(string resourceKind)
        => new(_availableRaw.TryGetValue(resourceKind, out long raw) ? raw : 0);

    public Fixed64 Committed(string resourceKind)
        => new(_committedRaw.TryGetValue(resourceKind, out long raw) ? raw : 0);

    public Fixed64 Released(string resourceKind)
        => new(_releasedRaw.TryGetValue(resourceKind, out long raw) ? raw : 0);

    public FakeReservationTokenState StateOf(ReservationToken token)
    {
        return _tokens.TryGetValue(token, out TokenRecord? record)
            ? record.State
            : throw new InvalidOperationException("Reservation token is not known to the fake service.");
    }

    public void CopyStateFrom(FakeReservationService source)
    {
        _availableRaw.Clear();
        _committedRaw.Clear();
        _releasedRaw.Clear();
        _tokens.Clear();
        _reserveByKey.Clear();
        foreach (KeyValuePair<string, long> pair in source._availableRaw)
        {
            _availableRaw[pair.Key] = pair.Value;
        }

        foreach (KeyValuePair<string, long> pair in source._committedRaw)
        {
            _committedRaw[pair.Key] = pair.Value;
        }

        foreach (KeyValuePair<string, long> pair in source._releasedRaw)
        {
            _releasedRaw[pair.Key] = pair.Value;
        }

        foreach (KeyValuePair<ReservationToken, TokenRecord> pair in source._tokens)
        {
            TokenRecord record = pair.Value;
            _tokens[pair.Key] = new TokenRecord
            {
                Token = record.Token,
                Owner = record.Owner,
                ResourceKind = record.ResourceKind,
                Amount = record.Amount,
                State = record.State,
                ReserveKey = record.ReserveKey,
                CommitKey = record.CommitKey,
                ReleaseKey = record.ReleaseKey,
            };
        }

        foreach (KeyValuePair<string, ReserveKeyRecord> pair in source._reserveByKey)
        {
            _reserveByKey[pair.Key] = pair.Value;
        }

        _nextToken = source._nextToken;
    }

    public Result<ReservationToken> Reserve(
        ObjectRef owner,
        string resourceKindId,
        Fixed64 amount,
        long expectedVersion,
        long expiryTick,
        IdempotencyKey key)
    {
        ReservationCall call = new()
        {
            Operation = "Reserve",
            Owner = owner,
            ResourceKind = resourceKindId,
            Amount = amount,
            ExpectedVersion = expectedVersion,
            ExpiryTick = expiryTick,
            Key = key,
        };
        ReserveCalls.Add(call);
        if (ShouldFail(
                FailReserveAtCall,
                FailReserveResourceKind,
                ReserveCalls.Count,
                resourceKindId,
                ReserveFailureCode,
                out GsrError failure))
        {
            return Result<ReservationToken>.Failure(failure);
        }

        if (string.IsNullOrWhiteSpace(key.Value))
        {
            return Result<ReservationToken>.Failure(new GsrError(
                ErrorCode.InvalidArgument,
                "Reservation idempotency key is empty."));
        }

        if (string.IsNullOrWhiteSpace(resourceKindId) || amount.Raw <= 0)
        {
            return Result<ReservationToken>.Failure(new GsrError(
                ErrorCode.InvalidArgument,
                "Reservation resource kind or amount is invalid."));
        }

        if (_reserveByKey.TryGetValue(key.Value, out ReserveKeyRecord? existing))
        {
            if (existing.Owner == owner &&
                string.Equals(existing.ResourceKind, resourceKindId, StringComparison.Ordinal) &&
                existing.Amount == amount &&
                existing.ExpectedVersion == expectedVersion &&
                existing.ExpiryTick == expiryTick)
            {
                call.Token = existing.Token;
                return Result<ReservationToken>.Success(existing.Token);
            }

            return Result<ReservationToken>.Failure(new GsrError(
                ErrorCode.DuplicateIdentity,
                "Reservation idempotency key was used for a different request."));
        }

        long available = _availableRaw.TryGetValue(resourceKindId, out long existingAvailable)
            ? existingAvailable
            : 0;
        if (available < amount.Raw)
        {
            return Result<ReservationToken>.Failure(new GsrError(
                ErrorCode.DomainRejected,
                "Insufficient available resource for reservation.",
                $"ResourceKind='{resourceKindId}'."));
        }

        ReservationToken token = new(new StableId(0x1000UL, _nextToken++));
        TokenRecord record = new()
        {
            Token = token,
            Owner = owner,
            ResourceKind = resourceKindId,
            Amount = amount,
            State = FakeReservationTokenState.Reserved,
            ReserveKey = key,
        };
        _availableRaw[resourceKindId] = available - amount.Raw;
        _tokens.Add(token, record);
        _reserveByKey.Add(
            key.Value,
            new ReserveKeyRecord(owner, resourceKindId, amount, expectedVersion, expiryTick, token));
        call.Token = token;
        return Result<ReservationToken>.Success(token);
    }

    public Result<Unit> Commit(ReservationToken token, IdempotencyKey key)
    {
        TokenRecord? record = _tokens.TryGetValue(token, out TokenRecord? existing) ? existing : null;
        ReservationCall call = new()
        {
            Operation = "Commit",
            Owner = record?.Owner ?? default,
            ResourceKind = record?.ResourceKind ?? string.Empty,
            Amount = record?.Amount ?? default,
            Key = key,
            Token = token,
        };
        CommitCalls.Add(call);
        if (ShouldFail(
                FailCommitAtCall,
                FailCommitResourceKind,
                CommitCalls.Count,
                call.ResourceKind,
                CommitFailureCode,
                out GsrError failure))
        {
            return Result<Unit>.Failure(failure);
        }

        if (record is null)
        {
            return Result<Unit>.Failure(new GsrError(
                ErrorCode.NotFound,
                "Reservation token is unknown."));
        }

        if (record.State == FakeReservationTokenState.Committed)
        {
            return record.CommitKey == key
                ? Result<Unit>.Success(Unit.Value)
                : Result<Unit>.Failure(new GsrError(
                    ErrorCode.DuplicateIdentity,
                    "Reservation was already committed with a different idempotency key."));
        }

        if (record.State == FakeReservationTokenState.Released)
        {
            return Result<Unit>.Failure(new GsrError(
                ErrorCode.InvalidState,
                "Released reservation cannot be committed."));
        }

        record.State = FakeReservationTokenState.Committed;
        record.CommitKey = key;
        _committedRaw[record.ResourceKind] =
            (_committedRaw.TryGetValue(record.ResourceKind, out long raw) ? raw : 0) + record.Amount.Raw;
        return Result<Unit>.Success(Unit.Value);
    }

    public Result<Unit> Release(ReservationToken token, IdempotencyKey key)
    {
        TokenRecord? record = _tokens.TryGetValue(token, out TokenRecord? existing) ? existing : null;
        ReservationCall call = new()
        {
            Operation = "Release",
            Owner = record?.Owner ?? default,
            ResourceKind = record?.ResourceKind ?? string.Empty,
            Amount = record?.Amount ?? default,
            Key = key,
            Token = token,
        };
        ReleaseCalls.Add(call);
        if (ShouldFail(
                FailReleaseAtCall,
                FailReleaseResourceKind,
                ReleaseCalls.Count,
                call.ResourceKind,
                ReleaseFailureCode,
                out GsrError failure))
        {
            return Result<Unit>.Failure(failure);
        }

        if (record is null)
        {
            return Result<Unit>.Failure(new GsrError(
                ErrorCode.NotFound,
                "Reservation token is unknown."));
        }

        if (record.State == FakeReservationTokenState.Released)
        {
            return record.ReleaseKey == key
                ? Result<Unit>.Success(Unit.Value)
                : Result<Unit>.Failure(new GsrError(
                    ErrorCode.DuplicateIdentity,
                    "Reservation was already released with a different idempotency key."));
        }

        if (record.State == FakeReservationTokenState.Committed)
        {
            return Result<Unit>.Failure(new GsrError(
                ErrorCode.InvalidState,
                "Committed reservation cannot be released."));
        }

        record.State = FakeReservationTokenState.Released;
        record.ReleaseKey = key;
        long available = _availableRaw.TryGetValue(record.ResourceKind, out long existingAvailable)
            ? existingAvailable
            : 0;
        _availableRaw[record.ResourceKind] = available + record.Amount.Raw;
        _releasedRaw[record.ResourceKind] =
            (_releasedRaw.TryGetValue(record.ResourceKind, out long released) ? released : 0) + record.Amount.Raw;
        return Result<Unit>.Success(Unit.Value);
    }

    private static bool ShouldFail(
        int? failAtCall,
        string? failResourceKind,
        int callNumber,
        string resourceKind,
        ErrorCode code,
        out GsrError error)
    {
        bool shouldFail = (failAtCall.HasValue && failAtCall.Value == callNumber) ||
            (failResourceKind is not null &&
             string.Equals(failResourceKind, resourceKind, StringComparison.Ordinal));
        if (shouldFail)
        {
            error = new GsrError(
                code,
                "Injected fake reservation failure.",
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"Call={callNumber}; ResourceKind='{resourceKind}'."));
            return true;
        }

        error = default;
        return false;
    }
}

internal sealed class SkillCastTestHarness
{
    public SkillCastTestHarness(ISkillCastClock? clock = null, bool registerTimerKind = true)
    {
        ClockPort = clock ?? FakeClock;
        TimersConcrete = new TimerService();
        if (registerTimerKind)
        {
            Result<Unit> registered = TimersConcrete.RegisterTimerKind(
                new TimerKindDescriptor(SkillCastSchemas.TimerKind, OwnerMissingPolicy.Remove));
            if (!registered.IsSuccess)
            {
                throw new InvalidOperationException(registered.Error.Message);
            }
        }

        Machine = new SkillCastStateMachine(
            Definitions,
            Reservations,
            TimersConcrete,
            ClockPort,
            OwnerValidator,
            ReservationContext);
    }

    public TestClock FakeClock { get; } = new();

    public ISkillCastClock ClockPort { get; }

    public SkillDefinitionRegistry Definitions { get; } = new();

    public FakeReservationService Reservations { get; } = new();

    public FakeOwnerValidator OwnerValidator { get; } = new();

    public FakeReservationContext ReservationContext { get; } = new();

    public TimerService TimersConcrete { get; }

    public ITimerService Timers => TimersConcrete;

    public SkillCastStateMachine Machine { get; }

    public SkillDefinition AddDefinition(SkillDefinition definition)
    {
        Result<Unit> registered = Definitions.Register(definition);
        if (!registered.IsSuccess)
        {
            throw new InvalidOperationException(
                $"{registered.Error.Message}; {registered.Error.Detail}");
        }

        Result<SkillDefinition> canonical = Definitions.Get(definition.Definition);
        if (!canonical.IsSuccess)
        {
            throw new InvalidOperationException(canonical.Error.Message);
        }

        return canonical.Value;
    }

    public IReadOnlyList<TimerRecord> PopDue(
        long nowUnits,
        TimeDomainId? domain = null,
        int maxCount = 10)
    {
        return TimersConcrete.PopDue(domain ?? SkillCastTestIds.GameDomain, nowUnits, maxCount);
    }

    public Result<SkillCastTimerBatchResult> FireDue(
        long nowUnits,
        long? tick = null,
        TimeDomainId? domain = null,
        int maxCount = 10)
    {
        if (ClockPort == FakeClock)
        {
            FakeClock.SetTime(tick ?? FakeClock.Tick, nowUnits, domain);
        }

        IReadOnlyList<TimerRecord> due = PopDue(nowUnits, domain, maxCount);
        return Machine.ProcessDueTimers(due);
    }

    public IReadOnlyList<ISkillCastEvent> DrainEvents()
    {
        return Machine.DrainCommittedEvents().Events;
    }
}

internal static class SkillCastTestFactory
{
    public static SkillCastTestHarness CreateRestoredHarness(
        SkillCastTestHarness source,
        long tick,
        long units,
        TimeDomainId? domain = null)
    {
        SkillCastTestHarness restored = new();
        IReadOnlyList<SkillDefinition> definitions = source.Definitions.Enumerate();
        for (int index = 0; index < definitions.Count; index++)
        {
            restored.AddDefinition(definitions[index]);
        }

        restored.Reservations.CopyStateFrom(source.Reservations);
        restored.ReservationContext.ExpectedVersion = source.ReservationContext.ExpectedVersion;
        restored.ReservationContext.LeaseTicks = source.ReservationContext.LeaseTicks;
        restored.FakeClock.SetTime(tick, units, domain ?? SkillCastTestIds.GameDomain);
        return restored;
    }
}

internal static class SkillCastAssert
{
    public static void InstancesEqual(CastInstance expected, CastInstance actual)
    {
        Assert.Equal(expected.CastId, actual.CastId);
        Assert.Equal(expected.Caster, actual.Caster);
        Assert.Equal(expected.Skill, actual.Skill);
        Assert.Equal(expected.TargetSnapshot.ToArray(), actual.TargetSnapshot.ToArray());
        Assert.Equal(expected.State, actual.State);
        Assert.Equal(expected.StartedTick, actual.StartedTick);
        Assert.Equal(expected.StateSinceTick, actual.StateSinceTick);
        Assert.Equal(expected.CompletionDue, actual.CompletionDue);
        Assert.Equal(expected.ResourceReservations.ToArray(), actual.ResourceReservations.ToArray());
        Assert.Equal(expected.StateSchemaVersion, actual.StateSchemaVersion);
        Assert.Equal(expected.StatePayload.ToArray(), actual.StatePayload.ToArray());
    }

    public static void EventsEqual(
        IReadOnlyList<ISkillCastEvent> expected,
        IReadOnlyList<ISkillCastEvent> actual)
    {
        Assert.Equal(expected.Count, actual.Count);
        for (int index = 0; index < expected.Count; index++)
        {
            ISkillCastEvent left = expected[index];
            ISkillCastEvent right = actual[index];
            Assert.Equal(left.GetType(), right.GetType());
            Assert.Equal(left.TypeId, right.TypeId);
            Assert.Equal(left.CastId, right.CastId);
            Assert.Equal(left.Caster, right.Caster);
            Assert.Equal(left.Skill, right.Skill);
            Assert.Equal(left.State, right.State);
            Assert.Equal(left.Tick, right.Tick);
            Assert.Equal(left.CompletionDue, right.CompletionDue);
            Assert.Equal(left.EventSequence, right.EventSequence);
            Assert.Equal(left.PhaseOrdinal, right.PhaseOrdinal);
            Assert.Equal(left.Causality, right.Causality);
            switch (left)
            {
                case CastRequested expectedRequested when right is CastRequested actualRequested:
                    Assert.Equal(expectedRequested.TargetSnapshot.ToArray(), actualRequested.TargetSnapshot.ToArray());
                    break;
                case CastReleased expectedReleased when right is CastReleased actualReleased:
                    Assert.Equal(expectedReleased.TargetSnapshot.ToArray(), actualReleased.TargetSnapshot.ToArray());
                    Assert.Equal(expectedReleased.ReleaseConsequence.ConsequenceKindId, actualReleased.ReleaseConsequence.ConsequenceKindId);
                    Assert.Equal(expectedReleased.ReleaseConsequence.PayloadSchema, actualReleased.ReleaseConsequence.PayloadSchema);
                    Assert.Equal(expectedReleased.ReleaseConsequence.PayloadSchemaVersion, actualReleased.ReleaseConsequence.PayloadSchemaVersion);
                    Assert.Equal(
                        expectedReleased.ReleaseConsequence.Payload.ToArray(),
                        actualReleased.ReleaseConsequence.Payload.ToArray());
                    Assert.Equal(
                        expectedReleased.CommittedReservations.ToArray(),
                        actualReleased.CommittedReservations.ToArray());
                    break;
                case CastInterrupted expectedInterrupted when right is CastInterrupted actualInterrupted:
                    Assert.Equal(expectedInterrupted.Reason, actualInterrupted.Reason);
                    break;
                case CastCancelled expectedCancelled when right is CastCancelled actualCancelled:
                    Assert.Equal(expectedCancelled.Reason, actualCancelled.Reason);
                    break;
                case CastFailed expectedFailed when right is CastFailed actualFailed:
                    Assert.Equal(expectedFailed.Reason, actualFailed.Reason);
                    break;
                case CastResourceCommitted expectedCommitted when right is CastResourceCommitted actualCommitted:
                    Assert.Equal(expectedCommitted.ResourceKind, actualCommitted.ResourceKind);
                    Assert.Equal(expectedCommitted.Amount, actualCommitted.Amount);
                    Assert.Equal(expectedCommitted.Token, actualCommitted.Token);
                    break;
                case CastResourceReleased expectedResourceReleased when right is CastResourceReleased actualResourceReleased:
                    Assert.Equal(expectedResourceReleased.ResourceKind, actualResourceReleased.ResourceKind);
                    Assert.Equal(expectedResourceReleased.Amount, actualResourceReleased.Amount);
                    Assert.Equal(expectedResourceReleased.Token, actualResourceReleased.Token);
                    Assert.Equal(expectedResourceReleased.Reason, actualResourceReleased.Reason);
                    break;
            }
        }
    }

    public static void SnapshotsEqual(SkillCastSnapshot expected, SkillCastSnapshot actual)
    {
        Assert.Equal(expected.Schema, actual.Schema);
        Assert.Equal(expected.SchemaVersion, actual.SchemaVersion);
        Assert.Equal(expected.StableIdAlgorithmId, actual.StableIdAlgorithmId);
        Assert.Equal(expected.StableIdAlgorithmVersion, actual.StableIdAlgorithmVersion);
        Assert.Equal(expected.CastRequestDerivationId, actual.CastRequestDerivationId);
        Assert.Equal(expected.CastRequestDerivationVersion, actual.CastRequestDerivationVersion);
        Assert.Equal(expected.Definitions.Count, actual.Definitions.Count);
        for (int index = 0; index < expected.Definitions.Count; index++)
        {
            Assert.Equal(expected.Definitions[index], actual.Definitions[index]);
        }

        Assert.Equal(expected.Casts.Count, actual.Casts.Count);
        for (int index = 0; index < expected.Casts.Count; index++)
        {
            SkillCastSnapshotEntry left = expected.Casts[index];
            SkillCastSnapshotEntry right = actual.Casts[index];
            InstancesEqual(left.Instance, right.Instance);
            Assert.Equal(left.Causality, right.Causality);
            Assert.Equal(left.PhaseOrdinal, right.PhaseOrdinal);
            Assert.Equal(left.NextEventSequence, right.NextEventSequence);
            Assert.Equal(left.TimerSequence, right.TimerSequence);
            Assert.Equal(left.ActiveTimerId, right.ActiveTimerId);
            Assert.Equal(left.TerminalReason, right.TerminalReason);
            Assert.Equal(left.ResourcesCommitted, right.ResourcesCommitted);
            Assert.Equal(left.ResourcesReleased, right.ResourcesReleased);
            Assert.Equal(left.Reservations.Count, right.Reservations.Count);
            for (int reservationIndex = 0; reservationIndex < left.Reservations.Count; reservationIndex++)
            {
                SkillCastReservationSnapshot leftReservation = left.Reservations[reservationIndex];
                SkillCastReservationSnapshot rightReservation = right.Reservations[reservationIndex];
                Assert.Equal(leftReservation.ResourceKind, rightReservation.ResourceKind);
                Assert.Equal(leftReservation.Amount, rightReservation.Amount);
                Assert.Equal(leftReservation.Token, rightReservation.Token);
                Assert.Equal(leftReservation.ReserveKey, rightReservation.ReserveKey);
                Assert.Equal(leftReservation.CommitKey, rightReservation.CommitKey);
                Assert.Equal(leftReservation.ReleaseKey, rightReservation.ReleaseKey);
                Assert.Equal(leftReservation.State, rightReservation.State);
            }
        }

        Assert.Equal(expected.IdempotencyRecords.Count, actual.IdempotencyRecords.Count);
        for (int index = 0; index < expected.IdempotencyRecords.Count; index++)
        {
            SkillCastIdempotencyRecord left = expected.IdempotencyRecords[index];
            SkillCastIdempotencyRecord right = actual.IdempotencyRecords[index];
            Assert.Equal(left.CastId, right.CastId);
            Assert.Equal(left.Caster, right.Caster);
            Assert.Equal(left.Skill, right.Skill);
            Assert.Equal(left.TargetSnapshot.ToArray(), right.TargetSnapshot.ToArray());
            Assert.Equal(left.Causality, right.Causality);
        }

        Assert.Equal(expected.Timers.Count, actual.Timers.Count);
        for (int index = 0; index < expected.Timers.Count; index++)
        {
            SkillCastTimerSnapshot left = expected.Timers[index];
            SkillCastTimerSnapshot right = actual.Timers[index];
            Assert.Equal(left.TimerId, right.TimerId);
            Assert.Equal(left.CastId, right.CastId);
            Assert.Equal(left.ExpectedState, right.ExpectedState);
            Assert.Equal(left.TimerSequence, right.TimerSequence);
            Assert.Equal(left.Due, right.Due);
            Assert.Equal(left.RemainingUnits, right.RemainingUnits);
            Assert.Equal(left.Record.Id, right.Record.Id);
            Assert.Equal(left.Record.Owner, right.Record.Owner);
            Assert.Equal(left.Record.TimerKind, right.Record.TimerKind);
            Assert.Equal(left.Record.Domain, right.Record.Domain);
            Assert.Equal(left.Record.DueUnits, right.Record.DueUnits);
            Assert.Equal(left.Record.PeriodUnits, right.Record.PeriodUnits);
            Assert.Equal(left.Record.RepeatPolicy, right.Record.RepeatPolicy);
            Assert.Equal(left.Record.CatchUpPolicy, right.Record.CatchUpPolicy);
            Assert.Equal(left.Record.Schema, right.Record.Schema);
            Assert.Equal(left.Record.SchemaVersion, right.Record.SchemaVersion);
            Assert.Equal(left.Record.Payload.ToArray(), right.Record.Payload.ToArray());
            Assert.Equal(left.Record.PauseWithOwner, right.Record.PauseWithOwner);
            Assert.Equal(left.Record.Sequence, right.Record.Sequence);
        }

        Assert.Equal(expected.TimeWatermarks.ToArray(), actual.TimeWatermarks.ToArray());
        EventsEqual(expected.PendingEvents, actual.PendingEvents);
    }
}
