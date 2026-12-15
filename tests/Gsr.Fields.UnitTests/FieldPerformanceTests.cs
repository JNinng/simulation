using Gsr.Abstractions.Numerics;
using Gsr.Abstractions.Results;
using Gsr.Fields.Contracts;
using Xunit;

namespace Gsr.Fields.UnitTests;

public sealed class FieldPerformanceTests
{
    [Fact]
    public void MillionCellDenseGrid_WriteCommitReadAndRestore_IsDeterministic()
    {
        const int EdgeLength = 10;
        const int ChunksPerAxis = 10;
        const int ChunkCount = ChunksPerAxis * ChunksPerAxis * ChunksPerAxis;
        var fieldId = new FieldId("field.soil");
        FieldStore store = FieldTestSupport.Store(new FieldDefinition(
            fieldId,
            "ppm",
            FieldNumericKind.Fixed64,
            1000,
            EdgeLength,
            false,
            FieldTestSupport.Fixed(0),
            FieldTestSupport.Fixed(1000)));
        List<FieldWriteBatch> batches = new(ChunkCount);
        for (int chunkX = 0; chunkX < ChunksPerAxis; chunkX++)
        {
            for (int chunkY = 0; chunkY < ChunksPerAxis; chunkY++)
            {
                for (int chunkZ = 0; chunkZ < ChunksPerAxis; chunkZ++)
                {
                    var key = new FieldChunkKey(fieldId, chunkX, chunkY, chunkZ);
                    Result<FieldWriteBatch> begin = store.BeginWrite(key, 0, "perf.writer");
                    Assert.True(begin.IsSuccess);
                    FieldWriteBatch batch = begin.Value;
                    Assert.True(batch.SetValue(0, 0, 0, FieldTestSupport.Fixed(1)).IsSuccess);
                    Assert.True(batch.SetValue(EdgeLength - 1, EdgeLength - 1, EdgeLength - 1, FieldTestSupport.Fixed(2)).IsSuccess);
                    batches.Add(batch);
                }
            }
        }

        batches.Reverse();
        Result<Unit> commit = store.CommitAtomically(batches);
        Assert.True(commit.IsSuccess, commit.Error.Message);
        foreach (FieldWriteBatch batch in batches)
        {
            batch.Dispose();
        }

        Assert.Equal(ChunkCount, store.GetDirtyChunks().Count);
        for (int chunkX = 0; chunkX < ChunksPerAxis; chunkX++)
        {
            for (int chunkY = 0; chunkY < ChunksPerAxis; chunkY++)
            {
                for (int chunkZ = 0; chunkZ < ChunksPerAxis; chunkZ++)
                {
                    var key = new FieldChunkKey(fieldId, chunkX, chunkY, chunkZ);
                    Assert.Equal(1, store.GetChunkVersion(key));
                }
            }
        }

        VerifyDenseGrid(store, fieldId, EdgeLength, ChunksPerAxis);
        FieldStoreSnapshot snapshot = store.ExportSnapshot();
        Assert.Equal(ChunkCount, snapshot.Chunks.Count);
        Assert.Equal(ChunkCount * 2, snapshot.Chunks.Sum(chunk => chunk.Cells.Count));
        Assert.Equal(ChunkCount, snapshot.DirtyChunks.Count);
        Result<FieldStore> restoreResult = FieldStore.Restore(snapshot);
        Assert.True(restoreResult.IsSuccess, restoreResult.Error.Message);
        FieldStore restored = restoreResult.Value;
        Assert.True(restored.ValidateConsistency().IsSuccess);
        FieldTestSupport.AssertSnapshotsEquivalent(snapshot, restored.ExportSnapshot());
        VerifyDenseGrid(restored, fieldId, EdgeLength, ChunksPerAxis);
        Assert.Equal(snapshot.DirtyChunks.ToArray(), restored.GetDirtyChunks().ToArray());
    }

    private static void VerifyDenseGrid(FieldStore store, FieldId fieldId, int edgeLength, int chunksPerAxis)
    {
        int gridSize = edgeLength * chunksPerAxis;
        int readCount = 0;
        int failures = 0;
        int mismatches = 0;
        long totalRaw = 0;
        for (int x = 0; x < gridSize; x++)
        {
            for (int y = 0; y < gridSize; y++)
            {
                for (int z = 0; z < gridSize; z++)
                {
                    Result<Fixed64> read = store.Read(fieldId, x, y, z);
                    readCount++;
                    if (!read.IsSuccess)
                    {
                        failures++;
                        continue;
                    }

                    bool isLowCorner = x % edgeLength == 0 && y % edgeLength == 0 && z % edgeLength == 0;
                    bool isHighCorner = x % edgeLength == edgeLength - 1 &&
                        y % edgeLength == edgeLength - 1 &&
                        z % edgeLength == edgeLength - 1;
                    long expectedRaw = isLowCorner
                        ? FieldTestSupport.Fixed(1).Raw
                        : isHighCorner
                            ? FieldTestSupport.Fixed(2).Raw
                            : 0;
                    if (read.Value.Raw != expectedRaw)
                    {
                        mismatches++;
                    }

                    totalRaw += read.Value.Raw;
                }
            }
        }

        Assert.Equal(1_000_000, readCount);
        Assert.Equal(0, failures);
        Assert.Equal(0, mismatches);
        long expectedTotalRaw = 1000 * (FieldTestSupport.Fixed(1).Raw + FieldTestSupport.Fixed(2).Raw);
        Assert.Equal(expectedTotalRaw, totalRaw);
    }
}
