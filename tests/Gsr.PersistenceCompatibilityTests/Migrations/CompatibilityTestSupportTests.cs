using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Results;
using Gsr.Abstractions.Serialization;
using Gsr.Persistence.Contracts;
using Gsr.Persistence.Json;
using Gsr.Persistence.Runtime;
using Gsr.Runtime.Commands;
using Gsr.Runtime.Worlds;

namespace Gsr.PersistenceCompatibilityTests.Migrations;

internal static class CompatibilityTestSupport
{
    public const string RuntimeVersion = "0.1.0";
    public const string ContentSetHash = "sha256:content-set";
    public const string DeterminismProfile = "gsr.local-deterministic.v1";

    public const string WeatherV1Hex = "01020304";
    public const string WeatherV2Hex = "01020304A1";
    public const string WeatherV3Hex = "01020304A1B2";
    public const string WeatherV1Checksum =
        "sha256:9f64a747e1b97f131fabb6b447296c9b6f0201e79fb3c5356e6c77e89b6a806a";
    public const string WeatherV2Checksum =
        "sha256:47b363355fa76ec8a97d5d40d08c78f68591767272d7ace096d7a4e44c3309a7";
    public const string WeatherV3Checksum =
        "sha256:bdf1ad279bb44d651653afd83b8ab09edff1254f98c9014a2f2e6a9fb9cf0ce2";

    public const string EconomyV1Hex = "C0FFEE";
    public const string EconomyV2Hex = "C0FFEE10";
    public const string EconomyV3Hex = "C0FFEE1020";
    public const string EconomyV1Checksum =
        "sha256:c47a10dc272b1221f0380a2ae0f7d7fa830b3e378f2f5309bbf13f61ad211913";
    public const string EconomyV2Checksum =
        "sha256:66ed8e9c38f85d5efa46654d1e9f95c745a1e706b7553e56a998fa9187b7dd67";
    public const string EconomyV3Checksum =
        "sha256:9e8938949653f2e9a50ccc30b93b4d5fafb462543cbde824a56f7031b5b305af";

    public static readonly WorldId World = new(0x1111, 0x2222);
    public static readonly WorldId OtherWorld = new(0x3333, 0x4444);

    public static readonly SchemaId WeatherSchema = new("gsr.test.weather");
    public static readonly SchemaId EconomySchema = new("gsr.test.economy");
    public static readonly SchemaId UnknownSchema = new("gsr.test.unknown");
    public static readonly SchemaId SecondaryUnknownSchema = new("gsr.test.unknown2");
    public static readonly SchemaId DefinitionSchema = new("gsr.definition.rule");
    public static readonly SchemaId OtherDefinitionSchema = new("gsr.definition.effect");

    public static readonly ObjectKindId EntityKind = ObjectKindId.Create("gsr.entity").Value;
    public static readonly ObjectKindId AggregateKind = ObjectKindId.Create("gsr.aggregate").Value;

    public static byte[] Bytes(string hex)
    {
        return Convert.FromHexString(hex);
    }

    public static string HexOf(ReadOnlySpan<byte> bytes)
    {
        return Convert.ToHexString(bytes);
    }

    public static string Checksum(ReadOnlySpan<byte> payload)
    {
        return SnapshotChecksum.ComputeChunkChecksum(payload);
    }

    public static byte[] Append(ReadOnlyMemory<byte> input, byte marker)
    {
        byte[] output = new byte[input.Length + 1];
        input.Span.CopyTo(output);
        output[^1] = marker;
        return output;
    }

    public static ObjectRef Reference(
        ulong id,
        ObjectKindId? kind = null,
        WorldId? world = null)
    {
        return ObjectRef.Create(world ?? World, kind ?? EntityKind, new StableId(1, id)).Value;
    }

    public static SnapshotChunk Chunk(
        SchemaId schema,
        int schemaVersion,
        string ownerModuleId,
        byte[] payload,
        bool required = true,
        string? chunkId = null,
        string? checksum = null)
    {
        return new SnapshotChunk(
            new SnapshotChunkId(chunkId ?? "chunk." + schema.Value),
            schema,
            schemaVersion,
            ownerModuleId,
            required,
            new ReadOnlyMemory<byte>(payload),
            checksum ?? Checksum(payload));
    }

    public static OpaqueRecord Record(
        SchemaId schema,
        int schemaVersion,
        string ownerModuleId,
        ObjectRef? owner,
        bool required,
        byte[] payload,
        string? checksum = null)
    {
        return new OpaqueRecord(
            schema,
            schemaVersion,
            ownerModuleId,
            owner,
            required,
            new ReadOnlyMemory<byte>(payload),
            checksum ?? Checksum(payload));
    }

    public static SnapshotHeader Header(
        WorldId? world = null,
        long completedTick = 42,
        long snapshotGeneration = 7,
        string runtimeVersion = RuntimeVersion,
        string contentSetHash = ContentSetHash,
        string determinismProfile = DeterminismProfile)
    {
        return new SnapshotHeader(
            SnapshotFormat.CurrentFormatVersion,
            world ?? World,
            completedTick,
            snapshotGeneration,
            runtimeVersion,
            contentSetHash,
            determinismProfile);
    }

    public static SnapshotManifest Manifest(params SnapshotChunk[] chunks)
    {
        SnapshotHeader header = Header();
        SnapshotChunk[] sorted = chunks.ToArray();
        Array.Sort(sorted, CompareChunks);
        string aggregateChecksum = SnapshotChecksum.ComputeAggregateChecksum(header, sorted);
        return new SnapshotManifest(header, Array.AsReadOnly(sorted), aggregateChecksum);
    }

    public static RestoreOptions Options(
        bool preserveUnknownOptionalChunks = true,
        bool requireDeterminismProfileMatch = false)
    {
        return new RestoreOptions(
            preserveUnknownOptionalChunks,
            RuntimeVersion,
            ContentSetHash,
            requireDeterminismProfileMatch);
    }

    public static CompatibilityWorld ActiveWorld(WorldId? world = null, ulong epoch = 5, long completedTick = 10)
    {
        CompatibilityWorld worldInstance = new(world ?? World, epoch, completedTick);
        Result<Unit> configure = worldInstance.Configure();
        if (!configure.IsSuccess)
        {
            throw new InvalidOperationException("Failed to configure test world.");
        }

        Result<Unit> initialize = worldInstance.Initialize();
        if (!initialize.IsSuccess)
        {
            throw new InvalidOperationException("Failed to initialize test world.");
        }

        return worldInstance;
    }

    private static int CompareChunks(SnapshotChunk left, SnapshotChunk right)
    {
        int schemaComparison = string.CompareOrdinal(left.Schema.Value, right.Schema.Value);
        if (schemaComparison != 0)
        {
            return schemaComparison;
        }

        int ownerComparison = string.CompareOrdinal(left.OwnerModuleId, right.OwnerModuleId);
        if (ownerComparison != 0)
        {
            return ownerComparison;
        }

        return string.CompareOrdinal(left.ChunkId.Value, right.ChunkId.Value);
    }
}

internal sealed class DelegateMigrationStep : IMigrationStep
{
    private readonly Func<ReadOnlyMemory<byte>, Result<ReadOnlyMemory<byte>>> _handler;

    public DelegateMigrationStep(
        SchemaId schema,
        int fromVersion,
        int toVersion,
        Func<ReadOnlyMemory<byte>, Result<ReadOnlyMemory<byte>>> handler)
    {
        Schema = schema;
        FromVersion = fromVersion;
        ToVersion = toVersion;
        _handler = handler;
    }

    public SchemaId Schema { get; }

    public int FromVersion { get; }

    public int ToVersion { get; }

    public int Calls { get; private set; }

    public List<byte[]> Inputs { get; } = new();

    public Result<ReadOnlyMemory<byte>> Migrate(ReadOnlyMemory<byte> input)
    {
        Calls++;
        Inputs.Add(input.ToArray());
        return _handler(input);
    }
}

internal sealed class AppendMarkerStep : IMigrationStep
{
    private readonly byte _marker;

    public AppendMarkerStep(SchemaId schema, int fromVersion, int toVersion, byte marker)
    {
        Schema = schema;
        FromVersion = fromVersion;
        ToVersion = toVersion;
        _marker = marker;
    }

    public SchemaId Schema { get; }

    public int FromVersion { get; }

    public int ToVersion { get; }

    public int Calls { get; private set; }

    public Result<ReadOnlyMemory<byte>> Migrate(ReadOnlyMemory<byte> input)
    {
        Calls++;
        byte[] output = new byte[input.Length + 1];
        input.Span.CopyTo(output);
        output[^1] = _marker;
        return Result<ReadOnlyMemory<byte>>.Success(new ReadOnlyMemory<byte>(output));
    }
}

internal sealed class MutableMetadataStep : IMigrationStep
{
    private SchemaId _schema;
    private int _fromVersion;
    private int _toVersion;

    public MutableMetadataStep(
        SchemaId schema,
        int fromVersion,
        int toVersion,
        Func<ReadOnlyMemory<byte>, Result<ReadOnlyMemory<byte>>>? handler = null)
    {
        _schema = schema;
        _fromVersion = fromVersion;
        _toVersion = toVersion;
        Handler = handler;
    }

    public SchemaId Schema
    {
        get
        {
            ThrowIfRequested();
            return _schema;
        }
        set => _schema = value;
    }

    public int FromVersion
    {
        get
        {
            ThrowIfRequested();
            return _fromVersion;
        }
        set => _fromVersion = value;
    }

    public int ToVersion
    {
        get
        {
            ThrowIfRequested();
            return _toVersion;
        }
        set => _toVersion = value;
    }

    public bool ThrowMetadata { get; set; }

    public int Calls { get; private set; }

    public List<byte[]> Inputs { get; } = new();

    public Func<ReadOnlyMemory<byte>, Result<ReadOnlyMemory<byte>>>? Handler { get; set; }

    public Result<ReadOnlyMemory<byte>> Migrate(ReadOnlyMemory<byte> input)
    {
        Calls++;
        Inputs.Add(input.ToArray());
        return Handler is null
            ? Result<ReadOnlyMemory<byte>>.Success(new ReadOnlyMemory<byte>(input.ToArray()))
            : Handler(input);
    }

    private void ThrowIfRequested()
    {
        if (ThrowMetadata)
        {
            throw new InvalidOperationException("metadata unavailable");
        }
    }
}

internal sealed class CompatibilityWorld : ISimulationWorld
{
    public CompatibilityWorld(WorldId id, ulong epoch, long completedTick = 0)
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

    public bool Disposed { get; private set; }

    public int ConfigureCalls { get; private set; }

    public int InitializeCalls { get; private set; }

    public int DisposeCalls { get; private set; }

    public Result<Unit> Configure()
    {
        ConfigureCalls++;
        if (State != WorldState.Created)
        {
            return Result<Unit>.Failure(new GsrError(
                ErrorCode.InvalidState,
                "World can only be configured from Created."));
        }

        State = WorldState.Configured;
        return Result<Unit>.Success(Unit.Value);
    }

    public Result<Unit> Initialize()
    {
        InitializeCalls++;
        if (State != WorldState.Configured)
        {
            return Result<Unit>.Failure(new GsrError(
                ErrorCode.InvalidState,
                "World can only be initialized from Configured."));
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
                "World can only be paused from Active."));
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
                "World can only be resumed from Paused."));
        }

        State = WorldState.Active;
        return Result<Unit>.Success(Unit.Value);
    }

    public TickResult AdvanceOneTick()
    {
        long attemptedTick = CompletedTick + 1;
        if (State != WorldState.Active)
        {
            return new TickResult(
                Id,
                attemptedTick,
                CompletedTick,
                TickStatus.Rejected,
                TickPhase.Idle,
                Array.Empty<CommandResult>(),
                new[]
                {
                    new GsrError(
                        ErrorCode.InvalidState,
                        "World is not Active and cannot advance a Tick."),
                });
        }

        CompletedTick = attemptedTick;
        return new TickResult(
            Id,
            attemptedTick,
            attemptedTick,
            TickStatus.Completed,
            TickPhase.SnapshotBarrier,
            Array.Empty<CommandResult>(),
            Array.Empty<GsrError>());
    }

    public Result<Unit> BeginStop()
    {
        if (Disposed)
        {
            return Result<Unit>.Success(Unit.Value);
        }

        State = WorldState.Stopping;
        return Result<Unit>.Success(Unit.Value);
    }

    public void Dispose()
    {
        DisposeCalls++;
        if (Disposed)
        {
            return;
        }

        Disposed = true;
        State = WorldState.Disposed;
    }
}

internal sealed class CompatibilityStagingFactory : IStagingWorldFactory
{
    public int CreateCalls { get; private set; }

    public List<CompatibilityWorld> CreatedWorlds { get; } = new();

    public Result<ISimulationWorld> CreateStaging(in StagingWorldRequest request)
    {
        CreateCalls++;
        CompatibilityWorld world = new(request.WorldId, request.WorldEpoch, request.Header.CompletedTick);
        CreatedWorlds.Add(world);
        return Result<ISimulationWorld>.Success(world);
    }
}

internal sealed class CompatibilityHostSlot : IRestoreHostSlot
{
    public CompatibilityHostSlot(ISimulationWorld? currentWorld = null)
    {
        CurrentWorld = currentWorld;
    }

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

internal sealed class CompatibilityParticipant : ISnapshotParticipant
{
    public CompatibilityParticipant(string participantId, int captureOrder)
    {
        ParticipantId = participantId;
        CaptureOrder = captureOrder;
    }

    public string ParticipantId { get; }

    public int CaptureOrder { get; }

    public List<IReadOnlyList<SnapshotChunk>> PrimaryChunks { get; } = new();

    public IReadOnlyList<SnapshotChunk> Capture(in SnapshotContext context)
    {
        return Array.Empty<SnapshotChunk>();
    }

    public Result<Unit> RestorePrimary(
        in SnapshotContext context,
        IReadOnlyList<SnapshotChunk> chunks,
        IRestoreIdentityDirectory identities)
    {
        PrimaryChunks.Add(chunks);
        return Result<Unit>.Success(Unit.Value);
    }

    public Result<Unit> RestoreReferences(in SnapshotContext context, IRestoreIdentityDirectory identities)
    {
        return Result<Unit>.Success(Unit.Value);
    }

    public Result<Unit> ValidateRestored(in SnapshotContext context)
    {
        return Result<Unit>.Success(Unit.Value);
    }
}
