using System.Globalization;
using Gsr.Abstractions.Definitions;
using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Results;
using Gsr.Abstractions.Serialization;

namespace Gsr.Runtime.Definitions;

/// <summary>
/// Versioned content definition catalog. It stores immutable records keyed by <see cref="DefinitionId"/> and
/// <see cref="DefinitionVersion"/>; definition payloads are content assets and are never part of world runtime
/// state snapshots. Register and Retire are safe-point writes, while reads may run concurrently.
/// The active definition for an identifier is the highest registered non-retired version.
/// </summary>
public sealed class DefinitionRegistry : IDefinitionRegistry, IDisposable
{
    private readonly IDefinitionReferenceChecker? _referenceChecker;
    private readonly ReaderWriterLockSlim _lock = new(LockRecursionPolicy.NoRecursion);
    private readonly SortedDictionary<DefinitionId, SortedDictionary<DefinitionVersion, DefinitionEntry>> _definitions = new();
    private int _disposed;

    /// <summary>
    /// Creates an empty catalog. When <paramref name="referenceChecker"/> is supplied, <see cref="Retire"/> blocks
    /// retirement while it reports live authoritative references. Without a checker, the registry has no live
    /// reference information and permits retirement; composition roots should inject the mod lifecycle checker.
    /// </summary>
    public DefinitionRegistry(IDefinitionReferenceChecker? referenceChecker = null)
    {
        _referenceChecker = referenceChecker;
    }

    /// <summary>
    /// Deterministically rebuilds a catalog from a content set. Records are processed in ordinal order by
    /// identifier, version, content hash, and remaining content so the result does not depend on input order.
    /// Identical duplicate records are idempotent; conflicting content for the same id/version fails atomically.
    /// </summary>
    public static Result<DefinitionRegistry> RebuildFromContentSet(
        IEnumerable<DefinitionRecord> definitions,
        IDefinitionReferenceChecker? referenceChecker = null)
    {
        if (definitions is null)
        {
            return Result<DefinitionRegistry>.Failure(new GsrError(
                ErrorCode.InvalidArgument,
                "Definition content set is null."));
        }

        List<DefinitionRecord> records = new();
        foreach (DefinitionRecord definition in definitions)
        {
            if (definition is null)
            {
                return Result<DefinitionRegistry>.Failure(new GsrError(
                    ErrorCode.InvalidArgument,
                    "Definition content set contains a null record."));
            }

            records.Add(definition);
        }

        records.Sort(CompareRecords);
        DefinitionRegistry registry = new(referenceChecker);
        bool completed = false;
        try
        {
            foreach (DefinitionRecord record in records)
            {
                Result<Unit> result = registry.Register(record);
                if (!result.IsSuccess)
                {
                    return Result<DefinitionRegistry>.Failure(result.Error);
                }
            }

            completed = true;
            return Result<DefinitionRegistry>.Success(registry);
        }
        finally
        {
            if (!completed)
            {
                registry.Dispose();
            }
        }
    }

    public Result<Unit> Register(DefinitionRecord definition)
    {
        if (definition is null)
        {
            return Result<Unit>.Failure(new GsrError(ErrorCode.InvalidArgument, "Definition record is null."));
        }

        if (!TryValidateDefinition(definition, out GsrError validationError))
        {
            return Result<Unit>.Failure(validationError);
        }

        byte[] payloadCopy = definition.Payload.Span.ToArray();
        _lock.EnterWriteLock();
        try
        {
            if (!_definitions.TryGetValue(
                definition.Reference.Id,
                out SortedDictionary<DefinitionVersion, DefinitionEntry>? versions))
            {
                versions = new SortedDictionary<DefinitionVersion, DefinitionEntry>();
                _definitions.Add(definition.Reference.Id, versions);
            }

            if (versions.TryGetValue(definition.Reference.Version, out DefinitionEntry? existing))
            {
                if (!string.Equals(
                    existing.Reference.ContentHash,
                    definition.Reference.ContentHash,
                    StringComparison.Ordinal))
                {
                    return Result<Unit>.Failure(new GsrError(
                        ErrorCode.DuplicateIdentity,
                        "Definition id/version is already registered with a different content hash.",
                        "Conflicting record: " + FormatReference(definition.Reference) +
                        "; registered record: " + FormatReference(existing.Reference) + "."));
                }

                if (!MatchesExisting(existing, definition, payloadCopy))
                {
                    return Result<Unit>.Failure(new GsrError(
                        ErrorCode.ValidationFailed,
                        "Definition content hash is inconsistent with the registered definition metadata or payload.",
                        FormatReference(existing.Reference)));
                }

                if (existing.IsRetired)
                {
                    existing.IsRetired = false;
                }

                return Result<Unit>.Success(Unit.Value);
            }

            versions.Add(definition.Reference.Version, new DefinitionEntry(definition, payloadCopy));
            return Result<Unit>.Success(Unit.Value);
        }
        finally
        {
            _lock.ExitWriteLock();
        }
    }

    public Result<Unit> Retire(DefinitionRef definition)
    {
        if (!TryValidateReference(definition, out GsrError validationError))
        {
            return Result<Unit>.Failure(validationError);
        }

        _lock.EnterWriteLock();
        try
        {
            if (!_definitions.TryGetValue(
                definition.Id,
                out SortedDictionary<DefinitionVersion, DefinitionEntry>? versions) ||
                !versions.TryGetValue(definition.Version, out DefinitionEntry? entry))
            {
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.NotFound,
                    "Definition is not registered.",
                    FormatReference(definition)));
            }

            if (!string.Equals(entry.Reference.ContentHash, definition.ContentHash, StringComparison.Ordinal))
            {
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.NotFound,
                    "Definition content hash does not match the registered definition.",
                    "Requested " + FormatReference(definition) +
                    "; registered content hash is '" + entry.Reference.ContentHash + "'."));
            }

            if (entry.IsRetired)
            {
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.InvalidState,
                    "Definition is already retired.",
                    FormatReference(entry.Reference)));
            }

            if (_referenceChecker is not null)
            {
                Result<IReadOnlyList<DefinitionReferenceDiagnostic>> liveReferences =
                    _referenceChecker.FindLiveReferences(entry.Reference);
                if (!liveReferences.IsSuccess)
                {
                    return Result<Unit>.Failure(liveReferences.Error);
                }

                if (liveReferences.Value is null)
                {
                    return Result<Unit>.Failure(new GsrError(
                        ErrorCode.InternalError,
                        "Definition reference checker returned a null reference list.",
                        FormatReference(entry.Reference)));
                }

                if (liveReferences.Value.Count > 0)
                {
                    List<DefinitionReferenceDiagnostic> sorted = new(liveReferences.Value);
                    sorted.Sort(CompareDiagnostics);
                    for (int index = 0; index < sorted.Count; index++)
                    {
                        DefinitionReferenceDiagnostic diagnostic = sorted[index];
                        if (diagnostic.ReferenceKind.Value.Length == 0 || diagnostic.ReferenceId.IsEmpty)
                        {
                            return Result<Unit>.Failure(new GsrError(
                                ErrorCode.InternalError,
                                "Definition reference checker returned an invalid reference diagnostic.",
                                FormatReference(entry.Reference)));
                        }
                    }

                    return Result<Unit>.Failure(new GsrError(
                        ErrorCode.ConcurrencyConflict,
                        "Definition has live references and cannot be retired.",
                        FormatLiveReferenceDetail(entry.Reference, sorted)));
                }
            }

            entry.IsRetired = true;
            return Result<Unit>.Success(Unit.Value);
        }
        finally
        {
            _lock.ExitWriteLock();
        }
    }

    public Result<DefinitionRecord> Get(DefinitionRef reference)
    {
        if (!TryValidateReference(reference, out GsrError validationError))
        {
            return Result<DefinitionRecord>.Failure(validationError);
        }

        _lock.EnterReadLock();
        try
        {
            if (!_definitions.TryGetValue(
                reference.Id,
                out SortedDictionary<DefinitionVersion, DefinitionEntry>? versions) ||
                !versions.TryGetValue(reference.Version, out DefinitionEntry? entry))
            {
                return Result<DefinitionRecord>.Failure(new GsrError(
                    ErrorCode.NotFound,
                    "Definition is not registered.",
                    FormatReference(reference)));
            }

            if (!string.Equals(entry.Reference.ContentHash, reference.ContentHash, StringComparison.Ordinal))
            {
                return Result<DefinitionRecord>.Failure(new GsrError(
                    ErrorCode.NotFound,
                    "Definition content hash does not match the registered definition.",
                    "Requested " + FormatReference(reference) +
                    "; registered content hash is '" + entry.Reference.ContentHash + "'."));
            }

            if (entry.IsRetired)
            {
                return Result<DefinitionRecord>.Failure(new GsrError(
                    ErrorCode.NotFound,
                    "Definition is retired.",
                    FormatReference(entry.Reference)));
            }

            byte[] payload = entry.Payload.AsSpan().ToArray();
            DefinitionRecord record = new(
                entry.Reference,
                entry.PayloadSchema,
                entry.PayloadSchemaVersion,
                entry.OwnerModuleId,
                entry.RequiredForActivation,
                new ReadOnlyMemory<byte>(payload));
            return Result<DefinitionRecord>.Success(record);
        }
        finally
        {
            _lock.ExitReadLock();
        }
    }

    public Result<DefinitionRef> Resolve(DefinitionId id)
    {
        if (string.IsNullOrWhiteSpace(id.Namespace) || string.IsNullOrWhiteSpace(id.Name))
        {
            return Result<DefinitionRef>.Failure(new GsrError(
                ErrorCode.ValidationFailed,
                "Definition identifier is incomplete."));
        }

        _lock.EnterReadLock();
        try
        {
            if (!_definitions.TryGetValue(
                id,
                out SortedDictionary<DefinitionVersion, DefinitionEntry>? versions))
            {
                return Result<DefinitionRef>.Failure(new GsrError(
                    ErrorCode.NotFound,
                    "Definition is not registered.",
                    id.Namespace + "." + id.Name));
            }

            DefinitionEntry? active = null;
            foreach (DefinitionEntry entry in versions.Values)
            {
                if (entry.IsRetired)
                {
                    continue;
                }

                if (active is null || entry.Reference.Version.CompareTo(active.Reference.Version) > 0)
                {
                    active = entry;
                }
            }

            if (active is null)
            {
                return Result<DefinitionRef>.Failure(new GsrError(
                    ErrorCode.NotFound,
                    "Definition has no active version.",
                    id.Namespace + "." + id.Name));
            }

            return Result<DefinitionRef>.Success(active.Reference);
        }
        finally
        {
            _lock.ExitReadLock();
        }
    }

    public IReadOnlyList<DefinitionRef> Enumerate(string namespacedPrefix)
    {
        if (!TryNormalizePrefix(namespacedPrefix, out string canonicalPrefix))
        {
            return Array.Empty<DefinitionRef>();
        }

        List<DefinitionRef> results = new();
        _lock.EnterReadLock();
        try
        {
            foreach (KeyValuePair<DefinitionId, SortedDictionary<DefinitionVersion, DefinitionEntry>> definition in _definitions)
            {
                string namespacedName = definition.Key.Namespace + "." + definition.Key.Name;
                if (!namespacedName.StartsWith(canonicalPrefix, StringComparison.Ordinal))
                {
                    continue;
                }

                foreach (DefinitionEntry entry in definition.Value.Values)
                {
                    if (!entry.IsRetired)
                    {
                        results.Add(entry.Reference);
                    }
                }
            }
        }
        finally
        {
            _lock.ExitReadLock();
        }

        results.Sort(static (left, right) =>
        {
            int idComparison = left.Id.CompareTo(right.Id);
            if (idComparison != 0)
            {
                return idComparison;
            }

            int versionComparison = left.Version.CompareTo(right.Version);
            return versionComparison != 0
                ? versionComparison
                : string.CompareOrdinal(left.ContentHash, right.ContentHash);
        });
        return Array.AsReadOnly(results.ToArray());
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 0)
        {
            _lock.Dispose();
        }
    }

    private static bool TryValidateDefinition(DefinitionRecord definition, out GsrError error)
    {
        if (string.IsNullOrWhiteSpace(definition.Reference.Id.Namespace) ||
            string.IsNullOrWhiteSpace(definition.Reference.Id.Name))
        {
            error = new GsrError(ErrorCode.ValidationFailed, "Definition identifier is incomplete.");
            return false;
        }

        if (!definition.Reference.Version.IsValid)
        {
            error = new GsrError(ErrorCode.ValidationFailed, "Definition version is invalid.");
            return false;
        }

        if (string.IsNullOrWhiteSpace(definition.Reference.ContentHash))
        {
            error = new GsrError(ErrorCode.ValidationFailed, "Definition content hash is empty.");
            return false;
        }

        if (string.IsNullOrWhiteSpace(definition.PayloadSchema.Value))
        {
            error = new GsrError(ErrorCode.ValidationFailed, "Definition payload schema identifier is empty.");
            return false;
        }

        if (definition.PayloadSchemaVersion <= 0)
        {
            error = new GsrError(ErrorCode.ValidationFailed, "Definition payload schema version must be positive.");
            return false;
        }

        if (string.IsNullOrWhiteSpace(definition.OwnerModuleId))
        {
            error = new GsrError(ErrorCode.ValidationFailed, "Definition owner module identifier is empty.");
            return false;
        }

        if (definition.Payload.IsEmpty)
        {
            error = new GsrError(ErrorCode.ValidationFailed, "Definition payload is empty.");
            return false;
        }

        error = default;
        return true;
    }

    private static bool TryValidateReference(DefinitionRef reference, out GsrError error)
    {
        if (string.IsNullOrWhiteSpace(reference.Id.Namespace) ||
            string.IsNullOrWhiteSpace(reference.Id.Name))
        {
            error = new GsrError(ErrorCode.ValidationFailed, "Definition reference identifier is incomplete.");
            return false;
        }

        if (!reference.Version.IsValid)
        {
            error = new GsrError(ErrorCode.ValidationFailed, "Definition reference version is invalid.");
            return false;
        }

        if (string.IsNullOrWhiteSpace(reference.ContentHash))
        {
            error = new GsrError(ErrorCode.ValidationFailed, "Definition reference content hash is empty.");
            return false;
        }

        error = default;
        return true;
    }

    private static bool MatchesExisting(
        DefinitionEntry existing,
        DefinitionRecord definition,
        ReadOnlySpan<byte> payload)
    {
        return existing.Reference.Equals(definition.Reference) &&
            existing.PayloadSchema == definition.PayloadSchema &&
            existing.PayloadSchemaVersion == definition.PayloadSchemaVersion &&
            string.Equals(existing.OwnerModuleId, definition.OwnerModuleId, StringComparison.Ordinal) &&
            existing.RequiredForActivation == definition.RequiredForActivation &&
            existing.Payload.AsSpan().SequenceEqual(payload);
    }

    private static bool TryNormalizePrefix(string? namespacedPrefix, out string canonicalPrefix)
    {
        canonicalPrefix = string.Empty;
        if (string.IsNullOrWhiteSpace(namespacedPrefix))
        {
            return false;
        }

        string trimmed = namespacedPrefix.Trim();
        for (int index = 0; index < trimmed.Length; index++)
        {
            char c = trimmed[index];
            if (!(char.IsAsciiLetterOrDigit(c) || c is '.' or '_' or '-'))
            {
                return false;
            }
        }

        canonicalPrefix = trimmed.ToLowerInvariant();
        return true;
    }

    private static int CompareRecords(DefinitionRecord left, DefinitionRecord right)
    {
        int idComparison = left.Reference.Id.CompareTo(right.Reference.Id);
        if (idComparison != 0)
        {
            return idComparison;
        }

        int versionComparison = left.Reference.Version.CompareTo(right.Reference.Version);
        if (versionComparison != 0)
        {
            return versionComparison;
        }

        int hashComparison = string.CompareOrdinal(left.Reference.ContentHash, right.Reference.ContentHash);
        if (hashComparison != 0)
        {
            return hashComparison;
        }

        int schemaComparison = string.CompareOrdinal(left.PayloadSchema.Value, right.PayloadSchema.Value);
        if (schemaComparison != 0)
        {
            return schemaComparison;
        }

        int schemaVersionComparison = left.PayloadSchemaVersion.CompareTo(right.PayloadSchemaVersion);
        if (schemaVersionComparison != 0)
        {
            return schemaVersionComparison;
        }

        int ownerComparison = string.CompareOrdinal(left.OwnerModuleId, right.OwnerModuleId);
        if (ownerComparison != 0)
        {
            return ownerComparison;
        }

        int requiredComparison = left.RequiredForActivation.CompareTo(right.RequiredForActivation);
        return requiredComparison != 0 ? requiredComparison : ComparePayload(left.Payload.Span, right.Payload.Span);
    }

    private static int ComparePayload(ReadOnlySpan<byte> left, ReadOnlySpan<byte> right)
    {
        int commonLength = Math.Min(left.Length, right.Length);
        for (int index = 0; index < commonLength; index++)
        {
            int comparison = left[index].CompareTo(right[index]);
            if (comparison != 0)
            {
                return comparison;
            }
        }

        return left.Length.CompareTo(right.Length);
    }

    private static int CompareDiagnostics(DefinitionReferenceDiagnostic left, DefinitionReferenceDiagnostic right)
    {
        int kindComparison = left.ReferenceKind.CompareTo(right.ReferenceKind);
        return kindComparison != 0 ? kindComparison : left.ReferenceId.CompareTo(right.ReferenceId);
    }

    private static string FormatReference(DefinitionRef reference)
    {
        return string.Create(
            CultureInfo.InvariantCulture,
            $"{reference.Id.Namespace}.{reference.Id.Name}@{reference.Version.Major}.{reference.Version.Minor}.{reference.Version.Patch}#{reference.ContentHash}");
    }

    private static string FormatLiveReferenceDetail(
        DefinitionRef definition,
        IReadOnlyList<DefinitionReferenceDiagnostic> references)
    {
        string[] formatted = new string[references.Count];
        for (int index = 0; index < references.Count; index++)
        {
            DefinitionReferenceDiagnostic reference = references[index];
            formatted[index] = string.Create(
                CultureInfo.InvariantCulture,
                $"{reference.ReferenceKind.Value}@{reference.ReferenceId.High:x16}:{reference.ReferenceId.Low:x16}");
        }

        return "Live references for " + FormatReference(definition) + ": " + string.Join(", ", formatted) + ".";
    }

    private sealed class DefinitionEntry
    {
        public DefinitionEntry(DefinitionRecord definition, byte[] payload)
        {
            Reference = definition.Reference;
            PayloadSchema = definition.PayloadSchema;
            PayloadSchemaVersion = definition.PayloadSchemaVersion;
            OwnerModuleId = definition.OwnerModuleId;
            RequiredForActivation = definition.RequiredForActivation;
            Payload = payload;
        }

        public DefinitionRef Reference { get; }

        public SchemaId PayloadSchema { get; }

        public int PayloadSchemaVersion { get; }

        public string OwnerModuleId { get; }

        public bool RequiredForActivation { get; }

        public byte[] Payload { get; }

        public bool IsRetired { get; set; }
    }
}
