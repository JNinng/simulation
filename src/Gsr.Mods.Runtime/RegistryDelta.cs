using System.Buffers;
using System.Buffers.Binary;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Results;
using Gsr.Mods.Runtime;

namespace Gsr.Mods.Contracts;

/// <summary>
/// Immutable snapshot of one mod entry in the registry state. Collection properties are defensively copied and
/// equality is content based so registry snapshots cannot be mutated through a reference held by a caller.
/// </summary>
public sealed record ModRegistryEntry(
    string ModId,
    string ContentHash,
    ModRuntimeState State,
    IReadOnlyList<string> DependencyOrder,
    IReadOnlyList<CapabilityGrant> Grants)
{
    private readonly IReadOnlyList<string>? _dependencyOrder = ModLifecycleCopy.ReadOnlyList(DependencyOrder);

    private readonly IReadOnlyList<CapabilityGrant>? _grants = ModLifecycleCopy.ReadOnlyList(Grants);

    public IReadOnlyList<string> DependencyOrder
    {
        get => _dependencyOrder!;
        init => _dependencyOrder = ModLifecycleCopy.ReadOnlyList(value);
    }

    public IReadOnlyList<CapabilityGrant> Grants
    {
        get => _grants!;
        init => _grants = ModLifecycleCopy.ReadOnlyList(value);
    }

    public bool Equals(ModRegistryEntry? other)
    {
        return other is not null &&
            string.Equals(ModId, other.ModId, StringComparison.Ordinal) &&
            string.Equals(ContentHash, other.ContentHash, StringComparison.Ordinal) &&
            State == other.State &&
            ModLifecycleCopy.ListEquals(_dependencyOrder, other._dependencyOrder) &&
            ModLifecycleCopy.ListEquals(_grants, other._grants);
    }

    public override int GetHashCode()
    {
        HashCode hash = new();
        hash.Add(ModId, StringComparer.Ordinal);
        hash.Add(ContentHash, StringComparer.Ordinal);
        hash.Add(State);
        hash.Add(ModLifecycleCopy.ListHashCode(_dependencyOrder));
        hash.Add(ModLifecycleCopy.ListHashCode(_grants));
        return hash.ToHashCode();
    }
}

/// <summary>Association between a registered definition reference and its owning mod identifier.</summary>
public sealed record ModDefinitionEntry(DefinitionRef Reference, string OwnerModId);

/// <summary>
/// Immutable active registry state: a monotonically versioned definition epoch, one entry per known mod id sorted
/// ordinal by mod id, and registered definitions sorted deterministically by reference and owner. Instances are
/// exchanged atomically by <see cref="ModRegistry"/> and are safe to retain as old-epoch views.
/// </summary>
public sealed class ModRegistryState
{
    private readonly Dictionary<string, ModRegistryEntry> _entriesById;
    private readonly Dictionary<DefinitionRef, ModDefinitionEntry> _definitionsByReference;

    internal ModRegistryState(
        long definitionEpoch,
        IReadOnlyList<ModRegistryEntry> entries,
        IReadOnlyList<ModDefinitionEntry> definitions)
    {
        DefinitionEpoch = definitionEpoch;
        Entries = entries;
        Definitions = definitions;
        _entriesById = new Dictionary<string, ModRegistryEntry>(entries.Count, StringComparer.Ordinal);
        for (int index = 0; index < entries.Count; index++)
        {
            ModRegistryEntry entry = entries[index];
            _entriesById.Add(entry.ModId, entry);
        }

        _definitionsByReference = new Dictionary<DefinitionRef, ModDefinitionEntry>(definitions.Count);
        for (int index = 0; index < definitions.Count; index++)
        {
            ModDefinitionEntry definition = definitions[index];
            _definitionsByReference.Add(definition.Reference, definition);
        }
    }

    public static ModRegistryState Empty { get; } = new(
        0,
        Array.AsReadOnly(Array.Empty<ModRegistryEntry>()),
        Array.AsReadOnly(Array.Empty<ModDefinitionEntry>()));

    public long DefinitionEpoch { get; }

    public IReadOnlyList<ModRegistryEntry> Entries { get; }

    public IReadOnlyList<ModDefinitionEntry> Definitions { get; }

    public Result<ModRegistryEntry> FindEntry(string modId)
    {
        if (string.IsNullOrWhiteSpace(modId))
        {
            return Result<ModRegistryEntry>.Failure(new GsrError(
                ErrorCode.InvalidArgument,
                "Mod identifier is empty."));
        }

        if (_entriesById.TryGetValue(modId, out ModRegistryEntry? entry))
        {
            return Result<ModRegistryEntry>.Success(entry);
        }

        return Result<ModRegistryEntry>.Failure(new GsrError(
            ErrorCode.NotFound,
            "Mod is not registered.",
            FormattableString.Invariant($"ModId: '{modId}'.")));
    }

    internal bool TryFindEntry(string modId, out ModRegistryEntry? entry)
        => _entriesById.TryGetValue(modId, out entry);

    internal bool TryFindDefinition(DefinitionRef reference, out ModDefinitionEntry? definition)
        => _definitionsByReference.TryGetValue(reference, out definition);

    public bool Equals(ModRegistryState? other)
    {
        return other is not null &&
            DefinitionEpoch == other.DefinitionEpoch &&
            ModLifecycleCopy.ListEquals(Entries, other.Entries) &&
            ModLifecycleCopy.ListEquals(Definitions, other.Definitions);
    }

    public override bool Equals(object? obj) => obj is ModRegistryState other && Equals(other);

    public override int GetHashCode()
    {
        HashCode hash = new();
        hash.Add(DefinitionEpoch);
        hash.Add(ModLifecycleCopy.ListHashCode(Entries));
        hash.Add(ModLifecycleCopy.ListHashCode(Definitions));
        return hash.ToHashCode();
    }
}

/// <summary>
/// Immutable validated changeset for the mod registry. Operations are sorted canonically and carry a deterministic
/// content hash. <see cref="ApplyTo"/> validates every invariant against the supplied state and returns a new
/// immutable state; it never partially mutates the input state. A delta that changes definitions or the active mod
/// set increments <see cref="DefinitionEpoch"/> by exactly one, otherwise the epoch is unchanged.
/// </summary>
public sealed class RegistryDelta
{
    internal RegistryDelta(
        long baseDefinitionEpoch,
        long targetDefinitionEpoch,
        bool changesDefinitionsOrActiveMods,
        IReadOnlyList<ModRegistryEntry> modUpserts,
        IReadOnlyList<string> modRemovals,
        IReadOnlyList<ModDefinitionEntry> definitionAdditions,
        IReadOnlyList<DefinitionRef> definitionRemovals,
        string deltaHash)
    {
        BaseDefinitionEpoch = baseDefinitionEpoch;
        TargetDefinitionEpoch = targetDefinitionEpoch;
        ChangesDefinitionsOrActiveMods = changesDefinitionsOrActiveMods;
        ModUpserts = modUpserts;
        ModRemovals = modRemovals;
        DefinitionAdditions = definitionAdditions;
        DefinitionRemovals = definitionRemovals;
        DeltaHash = deltaHash;
    }

    public long BaseDefinitionEpoch { get; }

    public long TargetDefinitionEpoch { get; }

    public long DefinitionEpochIncrement => TargetDefinitionEpoch - BaseDefinitionEpoch;

    public bool ChangesDefinitionsOrActiveMods { get; }

    public IReadOnlyList<ModRegistryEntry> ModUpserts { get; }

    public IReadOnlyList<string> ModRemovals { get; }

    public IReadOnlyList<ModDefinitionEntry> DefinitionAdditions { get; }

    public IReadOnlyList<DefinitionRef> DefinitionRemovals { get; }

    public string DeltaHash { get; }

    public Result<ModRegistryState> ApplyTo(ModRegistryState current)
        => ModRegistryDeltaEngine.Apply(this, current);

    public bool Equals(RegistryDelta? other)
    {
        return other is not null &&
            string.Equals(DeltaHash, other.DeltaHash, StringComparison.Ordinal) &&
            BaseDefinitionEpoch == other.BaseDefinitionEpoch &&
            TargetDefinitionEpoch == other.TargetDefinitionEpoch &&
            ChangesDefinitionsOrActiveMods == other.ChangesDefinitionsOrActiveMods;
    }

    public override bool Equals(object? obj) => obj is RegistryDelta other && Equals(other);

    public override int GetHashCode() => StringComparer.Ordinal.GetHashCode(DeltaHash);
}

/// <summary>
/// Accumulates strongly typed registry mutations and builds a validated <see cref="RegistryDelta"/> against an
/// explicit immutable state snapshot. Building validates duplicate ids, state transitions, dependency references,
/// dependency order topology, definition ownership, and epoch rules.
/// </summary>
public sealed class RegistryDeltaBuilder
{
    private readonly List<ModRegistryEntry> _modUpserts = new();
    private readonly List<string> _modRemovals = new();
    private readonly List<ModDefinitionEntry> _definitionAdditions = new();
    private readonly List<DefinitionRef> _definitionRemovals = new();

    public RegistryDeltaBuilder UpsertMod(ModRegistryEntry entry)
    {
        _modUpserts.Add(entry);
        return this;
    }

    public RegistryDeltaBuilder RemoveMod(string modId)
    {
        _modRemovals.Add(modId);
        return this;
    }

    public RegistryDeltaBuilder AddDefinition(ModDefinitionEntry definition)
    {
        _definitionAdditions.Add(definition);
        return this;
    }

    public RegistryDeltaBuilder RemoveDefinition(DefinitionRef reference)
    {
        _definitionRemovals.Add(reference);
        return this;
    }

    public Result<RegistryDelta> Build(ModRegistryState current)
    {
        if (current is null)
        {
            return Result<RegistryDelta>.Failure(new GsrError(
                ErrorCode.InvalidArgument,
                "Registry state is null."));
        }

        return ModRegistryDeltaEngine.Build(
            current,
            _modUpserts,
            _modRemovals,
            _definitionAdditions,
            _definitionRemovals,
            out _);
    }
}

internal static class ModRegistryDeltaEngine
{
    public static Result<RegistryDelta> Build(
        ModRegistryState current,
        IReadOnlyList<ModRegistryEntry> modUpsertsInput,
        IReadOnlyList<string> modRemovalsInput,
        IReadOnlyList<ModDefinitionEntry> definitionAdditionsInput,
        IReadOnlyList<DefinitionRef> definitionRemovalsInput,
        out ModRegistryState state)
    {
        state = null!;
        Result<BuildOutcome> outcome = BuildCore(
            current,
            modUpsertsInput,
            modRemovalsInput,
            definitionAdditionsInput,
            definitionRemovalsInput);
        if (!outcome.IsSuccess)
        {
            return Result<RegistryDelta>.Failure(outcome.Error);
        }

        state = outcome.Value.State;
        return Result<RegistryDelta>.Success(outcome.Value.Delta);
    }

    public static Result<ModRegistryState> Apply(RegistryDelta delta, ModRegistryState current)
    {
        if (delta is null)
        {
            return Result<ModRegistryState>.Failure(new GsrError(
                ErrorCode.InvalidArgument,
                "Registry delta is null."));
        }

        if (current is null)
        {
            return Result<ModRegistryState>.Failure(new GsrError(
                ErrorCode.InvalidArgument,
                "Registry state is null."));
        }

        if (current.DefinitionEpoch != delta.BaseDefinitionEpoch)
        {
            return Result<ModRegistryState>.Failure(new GsrError(
                ErrorCode.ConcurrencyConflict,
                "Registry delta base definition epoch does not match the current state.",
                FormattableString.Invariant(
                    $"BaseEpoch: {delta.BaseDefinitionEpoch}; CurrentEpoch: {current.DefinitionEpoch}.")));
        }

        Result<BuildOutcome> rebuilt = BuildCore(
            current,
            delta.ModUpserts,
            delta.ModRemovals,
            delta.DefinitionAdditions,
            delta.DefinitionRemovals);
        if (!rebuilt.IsSuccess)
        {
            return Result<ModRegistryState>.Failure(rebuilt.Error);
        }

        if (rebuilt.Value.Delta.TargetDefinitionEpoch != delta.TargetDefinitionEpoch)
        {
            return Result<ModRegistryState>.Failure(new GsrError(
                ErrorCode.ConcurrencyConflict,
                "Registry state changed since the delta was built.",
                FormattableString.Invariant(
                    $"ExpectedEpoch: {delta.TargetDefinitionEpoch}; ComputedEpoch: {rebuilt.Value.Delta.TargetDefinitionEpoch}.")));
        }

        return Result<ModRegistryState>.Success(rebuilt.Value.State);
    }

    private static Result<BuildOutcome> BuildCore(
        ModRegistryState current,
        IReadOnlyList<ModRegistryEntry> modUpsertsInput,
        IReadOnlyList<string> modRemovalsInput,
        IReadOnlyList<ModDefinitionEntry> definitionAdditionsInput,
        IReadOnlyList<DefinitionRef> definitionRemovalsInput)
    {
        if (current is null)
        {
            return Failure(ErrorCode.InvalidArgument, "Registry state is null.");
        }

        if (modUpsertsInput is null ||
            modRemovalsInput is null ||
            definitionAdditionsInput is null ||
            definitionRemovalsInput is null)
        {
            return Failure(ErrorCode.ValidationFailed, "Registry delta collection input is null.");
        }

        List<ModRegistryEntry> modUpserts = new(modUpsertsInput.Count);
        for (int index = 0; index < modUpsertsInput.Count; index++)
        {
            ModRegistryEntry? entry = modUpsertsInput[index];
            if (entry is null)
            {
                return Failure(ErrorCode.ValidationFailed, "Registry delta contains a null mod upsert.");
            }

            Result<Unit> entryValidation = ValidateEntry(entry);
            if (!entryValidation.IsSuccess)
            {
                return Result<BuildOutcome>.Failure(entryValidation.Error);
            }

            modUpserts.Add(entry);
        }

        modUpserts.Sort(static (left, right) => string.CompareOrdinal(left.ModId, right.ModId));
        for (int index = 1; index < modUpserts.Count; index++)
        {
            if (string.Equals(modUpserts[index - 1].ModId, modUpserts[index].ModId, StringComparison.Ordinal))
            {
                return Failure(
                    ErrorCode.DuplicateIdentity,
                    FormattableString.Invariant(
                        $"Registry delta contains duplicate mod upsert '{modUpserts[index].ModId}'."));
            }
        }

        List<string> modRemovals = new(modRemovalsInput.Count);
        for (int index = 0; index < modRemovalsInput.Count; index++)
        {
            string? modId = modRemovalsInput[index];
            if (!ModLifecycleIdentifiers.IsCanonicalModId(modId))
            {
                return Failure(
                    ErrorCode.ValidationFailed,
                    FormattableString.Invariant(
                        $"Registry delta mod removal identifier '{modId ?? "<null>"}' is not canonical."));
            }

            modRemovals.Add(modId!);
        }

        modRemovals.Sort(StringComparer.Ordinal);
        for (int index = 1; index < modRemovals.Count; index++)
        {
            if (string.Equals(modRemovals[index - 1], modRemovals[index], StringComparison.Ordinal))
            {
                return Failure(
                    ErrorCode.DuplicateIdentity,
                    FormattableString.Invariant(
                        $"Registry delta removes mod '{modRemovals[index]}' more than once."));
            }
        }

        for (int index = 0; index < modUpserts.Count; index++)
        {
            if (modRemovals.Contains(modUpserts[index].ModId, StringComparer.Ordinal))
            {
                return Failure(
                    ErrorCode.ValidationFailed,
                    FormattableString.Invariant(
                        $"Registry delta both upserts and removes mod '{modUpserts[index].ModId}'."));
            }
        }

        List<ModDefinitionEntry> definitionAdditions = new(definitionAdditionsInput.Count);
        for (int index = 0; index < definitionAdditionsInput.Count; index++)
        {
            ModDefinitionEntry? definition = definitionAdditionsInput[index];
            if (definition is null)
            {
                return Failure(ErrorCode.ValidationFailed, "Registry delta contains a null definition addition.");
            }

            Result<Unit> referenceValidation = ValidateDefinitionReference(definition.Reference);
            if (!referenceValidation.IsSuccess)
            {
                return Result<BuildOutcome>.Failure(referenceValidation.Error);
            }

            if (!ModLifecycleIdentifiers.IsCanonicalModId(definition.OwnerModId))
            {
                return Failure(
                    ErrorCode.ValidationFailed,
                    FormattableString.Invariant(
                        $"Registry delta definition owner '{definition.OwnerModId ?? "<null>"}' is not canonical."));
            }

            definitionAdditions.Add(definition);
        }

        definitionAdditions.Sort(static (left, right) => CompareDefinitionEntries(left, right));
        for (int index = 1; index < definitionAdditions.Count; index++)
        {
            if (definitionAdditions[index - 1].Reference.Equals(definitionAdditions[index].Reference))
            {
                return Failure(
                    ErrorCode.DuplicateIdentity,
                    "Registry delta adds the same definition reference more than once.");
            }
        }

        List<DefinitionRef> definitionRemovals = new(definitionRemovalsInput.Count);
        for (int index = 0; index < definitionRemovalsInput.Count; index++)
        {
            Result<Unit> referenceValidation = ValidateDefinitionReference(definitionRemovalsInput[index]);
            if (!referenceValidation.IsSuccess)
            {
                return Result<BuildOutcome>.Failure(referenceValidation.Error);
            }

            definitionRemovals.Add(definitionRemovalsInput[index]);
        }

        definitionRemovals.Sort(CompareDefinitionReference);
        for (int index = 1; index < definitionRemovals.Count; index++)
        {
            if (definitionRemovals[index - 1].Equals(definitionRemovals[index]))
            {
                return Failure(
                    ErrorCode.DuplicateIdentity,
                    "Registry delta removes the same definition reference more than once.");
            }
        }

        for (int index = 0; index < definitionAdditions.Count; index++)
        {
            if (definitionRemovals.Contains(definitionAdditions[index].Reference))
            {
                return Failure(
                    ErrorCode.ValidationFailed,
                    "Registry delta both adds and removes the same definition reference.");
            }
        }

        Dictionary<string, ModRegistryEntry> entries = new(StringComparer.Ordinal);
        for (int index = 0; index < current.Entries.Count; index++)
        {
            ModRegistryEntry entry = current.Entries[index];
            entries.Add(entry.ModId, entry);
        }

        Dictionary<DefinitionRef, ModDefinitionEntry> definitions = new();
        for (int index = 0; index < current.Definitions.Count; index++)
        {
            ModDefinitionEntry definition = current.Definitions[index];
            definitions.Add(definition.Reference, definition);
        }

        for (int index = 0; index < modRemovals.Count; index++)
        {
            string modId = modRemovals[index];
            if (!entries.Remove(modId))
            {
                return Failure(
                    ErrorCode.ValidationFailed,
                    FormattableString.Invariant(
                        $"Registry delta removes unknown mod '{modId}'."));
            }
        }

        for (int index = 0; index < modUpserts.Count; index++)
        {
            ModRegistryEntry next = modUpserts[index];
            if (!entries.TryGetValue(next.ModId, out ModRegistryEntry? existing))
            {
                if (next.State is not (ModRuntimeState.Discovered or ModRuntimeState.Validated or ModRuntimeState.Registered))
                {
                    return Failure(
                        ErrorCode.InvalidState,
                        FormattableString.Invariant(
                            $"New mod entry '{next.ModId}' cannot start in state {next.State}."));
                }

                entries.Add(next.ModId, next);
                continue;
            }

            if (existing.Equals(next))
            {
                continue;
            }

            if (existing.State == next.State)
            {
                return Failure(
                    ErrorCode.ValidationFailed,
                    FormattableString.Invariant(
                        $"Mod '{next.ModId}' metadata changed without a state transition."));
            }

            Result<ModRuntimeState> transition = ModRuntimeStateMachine.Transition(existing.State, next.State);
            if (!transition.IsSuccess)
            {
                return Result<BuildOutcome>.Failure(transition.Error);
            }

            Result<Unit> metadataValidation = ValidateTransitionMetadata(existing, next);
            if (!metadataValidation.IsSuccess)
            {
                return Result<BuildOutcome>.Failure(metadataValidation.Error);
            }

            entries[next.ModId] = next;
        }

        for (int index = 0; index < definitionRemovals.Count; index++)
        {
            DefinitionRef reference = definitionRemovals[index];
            if (!definitions.Remove(reference))
            {
                return Failure(
                    ErrorCode.ValidationFailed,
                    "Registry delta removes a definition reference that is not registered.");
            }
        }

        for (int index = 0; index < definitionAdditions.Count; index++)
        {
            ModDefinitionEntry addition = definitionAdditions[index];
            if (!entries.TryGetValue(addition.OwnerModId, out _))
            {
                return Failure(
                    ErrorCode.ValidationFailed,
                    FormattableString.Invariant(
                        $"Definition owner mod '{addition.OwnerModId}' is not present in the resulting registry state."));
            }

            if (definitions.ContainsKey(addition.Reference))
            {
                return Failure(
                    ErrorCode.ValidationFailed,
                    "Registry delta adds a definition reference that is already registered.");
            }

            definitions.Add(addition.Reference, addition);
        }

        List<ModRegistryEntry> resultingEntries = new(entries.Values);
        resultingEntries.Sort(static (left, right) => string.CompareOrdinal(left.ModId, right.ModId));

        List<ModDefinitionEntry> resultingDefinitions = new(definitions.Values);
        resultingDefinitions.Sort(static (left, right) => CompareDefinitionEntries(left, right));

        Result<Unit> dependencyValidation = ValidateDependencies(resultingEntries, entries);
        if (!dependencyValidation.IsSuccess)
        {
            return Result<BuildOutcome>.Failure(dependencyValidation.Error);
        }

        Result<Unit> definitionValidation = ValidateDefinitions(resultingEntries, entries, resultingDefinitions);
        if (!definitionValidation.IsSuccess)
        {
            return Result<BuildOutcome>.Failure(definitionValidation.Error);
        }

        bool activeChanged = !ActiveModIds(current.Entries).SequenceEqual(
            ActiveModIds(resultingEntries),
            StringComparer.Ordinal);
        bool changes = activeChanged || definitionAdditions.Count > 0 || definitionRemovals.Count > 0;
        long targetEpoch = current.DefinitionEpoch;
        if (changes)
        {
            if (current.DefinitionEpoch == long.MaxValue)
            {
                return Failure(ErrorCode.ValidationFailed, "Definition epoch cannot be incremented beyond Int64.MaxValue.");
            }

            targetEpoch++;
        }

        string deltaHash = ComputeDeltaHash(
            current.DefinitionEpoch,
            targetEpoch,
            changes,
            modUpserts,
            modRemovals,
            definitionAdditions,
            definitionRemovals);
        ModRegistryState state = new(
            targetEpoch,
            Array.AsReadOnly(resultingEntries.ToArray()),
            Array.AsReadOnly(resultingDefinitions.ToArray()));
        RegistryDelta delta = new(
            current.DefinitionEpoch,
            targetEpoch,
            changes,
            Array.AsReadOnly(modUpserts.ToArray()),
            Array.AsReadOnly(modRemovals.ToArray()),
            Array.AsReadOnly(definitionAdditions.ToArray()),
            Array.AsReadOnly(definitionRemovals.ToArray()),
            deltaHash);
        return Result<BuildOutcome>.Success(new BuildOutcome(delta, state));
    }

    private static Result<Unit> ValidateTransitionMetadata(ModRegistryEntry existing, ModRegistryEntry next)
    {
        if (existing.State is ModRuntimeState.Discovered or ModRuntimeState.Validated &&
            next.State == ModRuntimeState.Registered)
        {
            if (!string.Equals(existing.ContentHash, next.ContentHash, StringComparison.Ordinal))
            {
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.ValidationFailed,
                    "Mod registration content hash does not match the validated registry entry.",
                    FormattableString.Invariant(
                        $"ModId: '{next.ModId}'; ExistingHash: '{existing.ContentHash}'; RequestedHash: '{next.ContentHash}'.")));
            }

            return Result<Unit>.Success(Unit.Value);
        }

        if (!string.Equals(existing.ContentHash, next.ContentHash, StringComparison.Ordinal) ||
            !ModLifecycleCopy.ListEquals(existing.DependencyOrder, next.DependencyOrder) ||
            !ModLifecycleCopy.ListEquals(existing.Grants, next.Grants))
        {
            return Result<Unit>.Failure(new GsrError(
                ErrorCode.ValidationFailed,
                "Mod entry metadata is immutable across state transitions.",
                FormattableString.Invariant(
                    $"ModId: '{next.ModId}'; From: {existing.State}; To: {next.State}.")));
        }

        return Result<Unit>.Success(Unit.Value);
    }

    private static Result<Unit> ValidateDependencies(
        IReadOnlyList<ModRegistryEntry> entries,
        IReadOnlyDictionary<string, ModRegistryEntry> entriesById)
    {
        for (int entryIndex = 0; entryIndex < entries.Count; entryIndex++)
        {
            ModRegistryEntry entry = entries[entryIndex];
            IReadOnlyList<string> order = entry.DependencyOrder;
            for (int index = 0; index < order.Count; index++)
            {
                string dependencyId = order[index];
                if (!entriesById.TryGetValue(dependencyId, out ModRegistryEntry? dependency))
                {
                    return Result<Unit>.Failure(new GsrError(
                        ErrorCode.ValidationFailed,
                        "Mod dependency referenced by the registry state does not exist.",
                        FormattableString.Invariant(
                            $"ModId: '{entry.ModId}'; MissingDependency: '{dependencyId}'.")));
                }

                if (entry.State == ModRuntimeState.Active)
                {
                    if (dependency.State != ModRuntimeState.Active)
                    {
                        return Result<Unit>.Failure(new GsrError(
                            ErrorCode.InvalidState,
                            "Active mod dependency is not active.",
                            FormattableString.Invariant(
                                $"ModId: '{entry.ModId}'; Dependency: '{dependencyId}'; DependencyState: {dependency.State}.")));
                    }
                }
                else if (entry.State == ModRuntimeState.Unloaded)
                {
                    // Unloaded entries keep their declared dependency references for auditability only.
                }
                else if (dependency.State is not (ModRuntimeState.Active or ModRuntimeState.Registered))
                {
                    return Result<Unit>.Failure(new GsrError(
                        ErrorCode.InvalidState,
                        "Live mod dependency is not active or registered.",
                        FormattableString.Invariant(
                            $"ModId: '{entry.ModId}'; State: {entry.State}; Dependency: '{dependencyId}'; DependencyState: {dependency.State}.")));
                }

                IReadOnlyList<string> transitive = dependency.DependencyOrder;
                for (int transitiveIndex = 0; transitiveIndex < transitive.Count; transitiveIndex++)
                {
                    string transitiveId = transitive[transitiveIndex];
                    int position = IndexOf(order, transitiveId);
                    if (position < 0 || position >= index)
                    {
                        return Result<Unit>.Failure(new GsrError(
                            ErrorCode.ValidationFailed,
                            "Mod dependency order is not a topological ordering of dependencies.",
                            FormattableString.Invariant(
                                $"ModId: '{entry.ModId}'; Dependency: '{dependencyId}'; TransitiveDependency: '{transitiveId}'; DependencyPosition: {index}.")));
                    }
                }
            }
        }

        return Result<Unit>.Success(Unit.Value);
    }

    private static Result<Unit> ValidateDefinitions(
        IReadOnlyList<ModRegistryEntry> entries,
        IReadOnlyDictionary<string, ModRegistryEntry> entriesById,
        IReadOnlyList<ModDefinitionEntry> definitions)
    {
        HashSet<string> unloadedMods = new(
            entries.Where(static entry => entry.State == ModRuntimeState.Unloaded).Select(static entry => entry.ModId),
            StringComparer.Ordinal);
        for (int index = 0; index < definitions.Count; index++)
        {
            ModDefinitionEntry definition = definitions[index];
            if (!entriesById.TryGetValue(definition.OwnerModId, out ModRegistryEntry? owner))
            {
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.ValidationFailed,
                    "Definition owner mod is not present in the registry state.",
                    FormattableString.Invariant($"OwnerModId: '{definition.OwnerModId}'.")));
            }

            if (owner.State is ModRuntimeState.Discovered
                or ModRuntimeState.Validated
                or ModRuntimeState.Unloaded)
            {
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.InvalidState,
                    "Definition owner mod state cannot own active definitions.",
                    FormattableString.Invariant(
                        $"OwnerModId: '{definition.OwnerModId}'; State: {owner.State}.")));
            }

            if (unloadedMods.Contains(definition.OwnerModId))
            {
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.InvalidState,
                    "Unloaded mod must not retain owned definitions."));
            }
        }

        for (int index = 0; index < entries.Count; index++)
        {
            ModRegistryEntry entry = entries[index];
            if (entry.State != ModRuntimeState.Unloaded)
            {
                continue;
            }

            for (int definitionIndex = 0; definitionIndex < definitions.Count; definitionIndex++)
            {
                if (string.Equals(
                    definitions[definitionIndex].OwnerModId,
                    entry.ModId,
                    StringComparison.Ordinal))
                {
                    return Result<Unit>.Failure(new GsrError(
                        ErrorCode.InvalidState,
                        "Unloaded mod must not retain owned definitions.",
                        FormattableString.Invariant($"ModId: '{entry.ModId}'.")));
                }
            }
        }

        return Result<Unit>.Success(Unit.Value);
    }

    private static Result<Unit> ValidateEntry(ModRegistryEntry entry)
    {
        if (!ModLifecycleIdentifiers.IsCanonicalModId(entry.ModId))
        {
            return Result<Unit>.Failure(new GsrError(
                ErrorCode.ValidationFailed,
                FormattableString.Invariant(
                    $"Mod entry identifier '{entry.ModId ?? "<null>"}' is not canonical.")));
        }

        if (!ModContentHash.TryNormalize(entry.ContentHash, out string normalizedHash) ||
            !string.Equals(normalizedHash, entry.ContentHash, StringComparison.Ordinal))
        {
            return Result<Unit>.Failure(new GsrError(
                ErrorCode.ValidationFailed,
                FormattableString.Invariant(
                    $"Mod entry content hash '{entry.ContentHash ?? "<null>"}' is not canonical.")));
        }

        if (!ModRuntimeStateMachine.IsDefined(entry.State))
        {
            return Result<Unit>.Failure(new GsrError(
                ErrorCode.ValidationFailed,
                FormattableString.Invariant(
                    $"Mod entry '{entry.ModId}' has undefined state value {(byte)entry.State}.")));
        }

        if (entry.DependencyOrder is null)
        {
            return Result<Unit>.Failure(new GsrError(
                ErrorCode.ValidationFailed,
                FormattableString.Invariant($"Mod entry '{entry.ModId}' dependency order is null.")));
        }

        HashSet<string> dependencies = new(StringComparer.Ordinal);
        for (int index = 0; index < entry.DependencyOrder.Count; index++)
        {
            string? dependencyId = entry.DependencyOrder[index];
            if (!ModLifecycleIdentifiers.IsCanonicalModId(dependencyId))
            {
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.ValidationFailed,
                    FormattableString.Invariant(
                        $"Mod '{entry.ModId}' dependency at index {index} '{dependencyId ?? "<null>"}' is not canonical.")));
            }

            if (string.Equals(dependencyId, entry.ModId, StringComparison.Ordinal))
            {
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.ValidationFailed,
                    FormattableString.Invariant($"Mod '{entry.ModId}' depends on itself.")));
            }

            if (!dependencies.Add(dependencyId!))
            {
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.ValidationFailed,
                    FormattableString.Invariant($"Mod '{entry.ModId}' dependency '{dependencyId}' is duplicated.")));
            }
        }

        if (entry.Grants is null)
        {
            return Result<Unit>.Failure(new GsrError(
                ErrorCode.ValidationFailed,
                FormattableString.Invariant($"Mod entry '{entry.ModId}' capability grants are null.")));
        }

        HashSet<string> capabilities = new(StringComparer.Ordinal);
        for (int index = 0; index < entry.Grants.Count; index++)
        {
            CapabilityGrant? grant = entry.Grants[index];
            if (grant is null)
            {
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.ValidationFailed,
                    FormattableString.Invariant($"Mod '{entry.ModId}' has a null capability grant at index {index}.")));
            }

            if (!ModLifecycleIdentifiers.IsCanonicalCapability(grant.CapabilityId))
            {
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.ValidationFailed,
                    FormattableString.Invariant(
                        $"Mod '{entry.ModId}' capability grant '{grant.CapabilityId ?? "<null>"}' is not canonical.")));
            }

            if (string.IsNullOrWhiteSpace(grant.GrantedBy))
            {
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.ValidationFailed,
                    FormattableString.Invariant(
                        $"Mod '{entry.ModId}' capability grant '{grant.CapabilityId}' has an empty authority.")));
            }

            if (!capabilities.Add(grant.CapabilityId))
            {
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.ValidationFailed,
                    FormattableString.Invariant(
                        $"Mod '{entry.ModId}' capability grant '{grant.CapabilityId}' is duplicated.")));
            }
        }

        return Result<Unit>.Success(Unit.Value);
    }

    private static Result<Unit> ValidateDefinitionReference(DefinitionRef reference)
    {
        if (string.IsNullOrWhiteSpace(reference.Id.Namespace) || string.IsNullOrWhiteSpace(reference.Id.Name))
        {
            return Result<Unit>.Failure(new GsrError(
                ErrorCode.ValidationFailed,
                "Definition reference identifier is incomplete."));
        }

        if (!reference.Version.IsValid)
        {
            return Result<Unit>.Failure(new GsrError(
                ErrorCode.ValidationFailed,
                "Definition reference version is invalid."));
        }

        if (string.IsNullOrWhiteSpace(reference.ContentHash))
        {
            return Result<Unit>.Failure(new GsrError(
                ErrorCode.ValidationFailed,
                "Definition reference content hash is empty."));
        }

        return Result<Unit>.Success(Unit.Value);
    }

    private static List<string> ActiveModIds(IReadOnlyList<ModRegistryEntry> entries)
    {
        List<string> active = new();
        for (int index = 0; index < entries.Count; index++)
        {
            if (entries[index].State == ModRuntimeState.Active)
            {
                active.Add(entries[index].ModId);
            }
        }

        active.Sort(StringComparer.Ordinal);
        return active;
    }

    private static int IndexOf(IReadOnlyList<string> values, string target)
    {
        for (int index = 0; index < values.Count; index++)
        {
            if (string.Equals(values[index], target, StringComparison.Ordinal))
            {
                return index;
            }
        }

        return -1;
    }

    private static int CompareDefinitionReference(DefinitionRef left, DefinitionRef right)
    {
        int comparison = string.CompareOrdinal(left.Id.Namespace, right.Id.Namespace);
        if (comparison != 0)
        {
            return comparison;
        }

        comparison = string.CompareOrdinal(left.Id.Name, right.Id.Name);
        if (comparison != 0)
        {
            return comparison;
        }

        comparison = left.Version.CompareTo(right.Version);
        return comparison != 0 ? comparison : string.CompareOrdinal(left.ContentHash, right.ContentHash);
    }

    private static int CompareDefinitionEntries(ModDefinitionEntry left, ModDefinitionEntry right)
    {
        int comparison = CompareDefinitionReference(left.Reference, right.Reference);
        return comparison != 0
            ? comparison
            : string.CompareOrdinal(left.OwnerModId, right.OwnerModId);
    }

    private static string ComputeDeltaHash(
        long baseEpoch,
        long targetEpoch,
        bool changes,
        IReadOnlyList<ModRegistryEntry> modUpserts,
        IReadOnlyList<string> modRemovals,
        IReadOnlyList<ModDefinitionEntry> definitionAdditions,
        IReadOnlyList<DefinitionRef> definitionRemovals)
    {
        ModLifecycleCanonicalWriter writer = new();
        writer.WriteString("GSR-MOD-REGISTRY-DELTA");
        writer.WriteInt32(1);
        writer.WriteInt64(baseEpoch);
        writer.WriteInt64(targetEpoch);
        writer.WriteBoolean(changes);

        writer.WriteInt32(modUpserts.Count);
        for (int index = 0; index < modUpserts.Count; index++)
        {
            ModRegistryEntry entry = modUpserts[index];
            writer.WriteString(entry.ModId);
            writer.WriteString(entry.ContentHash);
            writer.WriteByte((byte)entry.State);
            writer.WriteInt32(entry.DependencyOrder.Count);
            for (int dependencyIndex = 0; dependencyIndex < entry.DependencyOrder.Count; dependencyIndex++)
            {
                writer.WriteString(entry.DependencyOrder[dependencyIndex]);
            }

            writer.WriteInt32(entry.Grants.Count);
            for (int grantIndex = 0; grantIndex < entry.Grants.Count; grantIndex++)
            {
                CapabilityGrant grant = entry.Grants[grantIndex];
                writer.WriteString(grant.CapabilityId);
                writer.WriteBoolean(grant.Granted);
                writer.WriteString(grant.GrantedBy);
            }
        }

        writer.WriteInt32(modRemovals.Count);
        for (int index = 0; index < modRemovals.Count; index++)
        {
            writer.WriteString(modRemovals[index]);
        }

        writer.WriteInt32(definitionAdditions.Count);
        for (int index = 0; index < definitionAdditions.Count; index++)
        {
            ModDefinitionEntry definition = definitionAdditions[index];
            WriteDefinitionReference(writer, definition.Reference);
            writer.WriteString(definition.OwnerModId);
        }

        writer.WriteInt32(definitionRemovals.Count);
        for (int index = 0; index < definitionRemovals.Count; index++)
        {
            WriteDefinitionReference(writer, definitionRemovals[index]);
        }

        byte[] digest = SHA256.HashData(writer.ToArray());
        return "sha256:" + Convert.ToHexString(digest).ToLowerInvariant();
    }

    private static void WriteDefinitionReference(ModLifecycleCanonicalWriter writer, DefinitionRef reference)
    {
        writer.WriteString(reference.Id.Namespace);
        writer.WriteString(reference.Id.Name);
        writer.WriteInt32(reference.Version.Major);
        writer.WriteInt32(reference.Version.Minor);
        writer.WriteInt32(reference.Version.Patch);
        writer.WriteString(reference.ContentHash);
    }

    private static Result<BuildOutcome> Failure(ErrorCode code, string message)
        => Result<BuildOutcome>.Failure(new GsrError(code, message));

    private sealed record BuildOutcome(RegistryDelta Delta, ModRegistryState State);
}

internal static class ModLifecycleCopy
{
    public static IReadOnlyList<T> ReadOnlyList<T>(IReadOnlyList<T>? source)
    {
        if (source is null)
        {
            return null!;
        }

        T[] copy = new T[source.Count];
        for (int index = 0; index < source.Count; index++)
        {
            copy[index] = source[index];
        }

        return Array.AsReadOnly(copy);
    }

    public static IReadOnlyList<T> SortedDistinct<T>(IReadOnlyList<T>? source, IComparer<T> comparer)
    {
        if (source is null || source.Count == 0)
        {
            return Array.AsReadOnly(Array.Empty<T>());
        }

        List<T> items = new(source.Count);
        for (int index = 0; index < source.Count; index++)
        {
            T item = source[index];
            if (item is not null)
            {
                items.Add(item);
            }
        }

        items.Sort(comparer);
        List<T> unique = new(items.Count);
        for (int index = 0; index < items.Count; index++)
        {
            if (unique.Count == 0 || comparer.Compare(unique[^1], items[index]) != 0)
            {
                unique.Add(items[index]);
            }
        }

        return Array.AsReadOnly(unique.ToArray());
    }

    public static bool ListEquals<T>(IReadOnlyList<T>? left, IReadOnlyList<T>? right)
    {
        if (ReferenceEquals(left, right))
        {
            return true;
        }

        if (left is null || right is null || left.Count != right.Count)
        {
            return false;
        }

        EqualityComparer<T> comparer = EqualityComparer<T>.Default;
        for (int index = 0; index < left.Count; index++)
        {
            if (!comparer.Equals(left[index], right[index]))
            {
                return false;
            }
        }

        return true;
    }

    public static int ListHashCode<T>(IReadOnlyList<T>? list)
    {
        if (list is null)
        {
            return 0;
        }

        HashCode hash = new();
        for (int index = 0; index < list.Count; index++)
        {
            hash.Add(list[index]);
        }

        return hash.ToHashCode();
    }
}

internal static class ModLifecycleIdentifiers
{
    public static bool IsCanonicalModId(string? value) => IsCanonicalNamespacedName(value, 128);

    public static bool IsCanonicalCapability(string? value) => IsCanonicalNamespacedName(value, 128);

    private static bool IsCanonicalNamespacedName(string? value, int maxLength)
    {
        if (string.IsNullOrEmpty(value) ||
            value.Length > maxLength ||
            !string.Equals(value, value.Trim(), StringComparison.Ordinal))
        {
            return false;
        }

        string[] segments = value.Split('.');
        for (int index = 0; index < segments.Length; index++)
        {
            string segment = segments[index];
            if (segment.Length == 0 || segment.Length > 64)
            {
                return false;
            }

            if (!IsLowerAsciiAlphanumeric(segment[0]) || !IsLowerAsciiAlphanumeric(segment[^1]))
            {
                return false;
            }

            for (int characterIndex = 1; characterIndex < segment.Length - 1; characterIndex++)
            {
                char character = segment[characterIndex];
                bool allowed = IsLowerAsciiAlphanumeric(character) || character is '-' or '_';
                if (!allowed)
                {
                    return false;
                }
            }
        }

        return true;
    }

    private static bool IsLowerAsciiAlphanumeric(char character)
        => character is >= 'a' and <= 'z' or >= '0' and <= '9';
}

internal sealed class ModLifecycleCanonicalWriter
{
    private readonly ArrayBufferWriter<byte> _buffer = new();

    public void WriteByte(byte value)
    {
        Span<byte> destination = _buffer.GetSpan(1);
        destination[0] = value;
        _buffer.Advance(1);
    }

    public void WriteBoolean(bool value) => WriteByte(value ? (byte)1 : (byte)0);

    public void WriteInt32(int value)
    {
        Span<byte> destination = _buffer.GetSpan(sizeof(int));
        BinaryPrimitives.WriteInt32LittleEndian(destination, value);
        _buffer.Advance(sizeof(int));
    }

    public void WriteInt64(long value)
    {
        Span<byte> destination = _buffer.GetSpan(sizeof(long));
        BinaryPrimitives.WriteInt64LittleEndian(destination, value);
        _buffer.Advance(sizeof(long));
    }

    public void WriteString(string? value)
    {
        if (value is null)
        {
            WriteByte(0);
            return;
        }

        WriteByte(1);
        byte[] bytes = Encoding.UTF8.GetBytes(value);
        WriteInt32(bytes.Length);
        WriteBytes(bytes);
    }

    public void WriteBytes(ReadOnlySpan<byte> bytes)
    {
        WriteInt32(bytes.Length);
        if (bytes.Length == 0)
        {
            return;
        }

        Span<byte> destination = _buffer.GetSpan(bytes.Length);
        bytes.CopyTo(destination);
        _buffer.Advance(bytes.Length);
    }

    public byte[] ToArray() => _buffer.WrittenSpan.ToArray();
}
