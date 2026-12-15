using System.Runtime.InteropServices;
using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Results;
using Gsr.Abstractions.Serialization;
using Gsr.Persistence.Contracts;
using Gsr.Persistence.Json;
using Xunit;
using static Gsr.PersistenceCompatibilityTests.Migrations.CompatibilityTestSupport;

namespace Gsr.PersistenceCompatibilityTests.Migrations;

public sealed class OpaqueRecordStoreTests
{
    [Fact]
    public void Add_ValidRecord_StoresAndFindsExactFields()
    {
        OpaqueRecordStore store = new();
        OpaqueRecord record = Record(UnknownSchema, 9, "gsr.unknown", null, false, [1, 2, 3]);

        Result<Unit> addResult = store.Add(record);

        Assert.True(addResult.IsSuccess);
        Assert.Equal(1, store.Count);
        Assert.True(store.Contains(UnknownSchema, 9, "gsr.unknown", null));
        Result<OpaqueRecord> findResult = store.Find(UnknownSchema, 9, "gsr.unknown", null);
        Assert.True(findResult.IsSuccess);
        Assert.Equal(UnknownSchema, findResult.Value.Schema);
        Assert.Equal(9, findResult.Value.SchemaVersion);
        Assert.Equal("gsr.unknown", findResult.Value.OwnerModuleId);
        Assert.Null(findResult.Value.Owner);
        Assert.False(findResult.Value.Required);
        Assert.Equal(new byte[] { 1, 2, 3 }, findResult.Value.RawPayload.ToArray());
        Assert.Equal(Checksum(new byte[] { 1, 2, 3 }), findResult.Value.Checksum);
    }

    [Fact]
    public void Add_ValidRecordWithOwner_PreservesOwnerMetadata()
    {
        OpaqueRecordStore store = new();
        ObjectRef owner = Reference(42);
        OpaqueRecord record = Record(UnknownSchema, 3, "gsr.unknown", owner, true, [4, 5]);

        Result<Unit> addResult = store.Add(record);

        Assert.True(addResult.IsSuccess);
        Result<OpaqueRecord> findResult = store.Find(UnknownSchema, 3, "gsr.unknown", owner);
        Assert.True(findResult.IsSuccess);
        Assert.Equal(owner, findResult.Value.Owner);
        Assert.True(findResult.Value.Required);
        Assert.Equal(new byte[] { 4, 5 }, findResult.Value.RawPayload.ToArray());
        IReadOnlyList<OpaqueRecord> byOwner = store.GetByOwner(owner);
        OpaqueRecord found = Assert.Single(byOwner);
        Assert.Equal(UnknownSchema, found.Schema);
        Assert.Equal(owner, found.Owner);
    }

    [Fact]
    public void Add_NullRecord_ReturnsInvalidArgument()
    {
        OpaqueRecordStore store = new();

        Result<Unit> result = store.Add(null!);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.InvalidArgument, result.Error.Code);
        Assert.Equal(0, store.Count);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void Add_EmptySchemaIdentifier_ReturnsValidationFailed(string schemaValue)
    {
        OpaqueRecordStore store = new();
        OpaqueRecord record = new(
            new SchemaId(schemaValue),
            1,
            "gsr.unknown",
            null,
            false,
            new ReadOnlyMemory<byte>([1]),
            Checksum(new byte[] { 1 }));

        Result<Unit> result = store.Add(record);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
        Assert.Equal(0, store.Count);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void Add_NonPositiveSchemaVersion_ReturnsValidationFailed(int schemaVersion)
    {
        OpaqueRecordStore store = new();
        OpaqueRecord record = Record(UnknownSchema, schemaVersion, "gsr.unknown", null, false, [1]);

        Result<Unit> result = store.Add(record);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
        Assert.Equal(0, store.Count);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void Add_EmptyOwnerModuleIdentifier_ReturnsValidationFailed(string ownerModuleId)
    {
        OpaqueRecordStore store = new();
        OpaqueRecord record = Record(UnknownSchema, 1, ownerModuleId, null, false, [1]);

        Result<Unit> result = store.Add(record);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
        Assert.Equal(0, store.Count);
    }

    [Fact]
    public void Add_EmptyPayload_ReturnsValidationFailed()
    {
        OpaqueRecordStore store = new();
        OpaqueRecord record = new(
            UnknownSchema,
            1,
            "gsr.unknown",
            null,
            false,
            ReadOnlyMemory<byte>.Empty,
            Checksum(ReadOnlySpan<byte>.Empty));

        Result<Unit> result = store.Add(record);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
        Assert.Equal(0, store.Count);
    }

    [Fact]
    public void Add_EmptyChecksum_ReturnsValidationFailed()
    {
        OpaqueRecordStore store = new();
        OpaqueRecord record = new OpaqueRecordBuilder()
            .WithSchema(UnknownSchema)
            .WithVersion(1)
            .WithOwnerModule("gsr.unknown")
            .WithPayload([1])
            .WithChecksum(string.Empty)
            .Build();

        Result<Unit> result = store.Add(record);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
        Assert.Equal(0, store.Count);
    }

    [Fact]
    public void Add_ChecksumMismatch_ReturnsCorruptData()
    {
        OpaqueRecordStore store = new();
        OpaqueRecord record = Record(
            UnknownSchema,
            1,
            "gsr.unknown",
            null,
            false,
            [1, 2],
            Checksum(new byte[] { 9, 9 }));

        Result<Unit> result = store.Add(record);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.CorruptData, result.Error.Code);
        Assert.Equal(0, store.Count);
    }

    [Fact]
    public void Add_InvalidChecksumFormat_ReturnsCorruptData()
    {
        OpaqueRecordStore store = new();
        OpaqueRecord record = new OpaqueRecordBuilder()
            .WithSchema(UnknownSchema)
            .WithVersion(1)
            .WithOwnerModule("gsr.unknown")
            .WithPayload([1])
            .WithChecksum("not-a-checksum")
            .Build();

        Result<Unit> result = store.Add(record);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.CorruptData, result.Error.Code);
        Assert.Equal(0, store.Count);
    }

    [Fact]
    public void Add_InvalidOwnerReference_ReturnsValidationFailed()
    {
        OpaqueRecordStore store = new();
        OpaqueRecord record = Record(UnknownSchema, 1, "gsr.unknown", default(ObjectRef), false, [1]);

        Result<Unit> result = store.Add(record);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
        Assert.Equal(0, store.Count);
    }

    [Fact]
    public void Add_BareHexChecksum_AcceptsAndPreservesExactRepresentation()
    {
        OpaqueRecordStore store = new();
        string bareChecksum = WeatherV1Checksum.Substring("sha256:".Length);
        OpaqueRecord record = Record(
            UnknownSchema,
            2,
            "gsr.unknown",
            null,
            false,
            Bytes(WeatherV1Hex),
            bareChecksum);

        Result<Unit> result = store.Add(record);

        Assert.True(result.IsSuccess);
        OpaqueRecord stored = Assert.Single(store.GetAll());
        Assert.Equal(bareChecksum, stored.Checksum);
        Assert.Equal(bareChecksum, store.Find(UnknownSchema, 2, "gsr.unknown", null).Value.Checksum);
        Assert.Equal(bareChecksum, OpaqueRecordStore.ToChunk(stored).Value.Checksum);
    }

    [Fact]
    public void Add_DuplicateKeyWithIdenticalContent_IsIdempotent()
    {
        OpaqueRecordStore store = new();
        OpaqueRecord first = Record(UnknownSchema, 2, "gsr.unknown", null, false, [1, 2, 3]);
        OpaqueRecord second = Record(UnknownSchema, 2, "gsr.unknown", null, false, [1, 2, 3]);

        Result<Unit> firstResult = store.Add(first);
        Result<Unit> secondResult = store.Add(second);

        Assert.True(firstResult.IsSuccess);
        Assert.True(secondResult.IsSuccess);
        Assert.Equal(1, store.Count);
        OpaqueRecord stored = Assert.Single(store.GetAll());
        Assert.Equal(new byte[] { 1, 2, 3 }, stored.RawPayload.ToArray());
        Assert.Equal(first.Checksum, stored.Checksum);
    }

    [Fact]
    public void Add_DuplicateKeyWithDifferentPayload_ReturnsDuplicateIdentityAndKeepsOriginal()
    {
        OpaqueRecordStore store = new();
        OpaqueRecord original = Record(UnknownSchema, 2, "gsr.unknown", null, false, [1, 2]);
        OpaqueRecord conflicting = Record(UnknownSchema, 2, "gsr.unknown", null, false, [3, 4]);
        Assert.True(store.Add(original).IsSuccess);

        Result<Unit> result = store.Add(conflicting);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.DuplicateIdentity, result.Error.Code);
        Assert.Contains(original.Checksum, result.Error.Detail, StringComparison.Ordinal);
        Assert.Contains(conflicting.Checksum, result.Error.Detail, StringComparison.Ordinal);
        Assert.Equal(1, store.Count);
        OpaqueRecord stored = Assert.Single(store.GetAll());
        Assert.Equal(new byte[] { 1, 2 }, stored.RawPayload.ToArray());
        Assert.Equal(original.Checksum, stored.Checksum);
    }

    [Fact]
    public void Add_DuplicateKeyWithDifferentRequiredFlag_ReturnsDuplicateIdentityAndKeepsOriginal()
    {
        OpaqueRecordStore store = new();
        OpaqueRecord optional = Record(UnknownSchema, 2, "gsr.unknown", null, false, [1, 2]);
        OpaqueRecord required = Record(UnknownSchema, 2, "gsr.unknown", null, true, [1, 2]);
        Assert.True(store.Add(optional).IsSuccess);

        Result<Unit> result = store.Add(required);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.DuplicateIdentity, result.Error.Code);
        OpaqueRecord stored = Assert.Single(store.GetAll());
        Assert.False(stored.Required);
    }

    [Fact]
    public void Add_KeysDifferingByOwnerModuleOrOwner_AreDistinctRecords()
    {
        OpaqueRecordStore store = new();
        ObjectRef firstOwner = Reference(1);
        ObjectRef secondOwner = Reference(2);

        Assert.True(store.Add(Record(UnknownSchema, 1, "mod.a", null, false, [1])).IsSuccess);
        Assert.True(store.Add(Record(UnknownSchema, 1, "mod.b", null, false, [2])).IsSuccess);
        Assert.True(store.Add(Record(UnknownSchema, 1, "mod.a", firstOwner, false, [3])).IsSuccess);
        Assert.True(store.Add(Record(UnknownSchema, 1, "mod.a", secondOwner, false, [4])).IsSuccess);

        Assert.Equal(4, store.Count);
        Assert.True(store.Contains(UnknownSchema, 1, "mod.a", null));
        Assert.True(store.Contains(UnknownSchema, 1, "mod.b", null));
        Assert.True(store.Contains(UnknownSchema, 1, "mod.a", firstOwner));
        Assert.True(store.Contains(UnknownSchema, 1, "mod.a", secondOwner));
    }

    [Fact]
    public void Add_ExternalPayloadBufferMutation_DoesNotAffectStoredRecord()
    {
        OpaqueRecordStore store = new();
        byte[] payload = [1, 2, 3];
        OpaqueRecord record = Record(UnknownSchema, 1, "gsr.unknown", null, false, payload);
        string expectedChecksum = record.Checksum;
        Assert.True(store.Add(record).IsSuccess);

        Array.Fill(payload, (byte)0xFF);

        OpaqueRecord stored = Assert.Single(store.GetAll());
        Assert.Equal(new byte[] { 1, 2, 3 }, stored.RawPayload.ToArray());
        Assert.Equal(expectedChecksum, stored.Checksum);
    }

    [Fact]
    public void GetAll_ReturnedPayloadMutation_DoesNotAffectStoredRecord()
    {
        OpaqueRecordStore store = new();
        OpaqueRecord record = Record(UnknownSchema, 1, "gsr.unknown", null, false, [1, 2, 3]);
        Assert.True(store.Add(record).IsSuccess);
        OpaqueRecord exported = Assert.Single(store.GetAll());
        Assert.True(MemoryMarshal.TryGetArray(exported.RawPayload, out ArraySegment<byte> segment));
        Assert.NotNull(segment.Array);

        Array.Fill(segment.Array!, (byte)0xEE);

        OpaqueRecord stored = Assert.Single(store.GetAll());
        Assert.Equal(new byte[] { 1, 2, 3 }, stored.RawPayload.ToArray());
        Assert.Equal(record.Checksum, stored.Checksum);
    }

    [Fact]
    public void Find_ReturnedPayloadMutation_DoesNotAffectStoredRecord()
    {
        OpaqueRecordStore store = new();
        OpaqueRecord record = Record(UnknownSchema, 1, "gsr.unknown", null, false, [4, 5, 6]);
        Assert.True(store.Add(record).IsSuccess);
        OpaqueRecord found = store.Find(UnknownSchema, 1, "gsr.unknown", null).Value;
        Assert.True(MemoryMarshal.TryGetArray(found.RawPayload, out ArraySegment<byte> segment));
        Assert.NotNull(segment.Array);

        Array.Fill(segment.Array!, (byte)0xEE);

        OpaqueRecord stored = Assert.Single(store.GetAll());
        Assert.Equal(new byte[] { 4, 5, 6 }, stored.RawPayload.ToArray());
    }

    [Fact]
    public void GetAll_ScrambledInsertion_ReturnsSchemaOwnerModuleOwnerVersionOrder()
    {
        OpaqueRecordStore store = new();
        OpaqueRecord[] records =
        [
            Record(WeatherSchema, 1, "mod.b", null, false, [0xB1]),
            Record(WeatherSchema, 1, "mod.a", Reference(2), false, [0xA2]),
            Record(EconomySchema, 2, "mod.a", null, false, [0xE1]),
            Record(WeatherSchema, 2, "mod.a", null, false, [0xA4]),
            Record(WeatherSchema, 1, "mod.a", Reference(1), false, [0xA3]),
            Record(WeatherSchema, 1, "mod.a", null, false, [0xA1]),
        ];
        foreach (OpaqueRecord record in records)
        {
            Assert.True(store.Add(record).IsSuccess);
        }

        IReadOnlyList<OpaqueRecord> first = store.GetAll();
        IReadOnlyList<OpaqueRecord> second = store.GetAll();

        string[] expectedHex = ["E1", "A1", "A4", "A3", "A2", "B1"];
        Assert.Equal(expectedHex, first.Select(record => HexOf(record.RawPayload.Span)).ToArray());
        Assert.Equal(expectedHex, second.Select(record => HexOf(record.RawPayload.Span)).ToArray());
    }

    [Fact]
    public void Query_BySchema_ReturnsOnlyMatchingRecordsInStableOrder()
    {
        OpaqueRecordStore store = new();
        Assert.True(store.Add(Record(WeatherSchema, 1, "mod.b", null, false, [1])).IsSuccess);
        Assert.True(store.Add(Record(EconomySchema, 1, "mod.a", null, false, [2])).IsSuccess);
        Assert.True(store.Add(Record(WeatherSchema, 1, "mod.a", null, false, [3])).IsSuccess);

        IReadOnlyList<OpaqueRecord> result = store.Query(schema: WeatherSchema);

        Assert.Equal(2, result.Count);
        Assert.Equal(new byte[] { 3 }, result[0].RawPayload.ToArray());
        Assert.Equal(new byte[] { 1 }, result[1].RawPayload.ToArray());
        Assert.All(result, record => Assert.Equal(WeatherSchema, record.Schema));
    }

    [Fact]
    public void Query_ByOwnerModule_ReturnsOnlyMatchingRecordsInStableOrder()
    {
        OpaqueRecordStore store = new();
        Assert.True(store.Add(Record(WeatherSchema, 1, "mod.b", null, false, [1])).IsSuccess);
        Assert.True(store.Add(Record(WeatherSchema, 1, "mod.a", null, false, [2])).IsSuccess);
        Assert.True(store.Add(Record(EconomySchema, 1, "mod.a", null, false, [3])).IsSuccess);

        IReadOnlyList<OpaqueRecord> result = store.Query(ownerModuleId: "mod.a");

        Assert.Equal(2, result.Count);
        Assert.Equal(new byte[] { 3 }, result[0].RawPayload.ToArray());
        Assert.Equal(new byte[] { 2 }, result[1].RawPayload.ToArray());
        Assert.All(result, record => Assert.Equal("mod.a", record.OwnerModuleId));
    }

    [Fact]
    public void Query_ByRequired_ReturnsOnlyMatchingRecordsInStableOrder()
    {
        OpaqueRecordStore store = new();
        Assert.True(store.Add(Record(WeatherSchema, 1, "mod.a", null, true, [1])).IsSuccess);
        Assert.True(store.Add(Record(WeatherSchema, 2, "mod.a", null, false, [2])).IsSuccess);
        Assert.True(store.Add(Record(EconomySchema, 1, "mod.a", null, true, [3])).IsSuccess);

        IReadOnlyList<OpaqueRecord> required = store.Query(required: true);
        IReadOnlyList<OpaqueRecord> optional = store.Query(required: false);

        Assert.Equal(2, required.Count);
        Assert.All(required, record => Assert.True(record.Required));
        Assert.Equal(new byte[] { 3 }, required[0].RawPayload.ToArray());
        Assert.Equal(new byte[] { 1 }, required[1].RawPayload.ToArray());
        OpaqueRecord optionalRecord = Assert.Single(optional);
        Assert.False(optionalRecord.Required);
        Assert.Equal(new byte[] { 2 }, optionalRecord.RawPayload.ToArray());
    }

    [Fact]
    public void GetByRequired_False_ReturnsOnlyOptionalRecords()
    {
        OpaqueRecordStore store = new();
        Assert.True(store.Add(Record(WeatherSchema, 1, "mod.a", null, false, [1])).IsSuccess);
        Assert.True(store.Add(Record(WeatherSchema, 2, "mod.a", null, true, [2])).IsSuccess);

        IReadOnlyList<OpaqueRecord> result = store.GetByRequired(false);

        OpaqueRecord optional = Assert.Single(result);
        Assert.Equal(new byte[] { 1 }, optional.RawPayload.ToArray());
    }

    [Fact]
    public void GetByOwner_ExistingOwner_ReturnsOnlyMatchingRecordsSorted()
    {
        OpaqueRecordStore store = new();
        ObjectRef owner = Reference(7);
        Assert.True(store.Add(Record(WeatherSchema, 1, "mod.a", owner, false, [1])).IsSuccess);
        Assert.True(store.Add(Record(EconomySchema, 1, "mod.a", owner, false, [2])).IsSuccess);
        Assert.True(store.Add(Record(WeatherSchema, 1, "mod.a", Reference(8), false, [3])).IsSuccess);

        IReadOnlyList<OpaqueRecord> result = store.GetByOwner(owner);

        Assert.Equal(2, result.Count);
        Assert.Equal(new byte[] { 2 }, result[0].RawPayload.ToArray());
        Assert.Equal(new byte[] { 1 }, result[1].RawPayload.ToArray());
        Assert.All(result, record => Assert.Equal(owner, record.Owner));
    }

    [Fact]
    public void GetByOwner_NoMatch_ReturnsEmpty()
    {
        OpaqueRecordStore store = new();
        Assert.True(store.Add(Record(WeatherSchema, 1, "mod.a", Reference(7), false, [1])).IsSuccess);

        IReadOnlyList<OpaqueRecord> result = store.GetByOwner(Reference(99));

        Assert.Empty(result);
    }

    [Fact]
    public void GetByOwner_InvalidOwner_ReturnsEmpty()
    {
        OpaqueRecordStore store = new();

        IReadOnlyList<OpaqueRecord> result = store.GetByOwner(default);

        Assert.Empty(result);
    }

    [Fact]
    public void GetBySchema_ExistingSchema_ReturnsOnlyMatchingRecordsSorted()
    {
        OpaqueRecordStore store = new();
        Assert.True(store.Add(Record(WeatherSchema, 2, "mod.a", null, false, [1])).IsSuccess);
        Assert.True(store.Add(Record(WeatherSchema, 1, "mod.a", null, false, [2])).IsSuccess);
        Assert.True(store.Add(Record(EconomySchema, 1, "mod.a", null, false, [3])).IsSuccess);

        IReadOnlyList<OpaqueRecord> result = store.GetBySchema(WeatherSchema);

        Assert.Equal(2, result.Count);
        Assert.Equal(new byte[] { 2 }, result[0].RawPayload.ToArray());
        Assert.Equal(new byte[] { 1 }, result[1].RawPayload.ToArray());
    }

    [Fact]
    public void GetByOwnerModule_ExistingModule_ReturnsOnlyMatchingRecordsSorted()
    {
        OpaqueRecordStore store = new();
        Assert.True(store.Add(Record(EconomySchema, 1, "mod.a", null, false, [1])).IsSuccess);
        Assert.True(store.Add(Record(WeatherSchema, 1, "mod.a", null, false, [2])).IsSuccess);
        Assert.True(store.Add(Record(WeatherSchema, 1, "mod.b", null, false, [3])).IsSuccess);

        IReadOnlyList<OpaqueRecord> result = store.GetByOwnerModule("mod.a");

        Assert.Equal(2, result.Count);
        Assert.Equal(new byte[] { 1 }, result[0].RawPayload.ToArray());
        Assert.Equal(new byte[] { 2 }, result[1].RawPayload.ToArray());
    }

    [Fact]
    public void Find_MissingKey_ReturnsNotFound()
    {
        OpaqueRecordStore store = new();

        Result<OpaqueRecord> result = store.Find(UnknownSchema, 4, "gsr.unknown", null);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.NotFound, result.Error.Code);
        Assert.Contains(UnknownSchema.Value, result.Error.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public void Find_EmptySchemaIdentifier_ReturnsValidationFailed()
    {
        OpaqueRecordStore store = new();

        Result<OpaqueRecord> result = store.Find(new SchemaId(string.Empty), 1, "gsr.unknown", null);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void Find_NonPositiveSchemaVersion_ReturnsValidationFailed(int schemaVersion)
    {
        OpaqueRecordStore store = new();

        Result<OpaqueRecord> result = store.Find(UnknownSchema, schemaVersion, "gsr.unknown", null);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Fact]
    public void Find_EmptyOwnerModule_ReturnsValidationFailed()
    {
        OpaqueRecordStore store = new();

        Result<OpaqueRecord> result = store.Find(UnknownSchema, 1, string.Empty, null);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Fact]
    public void Find_InvalidOwner_ReturnsValidationFailed()
    {
        OpaqueRecordStore store = new();

        Result<OpaqueRecord> result = store.Find(UnknownSchema, 1, "gsr.unknown", default(ObjectRef));

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Fact]
    public void Contains_ExistingAndMissingKeys_ReturnsExpected()
    {
        OpaqueRecordStore store = new();
        Assert.True(store.Add(Record(UnknownSchema, 2, "gsr.unknown", null, false, [1])).IsSuccess);

        Assert.True(store.Contains(UnknownSchema, 2, "gsr.unknown", null));
        Assert.False(store.Contains(UnknownSchema, 3, "gsr.unknown", null));
        Assert.False(store.Contains(UnknownSchema, 2, "gsr.other", null));
    }

    [Fact]
    public void AddRange_ValidRecords_StoresAllDeterministically()
    {
        OpaqueRecordStore store = new();
        OpaqueRecord[] batch =
        [
            Record(WeatherSchema, 2, "mod.a", null, false, [2]),
            Record(WeatherSchema, 1, "mod.a", null, false, [1]),
            Record(EconomySchema, 1, "mod.a", null, false, [3]),
        ];

        Result<Unit> result = store.AddRange(batch);

        Assert.True(result.IsSuccess);
        Assert.Equal(3, store.Count);
        Assert.Equal(
            new[] { 3, 1, 2 },
            store.GetAll().Select(record => (int)record.RawPayload.Span[0]).ToArray());
    }

    [Fact]
    public void AddRange_EmptySequence_ReturnsSuccessWithoutChanges()
    {
        OpaqueRecordStore store = new();

        Result<Unit> result = store.AddRange(Array.Empty<OpaqueRecord>());

        Assert.True(result.IsSuccess);
        Assert.Equal(0, store.Count);
    }

    [Fact]
    public void AddRange_NullSequence_ReturnsInvalidArgument()
    {
        OpaqueRecordStore store = new();

        Result<Unit> result = store.AddRange(null!);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.InvalidArgument, result.Error.Code);
        Assert.Equal(0, store.Count);
    }

    [Fact]
    public void AddRange_NullRecordInSequence_ReturnsInvalidArgumentAndStoresNothing()
    {
        OpaqueRecordStore store = new();
        OpaqueRecord valid = Record(UnknownSchema, 1, "gsr.unknown", null, false, [1]);

        Result<Unit> result = store.AddRange(new[] { valid, null! });

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.InvalidArgument, result.Error.Code);
        Assert.Equal(0, store.Count);
    }

    [Fact]
    public void AddRange_InvalidRecordInSequence_ReturnsValidationFailureAndStoresNothing()
    {
        OpaqueRecordStore store = new();
        OpaqueRecord valid = Record(UnknownSchema, 1, "gsr.unknown", null, false, [1]);
        OpaqueRecord invalid = Record(
            UnknownSchema,
            2,
            "gsr.unknown",
            null,
            false,
            [2],
            Checksum(new byte[] { 9 }));

        Result<Unit> result = store.AddRange(new[] { valid, invalid });

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.CorruptData, result.Error.Code);
        Assert.Equal(0, store.Count);
    }

    [Fact]
    public void AddRange_DuplicateKeyWithinBatchWithDifferentContent_IsAtomic()
    {
        OpaqueRecordStore store = new();
        OpaqueRecord first = Record(UnknownSchema, 1, "gsr.unknown", null, false, [1]);
        OpaqueRecord conflict = Record(UnknownSchema, 1, "gsr.unknown", null, false, [2]);
        OpaqueRecord other = Record(SecondaryUnknownSchema, 1, "gsr.unknown", null, false, [3]);

        Result<Unit> result = store.AddRange(new[] { other, first, conflict });

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.DuplicateIdentity, result.Error.Code);
        Assert.Equal(0, store.Count);
    }

    [Fact]
    public void AddRange_DuplicateKeyWithinBatchWithIdenticalContent_IsIdempotent()
    {
        OpaqueRecordStore store = new();
        OpaqueRecord first = Record(UnknownSchema, 1, "gsr.unknown", null, false, [1]);
        OpaqueRecord duplicate = Record(UnknownSchema, 1, "gsr.unknown", null, false, [1]);

        Result<Unit> result = store.AddRange(new[] { first, duplicate });

        Assert.True(result.IsSuccess);
        Assert.Equal(1, store.Count);
    }

    [Fact]
    public void AddRange_ConflictWithExistingRecord_IsAtomicAndKeepsExistingStore()
    {
        OpaqueRecordStore store = new();
        OpaqueRecord existing = Record(UnknownSchema, 1, "gsr.unknown", null, false, [1]);
        Assert.True(store.Add(existing).IsSuccess);
        OpaqueRecord newRecord = Record(SecondaryUnknownSchema, 1, "gsr.unknown", null, false, [3]);
        OpaqueRecord conflict = Record(UnknownSchema, 1, "gsr.unknown", null, false, [2]);

        Result<Unit> result = store.AddRange(new[] { newRecord, conflict });

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.DuplicateIdentity, result.Error.Code);
        Assert.Equal(1, store.Count);
        OpaqueRecord stored = Assert.Single(store.GetAll());
        Assert.Equal(UnknownSchema, stored.Schema);
        Assert.Equal(new byte[] { 1 }, stored.RawPayload.ToArray());
    }

    [Fact]
    public void ValidateForActivation_UnknownRequiredRecord_ReturnsSchemaMismatchWithoutModifyingStore()
    {
        OpaqueRecordStore store = new();
        OpaqueRecord optional = Record(SecondaryUnknownSchema, 9, "gsr.unknown", null, false, [1, 2]);
        OpaqueRecord required = Record(UnknownSchema, 9, "gsr.unknown", null, true, [3, 4, 5]);
        Assert.True(store.Add(optional).IsSuccess);
        Assert.True(store.Add(required).IsSuccess);

        Result<Unit> result = store.ValidateForActivation(new[] { WeatherSchema });

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.SchemaMismatch, result.Error.Code);
        Assert.Contains(UnknownSchema.Value, result.Error.Detail, StringComparison.Ordinal);
        Assert.Contains("Required=True", result.Error.Detail, StringComparison.Ordinal);
        Assert.Equal(2, store.Count);
        Assert.Equal(
            new byte[] { 3, 4, 5 },
            store.Find(UnknownSchema, 9, "gsr.unknown", null).Value.RawPayload.ToArray());
    }

    [Fact]
    public void ValidateForActivation_UnknownOptionalRecords_ReturnsSuccessAndPreservesRecords()
    {
        OpaqueRecordStore store = new();
        OpaqueRecord optional = Record(UnknownSchema, 9, "gsr.unknown", null, false, [9, 8, 7]);
        Assert.True(store.Add(optional).IsSuccess);

        Result<Unit> result = store.ValidateForActivation(new[] { WeatherSchema });

        Assert.True(result.IsSuccess);
        OpaqueRecord stored = Assert.Single(store.GetAll());
        Assert.Equal(optional.Checksum, stored.Checksum);
        Assert.Equal(new byte[] { 9, 8, 7 }, stored.RawPayload.ToArray());
        Assert.False(stored.Required);
    }

    [Fact]
    public void ValidateForActivation_RequiredSchemaKnown_ReturnsSuccessAndKeepsOptionalUnknown()
    {
        OpaqueRecordStore store = new();
        OpaqueRecord required = Record(WeatherSchema, 1, "gsr.owner", null, true, [1]);
        OpaqueRecord optional = Record(UnknownSchema, 9, "gsr.unknown", null, false, [2]);
        Assert.True(store.Add(required).IsSuccess);
        Assert.True(store.Add(optional).IsSuccess);

        Result<Unit> result = store.ValidateForActivation(new[] { WeatherSchema });

        Assert.True(result.IsSuccess);
        Assert.Equal(2, store.Count);
        Assert.Equal(optional.Checksum, store.Find(UnknownSchema, 9, "gsr.unknown", null).Value.Checksum);
    }

    [Fact]
    public void ValidateForActivation_NullKnownSchemas_ReturnsInvalidArgument()
    {
        OpaqueRecordStore store = new();

        Result<Unit> result = store.ValidateForActivation(null!);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.InvalidArgument, result.Error.Code);
    }

    [Fact]
    public void ValidateForActivation_EmptyKnownSchemaIdentifier_ReturnsValidationFailed()
    {
        OpaqueRecordStore store = new();
        Assert.True(store.Add(Record(WeatherSchema, 1, "gsr.owner", null, true, [1])).IsSuccess);

        Result<Unit> result = store.ValidateForActivation(new[] { new SchemaId(string.Empty) });

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
        Assert.Equal(1, store.Count);
    }

    [Fact]
    public void ValidateForActivation_EmptyStoreAndKnownSchemas_ReturnsSuccess()
    {
        OpaqueRecordStore store = new();

        Result<Unit> result = store.ValidateForActivation(Array.Empty<SchemaId>());

        Assert.True(result.IsSuccess);
    }

    [Fact]
    public async Task Store_ConcurrentAddOfSameRecord_IsIdempotent()
    {
        OpaqueRecordStore store = new();
        OpaqueRecord record = Record(UnknownSchema, 1, "gsr.unknown", null, false, [1, 2, 3]);
        Task<Result<Unit>>[] tasks = Enumerable.Range(0, 16)
            .Select(_ => Task.Run(() => store.Add(record)))
            .ToArray();

        Result<Unit>[] results = await Task.WhenAll(tasks);

        Assert.All(results, result => Assert.True(result.IsSuccess));
        Assert.Equal(1, store.Count);
        Assert.Equal(new byte[] { 1, 2, 3 }, Assert.Single(store.GetAll()).RawPayload.ToArray());
    }

    [Fact]
    public async Task Store_ConcurrentAddOfDistinctRecords_StoresAllInDeterministicOrder()
    {
        OpaqueRecordStore store = new();
        Task<Result<Unit>>[] tasks = Enumerable.Range(0, 16)
            .Select(index => Task.Run(() =>
            {
                byte[] payload = [(byte)(index + 1)];
                return store.Add(Record(UnknownSchema, index + 1, "gsr.unknown", null, false, payload));
            }))
            .ToArray();

        Result<Unit>[] results = await Task.WhenAll(tasks);

        Assert.All(results, result => Assert.True(result.IsSuccess));
        Assert.Equal(16, store.Count);
        IReadOnlyList<OpaqueRecord> records = store.GetAll();
        Assert.Equal(
            Enumerable.Range(1, 16).ToArray(),
            records.Select(record => record.SchemaVersion).ToArray());
        Assert.Equal(
            Enumerable.Range(1, 16).Select(index => (byte)index).ToArray(),
            records.Select(record => record.RawPayload.Span[0]).ToArray());
    }

    [Fact]
    public void Envelope_OpaqueRecordWithOwner_RoundTripsByteForByteThroughSerializerAndStore()
    {
        OpaqueRecordStore store = new();
        OpaqueRecord original = Record(
            UnknownSchema,
            11,
            "gsr.unknown",
            Reference(77, AggregateKind, OtherWorld),
            true,
            [0xDE, 0xAD, 0xBE, 0xEF]);
        byte[] serialized = SnapshotEnvelopeSerializer.SerializeOpaqueRecord(original);
        Result<OpaqueRecord> decoded = SnapshotEnvelopeSerializer.DeserializeOpaqueRecord(
            new ReadOnlyMemory<byte>(serialized));

        Assert.True(decoded.IsSuccess);
        Assert.True(store.Add(decoded.Value).IsSuccess);
        OpaqueRecord stored = Assert.Single(store.GetAll());
        Assert.Equal(original.Schema, stored.Schema);
        Assert.Equal(original.SchemaVersion, stored.SchemaVersion);
        Assert.Equal(original.OwnerModuleId, stored.OwnerModuleId);
        Assert.Equal(original.Owner, stored.Owner);
        Assert.Equal(original.Required, stored.Required);
        Assert.Equal(original.RawPayload.ToArray(), stored.RawPayload.ToArray());
        Assert.Equal(original.Checksum, stored.Checksum);
        Assert.Equal(serialized, SnapshotEnvelopeSerializer.SerializeOpaqueRecord(stored));
    }

    [Fact]
    public void Envelope_LargeOpaqueRecord_RoundTripsExactBytesAndChecksum()
    {
        OpaqueRecordStore firstStore = new();
        OpaqueRecordStore secondStore = new();
        byte[] payload = new byte[1_100_000];
        for (int index = 0; index < payload.Length; index++)
        {
            payload[index] = (byte)(index % 251);
        }

        OpaqueRecord original = Record(UnknownSchema, 4, "gsr.unknown", null, false, payload);
        Assert.True(firstStore.Add(original).IsSuccess);
        OpaqueRecord exported = Assert.Single(firstStore.GetAll());
        byte[] serialized = SnapshotEnvelopeSerializer.SerializeOpaqueRecord(exported);
        Result<OpaqueRecord> decoded = SnapshotEnvelopeSerializer.DeserializeOpaqueRecord(
            new ReadOnlyMemory<byte>(serialized));

        Assert.True(decoded.IsSuccess);
        Assert.True(secondStore.Add(decoded.Value).IsSuccess);
        OpaqueRecord recovered = Assert.Single(secondStore.GetAll());
        Assert.Equal(payload.Length, recovered.RawPayload.Length);
        Assert.Equal(payload, recovered.RawPayload.ToArray());
        Assert.Equal(original.Checksum, recovered.Checksum);
        Assert.Equal(serialized, SnapshotEnvelopeSerializer.SerializeOpaqueRecord(recovered));
    }

    private sealed class OpaqueRecordBuilder
    {
        private SchemaId _schema;
        private int _schemaVersion;
        private string _ownerModuleId = string.Empty;
        private ObjectRef? _owner;
        private bool _required;
        private byte[] _payload = Array.Empty<byte>();
        private string _checksum = string.Empty;

        public OpaqueRecordBuilder WithSchema(SchemaId schema)
        {
            _schema = schema;
            return this;
        }

        public OpaqueRecordBuilder WithVersion(int schemaVersion)
        {
            _schemaVersion = schemaVersion;
            return this;
        }

        public OpaqueRecordBuilder WithOwnerModule(string ownerModuleId)
        {
            _ownerModuleId = ownerModuleId;
            return this;
        }

        public OpaqueRecordBuilder WithOwner(ObjectRef owner)
        {
            _owner = owner;
            return this;
        }

        public OpaqueRecordBuilder WithRequired(bool required)
        {
            _required = required;
            return this;
        }

        public OpaqueRecordBuilder WithPayload(byte[] payload)
        {
            _payload = payload;
            return this;
        }

        public OpaqueRecordBuilder WithChecksum(string checksum)
        {
            _checksum = checksum;
            return this;
        }

        public OpaqueRecord Build()
        {
            return new OpaqueRecord(
                _schema,
                _schemaVersion,
                _ownerModuleId,
                _owner,
                _required,
                new ReadOnlyMemory<byte>(_payload),
                _checksum);
        }
    }
}
