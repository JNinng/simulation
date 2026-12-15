using Gsr.Abstractions.Commands;
using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Results;

namespace Gsr.Relations.Contracts;

internal readonly record struct RelationAdjacencyKey(RelationTypeId Type, ObjectRef Endpoint);

internal readonly record struct RelationEndpointUniqueKey(RelationTypeId Type, ObjectRef Endpoint);

internal readonly record struct RelationPairUniqueKey(RelationTypeId Type, ObjectRef Source, ObjectRef Target);

internal sealed record RelationIdempotencyRecord(
    IdempotencyKey Key,
    RelationEdgeId EdgeId,
    string RequestFingerprint);

internal readonly record struct RelationAdjacencyBucketSnapshot(
    RelationAdjacencyKey Key,
    IReadOnlyList<RelationEdgeId> EdgeIds);

/// <summary>
/// Thread-safe authoritative edge table, idempotency history and unique-key occupancy index. Mutations are internal
/// and coordinated by <see cref="RelationService"/> as the single logical committer; public members are read-only
/// diagnostics that return defensive copies.
/// </summary>
public sealed class RelationEdgeStore
{
    private readonly object _sync = new();
    private readonly Dictionary<RelationEdgeId, RelationEdge> _edges = new();
    private readonly Dictionary<IdempotencyKey, RelationIdempotencyRecord> _idempotency = new();
    private readonly HashSet<RelationEdgeId> _usedEdgeIds = new();
    private readonly Dictionary<RelationEndpointUniqueKey, RelationEdgeId> _uniqueSource = new();
    private readonly Dictionary<RelationEndpointUniqueKey, RelationEdgeId> _uniqueTarget = new();
    private readonly Dictionary<RelationPairUniqueKey, RelationEdgeId> _uniquePair = new();

    public int EdgeCount
    {
        get
        {
            lock (_sync)
            {
                return _edges.Count;
            }
        }
    }

    public Result<RelationEdge> GetEdge(RelationEdgeId edgeId)
    {
        if (edgeId.IsEmpty)
        {
            return Result<RelationEdge>.Failure(new GsrError(
                ErrorCode.InvalidArgument,
                RelationErrorReasons.InvalidEdge,
                "RelationEdgeId is empty."));
        }

        lock (_sync)
        {
            if (_edges.TryGetValue(edgeId, out RelationEdge? edge))
            {
                return Result<RelationEdge>.Success(RelationEdgeCopy.Copy(edge));
            }
        }

        return Result<RelationEdge>.Failure(new GsrError(
            ErrorCode.NotFound,
            RelationErrorReasons.EdgeNotFound,
            $"RelationEdgeId: High={edgeId.Value.High}, Low={edgeId.Value.Low}."));
    }

    internal bool TryGetEdge(RelationEdgeId edgeId, out RelationEdge edge)
    {
        lock (_sync)
        {
            if (_edges.TryGetValue(edgeId, out RelationEdge? stored))
            {
                edge = stored;
                return true;
            }
        }

        edge = null!;
        return false;
    }

    internal bool IsEdgeIdUsed(RelationEdgeId edgeId)
    {
        lock (_sync)
        {
            return _usedEdgeIds.Contains(edgeId);
        }
    }

    internal bool TryGetIdempotency(IdempotencyKey key, out RelationIdempotencyRecord record)
    {
        lock (_sync)
        {
            if (_idempotency.TryGetValue(key, out RelationIdempotencyRecord? stored))
            {
                record = stored;
                return true;
            }
        }

        record = null!;
        return false;
    }

    internal Result<Unit> CheckOccupancy(RelationTypeDescriptor descriptor, RelationEdge edge)
    {
        lock (_sync)
        {
            return CheckOccupancyLocked(descriptor, edge);
        }
    }

    internal void AddEdgeAndIdempotency(
        RelationEdge edge,
        RelationTypeDescriptor descriptor,
        RelationIdempotencyRecord record)
    {
        lock (_sync)
        {
            if (_edges.ContainsKey(edge.Id))
            {
                throw new InvalidOperationException("CoreInvariantViolation: edge identity already exists in store.");
            }

            if (_idempotency.ContainsKey(record.Key))
            {
                throw new InvalidOperationException("CoreInvariantViolation: idempotency key already exists in store.");
            }

            if (_usedEdgeIds.Contains(record.EdgeId) || record.EdgeId != edge.Id)
            {
                throw new InvalidOperationException("CoreInvariantViolation: edge identity was already used in store.");
            }

            Result<Unit> occupancy = CheckOccupancyLocked(descriptor, edge);
            if (!occupancy.IsSuccess)
            {
                throw new InvalidOperationException(
                    "CoreInvariantViolation: occupancy changed between validation and commit.");
            }

            AddEdgeUncheckedLocked(edge, descriptor);
            _idempotency.Add(record.Key, record);
            _usedEdgeIds.Add(record.EdgeId);
        }
    }

    internal Result<Unit> AddRestoredIdempotency(RelationIdempotencyRecord record)
    {
        lock (_sync)
        {
            if (_idempotency.ContainsKey(record.Key))
            {
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.DuplicateIdentity,
                    RelationErrorReasons.SnapshotInvalid,
                    $"Snapshot contains duplicate idempotency key '{record.Key.Value}'."));
            }

            if (_usedEdgeIds.Contains(record.EdgeId))
            {
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.DuplicateIdentity,
                    RelationErrorReasons.SnapshotInvalid,
                    $"Snapshot maps multiple idempotency keys to edge identity High={record.EdgeId.Value.High}, " +
                    $"Low={record.EdgeId.Value.Low}."));
            }

            _idempotency.Add(record.Key, record);
            _usedEdgeIds.Add(record.EdgeId);
            return Result<Unit>.Success(Unit.Value);
        }
    }

    internal Result<Unit> AddRestoredEdge(RelationEdge edge, RelationTypeDescriptor descriptor)
    {
        lock (_sync)
        {
            if (_edges.ContainsKey(edge.Id))
            {
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.DuplicateIdentity,
                    RelationErrorReasons.SnapshotInvalid,
                    $"Snapshot contains duplicate edge identity High={edge.Id.Value.High}, Low={edge.Id.Value.Low}."));
            }

            if (!_usedEdgeIds.Contains(edge.Id))
            {
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.ValidationFailed,
                    RelationErrorReasons.SnapshotInvalid,
                    $"Snapshot edge High={edge.Id.Value.High}, Low={edge.Id.Value.Low} has no idempotency record."));
            }

            Result<Unit> occupancy = CheckOccupancyLocked(descriptor, edge);
            if (!occupancy.IsSuccess)
            {
                return occupancy;
            }

            AddEdgeUncheckedLocked(edge, descriptor);
            return Result<Unit>.Success(Unit.Value);
        }
    }

    internal void UpdateEdge(RelationEdge next)
    {
        lock (_sync)
        {
            if (!_edges.TryGetValue(next.Id, out RelationEdge? current))
            {
                throw new InvalidOperationException("CoreInvariantViolation: edge to update is missing from store.");
            }

            if (!SameIdentity(current, next))
            {
                throw new InvalidOperationException("CoreInvariantViolation: edge identity changed during update.");
            }

            _edges[next.Id] = next;
        }
    }

    internal void RemoveEdge(RelationEdge edge, RelationTypeDescriptor descriptor)
    {
        lock (_sync)
        {
            if (!_edges.ContainsKey(edge.Id))
            {
                throw new InvalidOperationException("CoreInvariantViolation: edge to remove is missing from store.");
            }

            RelationEndpointUniqueKey sourceKey = new(descriptor.Type, edge.Source);
            RelationEndpointUniqueKey targetKey = new(descriptor.Type, edge.Target);
            RelationPairUniqueKey pairKey = new(descriptor.Type, edge.Source, edge.Target);
            if (RelationConstraintRules.RequireSourceUnique(descriptor) &&
                (!_uniqueSource.TryGetValue(sourceKey, out RelationEdgeId sourceOwner) || sourceOwner != edge.Id))
            {
                throw new InvalidOperationException("CoreInvariantViolation: source unique key owner mismatch.");
            }

            if (RelationConstraintRules.RequireTargetUnique(descriptor) &&
                (!_uniqueTarget.TryGetValue(targetKey, out RelationEdgeId targetOwner) || targetOwner != edge.Id))
            {
                throw new InvalidOperationException("CoreInvariantViolation: target unique key owner mismatch.");
            }

            if (RelationConstraintRules.RequirePairUnique(descriptor) &&
                (!_uniquePair.TryGetValue(pairKey, out RelationEdgeId pairOwner) || pairOwner != edge.Id))
            {
                throw new InvalidOperationException("CoreInvariantViolation: pair unique key owner mismatch.");
            }

            _edges.Remove(edge.Id);
            if (RelationConstraintRules.RequireSourceUnique(descriptor))
            {
                _uniqueSource.Remove(sourceKey);
            }

            if (RelationConstraintRules.RequireTargetUnique(descriptor))
            {
                _uniqueTarget.Remove(targetKey);
            }

            if (RelationConstraintRules.RequirePairUnique(descriptor))
            {
                _uniquePair.Remove(pairKey);
            }
        }
    }

    internal IReadOnlyList<RelationEdge> SnapshotEdges()
    {
        lock (_sync)
        {
            return new List<RelationEdge>(_edges.Values);
        }
    }

    internal IReadOnlyList<RelationIdempotencyRecord> SnapshotIdempotency()
    {
        lock (_sync)
        {
            return new List<RelationIdempotencyRecord>(_idempotency.Values);
        }
    }

    internal Result<Unit> ValidateConsistency(RelationTypeRegistry registry)
    {
        lock (_sync)
        {
            List<RelationEdge> edges = new(_edges.Values);
            edges.Sort(static (left, right) => left.Id.CompareTo(right.Id));
            foreach (RelationEdge edge in edges)
            {
                if (edge.Id.IsEmpty || !edge.Type.IsValid || edge.Version < 1)
                {
                    return Inconsistent("Stored edge has an invalid identity, type or version.");
                }

                if (!registry.TryGet(edge.Type, out RelationTypeDescriptor descriptor))
                {
                    return Inconsistent(
                        $"Stored edge references unregistered relation type '{edge.Type.Value}'.");
                }

                Result<Unit> shape = RelationEdgeRules.ValidateShape(edge, descriptor);
                if (!shape.IsSuccess)
                {
                    return Inconsistent(
                        $"Stored edge violates relation type shape: {shape.Error.Message} {shape.Error.Detail}");
                }

                RelationEndpointUniqueKey sourceKey = new(edge.Type, edge.Source);
                RelationEndpointUniqueKey targetKey = new(edge.Type, edge.Target);
                RelationPairUniqueKey pairKey = new(edge.Type, edge.Source, edge.Target);
                if (RelationConstraintRules.RequireSourceUnique(descriptor) &&
                    (!_uniqueSource.TryGetValue(sourceKey, out RelationEdgeId sourceOwner) ||
                     sourceOwner != edge.Id))
                {
                    return Inconsistent("Source unique key occupancy does not match stored edges.");
                }

                if (RelationConstraintRules.RequireTargetUnique(descriptor) &&
                    (!_uniqueTarget.TryGetValue(targetKey, out RelationEdgeId targetOwner) ||
                     targetOwner != edge.Id))
                {
                    return Inconsistent("Target unique key occupancy does not match stored edges.");
                }

                if (RelationConstraintRules.RequirePairUnique(descriptor) &&
                    (!_uniquePair.TryGetValue(pairKey, out RelationEdgeId pairOwner) ||
                     pairOwner != edge.Id))
                {
                    return Inconsistent("Pair unique key occupancy does not match stored edges.");
                }

                if (!_usedEdgeIds.Contains(edge.Id))
                {
                    return Inconsistent("Active edge is missing from the used edge identity set.");
                }
            }

            List<KeyValuePair<RelationEndpointUniqueKey, RelationEdgeId>> sourceEntries =
                new(_uniqueSource);
            sourceEntries.Sort(static (left, right) => CompareEndpointUniqueKeys(left.Key, right.Key));
            foreach (KeyValuePair<RelationEndpointUniqueKey, RelationEdgeId> entry in sourceEntries)
            {
                if (!_edges.TryGetValue(entry.Value, out RelationEdge? edge) ||
                    !registry.TryGet(entry.Key.Type, out RelationTypeDescriptor descriptor) ||
                    !RelationConstraintRules.RequireSourceUnique(descriptor) ||
                    edge.Type != entry.Key.Type ||
                    !RelationContractValidation.IsSameRef(edge.Source, entry.Key.Endpoint))
                {
                    return Inconsistent("Source unique key index contains an orphan or mismatched entry.");
                }
            }

            List<KeyValuePair<RelationEndpointUniqueKey, RelationEdgeId>> targetEntries =
                new(_uniqueTarget);
            targetEntries.Sort(static (left, right) => CompareEndpointUniqueKeys(left.Key, right.Key));
            foreach (KeyValuePair<RelationEndpointUniqueKey, RelationEdgeId> entry in targetEntries)
            {
                if (!_edges.TryGetValue(entry.Value, out RelationEdge? edge) ||
                    !registry.TryGet(entry.Key.Type, out RelationTypeDescriptor descriptor) ||
                    !RelationConstraintRules.RequireTargetUnique(descriptor) ||
                    edge.Type != entry.Key.Type ||
                    !RelationContractValidation.IsSameRef(edge.Target, entry.Key.Endpoint))
                {
                    return Inconsistent("Target unique key index contains an orphan or mismatched entry.");
                }
            }

            List<KeyValuePair<RelationPairUniqueKey, RelationEdgeId>> pairEntries = new(_uniquePair);
            pairEntries.Sort(static (left, right) => ComparePairUniqueKeys(left.Key, right.Key));
            foreach (KeyValuePair<RelationPairUniqueKey, RelationEdgeId> entry in pairEntries)
            {
                if (!_edges.TryGetValue(entry.Value, out RelationEdge? edge) ||
                    !registry.TryGet(entry.Key.Type, out RelationTypeDescriptor descriptor) ||
                    !RelationConstraintRules.RequirePairUnique(descriptor) ||
                    edge.Type != entry.Key.Type ||
                    !RelationContractValidation.IsSameRef(edge.Source, entry.Key.Source) ||
                    !RelationContractValidation.IsSameRef(edge.Target, entry.Key.Target))
                {
                    return Inconsistent("Pair unique key index contains an orphan or mismatched entry.");
                }
            }

            if (_usedEdgeIds.Count != _idempotency.Count)
            {
                return Inconsistent("Used edge identity count does not match idempotency record count.");
            }

            List<KeyValuePair<IdempotencyKey, RelationIdempotencyRecord>> records = new(_idempotency);
            records.Sort(static (left, right) => left.Key.CompareTo(right.Key));
            foreach (KeyValuePair<IdempotencyKey, RelationIdempotencyRecord> entry in records)
            {
                RelationIdempotencyRecord record = entry.Value;
                if (record.Key != entry.Key ||
                    !RelationContractValidation.IsValidIdempotencyKey(record.Key) ||
                    record.EdgeId.IsEmpty ||
                    !RelationContractValidation.IsValidFingerprint(record.RequestFingerprint) ||
                    !_usedEdgeIds.Contains(record.EdgeId))
                {
                    return Inconsistent("Idempotency index contains an invalid record.");
                }
            }

            return Result<Unit>.Success(Unit.Value);
        }
    }

    private static bool SameIdentity(RelationEdge left, RelationEdge right)
    {
        return left.Id == right.Id &&
            left.Type == right.Type &&
            RelationContractValidation.IsSameRef(left.Source, right.Source) &&
            RelationContractValidation.IsSameRef(left.Target, right.Target);
    }

    private Result<Unit> CheckOccupancyLocked(RelationTypeDescriptor descriptor, RelationEdge edge)
    {
        if (RelationConstraintRules.RequireSourceUnique(descriptor) &&
            _uniqueSource.ContainsKey(new RelationEndpointUniqueKey(descriptor.Type, edge.Source)))
        {
            return Result<Unit>.Failure(OccupancyConflict(descriptor, edge, "source"));
        }

        if (RelationConstraintRules.RequireTargetUnique(descriptor) &&
            _uniqueTarget.ContainsKey(new RelationEndpointUniqueKey(descriptor.Type, edge.Target)))
        {
            return Result<Unit>.Failure(OccupancyConflict(descriptor, edge, "target"));
        }

        if (RelationConstraintRules.RequirePairUnique(descriptor) &&
            _uniquePair.ContainsKey(new RelationPairUniqueKey(descriptor.Type, edge.Source, edge.Target)))
        {
            return Result<Unit>.Failure(OccupancyConflict(descriptor, edge, "source-target pair"));
        }

        return Result<Unit>.Success(Unit.Value);
    }

    private static GsrError OccupancyConflict(RelationTypeDescriptor descriptor, RelationEdge edge, string constraint)
    {
        bool multiplicityConstraint = constraint switch
        {
            "source" => descriptor.Multiplicity == RelationMultiplicity.OneToOne,
            "target" => descriptor.Multiplicity is RelationMultiplicity.OneToOne or RelationMultiplicity.OneToMany,
            _ => false,
        };
        string reason = multiplicityConstraint
            ? RelationErrorReasons.MultiplicityConflict
            : RelationErrorReasons.UniqueKeyConflict;
        return new GsrError(
            ErrorCode.DomainRejected,
            reason,
            $"RelationType '{descriptor.Type.Value}' {constraint} constraint is already occupied " +
            $"(source High={edge.Source.Id.High}, Low={edge.Source.Id.Low}; " +
            $"target High={edge.Target.Id.High}, Low={edge.Target.Id.Low}).");
    }

    private void AddEdgeUncheckedLocked(RelationEdge edge, RelationTypeDescriptor descriptor)
    {
        _edges.Add(edge.Id, edge);
        if (RelationConstraintRules.RequireSourceUnique(descriptor))
        {
            _uniqueSource.Add(new RelationEndpointUniqueKey(descriptor.Type, edge.Source), edge.Id);
        }

        if (RelationConstraintRules.RequireTargetUnique(descriptor))
        {
            _uniqueTarget.Add(new RelationEndpointUniqueKey(descriptor.Type, edge.Target), edge.Id);
        }

        if (RelationConstraintRules.RequirePairUnique(descriptor))
        {
            _uniquePair.Add(new RelationPairUniqueKey(descriptor.Type, edge.Source, edge.Target), edge.Id);
        }
    }

    private static int CompareEndpointUniqueKeys(RelationEndpointUniqueKey left, RelationEndpointUniqueKey right)
    {
        int comparison = left.Type.CompareTo(right.Type);
        if (comparison != 0)
        {
            return comparison;
        }

        comparison = left.Endpoint.Id.CompareTo(right.Endpoint.Id);
        if (comparison != 0)
        {
            return comparison;
        }

        comparison = left.Endpoint.World.CompareTo(right.Endpoint.World);
        return comparison != 0
            ? comparison
            : string.CompareOrdinal(left.Endpoint.Kind.Value, right.Endpoint.Kind.Value);
    }

    private static int ComparePairUniqueKeys(RelationPairUniqueKey left, RelationPairUniqueKey right)
    {
        int comparison = left.Type.CompareTo(right.Type);
        if (comparison != 0)
        {
            return comparison;
        }

        comparison = left.Source.Id.CompareTo(right.Source.Id);
        if (comparison != 0)
        {
            return comparison;
        }

        comparison = left.Target.Id.CompareTo(right.Target.Id);
        if (comparison != 0)
        {
            return comparison;
        }

        comparison = left.Source.World.CompareTo(right.Source.World);
        if (comparison != 0)
        {
            return comparison;
        }

        return string.CompareOrdinal(left.Source.Kind.Value, right.Source.Kind.Value);
    }

    private static Result<Unit> Inconsistent(string detail)
    {
        return Result<Unit>.Failure(new GsrError(
            ErrorCode.CoreInvariantViolation,
            RelationErrorReasons.IndexInconsistency,
            detail));
    }
}

/// <summary>
/// Thread-safe bidirectional adjacency index owned by <see cref="RelationService"/>. Writes are internal and always
/// applied together with the authoritative edge store under the service commit lock. Public methods return read-only
/// copies; ordering never depends on insertion order.
/// </summary>
public sealed class RelationIndex
{
    private readonly object _sync = new();
    private readonly Dictionary<RelationAdjacencyKey, HashSet<RelationEdgeId>> _outgoing = new();
    private readonly Dictionary<RelationAdjacencyKey, HashSet<RelationEdgeId>> _incoming = new();

    public IReadOnlyList<RelationEdgeId> GetOutgoingEdgeIds(RelationTypeId type, ObjectRef source)
    {
        if (!type.IsValid || !RelationContractValidation.IsValidRef(source))
        {
            return Array.Empty<RelationEdgeId>();
        }

        return GetEdgeIds(_outgoing, new RelationAdjacencyKey(type, source));
    }

    public IReadOnlyList<RelationEdgeId> GetIncomingEdgeIds(RelationTypeId type, ObjectRef target)
    {
        if (!type.IsValid || !RelationContractValidation.IsValidRef(target))
        {
            return Array.Empty<RelationEdgeId>();
        }

        return GetEdgeIds(_incoming, new RelationAdjacencyKey(type, target));
    }

    public Result<Unit> ValidateConsistency()
    {
        lock (_sync)
        {
            Result<HashSet<RelationEdgeId>> outgoing = ValidateBuckets(_outgoing, "outgoing");
            if (!outgoing.IsSuccess)
            {
                return Result<Unit>.Failure(outgoing.Error);
            }

            Result<HashSet<RelationEdgeId>> incoming = ValidateBuckets(_incoming, "incoming");
            if (!incoming.IsSuccess)
            {
                return Result<Unit>.Failure(incoming.Error);
            }

            HashSet<RelationEdgeId> outgoingIds = outgoing.Value;
            HashSet<RelationEdgeId> incomingIds = incoming.Value;
            if (outgoingIds.Count != incomingIds.Count || !outgoingIds.SetEquals(incomingIds))
            {
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.CoreInvariantViolation,
                    RelationErrorReasons.IndexInconsistency,
                    "Forward and reverse adjacency indexes contain different edge sets."));
            }

            return Result<Unit>.Success(Unit.Value);
        }
    }

    internal void Add(RelationEdge edge)
    {
        lock (_sync)
        {
            RelationAdjacencyKey outgoingKey = new(edge.Type, edge.Source);
            RelationAdjacencyKey incomingKey = new(edge.Type, edge.Target);
            if (_outgoing.TryGetValue(outgoingKey, out HashSet<RelationEdgeId>? outgoing) &&
                outgoing.Contains(edge.Id))
            {
                throw new InvalidOperationException("CoreInvariantViolation: outgoing adjacency already contains edge.");
            }

            if (_incoming.TryGetValue(incomingKey, out HashSet<RelationEdgeId>? incoming) &&
                incoming.Contains(edge.Id))
            {
                throw new InvalidOperationException("CoreInvariantViolation: incoming adjacency already contains edge.");
            }

            AddUncheckedLocked(_outgoing, outgoingKey, edge.Id);
            AddUncheckedLocked(_incoming, incomingKey, edge.Id);
        }
    }

    internal void Update(RelationEdge previous, RelationEdge next)
    {
        lock (_sync)
        {
            RelationAdjacencyKey previousOutgoing = new(previous.Type, previous.Source);
            RelationAdjacencyKey nextOutgoing = new(next.Type, next.Source);
            RelationAdjacencyKey previousIncoming = new(previous.Type, previous.Target);
            RelationAdjacencyKey nextIncoming = new(next.Type, next.Target);
            if (previous.Id != next.Id ||
                previous.Type != next.Type ||
                !RelationContractValidation.IsSameRef(previous.Source, next.Source) ||
                !RelationContractValidation.IsSameRef(previous.Target, next.Target) ||
                !previousOutgoing.Equals(nextOutgoing) ||
                !previousIncoming.Equals(nextIncoming))
            {
                throw new InvalidOperationException("CoreInvariantViolation: adjacency keys cannot change on update.");
            }

            if (!ContainsLocked(_outgoing, previousOutgoing, previous.Id) ||
                !ContainsLocked(_incoming, previousIncoming, previous.Id))
            {
                throw new InvalidOperationException("CoreInvariantViolation: edge is missing from adjacency on update.");
            }

            RemoveUncheckedLocked(_outgoing, previousOutgoing, previous.Id);
            RemoveUncheckedLocked(_incoming, previousIncoming, previous.Id);
            AddUncheckedLocked(_outgoing, nextOutgoing, next.Id);
            AddUncheckedLocked(_incoming, nextIncoming, next.Id);
        }
    }

    internal void Remove(RelationEdge edge)
    {
        lock (_sync)
        {
            RelationAdjacencyKey outgoingKey = new(edge.Type, edge.Source);
            RelationAdjacencyKey incomingKey = new(edge.Type, edge.Target);
            if (!ContainsLocked(_outgoing, outgoingKey, edge.Id) ||
                !ContainsLocked(_incoming, incomingKey, edge.Id))
            {
                throw new InvalidOperationException("CoreInvariantViolation: edge is missing from adjacency on remove.");
            }

            RemoveUncheckedLocked(_outgoing, outgoingKey, edge.Id);
            RemoveUncheckedLocked(_incoming, incomingKey, edge.Id);
        }
    }

    internal IReadOnlyList<RelationAdjacencyBucketSnapshot> SnapshotOutgoingBuckets()
    {
        return SnapshotBuckets(_outgoing);
    }

    internal IReadOnlyList<RelationAdjacencyBucketSnapshot> SnapshotIncomingBuckets()
    {
        return SnapshotBuckets(_incoming);
    }

    private IReadOnlyList<RelationEdgeId> GetEdgeIds(
        Dictionary<RelationAdjacencyKey, HashSet<RelationEdgeId>> buckets,
        RelationAdjacencyKey key)
    {
        lock (_sync)
        {
            if (!buckets.TryGetValue(key, out HashSet<RelationEdgeId>? bucket))
            {
                return Array.Empty<RelationEdgeId>();
            }

            RelationEdgeId[] result = new RelationEdgeId[bucket.Count];
            bucket.CopyTo(result);
            Array.Sort(result, static (left, right) => left.CompareTo(right));
            return Array.AsReadOnly(result);
        }
    }

    private static Result<HashSet<RelationEdgeId>> ValidateBuckets(
        Dictionary<RelationAdjacencyKey, HashSet<RelationEdgeId>> buckets,
        string direction)
    {
        HashSet<RelationEdgeId> seen = new();
        List<KeyValuePair<RelationAdjacencyKey, HashSet<RelationEdgeId>>> entries = new(buckets);
        entries.Sort(static (left, right) => CompareAdjacencyKeys(left.Key, right.Key));
        foreach (KeyValuePair<RelationAdjacencyKey, HashSet<RelationEdgeId>> entry in entries)
        {
            if (!entry.Key.Type.IsValid || !RelationContractValidation.IsValidRef(entry.Key.Endpoint))
            {
                return Failure($"{direction} adjacency bucket has an invalid key.");
            }

            if (entry.Value.Count == 0)
            {
                return Failure($"{direction} adjacency bucket is empty.");
            }

            List<RelationEdgeId> ids = new(entry.Value);
            ids.Sort(static (left, right) => left.CompareTo(right));
            foreach (RelationEdgeId id in ids)
            {
                if (id.IsEmpty)
                {
                    return Failure($"{direction} adjacency contains an empty edge identity.");
                }

                if (!seen.Add(id))
                {
                    return Failure($"{direction} adjacency contains a duplicate edge reference.");
                }
            }
        }

        return Result<HashSet<RelationEdgeId>>.Success(seen);
    }

    private IReadOnlyList<RelationAdjacencyBucketSnapshot> SnapshotBuckets(
        Dictionary<RelationAdjacencyKey, HashSet<RelationEdgeId>> buckets)
    {
        lock (_sync)
        {
            List<RelationAdjacencyBucketSnapshot> snapshot = new(buckets.Count);
            foreach (KeyValuePair<RelationAdjacencyKey, HashSet<RelationEdgeId>> entry in buckets)
            {
                RelationEdgeId[] ids = new RelationEdgeId[entry.Value.Count];
                entry.Value.CopyTo(ids);
                Array.Sort(ids, static (left, right) => left.CompareTo(right));
                snapshot.Add(new RelationAdjacencyBucketSnapshot(entry.Key, Array.AsReadOnly(ids)));
            }

            snapshot.Sort(static (left, right) => CompareAdjacencyKeys(left.Key, right.Key));
            return snapshot;
        }
    }

    private static void AddUncheckedLocked(
        Dictionary<RelationAdjacencyKey, HashSet<RelationEdgeId>> buckets,
        RelationAdjacencyKey key,
        RelationEdgeId edgeId)
    {
        if (!buckets.TryGetValue(key, out HashSet<RelationEdgeId>? bucket))
        {
            bucket = new HashSet<RelationEdgeId>();
            buckets.Add(key, bucket);
        }

        if (!bucket.Add(edgeId))
        {
            throw new InvalidOperationException("CoreInvariantViolation: duplicate adjacency edge reference.");
        }
    }

    private static bool ContainsLocked(
        Dictionary<RelationAdjacencyKey, HashSet<RelationEdgeId>> buckets,
        RelationAdjacencyKey key,
        RelationEdgeId edgeId)
    {
        return buckets.TryGetValue(key, out HashSet<RelationEdgeId>? bucket) && bucket.Contains(edgeId);
    }

    private static void RemoveUncheckedLocked(
        Dictionary<RelationAdjacencyKey, HashSet<RelationEdgeId>> buckets,
        RelationAdjacencyKey key,
        RelationEdgeId edgeId)
    {
        if (!buckets.TryGetValue(key, out HashSet<RelationEdgeId>? bucket) || !bucket.Remove(edgeId))
        {
            throw new InvalidOperationException("CoreInvariantViolation: adjacency edge reference is missing.");
        }

        if (bucket.Count == 0)
        {
            buckets.Remove(key);
        }
    }

    private static int CompareAdjacencyKeys(RelationAdjacencyKey left, RelationAdjacencyKey right)
    {
        int comparison = left.Type.CompareTo(right.Type);
        if (comparison != 0)
        {
            return comparison;
        }

        comparison = left.Endpoint.Id.CompareTo(right.Endpoint.Id);
        if (comparison != 0)
        {
            return comparison;
        }

        comparison = left.Endpoint.World.CompareTo(right.Endpoint.World);
        return comparison != 0
            ? comparison
            : string.CompareOrdinal(left.Endpoint.Kind.Value, right.Endpoint.Kind.Value);
    }

    private static Result<HashSet<RelationEdgeId>> Failure(string detail)
    {
        return Result<HashSet<RelationEdgeId>>.Failure(new GsrError(
            ErrorCode.CoreInvariantViolation,
            RelationErrorReasons.IndexInconsistency,
            detail));
    }
}
