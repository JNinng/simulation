using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using Gsr.Abstractions.Commands;
using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Results;

namespace Gsr.Relations.Contracts;

/// <summary>
/// Authoritative typed relation graph service (API-REL-001). A single logical committer guards the edge table,
/// idempotency history, unique-key occupancy and bidirectional adjacency indexes under one lock. Every mutation
/// validates all business rules before changing state, so failed operations never leave partial index or edge data.
/// </summary>
public sealed class RelationService : IRelationService
{
    private const string EdgeIdDerivationNamespace = "gsr.relations.edge";
    private const ulong EdgeIdDerivationOrdinal = 1;
    private const int CanonicalVersion = 1;
    private const string FingerprintDomainLabel = "GSR-REL-IDEMPOTENCY-REQUEST";
    private const string EdgeIdDomainLabel = "GSR-REL-EDGE-ID";

    private readonly object _sync = new();
    private readonly RelationTypeRegistry _registry;
    private readonly IRelationEndpointValidator? _endpointValidator;
    private readonly RelationEdgeStore _store;
    private readonly RelationIndex _index;

    public RelationService(RelationTypeRegistry registry, IRelationEndpointValidator? endpointValidator = null)
    {
        ArgumentNullException.ThrowIfNull(registry);
        _registry = registry;
        _endpointValidator = endpointValidator;
        _store = new RelationEdgeStore();
        _index = new RelationIndex();
    }

    private RelationService(
        RelationTypeRegistry registry,
        IRelationEndpointValidator? endpointValidator,
        RelationEdgeStore store,
        RelationIndex index)
    {
        _registry = registry;
        _endpointValidator = endpointValidator;
        _store = store;
        _index = index;
    }

    /// <summary>Registry queried by this service for relation type descriptors.</summary>
    public RelationTypeRegistry Registry => _registry;

    public Result<RelationEdgeId> Add(RelationEdge edge, IdempotencyKey key)
    {
        lock (_sync)
        {
            Result<Unit> keyValidation = ValidateIdempotencyKey(key);
            if (!keyValidation.IsSuccess)
            {
                return Result<RelationEdgeId>.Failure(keyValidation.Error);
            }

            if (edge is null)
            {
                return Failure<RelationEdgeId>(new GsrError(
                    ErrorCode.InvalidArgument,
                    RelationErrorReasons.InvalidEdge,
                    "Relation edge is null."));
            }

            ReadOnlyMemory<byte> attributesCopy = RelationEdgeCopy.CopyAttributes(edge.Attributes);
            RelationEdge request = new(
                edge.Id,
                edge.Type,
                edge.Source,
                edge.Target,
                edge.Version,
                edge.AttributesSchema,
                edge.AttributesSchemaVersion,
                attributesCopy);
            if (!TryComputeRequestFingerprint(request, key, out string fingerprint, out GsrError fingerprintError))
            {
                return Failure<RelationEdgeId>(fingerprintError);
            }

            if (_store.TryGetIdempotency(key, out RelationIdempotencyRecord existing))
            {
                if (string.Equals(existing.RequestFingerprint, fingerprint, StringComparison.Ordinal))
                {
                    return Result<RelationEdgeId>.Success(existing.EdgeId);
                }

                return Failure<RelationEdgeId>(new GsrError(
                    ErrorCode.ConcurrencyConflict,
                    RelationErrorReasons.IdempotencyConflict,
                    $"Idempotency key '{key.Value}' was already used by a different Add request."));
            }

            if (!request.Type.IsValid)
            {
                return Failure<RelationEdgeId>(new GsrError(
                    ErrorCode.ValidationFailed,
                    RelationErrorReasons.InvalidRelationTypeId,
                    $"RelationTypeId: '{request.Type.Value}'."));
            }

            if (!_registry.TryGet(request.Type, out RelationTypeDescriptor descriptor))
            {
                return Failure<RelationEdgeId>(new GsrError(
                    ErrorCode.ValidationFailed,
                    RelationErrorReasons.RelationTypeNotRegistered,
                    $"RelationTypeId: '{request.Type.Value}'."));
            }

            Result<Unit> shape = RelationEdgeRules.ValidateShape(request, descriptor);
            if (!shape.IsSuccess)
            {
                return Result<RelationEdgeId>.Failure(shape.Error);
            }

            if (request.Version != 1)
            {
                return Failure<RelationEdgeId>(new GsrError(
                    ErrorCode.ValidationFailed,
                    RelationErrorReasons.InvalidVersion,
                    $"Add requires initial Version 1, got {request.Version}."));
            }

            Result<Unit> endpointValidation = ValidateEndpoints(request);
            if (!endpointValidation.IsSuccess)
            {
                return Result<RelationEdgeId>.Failure(endpointValidation.Error);
            }

            RelationEdgeId edgeId;
            if (request.Id.IsEmpty)
            {
                Result<RelationEdgeId> derived = DeriveEdgeId(request, key);
                if (!derived.IsSuccess)
                {
                    return Result<RelationEdgeId>.Failure(derived.Error);
                }

                edgeId = derived.Value;
            }
            else
            {
                edgeId = request.Id;
            }

            if (_store.IsEdgeIdUsed(edgeId))
            {
                return Failure<RelationEdgeId>(new GsrError(
                    ErrorCode.DuplicateIdentity,
                    RelationErrorReasons.EdgeAlreadyExists,
                    $"RelationEdgeId High={edgeId.Value.High}, Low={edgeId.Value.Low} was already used."));
            }

            RelationEdge stored = new(
                edgeId,
                request.Type,
                request.Source,
                request.Target,
                1,
                descriptor.AttributesSchema,
                descriptor.AttributesSchemaVersion,
                attributesCopy);
            Result<Unit> occupancy = _store.CheckOccupancy(descriptor, stored);
            if (!occupancy.IsSuccess)
            {
                return Result<RelationEdgeId>.Failure(occupancy.Error);
            }

            RelationIdempotencyRecord record = new(key, edgeId, fingerprint);
            _store.AddEdgeAndIdempotency(stored, descriptor, record);
            _index.Add(stored);
            return Result<RelationEdgeId>.Success(edgeId);
        }
    }

    public Result<Unit> Update(RelationEdge edge, long expectedVersion)
    {
        lock (_sync)
        {
            if (edge is null)
            {
                return Failure<Unit>(new GsrError(
                    ErrorCode.InvalidArgument,
                    RelationErrorReasons.InvalidEdge,
                    "Relation edge is null."));
            }

            if (edge.Id.IsEmpty)
            {
                return Failure<Unit>(new GsrError(
                    ErrorCode.ValidationFailed,
                    RelationErrorReasons.InvalidEdge,
                    "Update requires a non-empty edge identity."));
            }

            if (!_store.TryGetEdge(edge.Id, out RelationEdge current))
            {
                return Failure<Unit>(new GsrError(
                    ErrorCode.NotFound,
                    RelationErrorReasons.EdgeNotFound,
                    $"RelationEdgeId High={edge.Id.Value.High}, Low={edge.Id.Value.Low}."));
            }

            if (expectedVersion != current.Version)
            {
                return Failure<Unit>(new GsrError(
                    ErrorCode.ConcurrencyConflict,
                    RelationErrorReasons.ExpectedVersionMismatch,
                    $"Expected version {expectedVersion} does not match current version {current.Version}."));
            }

            if (!SameIdentity(edge, current))
            {
                return Failure<Unit>(new GsrError(
                    ErrorCode.ValidationFailed,
                    RelationErrorReasons.EdgeIdentityImmutable,
                    "Edge identity fields (Id, Type, Source, Target) cannot be changed by Update."));
            }

            if (!_registry.TryGet(current.Type, out RelationTypeDescriptor descriptor))
            {
                return Failure<Unit>(new GsrError(
                    ErrorCode.CoreInvariantViolation,
                    RelationErrorReasons.IndexInconsistency,
                    $"Stored edge references unregistered relation type '{current.Type.Value}'."));
            }

            Result<Unit> shape = RelationEdgeRules.ValidateShape(edge, descriptor);
            if (!shape.IsSuccess)
            {
                return Result<Unit>.Failure(shape.Error);
            }

            if (current.Version == long.MaxValue)
            {
                return Failure<Unit>(new GsrError(
                    ErrorCode.ValidationFailed,
                    RelationErrorReasons.VersionOverflow,
                    "Relation edge version overflow."));
            }

            RelationEdge next = new(
                current.Id,
                current.Type,
                current.Source,
                current.Target,
                current.Version + 1,
                descriptor.AttributesSchema,
                descriptor.AttributesSchemaVersion,
                RelationEdgeCopy.CopyAttributes(edge.Attributes));
            _store.UpdateEdge(next);
            _index.Update(current, next);
            return Result<Unit>.Success(Unit.Value);
        }
    }

    public Result<Unit> Remove(RelationEdgeId edgeId, long expectedVersion)
    {
        lock (_sync)
        {
            if (edgeId.IsEmpty)
            {
                return Failure<Unit>(new GsrError(
                    ErrorCode.InvalidArgument,
                    RelationErrorReasons.InvalidEdge,
                    "RelationEdgeId is empty."));
            }

            if (!_store.TryGetEdge(edgeId, out RelationEdge current))
            {
                return Failure<Unit>(new GsrError(
                    ErrorCode.NotFound,
                    RelationErrorReasons.EdgeNotFound,
                    $"RelationEdgeId High={edgeId.Value.High}, Low={edgeId.Value.Low}."));
            }

            if (expectedVersion != current.Version)
            {
                return Failure<Unit>(new GsrError(
                    ErrorCode.ConcurrencyConflict,
                    RelationErrorReasons.ExpectedVersionMismatch,
                    $"Expected version {expectedVersion} does not match current version {current.Version}."));
            }

            if (!_registry.TryGet(current.Type, out RelationTypeDescriptor descriptor))
            {
                return Failure<Unit>(new GsrError(
                    ErrorCode.CoreInvariantViolation,
                    RelationErrorReasons.IndexInconsistency,
                    $"Stored edge references unregistered relation type '{current.Type.Value}'."));
            }

            _store.RemoveEdge(current, descriptor);
            _index.Remove(current);
            return Result<Unit>.Success(Unit.Value);
        }
    }

    public IReadOnlyList<RelationEdge> QueryOutgoing(ObjectRef source, RelationTypeId type)
    {
        if (!type.IsValid || !RelationContractValidation.IsValidRef(source))
        {
            return Array.Empty<RelationEdge>();
        }

        lock (_sync)
        {
            IReadOnlyList<RelationEdgeId> ids = _index.GetOutgoingEdgeIds(type, source);
            return BuildQueryResult(ids, type, source, outgoing: true);
        }
    }

    public IReadOnlyList<RelationEdge> QueryIncoming(ObjectRef target, RelationTypeId type)
    {
        if (!type.IsValid || !RelationContractValidation.IsValidRef(target))
        {
            return Array.Empty<RelationEdge>();
        }

        lock (_sync)
        {
            IReadOnlyList<RelationEdgeId> ids = _index.GetIncomingEdgeIds(type, target);
            return BuildQueryResult(ids, type, target, outgoing: false);
        }
    }

    /// <summary>
    /// Removes endpoint incident edges according to each registered relation type delete policy in one atomic commit.
    /// Returns the removed edge identities ordered by (RelationTypeId, SourceStableId, TargetStableId, EdgeId).
    /// Block policies reject removal without changing any edge; Retain edges stay active.
    /// </summary>
    public Result<IReadOnlyList<RelationEdgeId>> RemoveEndpoint(ObjectRef endpoint)
    {
        if (!RelationContractValidation.IsValidRef(endpoint))
        {
            return Result<IReadOnlyList<RelationEdgeId>>.Failure(new GsrError(
                ErrorCode.InvalidArgument,
                RelationErrorReasons.InvalidEdge,
                "Endpoint reference is incomplete or invalid."));
        }

        lock (_sync)
        {
            IReadOnlyList<RelationTypeDescriptor> descriptors = _registry.Enumerate();
            List<(RelationEdge Edge, RelationTypeDescriptor Descriptor)> plannedRemovals = [];
            foreach (RelationTypeDescriptor descriptor in descriptors)
            {
                Result<List<RelationEdge>> incidentResult = CollectIncident(descriptor, endpoint);
                if (!incidentResult.IsSuccess)
                {
                    return Result<IReadOnlyList<RelationEdgeId>>.Failure(incidentResult.Error);
                }

                List<RelationEdge> incident = incidentResult.Value;
                if (incident.Count == 0)
                {
                    continue;
                }

                switch (descriptor.DeletePolicy)
                {
                    case RelationEndpointDeletePolicy.Block:
                        return Result<IReadOnlyList<RelationEdgeId>>.Failure(new GsrError(
                            ErrorCode.DomainRejected,
                            RelationErrorReasons.EndpointDeletionBlocked,
                            $"Endpoint removal blocked by relation type '{descriptor.Type.Value}' " +
                            $"with {incident.Count} incident edge(s)."));
                    case RelationEndpointDeletePolicy.Retain:
                        break;
                    case RelationEndpointDeletePolicy.Cascade:
                    case RelationEndpointDeletePolicy.Detach:
                        foreach (RelationEdge edge in incident)
                        {
                            plannedRemovals.Add((edge, descriptor));
                        }

                        break;
                    default:
                        return Result<IReadOnlyList<RelationEdgeId>>.Failure(new GsrError(
                            ErrorCode.CoreInvariantViolation,
                            RelationErrorReasons.IndexInconsistency,
                            $"Registered relation type '{descriptor.Type.Value}' has an undefined delete policy."));
                }
            }

            plannedRemovals.Sort(static (left, right) =>
                RelationEdgeOrderComparer.Instance.Compare(left.Edge, right.Edge));
            List<RelationEdgeId> removed = new(plannedRemovals.Count);
            foreach ((RelationEdge edge, RelationTypeDescriptor descriptor) in plannedRemovals)
            {
                _store.RemoveEdge(edge, descriptor);
                _index.Remove(edge);
                removed.Add(edge.Id);
            }

            return Result<IReadOnlyList<RelationEdgeId>>.Success(Array.AsReadOnly(removed.ToArray()));
        }
    }

    /// <summary>
    /// Exports a deterministic, immutable graph snapshot ordered by relation type, contract edge order and
    /// idempotency key. Attribute bytes are copied; indexes are not persisted and are rebuilt by <see cref="Restore"/>.
    /// </summary>
    public RelationGraphSnapshot ExportSnapshot()
    {
        lock (_sync)
        {
            IReadOnlyList<RelationTypeDescriptor> descriptors = _registry.Enumerate();
            List<RelationTypeSnapshot> typeSnapshots = new(descriptors.Count);
            foreach (RelationTypeDescriptor descriptor in descriptors)
            {
                typeSnapshots.Add(new RelationTypeSnapshot(
                    descriptor.Type,
                    descriptor.Multiplicity,
                    descriptor.UniqueKey,
                    descriptor.SourceKinds.AllowAny,
                    Array.AsReadOnly(descriptor.SourceKinds.Kinds.ToArray()),
                    descriptor.TargetKinds.AllowAny,
                    Array.AsReadOnly(descriptor.TargetKinds.Kinds.ToArray()),
                    descriptor.AttributesSchema,
                    descriptor.AttributesSchemaVersion,
                    descriptor.DeletePolicy,
                    descriptor.AllowSelfEdge));
            }

            List<RelationEdge> edges = new(_store.SnapshotEdges());
            edges.Sort(RelationEdgeOrderComparer.Instance);
            List<RelationEdgeSnapshot> edgeSnapshots = new(edges.Count);
            foreach (RelationEdge edge in edges)
            {
                edgeSnapshots.Add(new RelationEdgeSnapshot(
                    edge.Id,
                    edge.Type,
                    edge.Source,
                    edge.Target,
                    edge.Version,
                    edge.AttributesSchema,
                    edge.AttributesSchemaVersion,
                    RelationEdgeCopy.CopyAttributes(edge.Attributes)));
            }

            List<RelationIdempotencyRecord> records = new(_store.SnapshotIdempotency());
            records.Sort(static (left, right) => left.Key.CompareTo(right.Key));
            List<RelationIdempotencySnapshot> idempotencySnapshots = new(records.Count);
            foreach (RelationIdempotencyRecord record in records)
            {
                idempotencySnapshots.Add(new RelationIdempotencySnapshot(
                    record.Key,
                    record.EdgeId,
                    record.RequestFingerprint));
            }

            return new RelationGraphSnapshot(
                RelationSnapshotContract.Schema,
                RelationSnapshotContract.SchemaVersion,
                Array.AsReadOnly(typeSnapshots.ToArray()),
                Array.AsReadOnly(edgeSnapshots.ToArray()),
                Array.AsReadOnly(idempotencySnapshots.ToArray()));
        }
    }

    /// <summary>
    /// Validates and restores a fresh relation service from an explicit snapshot, rebuilding unique-key occupancy and
    /// both adjacency indexes. Invalid, duplicate or corrupt snapshots fail without touching any existing service.
    /// </summary>
    public static Result<RelationService> Restore(
        RelationGraphSnapshot? snapshot,
        IRelationEndpointValidator? endpointValidator = null)
    {
        if (snapshot is null)
        {
            return Failure<RelationService>(new GsrError(
                ErrorCode.InvalidArgument,
                RelationErrorReasons.SnapshotInvalid,
                "Relation graph snapshot is null."));
        }

        if (!string.Equals(snapshot.Schema.Value, RelationSnapshotContract.SchemaIdValue, StringComparison.Ordinal) ||
            snapshot.SchemaVersion != RelationSnapshotContract.SchemaVersion)
        {
            return Failure<RelationService>(new GsrError(
                ErrorCode.SchemaMismatch,
                RelationErrorReasons.SnapshotSchemaMismatch,
                $"Snapshot schema '{snapshot.Schema.Value}' version {snapshot.SchemaVersion} is not supported."));
        }

        if (snapshot.Types is null || snapshot.Edges is null || snapshot.IdempotencyRecords is null)
        {
            return Failure<RelationService>(new GsrError(
                ErrorCode.ValidationFailed,
                RelationErrorReasons.SnapshotInvalid,
                "Snapshot contains a null collection."));
        }

        RelationTypeRegistry registry = new();
        foreach (RelationTypeSnapshot? typeSnapshot in snapshot.Types)
        {
            if (typeSnapshot is null)
            {
                return Failure<RelationService>(new GsrError(
                    ErrorCode.ValidationFailed,
                    RelationErrorReasons.SnapshotInvalid,
                    "Snapshot contains a null relation type entry."));
            }

            if (typeSnapshot.SourceKinds is null || typeSnapshot.TargetKinds is null)
            {
                return Failure<RelationService>(new GsrError(
                    ErrorCode.ValidationFailed,
                    RelationErrorReasons.SnapshotInvalid,
                    "Snapshot relation type contains a null endpoint kind list."));
            }

            Result<RelationEndpointKindRule> sourceRule = RelationEndpointKindRule.Create(
                typeSnapshot.AllowAnySourceKind,
                typeSnapshot.SourceKinds);
            if (!sourceRule.IsSuccess)
            {
                return Failure<RelationService>(sourceRule.Error);
            }

            Result<RelationEndpointKindRule> targetRule = RelationEndpointKindRule.Create(
                typeSnapshot.AllowAnyTargetKind,
                typeSnapshot.TargetKinds);
            if (!targetRule.IsSuccess)
            {
                return Failure<RelationService>(targetRule.Error);
            }

            RelationTypeDescriptor descriptor = new(
                typeSnapshot.Type,
                typeSnapshot.Multiplicity,
                typeSnapshot.UniqueKey,
                sourceRule.Value,
                targetRule.Value,
                typeSnapshot.AttributesSchema,
                typeSnapshot.AttributesSchemaVersion,
                typeSnapshot.DeletePolicy,
                typeSnapshot.AllowSelfEdge);
            Result<Unit> registered = registry.Register(descriptor);
            if (!registered.IsSuccess)
            {
                return Failure<RelationService>(registered.Error);
            }
        }

        RelationEdgeStore store = new();
        RelationIndex index = new();
        foreach (RelationIdempotencySnapshot? recordSnapshot in snapshot.IdempotencyRecords)
        {
            if (recordSnapshot is null)
            {
                return Failure<RelationService>(new GsrError(
                    ErrorCode.ValidationFailed,
                    RelationErrorReasons.SnapshotInvalid,
                    "Snapshot contains a null idempotency entry."));
            }

            if (!RelationContractValidation.IsValidIdempotencyKey(recordSnapshot.Key))
            {
                return Failure<RelationService>(new GsrError(
                    ErrorCode.ValidationFailed,
                    RelationErrorReasons.InvalidIdempotencyKey,
                    $"Snapshot contains invalid idempotency key '{recordSnapshot.Key.Value}'."));
            }

            if (recordSnapshot.EdgeId.IsEmpty)
            {
                return Failure<RelationService>(new GsrError(
                    ErrorCode.ValidationFailed,
                    RelationErrorReasons.SnapshotInvalid,
                    "Snapshot idempotency record has an empty edge identity."));
            }

            if (!RelationContractValidation.IsValidFingerprint(recordSnapshot.RequestFingerprint))
            {
                return Failure<RelationService>(new GsrError(
                    ErrorCode.ValidationFailed,
                    RelationErrorReasons.SnapshotInvalid,
                    $"Snapshot idempotency record for key '{recordSnapshot.Key.Value}' has an invalid fingerprint."));
            }

            Result<Unit> added = store.AddRestoredIdempotency(new RelationIdempotencyRecord(
                recordSnapshot.Key,
                recordSnapshot.EdgeId,
                recordSnapshot.RequestFingerprint));
            if (!added.IsSuccess)
            {
                return Failure<RelationService>(added.Error);
            }
        }

        foreach (RelationEdgeSnapshot? edgeSnapshot in snapshot.Edges)
        {
            if (edgeSnapshot is null)
            {
                return Failure<RelationService>(new GsrError(
                    ErrorCode.ValidationFailed,
                    RelationErrorReasons.SnapshotInvalid,
                    "Snapshot contains a null edge entry."));
            }

            if (edgeSnapshot.Id.IsEmpty)
            {
                return Failure<RelationService>(new GsrError(
                    ErrorCode.ValidationFailed,
                    RelationErrorReasons.SnapshotInvalid,
                    "Snapshot edge has an empty identity."));
            }

            if (!edgeSnapshot.Type.IsValid)
            {
                return Failure<RelationService>(new GsrError(
                    ErrorCode.ValidationFailed,
                    RelationErrorReasons.InvalidRelationTypeId,
                    $"Snapshot edge has invalid relation type '{edgeSnapshot.Type.Value}'."));
            }

            if (!registry.TryGet(edgeSnapshot.Type, out RelationTypeDescriptor descriptor))
            {
                return Failure<RelationService>(new GsrError(
                    ErrorCode.ValidationFailed,
                    RelationErrorReasons.RelationTypeNotRegistered,
                    $"Snapshot edge references unregistered relation type '{edgeSnapshot.Type.Value}'."));
            }

            if (edgeSnapshot.Version < 1)
            {
                return Failure<RelationService>(new GsrError(
                    ErrorCode.ValidationFailed,
                    RelationErrorReasons.InvalidVersion,
                    $"Snapshot edge has invalid version {edgeSnapshot.Version}."));
            }

            RelationEdge edge = new(
                edgeSnapshot.Id,
                edgeSnapshot.Type,
                edgeSnapshot.Source,
                edgeSnapshot.Target,
                edgeSnapshot.Version,
                edgeSnapshot.AttributesSchema,
                edgeSnapshot.AttributesSchemaVersion,
                RelationEdgeCopy.CopyAttributes(edgeSnapshot.Attributes));
            Result<Unit> shape = RelationEdgeRules.ValidateShape(edge, descriptor);
            if (!shape.IsSuccess)
            {
                return Failure<RelationService>(shape.Error);
            }

            Result<Unit> added = store.AddRestoredEdge(edge, descriptor);
            if (!added.IsSuccess)
            {
                return Failure<RelationService>(added.Error);
            }

            index.Add(edge);
        }

        Result<Unit> consistency = ValidateConsistencyCore(registry, store, index);
        if (!consistency.IsSuccess)
        {
            return Failure<RelationService>(consistency.Error);
        }

        return Result<RelationService>.Success(new RelationService(registry, endpointValidator, store, index));
    }

    /// <summary>
    /// Verifies that the main edge table, unique-key occupancy, idempotency history and both adjacency indexes agree.
    /// An inconsistent state is reported as <see cref="ErrorCode.CoreInvariantViolation"/> and is never repaired
    /// silently.
    /// </summary>
    public Result<Unit> ValidateIndexConsistency()
    {
        lock (_sync)
        {
            return ValidateConsistencyCore(_registry, _store, _index);
        }
    }

    /// <summary>Returns the stored edge by identity as a defensive copy, or NotFound.</summary>
    public Result<RelationEdge> GetEdge(RelationEdgeId edgeId)
    {
        lock (_sync)
        {
            return _store.GetEdge(edgeId);
        }
    }

    private static Result<Unit> ValidateConsistencyCore(
        RelationTypeRegistry registry,
        RelationEdgeStore store,
        RelationIndex index)
    {
        Result<Unit> storeValidation = store.ValidateConsistency(registry);
        if (!storeValidation.IsSuccess)
        {
            return storeValidation;
        }

        Result<Unit> indexValidation = index.ValidateConsistency();
        if (!indexValidation.IsSuccess)
        {
            return indexValidation;
        }

        List<RelationEdge> edges = new(store.SnapshotEdges());
        edges.Sort(RelationEdgeOrderComparer.Instance);
        Dictionary<RelationAdjacencyKey, HashSet<RelationEdgeId>> expectedOutgoing = new();
        Dictionary<RelationAdjacencyKey, HashSet<RelationEdgeId>> expectedIncoming = new();
        foreach (RelationEdge edge in edges)
        {
            AddExpectedBucket(expectedOutgoing, new RelationAdjacencyKey(edge.Type, edge.Source), edge.Id);
            AddExpectedBucket(expectedIncoming, new RelationAdjacencyKey(edge.Type, edge.Target), edge.Id);
        }

        Result<Unit> outgoingComparison = CompareBuckets(
            expectedOutgoing,
            index.SnapshotOutgoingBuckets(),
            "outgoing");
        if (!outgoingComparison.IsSuccess)
        {
            return outgoingComparison;
        }

        return CompareBuckets(expectedIncoming, index.SnapshotIncomingBuckets(), "incoming");
    }

    private static void AddExpectedBucket(
        Dictionary<RelationAdjacencyKey, HashSet<RelationEdgeId>> buckets,
        RelationAdjacencyKey key,
        RelationEdgeId edgeId)
    {
        if (!buckets.TryGetValue(key, out HashSet<RelationEdgeId>? bucket))
        {
            bucket = new HashSet<RelationEdgeId>();
            buckets.Add(key, bucket);
        }

        bucket.Add(edgeId);
    }

    private static Result<Unit> CompareBuckets(
        Dictionary<RelationAdjacencyKey, HashSet<RelationEdgeId>> expected,
        IReadOnlyList<RelationAdjacencyBucketSnapshot> actual,
        string direction)
    {
        if (expected.Count != actual.Count)
        {
            return Failure<Unit>(CoreInvariant(
                $"{direction} adjacency bucket count {actual.Count} does not match expected {expected.Count}."));
        }

        Dictionary<RelationAdjacencyKey, HashSet<RelationEdgeId>> actualMap = new();
        foreach (RelationAdjacencyBucketSnapshot bucket in actual)
        {
            if (!actualMap.TryAdd(bucket.Key, new HashSet<RelationEdgeId>(bucket.EdgeIds)))
            {
                return Failure<Unit>(CoreInvariant($"{direction} adjacency contains duplicate bucket keys."));
            }
        }

        foreach (KeyValuePair<RelationAdjacencyKey, HashSet<RelationEdgeId>> entry in expected)
        {
            if (!actualMap.TryGetValue(entry.Key, out HashSet<RelationEdgeId>? actualIds))
            {
                return Failure<Unit>(CoreInvariant(
                    $"{direction} adjacency is missing a bucket for relation type '{entry.Key.Type.Value}'."));
            }

            if (actualIds.Count != entry.Value.Count || !actualIds.SetEquals(entry.Value))
            {
                return Failure<Unit>(CoreInvariant(
                    $"{direction} adjacency bucket contents do not match stored edges for relation type " +
                    $"'{entry.Key.Type.Value}'."));
            }
        }

        return Result<Unit>.Success(Unit.Value);
    }

    private Result<List<RelationEdge>> CollectIncident(RelationTypeDescriptor descriptor, ObjectRef endpoint)
    {
        HashSet<RelationEdgeId> ids = new();
        foreach (RelationEdgeId id in _index.GetOutgoingEdgeIds(descriptor.Type, endpoint))
        {
            ids.Add(id);
        }

        foreach (RelationEdgeId id in _index.GetIncomingEdgeIds(descriptor.Type, endpoint))
        {
            ids.Add(id);
        }

        List<RelationEdgeId> sortedIds = new(ids);
        sortedIds.Sort(static (left, right) => left.CompareTo(right));
        List<RelationEdge> edges = new(sortedIds.Count);
        foreach (RelationEdgeId id in sortedIds)
        {
            if (!_store.TryGetEdge(id, out RelationEdge edge))
            {
                return Failure<List<RelationEdge>>(CoreInvariant(
                    "Adjacency index references an edge missing from the authoritative store."));
            }

            if (!string.Equals(edge.Type.Value, descriptor.Type.Value, StringComparison.Ordinal) ||
                !(RelationContractValidation.IsSameRef(edge.Source, endpoint) ||
                  RelationContractValidation.IsSameRef(edge.Target, endpoint)))
            {
                return Failure<List<RelationEdge>>(CoreInvariant(
                    "Adjacency index entry does not match the authoritative edge endpoints."));
            }

            edges.Add(edge);
        }

        edges.Sort(RelationEdgeOrderComparer.Instance);
        return Result<List<RelationEdge>>.Success(edges);
    }

    private IReadOnlyList<RelationEdge> BuildQueryResult(
        IReadOnlyList<RelationEdgeId> ids,
        RelationTypeId type,
        ObjectRef endpoint,
        bool outgoing)
    {
        if (ids.Count == 0)
        {
            return Array.Empty<RelationEdge>();
        }

        List<RelationEdge> result = new(ids.Count);
        foreach (RelationEdgeId id in ids)
        {
            if (!_store.TryGetEdge(id, out RelationEdge edge))
            {
                throw new InvalidOperationException(
                    "CoreInvariantViolation: adjacency index references an edge missing from the store.");
            }

            bool typeMatches = string.Equals(edge.Type.Value, type.Value, StringComparison.Ordinal);
            bool endpointMatches = outgoing
                ? RelationContractValidation.IsSameRef(edge.Source, endpoint)
                : RelationContractValidation.IsSameRef(edge.Target, endpoint);
            if (!typeMatches || !endpointMatches)
            {
                throw new InvalidOperationException(
                    "CoreInvariantViolation: adjacency index entry does not match edge type or endpoint.");
            }

            result.Add(RelationEdgeCopy.Copy(edge));
        }

        result.Sort(RelationEdgeOrderComparer.Instance);
        return Array.AsReadOnly(result.ToArray());
    }

    private Result<Unit> ValidateEndpoints(RelationEdge edge)
    {
        if (_endpointValidator is null)
        {
            return Result<Unit>.Success(Unit.Value);
        }

        Result<Unit> source = ValidateEndpoint(_endpointValidator, edge.Source, "Source");
        if (!source.IsSuccess)
        {
            return source;
        }

        return ValidateEndpoint(_endpointValidator, edge.Target, "Target");
    }

    private static Result<Unit> ValidateEndpoint(
        IRelationEndpointValidator validator,
        ObjectRef endpoint,
        string role)
    {
        Result<RelationEndpointValidation> result = validator.ValidateEndpoint(endpoint);
        if (!result.IsSuccess)
        {
            return Result<Unit>.Failure(result.Error);
        }

        RelationEndpointValidation validation = result.Value;
        if (!RelationContractValidation.IsSameRef(validation.Reference, endpoint))
        {
            return Failure<Unit>(new GsrError(
                ErrorCode.ValidationFailed,
                RelationErrorReasons.EndpointValidatorMismatch,
                $"{role} endpoint validation returned a different reference."));
        }

        return validation.State switch
        {
            RelationEndpointState.Alive => Result<Unit>.Success(Unit.Value),
            RelationEndpointState.Retiring => Failure<Unit>(new GsrError(
                ErrorCode.ObjectRetiring,
                RelationErrorReasons.EndpointRetiring,
                $"{role} endpoint is retiring.")),
            RelationEndpointState.Missing => Failure<Unit>(new GsrError(
                ErrorCode.NotFound,
                RelationErrorReasons.EndpointMissing,
                $"{role} endpoint is missing.")),
            _ => Failure<Unit>(new GsrError(
                ErrorCode.ValidationFailed,
                RelationErrorReasons.EndpointValidatorMismatch,
                $"{role} endpoint validation returned undefined state {(byte)validation.State}.")),
        };
    }

    private static Result<Unit> ValidateIdempotencyKey(IdempotencyKey key)
    {
        if (!RelationContractValidation.IsValidIdempotencyKey(key))
        {
            return Failure<Unit>(new GsrError(
                ErrorCode.InvalidArgument,
                RelationErrorReasons.InvalidIdempotencyKey,
                $"IdempotencyKey: '{key.Value}'."));
        }

        return Result<Unit>.Success(Unit.Value);
    }

    private static bool SameIdentity(RelationEdge edge, RelationEdge current)
    {
        return edge.Id == current.Id &&
            string.Equals(edge.Type.Value, current.Type.Value, StringComparison.Ordinal) &&
            RelationContractValidation.IsSameRef(edge.Source, current.Source) &&
            RelationContractValidation.IsSameRef(edge.Target, current.Target);
    }

    private static bool TryComputeRequestFingerprint(
        RelationEdge edge,
        IdempotencyKey key,
        out string fingerprint,
        out GsrError error)
    {
        List<byte> buffer = [];
        buffer.AddRange(Encoding.ASCII.GetBytes(FingerprintDomainLabel));
        AppendInt32(buffer, CanonicalVersion);
        AppendStableId(buffer, edge.Id.Value);
        if (!TryAppendLengthPrefixedUtf8(buffer, edge.Type.Value) ||
            !TryAppendObjectRef(buffer, edge.Source) ||
            !TryAppendObjectRef(buffer, edge.Target))
        {
            fingerprint = string.Empty;
            error = InvalidCanonicalInput();
            return false;
        }

        AppendInt64(buffer, edge.Version);
        if (!TryAppendLengthPrefixedUtf8(buffer, edge.AttributesSchema.Value))
        {
            fingerprint = string.Empty;
            error = InvalidCanonicalInput();
            return false;
        }

        AppendInt32(buffer, edge.AttributesSchemaVersion);
        AppendAttributes(buffer, edge.Attributes);
        if (!TryAppendLengthPrefixedUtf8(buffer, key.Value))
        {
            fingerprint = string.Empty;
            error = InvalidCanonicalInput();
            return false;
        }

        byte[] digest = SHA256.HashData(buffer.ToArray());
        fingerprint = Convert.ToHexString(digest).ToLowerInvariant();
        error = default;
        return true;
    }

    private static Result<RelationEdgeId> DeriveEdgeId(RelationEdge edge, IdempotencyKey key)
    {
        List<byte> buffer = [];
        buffer.AddRange(Encoding.ASCII.GetBytes(EdgeIdDomainLabel));
        AppendInt32(buffer, StableIdDerivation.AlgorithmVersion);
        if (!TryAppendLengthPrefixedUtf8(buffer, edge.Type.Value) ||
            !TryAppendObjectRef(buffer, edge.Source) ||
            !TryAppendObjectRef(buffer, edge.Target))
        {
            return Result<RelationEdgeId>.Failure(InvalidCanonicalInput());
        }

        AppendInt64(buffer, edge.Version);
        if (!TryAppendLengthPrefixedUtf8(buffer, edge.AttributesSchema.Value))
        {
            return Result<RelationEdgeId>.Failure(InvalidCanonicalInput());
        }

        AppendInt32(buffer, edge.AttributesSchemaVersion);
        AppendAttributes(buffer, edge.Attributes);
        if (!TryAppendLengthPrefixedUtf8(buffer, key.Value))
        {
            return Result<RelationEdgeId>.Failure(InvalidCanonicalInput());
        }

        byte[] digest = SHA256.HashData(buffer.ToArray());
        StableId parent = new(
            BinaryPrimitives.ReadUInt64LittleEndian(digest.AsSpan(0, sizeof(ulong))),
            BinaryPrimitives.ReadUInt64LittleEndian(digest.AsSpan(sizeof(ulong), sizeof(ulong))));
        if (parent.IsEmpty)
        {
            return Result<RelationEdgeId>.Failure(new GsrError(
                ErrorCode.InternalError,
                RelationErrorReasons.InvalidEdge,
                "Deterministic edge identity derivation produced an empty parent identity."));
        }

        Result<StableId> derived = StableIdDerivation.Derive(parent, EdgeIdDerivationNamespace, EdgeIdDerivationOrdinal);
        if (!derived.IsSuccess)
        {
            return Result<RelationEdgeId>.Failure(derived.Error);
        }

        if (derived.Value.IsEmpty)
        {
            return Result<RelationEdgeId>.Failure(new GsrError(
                ErrorCode.InternalError,
                RelationErrorReasons.InvalidEdge,
                "Deterministic edge identity derivation produced an empty identity."));
        }

        return Result<RelationEdgeId>.Success(new RelationEdgeId(derived.Value));
    }

    private static bool TryAppendObjectRef(List<byte> buffer, ObjectRef reference)
    {
        AppendUInt64(buffer, reference.World.High);
        AppendUInt64(buffer, reference.World.Low);
        if (!TryAppendLengthPrefixedUtf8(buffer, reference.Kind.Value))
        {
            return false;
        }

        AppendStableId(buffer, reference.Id);
        return true;
    }

    private static bool TryAppendLengthPrefixedUtf8(List<byte> buffer, string? value)
    {
        if (!RelationContractValidation.TryEncodeUtf8(value, out byte[] bytes))
        {
            return false;
        }

        AppendInt32(buffer, bytes.Length);
        buffer.AddRange(bytes);
        return true;
    }

    private static void AppendStableId(List<byte> buffer, StableId id)
    {
        AppendUInt64(buffer, id.High);
        AppendUInt64(buffer, id.Low);
    }

    private static void AppendAttributes(List<byte> buffer, ReadOnlyMemory<byte> attributes)
    {
        AppendInt32(buffer, attributes.Length);
        if (!attributes.IsEmpty)
        {
            buffer.AddRange(attributes.ToArray());
        }
    }

    private static void AppendInt32(List<byte> buffer, int value)
    {
        byte[] bytes = new byte[sizeof(int)];
        BinaryPrimitives.WriteInt32LittleEndian(bytes, value);
        buffer.AddRange(bytes);
    }

    private static void AppendInt64(List<byte> buffer, long value)
    {
        byte[] bytes = new byte[sizeof(long)];
        BinaryPrimitives.WriteInt64LittleEndian(bytes, value);
        buffer.AddRange(bytes);
    }

    private static void AppendUInt64(List<byte> buffer, ulong value)
    {
        byte[] bytes = new byte[sizeof(ulong)];
        BinaryPrimitives.WriteUInt64LittleEndian(bytes, value);
        buffer.AddRange(bytes);
    }

    private static GsrError InvalidCanonicalInput()
    {
        return new GsrError(
            ErrorCode.ValidationFailed,
            RelationErrorReasons.InvalidEdge,
            "Relation edge contains a string that cannot be encoded as UTF-8.");
    }

    private static GsrError CoreInvariant(string detail)
    {
        return new GsrError(
            ErrorCode.CoreInvariantViolation,
            RelationErrorReasons.IndexInconsistency,
            detail);
    }

    private static Result<T> Failure<T>(GsrError error) => Result<T>.Failure(error);
}
