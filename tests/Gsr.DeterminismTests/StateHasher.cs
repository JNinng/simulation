using System.Buffers.Binary;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Serialization;

namespace Gsr.DeterminismTests.Harness;

/// <summary>
/// Lowercase SHA-256 state hash in canonical <c>sha256:&lt;hex&gt;</c> form. Instances are immutable and
/// validated; an invalid digest cannot be constructed.
/// </summary>
public sealed record StateHash
{
    public const string AlgorithmName = "sha256";
    public const int CurrentVersion = 1;
    public const int HexLength = 64;

    public StateHash(string hex)
    {
        if (hex is null)
        {
            throw new ArgumentNullException(nameof(hex));
        }

        if (hex.Length != HexLength)
        {
            throw new ArgumentException("SHA-256 hex digest must contain exactly 64 characters.", nameof(hex));
        }

        for (int index = 0; index < hex.Length; index++)
        {
            char character = hex[index];
            bool isLowerHex = character is >= '0' and <= '9' or >= 'a' and <= 'f';
            if (!isLowerHex)
            {
                throw new ArgumentException("SHA-256 hex digest must contain lowercase hexadecimal characters.", nameof(hex));
            }
        }

        Hex = hex;
    }

    public string Hex { get; }

    public string CanonicalText => AlgorithmName + ":" + Hex;

    public static StateHash FromDigest(ReadOnlySpan<byte> digest)
    {
        if (digest.Length != 32)
        {
            throw new ArgumentException("SHA-256 digest must contain exactly 32 bytes.", nameof(digest));
        }

        return new StateHash(Convert.ToHexString(digest).ToLowerInvariant());
    }

    public static StateHash Parse(string canonicalText)
    {
        if (canonicalText is null)
        {
            throw new ArgumentNullException(nameof(canonicalText));
        }

        string prefix = AlgorithmName + ":";
        if (!canonicalText.StartsWith(prefix, StringComparison.Ordinal))
        {
            throw new FormatException("State hash must use the canonical 'sha256:<hex>' form.");
        }

        return new StateHash(canonicalText[prefix.Length..]);
    }

    public override string ToString() => CanonicalText;
}

/// <summary>
/// One schema-versioned canonical state field. The payload is defensively copied on construction and exposed
/// only as read-only memory, so later caller mutations cannot change an already hashed state.
/// </summary>
public sealed class CanonicalStateField
{
    private readonly byte[] _payload;

    public CanonicalStateField(
        SchemaId schema,
        int schemaVersion,
        StableId stableId,
        ReadOnlyMemory<byte> payload)
        : this(schema, schemaVersion, stableId, null, payload)
    {
    }

    public CanonicalStateField(
        SchemaId schema,
        int schemaVersion,
        StableId stableId,
        ObjectRef? objectRef,
        ReadOnlyMemory<byte> payload)
    {
        if (string.IsNullOrWhiteSpace(schema.Value))
        {
            throw new ArgumentException("Canonical state field schema identifier must not be empty.", nameof(schema));
        }

        if (schemaVersion <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(schemaVersion), "Canonical state field schema version must be positive.");
        }

        if (objectRef is ObjectRef reference && reference.World.IsEmpty)
        {
            throw new ArgumentException("Canonical state field ObjectRef world identifier must not be empty.", nameof(objectRef));
        }

        Schema = schema;
        SchemaVersion = schemaVersion;
        StableId = stableId;
        ObjectRef = objectRef;
        _payload = payload.ToArray();
    }

    public SchemaId Schema { get; }

    public int SchemaVersion { get; }

    public StableId StableId { get; }

    public ObjectRef? ObjectRef { get; }

    public ReadOnlyMemory<byte> Payload => _payload;
}

/// <summary>
/// Canonical authoritative state at one tick: world identity, tick, and strongly typed schema-versioned fields.
/// Fields are copied and sorted deterministically by schema, schema version, StableId, and ObjectRef identity.
/// Duplicate field identities are rejected because they would make canonical hashing ambiguous.
/// </summary>
public sealed class StateDescriptor
{
    public StateDescriptor(WorldId worldId, long tick, IEnumerable<CanonicalStateField> fields)
    {
        if (worldId.IsEmpty)
        {
            throw new ArgumentException("State descriptor world identifier must not be empty.", nameof(worldId));
        }

        if (tick < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(tick), "State descriptor tick must be non-negative.");
        }

        if (fields is null)
        {
            throw new ArgumentNullException(nameof(fields));
        }

        List<CanonicalStateField> copied = new();
        foreach (CanonicalStateField? field in fields)
        {
            if (field is null)
            {
                throw new ArgumentException("State descriptor field list contains a null field.", nameof(fields));
            }

            copied.Add(field);
        }

        copied.Sort(CompareFields);
        for (int index = 1; index < copied.Count; index++)
        {
            if (CompareFields(copied[index - 1], copied[index]) == 0)
            {
                throw new ArgumentException(
                    "State descriptor contains a duplicate canonical field identity.",
                    nameof(fields));
            }
        }

        WorldId = worldId;
        Tick = tick;
        Fields = Array.AsReadOnly(copied.ToArray());
    }

    public WorldId WorldId { get; }

    public long Tick { get; }

    public IReadOnlyList<CanonicalStateField> Fields { get; }

    internal static int CompareFields(CanonicalStateField left, CanonicalStateField right)
    {
        int comparison = string.CompareOrdinal(left.Schema.Value, right.Schema.Value);
        if (comparison != 0)
        {
            return comparison;
        }

        comparison = left.SchemaVersion.CompareTo(right.SchemaVersion);
        if (comparison != 0)
        {
            return comparison;
        }

        comparison = left.StableId.CompareTo(right.StableId);
        if (comparison != 0)
        {
            return comparison;
        }

        return CompareObjectRefs(left.ObjectRef, right.ObjectRef);
    }

    internal static int CompareObjectRefs(ObjectRef? left, ObjectRef? right)
    {
        if (!left.HasValue && !right.HasValue)
        {
            return 0;
        }

        if (!left.HasValue)
        {
            return -1;
        }

        if (!right.HasValue)
        {
            return 1;
        }

        ObjectRef leftValue = left.Value;
        ObjectRef rightValue = right.Value;
        int comparison = leftValue.World.CompareTo(rightValue.World);
        if (comparison != 0)
        {
            return comparison;
        }

        comparison = string.CompareOrdinal(leftValue.Kind.Value, rightValue.Kind.Value);
        if (comparison != 0)
        {
            return comparison;
        }

        return leftValue.Id.CompareTo(rightValue.Id);
    }

    internal static string FormatObjectRef(ObjectRef? reference)
    {
        if (!reference.HasValue)
        {
            return "<none>";
        }

        ObjectRef value = reference.Value;
        return string.Create(
            CultureInfo.InvariantCulture,
            $"{value.World.High:x16}:{value.World.Low:x16}/{value.Kind.Value}/{value.Id.High:x16}:{value.Id.Low:x16}");
    }
}

/// <summary>Digest of one canonical state field, including its schema and identity for divergence reports.</summary>
public sealed record StateFieldDigest(
    SchemaId Schema,
    int SchemaVersion,
    StableId StableId,
    ObjectRef? ObjectRef,
    StateHash Hash);

/// <summary>Result of hashing one canonical state descriptor: overall hash plus sorted field digests.</summary>
public sealed class StateHashResult
{
    public StateHashResult(StateHash hash, IEnumerable<StateFieldDigest> fields)
    {
        ArgumentNullException.ThrowIfNull(hash);
        ArgumentNullException.ThrowIfNull(fields);
        List<StateFieldDigest> copied = new();
        foreach (StateFieldDigest? field in fields)
        {
            if (field is null)
            {
                throw new ArgumentException("Field digest list contains a null entry.", nameof(fields));
            }

            copied.Add(field);
        }

        Hash = hash;
        Fields = Array.AsReadOnly(copied.ToArray());
    }

    public StateHash Hash { get; }

    public IReadOnlyList<StateFieldDigest> Fields { get; }
}

/// <summary>Difference category for one canonical state field between two trajectories.</summary>
public enum StateFieldDifferenceKind : byte
{
    Changed = 1,
    MissingInActual = 2,
    MissingInExpected = 3,
}

/// <summary>Precise field-level divergence between two states at the same tick.</summary>
public sealed record StateFieldDifference(
    SchemaId Schema,
    int SchemaVersion,
    StableId StableId,
    ObjectRef? ObjectRef,
    StateFieldDifferenceKind Kind,
    StateHash? ExpectedHash,
    StateHash? ActualHash);

/// <summary>Hashed state captured for one tick; field digests allow exact schema/ObjectRef divergence reporting.</summary>
public sealed class TickStateRecord
{
    public TickStateRecord(
        long tick,
        WorldId worldId,
        StateHash hash,
        IEnumerable<StateFieldDigest> fields)
    {
        if (tick < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(tick), "Tick state record tick must be non-negative.");
        }

        if (worldId.IsEmpty)
        {
            throw new ArgumentException("Tick state record world identifier must not be empty.", nameof(worldId));
        }

        ArgumentNullException.ThrowIfNull(hash);
        ArgumentNullException.ThrowIfNull(fields);
        List<StateFieldDigest> copied = new();
        foreach (StateFieldDigest? field in fields)
        {
            if (field is null)
            {
                throw new ArgumentException("Tick state record field list contains a null entry.", nameof(fields));
            }

            copied.Add(field);
        }

        copied.Sort(CompareDigests);
        Tick = tick;
        WorldId = worldId;
        Hash = hash;
        Fields = Array.AsReadOnly(copied.ToArray());
    }

    public long Tick { get; }

    public WorldId WorldId { get; }

    public StateHash Hash { get; }

    public IReadOnlyList<StateFieldDigest> Fields { get; }

    internal static int CompareDigests(StateFieldDigest left, StateFieldDigest right)
    {
        int comparison = string.CompareOrdinal(left.Schema.Value, right.Schema.Value);
        if (comparison != 0)
        {
            return comparison;
        }

        comparison = left.SchemaVersion.CompareTo(right.SchemaVersion);
        if (comparison != 0)
        {
            return comparison;
        }

        comparison = left.StableId.CompareTo(right.StableId);
        if (comparison != 0)
        {
            return comparison;
        }

        return StateDescriptor.CompareObjectRefs(left.ObjectRef, right.ObjectRef);
    }
}

/// <summary>
/// Immutable ordered per-tick state hash sequence. Ticks are sorted ascending; duplicate ticks are rejected.
/// </summary>
public sealed class StateTrajectory
{
    public StateTrajectory(WorldId worldId, IEnumerable<TickStateRecord> ticks)
    {
        if (worldId.IsEmpty)
        {
            throw new ArgumentException("State trajectory world identifier must not be empty.", nameof(worldId));
        }

        ArgumentNullException.ThrowIfNull(ticks);
        List<TickStateRecord> copied = new();
        foreach (TickStateRecord? tick in ticks)
        {
            if (tick is null)
            {
                throw new ArgumentException("State trajectory contains a null tick record.", nameof(ticks));
            }

            if (tick.WorldId != worldId)
            {
                throw new ArgumentException(
                    "State trajectory contains a tick record for a different world.",
                    nameof(ticks));
            }

            copied.Add(tick);
        }

        copied.Sort(static (left, right) => left.Tick.CompareTo(right.Tick));
        for (int index = 1; index < copied.Count; index++)
        {
            if (copied[index - 1].Tick == copied[index].Tick)
            {
                throw new ArgumentException(
                    string.Create(
                        CultureInfo.InvariantCulture,
                        $"State trajectory contains duplicate tick {copied[index].Tick}."),
                    nameof(ticks));
            }
        }

        WorldId = worldId;
        Ticks = Array.AsReadOnly(copied.ToArray());
    }

    public WorldId WorldId { get; }

    public IReadOnlyList<TickStateRecord> Ticks { get; }

    public StateHash ComputeOverallHash()
    {
        StateHash[] hashes = new StateHash[Ticks.Count];
        for (int index = 0; index < Ticks.Count; index++)
        {
            hashes[index] = Ticks[index].Hash;
        }

        return StateHasher.Chain(hashes);
    }

    public StateTrajectory Slice(long fromTick, long? toTick = null)
    {
        List<TickStateRecord> selected = new();
        for (int index = 0; index < Ticks.Count; index++)
        {
            TickStateRecord tick = Ticks[index];
            if (tick.Tick < fromTick)
            {
                continue;
            }

            if (toTick.HasValue && tick.Tick > toTick.Value)
            {
                break;
            }

            selected.Add(tick);
        }

        return new StateTrajectory(WorldId, selected);
    }
}

/// <summary>
/// Strongly typed trajectory comparison. Reports the earliest divergence tick, the hashes for that tick, and
/// every differing schema/ObjectRef at that tick. Never collapses a mismatch to a sentinel.
/// </summary>
public sealed class TrajectoryDiff
{
    public TrajectoryDiff(
        bool isEquivalent,
        long? earliestDivergenceTick,
        StateHash? expectedHash,
        StateHash? actualHash,
        IEnumerable<StateFieldDifference> fieldDifferences,
        string summary)
    {
        ArgumentNullException.ThrowIfNull(fieldDifferences);
        if (summary is null)
        {
            throw new ArgumentNullException(nameof(summary));
        }

        List<StateFieldDifference> copied = new();
        foreach (StateFieldDifference? difference in fieldDifferences)
        {
            if (difference is null)
            {
                throw new ArgumentException("Field difference list contains a null entry.", nameof(fieldDifferences));
            }

            copied.Add(difference);
        }

        IsEquivalent = isEquivalent;
        EarliestDivergenceTick = earliestDivergenceTick;
        ExpectedHash = expectedHash;
        ActualHash = actualHash;
        FieldDifferences = Array.AsReadOnly(copied.ToArray());
        Summary = summary;
    }

    public bool IsEquivalent { get; }

    public long? EarliestDivergenceTick { get; }

    public StateHash? ExpectedHash { get; }

    public StateHash? ActualHash { get; }

    public IReadOnlyList<StateFieldDifference> FieldDifferences { get; }

    public string Summary { get; }
}

/// <summary>
/// Deterministic canonical state hasher. Uses SHA-256 over a fixed domain tag and version, canonical field order
/// by schema/version/StableId/ObjectRef, length-prefixed strings and payload bytes, and little-endian integers.
/// No Dictionary enumeration order, runtime hash codes, wall clock, RNG, thread identity, or RuntimeHandle ever
/// participates in the digest.
/// </summary>
public static class StateHasher
{
    public const string DomainTag = "GSR-STATE-HASH-V1";
    public const string FieldDomainTag = "GSR-STATE-FIELD-V1";
    public const string CanonicalBytesDomainTag = "GSR-STATE-CANONICAL-BYTES-V1";
    public const string ChainDomainTag = "GSR-STATE-HASH-CHAIN-V1";
    public const int HashVersion = 1;

    public static StateHashResult HashState(StateDescriptor state)
    {
        ArgumentNullException.ThrowIfNull(state);

        StateFieldDigest[] fieldDigests = new StateFieldDigest[state.Fields.Count];
        for (int index = 0; index < state.Fields.Count; index++)
        {
            CanonicalStateField field = state.Fields[index];
            StateHash fieldHash = ComputeField(
                field.Schema,
                field.SchemaVersion,
                field.StableId,
                field.ObjectRef,
                field.Payload);
            fieldDigests[index] = new StateFieldDigest(
                field.Schema,
                field.SchemaVersion,
                field.StableId,
                field.ObjectRef,
                fieldHash);
        }

        using MemoryStream stream = new();
        WriteString(stream, DomainTag);
        WriteInt32(stream, HashVersion);
        WriteWorldId(stream, state.WorldId);
        WriteInt64(stream, state.Tick);
        WriteInt32(stream, state.Fields.Count);
        for (int index = 0; index < state.Fields.Count; index++)
        {
            CanonicalStateField field = state.Fields[index];
            WriteString(stream, field.Schema.Value);
            WriteInt32(stream, field.SchemaVersion);
            WriteStableId(stream, field.StableId);
            WriteObjectRef(stream, field.ObjectRef);
            WriteBytes(stream, field.Payload.Span);
        }

        StateHash hash = StateHash.FromDigest(SHA256.HashData(stream.ToArray()));
        return new StateHashResult(hash, fieldDigests);
    }

    public static StateHash Compute(StateDescriptor state)
    {
        return HashState(state).Hash;
    }

    public static StateHash Compute(WorldId worldId, long tick, IReadOnlyList<CanonicalStateField> fields)
    {
        return Compute(new StateDescriptor(worldId, tick, fields));
    }

    public static StateHash ComputeField(
        SchemaId schema,
        int schemaVersion,
        StableId stableId,
        ObjectRef? objectRef,
        ReadOnlyMemory<byte> payload)
    {
        ValidateSchema(schema, schemaVersion);
        byte[] payloadCopy = payload.ToArray();

        using MemoryStream stream = new();
        WriteString(stream, FieldDomainTag);
        WriteInt32(stream, HashVersion);
        WriteString(stream, schema.Value);
        WriteInt32(stream, schemaVersion);
        WriteStableId(stream, stableId);
        WriteObjectRef(stream, objectRef);
        WriteBytes(stream, payloadCopy);
        return StateHash.FromDigest(SHA256.HashData(stream.ToArray()));
    }

    /// <summary>
    /// Hashes schema-versioned canonical payload bytes. Input bytes are defensively copied before hashing and are
    /// bound to the schema identity/version, so two different schemas never share a canonical hash domain.
    /// </summary>
    public static StateHash ComputeCanonicalBytes(
        SchemaId schema,
        int schemaVersion,
        ReadOnlyMemory<byte> canonicalPayload)
    {
        ValidateSchema(schema, schemaVersion);
        byte[] payloadCopy = canonicalPayload.ToArray();

        using MemoryStream stream = new();
        WriteString(stream, CanonicalBytesDomainTag);
        WriteInt32(stream, HashVersion);
        WriteString(stream, schema.Value);
        WriteInt32(stream, schemaVersion);
        WriteBytes(stream, payloadCopy);
        return StateHash.FromDigest(SHA256.HashData(stream.ToArray()));
    }

    /// <summary>Computes a deterministic ordered chain hash over per-tick state hashes.</summary>
    public static StateHash Chain(IEnumerable<StateHash> hashes)
    {
        ArgumentNullException.ThrowIfNull(hashes);
        StateHash[] copied = new List<StateHash>(hashes).ToArray();
        for (int index = 0; index < copied.Length; index++)
        {
            if (copied[index] is null)
            {
                throw new ArgumentException("Hash chain contains a null state hash.", nameof(hashes));
            }
        }

        using MemoryStream stream = new();
        WriteString(stream, ChainDomainTag);
        WriteInt32(stream, HashVersion);
        WriteInt32(stream, copied.Length);
        for (int index = 0; index < copied.Length; index++)
        {
            WriteString(stream, copied[index].CanonicalText);
        }

        return StateHash.FromDigest(SHA256.HashData(stream.ToArray()));
    }

    /// <summary>
    /// Compares two state trajectories and reports the earliest divergence tick with exact schema/ObjectRef field
    /// differences. Missing or extra ticks are reported at the earliest differing tick instead of being skipped.
    /// </summary>
    public static TrajectoryDiff Compare(StateTrajectory expected, StateTrajectory actual)
    {
        ArgumentNullException.ThrowIfNull(expected);
        ArgumentNullException.ThrowIfNull(actual);

        bool worldsDiffer = expected.WorldId != actual.WorldId;
        int expectedIndex = 0;
        int actualIndex = 0;
        while (expectedIndex < expected.Ticks.Count || actualIndex < actual.Ticks.Count)
        {
            if (expectedIndex >= expected.Ticks.Count)
            {
                TickStateRecord extra = actual.Ticks[actualIndex];
                List<StateFieldDifference> missingExpected = new();
                foreach (StateFieldDigest field in extra.Fields)
                {
                    missingExpected.Add(new StateFieldDifference(
                        field.Schema,
                        field.SchemaVersion,
                        field.StableId,
                        field.ObjectRef,
                        StateFieldDifferenceKind.MissingInExpected,
                        null,
                        field.Hash));
                }

                return new TrajectoryDiff(
                    false,
                    extra.Tick,
                    null,
                    extra.Hash,
                    missingExpected,
                    FormatSummary(
                        extra.Tick,
                        null,
                        extra.Hash,
                        missingExpected,
                        "Actual trajectory contains an unexpected extra tick."));
            }

            if (actualIndex >= actual.Ticks.Count)
            {
                TickStateRecord missing = expected.Ticks[expectedIndex];
                List<StateFieldDifference> missingActual = new();
                foreach (StateFieldDigest field in missing.Fields)
                {
                    missingActual.Add(new StateFieldDifference(
                        field.Schema,
                        field.SchemaVersion,
                        field.StableId,
                        field.ObjectRef,
                        StateFieldDifferenceKind.MissingInActual,
                        field.Hash,
                        null));
                }

                return new TrajectoryDiff(
                    false,
                    missing.Tick,
                    missing.Hash,
                    null,
                    missingActual,
                    FormatSummary(
                        missing.Tick,
                        missing.Hash,
                        null,
                        missingActual,
                        "Actual trajectory is missing an expected tick."));
            }

            TickStateRecord expectedTick = expected.Ticks[expectedIndex];
            TickStateRecord actualTick = actual.Ticks[actualIndex];
            if (expectedTick.Tick < actualTick.Tick)
            {
                List<StateFieldDifference> missingActual = new();
                foreach (StateFieldDigest field in expectedTick.Fields)
                {
                    missingActual.Add(new StateFieldDifference(
                        field.Schema,
                        field.SchemaVersion,
                        field.StableId,
                        field.ObjectRef,
                        StateFieldDifferenceKind.MissingInActual,
                        field.Hash,
                        null));
                }

                return new TrajectoryDiff(
                    false,
                    expectedTick.Tick,
                    expectedTick.Hash,
                    null,
                    missingActual,
                    FormatSummary(
                        expectedTick.Tick,
                        expectedTick.Hash,
                        null,
                        missingActual,
                        "Actual trajectory is missing an expected tick."));
            }

            if (actualTick.Tick < expectedTick.Tick)
            {
                List<StateFieldDifference> missingExpected = new();
                foreach (StateFieldDigest field in actualTick.Fields)
                {
                    missingExpected.Add(new StateFieldDifference(
                        field.Schema,
                        field.SchemaVersion,
                        field.StableId,
                        field.ObjectRef,
                        StateFieldDifferenceKind.MissingInExpected,
                        null,
                        field.Hash));
                }

                return new TrajectoryDiff(
                    false,
                    actualTick.Tick,
                    null,
                    actualTick.Hash,
                    missingExpected,
                    FormatSummary(
                        actualTick.Tick,
                        null,
                        actualTick.Hash,
                        missingExpected,
                        "Actual trajectory contains an unexpected extra tick."));
            }

            if (expectedTick.Hash != actualTick.Hash || worldsDiffer)
            {
                List<StateFieldDifference> differences = CompareFields(expectedTick.Fields, actualTick.Fields);
                string context = worldsDiffer
                    ? "WorldId differs between trajectories."
                    : "Field digests differ.";
                return new TrajectoryDiff(
                    false,
                    expectedTick.Tick,
                    expectedTick.Hash,
                    actualTick.Hash,
                    differences,
                    FormatSummary(
                        expectedTick.Tick,
                        expectedTick.Hash,
                        actualTick.Hash,
                        differences,
                        context));
            }

            expectedIndex++;
            actualIndex++;
        }

        if (worldsDiffer)
        {
            return new TrajectoryDiff(
                false,
                expected.Ticks.Count > 0 ? expected.Ticks[0].Tick : null,
                expected.Ticks.Count > 0 ? expected.Ticks[0].Hash : null,
                actual.Ticks.Count > 0 ? actual.Ticks[0].Hash : null,
                Array.Empty<StateFieldDifference>(),
                "WorldId differs between empty or identical trajectories.");
        }

        return new TrajectoryDiff(
            true,
            null,
            null,
            null,
            Array.Empty<StateFieldDifference>(),
            "Trajectories are equivalent for every tick.");
    }

    private static List<StateFieldDifference> CompareFields(
        IReadOnlyList<StateFieldDigest> expected,
        IReadOnlyList<StateFieldDigest> actual)
    {
        List<StateFieldDifference> differences = new();
        int expectedIndex = 0;
        int actualIndex = 0;
        while (expectedIndex < expected.Count || actualIndex < actual.Count)
        {
            if (expectedIndex >= expected.Count)
            {
                StateFieldDigest actualField = actual[actualIndex];
                differences.Add(new StateFieldDifference(
                    actualField.Schema,
                    actualField.SchemaVersion,
                    actualField.StableId,
                    actualField.ObjectRef,
                    StateFieldDifferenceKind.MissingInExpected,
                    null,
                    actualField.Hash));
                actualIndex++;
                continue;
            }

            if (actualIndex >= actual.Count)
            {
                StateFieldDigest expectedField = expected[expectedIndex];
                differences.Add(new StateFieldDifference(
                    expectedField.Schema,
                    expectedField.SchemaVersion,
                    expectedField.StableId,
                    expectedField.ObjectRef,
                    StateFieldDifferenceKind.MissingInActual,
                    expectedField.Hash,
                    null));
                expectedIndex++;
                continue;
            }

            StateFieldDigest left = expected[expectedIndex];
            StateFieldDigest right = actual[actualIndex];
            int comparison = CompareFieldIdentity(left, right);
            if (comparison == 0)
            {
                if (left.Hash != right.Hash)
                {
                    differences.Add(new StateFieldDifference(
                        left.Schema,
                        left.SchemaVersion,
                        left.StableId,
                        left.ObjectRef,
                        StateFieldDifferenceKind.Changed,
                        left.Hash,
                        right.Hash));
                }

                expectedIndex++;
                actualIndex++;
            }
            else if (comparison < 0)
            {
                differences.Add(new StateFieldDifference(
                    left.Schema,
                    left.SchemaVersion,
                    left.StableId,
                    left.ObjectRef,
                    StateFieldDifferenceKind.MissingInActual,
                    left.Hash,
                    null));
                expectedIndex++;
            }
            else
            {
                differences.Add(new StateFieldDifference(
                    right.Schema,
                    right.SchemaVersion,
                    right.StableId,
                    right.ObjectRef,
                    StateFieldDifferenceKind.MissingInExpected,
                    null,
                    right.Hash));
                actualIndex++;
            }
        }

        return differences;
    }

    private static int CompareFieldIdentity(StateFieldDigest left, StateFieldDigest right)
    {
        int comparison = string.CompareOrdinal(left.Schema.Value, right.Schema.Value);
        if (comparison != 0)
        {
            return comparison;
        }

        comparison = left.SchemaVersion.CompareTo(right.SchemaVersion);
        if (comparison != 0)
        {
            return comparison;
        }

        comparison = left.StableId.CompareTo(right.StableId);
        if (comparison != 0)
        {
            return comparison;
        }

        return StateDescriptor.CompareObjectRefs(left.ObjectRef, right.ObjectRef);
    }

    private static string FormatSummary(
        long tick,
        StateHash? expectedHash,
        StateHash? actualHash,
        IReadOnlyList<StateFieldDifference> differences,
        string context)
    {
        StringBuilder builder = new();
        builder.Append("Divergence at tick ");
        builder.Append(tick.ToString(CultureInfo.InvariantCulture));
        builder.Append(": ");
        builder.Append(context);
        builder.Append(" Expected=");
        builder.Append(expectedHash is null ? "<none>" : expectedHash.CanonicalText);
        builder.Append(" Actual=");
        builder.Append(actualHash is null ? "<none>" : actualHash.CanonicalText);
        builder.Append(". Differences=");
        builder.Append(differences.Count.ToString(CultureInfo.InvariantCulture));
        int limit = Math.Min(differences.Count, 8);
        for (int index = 0; index < limit; index++)
        {
            StateFieldDifference difference = differences[index];
            builder.Append(index == 0 ? " [" : "; [");
            builder.Append(difference.Kind.ToString());
            builder.Append(" schema=");
            builder.Append(difference.Schema.Value);
            builder.Append("@v");
            builder.Append(difference.SchemaVersion.ToString(CultureInfo.InvariantCulture));
            builder.Append(" stableId=");
            builder.Append(FormatStableId(difference.StableId));
            builder.Append(" objectRef=");
            builder.Append(StateDescriptor.FormatObjectRef(difference.ObjectRef));
            builder.Append(']');
        }

        if (differences.Count > limit)
        {
            builder.Append(" (+");
            builder.Append((differences.Count - limit).ToString(CultureInfo.InvariantCulture));
            builder.Append(" more)");
        }

        return builder.ToString();
    }

    private static string FormatStableId(StableId stableId)
    {
        return string.Create(
            CultureInfo.InvariantCulture,
            $"{stableId.High:x16}:{stableId.Low:x16}");
    }

    private static void ValidateSchema(SchemaId schema, int schemaVersion)
    {
        if (string.IsNullOrWhiteSpace(schema.Value))
        {
            throw new ArgumentException("Canonical schema identifier must not be empty.", nameof(schema));
        }

        if (schemaVersion <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(schemaVersion), "Canonical schema version must be positive.");
        }
    }

    private static void WriteWorldId(Stream stream, WorldId worldId)
    {
        WriteUInt64(stream, worldId.High);
        WriteUInt64(stream, worldId.Low);
    }

    private static void WriteStableId(Stream stream, StableId stableId)
    {
        WriteUInt64(stream, stableId.High);
        WriteUInt64(stream, stableId.Low);
    }

    private static void WriteObjectRef(Stream stream, ObjectRef? reference)
    {
        if (!reference.HasValue)
        {
            stream.WriteByte(0);
            return;
        }

        stream.WriteByte(1);
        WriteWorldId(stream, reference.Value.World);
        WriteString(stream, reference.Value.Kind.Value);
        WriteStableId(stream, reference.Value.Id);
    }

    private static void WriteInt32(Stream stream, int value)
    {
        Span<byte> buffer = stackalloc byte[sizeof(int)];
        BinaryPrimitives.WriteInt32LittleEndian(buffer, value);
        stream.Write(buffer);
    }

    private static void WriteInt64(Stream stream, long value)
    {
        Span<byte> buffer = stackalloc byte[sizeof(long)];
        BinaryPrimitives.WriteInt64LittleEndian(buffer, value);
        stream.Write(buffer);
    }

    private static void WriteUInt64(Stream stream, ulong value)
    {
        Span<byte> buffer = stackalloc byte[sizeof(ulong)];
        BinaryPrimitives.WriteUInt64LittleEndian(buffer, value);
        stream.Write(buffer);
    }

    private static void WriteString(Stream stream, string value)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(value);
        WriteInt32(stream, bytes.Length);
        stream.Write(bytes, 0, bytes.Length);
    }

    private static void WriteBytes(Stream stream, ReadOnlySpan<byte> bytes)
    {
        WriteInt32(stream, bytes.Length);
        stream.Write(bytes);
    }
}
