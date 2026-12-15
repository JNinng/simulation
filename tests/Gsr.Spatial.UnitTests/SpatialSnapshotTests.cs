using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Results;
using Gsr.Abstractions.Serialization;
using Gsr.Spatial.Contracts;
using Gsr.Spatial.Grid;
using Xunit;

namespace Gsr.Spatial.UnitTests;

public sealed class SpatialSnapshotTests
{
    [Fact]
    public void ExportSnapshot_EmptyIndex_ContainsSchemaWorldAndRegisteredFrame()
    {
        GridSpatialIndex index = SpatialTestSupport.Index2D();

        SpatialIndexSnapshot snapshot = index.ExportSnapshot();

        Assert.Equal(SpatialIndexSnapshotContract.Schema, snapshot.Schema);
        Assert.Equal(SpatialIndexSnapshotContract.SchemaVersion, snapshot.SchemaVersion);
        Assert.Equal(SpatialTestSupport.World, snapshot.World);
        Assert.Equal([SpatialTestSupport.Frame2D()], snapshot.Frames);
        Assert.Empty(snapshot.Anchors);
    }

    [Fact]
    public void ExportSnapshot_PopulatedIndex_OrdersFramesAndAnchorsDeterministically()
    {
        GridSpatialIndex index = SpatialTestSupport.IndexWithFrames(
            SpatialTestSupport.Frame2D(id: new SpatialFrameId("z.frame")),
            SpatialTestSupport.Frame2D(id: new SpatialFrameId("a.frame")));
        ObjectRef high = SpatialTestSupport.RefStable(2, 1);
        ObjectRef low = SpatialTestSupport.RefStable(1, 9);
        ObjectRef middle = SpatialTestSupport.RefStable(1, 2);
        Assert.True(index.UpsertAnchor(high, SpatialTestSupport.Anchor(1, 0, frame: new SpatialFrameId("z.frame"))).IsSuccess);
        Assert.True(index.UpsertAnchor(low, SpatialTestSupport.Anchor(2, 0, frame: new SpatialFrameId("a.frame"))).IsSuccess);
        Assert.True(index.UpsertAnchor(middle, SpatialTestSupport.Anchor(3, 0, frame: new SpatialFrameId("a.frame"))).IsSuccess);

        SpatialIndexSnapshot snapshot = index.ExportSnapshot();

        Assert.Equal(
            [new SpatialFrameId("a.frame"), new SpatialFrameId("z.frame")],
            snapshot.Frames.Select(frame => frame.Id).ToArray());
        Assert.Equal([middle, low, high], snapshot.Anchors.Select(entry => entry.Target).ToArray());
        Assert.Equal(SpatialTestSupport.Anchor(2, 0, frame: new SpatialFrameId("a.frame")), snapshot.Anchors[1].Anchor);
    }

    [Fact]
    public void ExportSnapshot_ReturnedCollections_CannotBeMutated()
    {
        GridSpatialIndex index = SpatialTestSupport.Index2D();
        Assert.True(index.UpsertAnchor(SpatialTestSupport.Ref(1), SpatialTestSupport.Anchor(1, 0)).IsSuccess);
        SpatialIndexSnapshot snapshot = index.ExportSnapshot();

        Assert.Throws<NotSupportedException>(() =>
            ((IList<SpatialFrame>)snapshot.Frames).Add(SpatialTestSupport.Frame3D()));
        Assert.Throws<NotSupportedException>(() =>
            ((IList<SpatialAnchorSnapshot>)snapshot.Anchors).Add(
                new SpatialAnchorSnapshot(SpatialTestSupport.Ref(2), SpatialTestSupport.Anchor(2, 0))));
    }

    [Fact]
    public void ExportSnapshot_MutationsAfterExport_PreviousSnapshotUnchanged()
    {
        GridSpatialIndex index = SpatialTestSupport.Index2D();
        Assert.True(index.UpsertAnchor(SpatialTestSupport.Ref(1), SpatialTestSupport.Anchor(1, 0)).IsSuccess);
        SpatialIndexSnapshot snapshot = index.ExportSnapshot();

        Assert.True(index.UpsertAnchor(SpatialTestSupport.Ref(2), SpatialTestSupport.Anchor(2, 0)).IsSuccess);
        Assert.True(index.RemoveAnchor(SpatialTestSupport.Ref(1)).IsSuccess);

        SpatialAnchorSnapshot entry = Assert.Single(snapshot.Anchors);
        Assert.Equal(SpatialTestSupport.Ref(1), entry.Target);
    }

    [Fact]
    public void SnapshotTypes_RuntimeOnlyMembers_AreNotExposed()
    {
        Type[] publicTypes =
        [
            typeof(SpatialIndexSnapshot),
            typeof(SpatialAnchorSnapshot),
            typeof(SpatialAnchor),
            typeof(SpatialFrame),
            typeof(SpatialCoordinate),
            typeof(SpatialFrameId),
        ];

        foreach (Type type in publicTypes)
        {
            foreach (var property in type.GetProperties())
            {
                Assert.False(
                    ReferencesRuntimeOnlyState(property.PropertyType),
                    $"{type.Name}.{property.Name} exposes runtime-only state.");
            }
        }
    }

    [Fact]
    public void Restore_ValidSnapshot_MatchesFramesAnchorsAndQueriesOfOriginal()
    {
        GridSpatialIndex original = BuildPopulatedIndex();
        SpatialIndexSnapshot snapshot = original.ExportSnapshot();

        Result<GridSpatialIndex> restoreResult = GridSpatialIndex.Restore(snapshot);

        Assert.True(restoreResult.IsSuccess);
        GridSpatialIndex restored = restoreResult.Value;
        Assert.True(restored.ValidateIndexConsistency().IsSuccess);
        Assert.Equal(original.EnumerateFrames(), restored.EnumerateFrames());
        SpatialTestSupport.AssertSnapshotsEquivalent(original.ExportSnapshot(), restored.ExportSnapshot());
        AssertEquivalentQuery(original, restored, SpatialTestSupport.Query(SpatialTestSupport.Coord(0, 0), 10));
        AssertEquivalentQuery(original, restored, SpatialTestSupport.Query(
            SpatialTestSupport.Coord(0, 0),
            10,
            frame: SpatialTestSupport.Frame3DId));
        Assert.Equal(
            original.GetAnchor(SpatialTestSupport.Ref(1)).Value,
            restored.GetAnchor(SpatialTestSupport.Ref(1)).Value);
        Assert.Equal(
            original.GetAnchor(SpatialTestSupport.Ref(4)).Value,
            restored.GetAnchor(SpatialTestSupport.Ref(4)).Value);
    }

    [Fact]
    public void Restore_ValidSnapshot_IsIndependentFromOriginalIndex()
    {
        GridSpatialIndex original = BuildPopulatedIndex();
        GridSpatialIndex restored = GridSpatialIndex.Restore(original.ExportSnapshot()).Value;

        Assert.True(original.RemoveAnchor(SpatialTestSupport.Ref(1)).IsSuccess);
        Assert.True(original.UpsertAnchor(SpatialTestSupport.Ref(9), SpatialTestSupport.Anchor(9, 0)).IsSuccess);
        Assert.True(restored.GetAnchor(SpatialTestSupport.Ref(1)).IsSuccess);
        Assert.False(restored.GetAnchor(SpatialTestSupport.Ref(9)).IsSuccess);
        Assert.True(restored.RemoveAnchor(SpatialTestSupport.Ref(2)).IsSuccess);
        Assert.True(original.GetAnchor(SpatialTestSupport.Ref(2)).IsSuccess);
    }

    [Fact]
    public void Restore_UnsortedSnapshot_ProducesDeterministicOrderedIndex()
    {
        SpatialIndexSnapshot snapshot = new(
            SpatialIndexSnapshotContract.Schema,
            SpatialIndexSnapshotContract.SchemaVersion,
            SpatialTestSupport.World,
            [
                SpatialTestSupport.Frame3D(),
                SpatialTestSupport.Frame2D(id: new SpatialFrameId("z.frame")),
                SpatialTestSupport.Frame2D(id: new SpatialFrameId("a.frame")),
            ],
            [
                new SpatialAnchorSnapshot(SpatialTestSupport.RefStable(2, 1), SpatialTestSupport.Anchor(1, 0, frame: new SpatialFrameId("a.frame"))),
                new SpatialAnchorSnapshot(SpatialTestSupport.RefStable(1, 9), SpatialTestSupport.Anchor(2, 0, frame: new SpatialFrameId("a.frame"))),
            ]);

        Result<GridSpatialIndex> result = GridSpatialIndex.Restore(snapshot);

        Assert.True(result.IsSuccess);
        SpatialIndexSnapshot exported = result.Value.ExportSnapshot();
        Assert.Equal(
            [new SpatialFrameId("a.frame"), SpatialTestSupport.Frame3DId, new SpatialFrameId("z.frame")],
            exported.Frames.Select(frame => frame.Id).ToArray());
        Assert.Equal(
            [SpatialTestSupport.RefStable(1, 9), SpatialTestSupport.RefStable(2, 1)],
            exported.Anchors.Select(entry => entry.Target).ToArray());
    }

    [Fact]
    public void Restore_NullSnapshot_ReturnsInvalidArgument()
    {
        Result<GridSpatialIndex> result = GridSpatialIndex.Restore(null);

        SpatialTestSupport.AssertFailure(result, ErrorCode.InvalidArgument, SpatialErrorReasons.SnapshotInvalid);
    }

    [Theory]
    [InlineData("gsr.spatial.other", 1)]
    [InlineData("gsr.spatial.index.snapshot", 2)]
    public void Restore_UnsupportedSchema_ReturnsSchemaMismatch(string schemaId, int version)
    {
        SpatialIndexSnapshot snapshot = ValidSnapshot(schema: new SchemaId(schemaId), schemaVersion: version);

        Result<GridSpatialIndex> result = GridSpatialIndex.Restore(snapshot);

        SpatialTestSupport.AssertFailure(
            result,
            ErrorCode.SchemaMismatch,
            SpatialErrorReasons.SnapshotSchemaMismatch);
    }

    [Fact]
    public void Restore_EmptyWorld_ReturnsValidationFailed()
    {
        SpatialIndexSnapshot snapshot = new(
            SpatialIndexSnapshotContract.Schema,
            SpatialIndexSnapshotContract.SchemaVersion,
            default(WorldId),
            [SpatialTestSupport.Frame2D()],
            []);

        Result<GridSpatialIndex> result = GridSpatialIndex.Restore(snapshot);

        SpatialTestSupport.AssertFailure(result, ErrorCode.ValidationFailed, SpatialErrorReasons.SnapshotInvalid);
    }

    [Fact]
    public void Restore_NullFramesCollection_ReturnsValidationFailed()
    {
        SpatialIndexSnapshot snapshot = new(
            SpatialIndexSnapshotContract.Schema,
            SpatialIndexSnapshotContract.SchemaVersion,
            SpatialTestSupport.World,
            null!,
            []);

        Result<GridSpatialIndex> result = GridSpatialIndex.Restore(snapshot);

        SpatialTestSupport.AssertFailure(result, ErrorCode.ValidationFailed, SpatialErrorReasons.SnapshotInvalid);
    }

    [Fact]
    public void Restore_NullAnchorsCollection_ReturnsValidationFailed()
    {
        SpatialIndexSnapshot snapshot = new(
            SpatialIndexSnapshotContract.Schema,
            SpatialIndexSnapshotContract.SchemaVersion,
            SpatialTestSupport.World,
            [SpatialTestSupport.Frame2D()],
            null!);

        Result<GridSpatialIndex> result = GridSpatialIndex.Restore(snapshot);

        SpatialTestSupport.AssertFailure(result, ErrorCode.ValidationFailed, SpatialErrorReasons.SnapshotInvalid);
    }

    [Fact]
    public void Restore_NullFrameEntry_ReturnsValidationFailed()
    {
        SpatialIndexSnapshot snapshot = ValidSnapshot(frames: [null!]);

        Result<GridSpatialIndex> result = GridSpatialIndex.Restore(snapshot);

        SpatialTestSupport.AssertFailure(result, ErrorCode.ValidationFailed, SpatialErrorReasons.SnapshotInvalid);
    }

    [Fact]
    public void Restore_InvalidFrameEntry_ReturnsValidationFailed()
    {
        SpatialFrame invalid = SpatialTestSupport.Frame2D(quantizationScale: 0);
        SpatialIndexSnapshot snapshot = ValidSnapshot(frames: [invalid]);

        Result<GridSpatialIndex> result = GridSpatialIndex.Restore(snapshot);

        SpatialTestSupport.AssertFailure(result, ErrorCode.ValidationFailed, SpatialErrorReasons.InvalidFrame);
    }

    [Fact]
    public void Restore_DuplicateFrame_ReturnsDuplicateIdentity()
    {
        SpatialIndexSnapshot snapshot = ValidSnapshot(
            frames: [SpatialTestSupport.Frame2D(), SpatialTestSupport.Frame2D()]);

        Result<GridSpatialIndex> result = GridSpatialIndex.Restore(snapshot);

        SpatialTestSupport.AssertFailure(result, ErrorCode.DuplicateIdentity, SpatialErrorReasons.SnapshotInvalid);
    }

    [Fact]
    public void Restore_NullAnchorEntry_ReturnsValidationFailed()
    {
        SpatialIndexSnapshot snapshot = ValidSnapshot(anchors: [null!]);

        Result<GridSpatialIndex> result = GridSpatialIndex.Restore(snapshot);

        SpatialTestSupport.AssertFailure(result, ErrorCode.ValidationFailed, SpatialErrorReasons.SnapshotInvalid);
    }

    [Fact]
    public void Restore_NullAnchorInEntry_ReturnsValidationFailed()
    {
        SpatialIndexSnapshot snapshot = ValidSnapshot(
            anchors: [new SpatialAnchorSnapshot(SpatialTestSupport.Ref(1), null!)]);

        Result<GridSpatialIndex> result = GridSpatialIndex.Restore(snapshot);

        SpatialTestSupport.AssertFailure(result, ErrorCode.ValidationFailed, SpatialErrorReasons.SnapshotInvalid);
    }

    [Fact]
    public void Restore_InvalidAnchorTarget_ReturnsValidationFailed()
    {
        SpatialIndexSnapshot snapshot = ValidSnapshot(
            anchors: [new SpatialAnchorSnapshot(default, SpatialTestSupport.Anchor(1, 0))]);

        Result<GridSpatialIndex> result = GridSpatialIndex.Restore(snapshot);

        SpatialTestSupport.AssertFailure(result, ErrorCode.ValidationFailed, SpatialErrorReasons.SnapshotInvalid);
    }

    [Fact]
    public void Restore_AnchorTargetInOtherWorld_ReturnsWrongWorld()
    {
        SpatialIndexSnapshot snapshot = ValidSnapshot(
            anchors:
            [
                new SpatialAnchorSnapshot(
                    SpatialTestSupport.Ref(1, world: SpatialTestSupport.OtherWorld),
                    SpatialTestSupport.Anchor(1, 0)),
            ]);

        Result<GridSpatialIndex> result = GridSpatialIndex.Restore(snapshot);

        SpatialTestSupport.AssertFailure(result, ErrorCode.WrongWorld, SpatialErrorReasons.WorldMismatch);
    }

    [Fact]
    public void Restore_AnchorWithInvalidFrameId_ReturnsValidationFailed()
    {
        SpatialIndexSnapshot snapshot = ValidSnapshot(
            anchors:
            [
                new SpatialAnchorSnapshot(
                    SpatialTestSupport.Ref(1),
                    SpatialTestSupport.Anchor(1, 0, frame: new SpatialFrameId("bad frame"))),
            ]);

        Result<GridSpatialIndex> result = GridSpatialIndex.Restore(snapshot);

        SpatialTestSupport.AssertFailure(result, ErrorCode.ValidationFailed, SpatialErrorReasons.InvalidFrameId);
    }

    [Fact]
    public void Restore_AnchorWithUnregisteredFrame_ReturnsValidationFailed()
    {
        SpatialIndexSnapshot snapshot = ValidSnapshot(
            anchors:
            [
                new SpatialAnchorSnapshot(
                    SpatialTestSupport.Ref(1),
                    SpatialTestSupport.Anchor(1, 0, frame: new SpatialFrameId("test.missing"))),
            ]);

        Result<GridSpatialIndex> result = GridSpatialIndex.Restore(snapshot);

        SpatialTestSupport.AssertFailure(result, ErrorCode.ValidationFailed, SpatialErrorReasons.FrameNotRegistered);
    }

    [Fact]
    public void Restore_AnchorWith2DNonZeroZ_ReturnsValidationFailed()
    {
        SpatialIndexSnapshot snapshot = ValidSnapshot(
            anchors:
            [
                new SpatialAnchorSnapshot(SpatialTestSupport.Ref(1), SpatialTestSupport.Anchor(1, 0, 1)),
            ]);

        Result<GridSpatialIndex> result = GridSpatialIndex.Restore(snapshot);

        SpatialTestSupport.AssertFailure(result, ErrorCode.ValidationFailed, SpatialErrorReasons.InvalidCoordinate);
    }

    [Fact]
    public void Restore_DuplicateAnchorTarget_ReturnsDuplicateIdentity()
    {
        ObjectRef target = SpatialTestSupport.Ref(1);
        SpatialIndexSnapshot snapshot = ValidSnapshot(
            anchors:
            [
                new SpatialAnchorSnapshot(target, SpatialTestSupport.Anchor(1, 0)),
                new SpatialAnchorSnapshot(target, SpatialTestSupport.Anchor(2, 0)),
            ]);

        Result<GridSpatialIndex> result = GridSpatialIndex.Restore(snapshot);

        SpatialTestSupport.AssertFailure(result, ErrorCode.DuplicateIdentity, SpatialErrorReasons.SnapshotInvalid);
    }

    [Fact]
    public void Restore_AnchorKindDisallowedByWhitelist_ReturnsDomainRejected()
    {
        SpatialIndexSnapshot snapshot = ValidSnapshot(
            anchors:
            [
                new SpatialAnchorSnapshot(SpatialTestSupport.Ref(1), SpatialTestSupport.Anchor(1, 0)),
            ]);

        Result<GridSpatialIndex> result = GridSpatialIndex.Restore(snapshot, [SpatialTestSupport.UnitKind]);

        SpatialTestSupport.AssertFailure(
            result,
            ErrorCode.DomainRejected,
            SpatialErrorReasons.TargetKindNotAllowed);
    }

    [Fact]
    public void Restore_WithTargetPolicy_FiltersQueryResults()
    {
        StubSpatialTargetPolicy policy = new();
        GridSpatialIndex source = SpatialTestSupport.Index2D();
        ObjectRef alive = SpatialTestSupport.Ref(1);
        ObjectRef missing = SpatialTestSupport.Ref(2);
        Assert.True(source.UpsertAnchor(alive, SpatialTestSupport.Anchor(1, 0)).IsSuccess);
        Assert.True(source.UpsertAnchor(missing, SpatialTestSupport.Anchor(2, 0)).IsSuccess);
        policy.SetState(missing, SpatialTargetState.Missing);

        Result<GridSpatialIndex> restored = GridSpatialIndex.Restore(source.ExportSnapshot(), null, policy);

        Assert.True(restored.IsSuccess);
        Result<IReadOnlyList<SpatialCandidate>> result = restored.Value.QueryRadius(
            SpatialTestSupport.Query(SpatialTestSupport.Coord(0, 0), 10));
        Assert.True(result.IsSuccess);
        Assert.Equal(alive, Assert.Single(result.Value).Target);
    }

    [Fact]
    public void Rebuild_ValidSnapshot_ReplacesExistingStateAndMatchesContinuousIndex()
    {
        GridSpatialIndex source = BuildPopulatedIndex();
        SpatialIndexSnapshot snapshot = source.ExportSnapshot();
        GridSpatialIndex target = SpatialTestSupport.Index2D();
        Assert.True(target.UpsertAnchor(SpatialTestSupport.Ref(99), SpatialTestSupport.Anchor(99, 0)).IsSuccess);

        Result<Unit> rebuild = target.Rebuild(snapshot);

        Assert.True(rebuild.IsSuccess);
        Assert.True(target.ValidateIndexConsistency().IsSuccess);
        SpatialTestSupport.AssertFailure(
            target.GetAnchor(SpatialTestSupport.Ref(99)),
            ErrorCode.NotFound,
            SpatialErrorReasons.AnchorNotFound);
        Assert.Equal(source.EnumerateFrames(), target.EnumerateFrames());
        SpatialTestSupport.AssertSnapshotsEquivalent(snapshot, target.ExportSnapshot());
        AssertEquivalentQuery(source, target, SpatialTestSupport.Query(SpatialTestSupport.Coord(0, 0), 10));
    }

    [Fact]
    public void Rebuild_CorruptSnapshot_ReturnsFailureAndKeepsExistingIndexUnchanged()
    {
        GridSpatialIndex index = SpatialTestSupport.Index2D();
        ObjectRef existing = SpatialTestSupport.Ref(1);
        Assert.True(index.UpsertAnchor(existing, SpatialTestSupport.Anchor(1, 0)).IsSuccess);
        SpatialIndexSnapshot corrupt = ValidSnapshot(
            anchors:
            [
                new SpatialAnchorSnapshot(SpatialTestSupport.Ref(2), SpatialTestSupport.Anchor(2, 0, 1)),
            ]);

        Result<Unit> result = index.Rebuild(corrupt);

        SpatialTestSupport.AssertFailure(result, ErrorCode.ValidationFailed, SpatialErrorReasons.InvalidCoordinate);
        Assert.Equal(SpatialTestSupport.Anchor(1, 0), index.GetAnchor(existing).Value);
        Assert.Equal(existing, Assert.Single(
            index.QueryRadius(SpatialTestSupport.Query(SpatialTestSupport.Coord(0, 0), 10)).Value).Target);
        Assert.True(index.ValidateIndexConsistency().IsSuccess);
    }

    [Fact]
    public void Rebuild_NullSnapshot_ReturnsInvalidArgumentAndKeepsExistingIndexUnchanged()
    {
        GridSpatialIndex index = SpatialTestSupport.Index2D();
        ObjectRef existing = SpatialTestSupport.Ref(1);
        Assert.True(index.UpsertAnchor(existing, SpatialTestSupport.Anchor(1, 0)).IsSuccess);

        Result<Unit> result = index.Rebuild(null);

        SpatialTestSupport.AssertFailure(result, ErrorCode.InvalidArgument, SpatialErrorReasons.SnapshotInvalid);
        Assert.True(index.GetAnchor(existing).IsSuccess);
    }

    [Fact]
    public void Rebuild_DuplicateAnchorSnapshot_ReturnsDuplicateIdentityAndKeepsExistingIndexUnchanged()
    {
        GridSpatialIndex index = SpatialTestSupport.Index2D();
        ObjectRef existing = SpatialTestSupport.Ref(1);
        Assert.True(index.UpsertAnchor(existing, SpatialTestSupport.Anchor(1, 0)).IsSuccess);
        ObjectRef duplicateTarget = SpatialTestSupport.Ref(2);
        SpatialIndexSnapshot duplicate = ValidSnapshot(
            anchors:
            [
                new SpatialAnchorSnapshot(duplicateTarget, SpatialTestSupport.Anchor(2, 0)),
                new SpatialAnchorSnapshot(duplicateTarget, SpatialTestSupport.Anchor(3, 0)),
            ]);

        Result<Unit> result = index.Rebuild(duplicate);

        SpatialTestSupport.AssertFailure(result, ErrorCode.DuplicateIdentity, SpatialErrorReasons.SnapshotInvalid);
        Assert.Equal(SpatialTestSupport.Anchor(1, 0), index.GetAnchor(existing).Value);
        Assert.Equal(existing, Assert.Single(
            index.QueryRadius(SpatialTestSupport.Query(SpatialTestSupport.Coord(0, 0), 10)).Value).Target);
    }

    [Fact]
    public void Rebuild_UnregisteredFrameSnapshot_ReturnsFailureAndKeepsExistingIndexUnchanged()
    {
        GridSpatialIndex index = SpatialTestSupport.Index2D();
        ObjectRef existing = SpatialTestSupport.Ref(1);
        Assert.True(index.UpsertAnchor(existing, SpatialTestSupport.Anchor(1, 0)).IsSuccess);
        SpatialIndexSnapshot unregistered = ValidSnapshot(
            anchors:
            [
                new SpatialAnchorSnapshot(
                    SpatialTestSupport.Ref(2),
                    SpatialTestSupport.Anchor(2, 0, frame: new SpatialFrameId("test.missing"))),
            ]);

        Result<Unit> result = index.Rebuild(unregistered);

        SpatialTestSupport.AssertFailure(
            result,
            ErrorCode.ValidationFailed,
            SpatialErrorReasons.FrameNotRegistered);
        Assert.Equal(SpatialTestSupport.Anchor(1, 0), index.GetAnchor(existing).Value);
        Assert.True(index.ValidateIndexConsistency().IsSuccess);
    }

    [Fact]
    public void Rebuild_SnapshotOfOtherWorld_ReturnsWrongWorldAndKeepsExistingIndexUnchanged()
    {
        GridSpatialIndex index = SpatialTestSupport.Index2D();
        ObjectRef existing = SpatialTestSupport.Ref(1);
        Assert.True(index.UpsertAnchor(existing, SpatialTestSupport.Anchor(1, 0)).IsSuccess);
        SpatialIndexSnapshot otherWorld = ValidSnapshot(world: SpatialTestSupport.OtherWorld);

        Result<Unit> result = index.Rebuild(otherWorld);

        SpatialTestSupport.AssertFailure(result, ErrorCode.WrongWorld, SpatialErrorReasons.WorldMismatch);
        Assert.True(index.GetAnchor(existing).IsSuccess);
    }

    [Fact]
    public void Rebuild_LargeIndex_IsDeterministicAcrossInsertionOrderAndRestore()
    {
        const int Count = 512;
        GridSpatialIndex forward = SpatialTestSupport.Index2D();
        GridSpatialIndex reverse = SpatialTestSupport.Index2D();
        for (int offset = 0; offset < Count; offset++)
        {
            ulong low = (ulong)(offset + 1);
            long x = (offset * 17 % 101) - 50;
            long y = (offset * 31 % 97) - 48;
            Assert.True(forward.UpsertAnchor(SpatialTestSupport.Ref(low), SpatialTestSupport.Anchor(x, y)).IsSuccess);
        }

        for (int offset = Count - 1; offset >= 0; offset--)
        {
            ulong low = (ulong)(offset + 1);
            long x = (offset * 17 % 101) - 50;
            long y = (offset * 31 % 97) - 48;
            Assert.True(reverse.UpsertAnchor(SpatialTestSupport.Ref(low), SpatialTestSupport.Anchor(x, y)).IsSuccess);
        }

        SpatialIndexSnapshot forwardSnapshot = forward.ExportSnapshot();
        SpatialIndexSnapshot reverseSnapshot = reverse.ExportSnapshot();
        SpatialTestSupport.AssertSnapshotsEquivalent(forwardSnapshot, reverseSnapshot);
        GridSpatialIndex restored = GridSpatialIndex.Restore(forwardSnapshot).Value;
        GridSpatialIndex rebuilt = SpatialTestSupport.Index2D();
        Assert.True(rebuilt.Rebuild(forwardSnapshot).IsSuccess);

        foreach (long radius in new long[] { 10, 30, 80 })
        {
            SpatialQuery query = SpatialTestSupport.Query(
                SpatialTestSupport.Coord(0, 0),
                radius,
                maxResults: 64);
            IReadOnlyList<SpatialCandidate> expected = forward.QueryRadius(query).Value;
            Assert.NotEmpty(expected);
            Assert.Equal(expected, reverse.QueryRadius(query).Value);
            Assert.Equal(expected, restored.QueryRadius(query).Value);
            Assert.Equal(expected, rebuilt.QueryRadius(query).Value);
        }
    }

    private static GridSpatialIndex BuildPopulatedIndex()
    {
        GridSpatialIndex index = SpatialTestSupport.IndexWithFrames(
            SpatialTestSupport.Frame2D(),
            SpatialTestSupport.Frame3D());
        Assert.True(index.UpsertAnchor(SpatialTestSupport.Ref(1), SpatialTestSupport.Anchor(1, 0)).IsSuccess);
        Assert.True(index.UpsertAnchor(SpatialTestSupport.Ref(2), SpatialTestSupport.Anchor(4, 0)).IsSuccess);
        Assert.True(index.UpsertAnchor(
            SpatialTestSupport.Ref(3),
            SpatialTestSupport.Anchor(0, 0, 5, SpatialTestSupport.Frame3DId)).IsSuccess);
        Assert.True(index.UpsertAnchor(
            SpatialTestSupport.Ref(4),
            SpatialTestSupport.Anchor(3, 0)).IsSuccess);
        Assert.True(index.UpsertAnchor(
            SpatialTestSupport.Ref(4),
            SpatialTestSupport.Anchor(6, 0)).IsSuccess);
        Assert.True(index.UpsertAnchor(SpatialTestSupport.Ref(5), SpatialTestSupport.Anchor(9, 0)).IsSuccess);
        Assert.True(index.RemoveAnchor(SpatialTestSupport.Ref(5)).IsSuccess);
        return index;
    }

    private static void AssertEquivalentQuery(
        GridSpatialIndex expected,
        GridSpatialIndex actual,
        SpatialQuery query)
    {
        Result<IReadOnlyList<SpatialCandidate>> expectedResult = expected.QueryRadius(query);
        Result<IReadOnlyList<SpatialCandidate>> actualResult = actual.QueryRadius(query);
        Assert.True(expectedResult.IsSuccess);
        Assert.True(actualResult.IsSuccess);
        Assert.Equal(expectedResult.Value, actualResult.Value);
    }

    private static SpatialIndexSnapshot ValidSnapshot(
        IReadOnlyList<SpatialFrame>? frames = null,
        IReadOnlyList<SpatialAnchorSnapshot>? anchors = null,
        WorldId? world = null,
        SchemaId? schema = null,
        int schemaVersion = SpatialIndexSnapshotContract.SchemaVersion)
    {
        return new SpatialIndexSnapshot(
            schema ?? SpatialIndexSnapshotContract.Schema,
            schemaVersion,
            world ?? SpatialTestSupport.World,
            frames ?? [SpatialTestSupport.Frame2D()],
            anchors ?? []);
    }

    private static bool ReferencesRuntimeOnlyState(Type type)
    {
        if (type == typeof(RuntimeHandle) ||
            typeof(Delegate).IsAssignableFrom(type) ||
            type == typeof(Thread) ||
            typeof(Task).IsAssignableFrom(type))
        {
            return true;
        }

        if (type.IsArray)
        {
            return ReferencesRuntimeOnlyState(type.GetElementType()!);
        }

        if (type.IsGenericType)
        {
            foreach (Type argument in type.GetGenericArguments())
            {
                if (ReferencesRuntimeOnlyState(argument))
                {
                    return true;
                }
            }
        }

        return false;
    }
}
