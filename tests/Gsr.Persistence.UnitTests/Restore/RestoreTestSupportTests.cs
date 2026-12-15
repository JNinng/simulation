using System.Buffers.Binary;
using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Results;
using Gsr.Abstractions.Serialization;
using Gsr.Persistence.Contracts;
using Gsr.Persistence.Json;
using Gsr.Persistence.Runtime;
using Gsr.Runtime.Commands;
using Gsr.Runtime.Worlds;
using Xunit;

namespace Gsr.Persistence.UnitTests.Restore;

internal sealed record ContinuationModel(long Value, ulong Draws)
{
    public ContinuationModel Advance()
    {
        return new ContinuationModel(unchecked(Value * 31 + 7), Draws + 1);
    }
}

internal sealed class RecordingRestoreParticipant : ISnapshotParticipant
{
    private readonly List<string>? _operations;

    public RecordingRestoreParticipant(string participantId, int captureOrder, List<string>? operations = null)
    {
        ParticipantId = participantId;
        CaptureOrder = captureOrder;
        _operations = operations;
    }

    public string ParticipantId { get; }

    public int CaptureOrder { get; }

    public int CaptureCalls { get; private set; }

    public int RestorePrimaryCalls { get; private set; }

    public int RestoreReferencesCalls { get; private set; }

    public int ValidateRestoredCalls { get; private set; }

    public List<IReadOnlyList<SnapshotChunk>> PrimaryChunks { get; } = new();

    public List<IRestoreIdentityDirectory> PrimaryIdentities { get; } = new();

    public List<IRestoreIdentityDirectory> ReferenceIdentities { get; } = new();

    public List<SnapshotContext> Contexts { get; } = new();

    public Func<SnapshotContext, IReadOnlyList<SnapshotChunk>>? CaptureHandler { get; set; }

    public Func<SnapshotContext, IReadOnlyList<SnapshotChunk>, IRestoreIdentityDirectory, Result<Unit>>?
        RestorePrimaryHandler
    { get; set; }

    public Func<SnapshotContext, IRestoreIdentityDirectory, Result<Unit>>? RestoreReferencesHandler { get; set; }

    public Func<SnapshotContext, Result<Unit>>? ValidateRestoredHandler { get; set; }

    public IReadOnlyList<SnapshotChunk> Capture(in SnapshotContext context)
    {
        CaptureCalls++;
        _operations?.Add(ParticipantId + ".capture");
        return CaptureHandler is null ? Array.Empty<SnapshotChunk>() : CaptureHandler(context);
    }

    public Result<Unit> RestorePrimary(
        in SnapshotContext context,
        IReadOnlyList<SnapshotChunk> chunks,
        IRestoreIdentityDirectory identities)
    {
        RestorePrimaryCalls++;
        _operations?.Add(ParticipantId + ".primary");
        PrimaryChunks.Add(chunks);
        PrimaryIdentities.Add(identities);
        Contexts.Add(context);
        return RestorePrimaryHandler is null
            ? Result<Unit>.Success(Unit.Value)
            : RestorePrimaryHandler(context, chunks, identities);
    }

    public Result<Unit> RestoreReferences(in SnapshotContext context, IRestoreIdentityDirectory identities)
    {
        RestoreReferencesCalls++;
        _operations?.Add(ParticipantId + ".references");
        ReferenceIdentities.Add(identities);
        Contexts.Add(context);
        return RestoreReferencesHandler is null
            ? Result<Unit>.Success(Unit.Value)
            : RestoreReferencesHandler(context, identities);
    }

    public Result<Unit> ValidateRestored(in SnapshotContext context)
    {
        ValidateRestoredCalls++;
        _operations?.Add(ParticipantId + ".validate");
        Contexts.Add(context);
        return ValidateRestoredHandler is null
            ? Result<Unit>.Success(Unit.Value)
            : ValidateRestoredHandler(context);
    }
}

internal sealed class FakeRestoreWorld : ISimulationWorld
{
    private readonly List<string>? _operations;
    private readonly string _name;

    public FakeRestoreWorld(
        WorldId id,
        ulong epoch,
        long completedTick = 0,
        List<string>? operations = null,
        string name = "world")
    {
        Id = id;
        Epoch = epoch;
        CompletedTick = completedTick;
        State = WorldState.Created;
        _operations = operations;
        _name = name;
    }

    public WorldId Id { get; }

    public ulong Epoch { get; }

    public WorldState State { get; private set; }

    public long CompletedTick { get; set; }

    public ContinuationModel? Model { get; set; }

    public bool Disposed { get; private set; }

    public int ConfigureCalls { get; private set; }

    public int InitializeCalls { get; private set; }

    public int DisposeCalls { get; private set; }

    public GsrError? ConfigureFailure { get; set; }

    public GsrError? InitializeFailure { get; set; }

    public Exception? DisposeException { get; set; }

    public Result<Unit> Configure()
    {
        ConfigureCalls++;
        Log("configure");
        if (State != WorldState.Created)
        {
            return Result<Unit>.Failure(new GsrError(
                ErrorCode.InvalidState,
                "Fake world can only be configured from Created."));
        }

        if (ConfigureFailure is GsrError failure)
        {
            return Result<Unit>.Failure(failure);
        }

        State = WorldState.Configured;
        return Result<Unit>.Success(Unit.Value);
    }

    public Result<Unit> Initialize()
    {
        InitializeCalls++;
        Log("initialize");
        if (State != WorldState.Configured)
        {
            return Result<Unit>.Failure(new GsrError(
                ErrorCode.InvalidState,
                "Fake world can only be initialized from Configured."));
        }

        if (InitializeFailure is GsrError failure)
        {
            return Result<Unit>.Failure(failure);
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
                "Fake world can only be paused from Active."));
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
                "Fake world can only be resumed from Paused."));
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
                        "Fake world is not Active and cannot advance a Tick.",
                        "State=" + State.ToString() + "."),
                });
        }

        Model = Model?.Advance();
        CompletedTick = attemptedTick;
        Log("tick");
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
        Log("beginstop");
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
        Log("dispose");
        if (Disposed)
        {
            return;
        }

        if (DisposeException is Exception exception)
        {
            throw exception;
        }

        Disposed = true;
        State = WorldState.Disposed;
    }

    private void Log(string operation)
    {
        _operations?.Add(_name + "." + operation);
    }
}

internal sealed class FakeStagingWorldFactory : IStagingWorldFactory
{
    private readonly List<string>? _operations;
    private readonly string _worldName;

    public FakeStagingWorldFactory(List<string>? operations = null, string worldName = "staging")
    {
        _operations = operations;
        _worldName = worldName;
    }

    public int CreateCalls { get; private set; }

    public List<StagingWorldRequest> Requests { get; } = new();

    public GsrError? Failure { get; set; }

    public Exception? ExceptionToThrow { get; set; }

    public Func<StagingWorldRequest, Result<ISimulationWorld>>? Handler { get; set; }

    public FakeRestoreWorld? LastCreatedWorld { get; private set; }

    public List<FakeRestoreWorld> CreatedWorlds { get; } = new();

    public Result<ISimulationWorld> CreateStaging(in StagingWorldRequest request)
    {
        CreateCalls++;
        Requests.Add(request);
        if (ExceptionToThrow is Exception exception)
        {
            throw exception;
        }

        if (Failure is GsrError failure)
        {
            return Result<ISimulationWorld>.Failure(failure);
        }

        if (Handler is not null)
        {
            return Handler(request);
        }

        FakeRestoreWorld world = new(
            request.WorldId,
            request.WorldEpoch,
            request.Header.CompletedTick,
            _operations,
            _worldName);
        LastCreatedWorld = world;
        CreatedWorlds.Add(world);
        return Result<ISimulationWorld>.Success(world);
    }
}

internal sealed class FakeRestoreHostSlot : IRestoreHostSlot
{
    public FakeRestoreHostSlot(ISimulationWorld? initialWorld = null)
    {
        Current = initialWorld;
    }

    public ISimulationWorld? Current { get; set; }

    public ISimulationWorld? CurrentWorld => Current;

    public int SwapCalls { get; private set; }

    public List<WorldSwapRequest> SwapRequests { get; } = new();

    public GsrError? SwapFailure { get; set; }

    public Exception? ExceptionToThrow { get; set; }

    public Func<WorldSwapRequest, Result<WorldSwapResult>>? Handler { get; set; }

    public bool ExpectedWorldWasDisposedAtSwap { get; private set; }

    public Result<WorldSwapResult> ActivateAndSwap(WorldSwapRequest request)
    {
        SwapCalls++;
        SwapRequests.Add(request);
        if (ExceptionToThrow is Exception exception)
        {
            throw exception;
        }

        if (SwapFailure is GsrError failure)
        {
            return Result<WorldSwapResult>.Failure(failure);
        }

        if (Handler is not null)
        {
            return Handler(request);
        }

        if (request.StagingWorld is null)
        {
            return Result<WorldSwapResult>.Failure(new GsrError(
                ErrorCode.InvalidArgument,
                "Staging world is null."));
        }

        if (!ReferenceEquals(Current, request.ExpectedCurrentWorld))
        {
            return Result<WorldSwapResult>.Failure(new GsrError(
                ErrorCode.ConcurrencyConflict,
                "Active world slot changed before swap."));
        }

        ExpectedWorldWasDisposedAtSwap = request.ExpectedCurrentWorld is FakeRestoreWorld fakeWorld &&
            fakeWorld.Disposed;
        ISimulationWorld? previous = Current;
        Current = request.StagingWorld;
        return Result<WorldSwapResult>.Success(new WorldSwapResult(previous, request.StagingWorld));
    }
}

internal sealed class DelegateRestoreHook : IRestoreHook
{
    private readonly List<string>? _operations;

    public DelegateRestoreHook(
        string hookId,
        RestoreHookStage stage,
        int order = 0,
        List<string>? operations = null,
        Func<RestoreHookContext, Result<Unit>>? handler = null)
    {
        HookId = hookId;
        Stage = stage;
        Order = order;
        _operations = operations;
        Handler = handler;
    }

    public string HookId { get; }

    public int Order { get; }

    public RestoreHookStage Stage { get; }

    public Func<RestoreHookContext, Result<Unit>>? Handler { get; set; }

    public int Calls { get; private set; }

    public List<RestoreHookContext> Contexts { get; } = new();

    public Result<Unit> Execute(in RestoreHookContext context)
    {
        Calls++;
        _operations?.Add(HookId);
        Contexts.Add(context);
        return Handler is null
            ? Result<Unit>.Success(Unit.Value)
            : Handler(context);
    }
}

internal sealed class DelegateIntegrityValidator : IRestoreIntegrityValidator
{
    public Func<RestoreHookContext, Result<RestoreIntegrityReport>>? Handler { get; set; }

    public int Calls { get; private set; }

    public List<RestoreHookContext> Contexts { get; } = new();

    public Result<RestoreIntegrityReport> Validate(in RestoreHookContext context)
    {
        Calls++;
        Contexts.Add(context);
        return Handler is null
            ? Result<RestoreIntegrityReport>.Success(new RestoreIntegrityReport(
                Array.Empty<RestoreMissingReference>(),
                Array.Empty<RestoreOrphanFinding>()))
            : Handler(context);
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

internal sealed class DelegateMigrationCatalog : IRestoreMigrationCatalog
{
    public Func<SchemaId, Result<int>>? TargetResolver { get; set; }

    public Func<SchemaId, int, Result<IMigrationStep>>? StepResolver { get; set; }

    public Result<int> ResolveTargetVersion(SchemaId schema)
    {
        if (TargetResolver is null)
        {
            return Result<int>.Failure(new GsrError(
                ErrorCode.NotFound,
                "No target resolver configured."));
        }

        return TargetResolver(schema);
    }

    public Result<IMigrationStep> ResolveStep(SchemaId schema, int fromVersion)
    {
        if (StepResolver is null)
        {
            return Result<IMigrationStep>.Failure(new GsrError(
                ErrorCode.MigrationMissing,
                "No migration step resolver configured."));
        }

        return StepResolver(schema, fromVersion);
    }
}

internal static class RestoreTestSupport
{
    public const string RuntimeVersion = "0.1.0";
    public const string ContentSetHash = "sha256:content-set";
    public const string DeterminismProfile = "gsr.local-deterministic.v1";

    public static readonly WorldId World = new(0x5151, 0x6262);
    public static readonly WorldId OtherWorld = new(0x7373, 0x8484);

    public static readonly SchemaId StateSchema = new("gsr.test.state");
    public static readonly SchemaId SecondarySchema = new("gsr.test.secondary");
    public static readonly SchemaId UnknownSchema = new("gsr.test.unknown");

    public static readonly ObjectKindId EntityKind = ObjectKindId.Create("gsr.entity").Value;
    public static readonly ObjectKindId AggregateKind = ObjectKindId.Create("gsr.aggregate").Value;

    public static SnapshotContext Context(
        WorldId? world = null,
        long tick = 42,
        long generation = 7,
        string runtimeVersion = RuntimeVersion,
        string contentSetHash = ContentSetHash)
    {
        return new SnapshotContext(world ?? World, tick, generation, runtimeVersion, contentSetHash);
    }

    public static SnapshotHeader Header(
        WorldId? world = null,
        long tick = 42,
        long generation = 7,
        string runtimeVersion = RuntimeVersion,
        string contentSetHash = ContentSetHash,
        string determinismProfile = DeterminismProfile,
        int formatVersion = SnapshotFormat.CurrentFormatVersion)
    {
        return new SnapshotHeader(
            formatVersion,
            world ?? World,
            tick,
            generation,
            runtimeVersion,
            contentSetHash,
            determinismProfile);
    }

    public static SnapshotChunk Chunk(
        string ownerModuleId,
        string chunkId,
        string schema,
        int schemaVersion,
        byte[] payload,
        bool required = true,
        string? checksum = null)
    {
        return new SnapshotChunk(
            new SnapshotChunkId(chunkId),
            new SchemaId(schema),
            schemaVersion,
            ownerModuleId,
            required,
            new ReadOnlyMemory<byte>(payload),
            checksum ?? SnapshotChecksum.ComputeChunkChecksum(payload));
    }

    public static SnapshotManifest Manifest(params SnapshotChunk[] chunks)
    {
        return Manifest(Header(), chunks);
    }

    public static SnapshotManifest Manifest(SnapshotHeader header, params SnapshotChunk[] chunks)
    {
        SnapshotChunk[] sorted = chunks
            .OrderBy(chunk => chunk.Schema.Value, StringComparer.Ordinal)
            .ThenBy(chunk => chunk.OwnerModuleId, StringComparer.Ordinal)
            .ThenBy(chunk => chunk.ChunkId.Value, StringComparer.Ordinal)
            .ToArray();
        string aggregate = SnapshotChecksum.ComputeAggregateChecksum(header, sorted);
        return new SnapshotManifest(header, Array.AsReadOnly(sorted), aggregate);
    }

    public static RestoreOptions Options(
        bool preserveUnknownOptionalChunks = true,
        string? expectedRuntimeVersion = null,
        string? expectedContentSetHash = null,
        bool requireDeterminismProfileMatch = false)
    {
        return new RestoreOptions(
            preserveUnknownOptionalChunks,
            expectedRuntimeVersion ?? RuntimeVersion,
            expectedContentSetHash ?? ContentSetHash,
            requireDeterminismProfileMatch);
    }

    public static StagingRestoreConfiguration Configuration(
        string? determinismProfile = DeterminismProfile,
        IReadOnlyList<SchemaId>? requiredSchemas = null,
        IReadOnlyList<IRestoreHook>? hooks = null,
        IRestoreIntegrityValidator? integrityValidator = null)
    {
        return new StagingRestoreConfiguration(
            determinismProfile,
            requiredSchemas,
            hooks,
            integrityValidator);
    }

    public static RestoreSchemaMigrationCatalog Catalog(params SchemaId[] schemas)
    {
        return new RestoreSchemaMigrationCatalog(
            schemas.Select(schema => new RestoreSchemaTarget(schema, 1)).ToArray());
    }

    public static ObjectRef Reference(ulong id, ObjectKindId? kind = null, WorldId? world = null)
    {
        return ObjectRef.Create(world ?? World, kind ?? EntityKind, new StableId(1, id)).Value;
    }

    public static RestoreLocator Locator(ulong ownerRecordId, ObjectKindId? kind = null, string store = "gsr.store")
    {
        return new RestoreLocator(kind ?? EntityKind, new RestoreStoreId(store), new StableId(2, ownerRecordId));
    }

    public static FakeRestoreWorld ActiveWorld(
        WorldId? world = null,
        ulong epoch = 5,
        long completedTick = 10,
        ContinuationModel? model = null,
        List<string>? operations = null,
        string name = "old")
    {
        FakeRestoreWorld created = new(world ?? World, epoch, completedTick, operations, name)
        {
            Model = model,
        };
        Result<Unit> configure = created.Configure();
        if (!configure.IsSuccess)
        {
            throw new InvalidOperationException("Failed to configure active test world.");
        }

        Result<Unit> initialize = created.Initialize();
        if (!initialize.IsSuccess)
        {
            throw new InvalidOperationException("Failed to initialize active test world.");
        }

        return created;
    }

    public static void AssertActiveWorldUnchanged(
        FakeRestoreWorld oldWorld,
        FakeRestoreHostSlot host,
        WorldState expectedState,
        long expectedCompletedTick,
        ContinuationModel? expectedModel)
    {
        Assert.False(oldWorld.Disposed);
        Assert.Equal(0, oldWorld.DisposeCalls);
        Assert.Equal(expectedState, oldWorld.State);
        Assert.Equal(expectedCompletedTick, oldWorld.CompletedTick);
        Assert.Equal(expectedModel, oldWorld.Model);
        Assert.Same(oldWorld, host.Current);
    }

    public static void AssertAllCreatedStagingWorldsDisposed(FakeStagingWorldFactory factory)
    {
        Assert.All(factory.CreatedWorlds, world => Assert.True(world.Disposed));
    }

    public static byte[] EncodeModel(ContinuationModel model)
    {
        byte[] bytes = new byte[16];
        BinaryPrimitives.WriteInt64LittleEndian(bytes.AsSpan(0, 8), model.Value);
        BinaryPrimitives.WriteUInt64LittleEndian(bytes.AsSpan(8, 8), model.Draws);
        return bytes;
    }

    public static ContinuationModel DecodeModel(ReadOnlySpan<byte> bytes)
    {
        return new ContinuationModel(
            BinaryPrimitives.ReadInt64LittleEndian(bytes.Slice(0, 8)),
            BinaryPrimitives.ReadUInt64LittleEndian(bytes.Slice(8, 8)));
    }

    public static byte[] AppendByte(ReadOnlyMemory<byte> input, byte value)
    {
        byte[] output = new byte[input.Length + 1];
        input.Span.CopyTo(output);
        output[^1] = value;
        return output;
    }
}
