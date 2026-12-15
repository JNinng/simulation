using System.Text.Json.Serialization;
using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Messages;
using Gsr.Abstractions.Random;
using Gsr.Abstractions.Results;
using Gsr.Abstractions.Serialization;
using Gsr.Persistence.Contracts;
using Gsr.Persistence.Json;
using Gsr.Persistence.Runtime;
using Gsr.Runtime.Random;
using Gsr.Time.Contracts;
using Gsr.Time.Runtime;
using Xunit;
using static Gsr.PersistenceCompatibilityTests.Migrations.CompatibilityTestSupport;
using Gsr.PersistenceCompatibilityTests.Migrations;

namespace Gsr.PersistenceCompatibilityTests;

internal sealed record ContinuationTimerDto(
    ulong IdHigh,
    ulong IdLow,
    long DueUnits,
    long? PeriodUnits,
    int RepeatPolicy,
    int CatchUpPolicy,
    string Schema,
    int SchemaVersion,
    byte[] Payload,
    int Sequence);

internal sealed record ContinuationStateDto(
    long CompletedTick,
    long Counter,
    ulong RngOwnerHigh,
    ulong RngOwnerLow,
    string StreamName,
    int StreamVersion,
    ulong S0,
    ulong S1,
    ulong S2,
    ulong S3,
    ulong DrawCount,
    string DomainId,
    long ElapsedUnits,
    long Remainder,
    long RateNumerator,
    long RateDenominator,
    bool IsPaused,
    int PausePolicy,
    long LastAdvancedTick,
    ulong NextTimerOrdinal,
    ContinuationTimerDto[] Timers,
    ulong[] SeenTimerIdsLow);

[JsonSourceGenerationOptions(
    WriteIndented = false,
    DefaultIgnoreCondition = JsonIgnoreCondition.Never,
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(ContinuationStateDto))]
internal sealed partial class ContinuationJsonContext : JsonSerializerContext
{
}

internal sealed record ContinuationObservation(
    long Tick,
    long Counter,
    ulong DrawCount,
    long ElapsedUnits,
    long Remainder,
    int DueTimerCount,
    long DueTimerSum,
    int ActiveTimerCount,
    byte[] EncodedState);

internal sealed class ContinuationWorld
{
    public const string TimerKindName = "gsr.continuation.timer";
    public const string TimerPayloadSchema = "gsr.continuation.timer-payload";
    public const string StreamName = "continuation.rng";
    public const int StreamVersion = 1;
    public const ulong WorldSeed = 0x5555_AAAA_3333_CCCCUL;
    public static readonly WorldId ContinuationWorldId = new(0xC1, 0xC2);
    public static readonly TimeDomainId GameDomain = new("gsr.continuation.game");
    public static readonly StableId RngOwner = new(0x301, 1);
    public static readonly TimerKindId TimerKind = new(TimerKindName);
    public static readonly SchemaId StateSchema = new("gsr.test.continuation.state");
    public const int StateSchemaVersion = 1;

    private readonly JsonSnapshotCodec _codec;
    private readonly WorldId _worldId;
    private readonly IRandomStream _stream;
    private readonly TimeDomainService _time;
    private readonly TimerService _timers;
    private ulong _nextTimerOrdinal;

    private ContinuationWorld(
        JsonSnapshotCodec codec,
        WorldId worldId,
        IRandomStream stream,
        TimeDomainService time,
        TimerService timers,
        ulong nextTimerOrdinal,
        long completedTick,
        long counter)
    {
        _codec = codec;
        _worldId = worldId;
        _stream = stream;
        _time = time;
        _timers = timers;
        _nextTimerOrdinal = nextTimerOrdinal;
        CompletedTick = completedTick;
        Counter = counter;
    }

    public long CompletedTick { get; private set; }

    public long Counter { get; private set; }

    public static JsonSnapshotCodec CreateCodec()
    {
        JsonSnapshotCodec codec = new();
        codec.Register<ContinuationStateDto>(
            StateSchema,
            StateSchemaVersion,
            ContinuationJsonContext.Default);
        return codec;
    }

    public static ContinuationWorld Create(JsonSnapshotCodec codec)
    {
        RngService rng = new(ContinuationWorldId, WorldSeed);
        Result<IRandomStream> opened = rng.Open(new RngStreamKey(
            ContinuationWorldId,
            RngOwner,
            StreamName,
            StreamVersion));
        if (!opened.IsSuccess)
        {
            throw new InvalidOperationException("Failed to open continuation RNG stream: " + opened.Error.Message);
        }

        TimeDomainService time = new(
            new SimulationTick(0),
            new[]
            {
                new TimeDomainState(
                    GameDomain,
                    0,
                    0,
                    new RationalRate(1, 1),
                    false,
                    TimeDomainPausePolicy.Freeze,
                    0),
            });
        TimerService timers = new();
        Result<Unit> kindRegistered = timers.RegisterTimerKind(
            new TimerKindDescriptor(TimerKind, OwnerMissingPolicy.Remove));
        if (!kindRegistered.IsSuccess)
        {
            throw new InvalidOperationException("Failed to register continuation timer kind: " + kindRegistered.Error.Message);
        }

        TimerRecord initialTimer = new(
            new TimerId(new StableId(0x600, 1)),
            null,
            TimerKind,
            GameDomain,
            3,
            4,
            TimerRepeatPolicy.FixedRate,
            TimerCatchUpPolicy.CatchUp,
            new SchemaId(TimerPayloadSchema),
            1,
            new ReadOnlyMemory<byte>(new byte[] { 1 }),
            false,
            0);
        Result<TimerId> scheduled = timers.Schedule(initialTimer);
        if (!scheduled.IsSuccess)
        {
            throw new InvalidOperationException("Failed to schedule initial continuation timer: " + scheduled.Error.Message);
        }

        return new ContinuationWorld(
            codec,
            ContinuationWorldId,
            opened.Value,
            time,
            timers,
            nextTimerOrdinal: 2,
            completedTick: 0,
            counter: 0);
    }

    public static Result<ContinuationWorld> FromSnapshot(
        JsonSnapshotCodec codec,
        WorldId worldId,
        ContinuationStateDto dto)
    {
        if (dto is null)
        {
            return Result<ContinuationWorld>.Failure(new GsrError(
                ErrorCode.InvalidArgument,
                "Continuation state DTO is null."));
        }

        if (dto.CompletedTick < 0 ||
            dto.Timers is null ||
            dto.SeenTimerIdsLow is null)
        {
            return Result<ContinuationWorld>.Failure(new GsrError(
                ErrorCode.CorruptData,
                "Continuation state DTO is incomplete."));
        }

        RngService rng = new(worldId, WorldSeed);
        RngStreamKey key = new(worldId, new StableId(dto.RngOwnerHigh, dto.RngOwnerLow), dto.StreamName, dto.StreamVersion);
        RngStateDto rngState = new(
            RngService.AlgorithmId,
            RngService.AlgorithmVersion,
            RngService.SeedDerivationId,
            RngService.SeedDerivationVersion,
            dto.S0,
            dto.S1,
            dto.S2,
            dto.S3,
            dto.DrawCount);
        Result<IRandomStream> restoredStream = rng.Restore(key, rngState);
        if (!restoredStream.IsSuccess)
        {
            return Result<ContinuationWorld>.Failure(restoredStream.Error);
        }

        TimeDomainService time;
        try
        {
            time = new TimeDomainService(
                new SimulationTick(dto.CompletedTick),
                new[]
                {
                    new TimeDomainState(
                        new TimeDomainId(dto.DomainId),
                        dto.ElapsedUnits,
                        dto.Remainder,
                        new RationalRate(dto.RateNumerator, dto.RateDenominator),
                        dto.IsPaused,
                        (TimeDomainPausePolicy)dto.PausePolicy,
                        dto.LastAdvancedTick),
                });
        }
        catch (Exception exception) when (exception is ArgumentException or OverflowException)
        {
            return Result<ContinuationWorld>.Failure(new GsrError(
                ErrorCode.CorruptData,
                "Continuation time domain state is invalid.",
                exception.Message));
        }

        TimerService timers = new();
        Result<Unit> kindRegistered = timers.RegisterTimerKind(
            new TimerKindDescriptor(TimerKind, OwnerMissingPolicy.Remove));
        if (!kindRegistered.IsSuccess)
        {
            return Result<ContinuationWorld>.Failure(kindRegistered.Error);
        }

        List<TimerRecord> records = new(dto.Timers.Length);
        for (int index = 0; index < dto.Timers.Length; index++)
        {
            ContinuationTimerDto timer = dto.Timers[index];
            records.Add(new TimerRecord(
                new TimerId(new StableId(timer.IdHigh, timer.IdLow)),
                null,
                TimerKind,
                GameDomain,
                timer.DueUnits,
                timer.PeriodUnits,
                (TimerRepeatPolicy)timer.RepeatPolicy,
                (TimerCatchUpPolicy)timer.CatchUpPolicy,
                new SchemaId(timer.Schema),
                timer.SchemaVersion,
                new ReadOnlyMemory<byte>(timer.Payload),
                false,
                timer.Sequence));
        }

        List<TimerId> seen = new(dto.SeenTimerIdsLow.Length);
        for (int index = 0; index < dto.SeenTimerIdsLow.Length; index++)
        {
            seen.Add(new TimerId(new StableId(0x600, dto.SeenTimerIdsLow[index])));
        }

        TimerSnapshot timerSnapshot = new(
            Array.AsReadOnly(records.ToArray()),
            Array.AsReadOnly(seen.ToArray()),
            Array.AsReadOnly(new[] { new TimerKindDescriptor(TimerKind, OwnerMissingPolicy.Remove) }),
            Array.Empty<ObjectRef>(),
            Array.Empty<TimeDomainId>());
        Result<TimerService> restoredTimers = TimerService.RestoreSnapshot(timerSnapshot);
        if (!restoredTimers.IsSuccess)
        {
            return Result<ContinuationWorld>.Failure(restoredTimers.Error);
        }

        return Result<ContinuationWorld>.Success(new ContinuationWorld(
            codec,
            worldId,
            restoredStream.Value,
            time,
            restoredTimers.Value,
            dto.NextTimerOrdinal,
            dto.CompletedTick,
            dto.Counter));
    }

    public Result<ContinuationObservation> AdvanceOneTick()
    {
        long tick = CompletedTick + 1;
        Result<Unit> advanced = _time.AdvanceTo(new SimulationTick(tick));
        if (!advanced.IsSuccess)
        {
            return Result<ContinuationObservation>.Failure(advanced.Error);
        }

        ulong draw = _stream.NextUInt64();
        Counter = unchecked((Counter * 31L) + (long)(draw % 1000UL) + tick);
        Result<TimeDomainState> domainState = _time.GetDomain(GameDomain);
        if (!domainState.IsSuccess)
        {
            return Result<ContinuationObservation>.Failure(domainState.Error);
        }

        IReadOnlyList<TimerRecord> due = _timers.PopDue(GameDomain, domainState.Value.ElapsedUnits, 100);
        long dueSum = 0;
        for (int index = 0; index < due.Count; index++)
        {
            TimerRecord record = due[index];
            long delta = record.Payload.Length > 0 ? record.Payload.Span[0] : 0;
            Counter = unchecked(Counter + delta);
            dueSum += delta;
        }

        if (tick % 5 == 0)
        {
            ulong ordinal = _nextTimerOrdinal;
            _nextTimerOrdinal = checked(_nextTimerOrdinal + 1);
            TimerRecord followUp = new(
                new TimerId(new StableId(0x600, ordinal)),
                null,
                TimerKind,
                GameDomain,
                tick + 7,
                null,
                TimerRepeatPolicy.OneShot,
                TimerCatchUpPolicy.CatchUp,
                new SchemaId(TimerPayloadSchema),
                1,
                new ReadOnlyMemory<byte>(new byte[] { 3 }),
                false,
                checked((int)ordinal));
            Result<TimerId> scheduled = _timers.Schedule(followUp);
            if (!scheduled.IsSuccess)
            {
                return Result<ContinuationObservation>.Failure(scheduled.Error);
            }
        }

        CompletedTick = tick;
        byte[] encoded = EncodeState();
        Result<TimerSnapshot> timerSnapshot = _timers.ExportSnapshot();
        if (!timerSnapshot.IsSuccess)
        {
            return Result<ContinuationObservation>.Failure(timerSnapshot.Error);
        }

        return Result<ContinuationObservation>.Success(new ContinuationObservation(
            tick,
            Counter,
            _stream.DrawCount,
            domainState.Value.ElapsedUnits,
            domainState.Value.Remainder,
            due.Count,
            dueSum,
            timerSnapshot.Value.Timers.Count,
            encoded));
    }

    public Result<ContinuationStateDto> CaptureDto()
    {
        RngStateDto rngState = _stream.Capture();
        Result<TimeDomainState> timeState = _time.GetDomain(GameDomain);
        if (!timeState.IsSuccess)
        {
            return Result<ContinuationStateDto>.Failure(timeState.Error);
        }

        Result<TimerSnapshot> timerSnapshot = _timers.ExportSnapshot();
        if (!timerSnapshot.IsSuccess)
        {
            return Result<ContinuationStateDto>.Failure(timerSnapshot.Error);
        }

        List<ContinuationTimerDto> timers = new(timerSnapshot.Value.Timers.Count);
        for (int index = 0; index < timerSnapshot.Value.Timers.Count; index++)
        {
            TimerRecord record = timerSnapshot.Value.Timers[index];
            timers.Add(new ContinuationTimerDto(
                record.Id.Value.High,
                record.Id.Value.Low,
                record.DueUnits,
                record.PeriodUnits,
                (int)record.RepeatPolicy,
                (int)record.CatchUpPolicy,
                record.Schema.Value,
                record.SchemaVersion,
                record.Payload.ToArray(),
                record.Sequence));
        }

        ulong[] seenLows = new ulong[timerSnapshot.Value.SeenTimerIds.Count];
        for (int index = 0; index < timerSnapshot.Value.SeenTimerIds.Count; index++)
        {
            seenLows[index] = timerSnapshot.Value.SeenTimerIds[index].Value.Low;
        }

        return Result<ContinuationStateDto>.Success(new ContinuationStateDto(
            CompletedTick,
            Counter,
            _stream.Key.OwnerId.High,
            _stream.Key.OwnerId.Low,
            _stream.Key.StreamName,
            _stream.Key.StreamVersion,
            rngState.S0,
            rngState.S1,
            rngState.S2,
            rngState.S3,
            rngState.DrawCount,
            timeState.Value.Id.Value,
            timeState.Value.ElapsedUnits,
            timeState.Value.Remainder,
            timeState.Value.Rate.Numerator,
            timeState.Value.Rate.Denominator,
            timeState.Value.IsPaused,
            (int)timeState.Value.PausePolicy,
            timeState.Value.LastAdvancedTick,
            _nextTimerOrdinal,
            timers.ToArray(),
            seenLows));
    }

    public byte[] EncodeState()
    {
        Result<ContinuationStateDto> captured = CaptureDto();
        if (!captured.IsSuccess)
        {
            throw new InvalidOperationException("Failed to capture continuation DTO: " + captured.Error.Message);
        }

        return _codec.Encode<ContinuationStateDto>(StateSchema, StateSchemaVersion, captured.Value);
    }
}

internal sealed class ContinuationSaveParticipant : ISnapshotParticipant
{
    public const string ParticipantIdValue = "gsr.test.continuation";
    private readonly JsonSnapshotCodec _codec;
    private readonly ContinuationStateDto _dto;

    public ContinuationSaveParticipant(JsonSnapshotCodec codec, ContinuationStateDto dto)
    {
        _codec = codec;
        _dto = dto;
    }

    public string ParticipantId => ParticipantIdValue;

    public int CaptureOrder => 0;

    public IReadOnlyList<SnapshotChunk> Capture(in SnapshotContext context)
    {
        _ = context;
        byte[] payload = _codec.Encode<ContinuationStateDto>(
            ContinuationWorld.StateSchema,
            ContinuationWorld.StateSchemaVersion,
            _dto);
        SnapshotChunk chunk = new(
            new SnapshotChunkId("chunk.continuation.state"),
            ContinuationWorld.StateSchema,
            ContinuationWorld.StateSchemaVersion,
            ParticipantIdValue,
            true,
            new ReadOnlyMemory<byte>(payload),
            SnapshotChecksum.ComputeChunkChecksum(payload));
        return Array.AsReadOnly(new[] { chunk });
    }

    public Result<Unit> RestorePrimary(
        in SnapshotContext context,
        IReadOnlyList<SnapshotChunk> chunks,
        IRestoreIdentityDirectory identities)
    {
        _ = context;
        _ = chunks;
        _ = identities;
        return Result<Unit>.Failure(new GsrError(
            ErrorCode.InvalidState,
            "Save participant cannot restore."));
    }

    public Result<Unit> RestoreReferences(in SnapshotContext context, IRestoreIdentityDirectory identities)
    {
        _ = context;
        _ = identities;
        return Result<Unit>.Failure(new GsrError(
            ErrorCode.InvalidState,
            "Save participant cannot restore."));
    }

    public Result<Unit> ValidateRestored(in SnapshotContext context)
    {
        _ = context;
        return Result<Unit>.Failure(new GsrError(
            ErrorCode.InvalidState,
            "Save participant cannot restore."));
    }
}

internal sealed class ContinuationRestoreSlot
{
    public ContinuationStateDto? Dto { get; set; }
}

internal sealed class ContinuationRestoreParticipant : ISnapshotParticipant
{
    private readonly JsonSnapshotCodec _codec;
    private readonly ContinuationRestoreSlot _slot;

    public ContinuationRestoreParticipant(JsonSnapshotCodec codec, ContinuationRestoreSlot slot)
    {
        _codec = codec;
        _slot = slot;
    }

    public string ParticipantId => ContinuationSaveParticipant.ParticipantIdValue;

    public int CaptureOrder => 0;

    public IReadOnlyList<SnapshotChunk> Capture(in SnapshotContext context)
    {
        _ = context;
        throw new InvalidOperationException("Restore participant is not used for capture.");
    }

    public Result<Unit> RestorePrimary(
        in SnapshotContext context,
        IReadOnlyList<SnapshotChunk> chunks,
        IRestoreIdentityDirectory identities)
    {
        _ = identities;
        if (chunks.Count != 1)
        {
            return Result<Unit>.Failure(new GsrError(
                ErrorCode.ValidationFailed,
                "Continuation snapshot must contain exactly one chunk."));
        }

        SnapshotChunk chunk = chunks[0];
        if (chunk.Schema != ContinuationWorld.StateSchema ||
            chunk.SchemaVersion != ContinuationWorld.StateSchemaVersion ||
            chunk.OwnerModuleId != ParticipantId ||
            !chunk.Required)
        {
            return Result<Unit>.Failure(new GsrError(
                ErrorCode.SchemaMismatch,
                "Continuation snapshot chunk metadata is unsupported."));
        }

        Result<ContinuationStateDto> decoded = _codec.Decode<ContinuationStateDto>(
            ContinuationWorld.StateSchema,
            ContinuationWorld.StateSchemaVersion,
            chunk.Payload);
        if (!decoded.IsSuccess)
        {
            return Result<Unit>.Failure(decoded.Error);
        }

        if (decoded.Value.CompletedTick != context.CompletedTick)
        {
            return Result<Unit>.Failure(new GsrError(
                ErrorCode.CorruptData,
                "Continuation DTO completed tick does not match the snapshot context."));
        }

        _slot.Dto = decoded.Value;
        return Result<Unit>.Success(Unit.Value);
    }

    public Result<Unit> RestoreReferences(in SnapshotContext context, IRestoreIdentityDirectory identities)
    {
        _ = context;
        _ = identities;
        return _slot.Dto is null
            ? Result<Unit>.Failure(new GsrError(
                ErrorCode.InvalidState,
                "Continuation snapshot payload was not restored."))
            : Result<Unit>.Success(Unit.Value);
    }

    public Result<Unit> ValidateRestored(in SnapshotContext context)
    {
        _ = context;
        return _slot.Dto is null
            ? Result<Unit>.Failure(new GsrError(
                ErrorCode.InvalidState,
                "Continuation snapshot payload was not restored."))
            : Result<Unit>.Success(Unit.Value);
    }
}

public sealed class ContinuationCompatibilityTests
{
    [Fact]
    public void SaveLoadContinue_RealPersistenceComponents_MatchesUninterruptedRunAndResave()
    {
        JsonSnapshotCodec codec = ContinuationWorld.CreateCodec();
        ContinuationWorld uninterrupted = ContinuationWorld.Create(codec);
        List<ContinuationObservation> uninterruptedObservations = new();
        for (int tick = 1; tick <= 20; tick++)
        {
            Result<ContinuationObservation> observation = uninterrupted.AdvanceOneTick();
            Assert.True(observation.IsSuccess, observation.Error.Message);
            uninterruptedObservations.Add(observation.Value);
        }

        string root = CreateTempRoot();
        try
        {
            ContinuationWorld split = ContinuationWorld.Create(ContinuationWorld.CreateCodec());
            for (int tick = 1; tick <= 8; tick++)
            {
                Result<ContinuationObservation> observation = split.AdvanceOneTick();
                Assert.True(observation.IsSuccess, observation.Error.Message);
                AssertObservationsEqual(uninterruptedObservations[tick - 1], observation.Value);
            }

            Result<ContinuationStateDto> captured = split.CaptureDto();
            Assert.True(captured.IsSuccess, captured.Error.Message);
            ContinuationStateDto savedDto = captured.Value;
            byte[] savedPayload = codec.Encode<ContinuationStateDto>(
                ContinuationWorld.StateSchema,
                ContinuationWorld.StateSchemaVersion,
                savedDto);
            SnapshotContext context = new(
                ContinuationWorld.ContinuationWorldId,
                8,
                8,
                RuntimeVersion,
                ContentSetHash);
            SnapshotCaptureCoordinator captureCoordinator = new(new AtomicSnapshotStore(root));
            Result<SnapshotManifest> saved = captureCoordinator.CaptureAndWrite(
                new ISnapshotParticipant[] { new ContinuationSaveParticipant(codec, savedDto) },
                context,
                DeterminismProfile,
                new[] { ContinuationWorld.StateSchema });

            Assert.True(saved.IsSuccess, saved.Error.Message);
            AtomicSnapshotStore store = new(root);
            Result<SnapshotManifest> latest = store.ReadLatest(ContinuationWorld.ContinuationWorldId);
            Assert.True(latest.IsSuccess, latest.Error.Message);
            Assert.Equal(saved.Value.AggregateChecksum, latest.Value.AggregateChecksum);
            SnapshotChunk savedChunk = Assert.Single(latest.Value.Chunks);
            Assert.Equal(ContinuationWorld.StateSchema, savedChunk.Schema);
            Assert.Equal(ContinuationWorld.StateSchemaVersion, savedChunk.SchemaVersion);

            ContinuationRestoreSlot slot = new();
            CompatibilityStagingFactory factory = new();
            CompatibilityHostSlot host = new(ActiveWorld(
                ContinuationWorld.ContinuationWorldId,
                epoch: 5,
                completedTick: 8));
            StagingWorldRestoreCoordinator restoreCoordinator = new(
                new ISnapshotParticipant[] { new ContinuationRestoreParticipant(codec, slot) },
                factory,
                new RestoreSchemaMigrationCatalog(
                    new[] { new RestoreSchemaTarget(ContinuationWorld.StateSchema, ContinuationWorld.StateSchemaVersion) }),
                host,
                new StagingRestoreConfiguration(
                    DeterminismProfile: DeterminismProfile,
                    RequiredSchemas: new[] { ContinuationWorld.StateSchema }));
            WorldRestoreReport report = restoreCoordinator.RestoreWithReport(latest.Value, Options());

            Assert.True(report.Succeeded, report.Failure?.Error.Message);
            Assert.Equal(RestorePhase.Activated, report.Phase);
            Assert.NotNull(slot.Dto);
            Assert.Equal(8, slot.Dto!.CompletedTick);
            byte[] restoredPayload = codec.Encode<ContinuationStateDto>(
                ContinuationWorld.StateSchema,
                ContinuationWorld.StateSchemaVersion,
                slot.Dto);
            Assert.Equal(savedPayload, restoredPayload);
            SnapshotCaptureCoordinator resaveCapture = new();
            Result<SnapshotManifest> resaved = resaveCapture.Capture(
                new ISnapshotParticipant[] { new ContinuationSaveParticipant(codec, slot.Dto) },
                context,
                DeterminismProfile,
                new[] { ContinuationWorld.StateSchema });
            Assert.True(resaved.IsSuccess, resaved.Error.Message);
            Assert.Equal(saved.Value.AggregateChecksum, resaved.Value.AggregateChecksum);

            Result<ContinuationWorld> restoredResult = ContinuationWorld.FromSnapshot(
                codec,
                ContinuationWorld.ContinuationWorldId,
                slot.Dto);
            Assert.True(restoredResult.IsSuccess, restoredResult.Error.Message);
            ContinuationWorld restored = restoredResult.Value;
            Assert.Equal(8, restored.CompletedTick);
            Assert.Equal(8, restored.CaptureDto().Value.CompletedTick);
            for (int tick = 9; tick <= 20; tick++)
            {
                Result<ContinuationObservation> continuation = restored.AdvanceOneTick();
                Assert.True(continuation.IsSuccess, continuation.Error.Message);
                AssertObservationsEqual(uninterruptedObservations[tick - 1], continuation.Value);
            }
        }
        finally
        {
            DeleteTempRoot(root);
        }
    }

    private static void AssertObservationsEqual(
        ContinuationObservation expected,
        ContinuationObservation actual)
    {
        Assert.Equal(expected.Tick, actual.Tick);
        Assert.Equal(expected.Counter, actual.Counter);
        Assert.Equal(expected.DrawCount, actual.DrawCount);
        Assert.Equal(expected.ElapsedUnits, actual.ElapsedUnits);
        Assert.Equal(expected.Remainder, actual.Remainder);
        Assert.Equal(expected.DueTimerCount, actual.DueTimerCount);
        Assert.Equal(expected.DueTimerSum, actual.DueTimerSum);
        Assert.Equal(expected.ActiveTimerCount, actual.ActiveTimerCount);
        Assert.Equal(expected.EncodedState, actual.EncodedState);
    }

    private static string CreateTempRoot()
    {
        return Path.Combine(Path.GetTempPath(), "gsr-compat-continuation-" + Guid.NewGuid().ToString("N"));
    }

    private static void DeleteTempRoot(string root)
    {
        if (Directory.Exists(root))
        {
            Directory.Delete(root, recursive: true);
        }
    }
}
