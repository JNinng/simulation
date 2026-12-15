using System.Globalization;
using Gsr.Abstractions.Results;
using Gsr.Abstractions.Serialization;
using Gsr.Persistence.Contracts;
using Gsr.Persistence.Runtime;

namespace Gsr.Persistence.Json;

/// <summary>
/// Explicit migration category. DTO migrations convert snapshot participant payloads; definition migrations
/// convert content definition payloads. The two categories are kept in separate registries and schemas are
/// classified by the <c>gsr.definition.</c> namespace prefix so cross-category registration and execution are
/// rejected instead of silently mixing migration chains.
/// </summary>
public enum MigrationCategory : byte
{
    Dto = 1,
    Definition = 2,
}

/// <summary>
/// Deterministic diagnostic record for one executed migration step. Checksums use the canonical snapshot chunk
/// checksum format (<c>sha256:&lt;lowercase hex&gt;</c>).
/// </summary>
public sealed record MigrationStepDiagnostic(
    int StepIndex,
    SchemaId Schema,
    int FromVersion,
    int ToVersion,
    string InputChecksum,
    string OutputChecksum,
    int InputLength,
    int OutputLength);

/// <summary>
/// Result of migrating one payload to a schema's current target version. <see cref="Payload"/> is an isolated
/// copy; callers may not rely on the input buffer remaining alive. Both checksums use the canonical snapshot
/// chunk checksum format.
/// </summary>
public sealed record MigratedPayload(
    SchemaId Schema,
    int OriginalVersion,
    int TargetVersion,
    ReadOnlyMemory<byte> Payload,
    string OriginalChecksum,
    string TargetChecksum,
    int AppliedStepCount,
    IReadOnlyList<MigrationStepDiagnostic> Diagnostics);

/// <summary>
/// Deterministic, thread-safe schema migration registry implementing the restore-time migration catalog port.
/// <para>
/// Each schema owns one contiguous chain of single-version steps keyed by <c>(Schema, FromVersion)</c> with
/// <c>ToVersion == FromVersion + 1</c>. Registration is atomic: duplicate keys, branches, skipped versions,
/// non-adjacent transitions, and steps advancing beyond a declared target are rejected without modifying the
/// registry. Migration steps are pure <c>bytes -&gt; bytes</c> transformations; the registry never invokes a step
/// while holding its internal lock, never mutates the caller's input buffer, and always returns an isolated
/// payload copy on success.
/// </para>
/// </summary>
public sealed class MigrationRegistry : IRestoreMigrationCatalog
{
    /// <summary>Namespace prefix reserved for Definition schema migrations.</summary>
    public const string DefinitionSchemaPrefix = "gsr.definition.";

    private readonly object _sync = new();
    private readonly Dictionary<SchemaId, SchemaEntry> _entries = new();
    private readonly MigrationCategory _category;

    public MigrationRegistry()
        : this(MigrationCategory.Dto)
    {
    }

    public MigrationRegistry(MigrationCategory category)
    {
        if (category is not (MigrationCategory.Dto or MigrationCategory.Definition))
        {
            throw new ArgumentOutOfRangeException(nameof(category), category, "Migration category is not defined.");
        }

        _category = category;
    }

    /// <summary>Migration category enforced by this registry instance.</summary>
    public MigrationCategory Category => _category;

    public static MigrationRegistry CreateDtoRegistry()
    {
        return new MigrationRegistry(MigrationCategory.Dto);
    }

    public static MigrationRegistry CreateDefinitionRegistry()
    {
        return new MigrationRegistry(MigrationCategory.Definition);
    }

    /// <summary>
    /// Classifies a schema by its namespace convention. Schemas beginning with
    /// <see cref="DefinitionSchemaPrefix"/> belong to Definition migrations; all other schemas belong to DTO
    /// migrations.
    /// </summary>
    public static MigrationCategory ClassifySchema(SchemaId schema)
    {
        string value = schema.Value;
        return value is not null && value.StartsWith(DefinitionSchemaPrefix, StringComparison.Ordinal)
            ? MigrationCategory.Definition
            : MigrationCategory.Dto;
    }

    /// <summary>
    /// Registers one single-version migration step. The step's schema must not be empty, belong to this
    /// registry's category, start at a positive version, advance exactly one version, and extend the schema's
    /// contiguous chain without branching. Failure leaves the registry unchanged.
    /// </summary>
    public Result<Unit> Register(IMigrationStep step)
    {
        if (step is null)
        {
            return Failure<Unit>(ErrorCode.InvalidArgument, "Migration step is null.");
        }

        if (!TryReadMetadata(step, out SchemaId schema, out int fromVersion, out int toVersion, out GsrError metadataError))
        {
            return Result<Unit>.Failure(metadataError);
        }

        Result<Unit> categoryResult = ValidateSchemaCategory(schema);
        if (!categoryResult.IsSuccess)
        {
            return categoryResult;
        }

        Result<Unit> transitionResult = ValidateTransition(schema, fromVersion, toVersion);
        if (!transitionResult.IsSuccess)
        {
            return transitionResult;
        }

        lock (_sync)
        {
            return RegisterLocked(step, schema, fromVersion, toVersion);
        }
    }

    /// <summary>
    /// Declares the current target schema version for a schema, including schemas that have no migration steps.
    /// A schema with an existing step chain may only declare the highest version reached by that chain; a
    /// different value is rejected so a declared target can never create an implicit chain gap.
    /// </summary>
    public Result<Unit> RegisterTargetVersion(SchemaId schema, int targetVersion)
    {
        Result<Unit> categoryResult = ValidateSchemaCategory(schema);
        if (!categoryResult.IsSuccess)
        {
            return categoryResult;
        }

        if (targetVersion <= 0)
        {
            return Failure<Unit>(
                ErrorCode.ValidationFailed,
                "Target schema version must be positive.",
                FormatSchemaVersion(schema, targetVersion));
        }

        lock (_sync)
        {
            if (!_entries.TryGetValue(schema, out SchemaEntry? entry))
            {
                SchemaEntry created = new() { TargetVersion = targetVersion };
                _entries.Add(schema, created);
                return Result<Unit>.Success(Unit.Value);
            }

            if (entry.TargetVersion is int existingTarget)
            {
                if (existingTarget != targetVersion)
                {
                    return Failure<Unit>(
                        ErrorCode.ValidationFailed,
                        "Target schema version is already registered with a different value.",
                        string.Create(
                            CultureInfo.InvariantCulture,
                            $"Schema='{schema.Value}'; ExistingTargetVersion={existingTarget}; RequestedTargetVersion={targetVersion}."));
                }

                return Result<Unit>.Success(Unit.Value);
            }

            if (entry.Steps.Count > 0 && entry.MaxTo != targetVersion)
            {
                return Failure<Unit>(
                    ErrorCode.ValidationFailed,
                    "Target schema version does not match the highest registered migration step.",
                    string.Create(
                        CultureInfo.InvariantCulture,
                        $"Schema='{schema.Value}'; HighestStepVersion={entry.MaxTo}; RequestedTargetVersion={targetVersion}."));
            }

            entry.TargetVersion = targetVersion;
            return Result<Unit>.Success(Unit.Value);
        }
    }

    /// <summary>
    /// Convenience alias for <see cref="RegisterTargetVersion"/> using restore-catalog terminology.
    /// </summary>
    public Result<Unit> RegisterSchema(SchemaId schema, int currentVersion)
    {
        return RegisterTargetVersion(schema, currentVersion);
    }

    /// <summary>
    /// Resolves the current target version for a registered schema. Unknown schemas return
    /// <see cref="ErrorCode.NotFound"/>; schemas belonging to the other migration category return
    /// <see cref="ErrorCode.SchemaMismatch"/>.
    /// </summary>
    public Result<int> ResolveTargetVersion(SchemaId schema)
    {
        if (string.IsNullOrWhiteSpace(schema.Value))
        {
            return Failure<int>(ErrorCode.InvalidArgument, "Snapshot schema identifier is empty.");
        }

        Result<Unit> categoryResult = ValidateSchemaCategory(schema);
        if (!categoryResult.IsSuccess)
        {
            return Result<int>.Failure(categoryResult.Error);
        }

        lock (_sync)
        {
            if (_entries.TryGetValue(schema, out SchemaEntry? entry))
            {
                int targetVersion = entry.EffectiveTargetVersion;
                if (targetVersion <= 0)
                {
                    return Failure<int>(
                        ErrorCode.InternalError,
                        "Registered snapshot schema has no valid target version.",
                        "Schema='" + schema.Value + "'.");
                }

                return Result<int>.Success(targetVersion);
            }
        }

        return Failure<int>(
            ErrorCode.NotFound,
            "Snapshot schema is not registered for restore.",
            "Schema='" + schema.Value + "'.");
    }

    /// <summary>
    /// Resolves the exact single-step migration for <c>(schema, fromVersion)</c>. Missing transitions return
    /// <see cref="ErrorCode.MigrationMissing"/>; schemas belonging to the other migration category return
    /// <see cref="ErrorCode.SchemaMismatch"/>.
    /// </summary>
    public Result<IMigrationStep> ResolveStep(SchemaId schema, int fromVersion)
    {
        if (string.IsNullOrWhiteSpace(schema.Value))
        {
            return Failure<IMigrationStep>(ErrorCode.InvalidArgument, "Snapshot schema identifier is empty.");
        }

        if (fromVersion <= 0)
        {
            return Failure<IMigrationStep>(
                ErrorCode.InvalidArgument,
                "Snapshot schema migration source version must be positive.",
                "Schema='" + schema.Value + "'.");
        }

        Result<Unit> categoryResult = ValidateSchemaCategory(schema);
        if (!categoryResult.IsSuccess)
        {
            return Result<IMigrationStep>.Failure(categoryResult.Error);
        }

        lock (_sync)
        {
            if (_entries.TryGetValue(schema, out SchemaEntry? entry) &&
                entry.Steps.TryGetValue(fromVersion, out IMigrationStep? step))
            {
                return Result<IMigrationStep>.Success(step);
            }
        }

        return Failure<IMigrationStep>(
            ErrorCode.MigrationMissing,
            "Snapshot schema migration step is missing.",
            string.Create(
                CultureInfo.InvariantCulture,
                $"Schema='{schema.Value}'; FromVersion={fromVersion}; ToVersion={FormatNextVersion(fromVersion)}."));
    }

    /// <summary>
    /// Migrates a payload from <paramref name="fromVersion"/> to the schema's current target version by invoking
    /// each consecutive single-version step once. When the payload is already at the target version an isolated
    /// copy is returned without invoking any step. Failures report the original payload checksum for diagnostics
    /// and never mutate the input buffer or expose partial step output.
    /// </summary>
    public Result<MigratedPayload> Migrate(SchemaId schema, int fromVersion, ReadOnlyMemory<byte> payload)
    {
        return MigrateCore(schema, fromVersion, payload, expectedInputChecksum: null, enforceExpectedChecksum: false);
    }

    /// <summary>
    /// Migrates a payload after verifying its expected checksum with the snapshot checksum compatibility rules
    /// (canonical <c>sha256:&lt;hex&gt;</c> or bare lowercase hex). Mismatches fail with
    /// <see cref="ErrorCode.CorruptData"/> before any step executes.
    /// </summary>
    public Result<MigratedPayload> Migrate(
        SchemaId schema,
        int fromVersion,
        ReadOnlyMemory<byte> payload,
        string expectedInputChecksum)
    {
        return MigrateCore(schema, fromVersion, payload, expectedInputChecksum, enforceExpectedChecksum: true);
    }

    /// <summary>Returns registered schema identifiers in ordinal order.</summary>
    public IReadOnlyList<SchemaId> GetSchemas()
    {
        SchemaId[] schemas;
        lock (_sync)
        {
            schemas = _entries.Keys.ToArray();
        }

        Array.Sort(schemas, static (left, right) => string.CompareOrdinal(left.Value, right.Value));
        return Array.AsReadOnly(schemas);
    }

    /// <summary>Returns registered schema target versions in ordinal schema order.</summary>
    public IReadOnlyList<RestoreSchemaTarget> GetTargets()
    {
        RestoreSchemaTarget[] targets;
        lock (_sync)
        {
            KeyValuePair<SchemaId, SchemaEntry>[] entries = _entries.ToArray();
            targets = new RestoreSchemaTarget[entries.Length];
            for (int index = 0; index < entries.Length; index++)
            {
                targets[index] = new RestoreSchemaTarget(
                    entries[index].Key,
                    entries[index].Value.EffectiveTargetVersion);
            }
        }

        Array.Sort(targets, static (left, right) => string.CompareOrdinal(left.Schema.Value, right.Schema.Value));
        return Array.AsReadOnly(targets);
    }

    private Result<Unit> RegisterLocked(
        IMigrationStep step,
        SchemaId schema,
        int fromVersion,
        int toVersion)
    {
        if (_entries.TryGetValue(schema, out SchemaEntry? existing))
        {
            if (existing.Steps.ContainsKey(fromVersion))
            {
                return Failure<Unit>(
                    ErrorCode.DuplicateIdentity,
                    "Migration step key is already registered.",
                    FormatStep(schema, fromVersion, toVersion));
            }

            if (existing.TargetVersion is int declaredTarget && toVersion > declaredTarget)
            {
                return Failure<Unit>(
                    ErrorCode.ValidationFailed,
                    "Migration step advances beyond the declared target schema version.",
                    string.Create(
                        CultureInfo.InvariantCulture,
                        $"Schema='{schema.Value}'; FromVersion={fromVersion}; ToVersion={toVersion}; TargetVersion={declaredTarget}."));
            }

            if (existing.Steps.Count > 0)
            {
                bool appends = fromVersion == existing.MaxTo;
                bool prepends = toVersion == existing.MinFrom;
                if (!appends && !prepends)
                {
                    return Failure<Unit>(
                        ErrorCode.ValidationFailed,
                        "Migration step does not extend the contiguous migration chain for the schema.",
                        string.Create(
                            CultureInfo.InvariantCulture,
                            $"Schema='{schema.Value}'; FromVersion={fromVersion}; ToVersion={toVersion}; " +
                            $"ExpectedFromVersion={existing.MaxTo}; OrToVersion={existing.MinFrom}."));
                }
            }

            existing.Add(fromVersion, toVersion, step);
            return Result<Unit>.Success(Unit.Value);
        }

        SchemaEntry created = new();
        created.Add(fromVersion, toVersion, step);
        _entries.Add(schema, created);
        return Result<Unit>.Success(Unit.Value);
    }

    private Result<MigratedPayload> MigrateCore(
        SchemaId schema,
        int fromVersion,
        ReadOnlyMemory<byte> payload,
        string? expectedInputChecksum,
        bool enforceExpectedChecksum)
    {
        if (string.IsNullOrWhiteSpace(schema.Value))
        {
            return Failure<MigratedPayload>(
                ErrorCode.ValidationFailed,
                "Snapshot migration schema identifier is empty.");
        }

        if (fromVersion <= 0)
        {
            return Failure<MigratedPayload>(
                ErrorCode.ValidationFailed,
                "Snapshot migration source version must be positive.",
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"Schema='{schema.Value}'; FromVersion={fromVersion}."));
        }

        if (payload.IsEmpty)
        {
            return Failure<MigratedPayload>(
                ErrorCode.ValidationFailed,
                "Snapshot migration payload is empty.",
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"Schema='{schema.Value}'; FromVersion={fromVersion}."));
        }

        string originalChecksum = SnapshotChecksum.ComputeChunkChecksum(payload.Span);
        Result<Unit> categoryResult = ValidateSchemaCategory(schema);
        if (!categoryResult.IsSuccess)
        {
            GsrError categoryError = categoryResult.Error;
            return Result<MigratedPayload>.Failure(new GsrError(
                categoryError.Code,
                categoryError.Message,
                AppendDetail(
                    string.Create(
                        CultureInfo.InvariantCulture,
                        $"Schema='{schema.Value}'; FromVersion={fromVersion}; OriginalChecksum='{originalChecksum}'."),
                    categoryError.Detail)));
        }

        if (enforceExpectedChecksum)
        {
            if (string.IsNullOrWhiteSpace(expectedInputChecksum))
            {
                return Failure<MigratedPayload>(
                    ErrorCode.InvalidArgument,
                    "Expected input checksum is empty.",
                    "Schema='" + schema.Value + "'; OriginalChecksum='" + originalChecksum + "'.");
            }

            if (!SnapshotChecksum.MatchesChunkChecksum(payload.Span, expectedInputChecksum))
            {
                return Failure<MigratedPayload>(
                    ErrorCode.CorruptData,
                    "Snapshot migration input checksum does not match the expected checksum.",
                    string.Create(
                        CultureInfo.InvariantCulture,
                        $"Schema='{schema.Value}'; FromVersion={fromVersion}; OriginalChecksum='{originalChecksum}'; ExpectedChecksum='{expectedInputChecksum}'."));
            }
        }

        int targetVersion;
        KeyValuePair<int, IMigrationStep>[] stepSnapshot;
        lock (_sync)
        {
            if (!_entries.TryGetValue(schema, out SchemaEntry? entry))
            {
                return Failure<MigratedPayload>(
                    ErrorCode.NotFound,
                    "Snapshot schema is not registered for migration.",
                    string.Create(
                        CultureInfo.InvariantCulture,
                        $"Schema='{schema.Value}'; FromVersion={fromVersion}; OriginalChecksum='{originalChecksum}'."));
            }

            targetVersion = entry.EffectiveTargetVersion;
            stepSnapshot = entry.Steps.ToArray();
        }

        if (fromVersion > targetVersion)
        {
            return Failure<MigratedPayload>(
                ErrorCode.ValidationFailed,
                "Snapshot schema version is newer than the supported target version.",
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"Schema='{schema.Value}'; FromVersion={fromVersion}; TargetVersion={targetVersion}; " +
                    $"OriginalChecksum='{originalChecksum}'."));
        }

        if (fromVersion == targetVersion)
        {
            byte[] identityPayload = payload.ToArray();
            string identityChecksum = SnapshotChecksum.ComputeChunkChecksum(identityPayload);
            return Result<MigratedPayload>.Success(new MigratedPayload(
                schema,
                fromVersion,
                targetVersion,
                new ReadOnlyMemory<byte>(identityPayload),
                originalChecksum,
                identityChecksum,
                0,
                Array.Empty<MigrationStepDiagnostic>()));
        }

        byte[] current = payload.ToArray();
        List<MigrationStepDiagnostic> diagnostics = new();
        int currentVersion = fromVersion;
        while (currentVersion < targetVersion)
        {
            IMigrationStep? step = FindStep(stepSnapshot, currentVersion);
            if (step is null)
            {
                return Failure<MigratedPayload>(
                    ErrorCode.MigrationMissing,
                    "Snapshot schema migration step is missing.",
                    string.Create(
                        CultureInfo.InvariantCulture,
                        $"Schema='{schema.Value}'; FromVersion={currentVersion}; ToVersion={FormatNextVersion(currentVersion)}; " +
                        $"RequestedFromVersion={fromVersion}; TargetVersion={targetVersion}; OriginalChecksum='{originalChecksum}'."));
            }

            if (!TryReadMetadata(
                step,
                out SchemaId stepSchema,
                out int stepFrom,
                out int stepTo,
                out GsrError metadataError))
            {
                return Failure<MigratedPayload>(
                    metadataError.Code,
                    metadataError.Message,
                    AppendDetail(
                        string.Create(
                            CultureInfo.InvariantCulture,
                            $"Schema='{schema.Value}'; FromVersion={currentVersion}; OriginalChecksum='{originalChecksum}'."),
                        metadataError.Detail));
            }

            if (stepSchema != schema || stepFrom != currentVersion || stepTo != currentVersion + 1)
            {
                return Failure<MigratedPayload>(
                    ErrorCode.SchemaMismatch,
                    "Snapshot migration step metadata does not match the requested schema transition.",
                    string.Create(
                        CultureInfo.InvariantCulture,
                        $"RequestedSchema='{schema.Value}'; RequestedFrom={currentVersion}; RequestedTo={currentVersion + 1}; " +
                        $"StepSchema='{stepSchema.Value}'; StepFrom={stepFrom}; StepTo={stepTo}; OriginalChecksum='{originalChecksum}'."));
            }

            string inputChecksum = SnapshotChecksum.ComputeChunkChecksum(current);
            Result<ReadOnlyMemory<byte>> stepResult;
            try
            {
                stepResult = step.Migrate(new ReadOnlyMemory<byte>(current));
            }
            catch (Exception exception)
            {
                return Failure<MigratedPayload>(
                    ErrorCode.InternalError,
                    "Snapshot migration step threw an unexpected exception.",
                    string.Create(
                        CultureInfo.InvariantCulture,
                        $"Schema='{schema.Value}'; FromVersion={currentVersion}; ToVersion={currentVersion + 1}; " +
                        $"OriginalChecksum='{originalChecksum}'; Exception={exception.GetType().Name}: {exception.Message}"));
            }

            if (!stepResult.IsSuccess)
            {
                GsrError stepError = stepResult.Error;
                ErrorCode code = stepError.Code == ErrorCode.None ? ErrorCode.InternalError : stepError.Code;
                string message = string.IsNullOrWhiteSpace(stepError.Message)
                    ? "Snapshot migration step failed."
                    : stepError.Message;
                string detail = AppendDetail(
                    string.Create(
                        CultureInfo.InvariantCulture,
                        $"Schema='{schema.Value}'; FromVersion={currentVersion}; ToVersion={currentVersion + 1}; " +
                        $"OriginalChecksum='{originalChecksum}'."),
                    string.IsNullOrWhiteSpace(stepError.Detail) ? string.Empty : stepError.Detail);
                return Result<MigratedPayload>.Failure(new GsrError(code, message, detail));
            }

            if (stepResult.Value.IsEmpty)
            {
                return Failure<MigratedPayload>(
                    ErrorCode.ValidationFailed,
                    "Snapshot migration step produced an empty payload.",
                    string.Create(
                        CultureInfo.InvariantCulture,
                        $"Schema='{schema.Value}'; FromVersion={currentVersion}; ToVersion={currentVersion + 1}; " +
                        $"OriginalChecksum='{originalChecksum}'."));
            }

            byte[] next = stepResult.Value.ToArray();
            string outputChecksum = SnapshotChecksum.ComputeChunkChecksum(next);
            diagnostics.Add(new MigrationStepDiagnostic(
                diagnostics.Count,
                schema,
                currentVersion,
                currentVersion + 1,
                inputChecksum,
                outputChecksum,
                current.Length,
                next.Length));
            current = next;
            currentVersion++;
        }

        string finalChecksum = SnapshotChecksum.ComputeChunkChecksum(current);
        return Result<MigratedPayload>.Success(new MigratedPayload(
            schema,
            fromVersion,
            currentVersion,
            new ReadOnlyMemory<byte>(current),
            originalChecksum,
            finalChecksum,
            diagnostics.Count,
            Array.AsReadOnly(diagnostics.ToArray())));
    }

    private Result<Unit> ValidateSchemaCategory(SchemaId schema)
    {
        if (string.IsNullOrWhiteSpace(schema.Value))
        {
            return Failure<Unit>(ErrorCode.ValidationFailed, "Schema identifier is empty.");
        }

        string value = schema.Value;
        if (_category == MigrationCategory.Definition)
        {
            if (!value.StartsWith(DefinitionSchemaPrefix, StringComparison.Ordinal))
            {
                return Failure<Unit>(
                    ErrorCode.SchemaMismatch,
                    "Schema does not belong to the Definition migration namespace.",
                    "Schema='" + value + "'; Category=Definition.");
            }

            if (value.Length == DefinitionSchemaPrefix.Length ||
                string.IsNullOrWhiteSpace(value.Substring(DefinitionSchemaPrefix.Length)))
            {
                return Failure<Unit>(
                    ErrorCode.ValidationFailed,
                    "Definition schema identifier is incomplete.",
                    "Schema='" + value + "'.");
            }

            return Result<Unit>.Success(Unit.Value);
        }

        if (value.StartsWith(DefinitionSchemaPrefix, StringComparison.Ordinal))
        {
            return Failure<Unit>(
                ErrorCode.SchemaMismatch,
                "Schema belongs to the Definition migration namespace, not DTO migrations.",
                "Schema='" + value + "'; Category=Dto.");
        }

        return Result<Unit>.Success(Unit.Value);
    }

    private static Result<Unit> ValidateTransition(SchemaId schema, int fromVersion, int toVersion)
    {
        if (fromVersion <= 0)
        {
            return Failure<Unit>(
                ErrorCode.ValidationFailed,
                "Migration step source version must be positive.",
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"Schema='{schema.Value}'; FromVersion={fromVersion}."));
        }

        if (fromVersion == int.MaxValue)
        {
            return Failure<Unit>(
                ErrorCode.ValidationFailed,
                "Migration step source version cannot be advanced by one.",
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"Schema='{schema.Value}'; FromVersion={fromVersion}."));
        }

        if (toVersion != fromVersion + 1)
        {
            return Failure<Unit>(
                ErrorCode.ValidationFailed,
                "Migration step must advance exactly one schema version.",
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"Schema='{schema.Value}'; FromVersion={fromVersion}; ToVersion={toVersion}; ExpectedToVersion={fromVersion + 1}."));
        }

        return Result<Unit>.Success(Unit.Value);
    }

    private static bool TryReadMetadata(
        IMigrationStep step,
        out SchemaId schema,
        out int fromVersion,
        out int toVersion,
        out GsrError error)
    {
        schema = default;
        fromVersion = 0;
        toVersion = 0;
        try
        {
            schema = step.Schema;
            fromVersion = step.FromVersion;
            toVersion = step.ToVersion;
            error = default;
            return true;
        }
        catch (Exception exception)
        {
            error = new GsrError(
                ErrorCode.InternalError,
                "Snapshot migration step metadata access threw an unexpected exception.",
                exception.GetType().Name + ": " + exception.Message);
            return false;
        }
    }

    private static IMigrationStep? FindStep(KeyValuePair<int, IMigrationStep>[] steps, int fromVersion)
    {
        for (int index = 0; index < steps.Length; index++)
        {
            int key = steps[index].Key;
            if (key == fromVersion)
            {
                return steps[index].Value;
            }

            if (key > fromVersion)
            {
                return null;
            }
        }

        return null;
    }

    private static string FormatSchemaVersion(SchemaId schema, int version)
    {
        return string.Create(
            CultureInfo.InvariantCulture,
            $"Schema='{schema.Value}'; Version={version}.");
    }

    private static string FormatNextVersion(int fromVersion)
    {
        return fromVersion == int.MaxValue
            ? "Overflow"
            : (fromVersion + 1).ToString(CultureInfo.InvariantCulture);
    }

    private static string FormatStep(SchemaId schema, int fromVersion, int toVersion)
    {
        return string.Create(
            CultureInfo.InvariantCulture,
            $"Schema='{schema.Value}'; FromVersion={fromVersion}; ToVersion={toVersion}.");
    }

    private static string AppendDetail(string first, string? second)
    {
        return string.IsNullOrWhiteSpace(second) ? first : first + " " + second;
    }

    private static Result<T> Failure<T>(ErrorCode code, string message, string? detail = null)
    {
        return Result<T>.Failure(new GsrError(code, message, detail));
    }

    private sealed class SchemaEntry
    {
        public SortedDictionary<int, IMigrationStep> Steps { get; } = new();

        public int MinFrom { get; private set; }

        public int MaxTo { get; private set; }

        public int? TargetVersion { get; set; }

        public int EffectiveTargetVersion => TargetVersion ?? MaxTo;

        public void Add(int fromVersion, int toVersion, IMigrationStep step)
        {
            bool wasEmpty = Steps.Count == 0;
            Steps.Add(fromVersion, step);
            if (wasEmpty)
            {
                MinFrom = fromVersion;
                MaxTo = toVersion;
                return;
            }

            if (fromVersion < MinFrom)
            {
                MinFrom = fromVersion;
            }

            if (toVersion > MaxTo)
            {
                MaxTo = toVersion;
            }
        }
    }
}
