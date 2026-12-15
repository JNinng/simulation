using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Results;
using Gsr.Abstractions.Serialization;
using Gsr.Persistence.Contracts;
using Gsr.Persistence.Json;
using Xunit;

namespace Gsr.Persistence.UnitTests.Capture;

public sealed class SnapshotCaptureCoordinatorTests
{
    [Fact]
    public void Capture_RegistryRegistrationOutOfOrder_CapturesInCaptureOrderThenParticipantId()
    {
        List<string> callOrder = new();
        RecordingSnapshotParticipant orderTwo = new(
            "p.order2",
            2,
            callOrder,
            _ => [CaptureTestSupport.Chunk("p.order2", "c2", "gsr.schema.two", 1, [2])]);
        RecordingSnapshotParticipant sameOrderB = new(
            "p.b",
            0,
            callOrder,
            _ => [CaptureTestSupport.Chunk("p.b", "cb", "gsr.schema.b", 1, [3])]);
        RecordingSnapshotParticipant sameOrderA = new(
            "p.a",
            0,
            callOrder,
            _ => [CaptureTestSupport.Chunk("p.a", "ca", "gsr.schema.a", 1, [4])]);
        SnapshotParticipantRegistry registry = new();
        registry.Register(orderTwo.AsParticipant());
        registry.Register(sameOrderB.AsParticipant());
        registry.Register(sameOrderA.AsParticipant());
        SnapshotCaptureCoordinator coordinator = new();

        Result<SnapshotManifest> result = coordinator.Capture(
            registry,
            CaptureTestSupport.Context(),
            CaptureTestSupport.DeterminismProfile);

        Assert.True(result.IsSuccess);
        Assert.Equal(new[] { "p.a", "p.b", "p.order2" }, callOrder.ToArray());
    }

    [Fact]
    public void Capture_RawParticipantListOutOfOrder_SortsByCaptureOrderAndParticipantId()
    {
        List<string> callOrder = new();
        RecordingSnapshotParticipant first = new(
            "p.b",
            1,
            callOrder,
            _ => [CaptureTestSupport.Chunk("p.b", "cb", "gsr.schema.b", 1, [1])]);
        RecordingSnapshotParticipant second = new(
            "p.a",
            0,
            callOrder,
            _ => [CaptureTestSupport.Chunk("p.a", "ca", "gsr.schema.a", 1, [2])]);
        SnapshotCaptureCoordinator coordinator = new();
        ISnapshotParticipant[] participants =
        [
            first.AsParticipant(),
            second.AsParticipant(),
        ];

        Result<SnapshotManifest> result = coordinator.Capture(
            participants,
            CaptureTestSupport.Context(),
            CaptureTestSupport.DeterminismProfile);

        Assert.True(result.IsSuccess);
        Assert.Equal(new[] { "p.a", "p.b" }, callOrder.ToArray());
    }

    [Fact]
    public void Capture_MultipleChunksProvidedOutOfOrder_SortsBySchemaOwnerAndChunkId()
    {
        DelegateSnapshotParticipant participant = new(
            "gsr.owner",
            0,
            _ =>
            [
                CaptureTestSupport.Chunk("gsr.owner", "chunk.z", "gsr.schema.z", 1, [1]),
                CaptureTestSupport.Chunk("gsr.owner", "chunk.a", "gsr.schema.a", 1, [2]),
                CaptureTestSupport.Chunk("gsr.owner", "chunk.m", "gsr.schema.m", 1, [3]),
            ]);
        SnapshotParticipantRegistry registry = new();
        registry.Register(participant);
        SnapshotCaptureCoordinator coordinator = new();

        Result<SnapshotManifest> result = coordinator.Capture(
            registry,
            CaptureTestSupport.Context(),
            CaptureTestSupport.DeterminismProfile);

        Assert.True(result.IsSuccess);
        Assert.Equal(
            new[] { "gsr.schema.a", "gsr.schema.m", "gsr.schema.z" },
            result.Value.Chunks.Select(chunk => chunk.Schema.Value).ToArray());
        Assert.Equal(
            new[] { "chunk.a", "chunk.m", "chunk.z" },
            result.Value.Chunks.Select(chunk => chunk.ChunkId.Value).ToArray());
    }

    [Fact]
    public void Capture_ValidChunks_ProducesDeterministicGoldenAggregateChecksum()
    {
        SnapshotParticipantRegistry registry = new();
        registry.Register(CaptureTestSupport.Participant(
            "gsr.alpha",
            0,
            CaptureTestSupport.Chunk("gsr.alpha", "chunk.alpha", "gsr.schema.alpha", 2, [1, 2, 3])));
        registry.Register(CaptureTestSupport.Participant(
            "gsr.beta",
            1,
            CaptureTestSupport.Chunk("gsr.beta", "chunk.beta", "gsr.schema.beta", 1, [4, 5])));
        SnapshotCaptureCoordinator coordinator = new();

        Result<SnapshotManifest> result = coordinator.Capture(
            registry,
            CaptureTestSupport.Context(),
            CaptureTestSupport.DeterminismProfile);

        Assert.True(result.IsSuccess);
        Assert.Equal("582f6144c596f8372dfa10afb68ccb4f4b7a007ebd2bb169d04cfebb39c89ff2", result.Value.AggregateChecksum);
    }

    [Fact]
    public void Capture_SameInputsTwice_ProducesSameChecksumAndBytes()
    {
        SnapshotParticipantRegistry firstRegistry = new();
        firstRegistry.Register(CaptureTestSupport.Participant(
            "gsr.alpha",
            0,
            CaptureTestSupport.Chunk("gsr.alpha", "chunk.alpha", "gsr.schema.alpha", 2, [1, 2, 3])));
        SnapshotParticipantRegistry secondRegistry = new();
        secondRegistry.Register(CaptureTestSupport.Participant(
            "gsr.alpha",
            0,
            CaptureTestSupport.Chunk("gsr.alpha", "chunk.alpha", "gsr.schema.alpha", 2, [1, 2, 3])));
        SnapshotCaptureCoordinator coordinator = new();

        Result<SnapshotManifest> first = coordinator.Capture(
            firstRegistry,
            CaptureTestSupport.Context(),
            CaptureTestSupport.DeterminismProfile);
        Result<SnapshotManifest> second = coordinator.Capture(
            secondRegistry,
            CaptureTestSupport.Context(),
            CaptureTestSupport.DeterminismProfile);

        Assert.True(first.IsSuccess);
        Assert.True(second.IsSuccess);
        Assert.Equal(first.Value.AggregateChecksum, second.Value.AggregateChecksum);
        Assert.Equal(
            SnapshotEnvelopeSerializer.SerializeManifest(first.Value),
            SnapshotEnvelopeSerializer.SerializeManifest(second.Value));
    }

    [Fact]
    public void Capture_ContextFields_FreezeIntoHeader()
    {
        SnapshotContext context = CaptureTestSupport.Context(
            CaptureTestSupport.World,
            123,
            9,
            "runtime-2.0",
            "sha256:contents");
        SnapshotParticipantRegistry registry = new();
        registry.Register(CaptureTestSupport.Participant(
            "gsr.alpha",
            0,
            CaptureTestSupport.Chunk("gsr.alpha", "chunk.alpha", "gsr.schema.alpha", 1, [1])));
        SnapshotCaptureCoordinator coordinator = new();

        Result<SnapshotManifest> result = coordinator.Capture(registry, context, "profile-x");

        Assert.True(result.IsSuccess);
        SnapshotHeader header = result.Value.Header;
        Assert.Equal(SnapshotFormat.CurrentFormatVersion, header.FormatVersion);
        Assert.Equal(context.WorldId, header.WorldId);
        Assert.Equal(123, header.CompletedTick);
        Assert.Equal(9, header.SnapshotGeneration);
        Assert.Equal("runtime-2.0", header.RuntimeVersion);
        Assert.Equal("sha256:contents", header.ContentSetHash);
        Assert.Equal("profile-x", header.DeterminismProfile);
    }

    [Fact]
    public void Capture_ExpectedContextMismatchGeneration_ReturnsConcurrencyConflict()
    {
        SnapshotContext context = CaptureTestSupport.Context(generation: 8);
        SnapshotContext expected = CaptureTestSupport.Context(generation: 7);
        SnapshotParticipantRegistry registry = new();
        registry.Register(CaptureTestSupport.Participant(
            "gsr.alpha",
            0,
            CaptureTestSupport.Chunk("gsr.alpha", "chunk.alpha", "gsr.schema.alpha", 1, [1])));
        SnapshotCaptureCoordinator coordinator = new();

        Result<SnapshotManifest> result = coordinator.Capture(
            registry,
            context,
            CaptureTestSupport.DeterminismProfile,
            expectedContext: expected);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ConcurrencyConflict, result.Error.Code);
    }

    [Fact]
    public void Capture_ExpectedContextMismatchTick_ReturnsConcurrencyConflict()
    {
        SnapshotContext context = CaptureTestSupport.Context(tick: 43);
        SnapshotContext expected = CaptureTestSupport.Context(tick: 42);
        SnapshotParticipantRegistry registry = new();
        registry.Register(CaptureTestSupport.Participant(
            "gsr.alpha",
            0,
            CaptureTestSupport.Chunk("gsr.alpha", "chunk.alpha", "gsr.schema.alpha", 1, [1])));
        SnapshotCaptureCoordinator coordinator = new();

        Result<SnapshotManifest> result = coordinator.Capture(
            registry,
            context,
            CaptureTestSupport.DeterminismProfile,
            expectedContext: expected);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ConcurrencyConflict, result.Error.Code);
    }

    [Fact]
    public void Capture_ExpectedContextMatches_ReturnsSuccess()
    {
        SnapshotContext context = CaptureTestSupport.Context();
        SnapshotParticipantRegistry registry = new();
        registry.Register(CaptureTestSupport.Participant(
            "gsr.alpha",
            0,
            CaptureTestSupport.Chunk("gsr.alpha", "chunk.alpha", "gsr.schema.alpha", 1, [1])));
        SnapshotCaptureCoordinator coordinator = new();

        Result<SnapshotManifest> result = coordinator.Capture(
            registry,
            context,
            CaptureTestSupport.DeterminismProfile,
            expectedContext: CaptureTestSupport.Context());

        Assert.True(result.IsSuccess);
    }

    [Fact]
    public void Capture_ParticipantsReceiveFrozenContext_AllParticipantsSeeSameContext()
    {
        List<SnapshotContext> observed = new();
        DelegateSnapshotParticipant first = new(
            "gsr.a",
            0,
            context =>
            {
                observed.Add(context);
                return [CaptureTestSupport.Chunk("gsr.a", "ca", "gsr.schema.a", 1, [1])];
            });
        DelegateSnapshotParticipant second = new(
            "gsr.b",
            1,
            context =>
            {
                observed.Add(context);
                return [CaptureTestSupport.Chunk("gsr.b", "cb", "gsr.schema.b", 1, [2])];
            });
        SnapshotParticipantRegistry registry = new();
        registry.Register(first);
        registry.Register(second);
        SnapshotCaptureCoordinator coordinator = new();
        SnapshotContext context = CaptureTestSupport.Context();

        Result<SnapshotManifest> result = coordinator.Capture(
            registry,
            context,
            CaptureTestSupport.DeterminismProfile);

        Assert.True(result.IsSuccess);
        Assert.Equal(2, observed.Count);
        Assert.All(observed, item => Assert.Equal(context, item));
    }

    [Fact]
    public void Capture_PayloadModifiedAfterCapture_ManifestPayloadRemainsOriginal()
    {
        byte[] sourcePayload = [10, 20, 30];
        SnapshotChunk sourceChunk = CaptureTestSupport.Chunk(
            "gsr.alpha",
            "chunk.alpha",
            "gsr.schema.alpha",
            1,
            sourcePayload);
        SnapshotParticipantRegistry registry = new();
        registry.Register(CaptureTestSupport.Participant("gsr.alpha", 0, sourceChunk));
        SnapshotCaptureCoordinator coordinator = new();

        Result<SnapshotManifest> result = coordinator.Capture(
            registry,
            CaptureTestSupport.Context(),
            CaptureTestSupport.DeterminismProfile);
        sourcePayload[0] = 99;
        sourcePayload[1] = 98;

        Assert.True(result.IsSuccess);
        Assert.Equal(new byte[] { 10, 20, 30 }, result.Value.Chunks[0].Payload.ToArray());
        Assert.Equal(CaptureTestSupport.ChunkChecksum([10, 20, 30]), result.Value.Chunks[0].Checksum);
    }

    [Fact]
    public void Capture_RequiredSchemaMissing_ReturnsValidationFailed()
    {
        SnapshotParticipantRegistry registry = new();
        registry.Register(CaptureTestSupport.Participant(
            "gsr.alpha",
            0,
            CaptureTestSupport.Chunk("gsr.alpha", "chunk.alpha", "gsr.schema.alpha", 1, [1])));
        SnapshotCaptureCoordinator coordinator = new();

        Result<SnapshotManifest> result = coordinator.Capture(
            registry,
            CaptureTestSupport.Context(),
            CaptureTestSupport.DeterminismProfile,
            requiredSchemas: [new SchemaId("gsr.schema.alpha"), new SchemaId("gsr.schema.missing")]);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Fact]
    public void Capture_RequiredSchemaPresentButNotMarkedRequired_ReturnsValidationFailed()
    {
        SnapshotParticipantRegistry registry = new();
        registry.Register(CaptureTestSupport.Participant(
            "gsr.alpha",
            0,
            CaptureTestSupport.Chunk("gsr.alpha", "chunk.alpha", "gsr.schema.alpha", 1, [1], required: false)));
        SnapshotCaptureCoordinator coordinator = new();

        Result<SnapshotManifest> result = coordinator.Capture(
            registry,
            CaptureTestSupport.Context(),
            CaptureTestSupport.DeterminismProfile,
            requiredSchemas: [new SchemaId("gsr.schema.alpha")]);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Fact]
    public void Capture_RequiredSchemaPresentAndRequired_ReturnsSuccess()
    {
        SnapshotParticipantRegistry registry = new();
        registry.Register(CaptureTestSupport.Participant(
            "gsr.alpha",
            0,
            CaptureTestSupport.Chunk("gsr.alpha", "chunk.alpha", "gsr.schema.alpha", 1, [1], required: true)));
        SnapshotCaptureCoordinator coordinator = new();

        Result<SnapshotManifest> result = coordinator.Capture(
            registry,
            CaptureTestSupport.Context(),
            CaptureTestSupport.DeterminismProfile,
            requiredSchemas: [new SchemaId("gsr.schema.alpha")]);

        Assert.True(result.IsSuccess);
    }

    [Fact]
    public void Capture_ChecksumMismatch_ReturnsCorruptData()
    {
        SnapshotChunk chunk = CaptureTestSupport.Chunk(
            "gsr.alpha",
            "chunk.alpha",
            "gsr.schema.alpha",
            1,
            [1, 2],
            checksum: "sha256:" + new string('0', 64));
        SnapshotParticipantRegistry registry = new();
        registry.Register(CaptureTestSupport.Participant("gsr.alpha", 0, chunk));
        SnapshotCaptureCoordinator coordinator = new();

        Result<SnapshotManifest> result = coordinator.Capture(
            registry,
            CaptureTestSupport.Context(),
            CaptureTestSupport.DeterminismProfile);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.CorruptData, result.Error.Code);
    }

    [Fact]
    public void Capture_EmptyChecksum_ReturnsValidationFailed()
    {
        SnapshotChunk chunk = CaptureTestSupport.Chunk(
            "gsr.alpha",
            "chunk.alpha",
            "gsr.schema.alpha",
            1,
            [1, 2],
            checksum: string.Empty);
        SnapshotParticipantRegistry registry = new();
        registry.Register(CaptureTestSupport.Participant("gsr.alpha", 0, chunk));
        SnapshotCaptureCoordinator coordinator = new();

        Result<SnapshotManifest> result = coordinator.Capture(
            registry,
            CaptureTestSupport.Context(),
            CaptureTestSupport.DeterminismProfile);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Fact]
    public void Capture_BareLowercaseHexChecksum_IsAccepted()
    {
        byte[] payload = [1, 2, 3];
        SnapshotChunk chunk = CaptureTestSupport.Chunk(
            "gsr.alpha",
            "chunk.alpha",
            "gsr.schema.alpha",
            1,
            payload,
            checksum: CaptureTestSupport.BareChunkChecksum(payload));
        SnapshotParticipantRegistry registry = new();
        registry.Register(CaptureTestSupport.Participant("gsr.alpha", 0, chunk));
        SnapshotCaptureCoordinator coordinator = new();

        Result<SnapshotManifest> result = coordinator.Capture(
            registry,
            CaptureTestSupport.Context(),
            CaptureTestSupport.DeterminismProfile);

        Assert.True(result.IsSuccess);
    }

    [Fact]
    public void Capture_OwnerModuleMismatch_ReturnsValidationFailed()
    {
        SnapshotChunk chunk = CaptureTestSupport.Chunk(
            "gsr.other-owner",
            "chunk.alpha",
            "gsr.schema.alpha",
            1,
            [1]);
        SnapshotParticipantRegistry registry = new();
        registry.Register(CaptureTestSupport.Participant("gsr.alpha", 0, chunk));
        SnapshotCaptureCoordinator coordinator = new();

        Result<SnapshotManifest> result = coordinator.Capture(
            registry,
            CaptureTestSupport.Context(),
            CaptureTestSupport.DeterminismProfile);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Fact]
    public void Capture_ParticipantReturnsNullChunkList_ReturnsValidationFailed()
    {
        DelegateSnapshotParticipant participant = new("gsr.alpha", 0, _ => null!);
        SnapshotParticipantRegistry registry = new();
        registry.Register(participant);
        SnapshotCaptureCoordinator coordinator = new();

        Result<SnapshotManifest> result = coordinator.Capture(
            registry,
            CaptureTestSupport.Context(),
            CaptureTestSupport.DeterminismProfile);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Fact]
    public void Capture_ParticipantReturnsNullChunkEntry_ReturnsValidationFailed()
    {
        DelegateSnapshotParticipant participant = new(
            "gsr.alpha",
            0,
            _ => new SnapshotChunk[] { null! });
        SnapshotParticipantRegistry registry = new();
        registry.Register(participant);
        SnapshotCaptureCoordinator coordinator = new();

        Result<SnapshotManifest> result = coordinator.Capture(
            registry,
            CaptureTestSupport.Context(),
            CaptureTestSupport.DeterminismProfile);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Fact]
    public void Capture_DuplicateChunkIdentity_ReturnsDuplicateIdentity()
    {
        SnapshotChunk first = CaptureTestSupport.Chunk("gsr.alpha", "chunk.a", "gsr.schema.a", 1, [1]);
        SnapshotChunk second = CaptureTestSupport.Chunk("gsr.alpha", "chunk.a", "gsr.schema.a", 1, [2]);
        SnapshotParticipantRegistry registry = new();
        registry.Register(CaptureTestSupport.Participant("gsr.alpha", 0, first, second));
        SnapshotCaptureCoordinator coordinator = new();

        Result<SnapshotManifest> result = coordinator.Capture(
            registry,
            CaptureTestSupport.Context(),
            CaptureTestSupport.DeterminismProfile);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.DuplicateIdentity, result.Error.Code);
    }

    [Fact]
    public void Capture_DuplicateSchemaAcrossParticipants_ReturnsDuplicateIdentity()
    {
        SnapshotParticipantRegistry registry = new();
        registry.Register(CaptureTestSupport.Participant(
            "gsr.alpha",
            0,
            CaptureTestSupport.Chunk("gsr.alpha", "chunk.a", "gsr.schema.shared", 1, [1])));
        registry.Register(CaptureTestSupport.Participant(
            "gsr.beta",
            1,
            CaptureTestSupport.Chunk("gsr.beta", "chunk.b", "gsr.schema.shared", 1, [2])));
        SnapshotCaptureCoordinator coordinator = new();

        Result<SnapshotManifest> result = coordinator.Capture(
            registry,
            CaptureTestSupport.Context(),
            CaptureTestSupport.DeterminismProfile);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.DuplicateIdentity, result.Error.Code);
    }

    [Fact]
    public void Capture_DuplicateParticipantIdInRawList_ReturnsDuplicateIdentity()
    {
        ISnapshotParticipant[] participants =
        [
            CaptureTestSupport.Participant(
                "gsr.alpha",
                0,
                CaptureTestSupport.Chunk("gsr.alpha", "chunk.a", "gsr.schema.a", 1, [1])),
            CaptureTestSupport.Participant(
                "gsr.alpha",
                1,
                CaptureTestSupport.Chunk("gsr.alpha", "chunk.b", "gsr.schema.b", 1, [2])),
        ];
        SnapshotCaptureCoordinator coordinator = new();

        Result<SnapshotManifest> result = coordinator.Capture(
            participants,
            CaptureTestSupport.Context(),
            CaptureTestSupport.DeterminismProfile);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.DuplicateIdentity, result.Error.Code);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void Capture_InvalidSchemaVersion_ReturnsValidationFailed(int schemaVersion)
    {
        SnapshotChunk chunk = CaptureTestSupport.Chunk(
            "gsr.alpha",
            "chunk.a",
            "gsr.schema.a",
            schemaVersion,
            [1]);
        SnapshotParticipantRegistry registry = new();
        registry.Register(CaptureTestSupport.Participant("gsr.alpha", 0, chunk));
        SnapshotCaptureCoordinator coordinator = new();

        Result<SnapshotManifest> result = coordinator.Capture(
            registry,
            CaptureTestSupport.Context(),
            CaptureTestSupport.DeterminismProfile);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Fact]
    public void Capture_EmptyChunkIdentifier_ReturnsValidationFailed()
    {
        SnapshotChunk chunk = CaptureTestSupport.Chunk("gsr.alpha", string.Empty, "gsr.schema.a", 1, [1]);
        SnapshotParticipantRegistry registry = new();
        registry.Register(CaptureTestSupport.Participant("gsr.alpha", 0, chunk));
        SnapshotCaptureCoordinator coordinator = new();

        Result<SnapshotManifest> result = coordinator.Capture(
            registry,
            CaptureTestSupport.Context(),
            CaptureTestSupport.DeterminismProfile);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Fact]
    public void Capture_EmptyChunkSchema_ReturnsValidationFailed()
    {
        SnapshotChunk chunk = CaptureTestSupport.Chunk("gsr.alpha", "chunk.a", string.Empty, 1, [1]);
        SnapshotParticipantRegistry registry = new();
        registry.Register(CaptureTestSupport.Participant("gsr.alpha", 0, chunk));
        SnapshotCaptureCoordinator coordinator = new();

        Result<SnapshotManifest> result = coordinator.Capture(
            registry,
            CaptureTestSupport.Context(),
            CaptureTestSupport.DeterminismProfile);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Fact]
    public void Capture_EmptyChunkOwner_ReturnsValidationFailed()
    {
        SnapshotChunk chunk = CaptureTestSupport.Chunk(string.Empty, "chunk.a", "gsr.schema.a", 1, [1]);
        SnapshotParticipantRegistry registry = new();
        registry.Register(CaptureTestSupport.Participant("gsr.alpha", 0, chunk));
        SnapshotCaptureCoordinator coordinator = new();

        Result<SnapshotManifest> result = coordinator.Capture(
            registry,
            CaptureTestSupport.Context(),
            CaptureTestSupport.DeterminismProfile);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Fact]
    public void Capture_EmptyChunkPayload_ReturnsValidationFailed()
    {
        byte[] empty = Array.Empty<byte>();
        SnapshotChunk chunk = CaptureTestSupport.Chunk(
            "gsr.alpha",
            "chunk.a",
            "gsr.schema.a",
            1,
            empty,
            checksum: CaptureTestSupport.ChunkChecksum(empty));
        SnapshotParticipantRegistry registry = new();
        registry.Register(CaptureTestSupport.Participant("gsr.alpha", 0, chunk));
        SnapshotCaptureCoordinator coordinator = new();

        Result<SnapshotManifest> result = coordinator.Capture(
            registry,
            CaptureTestSupport.Context(),
            CaptureTestSupport.DeterminismProfile);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Fact]
    public void Capture_ParticipantThrows_ReturnsInternalErrorWithParticipantDiagnostic()
    {
        DelegateSnapshotParticipant participant = new(
            "gsr.broken",
            0,
            _ => throw new InvalidOperationException("capture exploded"));
        SnapshotParticipantRegistry registry = new();
        registry.Register(participant);
        SnapshotCaptureCoordinator coordinator = new();

        Result<SnapshotManifest> result = coordinator.Capture(
            registry,
            CaptureTestSupport.Context(),
            CaptureTestSupport.DeterminismProfile);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.InternalError, result.Error.Code);
        Assert.Contains("gsr.broken", result.Error.Detail ?? string.Empty, StringComparison.Ordinal);
        Assert.Contains("capture exploded", result.Error.Detail ?? string.Empty, StringComparison.Ordinal);
    }

    [Fact]
    public void Capture_AfterParticipantFailure_SubsequentValidCaptureSucceeds()
    {
        SnapshotCaptureCoordinator coordinator = new();
        SnapshotParticipantRegistry failingRegistry = new();
        failingRegistry.Register(new DelegateSnapshotParticipant(
            "gsr.broken",
            0,
            _ => throw new InvalidOperationException("boom")));
        SnapshotParticipantRegistry validRegistry = new();
        validRegistry.Register(CaptureTestSupport.Participant(
            "gsr.alpha",
            0,
            CaptureTestSupport.Chunk("gsr.alpha", "chunk.a", "gsr.schema.a", 1, [1])));

        Result<SnapshotManifest> failed = coordinator.Capture(
            failingRegistry,
            CaptureTestSupport.Context(),
            CaptureTestSupport.DeterminismProfile);
        Result<SnapshotManifest> succeeded = coordinator.Capture(
            validRegistry,
            CaptureTestSupport.Context(),
            CaptureTestSupport.DeterminismProfile);

        Assert.False(failed.IsSuccess);
        Assert.True(succeeded.IsSuccess);
    }

    [Fact]
    public void Capture_InvalidContext_ReturnsValidationFailed()
    {
        SnapshotParticipantRegistry registry = new();
        registry.Register(CaptureTestSupport.Participant(
            "gsr.alpha",
            0,
            CaptureTestSupport.Chunk("gsr.alpha", "chunk.a", "gsr.schema.a", 1, [1])));
        SnapshotCaptureCoordinator coordinator = new();
        SnapshotContext invalid = CaptureTestSupport.Context(world: new WorldId(0, 0));

        Result<SnapshotManifest> result = coordinator.Capture(
            registry,
            invalid,
            CaptureTestSupport.DeterminismProfile);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Fact]
    public void Capture_BlankDeterminismProfile_ReturnsValidationFailed()
    {
        SnapshotParticipantRegistry registry = new();
        registry.Register(CaptureTestSupport.Participant(
            "gsr.alpha",
            0,
            CaptureTestSupport.Chunk("gsr.alpha", "chunk.a", "gsr.schema.a", 1, [1])));
        SnapshotCaptureCoordinator coordinator = new();

        Result<SnapshotManifest> result = coordinator.Capture(
            registry,
            CaptureTestSupport.Context(),
            "   ");

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Fact]
    public void Capture_NullRegistry_ReturnsInvalidArgument()
    {
        SnapshotCaptureCoordinator coordinator = new();

        Result<SnapshotManifest> result = coordinator.Capture(
            (SnapshotParticipantRegistry)null!,
            CaptureTestSupport.Context(),
            CaptureTestSupport.DeterminismProfile);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.InvalidArgument, result.Error.Code);
    }

    [Fact]
    public void Capture_NullParticipantList_ReturnsInvalidArgument()
    {
        SnapshotCaptureCoordinator coordinator = new();

        Result<SnapshotManifest> result = coordinator.Capture(
            (IReadOnlyList<ISnapshotParticipant>)null!,
            CaptureTestSupport.Context(),
            CaptureTestSupport.DeterminismProfile);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.InvalidArgument, result.Error.Code);
    }

    [Fact]
    public void Capture_NullParticipantEntry_ReturnsInvalidArgument()
    {
        SnapshotCaptureCoordinator coordinator = new();

        Result<SnapshotManifest> result = coordinator.Capture(
            new ISnapshotParticipant[] { null! },
            CaptureTestSupport.Context(),
            CaptureTestSupport.DeterminismProfile);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.InvalidArgument, result.Error.Code);
    }

    [Fact]
    public void Capture_NoParticipantsNoRequiredSchemas_ReturnsEmptyManifestSuccess()
    {
        SnapshotParticipantRegistry registry = new();
        SnapshotCaptureCoordinator coordinator = new();

        Result<SnapshotManifest> result = coordinator.Capture(
            registry,
            CaptureTestSupport.Context(),
            CaptureTestSupport.DeterminismProfile);

        Assert.True(result.IsSuccess);
        Assert.Empty(result.Value.Chunks);
        Assert.Equal(
            SnapshotChecksum.ComputeAggregateChecksum(result.Value.Header, result.Value.Chunks),
            result.Value.AggregateChecksum);
    }

    [Fact]
    public void CaptureAtSnapshotBarrier_ValidRegistry_ReturnsSameManifestAsCapture()
    {
        SnapshotParticipantRegistry registry = new();
        registry.Register(CaptureTestSupport.Participant(
            "gsr.alpha",
            0,
            CaptureTestSupport.Chunk("gsr.alpha", "chunk.a", "gsr.schema.a", 1, [1, 2])));
        SnapshotCaptureCoordinator coordinator = new();

        Result<SnapshotManifest> captureResult = coordinator.Capture(
            registry,
            CaptureTestSupport.Context(),
            CaptureTestSupport.DeterminismProfile);
        Result<SnapshotManifest> barrierResult = coordinator.CaptureAtSnapshotBarrier(
            registry,
            CaptureTestSupport.Context(),
            CaptureTestSupport.DeterminismProfile);

        Assert.True(captureResult.IsSuccess);
        Assert.True(barrierResult.IsSuccess);
        Assert.Equal(captureResult.Value.AggregateChecksum, barrierResult.Value.AggregateChecksum);
    }

    [Fact]
    public void CaptureAndWrite_ValidCapture_StoreReadLatestReturnsSameManifest()
    {
        string root = CaptureTestSupport.TempRoot();
        try
        {
            AtomicSnapshotStore store = new(root);
            SnapshotCaptureCoordinator coordinator = new(store);
            SnapshotParticipantRegistry registry = new();
            registry.Register(CaptureTestSupport.Participant(
                "gsr.alpha",
                0,
                CaptureTestSupport.Chunk("gsr.alpha", "chunk.a", "gsr.schema.a", 1, [1, 2, 3])));

            Result<SnapshotManifest> captured = coordinator.CaptureAndWrite(
                registry,
                CaptureTestSupport.Context(),
                CaptureTestSupport.DeterminismProfile);

            Assert.True(captured.IsSuccess);
            Result<SnapshotManifest> read = store.ReadLatest(CaptureTestSupport.World);
            Assert.True(read.IsSuccess);
            Assert.Equal(captured.Value.AggregateChecksum, read.Value.AggregateChecksum);
            Assert.Equal(captured.Value.Chunks.Count, read.Value.Chunks.Count);
            Assert.Equal(captured.Value.Chunks[0].Payload.ToArray(), read.Value.Chunks[0].Payload.ToArray());
        }
        finally
        {
            CaptureTestSupport.DeleteDirectory(root);
        }
    }

    [Fact]
    public void CaptureAndWrite_NoStoreConfigured_ReturnsInvalidState()
    {
        SnapshotCaptureCoordinator coordinator = new();
        SnapshotParticipantRegistry registry = new();
        registry.Register(CaptureTestSupport.Participant(
            "gsr.alpha",
            0,
            CaptureTestSupport.Chunk("gsr.alpha", "chunk.a", "gsr.schema.a", 1, [1])));

        Result<SnapshotManifest> result = coordinator.CaptureAndWrite(
            registry,
            CaptureTestSupport.Context(),
            CaptureTestSupport.DeterminismProfile);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.InvalidState, result.Error.Code);
    }

    [Fact]
    public void CaptureAndWrite_StoreWriteFails_ReturnsStoreFailure()
    {
        FailingSnapshotStore store = new(new GsrError(ErrorCode.IoFailure, "disk full"));
        SnapshotCaptureCoordinator coordinator = new(store);
        SnapshotParticipantRegistry registry = new();
        registry.Register(CaptureTestSupport.Participant(
            "gsr.alpha",
            0,
            CaptureTestSupport.Chunk("gsr.alpha", "chunk.a", "gsr.schema.a", 1, [1])));

        Result<SnapshotManifest> result = coordinator.CaptureAndWrite(
            registry,
            CaptureTestSupport.Context(),
            CaptureTestSupport.DeterminismProfile);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.IoFailure, result.Error.Code);
        Assert.Contains("disk full", result.Error.Message, StringComparison.Ordinal);
    }

    private sealed class FailingSnapshotStore : ISnapshotStore
    {
        private readonly GsrError _error;

        public FailingSnapshotStore(GsrError error)
        {
            _error = error;
        }

        public Result<Unit> WriteAtomically(SnapshotManifest manifest)
        {
            return Result<Unit>.Failure(_error);
        }

        public Result<SnapshotManifest> ReadLatest(WorldId worldId)
        {
            return Result<SnapshotManifest>.Failure(_error);
        }
    }
}
