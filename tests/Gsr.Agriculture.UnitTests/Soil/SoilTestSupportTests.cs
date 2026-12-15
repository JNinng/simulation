using Gsr.Abstractions.Commands;
using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Messages;
using Gsr.Abstractions.Numerics;
using Gsr.Abstractions.Results;
using Gsr.Domains.Agriculture.Contracts;
using Gsr.Domains.Agriculture.Runtime;
using Gsr.Events.Contracts;
using Gsr.Fields.Contracts;
using Gsr.Persistence.Contracts;
using Gsr.Runtime.Commands;
using Gsr.Spatial.Contracts;
using Xunit;

namespace Gsr.Agriculture.UnitTests.Soil;

internal static class SoilTestSupport
{
    internal static readonly WorldId World = new(0x1001, 0x2002);
    internal static readonly WorldId OtherWorld = new(0x3003, 0x4004);
    internal static readonly FieldId FieldId = new("field.soil.fertility");
    internal static readonly ObjectKindId PlotKind =
        ObjectKindId.Create(AgricultureObjectKinds.Plot).Value;
    internal static readonly StableId PlotOneId = new(0x100, 1);
    internal static readonly StableId PlotTwoId = new(0x100, 2);

    internal static Fixed64 Fixed(long value) => Fixed64.FromInt64(value);

    internal static Fixed64 Raw(long raw) => Fixed64.FromRaw(raw);

    internal static ObjectRef PlotRef(ulong ordinal, WorldId? world = null)
        => ObjectRef.Create(
            world ?? World,
            PlotKind,
            new StableId(0x500, ordinal)).Value;

    internal static ObjectRef OtherRef(ulong ordinal, WorldId? world = null, string kind = "gsr.test.source")
        => ObjectRef.Create(
            world ?? World,
            ObjectKindId.Create(kind).Value,
            new StableId(0x600, ordinal)).Value;

    internal static CommandId CommandId(ulong ordinal) => new(new StableId(0x700, ordinal));

    internal static IdempotencyKey Key(string value) => new(value);

    internal static CausalityId Causality(ulong ordinal = 1) => new(new StableId(0x800, ordinal));

    internal static CommandContext Context(
        WorldId? world = null,
        long tick = 0,
        bool authorized = true,
        string issuer = "issuer.agriculture",
        CausalityId? causality = null)
    {
        return new CommandContext(
            world ?? World,
            tick,
            issuer,
            causality ?? Causality(),
            authorized);
    }

    internal static SoilFertilityFieldDefinition Definition(
        int edgeLength = 4,
        bool sparse = false,
        long minimum = -100,
        long maximum = 100,
        string unitId = SoilFertilityFields.DefaultUnitId,
        FieldId? fieldId = null,
        params SoilFertilityThreshold[] thresholds)
    {
        Result<SoilFertilityFieldDefinition> created = SoilFertilityFields.CreateDefinition(
            fieldId ?? FieldId,
            unitId,
            cellSizeQuantized: 1000,
            chunkEdgeLength: edgeLength,
            isSparse: sparse,
            Fixed(minimum),
            Fixed(maximum),
            thresholds);
        Assert.True(created.IsSuccess, created.Error.Message);
        return created.Value;
    }

    internal static SoilFertilityThreshold Threshold(string id, long value)
        => new(id, Fixed(value));

    internal static SoilFertilityFieldDefinition RawDefinition(
        long minimumRaw,
        long maximumRaw,
        int edgeLength = 4,
        bool sparse = false,
        FieldId? fieldId = null,
        params SoilFertilityThreshold[] thresholds)
    {
        FieldDefinition field = new(
            fieldId ?? FieldId,
            SoilFertilityFields.DefaultUnitId,
            FieldNumericKind.Fixed64,
            1000,
            edgeLength,
            sparse,
            Fixed64.FromRaw(minimumRaw),
            Fixed64.FromRaw(maximumRaw));
        Result<SoilFertilityFieldDefinition> created = SoilFertilityFieldDefinition.Create(field, thresholds);
        Assert.True(created.IsSuccess, created.Error.Message);
        return created.Value;
    }

    internal static SoilFertilityFieldDefinition WithThresholds(
        SoilFertilityFieldDefinition definition,
        params SoilFertilityThreshold[] thresholds)
    {
        Result<SoilFertilityFieldDefinition> recreated = SoilFertilityFieldDefinition.Create(
            definition.Field,
            thresholds);
        Assert.True(recreated.IsSuccess, recreated.Error.Message);
        return recreated.Value;
    }

    internal static FieldStore Store(SoilFertilityFieldDefinition definition)
    {
        FieldStore store = new();
        Result<Unit> registered = SoilFertilityFields.Register(store, definition);
        Assert.True(registered.IsSuccess, registered.Error.Message);
        return store;
    }

    internal static SoilFertilityCommandHandler Handler(
        SoilFertilityFieldDefinition definition,
        out FieldStore store,
        out PlotRegistry plots,
        IFieldStore? fieldStoreOverride = null,
        PlotRegistry? plotsOverride = null)
    {
        store = Store(definition);
        plots = plotsOverride ?? new PlotRegistry();
        return new SoilFertilityCommandHandler(fieldStoreOverride ?? store, plots, definition);
    }

    internal static PlotDefinition PlotDefinition(
        ObjectRef plot,
        int x = 0,
        int y = 0,
        int z = 0,
        FieldId? fieldId = null,
        string? unitId = null,
        ObjectRef? owner = null,
        PlotLandState landState = PlotLandState.Owned,
        SpatialAnchor? anchor = null)
    {
        return new PlotDefinition(
            plot,
            owner,
            landState,
            new PlotSoilCell(fieldId ?? FieldId, x, y, z),
            unitId ?? SoilFertilityFields.DefaultUnitId,
            anchor);
    }

    internal static PlotSnapshot RegisterPlot(
        PlotRegistry plots,
        ObjectRef plot,
        int x = 0,
        int y = 0,
        int z = 0,
        FieldId? fieldId = null,
        string? unitId = null,
        ObjectRef? owner = null,
        PlotLandState landState = PlotLandState.Owned,
        SpatialAnchor? anchor = null)
    {
        Result<PlotSnapshot> result = plots.Register(PlotDefinition(
            plot,
            x,
            y,
            z,
            fieldId,
            unitId,
            owner,
            landState,
            anchor));
        Assert.True(result.IsSuccess, result.Error.Message);
        return result.Value;
    }

    internal static AddSoilAmendmentCommand Amendment(
        ObjectRef plot,
        Fixed64 amount,
        long expectedVersion,
        ulong ordinal = 1,
        string? idempotencyKey = null,
        ObjectRef? source = null,
        CausalityId? causality = null,
        CommandId? commandId = null)
    {
        return new AddSoilAmendmentCommand(
            commandId ?? CommandId(ordinal),
            AgricultureCommandSchemas.AddSoilAmendment,
            AgricultureCommandSchemas.AddSoilAmendmentVersion,
            plot,
            amount,
            source,
            expectedVersion,
            Key(idempotencyKey ?? $"key.{ordinal}"),
            causality ?? Causality(ordinal));
    }

    internal static AddSoilAmendmentCommand Amendment(
        ObjectRef plot,
        long amount,
        long expectedVersion,
        ulong ordinal = 1,
        string? idempotencyKey = null,
        ObjectRef? source = null,
        CausalityId? causality = null,
        CommandId? commandId = null)
        => Amendment(
            plot,
            Fixed(amount),
            expectedVersion,
            ordinal,
            idempotencyKey,
            source,
            causality,
            commandId);

    internal static AddSoilAmendmentsCommand BatchCommand(
        IReadOnlyList<SoilAmendmentBatchItem> items,
        ulong ordinal = 100,
        string? idempotencyKey = null)
    {
        return new AddSoilAmendmentsCommand(
            CommandId(ordinal),
            AgricultureCommandSchemas.AddSoilAmendments,
            AgricultureCommandSchemas.AddSoilAmendmentsVersion,
            items,
            Key(idempotencyKey ?? $"batch.key.{ordinal}"),
            Causality(ordinal));
    }

    internal static CommandResult Execute(
        SoilFertilityCommandHandler handler,
        AddSoilAmendmentCommand command,
        CommandContext? context = null)
    {
        CommandContext effective = context ?? Context();
        return handler.AddSoilAmendment(in command, in effective);
    }

    internal static CommandResult Execute(
        SoilFertilityCommandHandler handler,
        AddSoilAmendmentsCommand command,
        CommandContext? context = null)
    {
        CommandContext effective = context ?? Context();
        return handler.AddSoilAmendments(in command, in effective);
    }

    internal static void AssertAccepted(CommandResult result)
    {
        Assert.True(result.Accepted, result.Reason);
        Assert.Equal(ErrorCode.None, result.ErrorCode);
        Assert.Null(result.Reason);
        Assert.NotNull(result.Events);
    }

    internal static void AssertRejected(CommandResult result, ErrorCode code, string reasonPrefix)
    {
        Assert.False(result.Accepted, "Command unexpectedly succeeded.");
        Assert.Equal(code, result.ErrorCode);
        Assert.NotNull(result.Reason);
        Assert.StartsWith(reasonPrefix, result.Reason, StringComparison.Ordinal);
        Assert.Empty(result.Events);
        Assert.Null(result.NewVersion);
    }

    internal static void AssertFailure<T>(Result<T> result, ErrorCode code, string reasonPrefix)
    {
        Assert.False(result.IsSuccess, "Result unexpectedly succeeded.");
        Assert.Equal(code, result.Error.Code);
        Assert.StartsWith(reasonPrefix, result.Error.Message, StringComparison.Ordinal);
    }

    internal static Fixed64 ReadValue(
        FieldStore store,
        FieldDefinition definition,
        int x,
        int y,
        int z)
    {
        Result<Fixed64> result = store.Read(definition.Id, x, y, z);
        Assert.True(result.IsSuccess, result.Error.Message);
        return result.Value;
    }

    internal static void WriteValue(
        FieldStore store,
        FieldDefinition definition,
        int x,
        int y,
        int z,
        Fixed64 value)
    {
        PlotCellAddress address = new PlotSoilCell(definition.Id, x, y, z).Resolve(definition).Value;
        long version = store.GetChunkVersion(address.Chunk);
        Result<FieldWriteBatch> begin = store.BeginWrite(address.Chunk, version, "test.writer");
        Assert.True(begin.IsSuccess, begin.Error.Message);
        using FieldWriteBatch batch = begin.Value;
        Result<Unit> set = batch.SetValue(address.LocalX, address.LocalY, address.LocalZ, value);
        Assert.True(set.IsSuccess, set.Error.Message);
        Result<Unit> commit = store.Commit(batch);
        Assert.True(commit.IsSuccess, commit.Error.Message);
    }

    internal static SoilFertilityChanged DecodeChanged(EventEnvelope envelope)
    {
        Result<SoilFertilityChanged> decoded = SoilFertilityEventPayloadCodec.DecodeChanged(envelope.Payload);
        Assert.True(decoded.IsSuccess, decoded.Error.Message);
        return decoded.Value;
    }

    internal static SoilFertilityThresholdCrossed DecodeThreshold(EventEnvelope envelope)
    {
        Result<SoilFertilityThresholdCrossed> decoded =
            SoilFertilityEventPayloadCodec.DecodeThresholdCrossed(envelope.Payload);
        Assert.True(decoded.IsSuccess, decoded.Error.Message);
        return decoded.Value;
    }

    internal static SnapshotContext SnapshotContext(long completedTick = 0, long generation = 1)
        => new(World, completedTick, generation, "gsr-test-1.0", "content-hash-1");

    internal static RestoreIdentityDirectory NewIdentityDirectory() => new(World);

    internal static Result<SnapshotChunk> CaptureChunk(
        SoilFertilityCommandHandler handler,
        SnapshotContext? context = null)
    {
        SnapshotContext effective = context ?? SnapshotContext();
        AgricultureSnapshotParticipant participant = new(handler);
        IReadOnlyList<SnapshotChunk> chunks = participant.Capture(in effective);
        return Result<SnapshotChunk>.Success(Assert.Single(chunks));
    }

    internal static Result<Unit> RestoreChunks(
        SoilFertilityCommandHandler handler,
        IReadOnlyList<SnapshotChunk> chunks,
        SnapshotContext? context = null,
        RestoreIdentityDirectory? identities = null)
    {
        SnapshotContext effective = context ?? SnapshotContext();
        AgricultureSnapshotParticipant participant = new(handler);
        RestoreIdentityDirectory directory = identities ?? NewIdentityDirectory();
        Result<Unit> primary = participant.RestorePrimary(in effective, chunks, directory);
        if (!primary.IsSuccess)
        {
            return primary;
        }

        Result<Unit> references = participant.RestoreReferences(in effective, directory);
        if (!references.IsSuccess)
        {
            return references;
        }

        return participant.ValidateRestored(in effective);
    }
}

internal sealed class RecordingFieldStore : IFieldStore
{
    private readonly Action<RecordingFieldStore>? _beforeAtomicCommit;

    internal RecordingFieldStore(FieldStore inner, Action<RecordingFieldStore>? beforeAtomicCommit = null)
    {
        Inner = inner;
        _beforeAtomicCommit = beforeAtomicCommit;
    }

    internal FieldStore Inner { get; }

    internal List<IReadOnlyList<FieldChunkKey>> AtomicCommitChunkOrders { get; } = new();

    public Result<Fixed64> Read(FieldId field, int x, int y, int z)
        => Inner.Read(field, x, y, z);

    public Result<FieldWriteBatch> BeginWrite(FieldChunkKey chunk, long expectedVersion, string writerId)
        => Inner.BeginWrite(chunk, expectedVersion, writerId);

    public Result<Unit> Commit(FieldWriteBatch batch)
        => Inner.Commit(batch);

    public Result<Unit> CommitAtomically(IReadOnlyList<FieldWriteBatch> batches)
    {
        FieldChunkKey[] keys = new FieldChunkKey[batches.Count];
        for (int index = 0; index < keys.Length; index++)
        {
            keys[index] = batches[index].Chunk;
        }

        AtomicCommitChunkOrders.Add(Array.AsReadOnly(keys));
        _beforeAtomicCommit?.Invoke(this);
        return Inner.CommitAtomically(batches);
    }

    public long GetChunkVersion(FieldChunkKey chunk)
        => Inner.GetChunkVersion(chunk);
}
