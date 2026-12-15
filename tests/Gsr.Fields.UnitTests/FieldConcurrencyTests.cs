using Gsr.Abstractions.Numerics;
using Gsr.Abstractions.Results;
using Gsr.Fields.Contracts;
using Xunit;

namespace Gsr.Fields.UnitTests;

public sealed class FieldConcurrencyTests
{
    [Fact]
    public async Task ConcurrentCommits_SameChunkSameExpectedVersion_ExactlyOneSucceeds()
    {
        FieldStore store = FieldTestSupport.DenseStore(minimum: 0, maximum: 100);
        FieldChunkKey key = FieldTestSupport.Key("field.dense", 0, 0, 0);
        using FieldWriteBatch first = FieldTestSupport.Begin(store, key, writerId: "writer.a");
        FieldTestSupport.Set(first, 0, 0, 0, FieldTestSupport.Fixed(10));
        using FieldWriteBatch second = FieldTestSupport.Begin(store, key, writerId: "writer.b");
        FieldTestSupport.Set(second, 0, 0, 0, FieldTestSupport.Fixed(20));
        using ManualResetEventSlim start = new(false);

        Task<Result<Unit>> firstTask = Task.Run(() =>
        {
            start.Wait();
            return store.Commit(first);
        });
        Task<Result<Unit>> secondTask = Task.Run(() =>
        {
            start.Wait();
            return store.Commit(second);
        });
        start.Set();
        Result<Unit>[] results = await Task.WhenAll(firstTask, secondTask);

        Assert.Equal(1, results.Count(result => result.IsSuccess));
        Result<Unit> failed = results.Single(result => !result.IsSuccess);
        FieldTestSupport.AssertUnitFailure(
            failed,
            ErrorCode.ConcurrencyConflict,
            FieldErrorReasons.ExpectedVersionMismatch);
        Assert.Equal(1, store.GetChunkVersion(key));
        Fixed64 expectedValue = results[0].IsSuccess
            ? FieldTestSupport.Fixed(10)
            : FieldTestSupport.Fixed(20);
        Assert.Equal(expectedValue, FieldTestSupport.ReadValue(store, FieldTestSupport.DenseFieldId, 0, 0, 0));
        Assert.Equal([key], store.GetDirtyChunks().ToArray());
        Assert.True(store.ValidateConsistency().IsSuccess);
    }

    [Fact]
    public async Task ConcurrentAtomicCommits_OverlappingChunk_OneSucceedsAndLoserWritesNothing()
    {
        FieldStore store = FieldTestSupport.DenseStore(minimum: 0, maximum: 100);
        FieldChunkKey keyA = FieldTestSupport.Key("field.dense", -1, 0, 0);
        FieldChunkKey keyB = FieldTestSupport.Key("field.dense", 0, 0, 0);
        FieldChunkKey keyC = FieldTestSupport.Key("field.dense", 1, 0, 0);
        using FieldWriteBatch batchA = FieldTestSupport.Begin(store, keyA, writerId: "tx.1");
        FieldTestSupport.Set(batchA, 3, 0, 0, FieldTestSupport.Fixed(11));
        using FieldWriteBatch batchBFirst = FieldTestSupport.Begin(store, keyB, writerId: "tx.1");
        FieldTestSupport.Set(batchBFirst, 0, 0, 0, FieldTestSupport.Fixed(12));
        using FieldWriteBatch batchBSecond = FieldTestSupport.Begin(store, keyB, writerId: "tx.2");
        FieldTestSupport.Set(batchBSecond, 0, 0, 0, FieldTestSupport.Fixed(22));
        using FieldWriteBatch batchC = FieldTestSupport.Begin(store, keyC, writerId: "tx.2");
        FieldTestSupport.Set(batchC, 0, 0, 0, FieldTestSupport.Fixed(23));
        using ManualResetEventSlim start = new(false);

        Task<Result<Unit>> firstTask = Task.Run(() =>
        {
            start.Wait();
            return store.CommitAtomically([batchA, batchBFirst]);
        });
        Task<Result<Unit>> secondTask = Task.Run(() =>
        {
            start.Wait();
            return store.CommitAtomically([batchBSecond, batchC]);
        });
        start.Set();
        Result<Unit>[] results = await Task.WhenAll(firstTask, secondTask);

        Assert.Equal(1, results.Count(result => result.IsSuccess));
        Result<Unit> failed = results.Single(result => !result.IsSuccess);
        FieldTestSupport.AssertUnitFailure(
            failed,
            ErrorCode.ConcurrencyConflict,
            FieldErrorReasons.ExpectedVersionMismatch);
        if (results[0].IsSuccess)
        {
            Assert.Equal(1, store.GetChunkVersion(keyA));
            Assert.Equal(1, store.GetChunkVersion(keyB));
            Assert.Equal(0, store.GetChunkVersion(keyC));
            Assert.Equal(FieldTestSupport.Fixed(11), FieldTestSupport.ReadValue(store, FieldTestSupport.DenseFieldId, -1, 0, 0));
            Assert.Equal(FieldTestSupport.Fixed(12), FieldTestSupport.ReadValue(store, FieldTestSupport.DenseFieldId, 0, 0, 0));
            Assert.Equal(Fixed64.Zero, FieldTestSupport.ReadValue(store, FieldTestSupport.DenseFieldId, 4, 0, 0));
            Assert.Equal([keyA, keyB], store.GetDirtyChunks().ToArray());
        }
        else
        {
            Assert.Equal(0, store.GetChunkVersion(keyA));
            Assert.Equal(1, store.GetChunkVersion(keyB));
            Assert.Equal(1, store.GetChunkVersion(keyC));
            Assert.Equal(Fixed64.Zero, FieldTestSupport.ReadValue(store, FieldTestSupport.DenseFieldId, -1, 0, 0));
            Assert.Equal(FieldTestSupport.Fixed(22), FieldTestSupport.ReadValue(store, FieldTestSupport.DenseFieldId, 0, 0, 0));
            Assert.Equal(FieldTestSupport.Fixed(23), FieldTestSupport.ReadValue(store, FieldTestSupport.DenseFieldId, 4, 0, 0));
            Assert.Equal([keyB, keyC], store.GetDirtyChunks().ToArray());
        }

        Assert.True(store.ValidateConsistency().IsSuccess);
    }

    [Fact]
    public async Task ConcurrentRegisterField_SameDefinition_ExactlyOneSucceeds()
    {
        FieldStore store = new();
        FieldDefinition definition = FieldTestSupport.DenseDefinition();

        Task<Result<Unit>>[] tasks = Enumerable.Range(0, 8)
            .Select(_ => Task.Run(() => store.RegisterField(definition)))
            .ToArray();
        Result<Unit>[] results = await Task.WhenAll(tasks);

        Assert.Equal(1, results.Count(result => result.IsSuccess));
        Result<Unit>[] failures = results.Where(result => !result.IsSuccess).ToArray();
        Assert.Equal(7, failures.Length);
        Assert.All(
            failures,
            failure => FieldTestSupport.AssertUnitFailure(
                failure,
                ErrorCode.DuplicateIdentity,
                FieldErrorReasons.FieldAlreadyRegistered));
        Assert.Single(store.EnumerateFields());
    }

    [Fact]
    public async Task ConcurrentReadsDuringCommits_AlwaysObserveCommittedIntegerValues()
    {
        FieldStore store = FieldTestSupport.DenseStore(minimum: 0, maximum: 100);
        FieldChunkKey key = FieldTestSupport.Key("field.dense", 0, 0, 0);
        const int CommitCount = 40;

        Task<Result<Fixed64>[]>[] readers = Enumerable.Range(0, 4)
            .Select(_ => Task.Run(() =>
            {
                Result<Fixed64>[] reads = new Result<Fixed64>[256];
                for (int index = 0; index < reads.Length; index++)
                {
                    reads[index] = store.Read(FieldTestSupport.DenseFieldId, 0, 0, 0);
                }

                return reads;
            }))
            .ToArray();

        for (int version = 1; version <= CommitCount; version++)
        {
            using FieldWriteBatch batch = FieldTestSupport.Begin(store, key, expectedVersion: version - 1);
            FieldTestSupport.Add(batch, 0, 0, 0, FieldTestSupport.Fixed(1));
            FieldTestSupport.Commit(store, batch);
        }

        Result<Fixed64>[][] results = await Task.WhenAll(readers);

        Assert.All(results.SelectMany(reads => reads), read =>
        {
            Assert.True(read.IsSuccess);
            Assert.True(read.Value.Raw >= 0);
            Assert.True(read.Value.Raw <= FieldTestSupport.Fixed(CommitCount).Raw);
            Assert.Equal(0, read.Value.Raw % Fixed64.One.Raw);
        });
        Assert.Equal(
            FieldTestSupport.Fixed(CommitCount),
            FieldTestSupport.ReadValue(store, FieldTestSupport.DenseFieldId, 0, 0, 0));
        Assert.Equal(CommitCount, store.GetChunkVersion(key));
        Assert.True(store.ValidateConsistency().IsSuccess);
    }
}
