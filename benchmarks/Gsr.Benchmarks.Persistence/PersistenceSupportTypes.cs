using System.Buffers.Binary;
using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Results;
using Gsr.Abstractions.Serialization;
using Gsr.Persistence.Contracts;
using Gsr.Persistence.Json;
using Gsr.Persistence.Runtime;
using Gsr.Runtime.Commands;
using Gsr.Runtime.Worlds;

namespace Gsr.Benchmarks.Persistence;

internal sealed class BenchStagingWorld : ISimulationWorld
{
    public BenchStagingWorld(WorldId id, ulong epoch, long completedTick)
    {
        Id = id;
        Epoch = epoch;
        CompletedTick = completedTick;
        State = WorldState.Created;
    }

    public WorldId Id { get; }

    public ulong Epoch { get; }

    public WorldState State { get; private set; }

    public long CompletedTick { get; private set; }

    public Result<Unit> Configure()
    {
        if (State != WorldState.Created)
        {
            return Result<Unit>.Failure(new GsrError(
                ErrorCode.InvalidState,
                "Benchmark staging world can only be configured from Created."));
        }

        State = WorldState.Configured;
        return Result<Unit>.Success(Unit.Value);
    }

    public Result<Unit> Initialize()
    {
        if (State != WorldState.Configured)
        {
            return Result<Unit>.Failure(new GsrError(
                ErrorCode.InvalidState,
                "Benchmark staging world can only be initialized from Configured."));
        }

        State = WorldState.Active;
        return Result<Unit>.Success(Unit.Value);
    }

    public Result<Unit> Pause()
    {
        if (State != WorldState.Active)
        {
            return Result<Unit>.Failure(new GsrError(
                ErrorCode.InvalidState,
                "Benchmark staging world can only be paused from Active."));
        }

        State = WorldState.Paused;
        return Result<Unit>.Success(Unit.Value);
    }

    public Result<Unit> Resume()
    {
        if (State != WorldState.Paused)
        {
            return Result<Unit>.Failure(new GsrError(
                ErrorCode.InvalidState,
                "Benchmark staging world can only be resumed from Paused."));
        }

        State = WorldState.Active;
        return Result<Unit>.Success(Unit.Value);
    }

    public TickResult AdvanceOneTick()
    {
        if (State != WorldState.Active)
        {
            return new TickResult(
                Id,
                CompletedTick + 1,
                CompletedTick,
                TickStatus.Rejected,
                TickPhase.Idle,
                Array.Empty<CommandResult>(),
                [new GsrError(ErrorCode.InvalidState, "Benchmark staging world is not Active.")]);
        }

        CompletedTick++;
        return new TickResult(
            Id,
            CompletedTick,
            CompletedTick,
            TickStatus.Completed,
            TickPhase.SnapshotBarrier,
            Array.Empty<CommandResult>(),
            Array.Empty<GsrError>());
    }

    public Result<Unit> BeginStop()
    {
        if (State is WorldState.Active or WorldState.Paused or WorldState.Configured or WorldState.Created)
        {
            State = WorldState.Stopping;
        }

        return Result<Unit>.Success(Unit.Value);
    }

    public void Dispose()
    {
        State = WorldState.Disposed;
    }
}

internal sealed class BenchStagingWorldFactory : IStagingWorldFactory
{
    public int CreateCalls { get; private set; }

    public BenchStagingWorld? LastCreatedWorld { get; private set; }

    public Result<ISimulationWorld> CreateStaging(in StagingWorldRequest request)
    {
        CreateCalls++;
        BenchStagingWorld world = new(request.WorldId, request.WorldEpoch, request.Header.CompletedTick);
        LastCreatedWorld = world;
        return Result<ISimulationWorld>.Success(world);
    }
}

internal sealed class BenchHostSlot : IRestoreHostSlot
{
    public ISimulationWorld? CurrentWorld { get; private set; }

    public int SwapCalls { get; private set; }

    public Result<WorldSwapResult> ActivateAndSwap(WorldSwapRequest request)
    {
        SwapCalls++;
        if (request.StagingWorld is null)
        {
            return Result<WorldSwapResult>.Failure(new GsrError(
                ErrorCode.InvalidArgument,
                "Staging world is null."));
        }

        if (!ReferenceEquals(CurrentWorld, request.ExpectedCurrentWorld))
        {
            return Result<WorldSwapResult>.Failure(new GsrError(
                ErrorCode.ConcurrencyConflict,
                "Active world slot changed before swap."));
        }

        ISimulationWorld? previous = CurrentWorld;
        CurrentWorld = request.StagingWorld;
        return Result<WorldSwapResult>.Success(new WorldSwapResult(previous, request.StagingWorld));
    }
}

internal sealed class BenchSnapshotParticipant : ISnapshotParticipant
{
    public const string ParticipantIdValue = "gsr.bench.persist";

    private readonly JsonSnapshotCodec _codec;
    private readonly SchemaId _dtoSchema;
    private readonly SchemaId _chunkSchema;
    private readonly int _expectedEntityCount;
    private byte[] _encodedPayload = [];

    public BenchSnapshotParticipant(
        JsonSnapshotCodec codec,
        SchemaId dtoSchema,
        SchemaId chunkSchema,
        int expectedEntityCount)
    {
        _codec = codec;
        _dtoSchema = dtoSchema;
        _chunkSchema = chunkSchema;
        _expectedEntityCount = expectedEntityCount;
    }

    public string ParticipantId => ParticipantIdValue;

    public int CaptureOrder => 0;

    public BenchSnapshotDto? RestoredDto { get; private set; }

    public void SetEncodedPayload(byte[] payload)
    {
        _encodedPayload = payload;
    }

    public IReadOnlyList<SnapshotChunk> Capture(in SnapshotContext context)
    {
        byte[] payload = _encodedPayload;
        string checksum = SnapshotChecksum.ComputeChunkChecksum(payload);
        SnapshotChunk chunk = new(
            new SnapshotChunkId("bench.entities"),
            _chunkSchema,
            1,
            ParticipantIdValue,
            Required: true,
            new ReadOnlyMemory<byte>(payload),
            checksum);
        return [chunk];
    }

    public Result<Unit> RestorePrimary(
        in SnapshotContext context,
        IReadOnlyList<SnapshotChunk> chunks,
        IRestoreIdentityDirectory identities)
    {
        if (chunks.Count != 1)
        {
            return Result<Unit>.Failure(new GsrError(
                ErrorCode.ValidationFailed,
                "Benchmark participant expects exactly one snapshot chunk.",
                "ChunkCount=" + chunks.Count));
        }

        SnapshotChunk chunk = chunks[0];
        if (chunk.Schema != _chunkSchema || chunk.SchemaVersion != 1)
        {
            return Result<Unit>.Failure(new GsrError(
                ErrorCode.SchemaMismatch,
                "Benchmark participant chunk schema/version mismatch."));
        }

        Result<BenchSnapshotDto> decoded = _codec.Decode<BenchSnapshotDto>(_dtoSchema, 1, chunk.Payload);
        if (!decoded.IsSuccess)
        {
            return Result<Unit>.Failure(decoded.Error);
        }

        if (decoded.Value.FormatVersion != 1 ||
            decoded.Value.CompletedTick != context.CompletedTick ||
            decoded.Value.Entities.Length != _expectedEntityCount)
        {
            return Result<Unit>.Failure(new GsrError(
                ErrorCode.CorruptData,
                "Restored benchmark DTO does not match snapshot context or expected entity count."));
        }

        RestoredDto = decoded.Value;
        return Result<Unit>.Success(Unit.Value);
    }

    public Result<Unit> RestoreReferences(in SnapshotContext context, IRestoreIdentityDirectory identities)
    {
        if (RestoredDto is null)
        {
            return Result<Unit>.Failure(new GsrError(
                ErrorCode.InvalidState,
                "Benchmark participant has no restored DTO for reference phase."));
        }

        return Result<Unit>.Success(Unit.Value);
    }

    public Result<Unit> ValidateRestored(in SnapshotContext context)
    {
        if (RestoredDto is null ||
            RestoredDto.Entities.Length != _expectedEntityCount ||
            RestoredDto.CompletedTick != context.CompletedTick)
        {
            return Result<Unit>.Failure(new GsrError(
                ErrorCode.CorruptData,
                "Benchmark participant restored DTO failed validation."));
        }

        if (_expectedEntityCount > 0)
        {
            BenchEntityStateDto first = RestoredDto.Entities[0];
            BenchEntityStateDto last = RestoredDto.Entities[^1];
            if (first.Id != 1 || last.Id != _expectedEntityCount)
            {
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.CorruptData,
                    "Restored benchmark DTO entity identity range is invalid."));
            }
        }

        return Result<Unit>.Success(Unit.Value);
    }
}

internal sealed class BenchMigrationStep : IMigrationStep
{
    public static SchemaId MigrationSchema { get; } = new("gsr.bench.persist.migration.probe");

    public SchemaId Schema => MigrationSchema;

    public int FromVersion => 1;

    public int ToVersion => 2;

    public Result<ReadOnlyMemory<byte>> Migrate(ReadOnlyMemory<byte> input)
    {
        if (input.Length != sizeof(int))
        {
            return Result<ReadOnlyMemory<byte>>.Failure(new GsrError(
                ErrorCode.ValidationFailed,
                "Benchmark migration probe payload must contain one Int32 value."));
        }

        int value = BinaryPrimitives.ReadInt32LittleEndian(input.Span);
        byte[] output = new byte[sizeof(int)];
        BinaryPrimitives.WriteInt32LittleEndian(output, checked(value + 1));
        return Result<ReadOnlyMemory<byte>>.Success(new ReadOnlyMemory<byte>(output));
    }
}
