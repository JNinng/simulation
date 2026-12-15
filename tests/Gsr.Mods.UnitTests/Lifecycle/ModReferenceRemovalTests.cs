using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Lifecycle;
using Gsr.Abstractions.Results;
using Gsr.Mods.Contracts;
using Gsr.Mods.Runtime;
using Gsr.Rules.Abstractions;
using Xunit;

namespace Gsr.Mods.UnitTests.Lifecycle;

public sealed class ModReferenceRemovalTests
{
    [Fact]
    public void UnloadAtSafePoint_NoReferenceProbe_ReturnsDomainRejectedAndKeepsActiveState()
    {
        RemovalRig rig = new(useProbe: false, useDefinitions: false);
        rig.Activate(modId: "mod.a", nonDefinition: true);
        ModRegistryState before = rig.Registry.GetState();

        Result<Unit> result = rig.Coordinator.UnloadAtSafePoint("mod.a");

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.DomainRejected, result.Error.Code);
        Assert.Contains(
            ModLifecycleDiagnosticCodes.ReferenceProbeNotConfigured,
            result.Error.Detail,
            StringComparison.Ordinal);
        Assert.Equal(before, rig.Registry.GetState());
        Assert.Equal(ModRuntimeState.Active, rig.Registry.Get("mod.a").Value.State);
    }

    [Fact]
    public void UnloadAtSafePoint_ProbeFailure_PropagatesErrorCodeAndKeepsState()
    {
        RemovalRig rig = new();
        rig.Activate();
        rig.Probe.ResultOverride = Result<ModReferenceReport>.Failure(new GsrError(
            ErrorCode.IoFailure,
            "Injected probe read failure."));

        Result<Unit> result = rig.Coordinator.UnloadAtSafePoint("mod.a");

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.IoFailure, result.Error.Code);
        Assert.Contains(
            ModLifecycleDiagnosticCodes.ReferenceProbeFailed,
            result.Error.Detail,
            StringComparison.Ordinal);
        Assert.Equal(1, rig.Probe.InspectCount);
        Assert.Equal(ModRuntimeState.Active, rig.Registry.Get("mod.a").Value.State);
        Assert.Equal(1, rig.Registry.DefinitionEpoch);
        Assert.Equal(1, rig.Definitions.ActiveCount);
    }

    [Fact]
    public void UnloadAtSafePoint_BlockRemovalWithActiveReferences_BlocksAndRecordsRecovery()
    {
        RemovalRig rig = new();
        rig.Activate(definitionCount: 1);
        ModReferenceSummary summary = new(
            new[] { LifecycleTestSupport.Id(20), LifecycleTestSupport.Id(10) },
            new[] { LifecycleTestSupport.Id(30) },
            new[] { LifecycleTestSupport.Id(40) },
            new[] { LifecycleTestSupport.Id(50) },
            new[] { LifecycleTestSupport.Resource(1, "gsr.time.timer", 2) });
        rig.Probe.Report = new ModReferenceReport(
            summary,
            OwnedStateRemovalPolicy.BlockRemoval,
            null,
            new[] { "opaque.b", "opaque.a" });

        Result<Unit> result = rig.Coordinator.UnloadAtSafePoint("mod.a");

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.DomainRejected, result.Error.Code);
        Assert.Contains(
            ModLifecycleDiagnosticCodes.ActiveReferencesBlockRemoval,
            result.Error.Detail,
            StringComparison.Ordinal);
        Assert.Contains("Rules=2", result.Error.Detail, StringComparison.Ordinal);
        Assert.Contains("OwnedResources=1", result.Error.Detail, StringComparison.Ordinal);
        Assert.Equal(ModRuntimeState.Active, rig.Registry.Get("mod.a").Value.State);
        Assert.Equal(1, rig.Registry.DefinitionEpoch);
        Assert.Equal(1, rig.Definitions.ActiveCount);
        Result<ModRecoveryRecord> recovery = rig.Coordinator.GetRecoveryRecord("mod.a");
        Assert.True(recovery.IsSuccess);
        Assert.Equal(ModRecoveryState.RecoveryRequired, recovery.Value.State);
        Assert.Equal(OwnedStateRemovalPolicy.BlockRemoval, recovery.Value.Policy);
        Assert.Equal(1, recovery.Value.AttemptCount);
        Assert.Equal(5, recovery.Value.RemainingReferences.Count);
        Assert.Equal(10UL, recovery.Value.RemainingReferences[0].InstanceId.Low);
        Assert.Single(recovery.Value.RemainingResources);
        Assert.Equal(new[] { "opaque.a", "opaque.b" }, recovery.Value.PreservedOptionalDataKeys);
        ModValidationDiagnostic diagnostic = Assert.Single(recovery.Value.Diagnostics);
        Assert.Equal(ModLifecycleDiagnosticCodes.ActiveReferencesBlockRemoval, diagnostic.Code);
        Assert.Equal("mod.a", diagnostic.RelatedModId);

        rig.Probe.Report = new ModReferenceReport(
            ModReferenceSummary.Empty,
            OwnedStateRemovalPolicy.BlockRemoval,
            null,
            new[] { "opaque.b", "opaque.a" });
        Result<Unit> retry = rig.Coordinator.UnloadAtSafePoint("mod.a");

        Assert.True(retry.IsSuccess);
        Assert.Equal(ModRuntimeState.Unloaded, rig.Registry.Get("mod.a").Value.State);
        Assert.Equal(2, rig.Registry.DefinitionEpoch);
        Assert.Equal(0, rig.Definitions.ActiveCount);
        Result<ModRecoveryRecord> completed = rig.Coordinator.GetRecoveryRecord("mod.a");
        Assert.True(completed.IsSuccess);
        Assert.Equal(ModRecoveryState.Completed, completed.Value.State);
        Assert.Equal(2, completed.Value.AttemptCount);
        Assert.Empty(completed.Value.RemainingReferences);
        Assert.Empty(completed.Value.RemainingResources);
    }

    [Fact]
    public void UnloadAtSafePoint_BlockRemovalWithoutReferences_UnloadsAndRetiresDefinitionsOnce()
    {
        RemovalRig rig = new();
        rig.Activate(definitionCount: 2);
        rig.Probe.Report = new ModReferenceReport(
            ModReferenceSummary.Empty,
            OwnedStateRemovalPolicy.BlockRemoval,
            null,
            Array.Empty<string>());

        Result<Unit> result = rig.Coordinator.UnloadAtSafePoint("mod.a");

        Assert.True(result.IsSuccess);
        Assert.Equal(ModRuntimeState.Unloaded, rig.Registry.Get("mod.a").Value.State);
        Assert.Equal(2, rig.Registry.DefinitionEpoch);
        Assert.Equal(0, rig.Definitions.ActiveCount);
        Assert.Empty(rig.Registry.GetState().Definitions);
        Assert.Empty(rig.Registry.EnumerateActive());
        Result<ModUnloadReport> report = rig.Coordinator.GetUnloadReport("mod.a");
        Assert.True(report.IsSuccess);
        Assert.Equal(2, report.Value.RetiredDefinitions.Count);
        Assert.Equal(ModRuntimeState.Active, report.Value.PreviousState);
        Assert.Equal(ModRuntimeState.Unloaded, report.Value.FinalState);
    }

    [Fact]
    public void UnloadAtSafePoint_RemoveOwnedStateSuccess_CleansSortedReferencesAndResources()
    {
        RemovalRig rig = new();
        rig.Activate(definitionCount: 1);
        OwnedResourceKey resourceOne = LifecycleTestSupport.Resource(2, "gsr.time.timer", 9);
        OwnedResourceKey resourceTwo = LifecycleTestSupport.Resource(1, "gsr.attribute.modifier", 5);
        ModReferenceSummary summary = new(
            new[] { LifecycleTestSupport.Id(20), LifecycleTestSupport.Id(10) },
            new[] { LifecycleTestSupport.Id(30) },
            new[] { LifecycleTestSupport.Id(40) },
            new[] { LifecycleTestSupport.Id(50) },
            new[] { resourceOne, resourceTwo });
        rig.Probe.Report = new ModReferenceReport(
            summary,
            OwnedStateRemovalPolicy.RemoveOwnedState,
            null,
            new[] { "opaque.z", "opaque.a" });

        Result<Unit> result = rig.Coordinator.UnloadAtSafePoint("mod.a");

        Assert.True(result.IsSuccess);
        Assert.Equal(
            new[]
            {
                new ModActiveReference(ModActiveReferenceKind.Rule, LifecycleTestSupport.Id(10)),
                new ModActiveReference(ModActiveReferenceKind.Rule, LifecycleTestSupport.Id(20)),
                new ModActiveReference(ModActiveReferenceKind.Effect, LifecycleTestSupport.Id(30)),
                new ModActiveReference(ModActiveReferenceKind.Timer, LifecycleTestSupport.Id(40)),
                new ModActiveReference(ModActiveReferenceKind.Workflow, LifecycleTestSupport.Id(50)),
            },
            rig.ReferenceCleaner.Removed);
        Assert.Equal(new[] { resourceTwo, resourceOne }, rig.OwnedCleaner.Cleaned);
        Assert.Equal(ModRuntimeState.Unloaded, rig.Registry.Get("mod.a").Value.State);
        Assert.Equal(2, rig.Registry.DefinitionEpoch);
        Assert.Equal(0, rig.Definitions.ActiveCount);
        Assert.Equal(ErrorCode.NotFound, rig.Coordinator.GetRecoveryRecord("mod.a").Error.Code);
        Result<ModUnloadReport> report = rig.Coordinator.GetUnloadReport("mod.a");
        Assert.True(report.IsSuccess);
        Assert.Equal(5, report.Value.RemovedReferences.Count);
        Assert.Equal(2, report.Value.CleanedResources.Count);
        Assert.Empty(report.Value.RemainingReferences);
        Assert.Empty(report.Value.RemainingResources);
        Assert.Single(report.Value.RetiredDefinitions);
        Assert.Equal(new[] { "opaque.a", "opaque.z" }, report.Value.PreservedOptionalDataKeys);
        Assert.Equal(2, report.Value.DefinitionEpoch);
        Assert.Equal(1, report.Value.AttemptCount);
    }

    [Fact]
    public void UnloadAtSafePoint_RemoveOwnedStateMissingCleaner_ReturnsDomainRejectedAndRecovery()
    {
        RemovalRig rig = new(useOwnedCleaner: false);
        rig.Activate(definitionCount: 1);
        OwnedResourceKey key = LifecycleTestSupport.Resource(1, "gsr.time.timer", 2);
        rig.Probe.Report = new ModReferenceReport(
            new ModReferenceSummary(
                Array.Empty<StableId>(),
                Array.Empty<StableId>(),
                Array.Empty<StableId>(),
                Array.Empty<StableId>(),
                new[] { key }),
            OwnedStateRemovalPolicy.RemoveOwnedState,
            null,
            new[] { "opaque.keep" });

        Result<Unit> result = rig.Coordinator.UnloadAtSafePoint("mod.a");

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.DomainRejected, result.Error.Code);
        Assert.Contains(
            ModLifecycleDiagnosticCodes.OwnedResourceCleanerMissing,
            result.Error.Detail,
            StringComparison.Ordinal);
        Assert.Equal(ModRuntimeState.Active, rig.Registry.Get("mod.a").Value.State);
        Assert.Equal(1, rig.Registry.DefinitionEpoch);
        Assert.Equal(1, rig.Definitions.ActiveCount);
        Result<ModRecoveryRecord> recovery = rig.Coordinator.GetRecoveryRecord("mod.a");
        Assert.True(recovery.IsSuccess);
        Assert.Equal(ModRecoveryState.RecoveryRequired, recovery.Value.State);
        Assert.Equal(1, recovery.Value.AttemptCount);
        Assert.Equal(new[] { key }, recovery.Value.RemainingResources);
        Assert.Equal(new[] { "opaque.keep" }, recovery.Value.PreservedOptionalDataKeys);
    }

    [Fact]
    public void UnloadAtSafePoint_OwnedResourceCleanupFails_MarksRecoveryAndRetriesToUnloaded()
    {
        RemovalRig rig = new();
        rig.Activate(definitionCount: 1);
        OwnedResourceKey key1 = LifecycleTestSupport.Resource(1, "gsr.time.timer", 1);
        OwnedResourceKey key2 = LifecycleTestSupport.Resource(1, "gsr.time.timer", 2);
        OwnedResourceKey key3 = LifecycleTestSupport.Resource(1, "gsr.time.timer", 3);
        rig.OwnedCleaner.FailingKeys.Add(key2);
        rig.Probe.Report = new ModReferenceReport(
            new ModReferenceSummary(
                Array.Empty<StableId>(),
                Array.Empty<StableId>(),
                Array.Empty<StableId>(),
                Array.Empty<StableId>(),
                new[] { key3, key1, key2 }),
            OwnedStateRemovalPolicy.RemoveOwnedState,
            null,
            new[] { "opaque.keep" });

        Result<Unit> result = rig.Coordinator.UnloadAtSafePoint("mod.a");

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.DomainRejected, result.Error.Code);
        Assert.Contains(
            ModLifecycleDiagnosticCodes.OwnedResourceCleanupFailed,
            result.Error.Detail,
            StringComparison.Ordinal);
        Assert.Equal(ModRuntimeState.Active, rig.Registry.Get("mod.a").Value.State);
        Assert.Equal(1, rig.Registry.DefinitionEpoch);
        Assert.Equal(1, rig.Definitions.ActiveCount);
        Assert.Equal(new[] { key1 }, rig.OwnedCleaner.Cleaned);
        Result<ModRecoveryRecord> recovery = rig.Coordinator.GetRecoveryRecord("mod.a");
        Assert.True(recovery.IsSuccess);
        Assert.Equal(ModRecoveryState.RecoveryRequired, recovery.Value.State);
        Assert.Equal(1, recovery.Value.AttemptCount);
        Assert.Equal(new[] { key2, key3 }, recovery.Value.RemainingResources);
        Assert.Empty(recovery.Value.RemainingReferences);
        Assert.Single(recovery.Value.Diagnostics);
        Assert.Equal(ModLifecycleDiagnosticCodes.OwnedResourceCleanupFailed, recovery.Value.Diagnostics[0].Code);

        rig.OwnedCleaner.FailingKeys.Clear();
        Result<Unit> retry = rig.Coordinator.UnloadAtSafePoint("mod.a");

        Assert.True(retry.IsSuccess);
        Assert.Equal(ModRuntimeState.Unloaded, rig.Registry.Get("mod.a").Value.State);
        Assert.Equal(2, rig.Registry.DefinitionEpoch);
        Assert.Equal(0, rig.Definitions.ActiveCount);
        Result<ModRecoveryRecord> completed = rig.Coordinator.GetRecoveryRecord("mod.a");
        Assert.True(completed.IsSuccess);
        Assert.Equal(ModRecoveryState.Completed, completed.Value.State);
        Assert.Equal(2, completed.Value.AttemptCount);
        Assert.Empty(completed.Value.RemainingResources);
    }

    [Fact]
    public void UnloadAtSafePoint_ActiveReferenceCleanupFails_RecordsRemainingReferencesAndRetries()
    {
        RemovalRig rig = new();
        rig.Activate(definitionCount: 1);
        StableId id1 = LifecycleTestSupport.Id(1);
        StableId id2 = LifecycleTestSupport.Id(2);
        StableId id3 = LifecycleTestSupport.Id(3);
        rig.ReferenceCleaner.FailingInstanceIds.Add(id2);
        rig.Probe.Report = new ModReferenceReport(
            new ModReferenceSummary(
                new[] { id3, id1, id2 },
                Array.Empty<StableId>(),
                Array.Empty<StableId>(),
                Array.Empty<StableId>(),
                Array.Empty<OwnedResourceKey>()),
            OwnedStateRemovalPolicy.RemoveOwnedState,
            null,
            Array.Empty<string>());

        Result<Unit> result = rig.Coordinator.UnloadAtSafePoint("mod.a");

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.DomainRejected, result.Error.Code);
        Assert.Contains(
            ModLifecycleDiagnosticCodes.ActiveReferenceCleanupFailed,
            result.Error.Detail,
            StringComparison.Ordinal);
        Assert.Equal(ModRuntimeState.Active, rig.Registry.Get("mod.a").Value.State);
        Assert.Equal(1, rig.Registry.DefinitionEpoch);
        Assert.Equal(
            new[] { new ModActiveReference(ModActiveReferenceKind.Rule, id1) },
            rig.ReferenceCleaner.Removed);
        Result<ModRecoveryRecord> recovery = rig.Coordinator.GetRecoveryRecord("mod.a");
        Assert.True(recovery.IsSuccess);
        Assert.Equal(ModRecoveryState.RecoveryRequired, recovery.Value.State);
        Assert.Equal(
            new[] { id2, id3 },
            recovery.Value.RemainingReferences.Select(static reference => reference.InstanceId));
        rig.ReferenceCleaner.FailingInstanceIds.Clear();

        Result<Unit> retry = rig.Coordinator.UnloadAtSafePoint("mod.a");

        Assert.True(retry.IsSuccess);
        Assert.Equal(ModRuntimeState.Unloaded, rig.Registry.Get("mod.a").Value.State);
        Assert.Equal(2, rig.Registry.DefinitionEpoch);
    }

    [Fact]
    public void UnloadAtSafePoint_TransferToReplacementSuccess_TransfersAndUnloads()
    {
        RemovalRig rig = new();
        rig.Activate("mod.a", definitionCount: 1);
        rig.Activate("mod.b", nonDefinition: true);
        ModReferenceSummary summary = new(
            new[] { LifecycleTestSupport.Id(7) },
            Array.Empty<StableId>(),
            Array.Empty<StableId>(),
            Array.Empty<StableId>(),
            new[] { LifecycleTestSupport.Resource(1, "gsr.time.timer", 2) });
        rig.Probe.Report = new ModReferenceReport(
            summary,
            OwnedStateRemovalPolicy.TransferToReplacement,
            "mod.b",
            new[] { "opaque.keep" });
        long epochBefore = rig.Registry.DefinitionEpoch;

        Result<Unit> result = rig.Coordinator.UnloadAtSafePoint("mod.a");

        Assert.True(result.IsSuccess);
        TransferPlan transfer = Assert.Single(rig.Migrator.Transfers);
        Assert.Equal("mod.a", transfer.ModId);
        Assert.Equal("mod.b", transfer.ReplacementModId);
        Assert.Equal(summary, transfer.References);
        Assert.Single(transfer.Definitions);
        Assert.Empty(rig.Migrator.Rollbacks);
        Assert.Equal(ModRuntimeState.Unloaded, rig.Registry.Get("mod.a").Value.State);
        Assert.Equal(ModRuntimeState.Active, rig.Registry.Get("mod.b").Value.State);
        Assert.Equal(epochBefore + 1, rig.Registry.DefinitionEpoch);
        Assert.Equal(0, rig.Definitions.ActiveCount);
        Result<ModUnloadReport> report = rig.Coordinator.GetUnloadReport("mod.a");
        Assert.True(report.IsSuccess);
        Assert.Equal(OwnedStateRemovalPolicy.TransferToReplacement, report.Value.Policy);
        Assert.Equal(new[] { "opaque.keep" }, report.Value.PreservedOptionalDataKeys);
    }

    [Fact]
    public void UnloadAtSafePoint_TransferFailure_PreservesStateAndRetries()
    {
        RemovalRig rig = new();
        rig.Activate("mod.a", definitionCount: 1);
        rig.Activate("mod.b", nonDefinition: true);
        rig.Migrator.TransferHandler = _ => Result<Unit>.Failure(new GsrError(
            ErrorCode.DomainRejected,
            "Injected transfer failure."));
        rig.Probe.Report = new ModReferenceReport(
            new ModReferenceSummary(
                new[] { LifecycleTestSupport.Id(7) },
                Array.Empty<StableId>(),
                Array.Empty<StableId>(),
                Array.Empty<StableId>(),
                Array.Empty<OwnedResourceKey>()),
            OwnedStateRemovalPolicy.TransferToReplacement,
            "mod.b",
            Array.Empty<string>());
        long epochBefore = rig.Registry.DefinitionEpoch;

        Result<Unit> result = rig.Coordinator.UnloadAtSafePoint("mod.a");

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.DomainRejected, result.Error.Code);
        Assert.Contains(
            ModLifecycleDiagnosticCodes.TransferFailed,
            result.Error.Detail,
            StringComparison.Ordinal);
        Assert.Equal(ModRuntimeState.Active, rig.Registry.Get("mod.a").Value.State);
        Assert.Equal(epochBefore, rig.Registry.DefinitionEpoch);
        Assert.Equal(1, rig.Definitions.ActiveCount);
        Assert.Empty(rig.Migrator.Rollbacks);
        Result<ModRecoveryRecord> recovery = rig.Coordinator.GetRecoveryRecord("mod.a");
        Assert.True(recovery.IsSuccess);
        Assert.Equal(ModRecoveryState.RecoveryRequired, recovery.Value.State);
        Assert.Equal(1, recovery.Value.AttemptCount);
        Assert.Single(recovery.Value.RemainingReferences);
        rig.Migrator.TransferHandler = null;

        Result<Unit> retry = rig.Coordinator.UnloadAtSafePoint("mod.a");

        Assert.True(retry.IsSuccess);
        Assert.Equal(2, rig.Migrator.Transfers.Count);
        Assert.Equal(ModRuntimeState.Unloaded, rig.Registry.Get("mod.a").Value.State);
        Assert.Equal(epochBefore + 1, rig.Registry.DefinitionEpoch);
        Result<ModRecoveryRecord> completed = rig.Coordinator.GetRecoveryRecord("mod.a");
        Assert.True(completed.IsSuccess);
        Assert.Equal(ModRecoveryState.Completed, completed.Value.State);
        Assert.Equal(2, completed.Value.AttemptCount);
    }

    [Fact]
    public void UnloadAtSafePoint_TransferTargetMissing_ReturnsDomainRejectedWithoutCallingMigrator()
    {
        RemovalRig rig = new();
        rig.Activate("mod.a", definitionCount: 1);
        rig.Probe.Report = new ModReferenceReport(
            ModReferenceSummary.Empty,
            OwnedStateRemovalPolicy.TransferToReplacement,
            "mod.missing",
            Array.Empty<string>());
        long epochBefore = rig.Registry.DefinitionEpoch;

        Result<Unit> result = rig.Coordinator.UnloadAtSafePoint("mod.a");

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.DomainRejected, result.Error.Code);
        Assert.Contains(
            ModLifecycleDiagnosticCodes.TransferTargetInvalid,
            result.Error.Detail,
            StringComparison.Ordinal);
        Assert.Empty(rig.Migrator.Transfers);
        Assert.Equal(ModRuntimeState.Active, rig.Registry.Get("mod.a").Value.State);
        Assert.Equal(epochBefore, rig.Registry.DefinitionEpoch);
        Assert.Equal(1, rig.Definitions.ActiveCount);
    }

    [Fact]
    public void UnloadAtSafePoint_TransferTargetNotActive_ReturnsDomainRejected()
    {
        RemovalRig rig = new();
        rig.Activate("mod.a", definitionCount: 1);
        ModPackage packageB = LifecycleTestSupport.CreateNonDefinitionPackage("mod.b");
        ModActivationPlan planB = LifecycleTestSupport.PlanFrom(rig.Coordinator, packageB);
        Assert.True(rig.Registry.Register(planB).IsSuccess);
        rig.Probe.Report = new ModReferenceReport(
            ModReferenceSummary.Empty,
            OwnedStateRemovalPolicy.TransferToReplacement,
            "mod.b",
            Array.Empty<string>());

        Result<Unit> result = rig.Coordinator.UnloadAtSafePoint("mod.a");

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.DomainRejected, result.Error.Code);
        Assert.Contains(
            ModLifecycleDiagnosticCodes.TransferTargetInvalid,
            result.Error.Detail,
            StringComparison.Ordinal);
        Assert.Empty(rig.Migrator.Transfers);
        Assert.Equal(ModRuntimeState.Active, rig.Registry.Get("mod.a").Value.State);
    }

    [Fact]
    public void UnloadAtSafePoint_TransferThenDefinitionRetirementFails_RollsBackTransfer()
    {
        RemovalRig rig = new();
        rig.Activate("mod.a", definitionCount: 2);
        rig.Activate("mod.b", nonDefinition: true);
        rig.Definitions.RetireHandler = reference => Result<Unit>.Failure(new GsrError(
            ErrorCode.DomainRejected,
            "Injected definition retirement failure."));
        rig.Probe.Report = new ModReferenceReport(
            new ModReferenceSummary(
                new[] { LifecycleTestSupport.Id(7) },
                Array.Empty<StableId>(),
                Array.Empty<StableId>(),
                Array.Empty<StableId>(),
                Array.Empty<OwnedResourceKey>()),
            OwnedStateRemovalPolicy.TransferToReplacement,
            "mod.b",
            Array.Empty<string>());
        long epochBefore = rig.Registry.DefinitionEpoch;

        Result<Unit> result = rig.Coordinator.UnloadAtSafePoint("mod.a");

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.DomainRejected, result.Error.Code);
        Assert.Contains(
            ModLifecycleDiagnosticCodes.DefinitionRetirementFailed,
            result.Error.Detail,
            StringComparison.Ordinal);
        Assert.Single(rig.Migrator.Transfers);
        Assert.Single(rig.Migrator.Rollbacks);
        Assert.Equal(ModRuntimeState.Active, rig.Registry.Get("mod.a").Value.State);
        Assert.Equal(epochBefore, rig.Registry.DefinitionEpoch);
        Assert.Equal(2, rig.Definitions.ActiveCount);
        Assert.Equal(2, rig.Registry.GetState().Definitions.Count);
    }

    [Fact]
    public void UnloadAtSafePoint_LetExistingEffectsExpire_UnloadsAndLeavesReferencesUntouched()
    {
        RemovalRig rig = new(useOwnedCleaner: false, useReferenceCleaner: false);
        rig.Activate(definitionCount: 1);
        OwnedResourceKey key = LifecycleTestSupport.Resource(1, "gsr.time.timer", 2);
        ModReferenceSummary summary = new(
            new[] { LifecycleTestSupport.Id(5) },
            Array.Empty<StableId>(),
            Array.Empty<StableId>(),
            Array.Empty<StableId>(),
            new[] { key });
        rig.Probe.Report = new ModReferenceReport(
            summary,
            OwnedStateRemovalPolicy.LetExistingEffectsExpire,
            null,
            new[] { "opaque.expiring" });

        Result<Unit> result = rig.Coordinator.UnloadAtSafePoint("mod.a");

        Assert.True(result.IsSuccess);
        Assert.Equal(ModRuntimeState.Unloaded, rig.Registry.Get("mod.a").Value.State);
        Assert.Equal(2, rig.Registry.DefinitionEpoch);
        Assert.Equal(0, rig.Definitions.ActiveCount);
        Result<ModUnloadReport> report = rig.Coordinator.GetUnloadReport("mod.a");
        Assert.True(report.IsSuccess);
        Assert.Equal(OwnedStateRemovalPolicy.LetExistingEffectsExpire, report.Value.Policy);
        Assert.Single(report.Value.RemainingReferences);
        Assert.Equal(new[] { key }, report.Value.RemainingResources);
        Assert.Empty(report.Value.RemovedReferences);
        Assert.Empty(report.Value.CleanedResources);
        Assert.Equal(new[] { "opaque.expiring" }, report.Value.PreservedOptionalDataKeys);
    }

    [Fact]
    public void UnloadAtSafePoint_DefinitionRetirementFailure_RollsBackRetiredAndRetries()
    {
        RemovalRig rig = new();
        rig.Activate(definitionCount: 2);
        int retireCalls = 0;
        rig.Definitions.RetireHandler = reference =>
        {
            retireCalls++;
            return retireCalls == 2
                ? Result<Unit>.Failure(new GsrError(
                    ErrorCode.DomainRejected,
                    "Injected second definition retirement failure."))
                : Result<Unit>.Success(Unit.Value);
        };
        rig.Probe.Report = new ModReferenceReport(
            ModReferenceSummary.Empty,
            OwnedStateRemovalPolicy.RemoveOwnedState,
            null,
            Array.Empty<string>());

        Result<Unit> result = rig.Coordinator.UnloadAtSafePoint("mod.a");

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.DomainRejected, result.Error.Code);
        Assert.Contains(
            ModLifecycleDiagnosticCodes.DefinitionRetirementFailed,
            result.Error.Detail,
            StringComparison.Ordinal);
        Assert.Equal(ModRuntimeState.Active, rig.Registry.Get("mod.a").Value.State);
        Assert.Equal(1, rig.Registry.DefinitionEpoch);
        Assert.Equal(2, rig.Definitions.ActiveCount);
        Assert.Equal(2, rig.Registry.GetState().Definitions.Count);
        Result<ModRecoveryRecord> recovery = rig.Coordinator.GetRecoveryRecord("mod.a");
        Assert.True(recovery.IsSuccess);
        Assert.Equal(ModRecoveryState.RecoveryRequired, recovery.Value.State);
        Assert.Equal(1, recovery.Value.AttemptCount);
        rig.Definitions.RetireHandler = null;

        Result<Unit> retry = rig.Coordinator.UnloadAtSafePoint("mod.a");

        Assert.True(retry.IsSuccess);
        Assert.Equal(ModRuntimeState.Unloaded, rig.Registry.Get("mod.a").Value.State);
        Assert.Equal(2, rig.Registry.DefinitionEpoch);
        Assert.Equal(0, rig.Definitions.ActiveCount);
        Result<ModRecoveryRecord> completed = rig.Coordinator.GetRecoveryRecord("mod.a");
        Assert.True(completed.IsSuccess);
        Assert.Equal(ModRecoveryState.Completed, completed.Value.State);
        Assert.Equal(2, completed.Value.AttemptCount);
    }

    [Fact]
    public void UnloadAtSafePoint_DependentModRemains_ReturnsDomainRejectedWithoutProbeInspection()
    {
        RemovalRig rig = new();
        rig.Activate("mod.a", nonDefinition: true);
        rig.Activate("mod.b");
        // Rebuild dependency via a package that depends on mod.a and reload through a fresh coordinator on the
        // same registry state: mod.b is already active without dependency, so use a separate dependent mod.c.
        ModPackage packageC = LifecycleTestSupport.CreateNonDefinitionPackage(
            "mod.c",
            dependencies: new[] { LifecycleTestSupport.DependsOn("mod.a") });
        ModActivationPlan planC = LifecycleTestSupport.PlanFrom(rig.Coordinator, packageC);
        Assert.True(rig.Registry.Register(planC).IsSuccess);
        Assert.True(rig.Coordinator.ApplyAtSafePoint(planC).IsSuccess);
        rig.Probe.ResetInspectCount();

        Result<Unit> result = rig.Coordinator.UnloadAtSafePoint("mod.a");

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.DomainRejected, result.Error.Code);
        Assert.Contains(
            ModLifecycleDiagnosticCodes.DependentModsRemain,
            result.Error.Detail,
            StringComparison.Ordinal);
        Assert.Equal(0, rig.Probe.InspectCount);
        Assert.Equal(ModRuntimeState.Active, rig.Registry.Get("mod.a").Value.State);
    }

    [Fact]
    public void UnloadAtSafePoint_UnknownMod_ReturnsNotFound()
    {
        RemovalRig rig = new();

        Result<Unit> result = rig.Coordinator.UnloadAtSafePoint("mod.missing");

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.NotFound, result.Error.Code);
        Assert.Contains(
            ModLifecycleDiagnosticCodes.ModNotFound,
            result.Error.Detail,
            StringComparison.Ordinal);
    }

    [Fact]
    public void UnloadAtSafePoint_AlreadyUnloaded_IsIdempotentWithoutProbeInspection()
    {
        RemovalRig rig = new();
        rig.Activate(definitionCount: 1);
        rig.Probe.Report = new ModReferenceReport(
            ModReferenceSummary.Empty,
            OwnedStateRemovalPolicy.RemoveOwnedState,
            null,
            Array.Empty<string>());
        Assert.True(rig.Coordinator.UnloadAtSafePoint("mod.a").IsSuccess);
        long epoch = rig.Registry.DefinitionEpoch;
        int inspectCount = rig.Probe.InspectCount;

        Result<Unit> second = rig.Coordinator.UnloadAtSafePoint("mod.a");

        Assert.True(second.IsSuccess);
        Assert.Equal(epoch, rig.Registry.DefinitionEpoch);
        Assert.Equal(inspectCount, rig.Probe.InspectCount);
        Assert.Equal(ModRuntimeState.Unloaded, rig.Registry.Get("mod.a").Value.State);
    }

    [Fact]
    public void UnloadAtSafePoint_DisabledMod_RetiresDefinitionsAndIncrementsEpochOnce()
    {
        RemovalRig rig = new();
        rig.Activate(definitionCount: 1);
        Assert.True(rig.Registry.Disable("mod.a").IsSuccess);
        Assert.Equal(2, rig.Registry.DefinitionEpoch);
        rig.Probe.Report = new ModReferenceReport(
            ModReferenceSummary.Empty,
            OwnedStateRemovalPolicy.RemoveOwnedState,
            null,
            Array.Empty<string>());

        Result<Unit> result = rig.Coordinator.UnloadAtSafePoint("mod.a");

        Assert.True(result.IsSuccess);
        Assert.Equal(ModRuntimeState.Unloaded, rig.Registry.Get("mod.a").Value.State);
        Assert.Equal(3, rig.Registry.DefinitionEpoch);
        Assert.Equal(0, rig.Definitions.ActiveCount);
    }

    [Fact]
    public void UnloadAtSafePoint_RegisteredMod_UnloadsWithoutEpochIncrement()
    {
        RemovalRig rig = new();
        ModActivationPlan plan = LifecycleTestSupport.PlanFrom(
            rig.Coordinator,
            LifecycleTestSupport.CreateNonDefinitionPackage("mod.a"));
        Assert.True(rig.Registry.Register(plan).IsSuccess);
        rig.Probe.Report = new ModReferenceReport(
            ModReferenceSummary.Empty,
            OwnedStateRemovalPolicy.RemoveOwnedState,
            null,
            Array.Empty<string>());

        Result<Unit> result = rig.Coordinator.UnloadAtSafePoint("mod.a");

        Assert.True(result.IsSuccess);
        Assert.Equal(ModRuntimeState.Unloaded, rig.Registry.Get("mod.a").Value.State);
        Assert.Equal(0, rig.Registry.DefinitionEpoch);
        Result<ModUnloadReport> report = rig.Coordinator.GetUnloadReport("mod.a");
        Assert.True(report.IsSuccess);
        Assert.Empty(report.Value.RetiredDefinitions);
        Assert.Equal(ModRuntimeState.Registered, report.Value.PreviousState);
    }

    [Fact]
    public void UnloadAtSafePoint_UndefinedRemovalPolicy_ReturnsValidationFailed()
    {
        RemovalRig rig = new();
        rig.Activate(definitionCount: 1);
        rig.Probe.Report = new ModReferenceReport(
            ModReferenceSummary.Empty,
            (OwnedStateRemovalPolicy)99,
            null,
            Array.Empty<string>());

        Result<Unit> result = rig.Coordinator.UnloadAtSafePoint("mod.a");

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
        Assert.Equal(ModRuntimeState.Active, rig.Registry.Get("mod.a").Value.State);
        Assert.Equal(1, rig.Registry.DefinitionEpoch);
        Assert.Equal(1, rig.Definitions.ActiveCount);
    }

    [Fact]
    public void UnloadAtSafePoint_ConcurrentCalls_UnloadOnceWithSingleEpochIncrement()
    {
        RemovalRig rig = new();
        rig.Activate(definitionCount: 1);
        rig.Probe.Report = new ModReferenceReport(
            ModReferenceSummary.Empty,
            OwnedStateRemovalPolicy.RemoveOwnedState,
            null,
            Array.Empty<string>());
        Result<Unit>[] results = new Result<Unit>[8];

        Parallel.For(0, results.Length, index =>
        {
            results[index] = rig.Coordinator.UnloadAtSafePoint("mod.a");
        });

        Assert.All(results, static result => Assert.True(result.IsSuccess));
        Assert.Equal(ModRuntimeState.Unloaded, rig.Registry.Get("mod.a").Value.State);
        Assert.Equal(2, rig.Registry.DefinitionEpoch);
        Assert.Equal(0, rig.Definitions.ActiveCount);
        Assert.Equal(1, rig.Probe.InspectCount);
    }

    [Fact]
    public void ModReferenceSummary_MutatingInputLists_SortsDeduplicatesAndCopies()
    {
        List<StableId> rules = new()
        {
            LifecycleTestSupport.Id(20),
            LifecycleTestSupport.Id(10),
            LifecycleTestSupport.Id(20),
        };
        List<OwnedResourceKey> resources = new()
        {
            LifecycleTestSupport.Resource(2, "gsr.time.timer", 9),
            LifecycleTestSupport.Resource(1, "gsr.time.timer", 5),
        };

        ModReferenceSummary summary = new(
            rules,
            Array.Empty<StableId>(),
            Array.Empty<StableId>(),
            Array.Empty<StableId>(),
            resources);
        rules.Add(LifecycleTestSupport.Id(30));
        resources.Clear();

        Assert.Equal(
            new[] { LifecycleTestSupport.Id(10), LifecycleTestSupport.Id(20) },
            summary.RuleInstances);
        Assert.Equal(2, summary.OwnedResources.Count);
        Assert.Equal(1UL, summary.OwnedResources[0].OwnerInstanceId.Low);
        Assert.Equal(4, summary.ReferenceCount);
        Assert.True(summary.HasActiveReferences);
    }

    private sealed class RemovalRig
    {
        private readonly bool _useProbe;
        private readonly bool _useDefinitions;
        private readonly bool _useOwnedCleaner;
        private readonly bool _useReferenceCleaner;
        private readonly bool _useMigrator;

        public RemovalRig(
            bool useProbe = true,
            bool useDefinitions = true,
            bool useOwnedCleaner = true,
            bool useReferenceCleaner = true,
            bool useMigrator = true,
            ModHostCapabilityPolicy? policy = null)
        {
            _useProbe = useProbe;
            _useDefinitions = useDefinitions;
            _useOwnedCleaner = useOwnedCleaner;
            _useReferenceCleaner = useReferenceCleaner;
            _useMigrator = useMigrator;
            Registry = new ModRegistry();
            Definitions = new FakeDefinitionRegistry();
            Probe = new StubReferenceProbe();
            OwnedCleaner = new RecordingOwnedResourceCleaner();
            ReferenceCleaner = new RecordingActiveReferenceCleaner();
            Migrator = new RecordingTransferMigrator();
            Coordinator = LifecycleTestSupport.Coordinator(
                Registry,
                referenceProbe: useProbe ? Probe : null,
                definitionRegistry: useDefinitions ? Definitions : null,
                ownedResourceCleaner: useOwnedCleaner ? OwnedCleaner : null,
                activeReferenceCleaner: useReferenceCleaner ? ReferenceCleaner : null,
                transferMigrator: useMigrator ? Migrator : null,
                policy: policy);
        }

        public ModRegistry Registry { get; }

        public FakeDefinitionRegistry Definitions { get; }

        public StubReferenceProbe Probe { get; }

        public RecordingOwnedResourceCleaner OwnedCleaner { get; }

        public RecordingActiveReferenceCleaner ReferenceCleaner { get; }

        public RecordingTransferMigrator Migrator { get; }

        public ModLifecycleCoordinator Coordinator { get; }

        public ModActivationPlan Activate(
            string modId = "mod.a",
            int definitionCount = 1,
            bool nonDefinition = false)
        {
            ModPackage package = nonDefinition
                ? LifecycleTestSupport.CreateNonDefinitionPackage(modId)
                : LifecycleTestSupport.CreatePackage(modId, definitionCount: definitionCount);
            ModActivationPlan plan = LifecycleTestSupport.PlanFrom(Coordinator, package);
            Result<Unit> register = Registry.Register(plan);
            if (!register.IsSuccess)
            {
                throw new InvalidOperationException("Register failed: " + register.Error.Message);
            }

            Result<Unit> apply = Coordinator.ApplyAtSafePoint(plan);
            if (!apply.IsSuccess)
            {
                throw new InvalidOperationException("Apply failed: " + apply.Error.Message);
            }

            return plan;
        }
    }
}
