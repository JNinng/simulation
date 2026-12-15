using Gsr.Abstractions.Definitions;
using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Lifecycle;
using Gsr.Abstractions.Results;
using Gsr.Abstractions.Serialization;
using Gsr.Mods.Contracts;
using Gsr.Mods.Runtime;
using Gsr.Mods.UnitTests.Manifest;
using Gsr.Rules.Abstractions;
using Gsr.Rules.Runtime.Lifecycle;

namespace Gsr.Mods.UnitTests.Lifecycle;

internal static class LifecycleTestSupport
{
    public static ModSemanticVersion HostApiVersion => ModTestFixtures.HostApiVersion;

    public static ModHostCapabilityPolicy EmptyPolicy() => ModTestFixtures.EmptyPolicy();

    public static ModHostCapabilityPolicy CreatePolicy(
        IEnumerable<string>? known = null,
        IEnumerable<CapabilityGrant>? grants = null,
        string hostAuthorityId = "host")
        => ModTestFixtures.CreatePolicy(known, grants, hostAuthorityId);

    public static ModPackage CreatePackage(
        string modId = "mod.a",
        string version = "1.0.0",
        string apiRange = ">=1.0.0 <2.0.0",
        ModTrustLevel trustLevel = ModTrustLevel.L1Rules,
        IReadOnlyList<ModDependency>? dependencies = null,
        IReadOnlyList<string>? requestedCapabilities = null,
        int definitionCount = 1,
        IReadOnlyList<string>? relativeFilePaths = null)
    {
        SchemaId schema = new(modId + ".schema");
        ModManifest manifest = ModTestFixtures.CreateManifest(
            modId: modId,
            version: version,
            apiRange: apiRange,
            trustLevel: trustLevel,
            dependencies: dependencies,
            requestedCapabilities: requestedCapabilities,
            ownedSchemas: new[] { schema });
        List<ModContentRecord> contents = new(definitionCount);
        List<string> paths = new(definitionCount);
        for (int index = 0; index < definitionCount; index++)
        {
            string suffix = definitionCount == 1
                ? "item"
                : "item" + index.ToString(System.Globalization.CultureInfo.InvariantCulture);
            contents.Add(new ModContentRecord(
                ModContentKind.Definition,
                modId + ".definition." + suffix,
                schema,
                1,
                new byte[] { 1, 2, (byte)(index + 3) },
                true));
            paths.Add("content/definition" + index.ToString(System.Globalization.CultureInfo.InvariantCulture) + ".json");
        }

        return ModTestFixtures.CreatePackage(
            manifest: manifest,
            contents: contents,
            relativeFilePaths: relativeFilePaths ?? paths);
    }

    public static ModPackage CreateNonDefinitionPackage(
        string modId = "mod.a",
        string version = "1.0.0",
        IReadOnlyList<ModDependency>? dependencies = null,
        IReadOnlyList<string>? requestedCapabilities = null)
    {
        SchemaId schema = new(modId + ".schema");
        ModManifest manifest = ModTestFixtures.CreateManifest(
            modId: modId,
            version: version,
            dependencies: dependencies,
            requestedCapabilities: requestedCapabilities,
            ownedSchemas: new[] { schema });
        ModContentRecord content = new(
            ModContentKind.DataAsset,
            modId + ".data.asset",
            schema,
            1,
            new byte[] { 9, 8, 7 },
            true);
        return ModTestFixtures.CreatePackage(
            manifest: manifest,
            contents: new[] { content },
            relativeFilePaths: new[] { "content/asset.json" });
    }

    public static ModDependency DependsOn(string modId, string versionRange = ">=1.0.0 <2.0.0", bool optional = false)
        => new(modId, versionRange, optional);

    public static ModActivationPlan PlanFrom(ModLifecycleCoordinator coordinator, ModPackage package)
    {
        Result<Unit> result = coordinator.ValidateAndPlan(
            package,
            out ModActivationPlan? plan,
            out IReadOnlyList<ModValidationDiagnostic> diagnostics);
        if (!result.IsSuccess || plan is null)
        {
            throw new InvalidOperationException(
                "ValidateAndPlan failed: " +
                string.Join(",", diagnostics.Select(static diagnostic => diagnostic.Code)));
        }

        return plan;
    }

    public static ModActivationPlan CreateManualPlan(
        string modId,
        string contentHash,
        long expectedEpoch = 0,
        IReadOnlyList<string>? dependencies = null,
        IReadOnlyList<CapabilityGrant>? grants = null)
    {
        return new ModActivationPlan(
            modId,
            contentHash,
            expectedEpoch,
            dependencies ?? Array.Empty<string>(),
            grants ?? Array.Empty<CapabilityGrant>());
    }

    public static ModActivationPlan RegisterAndApply(
        ModLifecycleCoordinator coordinator,
        ModRegistry registry,
        ModPackage package)
    {
        ModActivationPlan plan = PlanFrom(coordinator, package);
        Result<Unit> register = registry.Register(plan);
        if (!register.IsSuccess)
        {
            throw new InvalidOperationException("Register failed: " + register.Error.Message);
        }

        Result<Unit> apply = coordinator.ApplyAtSafePoint(plan);
        if (!apply.IsSuccess)
        {
            throw new InvalidOperationException("ApplyAtSafePoint failed: " + apply.Error.Message);
        }

        return plan;
    }

    public static ModRegistryEntry Entry(
        string modId,
        string contentHash,
        ModRuntimeState state,
        IReadOnlyList<string>? dependencies = null,
        IReadOnlyList<CapabilityGrant>? grants = null)
    {
        return new ModRegistryEntry(
            modId,
            contentHash,
            state,
            dependencies ?? Array.Empty<string>(),
            grants ?? Array.Empty<CapabilityGrant>());
    }

    public static ModLifecycleCoordinator Coordinator(
        ModRegistry registry,
        IModReferenceProbe? referenceProbe = null,
        IDefinitionRegistry? definitionRegistry = null,
        IOwnedResourceCleaner? ownedResourceCleaner = null,
        IModActiveReferenceCleaner? activeReferenceCleaner = null,
        IModTransferMigrator? transferMigrator = null,
        ModHostCapabilityPolicy? policy = null,
        ISafePointGate? safePointGate = null)
    {
        return new ModLifecycleCoordinator(
            registry,
            HostApiVersion,
            policy ?? EmptyPolicy(),
            safePointGate,
            referenceProbe,
            definitionRegistry,
            ownedResourceCleaner,
            activeReferenceCleaner,
            transferMigrator);
    }

    public static StableId Id(ulong value) => new(0, value);

    public static OwnedResourceKey Resource(ulong owner, string kind, ulong resource)
        => new(Id(owner), kind, Id(resource));
}

internal sealed class ControllableExecutionProbe : IExecutionActivityProbe
{
    public bool IsTickExecuting { get; set; }

    public bool HasActiveActionBatch { get; set; }

    public bool HasActiveDomainTransaction { get; set; }

    public int ActiveBatchCount { get; set; }

    public long? InFlightDefinitionsEpoch { get; set; }

    public bool IsInCallback { get; set; }

    public SafePointContext Capture()
    {
        return new SafePointContext(
            IsTickExecuting,
            HasActiveActionBatch,
            HasActiveDomainTransaction,
            ActiveBatchCount,
            InFlightDefinitionsEpoch,
            IsInCallback);
    }

    public void SetActiveBatch(long inFlightDefinitionsEpoch)
    {
        HasActiveActionBatch = true;
        ActiveBatchCount = 1;
        InFlightDefinitionsEpoch = inFlightDefinitionsEpoch;
    }

    public void ReleaseAllActivity()
    {
        IsTickExecuting = false;
        HasActiveActionBatch = false;
        HasActiveDomainTransaction = false;
        ActiveBatchCount = 0;
        InFlightDefinitionsEpoch = null;
        IsInCallback = false;
    }
}

internal sealed class StubReferenceProbe : IModReferenceProbe
{
    public Func<string, Result<ModReferenceReport>>? Handler { get; set; }

    public ModReferenceReport? Report { get; set; } = new ModReferenceReport(
        ModReferenceSummary.Empty,
        OwnedStateRemovalPolicy.RemoveOwnedState,
        null,
        Array.Empty<string>());

    public Result<ModReferenceReport>? ResultOverride { get; set; }

    public int InspectCount { get; private set; }

    public void ResetInspectCount() => InspectCount = 0;

    public Result<ModReferenceReport> Inspect(string modId)
    {
        InspectCount++;
        if (Handler is not null)
        {
            return Handler(modId);
        }

        if (ResultOverride is { } overrideResult)
        {
            return overrideResult;
        }

        return Result<ModReferenceReport>.Success(Report!);
    }
}

internal sealed class RecordingOwnedResourceCleaner : IOwnedResourceCleaner
{
    private readonly List<OwnedResourceKey> _attempted = new();
    private readonly List<OwnedResourceKey> _cleaned = new();

    public HashSet<OwnedResourceKey> FailingKeys { get; } = new();

    public Func<OwnedResourceKey, Result<Unit>>? Handler { get; set; }

    public IReadOnlyList<OwnedResourceKey> Attempted => _attempted;

    public IReadOnlyList<OwnedResourceKey> Cleaned => _cleaned;

    public Result<Unit> Cleanup(OwnedResourceKey key)
    {
        _attempted.Add(key);
        Result<Unit> result;
        if (Handler is not null)
        {
            result = Handler(key);
        }
        else if (FailingKeys.Contains(key))
        {
            result = Result<Unit>.Failure(new GsrError(
                ErrorCode.DomainRejected,
                "Injected owned resource cleanup failure.",
                "Key: " + key.ResourceKindId));
        }
        else
        {
            result = Result<Unit>.Success(Unit.Value);
        }

        if (result.IsSuccess)
        {
            _cleaned.Add(key);
        }

        return result;
    }
}

internal sealed class RecordingActiveReferenceCleaner : IModActiveReferenceCleaner
{
    private readonly List<ModActiveReference> _removed = new();

    public HashSet<StableId> FailingInstanceIds { get; } = new();

    public Func<ModActiveReference, Result<Unit>>? Handler { get; set; }

    public IReadOnlyList<ModActiveReference> Removed => _removed;

    public Result<Unit> Remove(ModActiveReference reference)
    {
        Result<Unit> result;
        if (Handler is not null)
        {
            result = Handler(reference);
        }
        else if (FailingInstanceIds.Contains(reference.InstanceId))
        {
            result = Result<Unit>.Failure(new GsrError(
                ErrorCode.DomainRejected,
                "Injected active reference cleanup failure.",
                "Kind: " + reference.Kind));
        }
        else
        {
            result = Result<Unit>.Success(Unit.Value);
        }

        if (result.IsSuccess)
        {
            _removed.Add(reference);
        }

        return result;
    }
}

internal sealed class FakeDefinitionRegistry : IDefinitionRegistry
{
    private readonly Dictionary<DefinitionRef, DefinitionRecord> _records = new();
    private readonly HashSet<DefinitionRef> _retired = new();
    private readonly List<DefinitionRef> _registerCalls = new();
    private readonly List<DefinitionRef> _retireCalls = new();

    public Func<DefinitionRecord, Result<Unit>>? RegisterHandler { get; set; }

    public Func<DefinitionRef, Result<Unit>>? RetireHandler { get; set; }

    public Func<DefinitionRef, Result<DefinitionRecord>>? GetHandler { get; set; }

    public IReadOnlyList<DefinitionRef> RegisterCalls => _registerCalls;

    public IReadOnlyList<DefinitionRef> RetireCalls => _retireCalls;

    public int ActiveCount
    {
        get
        {
            int count = 0;
            foreach (DefinitionRef reference in _records.Keys)
            {
                if (!_retired.Contains(reference))
                {
                    count++;
                }
            }

            return count;
        }
    }

    public IReadOnlyList<DefinitionRecord> ActiveRecords()
    {
        List<DefinitionRecord> records = new();
        foreach (KeyValuePair<DefinitionRef, DefinitionRecord> item in _records)
        {
            if (!_retired.Contains(item.Key))
            {
                records.Add(item.Value);
            }
        }

        records.Sort(static (left, right) => CompareReference(left.Reference, right.Reference));
        return records;
    }

    public bool IsActive(DefinitionRef reference) => _records.ContainsKey(reference) && !_retired.Contains(reference);

    public Result<DefinitionRecord> Get(DefinitionRef reference)
    {
        if (GetHandler is not null)
        {
            return GetHandler(reference);
        }

        if (_records.TryGetValue(reference, out DefinitionRecord? record) && !_retired.Contains(reference))
        {
            return Result<DefinitionRecord>.Success(record);
        }

        return Result<DefinitionRecord>.Failure(new GsrError(
            ErrorCode.NotFound,
            "Definition is not registered."));
    }

    public Result<DefinitionRef> Resolve(DefinitionId id)
    {
        List<DefinitionRecord> matches = new();
        foreach (KeyValuePair<DefinitionRef, DefinitionRecord> item in _records)
        {
            if (!_retired.Contains(item.Key) && item.Key.Id.Equals(id))
            {
                matches.Add(item.Value);
            }
        }

        if (matches.Count == 0)
        {
            return Result<DefinitionRef>.Failure(new GsrError(
                ErrorCode.NotFound,
                "Definition is not registered."));
        }

        matches.Sort(static (left, right) => CompareReference(left.Reference, right.Reference));
        return Result<DefinitionRef>.Success(matches[^1].Reference);
    }

    public IReadOnlyList<DefinitionRef> Enumerate(string namespacedPrefix)
    {
        List<DefinitionRef> references = new();
        foreach (KeyValuePair<DefinitionRef, DefinitionRecord> item in _records)
        {
            if (!_retired.Contains(item.Key) &&
                item.Key.Id.Namespace.StartsWith(namespacedPrefix, StringComparison.Ordinal))
            {
                references.Add(item.Key);
            }
        }

        references.Sort(CompareReference);
        return Array.AsReadOnly(references.ToArray());
    }

    public Result<Unit> Store(DefinitionRecord definition)
    {
        if (_records.TryGetValue(definition.Reference, out DefinitionRecord? existing))
        {
            if (_retired.Contains(definition.Reference))
            {
                _retired.Remove(definition.Reference);
                return Result<Unit>.Success(Unit.Value);
            }

            if (existing.Equals(definition))
            {
                return Result<Unit>.Success(Unit.Value);
            }

            return Result<Unit>.Failure(new GsrError(
                ErrorCode.DuplicateIdentity,
                "Definition reference already exists with different content."));
        }

        _records.Add(definition.Reference, definition);
        return Result<Unit>.Success(Unit.Value);
    }

    public Result<Unit> Register(DefinitionRecord definition)
    {
        _registerCalls.Add(definition.Reference);
        if (RegisterHandler is not null)
        {
            return RegisterHandler(definition);
        }

        if (_records.TryGetValue(definition.Reference, out DefinitionRecord? existing))
        {
            if (_retired.Contains(definition.Reference))
            {
                _retired.Remove(definition.Reference);
                return Result<Unit>.Success(Unit.Value);
            }

            if (existing.Equals(definition))
            {
                return Result<Unit>.Success(Unit.Value);
            }

            return Result<Unit>.Failure(new GsrError(
                ErrorCode.DuplicateIdentity,
                "Definition reference already exists with different content."));
        }

        _records.Add(definition.Reference, definition);
        return Result<Unit>.Success(Unit.Value);
    }

    public Result<Unit> Retire(DefinitionRef reference)
    {
        _retireCalls.Add(reference);
        if (RetireHandler is not null)
        {
            return RetireHandler(reference);
        }

        if (!_records.ContainsKey(reference))
        {
            return Result<Unit>.Failure(new GsrError(
                ErrorCode.NotFound,
                "Definition is not registered."));
        }

        if (_retired.Contains(reference))
        {
            return Result<Unit>.Failure(new GsrError(
                ErrorCode.InvalidState,
                "Definition is already retired."));
        }

        _retired.Add(reference);
        return Result<Unit>.Success(Unit.Value);
    }

    private static int CompareReference(DefinitionRef left, DefinitionRef right)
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
        return comparison != 0
            ? comparison
            : string.CompareOrdinal(left.ContentHash, right.ContentHash);
    }
}

internal sealed class RecordingTransferMigrator : IModTransferMigrator
{
    private readonly List<TransferPlan> _transfers = new();
    private readonly List<TransferPlan> _rollbacks = new();

    public Func<TransferPlan, Result<Unit>>? TransferHandler { get; set; }

    public Func<TransferPlan, Result<Unit>>? RollbackHandler { get; set; }

    public IReadOnlyList<TransferPlan> Transfers => _transfers;

    public IReadOnlyList<TransferPlan> Rollbacks => _rollbacks;

    public Result<Unit> Transfer(TransferPlan plan)
    {
        _transfers.Add(plan);
        return TransferHandler is not null
            ? TransferHandler(plan)
            : Result<Unit>.Success(Unit.Value);
    }

    public Result<Unit> Rollback(TransferPlan plan)
    {
        _rollbacks.Add(plan);
        return RollbackHandler is not null
            ? RollbackHandler(plan)
            : Result<Unit>.Success(Unit.Value);
    }
}
