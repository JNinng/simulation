using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Gsr.Abstractions.Results;
using Gsr.Abstractions.Serialization;
using Gsr.Persistence.Contracts;
using Gsr.Persistence.Json;
using Xunit;

namespace Gsr.Persistence.UnitTests.Capture;

public sealed class JsonSnapshotCodecTests
{
    private static readonly SchemaId DtoSchema = new("gsr.test.dto");
    private static readonly SchemaId LargeSchema = new("gsr.test.large");

    [Fact]
    public void JsonSnapshotCodec_ImplementsSnapshotCodecContract()
    {
        JsonSnapshotCodec codec = new();

        Assert.IsAssignableFrom<ISnapshotCodec>(codec);
    }

    [Fact]
    public void Register_WithSourceGenTypeInfo_RoundTripsDto()
    {
        JsonSnapshotCodec codec = new();
        codec.Register<TestSnapshotDto>(DtoSchema, 2, CaptureTestJsonContext.Default.TestSnapshotDto);
        TestSnapshotDto dto = new("alpha", 3, ["x", "y"]);

        byte[] payload = codec.Encode(DtoSchema, 2, dto);
        Result<TestSnapshotDto> decoded = codec.Decode<TestSnapshotDto>(DtoSchema, 2, payload);

        Assert.True(decoded.IsSuccess);
        AssertTestDtoEqual(dto, decoded.Value);
    }

    [Fact]
    public void Register_WithJsonSerializerContextConstructor_RoundTripsDto()
    {
        JsonSnapshotCodec codec = new(CaptureTestJsonContext.Default);
        codec.Register<TestSnapshotDto>(DtoSchema, 1);
        TestSnapshotDto dto = new("beta", 9, ["z"]);

        byte[] payload = codec.Encode(DtoSchema, 1, dto);
        Result<TestSnapshotDto> decoded = codec.Decode<TestSnapshotDto>(DtoSchema, 1, payload);

        Assert.True(decoded.IsSuccess);
        AssertTestDtoEqual(dto, decoded.Value);
    }

    [Fact]
    public void Register_WithOptionsTypeInfoResolver_RoundTripsDto()
    {
        JsonSerializerOptions options = new() { TypeInfoResolver = CaptureTestJsonContext.Default };
        JsonSnapshotCodec codec = new(options);
        codec.Register<TestSnapshotDto>(DtoSchema, 1);
        TestSnapshotDto dto = new("gamma", 4, ["a"]);

        byte[] payload = codec.Encode(DtoSchema, 1, dto);
        Result<TestSnapshotDto> decoded = codec.Decode<TestSnapshotDto>(DtoSchema, 1, payload);

        Assert.True(decoded.IsSuccess);
        AssertTestDtoEqual(dto, decoded.Value);
    }

    [Fact]
    public void Register_WithContextOverload_RoundTripsDto()
    {
        JsonSnapshotCodec codec = new();
        codec.Register<TestSnapshotDto>(DtoSchema, 1, CaptureTestJsonContext.Default);
        TestSnapshotDto dto = new("delta", 5, ["b"]);

        byte[] payload = codec.Encode(DtoSchema, 1, dto);
        Result<TestSnapshotDto> decoded = codec.Decode<TestSnapshotDto>(DtoSchema, 1, payload);

        Assert.True(decoded.IsSuccess);
        AssertTestDtoEqual(dto, decoded.Value);
    }

    [Fact]
    public void Encode_LargeDtoOverOneMegabyte_RoundTripsExactBytes()
    {
        JsonSnapshotCodec codec = new(CaptureTestJsonContext.Default);
        codec.Register<LargeSnapshotDto>(LargeSchema, 1);
        byte[] data = CaptureTestSupport.LargePayload(1_100_000);
        LargeSnapshotDto dto = new("large-payload", data.Length, data);

        byte[] payload = codec.Encode(LargeSchema, 1, dto);
        Result<LargeSnapshotDto> decoded = codec.Decode<LargeSnapshotDto>(LargeSchema, 1, payload);

        Assert.True(payload.Length > 1_000_000);
        Assert.True(decoded.IsSuccess);
        Assert.Equal("large-payload", decoded.Value.Id);
        Assert.Equal(data.Length, decoded.Value.Length);
        Assert.Equal(data, decoded.Value.Data);
    }

    [Fact]
    public void Encode_SameDtoTwice_ProducesIdenticalUtf8BytesWithoutBom()
    {
        JsonSnapshotCodec codec = new(CaptureTestJsonContext.Default);
        codec.Register<TestSnapshotDto>(DtoSchema, 1);
        TestSnapshotDto dto = new("alpha", 3, ["a", "b"]);

        byte[] first = codec.Encode(DtoSchema, 1, dto);
        byte[] second = codec.Encode(DtoSchema, 1, dto);

        Assert.Equal(first, second);
        Assert.False(first.AsSpan().StartsWith(new byte[] { 0xEF, 0xBB, 0xBF }));
        Assert.Equal("{\"name\":\"alpha\",\"count\":3,\"tags\":[\"a\",\"b\"]}", Encoding.UTF8.GetString(first));
    }

    [Fact]
    public void Encode_InputDto_IsNotMutated()
    {
        JsonSnapshotCodec codec = new(CaptureTestJsonContext.Default);
        codec.Register<TestSnapshotDto>(DtoSchema, 1);
        string[] tags = ["x", "y"];
        TestSnapshotDto dto = new("alpha", 3, tags);

        _ = codec.Encode(DtoSchema, 1, dto);

        Assert.Equal("alpha", dto.Name);
        Assert.Equal(3, dto.Count);
        Assert.Equal(new[] { "x", "y" }, dto.Tags);
        Assert.Same(tags, dto.Tags);
    }

    [Fact]
    public void Decode_ExternalBufferModifiedAfterDecode_ResultRemainsUnchanged()
    {
        JsonSnapshotCodec codec = new(CaptureTestJsonContext.Default);
        codec.Register<LargeSnapshotDto>(LargeSchema, 1);
        byte[] data = CaptureTestSupport.LargePayload(2048);
        byte[] encoded = codec.Encode(LargeSchema, 1, new LargeSnapshotDto("stable", data.Length, data));
        byte[] buffer = encoded.ToArray();

        Result<LargeSnapshotDto> decoded = codec.Decode<LargeSnapshotDto>(
            LargeSchema,
            1,
            new ReadOnlyMemory<byte>(buffer));
        Array.Fill(buffer, (byte)0);

        Assert.True(decoded.IsSuccess);
        Assert.Equal("stable", decoded.Value.Id);
        Assert.Equal(data, decoded.Value.Data);
    }

    [Fact]
    public void Decode_DoesNotMutateInputBuffer()
    {
        JsonSnapshotCodec codec = new(CaptureTestJsonContext.Default);
        codec.Register<TestSnapshotDto>(DtoSchema, 1);
        byte[] encoded = codec.Encode(DtoSchema, 1, new TestSnapshotDto("alpha", 3, ["a"]));
        byte[] snapshot = encoded.ToArray();

        _ = codec.Decode<TestSnapshotDto>(DtoSchema, 1, new ReadOnlyMemory<byte>(snapshot));

        Assert.Equal(encoded, snapshot);
    }

    [Fact]
    public void Decode_UnknownSchema_ReturnsNotFound()
    {
        JsonSnapshotCodec codec = new(CaptureTestJsonContext.Default);
        codec.Register<TestSnapshotDto>(DtoSchema, 1);
        byte[] payload = codec.Encode(DtoSchema, 1, new TestSnapshotDto("alpha", 3, ["a"]));

        Result<TestSnapshotDto> result = codec.Decode<TestSnapshotDto>(new SchemaId("gsr.test.unknown"), 1, payload);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.NotFound, result.Error.Code);
    }

    [Fact]
    public void Decode_UnknownVersion_ReturnsNotFound()
    {
        JsonSnapshotCodec codec = new(CaptureTestJsonContext.Default);
        codec.Register<TestSnapshotDto>(DtoSchema, 1);
        byte[] payload = codec.Encode(DtoSchema, 1, new TestSnapshotDto("alpha", 3, ["a"]));

        Result<TestSnapshotDto> result = codec.Decode<TestSnapshotDto>(DtoSchema, 2, payload);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.NotFound, result.Error.Code);
    }

    [Fact]
    public void Decode_RegisteredSchemaDifferentDtoType_ReturnsSchemaMismatch()
    {
        JsonSnapshotCodec codec = new(CaptureTestJsonContext.Default);
        codec.Register<TestSnapshotDto>(DtoSchema, 1);
        byte[] payload = codec.Encode(DtoSchema, 1, new TestSnapshotDto("alpha", 3, ["a"]));

        Result<OtherSnapshotDto> result = codec.Decode<OtherSnapshotDto>(DtoSchema, 1, payload);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.SchemaMismatch, result.Error.Code);
    }

    [Fact]
    public void Encode_UnregisteredSchema_ThrowsInvalidOperationException()
    {
        JsonSnapshotCodec codec = new(CaptureTestJsonContext.Default);

        Assert.Throws<InvalidOperationException>(() =>
            codec.Encode(DtoSchema, 1, new TestSnapshotDto("alpha", 3, ["a"])));
    }

    [Fact]
    public void Encode_UnregisteredVersion_ThrowsInvalidOperationException()
    {
        JsonSnapshotCodec codec = new(CaptureTestJsonContext.Default);
        codec.Register<TestSnapshotDto>(DtoSchema, 1);

        Assert.Throws<InvalidOperationException>(() =>
            codec.Encode(DtoSchema, 2, new TestSnapshotDto("alpha", 3, ["a"])));
    }

    [Fact]
    public void Encode_DifferentDtoType_ThrowsInvalidOperationException()
    {
        JsonSnapshotCodec codec = new(CaptureTestJsonContext.Default);
        codec.Register<TestSnapshotDto>(DtoSchema, 1);

        Assert.Throws<InvalidOperationException>(() =>
            codec.Encode(DtoSchema, 1, new OtherSnapshotDto(5)));
    }

    [Fact]
    public void Encode_EmptySchema_ThrowsArgumentException()
    {
        JsonSnapshotCodec codec = new(CaptureTestJsonContext.Default);

        Assert.Throws<ArgumentException>(() =>
            codec.Encode(new SchemaId(string.Empty), 1, new TestSnapshotDto("alpha", 3, ["a"])));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void Encode_NonPositiveVersion_ThrowsArgumentOutOfRangeException(int version)
    {
        JsonSnapshotCodec codec = new(CaptureTestJsonContext.Default);

        Assert.Throws<ArgumentOutOfRangeException>(() =>
            codec.Encode(DtoSchema, version, new TestSnapshotDto("alpha", 3, ["a"])));
    }

    [Fact]
    public void Encode_NullReferenceDto_ThrowsArgumentNullException()
    {
        JsonSnapshotCodec codec = new(CaptureTestJsonContext.Default);
        codec.Register<TestSnapshotDto>(DtoSchema, 1);

        Assert.Throws<ArgumentNullException>(() => codec.Encode<TestSnapshotDto>(DtoSchema, 1, null!));
    }

    [Fact]
    public void Decode_EmptyPayload_ReturnsCorruptData()
    {
        JsonSnapshotCodec codec = new(CaptureTestJsonContext.Default);
        codec.Register<TestSnapshotDto>(DtoSchema, 1);

        Result<TestSnapshotDto> result = codec.Decode<TestSnapshotDto>(DtoSchema, 1, ReadOnlyMemory<byte>.Empty);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.CorruptData, result.Error.Code);
    }

    [Theory]
    [InlineData("{")]
    [InlineData("not-json")]
    [InlineData("{\"name\":")]
    [InlineData("{\"name\":\"a\",\"count\":\"wrong\",\"tags\":[]}")]
    public void Decode_CorruptJson_ReturnsCorruptData(string json)
    {
        JsonSnapshotCodec codec = new(CaptureTestJsonContext.Default);
        codec.Register<TestSnapshotDto>(DtoSchema, 1);

        Result<TestSnapshotDto> result = codec.Decode<TestSnapshotDto>(
            DtoSchema,
            1,
            new ReadOnlyMemory<byte>(Encoding.UTF8.GetBytes(json)));

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.CorruptData, result.Error.Code);
    }

    [Fact]
    public void Decode_JsonNullLiteral_ReturnsCorruptData()
    {
        JsonSnapshotCodec codec = new(CaptureTestJsonContext.Default);
        codec.Register<TestSnapshotDto>(DtoSchema, 1);

        Result<TestSnapshotDto> result = codec.Decode<TestSnapshotDto>(
            DtoSchema,
            1,
            new ReadOnlyMemory<byte>(Encoding.UTF8.GetBytes("null")));

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.CorruptData, result.Error.Code);
    }

    [Fact]
    public void Register_DuplicateSchemaVersion_ThrowsInvalidOperationException()
    {
        JsonSnapshotCodec codec = new(CaptureTestJsonContext.Default);
        codec.Register<TestSnapshotDto>(DtoSchema, 1);

        Assert.Throws<InvalidOperationException>(() => codec.Register<TestSnapshotDto>(DtoSchema, 1));
    }

    [Fact]
    public void Register_EmptySchema_ThrowsArgumentException()
    {
        JsonSnapshotCodec codec = new(CaptureTestJsonContext.Default);

        Assert.Throws<ArgumentException>(() => codec.Register<TestSnapshotDto>(new SchemaId(string.Empty), 1));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void Register_NonPositiveVersion_ThrowsArgumentOutOfRangeException(int version)
    {
        JsonSnapshotCodec codec = new(CaptureTestJsonContext.Default);

        Assert.Throws<ArgumentOutOfRangeException>(() => codec.Register<TestSnapshotDto>(DtoSchema, version));
    }

    [Fact]
    public void Register_WithoutResolverOrTypeInfo_ThrowsInvalidOperationException()
    {
        JsonSnapshotCodec codec = new();

        Assert.Throws<InvalidOperationException>(() => codec.Register<TestSnapshotDto>(DtoSchema, 1));
    }

    [Fact]
    public void Register_TypeNotPresentInContext_ThrowsInvalidOperationException()
    {
        JsonSnapshotCodec codec = new(CaptureTestJsonContext.Default);

        Assert.Throws<InvalidOperationException>(() => codec.Register<UnregisteredDto>(DtoSchema, 1));
    }

    [Fact]
    public void Register_NullTypeInfo_ThrowsArgumentNullException()
    {
        JsonSnapshotCodec codec = new();

        Assert.Throws<ArgumentNullException>(() =>
            codec.Register<TestSnapshotDto>(DtoSchema, 1, (System.Text.Json.Serialization.Metadata.JsonTypeInfo<TestSnapshotDto>)null!));
    }

    [Fact]
    public void Register_NullContext_ThrowsArgumentNullException()
    {
        JsonSnapshotCodec codec = new();

        Assert.Throws<ArgumentNullException>(() =>
            codec.Register<TestSnapshotDto>(DtoSchema, 1, (JsonSerializerContext)null!));
    }

    [Fact]
    public void Register_MultipleVersionsForSameSchema_DecodesByRequestedVersion()
    {
        JsonSnapshotCodec codec = new(CaptureTestJsonContext.Default);
        codec.Register<TestSnapshotDto>(DtoSchema, 1);
        codec.Register<OtherSnapshotDto>(DtoSchema, 2);
        byte[] firstPayload = codec.Encode(DtoSchema, 1, new TestSnapshotDto("v1", 1, ["a"]));
        byte[] secondPayload = codec.Encode(DtoSchema, 2, new OtherSnapshotDto(22));

        Result<TestSnapshotDto> first = codec.Decode<TestSnapshotDto>(DtoSchema, 1, firstPayload);
        Result<OtherSnapshotDto> second = codec.Decode<OtherSnapshotDto>(DtoSchema, 2, secondPayload);

        Assert.True(first.IsSuccess);
        Assert.Equal("v1", first.Value.Name);
        Assert.True(second.IsSuccess);
        Assert.Equal(22, second.Value.Value);
        Assert.True(codec.IsRegistered(DtoSchema, 1));
        Assert.True(codec.IsRegistered(DtoSchema, 2));
        Assert.False(codec.IsRegistered(DtoSchema, 3));
    }

    [Fact]
    public async Task EncodeAndDecode_ConcurrentCalls_AllSucceedWithIdenticalBytes()
    {
        JsonSnapshotCodec codec = new(CaptureTestJsonContext.Default);
        codec.Register<TestSnapshotDto>(DtoSchema, 1);
        TestSnapshotDto dto = new("concurrent", 7, ["a", "b"]);
        byte[] expected = codec.Encode(DtoSchema, 1, dto);

        Task<byte[]>[] tasks = Enumerable.Range(0, 16)
            .Select(_ => Task.Run(() =>
            {
                byte[] encoded = codec.Encode(DtoSchema, 1, dto);
                Result<TestSnapshotDto> decoded = codec.Decode<TestSnapshotDto>(DtoSchema, 1, encoded);
                Assert.True(decoded.IsSuccess);
                AssertTestDtoEqual(dto, decoded.Value);
                return encoded;
            }))
            .ToArray();

        byte[][] results = await Task.WhenAll(tasks);

        Assert.All(results, encoded => Assert.Equal(expected, encoded));
    }

    private static void AssertTestDtoEqual(TestSnapshotDto expected, TestSnapshotDto actual)
    {
        Assert.Equal(expected.Name, actual.Name);
        Assert.Equal(expected.Count, actual.Count);
        Assert.Equal(expected.Tags, actual.Tags);
    }

    private sealed record UnregisteredDto(string Name);
}
