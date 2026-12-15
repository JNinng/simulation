using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text;
using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Results;
using Gsr.Abstractions.Serialization;
using Gsr.Persistence.Contracts;
using Gsr.Persistence.Json;
using Xunit;

namespace Gsr.Persistence.UnitTests.Capture;

public sealed class SnapshotEnvelopeAndContractTests
{
    private const string ContractsNamespace = "Gsr.Persistence.Contracts";

    [Fact]
    public void ApiPersist002Types_AllUsePersistenceContractsNamespace()
    {
        Type[] types =
        [
            typeof(SnapshotHeader),
            typeof(SnapshotManifest),
            typeof(ISnapshotStore),
            typeof(ISnapshotCodec),
            typeof(IMigrationStep),
            typeof(RestoreOptions),
            typeof(OpaqueRecord),
        ];

        Assert.All(types, type => Assert.Equal(ContractsNamespace, type.Namespace));
    }

    [Fact]
    public void SnapshotHeader_PublicProperties_MatchApiPersist002()
    {
        PropertyInfo[] properties = GetOrderedProperties(typeof(SnapshotHeader));

        Assert.Equal(
            new[]
            {
                "CompletedTick",
                "ContentSetHash",
                "DeterminismProfile",
                "FormatVersion",
                "RuntimeVersion",
                "SnapshotGeneration",
                "WorldId",
            },
            properties.Select(property => property.Name).ToArray());
        Assert.Equal(
            new[]
            {
                typeof(long),
                typeof(string),
                typeof(string),
                typeof(int),
                typeof(string),
                typeof(long),
                typeof(WorldId),
            },
            properties.Select(property => property.PropertyType).ToArray());
        AssertSealedClass(typeof(SnapshotHeader));
    }

    [Fact]
    public void SnapshotManifest_PublicProperties_MatchApiPersist002()
    {
        PropertyInfo[] properties = GetOrderedProperties(typeof(SnapshotManifest));

        Assert.Equal(
            new[] { "AggregateChecksum", "Chunks", "Header" },
            properties.Select(property => property.Name).ToArray());
        Assert.Equal(
            new[] { typeof(string), typeof(IReadOnlyList<SnapshotChunk>), typeof(SnapshotHeader) },
            properties.Select(property => property.PropertyType).ToArray());
        AssertSealedClass(typeof(SnapshotManifest));
    }

    [Fact]
    public void RestoreOptions_PublicProperties_MatchApiPersist002()
    {
        PropertyInfo[] properties = GetOrderedProperties(typeof(RestoreOptions));

        Assert.Equal(
            new[]
            {
                "ExpectedContentSetHash",
                "ExpectedRuntimeVersion",
                "PreserveUnknownOptionalChunks",
                "RequireDeterminismProfileMatch",
            },
            properties.Select(property => property.Name).ToArray());
        Assert.Equal(
            new[] { typeof(string), typeof(string), typeof(bool), typeof(bool) },
            properties.Select(property => property.PropertyType).ToArray());
        AssertSealedClass(typeof(RestoreOptions));
    }

    [Fact]
    public void OpaqueRecord_PublicProperties_MatchApiPersist002()
    {
        PropertyInfo[] properties = GetOrderedProperties(typeof(OpaqueRecord));

        Assert.Equal(
            new[] { "Checksum", "Owner", "OwnerModuleId", "RawPayload", "Required", "Schema", "SchemaVersion" },
            properties.Select(property => property.Name).ToArray());
        Assert.Equal(
            new[]
            {
                typeof(string),
                typeof(ObjectRef?),
                typeof(string),
                typeof(ReadOnlyMemory<byte>),
                typeof(bool),
                typeof(SchemaId),
                typeof(int),
            },
            properties.Select(property => property.PropertyType).ToArray());
        AssertSealedClass(typeof(OpaqueRecord));
    }

    [Theory]
    [InlineData(typeof(SnapshotHeader))]
    [InlineData(typeof(SnapshotManifest))]
    [InlineData(typeof(RestoreOptions))]
    [InlineData(typeof(OpaqueRecord))]
    public void ApiPersist002Dto_PublicProperties_AreInitOnly(Type type)
    {
        PropertyInfo[] properties = type.GetProperties(BindingFlags.Public | BindingFlags.Instance);

        Assert.All(properties, property =>
        {
            MethodInfo? setter = property.SetMethod;
            Assert.NotNull(setter);
            Assert.Contains(typeof(IsExternalInit), setter.ReturnParameter.GetRequiredCustomModifiers());
        });
    }

    [Fact]
    public void ISnapshotStore_PublicShape_MatchesApiPersist002()
    {
        Type type = typeof(ISnapshotStore);

        MethodInfo write = type.GetMethod("WriteAtomically")!;
        Assert.Equal(typeof(Result<Unit>), write.ReturnType);
        ParameterInfo writeParameter = Assert.Single(write.GetParameters());
        Assert.Equal(typeof(SnapshotManifest), writeParameter.ParameterType);

        MethodInfo read = type.GetMethod("ReadLatest")!;
        Assert.Equal(typeof(Result<SnapshotManifest>), read.ReturnType);
        ParameterInfo readParameter = Assert.Single(read.GetParameters());
        Assert.Equal(typeof(WorldId), readParameter.ParameterType);
    }

    [Fact]
    public void ISnapshotCodec_PublicShape_MatchesApiPersist002()
    {
        Type type = typeof(ISnapshotCodec);

        MethodInfo encode = type.GetMethod("Encode")!;
        Assert.True(encode.IsGenericMethodDefinition);
        Type dtoParameter = Assert.Single(encode.GetGenericArguments());
        Assert.Equal(typeof(byte[]), encode.ReturnType);
        ParameterInfo[] encodeParameters = encode.GetParameters();
        Assert.Equal(3, encodeParameters.Length);
        Assert.Equal(typeof(SchemaId), encodeParameters[0].ParameterType);
        Assert.Equal(typeof(int), encodeParameters[1].ParameterType);
        Assert.Equal(dtoParameter, encodeParameters[2].ParameterType);

        MethodInfo decode = type.GetMethod("Decode")!;
        Assert.True(decode.IsGenericMethodDefinition);
        Type decodeDtoParameter = Assert.Single(decode.GetGenericArguments());
        Assert.Equal(typeof(Result<>).MakeGenericType(decodeDtoParameter), decode.ReturnType);
        ParameterInfo[] decodeParameters = decode.GetParameters();
        Assert.Equal(3, decodeParameters.Length);
        Assert.Equal(typeof(SchemaId), decodeParameters[0].ParameterType);
        Assert.Equal(typeof(int), decodeParameters[1].ParameterType);
        Assert.Equal(typeof(ReadOnlyMemory<byte>), decodeParameters[2].ParameterType);
    }

    [Fact]
    public void IMigrationStep_PublicShape_MatchesApiPersist002()
    {
        Type type = typeof(IMigrationStep);

        Assert.Equal(typeof(SchemaId), type.GetProperty("Schema")!.PropertyType);
        Assert.Equal(typeof(int), type.GetProperty("FromVersion")!.PropertyType);
        Assert.Equal(typeof(int), type.GetProperty("ToVersion")!.PropertyType);

        MethodInfo migrate = type.GetMethod("Migrate")!;
        Assert.Equal(typeof(Result<ReadOnlyMemory<byte>>), migrate.ReturnType);
        ParameterInfo parameter = Assert.Single(migrate.GetParameters());
        Assert.Equal(typeof(ReadOnlyMemory<byte>), parameter.ParameterType);
    }

    [Fact]
    public void SnapshotChecksum_ComputeChunkChecksum_ReturnsCanonicalPrefixAndLowercaseHex()
    {
        string checksum = SnapshotChecksum.ComputeChunkChecksum(new byte[] { 1, 2, 3 });

        Assert.Equal("sha256:039058c6f2c0cb492c533b0a4d14ef77cc0f78abccced5287d84a1a2011cfb81", checksum);
    }

    [Fact]
    public void SerializeManifest_ValidManifest_EncodesPayloadAsBase64AndIncludesChunkFields()
    {
        byte[] payload = [1, 2, 3, 4];
        SnapshotChunk chunk = CaptureTestSupport.Chunk(
            "gsr.alpha",
            "chunk.a",
            "gsr.schema.a",
            2,
            payload,
            required: true);
        SnapshotManifest manifest = CaptureTestSupport.Manifest(chunks: [chunk]);

        string json = CaptureTestSupport.AsUtf8(SnapshotEnvelopeSerializer.SerializeManifest(manifest));

        Assert.Contains("\"formatVersion\":1", json, StringComparison.Ordinal);
        Assert.Contains("\"completedTick\":42", json, StringComparison.Ordinal);
        Assert.Contains("\"snapshotGeneration\":7", json, StringComparison.Ordinal);
        Assert.Contains("\"runtimeVersion\":\"0.1.0\"", json, StringComparison.Ordinal);
        Assert.Contains("\"contentSetHash\":\"sha256:content-set\"", json, StringComparison.Ordinal);
        Assert.Contains("\"determinismProfile\":\"gsr.local-deterministic.v1\"", json, StringComparison.Ordinal);
        Assert.Contains("\"chunkId\":\"chunk.a\"", json, StringComparison.Ordinal);
        Assert.Contains("\"schema\":\"gsr.schema.a\"", json, StringComparison.Ordinal);
        Assert.Contains("\"schemaVersion\":2", json, StringComparison.Ordinal);
        Assert.Contains("\"ownerModuleId\":\"gsr.alpha\"", json, StringComparison.Ordinal);
        Assert.Contains("\"required\":true", json, StringComparison.Ordinal);
        Assert.Contains("\"payloadLength\":4", json, StringComparison.Ordinal);
        Assert.Contains("\"payload\":\"" + Convert.ToBase64String(payload) + "\"", json, StringComparison.Ordinal);
        Assert.Contains("\"checksum\":\"" + chunk.Checksum + "\"", json, StringComparison.Ordinal);
        Assert.Contains("\"aggregateChecksum\":\"" + manifest.AggregateChecksum + "\"", json, StringComparison.Ordinal);
    }

    [Fact]
    public void DeserializeManifest_ValidEnvelope_RoundTripsAllFieldsAndPayloadBytes()
    {
        byte[] firstPayload = [1, 2, 3];
        byte[] secondPayload = [9, 8, 7, 6];
        SnapshotChunk first = CaptureTestSupport.Chunk(
            "gsr.alpha",
            "chunk.a",
            "gsr.schema.a",
            2,
            firstPayload,
            required: true);
        SnapshotChunk second = CaptureTestSupport.Chunk(
            "gsr.beta",
            "chunk.b",
            "gsr.schema.b",
            1,
            secondPayload,
            required: false);
        SnapshotManifest manifest = CaptureTestSupport.Manifest(chunks: [first, second]);
        byte[] encoded = SnapshotEnvelopeSerializer.SerializeManifest(manifest);

        Result<SnapshotManifest> decoded = SnapshotEnvelopeSerializer.DeserializeManifest(
            new ReadOnlyMemory<byte>(encoded));

        Assert.True(decoded.IsSuccess);
        Assert.Equal(manifest.Header, decoded.Value.Header);
        Assert.Equal(manifest.AggregateChecksum, decoded.Value.AggregateChecksum);
        Assert.Equal(2, decoded.Value.Chunks.Count);
        Assert.Equal(first.ChunkId, decoded.Value.Chunks[0].ChunkId);
        Assert.Equal(first.Schema, decoded.Value.Chunks[0].Schema);
        Assert.Equal(first.SchemaVersion, decoded.Value.Chunks[0].SchemaVersion);
        Assert.Equal(first.OwnerModuleId, decoded.Value.Chunks[0].OwnerModuleId);
        Assert.Equal(first.Required, decoded.Value.Chunks[0].Required);
        Assert.Equal(first.Checksum, decoded.Value.Chunks[0].Checksum);
        Assert.Equal(firstPayload, decoded.Value.Chunks[0].Payload.ToArray());
        Assert.Equal(secondPayload, decoded.Value.Chunks[1].Payload.ToArray());
        Assert.False(decoded.Value.Chunks[1].Required);
    }

    [Fact]
    public void SerializeManifest_InvalidAggregateChecksum_ThrowsInvalidOperationException()
    {
        SnapshotManifest manifest = CaptureTestSupport.SingleChunkManifest();
        SnapshotManifest invalid = CaptureTestSupport.MutateAggregate(manifest, new string('0', 64));

        Assert.Throws<InvalidOperationException>(() => SnapshotEnvelopeSerializer.SerializeManifest(invalid));
    }

    [Fact]
    public void SerializeManifest_NullManifest_ThrowsArgumentNullException()
    {
        Assert.Throws<ArgumentNullException>(() => SnapshotEnvelopeSerializer.SerializeManifest(null!));
    }

    [Fact]
    public void DeserializeManifest_EmptyPayload_ReturnsCorruptData()
    {
        Result<SnapshotManifest> result = SnapshotEnvelopeSerializer.DeserializeManifest(ReadOnlyMemory<byte>.Empty);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.CorruptData, result.Error.Code);
    }

    [Theory]
    [InlineData("{")]
    [InlineData("null")]
    [InlineData("not-json")]
    [InlineData("{}")]
    public void DeserializeManifest_InvalidEnvelopeJson_ReturnsCorruptData(string json)
    {
        Result<SnapshotManifest> result = SnapshotEnvelopeSerializer.DeserializeManifest(
            new ReadOnlyMemory<byte>(Encoding.UTF8.GetBytes(json)));

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.CorruptData, result.Error.Code);
    }

    [Fact]
    public void DeserializeManifest_PayloadLengthMismatch_ReturnsCorruptData()
    {
        SnapshotManifest manifest = CaptureTestSupport.SingleChunkManifest(payload: [1, 2, 3, 4]);
        string json = CaptureTestSupport.AsUtf8(SnapshotEnvelopeSerializer.SerializeManifest(manifest));
        byte[] tampered = CaptureTestSupport.Utf8(
            json.Replace("\"payloadLength\":4", "\"payloadLength\":5", StringComparison.Ordinal));

        Result<SnapshotManifest> result = SnapshotEnvelopeSerializer.DeserializeManifest(
            new ReadOnlyMemory<byte>(tampered));

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.CorruptData, result.Error.Code);
    }

    [Fact]
    public void DeserializeManifest_CorruptChunkChecksum_ReturnsCorruptData()
    {
        SnapshotManifest manifest = CaptureTestSupport.SingleChunkManifest(payload: [1, 2, 3, 4]);
        string json = CaptureTestSupport.AsUtf8(SnapshotEnvelopeSerializer.SerializeManifest(manifest));
        string tampered = json.Replace(
            manifest.Chunks[0].Checksum,
            "sha256:" + new string('0', 64),
            StringComparison.Ordinal);
        Assert.NotEqual(json, tampered);

        Result<SnapshotManifest> result = SnapshotEnvelopeSerializer.DeserializeManifest(
            new ReadOnlyMemory<byte>(CaptureTestSupport.Utf8(tampered)));

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.CorruptData, result.Error.Code);
    }

    [Fact]
    public void SerializeHeader_ValidHeader_RoundTripsFields()
    {
        SnapshotHeader header = CaptureTestSupport.Header();

        byte[] encoded = SnapshotEnvelopeSerializer.SerializeHeader(header);
        Result<SnapshotHeader> decoded = SnapshotEnvelopeSerializer.DeserializeHeader(new ReadOnlyMemory<byte>(encoded));

        Assert.True(decoded.IsSuccess);
        Assert.Equal(header, decoded.Value);
    }

    [Fact]
    public void DeserializeHeader_EmptyPayload_ReturnsCorruptData()
    {
        Result<SnapshotHeader> result = SnapshotEnvelopeSerializer.DeserializeHeader(ReadOnlyMemory<byte>.Empty);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.CorruptData, result.Error.Code);
    }

    [Fact]
    public void SerializeChunk_ValidChunk_RoundTripsFieldsAndBase64Payload()
    {
        byte[] payload = [5, 6, 7];
        SnapshotChunk chunk = CaptureTestSupport.Chunk(
            "gsr.alpha",
            "chunk.a",
            "gsr.schema.a",
            3,
            payload,
            required: false);

        byte[] encoded = SnapshotEnvelopeSerializer.SerializeChunk(chunk);
        string json = CaptureTestSupport.AsUtf8(encoded);
        Result<SnapshotChunk> decoded = SnapshotEnvelopeSerializer.DeserializeChunk(new ReadOnlyMemory<byte>(encoded));

        Assert.Contains("\"payload\":\"" + Convert.ToBase64String(payload) + "\"", json, StringComparison.Ordinal);
        Assert.True(decoded.IsSuccess);
        Assert.Equal(chunk.ChunkId, decoded.Value.ChunkId);
        Assert.Equal(chunk.Schema, decoded.Value.Schema);
        Assert.Equal(chunk.SchemaVersion, decoded.Value.SchemaVersion);
        Assert.Equal(chunk.OwnerModuleId, decoded.Value.OwnerModuleId);
        Assert.Equal(chunk.Required, decoded.Value.Required);
        Assert.Equal(payload, decoded.Value.Payload.ToArray());
        Assert.Equal(chunk.Checksum, decoded.Value.Checksum);
    }

    [Fact]
    public void DeserializeChunk_InvalidBase64Payload_ReturnsCorruptData()
    {
        const string json =
            "{\"chunkId\":\"chunk.a\",\"schema\":\"gsr.schema.a\",\"schemaVersion\":1," +
            "\"ownerModuleId\":\"gsr.alpha\",\"required\":true,\"payloadLength\":4," +
            "\"payload\":\"@@not-base64@@\",\"checksum\":\"sha256:abc\"}";

        Result<SnapshotChunk> result = SnapshotEnvelopeSerializer.DeserializeChunk(
            new ReadOnlyMemory<byte>(Encoding.UTF8.GetBytes(json)));

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.CorruptData, result.Error.Code);
    }

    [Fact]
    public void SerializeOpaqueRecord_WithOwner_RoundTripsAndEncodesPayloadBase64()
    {
        ObjectRef owner = ObjectRef.Create(
            CaptureTestSupport.World,
            ObjectKindId.Create("gsr.test.kind").Value,
            new StableId(5, 6)).Value;
        byte[] raw = [11, 12, 13];
        OpaqueRecord record = new(
            new SchemaId("gsr.mod.opaque"),
            2,
            "gsr.mod",
            owner,
            true,
            new ReadOnlyMemory<byte>(raw),
            SnapshotChecksum.ComputeChunkChecksum(raw));

        byte[] encoded = SnapshotEnvelopeSerializer.SerializeOpaqueRecord(record);
        string json = CaptureTestSupport.AsUtf8(encoded);
        Result<OpaqueRecord> decoded = SnapshotEnvelopeSerializer.DeserializeOpaqueRecord(
            new ReadOnlyMemory<byte>(encoded));

        Assert.Contains("\"rawPayload\":\"" + Convert.ToBase64String(raw) + "\"", json, StringComparison.Ordinal);
        Assert.True(decoded.IsSuccess);
        Assert.Equal(record.Schema, decoded.Value.Schema);
        Assert.Equal(record.SchemaVersion, decoded.Value.SchemaVersion);
        Assert.Equal(record.OwnerModuleId, decoded.Value.OwnerModuleId);
        Assert.Equal(record.Owner, decoded.Value.Owner);
        Assert.Equal(record.Required, decoded.Value.Required);
        Assert.Equal(raw, decoded.Value.RawPayload.ToArray());
        Assert.Equal(record.Checksum, decoded.Value.Checksum);
    }

    [Fact]
    public void SerializeOpaqueRecord_WithoutOwner_RoundTripsNullOwner()
    {
        byte[] raw = [1, 2];
        OpaqueRecord record = new(
            new SchemaId("gsr.mod.opaque"),
            1,
            "gsr.mod",
            null,
            false,
            new ReadOnlyMemory<byte>(raw),
            SnapshotChecksum.ComputeChunkChecksum(raw));

        byte[] encoded = SnapshotEnvelopeSerializer.SerializeOpaqueRecord(record);
        Result<OpaqueRecord> decoded = SnapshotEnvelopeSerializer.DeserializeOpaqueRecord(
            new ReadOnlyMemory<byte>(encoded));

        Assert.True(decoded.IsSuccess);
        Assert.Null(decoded.Value.Owner);
        Assert.Equal(raw, decoded.Value.RawPayload.ToArray());
    }

    [Fact]
    public void DeserializeOpaqueRecord_CorruptJson_ReturnsCorruptData()
    {
        Result<OpaqueRecord> result = SnapshotEnvelopeSerializer.DeserializeOpaqueRecord(
            new ReadOnlyMemory<byte>(Encoding.UTF8.GetBytes("{")));

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.CorruptData, result.Error.Code);
    }

    [Fact]
    public void SerializeRestoreOptions_ValidOptions_RoundTripsFields()
    {
        RestoreOptions options = new(true, "runtime-1", "sha256:content", true);

        byte[] encoded = SnapshotEnvelopeSerializer.SerializeRestoreOptions(options);
        Result<RestoreOptions> decoded = SnapshotEnvelopeSerializer.DeserializeRestoreOptions(
            new ReadOnlyMemory<byte>(encoded));

        Assert.True(decoded.IsSuccess);
        Assert.Equal(options, decoded.Value);
    }

    [Fact]
    public void DeserializeRestoreOptions_MissingStringFields_ReturnsCorruptData()
    {
        Result<RestoreOptions> result = SnapshotEnvelopeSerializer.DeserializeRestoreOptions(
            new ReadOnlyMemory<byte>(Encoding.UTF8.GetBytes("{}")));

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.CorruptData, result.Error.Code);
    }

    private static PropertyInfo[] GetOrderedProperties(Type type)
    {
        return type.GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .OrderBy(property => property.Name, StringComparer.Ordinal)
            .ToArray();
    }

    private static void AssertSealedClass(Type type)
    {
        Assert.True(type.IsSealed);
        Assert.False(type.IsValueType);
    }
}
