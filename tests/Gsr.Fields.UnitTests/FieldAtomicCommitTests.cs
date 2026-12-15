using Gsr.Abstractions.Numerics;
using Gsr.Abstractions.Results;
using Gsr.Fields.Contracts;
using Xunit;

namespace Gsr.Fields.UnitTests;

public sealed class FieldAtomicCommitTests
{
    [Fact]
    public void CommitAtomically_TwoChunksAcrossBoundary_AppliesBothAndUpdatesVersionsAndDirty()
    {
        FieldStore store = FieldTestSupport.DenseStore(edgeLength: 4, minimum: -100, maximum: 100);
        FieldChunkKey positive = FieldTestSupport.Key("field.dense", 1, 0, 0);
        FieldChunkKey negative = FieldTestSupport.Key("field.dense", -1, 0, 0);
        using FieldWriteBatch positiveBatch = FieldTestSupport.Begin(store, positive);
        FieldTestSupport.Set(positiveBatch, 0, 0, 0, FieldTestSupport.Fixed(14));
        using FieldWriteBatch negativeBatch = FieldTestSupport.Begin(store, negative);
        FieldTestSupport.Set(negativeBatch, 3, 0, 0, FieldTestSupport.Fixed(7));

        FieldTestSupport.CommitAll(store, positiveBatch, negativeBatch);

        Assert.Equal(FieldTestSupport.Fixed(14), FieldTestSupport.ReadValue(store, FieldTestSupport.DenseFieldId, 4, 0, 0));
        Assert.Equal(FieldTestSupport.Fixed(7), FieldTestSupport.ReadValue(store, FieldTestSupport.DenseFieldId, -1, 0, 0));
        Assert.Equal(1, store.GetChunkVersion(positive));
        Assert.Equal(1, store.GetChunkVersion(negative));
        Assert.Equal([negative, positive], store.GetDirtyChunks().ToArray());
    }

    [Fact]
    public void CommitAtomically_InputOrderDifferent_ProducesEquivalentSnapshotAndDirtyOrder()
    {
        FieldStore forward = FieldTestSupport.DenseStore(minimum: 0, maximum: 100);
        FieldStore reverse = FieldTestSupport.DenseStore(minimum: 0, maximum: 100);
        FieldChunkKey kx = FieldTestSupport.Key("field.dense", -2, 0, 0);
        FieldChunkKey ky = FieldTestSupport.Key("field.dense", 0, -1, 2);
        FieldChunkKey kz = FieldTestSupport.Key("field.dense", 1, 1, 0);
        using FieldWriteBatch forwardX = FieldTestSupport.Begin(forward, kx);
        FieldTestSupport.Set(forwardX, 0, 0, 0, FieldTestSupport.Fixed(1));
        using FieldWriteBatch forwardY = FieldTestSupport.Begin(forward, ky);
        FieldTestSupport.Set(forwardY, 1, 2, 3, FieldTestSupport.Fixed(2));
        using FieldWriteBatch forwardZ = FieldTestSupport.Begin(forward, kz);
        FieldTestSupport.Set(forwardZ, 2, 1, 0, FieldTestSupport.Fixed(3));
        using FieldWriteBatch reverseZ = FieldTestSupport.Begin(reverse, kz);
        FieldTestSupport.Set(reverseZ, 2, 1, 0, FieldTestSupport.Fixed(3));
        using FieldWriteBatch reverseY = FieldTestSupport.Begin(reverse, ky);
        FieldTestSupport.Set(reverseY, 1, 2, 3, FieldTestSupport.Fixed(2));
        using FieldWriteBatch reverseX = FieldTestSupport.Begin(reverse, kx);
        FieldTestSupport.Set(reverseX, 0, 0, 0, FieldTestSupport.Fixed(1));

        FieldTestSupport.CommitAll(forward, forwardZ, forwardX, forwardY);
        FieldTestSupport.CommitAll(reverse, reverseY, reverseZ, reverseX);

        FieldTestSupport.AssertSnapshotsEquivalent(forward.ExportSnapshot(), reverse.ExportSnapshot());
        Assert.Equal([kx, ky, kz], forward.GetDirtyChunks().ToArray());
        Assert.Equal([kx, ky, kz], reverse.GetDirtyChunks().ToArray());
    }

    [Fact]
    public void Commit_SingleBatch_IsEquivalentToSingleElementCommitAtomically()
    {
        FieldStore single = FieldTestSupport.DenseStore(minimum: 0, maximum: 100);
        FieldStore atomic = FieldTestSupport.DenseStore(minimum: 0, maximum: 100);
        FieldChunkKey key = FieldTestSupport.Key("field.dense", 0, 0, 0);
        using FieldWriteBatch singleBatch = FieldTestSupport.Begin(single, key);
        FieldTestSupport.Set(singleBatch, 2, 3, 1, FieldTestSupport.Fixed(7));
        using FieldWriteBatch atomicBatch = FieldTestSupport.Begin(atomic, key);
        FieldTestSupport.Set(atomicBatch, 2, 3, 1, FieldTestSupport.Fixed(7));

        FieldTestSupport.Commit(single, singleBatch);
        FieldTestSupport.CommitAll(atomic, atomicBatch);

        FieldTestSupport.AssertSnapshotsEquivalent(single.ExportSnapshot(), atomic.ExportSnapshot());
        Assert.Equal(single.GetChunkVersion(key), atomic.GetChunkVersion(key));
    }

    [Fact]
    public void BeginWrite_ThenOtherCommit_StaleBatchReturnsConcurrencyConflictWithoutPartialWrite()
    {
        FieldStore store = FieldTestSupport.DenseStore(minimum: 0, maximum: 100);
        FieldChunkKey key = FieldTestSupport.Key("field.dense", 0, 0, 0);
        using FieldWriteBatch first = FieldTestSupport.Begin(store, key);
        FieldTestSupport.Set(first, 0, 0, 0, FieldTestSupport.Fixed(1));
        using FieldWriteBatch second = FieldTestSupport.Begin(store, key);
        FieldTestSupport.Set(second, 0, 0, 0, FieldTestSupport.Fixed(2));
        FieldTestSupport.Commit(store, first);

        Result<Unit> result = store.Commit(second);

        FieldTestSupport.AssertUnitFailure(result, ErrorCode.ConcurrencyConflict, FieldErrorReasons.ExpectedVersionMismatch);
        Assert.Equal(FieldTestSupport.Fixed(1), FieldTestSupport.ReadValue(store, FieldTestSupport.DenseFieldId, 0, 0, 0));
        Assert.Equal(1, store.GetChunkVersion(key));
    }

    [Fact]
    public void CommitAtomically_StaleVersionOnLaterChunk_ReturnsConflictAndWritesNothing()
    {
        FieldStore store = FieldTestSupport.DenseStore(minimum: 0, maximum: 100);
        FieldChunkKey first = FieldTestSupport.Key("field.dense", -1, 0, 0);
        FieldChunkKey second = FieldTestSupport.Key("field.dense", 0, 0, 0);
        using FieldWriteBatch firstSetup = FieldTestSupport.Begin(store, first);
        FieldTestSupport.Set(firstSetup, 3, 0, 0, FieldTestSupport.Fixed(1));
        FieldTestSupport.Commit(store, firstSetup);
        using FieldWriteBatch secondSetup = FieldTestSupport.Begin(store, second);
        FieldTestSupport.Set(secondSetup, 0, 0, 0, FieldTestSupport.Fixed(2));
        FieldTestSupport.Commit(store, secondSetup);
        store.ClearDirtyTracking();
        using FieldWriteBatch firstUpdate = FieldTestSupport.Begin(store, first, expectedVersion: 1);
        FieldTestSupport.Set(firstUpdate, 3, 0, 0, FieldTestSupport.Fixed(10));
        using FieldWriteBatch secondStale = FieldTestSupport.Begin(store, second, expectedVersion: 0);
        FieldTestSupport.Set(secondStale, 0, 0, 0, FieldTestSupport.Fixed(20));

        Result<Unit> result = store.CommitAtomically([firstUpdate, secondStale]);

        FieldTestSupport.AssertUnitFailure(result, ErrorCode.ConcurrencyConflict, FieldErrorReasons.ExpectedVersionMismatch);
        Assert.Equal(FieldTestSupport.Fixed(1), FieldTestSupport.ReadValue(store, FieldTestSupport.DenseFieldId, -1, 0, 0));
        Assert.Equal(FieldTestSupport.Fixed(2), FieldTestSupport.ReadValue(store, FieldTestSupport.DenseFieldId, 0, 0, 0));
        Assert.Equal(1, store.GetChunkVersion(first));
        Assert.Equal(1, store.GetChunkVersion(second));
        Assert.Empty(store.GetDirtyChunks());
    }

    [Fact]
    public void CommitAtomically_OutOfRangeOnLaterChunk_ReturnsDomainRejectedAndWritesNothing()
    {
        FieldStore store = FieldTestSupport.DenseStore(minimum: 0, maximum: 10);
        FieldChunkKey first = FieldTestSupport.Key("field.dense", -1, 0, 0);
        FieldChunkKey second = FieldTestSupport.Key("field.dense", 0, 0, 0);
        using FieldWriteBatch firstBatch = FieldTestSupport.Begin(store, first);
        FieldTestSupport.Set(firstBatch, 3, 0, 0, FieldTestSupport.Fixed(5));
        using FieldWriteBatch secondBatch = FieldTestSupport.Begin(store, second);
        FieldTestSupport.Set(secondBatch, 0, 0, 0, FieldTestSupport.Fixed(20));

        Result<Unit> result = store.CommitAtomically([firstBatch, secondBatch]);

        FieldTestSupport.AssertUnitFailure(result, ErrorCode.DomainRejected, FieldErrorReasons.ValueOutOfRange);
        Assert.Equal(Fixed64.Zero, FieldTestSupport.ReadValue(store, FieldTestSupport.DenseFieldId, -1, 0, 0));
        Assert.Equal(Fixed64.Zero, FieldTestSupport.ReadValue(store, FieldTestSupport.DenseFieldId, 0, 0, 0));
        Assert.Equal(0, store.GetChunkVersion(first));
        Assert.Equal(0, store.GetChunkVersion(second));
        Assert.Empty(store.GetDirtyChunks());
    }

    [Fact]
    public void CommitAtomically_OverflowOnLaterChunk_ReturnsDomainRejectedAndWritesNothing()
    {
        FieldStore store = FieldTestSupport.Store(FieldTestSupport.Definition(
            "field.int32",
            FieldNumericKind.Int32,
            edgeLength: 4,
            sparse: false,
            minimum: 0,
            maximum: int.MaxValue));
        FieldChunkKey first = FieldTestSupport.Key("field.int32", -1, 0, 0);
        FieldChunkKey second = FieldTestSupport.Key("field.int32", 0, 0, 0);
        using FieldWriteBatch secondSetup = FieldTestSupport.Begin(store, second);
        FieldTestSupport.Set(secondSetup, 0, 0, 0, Fixed64.FromInt64(int.MaxValue));
        FieldTestSupport.Commit(store, secondSetup);
        store.ClearDirtyTracking();
        using FieldWriteBatch firstBatch = FieldTestSupport.Begin(store, first);
        FieldTestSupport.Set(firstBatch, 3, 0, 0, FieldTestSupport.Fixed(5));
        using FieldWriteBatch secondBatch = FieldTestSupport.Begin(store, second, expectedVersion: 1);
        FieldTestSupport.Add(secondBatch, 0, 0, 0, FieldTestSupport.Fixed(1));

        Result<Unit> result = store.CommitAtomically([firstBatch, secondBatch]);

        FieldTestSupport.AssertUnitFailure(result, ErrorCode.DomainRejected, FieldErrorReasons.ValueOverflow);
        Assert.Equal(Fixed64.Zero, FieldTestSupport.ReadValue(store, FieldTestSupport.Int32FieldId, -1, 0, 0));
        Assert.Equal(
            Fixed64.FromInt64(int.MaxValue),
            FieldTestSupport.ReadValue(store, FieldTestSupport.Int32FieldId, 0, 0, 0));
        Assert.Equal(0, store.GetChunkVersion(first));
        Assert.Equal(1, store.GetChunkVersion(second));
        Assert.Empty(store.GetDirtyChunks());
    }

    [Fact]
    public void CommitAtomically_DuplicateChunk_ReturnsValidationFailedAndWritesNothing()
    {
        FieldStore store = FieldTestSupport.DenseStore(minimum: 0, maximum: 100);
        FieldChunkKey key = FieldTestSupport.Key("field.dense", 0, 0, 0);
        using FieldWriteBatch first = FieldTestSupport.Begin(store, key);
        FieldTestSupport.Set(first, 0, 0, 0, FieldTestSupport.Fixed(1));
        using FieldWriteBatch second = FieldTestSupport.Begin(store, key);
        FieldTestSupport.Set(second, 0, 0, 0, FieldTestSupport.Fixed(2));

        Result<Unit> result = store.CommitAtomically([first, second]);

        FieldTestSupport.AssertUnitFailure(result, ErrorCode.ValidationFailed, FieldErrorReasons.DuplicateChunk);
        Assert.Equal(0, store.GetChunkVersion(key));
        Assert.Equal(Fixed64.Zero, FieldTestSupport.ReadValue(store, FieldTestSupport.DenseFieldId, 0, 0, 0));
        Assert.Empty(store.GetDirtyChunks());
    }

    [Fact]
    public void CommitAtomically_SameBatchRepeated_ReturnsDuplicateChunkAndWritesNothing()
    {
        FieldStore store = FieldTestSupport.DenseStore(minimum: 0, maximum: 100);
        FieldChunkKey key = FieldTestSupport.Key("field.dense", 0, 0, 0);
        using FieldWriteBatch batch = FieldTestSupport.Begin(store, key);
        FieldTestSupport.Set(batch, 0, 0, 0, FieldTestSupport.Fixed(1));

        Result<Unit> result = store.CommitAtomically([batch, batch]);

        FieldTestSupport.AssertUnitFailure(result, ErrorCode.ValidationFailed, FieldErrorReasons.DuplicateChunk);
        Assert.Equal(0, store.GetChunkVersion(key));
        Assert.Equal(Fixed64.Zero, FieldTestSupport.ReadValue(store, FieldTestSupport.DenseFieldId, 0, 0, 0));
    }

    [Fact]
    public void CommitAtomically_WriterMismatch_ReturnsValidationFailedAndWritesNothing()
    {
        FieldStore store = FieldTestSupport.DenseStore(minimum: 0, maximum: 100);
        FieldChunkKey firstKey = FieldTestSupport.Key("field.dense", -1, 0, 0);
        FieldChunkKey secondKey = FieldTestSupport.Key("field.dense", 0, 0, 0);
        using FieldWriteBatch first = FieldTestSupport.Begin(store, firstKey, writerId: "writer.a");
        FieldTestSupport.Set(first, 3, 0, 0, FieldTestSupport.Fixed(1));
        using FieldWriteBatch second = FieldTestSupport.Begin(store, secondKey, writerId: "writer.b");
        FieldTestSupport.Set(second, 0, 0, 0, FieldTestSupport.Fixed(2));

        Result<Unit> result = store.CommitAtomically([first, second]);

        FieldTestSupport.AssertUnitFailure(result, ErrorCode.ValidationFailed, FieldErrorReasons.WriterMismatch);
        Assert.Equal(0, store.GetChunkVersion(firstKey));
        Assert.Equal(0, store.GetChunkVersion(secondKey));
        Assert.Empty(store.GetDirtyChunks());
    }

    [Fact]
    public void CommitAtomically_ForeignBatch_ReturnsOwnershipConflictAndWritesNothing()
    {
        FieldStore owner = FieldTestSupport.DenseStore(minimum: 0, maximum: 100);
        FieldStore foreign = FieldTestSupport.DenseStore(minimum: 0, maximum: 100);
        FieldChunkKey key = FieldTestSupport.Key("field.dense", 0, 0, 0);
        using FieldWriteBatch ownBatch = FieldTestSupport.Begin(owner, key);
        FieldTestSupport.Set(ownBatch, 0, 0, 0, FieldTestSupport.Fixed(1));
        using FieldWriteBatch foreignBatch = FieldTestSupport.Begin(foreign, key);
        FieldTestSupport.Set(foreignBatch, 0, 0, 0, FieldTestSupport.Fixed(2));

        Result<Unit> result = owner.CommitAtomically([ownBatch, foreignBatch]);

        FieldTestSupport.AssertUnitFailure(result, ErrorCode.OwnershipConflict, FieldErrorReasons.BatchForeign);
        Assert.Equal(0, owner.GetChunkVersion(key));
        Assert.Equal(0, foreign.GetChunkVersion(key));
        Assert.Equal(Fixed64.Zero, FieldTestSupport.ReadValue(owner, FieldTestSupport.DenseFieldId, 0, 0, 0));
        Assert.Empty(owner.GetDirtyChunks());
    }

    [Fact]
    public void CommitAtomically_DisposedBatch_ReturnsInvalidStateAndWritesNothing()
    {
        FieldStore store = FieldTestSupport.DenseStore(minimum: 0, maximum: 100);
        FieldChunkKey firstKey = FieldTestSupport.Key("field.dense", -1, 0, 0);
        FieldChunkKey secondKey = FieldTestSupport.Key("field.dense", 0, 0, 0);
        using FieldWriteBatch first = FieldTestSupport.Begin(store, firstKey);
        FieldTestSupport.Set(first, 3, 0, 0, FieldTestSupport.Fixed(1));
        FieldWriteBatch second = FieldTestSupport.Begin(store, secondKey);
        FieldTestSupport.Set(second, 0, 0, 0, FieldTestSupport.Fixed(2));
        second.Dispose();

        Result<Unit> result = store.CommitAtomically([first, second]);

        FieldTestSupport.AssertUnitFailure(result, ErrorCode.InvalidState, FieldErrorReasons.BatchAlreadyClosed);
        Assert.Equal(0, store.GetChunkVersion(firstKey));
        Assert.Equal(0, store.GetChunkVersion(secondKey));
        Assert.Equal(Fixed64.Zero, FieldTestSupport.ReadValue(store, FieldTestSupport.DenseFieldId, -1, 0, 0));
    }

    [Fact]
    public void CommitAtomically_AlreadyCommittedBatch_RejectsEntireCommitWithoutWritingOpenBatch()
    {
        FieldStore store = FieldTestSupport.DenseStore(minimum: 0, maximum: 100);
        FieldChunkKey committedKey = FieldTestSupport.Key("field.dense", -1, 0, 0);
        FieldChunkKey openKey = FieldTestSupport.Key("field.dense", 0, 0, 0);
        using FieldWriteBatch committed = FieldTestSupport.Begin(store, committedKey);
        FieldTestSupport.Set(committed, 3, 0, 0, FieldTestSupport.Fixed(1));
        FieldTestSupport.Commit(store, committed);
        using FieldWriteBatch open = FieldTestSupport.Begin(store, openKey);
        FieldTestSupport.Set(open, 0, 0, 0, FieldTestSupport.Fixed(2));

        Result<Unit> result = store.CommitAtomically([committed, open]);

        FieldTestSupport.AssertUnitFailure(result, ErrorCode.InvalidState, FieldErrorReasons.BatchAlreadyClosed);
        Assert.Equal(1, store.GetChunkVersion(committedKey));
        Assert.Equal(0, store.GetChunkVersion(openKey));
        Assert.Equal(Fixed64.Zero, FieldTestSupport.ReadValue(store, FieldTestSupport.DenseFieldId, 0, 0, 0));
    }

    [Fact]
    public void CommitAtomically_EmptyBatchAlongsideNonEmpty_IncrementsBothVersions()
    {
        FieldStore store = FieldTestSupport.DenseStore(minimum: 0, maximum: 100);
        FieldChunkKey first = FieldTestSupport.Key("field.dense", -1, 0, 0);
        FieldChunkKey second = FieldTestSupport.Key("field.dense", 0, 0, 0);
        using FieldWriteBatch empty = FieldTestSupport.Begin(store, first);
        using FieldWriteBatch nonEmpty = FieldTestSupport.Begin(store, second);
        FieldTestSupport.Set(nonEmpty, 0, 0, 0, FieldTestSupport.Fixed(5));

        FieldTestSupport.CommitAll(store, empty, nonEmpty);

        Assert.Equal(1, store.GetChunkVersion(first));
        Assert.Equal(1, store.GetChunkVersion(second));
        Assert.Equal(FieldTestSupport.Fixed(5), FieldTestSupport.ReadValue(store, FieldTestSupport.DenseFieldId, 0, 0, 0));
        Assert.Equal([first, second], store.GetDirtyChunks().ToArray());
    }

    [Fact]
    public void CommitAtomically_EmptyList_ReturnsInvalidArgument()
    {
        FieldStore store = FieldTestSupport.DenseStore();

        Result<Unit> result = store.CommitAtomically(Array.Empty<FieldWriteBatch>());

        FieldTestSupport.AssertUnitFailure(result, ErrorCode.InvalidArgument, FieldErrorReasons.InvalidBatch);
    }

    [Fact]
    public void CommitAtomically_NullList_ReturnsInvalidArgument()
    {
        FieldStore store = FieldTestSupport.DenseStore();

        Result<Unit> result = store.CommitAtomically(null!);

        FieldTestSupport.AssertUnitFailure(result, ErrorCode.InvalidArgument, FieldErrorReasons.InvalidBatch);
    }

    [Fact]
    public void CommitAtomically_NullEntry_ReturnsInvalidArgument()
    {
        FieldStore store = FieldTestSupport.DenseStore();

        Result<Unit> result = store.CommitAtomically([null!]);

        FieldTestSupport.AssertUnitFailure(result, ErrorCode.InvalidArgument, FieldErrorReasons.InvalidBatch);
    }

    [Fact]
    public void DirtyTracking_CommitClearAndFailure_TracksOnlySuccessfulChunks()
    {
        FieldStore store = FieldTestSupport.DenseStore(minimum: 0, maximum: 100);
        FieldChunkKey negative = FieldTestSupport.Key("field.dense", -1, 0, 0);
        FieldChunkKey positive = FieldTestSupport.Key("field.dense", 1, 0, 0);
        using FieldWriteBatch positiveBatch = FieldTestSupport.Begin(store, positive);
        FieldTestSupport.Set(positiveBatch, 0, 0, 0, FieldTestSupport.Fixed(5));
        using FieldWriteBatch negativeBatch = FieldTestSupport.Begin(store, negative);
        FieldTestSupport.Set(negativeBatch, 0, 0, 0, FieldTestSupport.Fixed(4));
        FieldTestSupport.CommitAll(store, positiveBatch, negativeBatch);

        Assert.Equal([negative, positive], store.GetDirtyChunks().ToArray());
        store.ClearDirtyTracking();
        Assert.Empty(store.GetDirtyChunks());
        store.ClearDirtyTracking();
        using FieldWriteBatch stale = FieldTestSupport.Begin(store, positive, expectedVersion: 0);
        FieldTestSupport.Set(stale, 0, 0, 0, FieldTestSupport.Fixed(9));
        Assert.False(store.Commit(stale).IsSuccess);
        Assert.Empty(store.GetDirtyChunks());
        using FieldWriteBatch next = FieldTestSupport.Begin(store, positive, expectedVersion: 1);
        FieldTestSupport.Add(next, 0, 0, 0, FieldTestSupport.Fixed(1));
        FieldTestSupport.Commit(store, next);

        Assert.Equal([positive], store.GetDirtyChunks().ToArray());
        Assert.Equal(2, store.GetChunkVersion(positive));
        Assert.Equal(1, store.GetChunkVersion(negative));
    }

    [Fact]
    public void GetChunkVersion_SuccessiveCommits_IncrementsOnlyTargetedChunk()
    {
        FieldStore store = FieldTestSupport.DenseStore(minimum: 0, maximum: 100);
        FieldChunkKey first = FieldTestSupport.Key("field.dense", 0, 0, 0);
        FieldChunkKey second = FieldTestSupport.Key("field.dense", 1, 0, 0);
        using FieldWriteBatch firstBatch0 = FieldTestSupport.Begin(store, first);
        FieldTestSupport.Commit(store, firstBatch0);
        using FieldWriteBatch firstBatch1 = FieldTestSupport.Begin(store, first, expectedVersion: 1);
        FieldTestSupport.Commit(store, firstBatch1);
        using FieldWriteBatch secondBatch = FieldTestSupport.Begin(store, second);
        FieldTestSupport.Commit(store, secondBatch);

        Assert.Equal(2, store.GetChunkVersion(first));
        Assert.Equal(1, store.GetChunkVersion(second));
        Assert.Equal(0, store.GetChunkVersion(FieldTestSupport.Key("field.dense", 2, 0, 0)));
    }

    [Fact]
    public void Commit_ChunkAtMaxVersion_ReturnsValidationFailedVersionOverflowAndKeepsValue()
    {
        FieldChunkKey key = FieldTestSupport.Key("field.dense", 0, 0, 0);
        FieldStoreSnapshot snapshot = FieldTestSupport.SnapshotWith(
            chunks:
            [
                FieldTestSupport.ChunkSnapshot(
                    key,
                    version: long.MaxValue,
                    cells: [new FieldCellSnapshot(0, 0, 0, FieldTestSupport.Fixed(1))]),
            ]);
        FieldStore store = FieldStore.Restore(snapshot).Value;
        using FieldWriteBatch batch = FieldTestSupport.Begin(store, key, expectedVersion: long.MaxValue);
        FieldTestSupport.Set(batch, 0, 0, 0, FieldTestSupport.Fixed(2));

        Result<Unit> result = store.Commit(batch);

        FieldTestSupport.AssertUnitFailure(result, ErrorCode.ValidationFailed, FieldErrorReasons.VersionOverflow);
        Assert.Equal(long.MaxValue, store.GetChunkVersion(key));
        Assert.Equal(FieldTestSupport.Fixed(1), FieldTestSupport.ReadValue(store, FieldTestSupport.DenseFieldId, 0, 0, 0));
    }
}
