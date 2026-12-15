using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Results;
using Gsr.Abstractions.Serialization;
using Gsr.Persistence.Contracts;
using Xunit;

namespace Gsr.Persistence.UnitTests.Contracts;

public sealed class SnapshotContractTests
{
    private static readonly WorldId World = new(10, 20);
    private const string RuntimeVersion = "0.1.0";
    private const string ContentSetHash = "sha256:content-set";

    [Fact]
    public void SnapshotChunkId_Construct_PreservesValue()
    {
        SnapshotChunkId id = new("chunk.a");

        Assert.Equal("chunk.a", id.Value);
    }

    [Fact]
    public void SnapshotChunkId_Default_HasEmptyValue()
    {
        SnapshotChunkId id = default;

        Assert.True(string.IsNullOrEmpty(id.Value));
    }

    [Fact]
    public void SnapshotContext_Construct_PreservesFields()
    {
        SnapshotContext context = Context();

        Assert.Equal(World, context.WorldId);
        Assert.Equal(42, context.CompletedTick);
        Assert.Equal(7, context.SnapshotGeneration);
        Assert.Equal(RuntimeVersion, context.RuntimeVersion);
        Assert.Equal(ContentSetHash, context.ContentSetHash);
    }

    [Fact]
    public void SnapshotChunk_Construct_PreservesFields()
    {
        SnapshotChunk chunk = Chunk();

        Assert.Equal(new SnapshotChunkId("chunk.a"), chunk.ChunkId);
        Assert.Equal(new SchemaId("gsr.test.schema"), chunk.Schema);
        Assert.Equal(3, chunk.SchemaVersion);
        Assert.Equal("gsr.test.module", chunk.OwnerModuleId);
        Assert.True(chunk.Required);
        Assert.Equal(new byte[] { 1, 2, 3 }, chunk.Payload.Span.ToArray());
        Assert.Equal("sha256:chunk", chunk.Checksum);
    }

    [Fact]
    public void SnapshotChunk_WithExpression_ReturnsModifiedCopyWithoutMutatingOriginal()
    {
        SnapshotChunk original = Chunk();

        SnapshotChunk copy = original with { Checksum = "sha256:other" };

        Assert.Equal("sha256:chunk", original.Checksum);
        Assert.Equal("sha256:other", copy.Checksum);
        Assert.NotSame(original, copy);
    }

    [Fact]
    public void ValidateContext_ValidContext_ReturnsSuccess()
    {
        Result<Unit> result = SnapshotContractValidator.ValidateContext(Context());

        Assert.True(result.IsSuccess);
        Assert.Equal(Unit.Value, result.Value);
    }

    [Fact]
    public void ValidateContext_ZeroTickAndGeneration_ReturnsSuccess()
    {
        SnapshotContext context = new(World, 0, 0, RuntimeVersion, ContentSetHash);

        Result<Unit> result = SnapshotContractValidator.ValidateContext(context);

        Assert.True(result.IsSuccess);
    }

    [Fact]
    public void ValidateContext_NullContext_ReturnsInvalidArgument()
    {
        Result<Unit> result = SnapshotContractValidator.ValidateContext(null!);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.InvalidArgument, result.Error.Code);
    }

    [Fact]
    public void ValidateContext_EmptyWorldId_ReturnsValidationFailed()
    {
        SnapshotContext context = new(default, 42, 7, RuntimeVersion, ContentSetHash);

        Result<Unit> result = SnapshotContractValidator.ValidateContext(context);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Fact]
    public void ValidateContext_NegativeCompletedTick_ReturnsValidationFailed()
    {
        SnapshotContext context = new(World, -1, 7, RuntimeVersion, ContentSetHash);

        Result<Unit> result = SnapshotContractValidator.ValidateContext(context);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Fact]
    public void ValidateContext_NegativeSnapshotGeneration_ReturnsValidationFailed()
    {
        SnapshotContext context = new(World, 42, -1, RuntimeVersion, ContentSetHash);

        Result<Unit> result = SnapshotContractValidator.ValidateContext(context);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void ValidateContext_BlankRuntimeVersion_ReturnsValidationFailed(string? runtimeVersion)
    {
        SnapshotContext context = new(World, 42, 7, runtimeVersion!, ContentSetHash);

        Result<Unit> result = SnapshotContractValidator.ValidateContext(context);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void ValidateContext_BlankContentSetHash_ReturnsValidationFailed(string? contentSetHash)
    {
        SnapshotContext context = new(World, 42, 7, RuntimeVersion, contentSetHash!);

        Result<Unit> result = SnapshotContractValidator.ValidateContext(context);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Fact]
    public void ValidateChunk_ValidChunk_ReturnsSuccess()
    {
        Result<Unit> result = SnapshotContractValidator.ValidateChunk(Chunk());

        Assert.True(result.IsSuccess);
        Assert.Equal(Unit.Value, result.Value);
    }

    [Fact]
    public void ValidateChunk_OptionalChunk_ReturnsSuccess()
    {
        SnapshotChunk chunk = Chunk(required: false);

        Result<Unit> result = SnapshotContractValidator.ValidateChunk(chunk);

        Assert.True(result.IsSuccess);
    }

    [Fact]
    public void ValidateChunk_NullChunk_ReturnsInvalidArgument()
    {
        Result<Unit> result = SnapshotContractValidator.ValidateChunk(null!);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.InvalidArgument, result.Error.Code);
    }

    [Fact]
    public void ValidateChunk_DefaultFields_ReturnsValidationFailed()
    {
        SnapshotChunk chunk = new(default, default, 0, null!, false, default, null!);

        Result<Unit> result = SnapshotContractValidator.ValidateChunk(chunk);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void ValidateChunk_BlankChunkId_ReturnsValidationFailed(string? chunkId)
    {
        SnapshotChunk chunk = Chunk() with { ChunkId = new SnapshotChunkId(chunkId!) };

        Result<Unit> result = SnapshotContractValidator.ValidateChunk(chunk);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void ValidateChunk_BlankSchemaId_ReturnsValidationFailed(string? schema)
    {
        SnapshotChunk chunk = Chunk() with { Schema = new SchemaId(schema!) };

        Result<Unit> result = SnapshotContractValidator.ValidateChunk(chunk);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void ValidateChunk_NonPositiveSchemaVersion_ReturnsValidationFailed(int schemaVersion)
    {
        SnapshotChunk chunk = Chunk(schemaVersion: schemaVersion);

        Result<Unit> result = SnapshotContractValidator.ValidateChunk(chunk);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void ValidateChunk_BlankOwnerModuleId_ReturnsValidationFailed(string? ownerModuleId)
    {
        SnapshotChunk chunk = Chunk() with { OwnerModuleId = ownerModuleId! };

        Result<Unit> result = SnapshotContractValidator.ValidateChunk(chunk);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Fact]
    public void ValidateChunk_EmptyPayload_ReturnsValidationFailed()
    {
        SnapshotChunk chunk = Chunk() with { Payload = ReadOnlyMemory<byte>.Empty };

        Result<Unit> result = SnapshotContractValidator.ValidateChunk(chunk);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void ValidateChunk_BlankChecksum_ReturnsValidationFailed(string? checksum)
    {
        SnapshotChunk chunk = Chunk() with { Checksum = checksum! };

        Result<Unit> result = SnapshotContractValidator.ValidateChunk(chunk);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Fact]
    public void ValidateChunks_ValidDistinctChunks_ReturnsSuccess()
    {
        SnapshotChunk[] chunks =
        [
            Chunk(),
            Chunk(chunkId: "chunk.b", schema: "gsr.test.schema.b", ownerModuleId: "gsr.test.other"),
        ];

        Result<Unit> result = SnapshotContractValidator.ValidateChunks(chunks);

        Assert.True(result.IsSuccess);
        Assert.Equal(Unit.Value, result.Value);
    }

    [Fact]
    public void ValidateChunks_EmptyList_ReturnsSuccess()
    {
        Result<Unit> result = SnapshotContractValidator.ValidateChunks([]);

        Assert.True(result.IsSuccess);
    }

    [Fact]
    public void ValidateChunks_NullList_ReturnsInvalidArgument()
    {
        Result<Unit> result = SnapshotContractValidator.ValidateChunks(null!);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.InvalidArgument, result.Error.Code);
    }

    [Fact]
    public void ValidateChunks_NullElement_ReturnsInvalidArgument()
    {
        SnapshotChunk[] chunks = [Chunk(), null!];

        Result<Unit> result = SnapshotContractValidator.ValidateChunks(chunks);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.InvalidArgument, result.Error.Code);
    }

    [Fact]
    public void ValidateChunks_InvalidElement_ReturnsValidationFailed()
    {
        SnapshotChunk[] chunks = [Chunk(), Chunk(chunkId: "chunk.b", schemaVersion: 0)];

        Result<Unit> result = SnapshotContractValidator.ValidateChunks(chunks);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Fact]
    public void ValidateChunks_DuplicateChunkId_ReturnsDuplicateIdentity()
    {
        SnapshotChunk[] chunks =
        [
            Chunk(chunkId: "chunk.a", schema: "gsr.test.schema.a"),
            Chunk(chunkId: "chunk.a", schema: "gsr.test.schema.b"),
        ];

        Result<Unit> result = SnapshotContractValidator.ValidateChunks(chunks);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.DuplicateIdentity, result.Error.Code);
    }

    [Fact]
    public void ValidateChunks_DuplicateSchemaIdAcrossDifferentChunks_ReturnsDuplicateIdentity()
    {
        SnapshotChunk[] chunks =
        [
            Chunk(chunkId: "chunk.a", schema: "gsr.test.schema"),
            Chunk(chunkId: "chunk.b", schema: "gsr.test.schema", ownerModuleId: "gsr.test.other"),
        ];

        Result<Unit> result = SnapshotContractValidator.ValidateChunks(chunks);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.DuplicateIdentity, result.Error.Code);
    }

    [Fact]
    public void ValidateChunks_SameOwnerDifferentSchemas_ReturnsSuccess()
    {
        SnapshotChunk[] chunks =
        [
            Chunk(chunkId: "chunk.a", schema: "gsr.test.schema.a"),
            Chunk(chunkId: "chunk.b", schema: "gsr.test.schema.b"),
        ];

        Result<Unit> result = SnapshotContractValidator.ValidateChunks(chunks);

        Assert.True(result.IsSuccess);
    }

    [Fact]
    public void ValidateChunksWithRequiredSchemas_RequiredChunkPresent_ReturnsSuccess()
    {
        SnapshotChunk[] chunks = [Chunk(required: true)];

        Result<Unit> result = SnapshotContractValidator.ValidateChunks(
            chunks,
            [new SchemaId("gsr.test.schema")]);

        Assert.True(result.IsSuccess);
        Assert.Equal(Unit.Value, result.Value);
    }

    [Fact]
    public void ValidateChunksWithRequiredSchemas_RequiredChunkMissing_ReturnsValidationFailed()
    {
        SnapshotChunk[] chunks = [Chunk(chunkId: "chunk.b", schema: "gsr.test.schema.b")];

        Result<Unit> result = SnapshotContractValidator.ValidateChunks(
            chunks,
            [new SchemaId("gsr.test.schema")]);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
        Assert.Contains("missing", result.Error.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void ValidateChunksWithRequiredSchemas_ChunkNotMarkedRequired_ReturnsValidationFailed()
    {
        SnapshotChunk[] chunks = [Chunk(required: false)];

        Result<Unit> result = SnapshotContractValidator.ValidateChunks(
            chunks,
            [new SchemaId("gsr.test.schema")]);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Fact]
    public void ValidateChunksWithRequiredSchemas_ChunksNull_ReturnsInvalidArgument()
    {
        Result<Unit> result = SnapshotContractValidator.ValidateChunks(
            null!,
            [new SchemaId("gsr.test.schema")]);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.InvalidArgument, result.Error.Code);
    }

    [Fact]
    public void ValidateChunksWithRequiredSchemas_RequiredListNull_ReturnsInvalidArgument()
    {
        Result<Unit> result = SnapshotContractValidator.ValidateChunks([Chunk()], null!);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.InvalidArgument, result.Error.Code);
    }

    [Fact]
    public void ValidateChunksWithRequiredSchemas_DefaultRequiredSchema_ReturnsValidationFailed()
    {
        Result<Unit> result = SnapshotContractValidator.ValidateChunks([Chunk()], [default]);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Fact]
    public void ValidateChunksWithRequiredSchemas_DuplicateRequiredSchema_ReturnsValidationFailed()
    {
        SchemaId schema = new("gsr.test.schema");

        Result<Unit> result = SnapshotContractValidator.ValidateChunks([Chunk()], [schema, schema]);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Fact]
    public void ValidateChunksWithRequiredSchemas_OneOfMultipleRequiredMissing_ReturnsValidationFailed()
    {
        SnapshotChunk[] chunks = [Chunk(required: true)];

        Result<Unit> result = SnapshotContractValidator.ValidateChunks(
            chunks,
            [new SchemaId("gsr.test.schema"), new SchemaId("gsr.test.schema.missing")]);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Fact]
    public void ValidateChunksWithRequiredSchemas_RequiredSchemasEmpty_ReturnsSuccess()
    {
        Result<Unit> result = SnapshotContractValidator.ValidateChunks([Chunk()], []);

        Assert.True(result.IsSuccess);
    }

    private static SnapshotContext Context()
    {
        return new SnapshotContext(World, 42, 7, RuntimeVersion, ContentSetHash);
    }

    private static SnapshotChunk Chunk(
        string chunkId = "chunk.a",
        string schema = "gsr.test.schema",
        int schemaVersion = 3,
        string ownerModuleId = "gsr.test.module",
        bool required = true,
        byte[]? payload = null,
        string checksum = "sha256:chunk")
    {
        return new SnapshotChunk(
            new SnapshotChunkId(chunkId),
            new SchemaId(schema),
            schemaVersion,
            ownerModuleId,
            required,
            new ReadOnlyMemory<byte>(payload ?? [1, 2, 3]),
            checksum);
    }
}
