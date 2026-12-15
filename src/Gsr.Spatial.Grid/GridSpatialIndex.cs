using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Results;
using Gsr.Spatial.Contracts;

namespace Gsr.Spatial.Grid;

/// <summary>
/// Thread-safe first-version spatial provider backed by a deterministic frame/kind index over quantized anchors.
/// The index owns only candidate data: it never mutates authoritative object state and never performs collision,
/// line-of-sight or navigation resolution. Anchors in frames other than the query frame are never compared.
/// Successful queries return read-only candidate snapshots ordered by
/// <c>(DistanceSquaredQuantized, StableId)</c>; distance arithmetic is exact in <see cref="Int128"/> and
/// <see cref="UInt128"/> and rejects overflow explicitly.
/// </summary>
public sealed class GridSpatialIndex : ISpatialQueryService
{
    /// <summary>Provider budget for one radius query. Larger values fail with <see cref="ErrorCode.BudgetExceeded"/>.</summary>
    public const int MaxAllowedResults = 10_000;

    private readonly object _sync = new();
    private readonly WorldId _world;
    private readonly HashSet<string>? _allowedKinds;
    private readonly ISpatialTargetPolicy? _targetPolicy;
    private Dictionary<SpatialFrameId, SpatialFrame> _frames;
    private Dictionary<ObjectRef, SpatialAnchor> _anchors;
    private Dictionary<AnchorBucketKey, HashSet<ObjectRef>> _buckets;

    /// <summary>
    /// Creates an empty spatial index bound to one world. When <paramref name="allowedTargetKinds"/> is null all
    /// valid object kinds are accepted; a non-null list defines a closed whitelist (an empty list accepts no kinds).
    /// When <paramref name="targetPolicy"/> is null queries evaluate every indexed anchor in the queried frame/kind.
    /// Invalid configuration is a programming error and throws <see cref="ArgumentException"/>.
    /// </summary>
    public GridSpatialIndex(
        WorldId world,
        IReadOnlyList<ObjectKindId>? allowedTargetKinds = null,
        ISpatialTargetPolicy? targetPolicy = null)
    {
        if (world.IsEmpty)
        {
            throw new ArgumentException("World identifier must not be empty.", nameof(world));
        }

        if (!TryBuildAllowedKinds(allowedTargetKinds, out HashSet<string>? allowedKinds, out GsrError configError))
        {
            throw new ArgumentException(
                configError.Detail is null ? configError.Message : $"{configError.Message}: {configError.Detail}",
                nameof(allowedTargetKinds));
        }

        _world = world;
        _allowedKinds = allowedKinds;
        _targetPolicy = targetPolicy;
        _frames = new Dictionary<SpatialFrameId, SpatialFrame>();
        _anchors = new Dictionary<ObjectRef, SpatialAnchor>();
        _buckets = new Dictionary<AnchorBucketKey, HashSet<ObjectRef>>();
    }

    private GridSpatialIndex(
        WorldId world,
        HashSet<string>? allowedKinds,
        ISpatialTargetPolicy? targetPolicy,
        IndexState state)
    {
        _world = world;
        _allowedKinds = allowedKinds;
        _targetPolicy = targetPolicy;
        _frames = state.Frames;
        _anchors = state.Anchors;
        _buckets = state.Buckets;
    }

    /// <summary>World identity owned by this spatial index.</summary>
    public WorldId World => _world;

    /// <summary>
    /// Registers a frame descriptor after validating its identity, dimension, unit, axis convention and positive
    /// quantization scale. Duplicate frame identities are rejected with <see cref="ErrorCode.DuplicateIdentity"/>.
    /// </summary>
    public Result<Unit> RegisterFrame(SpatialFrame? frame)
    {
        if (frame is null)
        {
            return Failure<Unit>(new GsrError(
                ErrorCode.InvalidArgument,
                SpatialErrorReasons.InvalidFrame,
                "Spatial frame is null."));
        }

        Result<Unit> validation = frame.Validate();
        if (!validation.IsSuccess)
        {
            return validation;
        }

        lock (_sync)
        {
            if (_frames.ContainsKey(frame.Id))
            {
                return Failure<Unit>(new GsrError(
                    ErrorCode.DuplicateIdentity,
                    SpatialErrorReasons.FrameAlreadyRegistered,
                    $"SpatialFrameId: '{frame.Id.Value}'."));
            }

            _frames.Add(frame.Id, frame);
            return Result<Unit>.Success(Unit.Value);
        }
    }

    /// <summary>Returns a registered frame descriptor, or NotFound when the identifier is valid but unregistered.</summary>
    public Result<SpatialFrame> GetFrame(SpatialFrameId frameId)
    {
        if (!frameId.IsValid)
        {
            return Failure<SpatialFrame>(new GsrError(
                ErrorCode.InvalidArgument,
                SpatialErrorReasons.InvalidFrameId,
                $"SpatialFrameId: '{frameId.Value}'."));
        }

        lock (_sync)
        {
            if (_frames.TryGetValue(frameId, out SpatialFrame? frame))
            {
                return Result<SpatialFrame>.Success(frame);
            }
        }

        return Failure<SpatialFrame>(new GsrError(
            ErrorCode.NotFound,
            SpatialErrorReasons.FrameNotRegistered,
            $"SpatialFrameId: '{frameId.Value}'."));
    }

    /// <summary>Returns a read-only frame snapshot ordered ascending by frame identifier using ordinal comparison.</summary>
    public IReadOnlyList<SpatialFrame> EnumerateFrames()
    {
        lock (_sync)
        {
            SpatialFrame[] frames = new SpatialFrame[_frames.Count];
            _frames.Values.CopyTo(frames, 0);
            Array.Sort(frames, static (left, right) => string.CompareOrdinal(left.Id.Value, right.Id.Value));
            return Array.AsReadOnly(frames);
        }
    }

    /// <summary>
    /// Inserts or replaces the anchor of <paramref name="target"/> and updates the frame/kind lookup index. All
    /// validation happens before mutation; a failed call leaves existing anchors unchanged. The authoritative object
    /// state is never read or modified.
    /// </summary>
    public Result<Unit> UpsertAnchor(ObjectRef target, SpatialAnchor? anchor)
    {
        Result<Unit> targetValidation = ValidateTargetReference(target);
        if (!targetValidation.IsSuccess)
        {
            return targetValidation;
        }

        if (target.World != _world)
        {
            return Failure<Unit>(new GsrError(
                ErrorCode.WrongWorld,
                SpatialErrorReasons.WorldMismatch,
                $"Target world High={target.World.High}, Low={target.World.Low} does not match index world " +
                $"High={_world.High}, Low={_world.Low}."));
        }

        if (anchor is null)
        {
            return Failure<Unit>(new GsrError(
                ErrorCode.InvalidArgument,
                SpatialErrorReasons.InvalidAnchor,
                "Spatial anchor is null."));
        }

        if (!anchor.Frame.IsValid)
        {
            return Failure<Unit>(new GsrError(
                ErrorCode.InvalidArgument,
                SpatialErrorReasons.InvalidFrameId,
                $"SpatialFrameId: '{anchor.Frame.Value}'."));
        }

        if (!IsKindAllowed(target.Kind))
        {
            return Failure<Unit>(new GsrError(
                ErrorCode.DomainRejected,
                SpatialErrorReasons.TargetKindNotAllowed,
                $"Target kind '{target.Kind.Value}' is not allowed by this spatial index configuration."));
        }

        lock (_sync)
        {
            if (!_frames.TryGetValue(anchor.Frame, out SpatialFrame? frame))
            {
                return Failure<Unit>(new GsrError(
                    ErrorCode.NotFound,
                    SpatialErrorReasons.FrameNotRegistered,
                    $"SpatialFrameId: '{anchor.Frame.Value}'."));
            }

            Result<Unit> coordinateValidation = ValidateCoordinate(anchor.Coordinate, frame.Dimension);
            if (!coordinateValidation.IsSuccess)
            {
                return Result<Unit>.Failure(coordinateValidation.Error);
            }

            if (_anchors.TryGetValue(target, out SpatialAnchor? existing))
            {
                if (existing.Frame == anchor.Frame)
                {
                    if (!BucketContainsLocked(anchor.Frame, target.Kind, target))
                    {
                        throw new InvalidOperationException(
                            "CoreInvariantViolation: anchor is missing from its frame/kind bucket.");
                    }
                }
                else
                {
                    RemoveFromBucketLocked(existing.Frame, target.Kind, target);
                    AddToBucketLocked(anchor.Frame, target.Kind, target);
                }

                _anchors[target] = anchor;
            }
            else
            {
                _anchors.Add(target, anchor);
                AddToBucketLocked(anchor.Frame, target.Kind, target);
            }

            return Result<Unit>.Success(Unit.Value);
        }
    }

    /// <summary>Updates an existing anchor or inserts it when absent. Alias of <see cref="UpsertAnchor"/>.</summary>
    public Result<Unit> UpdateAnchor(ObjectRef target, SpatialAnchor? anchor)
    {
        return UpsertAnchor(target, anchor);
    }

    /// <summary>
    /// Removes the anchor of <paramref name="target"/> when present. Removal is idempotent: a valid target without an
    /// anchor still succeeds so cleanup callers can retry safely.
    /// </summary>
    public Result<Unit> RemoveAnchor(ObjectRef target)
    {
        Result<Unit> targetValidation = ValidateTargetReference(target);
        if (!targetValidation.IsSuccess)
        {
            return targetValidation;
        }

        if (target.World != _world)
        {
            return Failure<Unit>(new GsrError(
                ErrorCode.WrongWorld,
                SpatialErrorReasons.WorldMismatch,
                $"Target world High={target.World.High}, Low={target.World.Low} does not match index world " +
                $"High={_world.High}, Low={_world.Low}."));
        }

        lock (_sync)
        {
            if (_anchors.TryGetValue(target, out SpatialAnchor? existing))
            {
                _anchors.Remove(target);
                RemoveFromBucketLocked(existing.Frame, target.Kind, target);
            }
        }

        return Result<Unit>.Success(Unit.Value);
    }

    /// <summary>Returns the stored anchor for <paramref name="target"/>, or NotFound when no anchor is indexed.</summary>
    public Result<SpatialAnchor> GetAnchor(ObjectRef target)
    {
        Result<Unit> targetValidation = ValidateTargetReference(target);
        if (!targetValidation.IsSuccess)
        {
            return Failure<SpatialAnchor>(targetValidation.Error);
        }

        if (target.World != _world)
        {
            return Failure<SpatialAnchor>(new GsrError(
                ErrorCode.WrongWorld,
                SpatialErrorReasons.WorldMismatch,
                $"Target world High={target.World.High}, Low={target.World.Low} does not match index world " +
                $"High={_world.High}, Low={_world.Low}."));
        }

        lock (_sync)
        {
            if (_anchors.TryGetValue(target, out SpatialAnchor? anchor))
            {
                return Result<SpatialAnchor>.Success(anchor);
            }
        }

        return Failure<SpatialAnchor>(new GsrError(
            ErrorCode.NotFound,
            SpatialErrorReasons.AnchorNotFound,
            $"Target identity High={target.Id.High}, Low={target.Id.Low}, Kind='{target.Kind.Value}'."));
    }

    /// <summary>
    /// Returns indexed candidates in <paramref name="query"/>'s frame whose target kind matches and whose quantized
    /// squared distance from the center is less than or equal to <c>RadiusQuantized^2</c>. Results are read-only and
    /// ordered by <c>(DistanceSquaredQuantized, StableId)</c> with deterministic kind/world tie-breaks, truncated to
    /// <c>MaxResults</c> after sorting. Anchors in other frames are skipped and never compared.
    /// </summary>
    public Result<IReadOnlyList<SpatialCandidate>> QueryRadius(in SpatialQuery query)
    {
        if (!query.Frame.IsValid)
        {
            return Failure<IReadOnlyList<SpatialCandidate>>(new GsrError(
                ErrorCode.InvalidArgument,
                SpatialErrorReasons.InvalidFrameId,
                $"SpatialFrameId: '{query.Frame.Value}'."));
        }

        if (!IsValidKind(query.TargetKind))
        {
            return Failure<IReadOnlyList<SpatialCandidate>>(new GsrError(
                ErrorCode.InvalidArgument,
                SpatialErrorReasons.InvalidTargetKind,
                $"Target kind '{query.TargetKind.Value}' is invalid."));
        }

        if (query.RadiusQuantized < 0)
        {
            return Failure<IReadOnlyList<SpatialCandidate>>(new GsrError(
                ErrorCode.InvalidArgument,
                SpatialErrorReasons.InvalidRadius,
                $"RadiusQuantized must be non-negative, got {query.RadiusQuantized}."));
        }

        if (query.MaxResults <= 0)
        {
            return Failure<IReadOnlyList<SpatialCandidate>>(new GsrError(
                ErrorCode.InvalidArgument,
                SpatialErrorReasons.InvalidMaxResults,
                $"MaxResults must be positive, got {query.MaxResults}."));
        }

        if (query.MaxResults > MaxAllowedResults)
        {
            return Failure<IReadOnlyList<SpatialCandidate>>(new GsrError(
                ErrorCode.BudgetExceeded,
                SpatialErrorReasons.MaxResultsExceeded,
                $"MaxResults {query.MaxResults} exceeds provider limit {MaxAllowedResults}."));
        }

        List<AnchorEntry> entries = new();
        SpatialFrame frame;
        lock (_sync)
        {
            if (!_frames.TryGetValue(query.Frame, out SpatialFrame? found))
            {
                return Failure<IReadOnlyList<SpatialCandidate>>(new GsrError(
                    ErrorCode.NotFound,
                    SpatialErrorReasons.FrameNotRegistered,
                    $"SpatialFrameId: '{query.Frame.Value}'."));
            }

            frame = found;
            Result<Unit> coordinateValidation = ValidateCoordinate(query.Center, frame.Dimension);
            if (!coordinateValidation.IsSuccess)
            {
                return Result<IReadOnlyList<SpatialCandidate>>.Failure(coordinateValidation.Error);
            }

            if (_buckets.TryGetValue(new AnchorBucketKey(query.Frame, query.TargetKind), out HashSet<ObjectRef>? bucket))
            {
                entries.Capacity = bucket.Count;
                foreach (ObjectRef target in bucket)
                {
                    if (!_anchors.TryGetValue(target, out SpatialAnchor? anchor))
                    {
                        throw new InvalidOperationException(
                            "CoreInvariantViolation: frame/kind bucket references a missing anchor.");
                    }

                    if (anchor.Frame != query.Frame)
                    {
                        throw new InvalidOperationException(
                            "CoreInvariantViolation: frame/kind bucket contains an anchor from another frame.");
                    }

                    entries.Add(new AnchorEntry(target, anchor));
                }
            }
        }

        if (entries.Count == 0)
        {
            return Result<IReadOnlyList<SpatialCandidate>>.Success(EmptyCandidates());
        }

        entries.Sort(static (left, right) => CompareTargets(left.Target, right.Target));
        UInt128 radiusSquared = (UInt128)query.RadiusQuantized * (UInt128)query.RadiusQuantized;
        List<SpatialCandidate> candidates = new();
        foreach (AnchorEntry entry in entries)
        {
            if (_targetPolicy is not null)
            {
                Result<SpatialTargetStatus> policyResult = _targetPolicy.ValidateTarget(entry.Target);
                if (!policyResult.IsSuccess)
                {
                    return Result<IReadOnlyList<SpatialCandidate>>.Failure(policyResult.Error);
                }

                SpatialTargetStatus status = policyResult.Value;
                if (!IsSameRef(status.Target, entry.Target))
                {
                    return Failure<IReadOnlyList<SpatialCandidate>>(new GsrError(
                        ErrorCode.ValidationFailed,
                        SpatialErrorReasons.TargetPolicyMismatch,
                        "Spatial target policy returned a status for a different object reference."));
                }

                switch (status.State)
                {
                    case SpatialTargetState.Alive:
                        break;
                    case SpatialTargetState.Missing:
                    case SpatialTargetState.Stale:
                        continue;
                    default:
                        return Failure<IReadOnlyList<SpatialCandidate>>(new GsrError(
                            ErrorCode.ValidationFailed,
                            SpatialErrorReasons.TargetPolicyInvalidState,
                            $"Spatial target policy returned undefined state {(byte)status.State}."));
                }
            }

            if (!TryComputeDistanceSquared(
                    entry.Anchor.Coordinate,
                    query.Center,
                    frame.Dimension,
                    out UInt128 distanceSquared))
            {
                return Failure<IReadOnlyList<SpatialCandidate>>(new GsrError(
                    ErrorCode.ValidationFailed,
                    SpatialErrorReasons.DistanceOverflow,
                    "Quantized squared distance cannot be represented in UInt128."));
            }

            if (distanceSquared <= radiusSquared)
            {
                candidates.Add(new SpatialCandidate(entry.Target, distanceSquared));
            }
        }

        if (candidates.Count == 0)
        {
            return Result<IReadOnlyList<SpatialCandidate>>.Success(EmptyCandidates());
        }

        candidates.Sort(static (left, right) => CompareCandidates(left, right));
        if (candidates.Count > query.MaxResults)
        {
            candidates.RemoveRange(query.MaxResults, candidates.Count - query.MaxResults);
        }

        return Result<IReadOnlyList<SpatialCandidate>>.Success(Array.AsReadOnly(candidates.ToArray()));
    }

    /// <summary>
    /// Exports a deterministic, immutable snapshot containing world identity, frames ordered by frame identifier and
    /// anchors ordered by target identity. Snapshots never include runtime handles, threads, delegates or index
    /// pointers; restore rebuilds the lookup index from logical data only.
    /// </summary>
    public SpatialIndexSnapshot ExportSnapshot()
    {
        lock (_sync)
        {
            SpatialFrame[] frames = new SpatialFrame[_frames.Count];
            _frames.Values.CopyTo(frames, 0);
            Array.Sort(frames, static (left, right) => string.CompareOrdinal(left.Id.Value, right.Id.Value));

            SpatialAnchorSnapshot[] anchors = new SpatialAnchorSnapshot[_anchors.Count];
            int anchorIndex = 0;
            foreach (KeyValuePair<ObjectRef, SpatialAnchor> entry in _anchors)
            {
                anchors[anchorIndex] = new SpatialAnchorSnapshot(entry.Key, entry.Value);
                anchorIndex++;
            }

            Array.Sort(anchors, static (left, right) =>
            {
                int comparison = CompareTargets(left.Target, right.Target);
                if (comparison != 0)
                {
                    return comparison;
                }

                comparison = string.CompareOrdinal(left.Anchor.Frame.Value, right.Anchor.Frame.Value);
                if (comparison != 0)
                {
                    return comparison;
                }

                comparison = left.Anchor.Coordinate.X.CompareTo(right.Anchor.Coordinate.X);
                if (comparison != 0)
                {
                    return comparison;
                }

                comparison = left.Anchor.Coordinate.Y.CompareTo(right.Anchor.Coordinate.Y);
                return comparison != 0
                    ? comparison
                    : left.Anchor.Coordinate.Z.CompareTo(right.Anchor.Coordinate.Z);
            });

            return new SpatialIndexSnapshot(
                SpatialIndexSnapshotContract.Schema,
                SpatialIndexSnapshotContract.SchemaVersion,
                _world,
                Array.AsReadOnly(frames),
                Array.AsReadOnly(anchors));
        }
    }

    /// <summary>
    /// Validates a snapshot and builds a new index without touching any existing index instance. Corrupt, duplicate,
    /// cross-world, unregistered-frame or invalid-coordinate snapshots fail with an explicit error code.
    /// </summary>
    public static Result<GridSpatialIndex> Restore(
        SpatialIndexSnapshot? snapshot,
        IReadOnlyList<ObjectKindId>? allowedTargetKinds = null,
        ISpatialTargetPolicy? targetPolicy = null)
    {
        Result<SpatialIndexSnapshot> envelope = ValidateSnapshotEnvelope(snapshot);
        if (!envelope.IsSuccess)
        {
            return Failure<GridSpatialIndex>(envelope.Error);
        }

        if (!TryBuildAllowedKinds(allowedTargetKinds, out HashSet<string>? allowedKinds, out GsrError configError))
        {
            return Failure<GridSpatialIndex>(configError);
        }

        Result<IndexState> state = BuildState(envelope.Value, allowedKinds);
        if (!state.IsSuccess)
        {
            return Failure<GridSpatialIndex>(state.Error);
        }

        return Result<GridSpatialIndex>.Success(new GridSpatialIndex(
            envelope.Value.World,
            allowedKinds,
            targetPolicy,
            state.Value));
    }

    /// <summary>
    /// Replaces this index's frames and anchors from a validated snapshot bound to the same world. Validation and
    /// index construction happen in staging structures; any failure leaves the existing index unchanged.
    /// </summary>
    public Result<Unit> Rebuild(SpatialIndexSnapshot? snapshot)
    {
        Result<SpatialIndexSnapshot> envelope = ValidateSnapshotEnvelope(snapshot);
        if (!envelope.IsSuccess)
        {
            return Result<Unit>.Failure(envelope.Error);
        }

        SpatialIndexSnapshot validSnapshot = envelope.Value;
        if (validSnapshot.World != _world)
        {
            return Failure<Unit>(new GsrError(
                ErrorCode.WrongWorld,
                SpatialErrorReasons.WorldMismatch,
                $"Snapshot world High={validSnapshot.World.High}, Low={validSnapshot.World.Low} does not match index " +
                $"world High={_world.High}, Low={_world.Low}."));
        }

        Result<IndexState> state = BuildState(validSnapshot, _allowedKinds);
        if (!state.IsSuccess)
        {
            return Result<Unit>.Failure(state.Error);
        }

        lock (_sync)
        {
            _frames = state.Value.Frames;
            _anchors = state.Value.Anchors;
            _buckets = state.Value.Buckets;
        }

        return Result<Unit>.Success(Unit.Value);
    }

    /// <summary>
    /// Verifies that the anchor table, frame registry and frame/kind buckets agree. An inconsistent state is
    /// reported as <see cref="ErrorCode.CoreInvariantViolation"/> and is never repaired silently.
    /// </summary>
    public Result<Unit> ValidateIndexConsistency()
    {
        lock (_sync)
        {
            foreach (KeyValuePair<SpatialFrameId, SpatialFrame> entry in _frames)
            {
                if (entry.Key != entry.Value.Id)
                {
                    return Failure<Unit>(Inconsistent("Frame registry key does not match frame identifier."));
                }

                Result<Unit> frameValidation = entry.Value.Validate();
                if (!frameValidation.IsSuccess)
                {
                    return Failure<Unit>(Inconsistent(
                        $"Frame registry contains an invalid frame: {frameValidation.Error.Message}."));
                }
            }

            Dictionary<AnchorBucketKey, HashSet<ObjectRef>> expected = new();
            foreach (KeyValuePair<ObjectRef, SpatialAnchor> entry in _anchors)
            {
                if (!IsValidTargetReference(entry.Key) || entry.Key.World != _world)
                {
                    return Failure<Unit>(Inconsistent("Anchor table contains an invalid target reference."));
                }

                if (!_frames.TryGetValue(entry.Value.Frame, out SpatialFrame? frame))
                {
                    return Failure<Unit>(Inconsistent("Anchor references an unregistered frame."));
                }

                Result<Unit> coordinateValidation = ValidateCoordinate(entry.Value.Coordinate, frame.Dimension);
                if (!coordinateValidation.IsSuccess)
                {
                    return Failure<Unit>(Inconsistent("Anchor coordinate does not match frame dimension."));
                }

                if (!IsKindAllowed(entry.Key.Kind))
                {
                    return Failure<Unit>(Inconsistent("Anchor target kind is not allowed by index configuration."));
                }

                AnchorBucketKey key = new(entry.Value.Frame, entry.Key.Kind);
                if (!expected.TryGetValue(key, out HashSet<ObjectRef>? bucket))
                {
                    bucket = new HashSet<ObjectRef>();
                    expected.Add(key, bucket);
                }

                bucket.Add(entry.Key);
            }

            if (expected.Count != _buckets.Count)
            {
                return Failure<Unit>(Inconsistent("Bucket count does not match indexed anchors."));
            }

            foreach (KeyValuePair<AnchorBucketKey, HashSet<ObjectRef>> entry in _buckets)
            {
                if (!expected.TryGetValue(entry.Key, out HashSet<ObjectRef>? expectedBucket))
                {
                    return Failure<Unit>(Inconsistent("Index contains an orphan frame/kind bucket."));
                }

                if (entry.Value.Count != expectedBucket.Count || !entry.Value.SetEquals(expectedBucket))
                {
                    return Failure<Unit>(Inconsistent("Bucket contents do not match indexed anchors."));
                }
            }

            return Result<Unit>.Success(Unit.Value);
        }
    }

    private static Result<SpatialIndexSnapshot> ValidateSnapshotEnvelope(SpatialIndexSnapshot? snapshot)
    {
        if (snapshot is null)
        {
            return Failure<SpatialIndexSnapshot>(new GsrError(
                ErrorCode.InvalidArgument,
                SpatialErrorReasons.SnapshotInvalid,
                "Spatial index snapshot is null."));
        }

        if (!string.Equals(
                snapshot.Schema.Value,
                SpatialIndexSnapshotContract.SchemaIdValue,
                StringComparison.Ordinal) ||
            snapshot.SchemaVersion != SpatialIndexSnapshotContract.SchemaVersion)
        {
            return Failure<SpatialIndexSnapshot>(new GsrError(
                ErrorCode.SchemaMismatch,
                SpatialErrorReasons.SnapshotSchemaMismatch,
                $"Snapshot schema '{snapshot.Schema.Value}' version {snapshot.SchemaVersion} is not supported."));
        }

        if (snapshot.World.IsEmpty)
        {
            return Failure<SpatialIndexSnapshot>(new GsrError(
                ErrorCode.ValidationFailed,
                SpatialErrorReasons.SnapshotInvalid,
                "Snapshot world identifier is empty."));
        }

        if (snapshot.Frames is null)
        {
            return Failure<SpatialIndexSnapshot>(new GsrError(
                ErrorCode.ValidationFailed,
                SpatialErrorReasons.SnapshotInvalid,
                "Snapshot frames collection is null."));
        }

        if (snapshot.Anchors is null)
        {
            return Failure<SpatialIndexSnapshot>(new GsrError(
                ErrorCode.ValidationFailed,
                SpatialErrorReasons.SnapshotInvalid,
                "Snapshot anchors collection is null."));
        }

        return Result<SpatialIndexSnapshot>.Success(snapshot);
    }

    private static Result<IndexState> BuildState(SpatialIndexSnapshot snapshot, HashSet<string>? allowedKinds)
    {
        Dictionary<SpatialFrameId, SpatialFrame> frames = new();
        foreach (SpatialFrame? frame in snapshot.Frames)
        {
            if (frame is null)
            {
                return Failure<IndexState>(new GsrError(
                    ErrorCode.ValidationFailed,
                    SpatialErrorReasons.SnapshotInvalid,
                    "Snapshot contains a null spatial frame."));
            }

            Result<Unit> validation = frame.Validate();
            if (!validation.IsSuccess)
            {
                return Failure<IndexState>(AsSnapshotError(validation.Error));
            }

            if (!frames.TryAdd(frame.Id, frame))
            {
                return Failure<IndexState>(new GsrError(
                    ErrorCode.DuplicateIdentity,
                    SpatialErrorReasons.SnapshotInvalid,
                    $"Snapshot contains duplicate spatial frame '{frame.Id.Value}'."));
            }
        }

        Dictionary<ObjectRef, SpatialAnchor> anchors = new();
        Dictionary<AnchorBucketKey, HashSet<ObjectRef>> buckets = new();
        foreach (SpatialAnchorSnapshot? entry in snapshot.Anchors)
        {
            if (entry is null)
            {
                return Failure<IndexState>(new GsrError(
                    ErrorCode.ValidationFailed,
                    SpatialErrorReasons.SnapshotInvalid,
                    "Snapshot contains a null anchor entry."));
            }

            if (entry.Anchor is null)
            {
                return Failure<IndexState>(new GsrError(
                    ErrorCode.ValidationFailed,
                    SpatialErrorReasons.SnapshotInvalid,
                    "Snapshot anchor entry has a null spatial anchor."));
            }

            if (!IsValidTargetReference(entry.Target))
            {
                return Failure<IndexState>(new GsrError(
                    ErrorCode.ValidationFailed,
                    SpatialErrorReasons.SnapshotInvalid,
                    "Snapshot anchor entry has an incomplete or invalid object reference."));
            }

            if (entry.Target.World != snapshot.World)
            {
                return Failure<IndexState>(new GsrError(
                    ErrorCode.WrongWorld,
                    SpatialErrorReasons.WorldMismatch,
                    $"Snapshot anchor target world High={entry.Target.World.High}, Low={entry.Target.World.Low} does " +
                    $"not match snapshot world High={snapshot.World.High}, Low={snapshot.World.Low}."));
            }

            if (!entry.Anchor.Frame.IsValid)
            {
                return Failure<IndexState>(new GsrError(
                    ErrorCode.ValidationFailed,
                    SpatialErrorReasons.InvalidFrameId,
                    $"Snapshot anchor has invalid frame identifier '{entry.Anchor.Frame.Value}'."));
            }

            if (!frames.TryGetValue(entry.Anchor.Frame, out SpatialFrame? frame))
            {
                return Failure<IndexState>(new GsrError(
                    ErrorCode.ValidationFailed,
                    SpatialErrorReasons.FrameNotRegistered,
                    $"Snapshot anchor references unregistered frame '{entry.Anchor.Frame.Value}'."));
            }

            Result<Unit> coordinateValidation = ValidateCoordinate(entry.Anchor.Coordinate, frame.Dimension);
            if (!coordinateValidation.IsSuccess)
            {
                return Failure<IndexState>(AsSnapshotError(coordinateValidation.Error));
            }

            if (allowedKinds is not null && !allowedKinds.Contains(entry.Target.Kind.Value))
            {
                return Failure<IndexState>(new GsrError(
                    ErrorCode.DomainRejected,
                    SpatialErrorReasons.TargetKindNotAllowed,
                    $"Snapshot target kind '{entry.Target.Kind.Value}' is not allowed by this index configuration."));
            }

            if (!anchors.TryAdd(entry.Target, entry.Anchor))
            {
                return Failure<IndexState>(new GsrError(
                    ErrorCode.DuplicateIdentity,
                    SpatialErrorReasons.SnapshotInvalid,
                    $"Snapshot contains duplicate anchor target identity High={entry.Target.Id.High}, " +
                    $"Low={entry.Target.Id.Low}."));
            }

            AddToBucket(buckets, entry.Anchor.Frame, entry.Target.Kind, entry.Target);
        }

        return Result<IndexState>.Success(new IndexState(frames, anchors, buckets));
    }

    private static bool TryBuildAllowedKinds(
        IReadOnlyList<ObjectKindId>? kinds,
        out HashSet<string>? allowedKinds,
        out GsrError error)
    {
        if (kinds is null)
        {
            allowedKinds = null;
            error = default;
            return true;
        }

        HashSet<string> set = new(StringComparer.Ordinal);
        for (int index = 0; index < kinds.Count; index++)
        {
            ObjectKindId kind = kinds[index];
            if (!IsValidKind(kind))
            {
                allowedKinds = null;
                error = new GsrError(
                    ErrorCode.InvalidArgument,
                    SpatialErrorReasons.InvalidTargetKind,
                    $"Allowed target kind at index {index} is invalid.");
                return false;
            }

            set.Add(kind.Value);
        }

        allowedKinds = set;
        error = default;
        return true;
    }

    private static Result<Unit> ValidateTargetReference(ObjectRef target)
    {
        if (!IsValidTargetReference(target))
        {
            return Failure<Unit>(new GsrError(
                ErrorCode.InvalidArgument,
                SpatialErrorReasons.InvalidTarget,
                "Object reference is incomplete or invalid."));
        }

        return Result<Unit>.Success(Unit.Value);
    }

    private static Result<Unit> ValidateCoordinate(SpatialCoordinate coordinate, SpatialDimension dimension)
    {
        if (dimension is not (SpatialDimension.Two or SpatialDimension.Three))
        {
            return Failure<Unit>(new GsrError(
                ErrorCode.InvalidArgument,
                SpatialErrorReasons.InvalidCoordinate,
                $"Spatial dimension value {(byte)dimension} is not supported."));
        }

        if (dimension == SpatialDimension.Two && coordinate.Z != 0)
        {
            return Failure<Unit>(new GsrError(
                ErrorCode.InvalidArgument,
                SpatialErrorReasons.InvalidCoordinate,
                $"2D spatial frame requires Z to be 0, got {coordinate.Z}."));
        }

        return Result<Unit>.Success(Unit.Value);
    }

    private static bool TryComputeDistanceSquared(
        SpatialCoordinate candidate,
        SpatialCoordinate center,
        SpatialDimension dimension,
        out UInt128 distanceSquared)
    {
        if (dimension is not (SpatialDimension.Two or SpatialDimension.Three))
        {
            distanceSquared = 0;
            return false;
        }

        UInt128 sum = 0;
        if (!TryAddAxisDistance(candidate.X, center.X, ref sum) ||
            !TryAddAxisDistance(candidate.Y, center.Y, ref sum))
        {
            distanceSquared = 0;
            return false;
        }

        if (dimension == SpatialDimension.Three && !TryAddAxisDistance(candidate.Z, center.Z, ref sum))
        {
            distanceSquared = 0;
            return false;
        }

        distanceSquared = sum;
        return true;
    }

    private static bool TryAddAxisDistance(long left, long right, ref UInt128 sum)
    {
        Int128 difference = (Int128)left - (Int128)right;
        if (difference < 0)
        {
            difference = -difference;
        }

        UInt128 absolute = (UInt128)difference;
        UInt128 square = absolute * absolute;
        if (sum > UInt128.MaxValue - square)
        {
            return false;
        }

        sum += square;
        return true;
    }

    private static bool IsValidTargetReference(ObjectRef target)
    {
        return !target.World.IsEmpty && !target.Id.IsEmpty && IsValidKind(target.Kind);
    }

    private static bool IsValidKind(ObjectKindId kind)
    {
        string value = kind.Value;
        if (string.IsNullOrEmpty(value) || value.Length > 128)
        {
            return false;
        }

        if (!string.Equals(value, value.Trim(), StringComparison.Ordinal))
        {
            return false;
        }

        foreach (char character in value)
        {
            if (!(char.IsAsciiLetterOrDigit(character) || character is '.' or '_' or '-'))
            {
                return false;
            }
        }

        Result<ObjectKindId> created = ObjectKindId.Create(value);
        return created.IsSuccess && string.Equals(created.Value.Value, value, StringComparison.Ordinal);
    }

    private static bool IsSameRef(ObjectRef left, ObjectRef right)
    {
        return left.World == right.World &&
            left.Id == right.Id &&
            string.Equals(left.Kind.Value, right.Kind.Value, StringComparison.Ordinal);
    }

    private static int CompareTargets(ObjectRef left, ObjectRef right)
    {
        int comparison = left.Id.CompareTo(right.Id);
        if (comparison != 0)
        {
            return comparison;
        }

        comparison = left.World.CompareTo(right.World);
        if (comparison != 0)
        {
            return comparison;
        }

        return string.CompareOrdinal(left.Kind.Value, right.Kind.Value);
    }

    private static int CompareCandidates(SpatialCandidate left, SpatialCandidate right)
    {
        int comparison = left.DistanceSquaredQuantized.CompareTo(right.DistanceSquaredQuantized);
        return comparison != 0 ? comparison : CompareTargets(left.Target, right.Target);
    }

    private static GsrError AsSnapshotError(GsrError error)
    {
        return new GsrError(ErrorCode.ValidationFailed, error.Message, error.Detail);
    }

    private static GsrError Inconsistent(string detail)
    {
        return new GsrError(ErrorCode.CoreInvariantViolation, SpatialErrorReasons.IndexInconsistency, detail);
    }

    private static IReadOnlyList<SpatialCandidate> EmptyCandidates()
    {
        return Array.AsReadOnly(Array.Empty<SpatialCandidate>());
    }

    private static Result<T> Failure<T>(GsrError error) => Result<T>.Failure(error);

    private bool IsKindAllowed(ObjectKindId kind)
    {
        return _allowedKinds is null || _allowedKinds.Contains(kind.Value);
    }

    private bool BucketContainsLocked(SpatialFrameId frameId, ObjectKindId kind, ObjectRef target)
    {
        return _buckets.TryGetValue(new AnchorBucketKey(frameId, kind), out HashSet<ObjectRef>? bucket) &&
            bucket.Contains(target);
    }

    private void AddToBucketLocked(SpatialFrameId frameId, ObjectKindId kind, ObjectRef target)
    {
        AddToBucket(_buckets, frameId, kind, target);
    }

    private static void AddToBucket(
        Dictionary<AnchorBucketKey, HashSet<ObjectRef>> buckets,
        SpatialFrameId frameId,
        ObjectKindId kind,
        ObjectRef target)
    {
        AnchorBucketKey key = new(frameId, kind);
        if (!buckets.TryGetValue(key, out HashSet<ObjectRef>? bucket))
        {
            bucket = new HashSet<ObjectRef>();
            buckets.Add(key, bucket);
        }

        if (!bucket.Add(target))
        {
            throw new InvalidOperationException("CoreInvariantViolation: duplicate anchor in frame/kind bucket.");
        }
    }

    private void RemoveFromBucketLocked(SpatialFrameId frameId, ObjectKindId kind, ObjectRef target)
    {
        AnchorBucketKey key = new(frameId, kind);
        if (!_buckets.TryGetValue(key, out HashSet<ObjectRef>? bucket) || !bucket.Remove(target))
        {
            throw new InvalidOperationException(
                "CoreInvariantViolation: anchor is missing from its frame/kind bucket.");
        }

        if (bucket.Count == 0)
        {
            _buckets.Remove(key);
        }
    }

    private readonly record struct AnchorBucketKey(SpatialFrameId FrameId, ObjectKindId Kind);

    private readonly record struct AnchorEntry(ObjectRef Target, SpatialAnchor Anchor);

    private sealed class IndexState
    {
        internal IndexState(
            Dictionary<SpatialFrameId, SpatialFrame> frames,
            Dictionary<ObjectRef, SpatialAnchor> anchors,
            Dictionary<AnchorBucketKey, HashSet<ObjectRef>> buckets)
        {
            Frames = frames;
            Anchors = anchors;
            Buckets = buckets;
        }

        internal Dictionary<SpatialFrameId, SpatialFrame> Frames { get; }

        internal Dictionary<ObjectRef, SpatialAnchor> Anchors { get; }

        internal Dictionary<AnchorBucketKey, HashSet<ObjectRef>> Buckets { get; }
    }
}
