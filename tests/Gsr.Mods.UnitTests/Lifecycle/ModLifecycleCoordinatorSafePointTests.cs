using Gsr.Abstractions.Definitions;
using Gsr.Abstractions.Results;
using Gsr.Mods.Contracts;
using Gsr.Mods.Runtime;
using Xunit;

namespace Gsr.Mods.UnitTests.Lifecycle;

public sealed class ModLifecycleCoordinatorSafePointTests
{
    [Fact]
    public void ApplyAtSafePoint_ValidModWithDefinitions_ActivatesAtomicallyAndIncrementsEpochOnce()
    {
        ModRegistry registry = new();
        FakeDefinitionRegistry definitions = new();
        ModLifecycleCoordinator coordinator = LifecycleTestSupport.Coordinator(
            registry,
            definitionRegistry: definitions);
        ModPackage package = LifecycleTestSupport.CreatePackage("mod.a", definitionCount: 2);
        ModActivationPlan plan = LifecycleTestSupport.PlanFrom(coordinator, package);
        Assert.True(registry.Register(plan).IsSuccess);
        ModRegistryState before = registry.GetState();

        Result<Unit> result = coordinator.ApplyAtSafePoint(plan);

        Assert.True(result.IsSuccess);
        Assert.Equal(ModRuntimeState.Active, registry.Get("mod.a").Value.State);
        Assert.Equal(1, registry.DefinitionEpoch);
        Assert.Equal(1, registry.GetState().DefinitionEpoch);
        Assert.Equal(2, registry.GetState().Definitions.Count);
        Assert.Equal(2, definitions.ActiveCount);
        Assert.Equal(2, definitions.RegisterCalls.Count);
        ModRegistryState oldState = registry.GetState(0).Value;
        Assert.Equal(before, oldState);
        Assert.Equal(ModRuntimeState.Registered, oldState.FindEntry("mod.a").Value.State);
        Assert.Empty(oldState.Definitions);
    }

    [Fact]
    public void ApplyAtSafePoint_PlanEpochMismatch_ReturnsConcurrencyConflictWithoutApplying()
    {
        ModRegistry registry = new();
        FakeDefinitionRegistry definitions = new();
        ModLifecycleCoordinator coordinator = LifecycleTestSupport.Coordinator(
            registry,
            definitionRegistry: definitions);
        ModPackage packageB = LifecycleTestSupport.CreatePackage("mod.b");
        ModActivationPlan planB = LifecycleTestSupport.PlanFrom(coordinator, packageB);
        Assert.True(registry.Register(planB).IsSuccess);
        ModPackage packageA = LifecycleTestSupport.CreateNonDefinitionPackage("mod.a");
        ModActivationPlan planA = LifecycleTestSupport.PlanFrom(coordinator, packageA);
        Assert.True(registry.Register(planA).IsSuccess);
        Assert.True(coordinator.ApplyAtSafePoint(planA).IsSuccess);
        Assert.Equal(1, registry.DefinitionEpoch);

        Result<Unit> result = coordinator.ApplyAtSafePoint(planB);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ConcurrencyConflict, result.Error.Code);
        Assert.Equal(ModRuntimeState.Registered, registry.Get("mod.b").Value.State);
        Assert.Equal(1, registry.DefinitionEpoch);
        Assert.Empty(definitions.RegisterCalls);
    }

    [Fact]
    public void ApplyAtSafePoint_UnregisteredPlan_ReturnsNotFound()
    {
        ModRegistry registry = new();
        ModLifecycleCoordinator coordinator = LifecycleTestSupport.Coordinator(
            registry,
            definitionRegistry: new FakeDefinitionRegistry());
        ModActivationPlan plan = LifecycleTestSupport.PlanFrom(
            coordinator,
            LifecycleTestSupport.CreatePackage("mod.a"));

        Result<Unit> result = coordinator.ApplyAtSafePoint(plan);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.NotFound, result.Error.Code);
        Assert.Empty(registry.Enumerate());
    }

    [Fact]
    public void ApplyAtSafePoint_DependencyNotActive_ReturnsInvalidState()
    {
        ModRegistry registry = new();
        ModLifecycleCoordinator coordinator = LifecycleTestSupport.Coordinator(registry);
        ModPackage packageA = LifecycleTestSupport.CreateNonDefinitionPackage("mod.a");
        ModActivationPlan planA = LifecycleTestSupport.PlanFrom(coordinator, packageA);
        Assert.True(registry.Register(planA).IsSuccess);
        ModPackage packageB = LifecycleTestSupport.CreateNonDefinitionPackage(
            "mod.b",
            dependencies: new[] { LifecycleTestSupport.DependsOn("mod.a") });
        ModActivationPlan planB = LifecycleTestSupport.PlanFrom(coordinator, packageB);
        Assert.True(registry.Register(planB).IsSuccess);

        Result<Unit> result = coordinator.ApplyAtSafePoint(planB);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.InvalidState, result.Error.Code);
        Assert.Contains(
            ModLifecycleDiagnosticCodes.DependencyNotActive,
            result.Error.Detail,
            StringComparison.Ordinal);
        Assert.Equal(ModRuntimeState.Registered, registry.Get("mod.b").Value.State);
        Assert.Equal(0, registry.DefinitionEpoch);
    }

    [Fact]
    public void ApplyAtSafePoint_HashMismatch_ReturnsValidationFailed()
    {
        ModRegistry registry = new();
        ModLifecycleCoordinator coordinator = LifecycleTestSupport.Coordinator(registry);
        ModPackage package = LifecycleTestSupport.CreateNonDefinitionPackage("mod.a");
        ModActivationPlan plan = LifecycleTestSupport.PlanFrom(coordinator, package);
        Assert.True(registry.Register(plan).IsSuccess);
        string otherHash = LifecycleTestSupport.CreateNonDefinitionPackage("mod.a", version: "2.0.0")
            .Manifest.ContentHash;
        ModActivationPlan conflictingPlan = LifecycleTestSupport.CreateManualPlan(
            "mod.a",
            otherHash,
            expectedEpoch: 0);

        Result<Unit> result = coordinator.ApplyAtSafePoint(conflictingPlan);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
        Assert.Contains(
            ModDiagnosticCodes.ContentHashMismatch,
            result.Error.Detail,
            StringComparison.Ordinal);
        Assert.Equal(ModRuntimeState.Registered, registry.Get("mod.a").Value.State);
    }

    [Fact]
    public void ApplyAtSafePoint_DeniedGrant_ReturnsPermissionDenied()
    {
        ModRegistry registry = new();
        ModLifecycleCoordinator coordinator = LifecycleTestSupport.Coordinator(registry);
        string hash = LifecycleTestSupport.CreateNonDefinitionPackage("mod.a").Manifest.ContentHash;
        ModActivationPlan plan = LifecycleTestSupport.CreateManualPlan(
            "mod.a",
            hash,
            grants: new[] { new CapabilityGrant("query.read", false, "host") });
        Assert.True(registry.Register(plan).IsSuccess);

        Result<Unit> result = coordinator.ApplyAtSafePoint(plan);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.PermissionDenied, result.Error.Code);
        Assert.Contains(
            ModDiagnosticCodes.CapabilityDenied,
            result.Error.Detail,
            StringComparison.Ordinal);
        Assert.Equal(ModRuntimeState.Registered, registry.Get("mod.a").Value.State);
    }

    [Fact]
    public void ApplyAtSafePoint_UnknownGrantCapability_ReturnsPermissionDenied()
    {
        ModRegistry registry = new();
        ModLifecycleCoordinator coordinator = LifecycleTestSupport.Coordinator(registry);
        string hash = LifecycleTestSupport.CreateNonDefinitionPackage("mod.a").Manifest.ContentHash;
        ModActivationPlan plan = LifecycleTestSupport.CreateManualPlan(
            "mod.a",
            hash,
            grants: new[] { new CapabilityGrant("query.unknown.read", true, "host") });
        Assert.True(registry.Register(plan).IsSuccess);

        Result<Unit> result = coordinator.ApplyAtSafePoint(plan);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.PermissionDenied, result.Error.Code);
        Assert.Contains(
            ModDiagnosticCodes.UnknownCapability,
            result.Error.Detail,
            StringComparison.Ordinal);
        Assert.Equal(ModRuntimeState.Registered, registry.Get("mod.a").Value.State);
    }

    [Fact]
    public void ApplyAtSafePoint_UntrustedGrantAuthority_ReturnsPermissionDenied()
    {
        ModRegistry registry = new();
        ModLifecycleCoordinator coordinator = LifecycleTestSupport.Coordinator(registry);
        string hash = LifecycleTestSupport.CreateNonDefinitionPackage("mod.a").Manifest.ContentHash;
        ModActivationPlan plan = LifecycleTestSupport.CreateManualPlan(
            "mod.a",
            hash,
            grants: new[] { new CapabilityGrant("query.read", true, "other.authority") });
        Assert.True(registry.Register(plan).IsSuccess);

        Result<Unit> result = coordinator.ApplyAtSafePoint(plan);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.PermissionDenied, result.Error.Code);
        Assert.Contains(
            ModDiagnosticCodes.UntrustedGrantAuthority,
            result.Error.Detail,
            StringComparison.Ordinal);
        Assert.Equal(ModRuntimeState.Registered, registry.Get("mod.a").Value.State);
    }

    [Fact]
    public void ApplyAtSafePoint_GrantsDifferFromValidatedPackage_ReturnsValidationFailed()
    {
        ModRegistry registry = new();
        ModHostCapabilityPolicy policy = LifecycleTestSupport.CreatePolicy(
            known: new[] { "query.read" },
            grants: new[] { new CapabilityGrant("query.read", true, "host") });
        ModLifecycleCoordinator coordinator = LifecycleTestSupport.Coordinator(registry, policy: policy);
        ModPackage package = LifecycleTestSupport.CreateNonDefinitionPackage(
            "mod.a",
            requestedCapabilities: new[] { "query.read" });
        ModActivationPlan validatedPlan = LifecycleTestSupport.PlanFrom(coordinator, package);
        ModActivationPlan tamperedPlan = LifecycleTestSupport.CreateManualPlan(
            "mod.a",
            validatedPlan.ContentHash,
            expectedEpoch: validatedPlan.ExpectedDefinitionEpoch,
            grants: Array.Empty<CapabilityGrant>());
        Assert.True(registry.Register(tamperedPlan).IsSuccess);

        Result<Unit> result = coordinator.ApplyAtSafePoint(tamperedPlan);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
        Assert.Contains(
            ModLifecycleDiagnosticCodes.InvalidGrant,
            result.Error.Detail,
            StringComparison.Ordinal);
        Assert.Equal(ModRuntimeState.Registered, registry.Get("mod.a").Value.State);
    }

    [Fact]
    public void ApplyAtSafePoint_DefinitionRegistrationFailure_RollsBackDefinitionsAndAllowsRetry()
    {
        ModRegistry registry = new();
        FakeDefinitionRegistry definitions = new();
        bool failSecond = true;
        definitions.RegisterHandler = definition =>
        {
            if (failSecond && definition.Reference.Id.Name.EndsWith("item1", StringComparison.Ordinal))
            {
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.DomainRejected,
                    "Injected definition registration failure."));
            }

            return definitions.Store(definition);
        };
        ModLifecycleCoordinator coordinator = LifecycleTestSupport.Coordinator(
            registry,
            definitionRegistry: definitions);
        ModPackage package = LifecycleTestSupport.CreatePackage("mod.a", definitionCount: 2);
        ModActivationPlan plan = LifecycleTestSupport.PlanFrom(coordinator, package);
        Assert.True(registry.Register(plan).IsSuccess);

        Result<Unit> first = coordinator.ApplyAtSafePoint(plan);

        Assert.False(first.IsSuccess);
        Assert.Equal(ErrorCode.DomainRejected, first.Error.Code);
        Assert.Contains(
            ModLifecycleDiagnosticCodes.DefinitionRegistrationFailed,
            first.Error.Detail,
            StringComparison.Ordinal);
        Assert.Equal(ModRuntimeState.Registered, registry.Get("mod.a").Value.State);
        Assert.Equal(0, registry.DefinitionEpoch);
        Assert.Empty(registry.GetState().Definitions);
        Assert.Equal(0, definitions.ActiveCount);
        Assert.Single(definitions.RetireCalls);
        failSecond = false;

        Result<Unit> retry = coordinator.ApplyAtSafePoint(plan);

        Assert.True(retry.IsSuccess);
        Assert.Equal(ModRuntimeState.Active, registry.Get("mod.a").Value.State);
        Assert.Equal(1, registry.DefinitionEpoch);
        Assert.Equal(2, registry.GetState().Definitions.Count);
        Assert.Equal(2, definitions.ActiveCount);
    }

    [Fact]
    public void ApplyAtSafePoint_DefinitionConflictWithExistingContent_ReturnsValidationFailed()
    {
        ModRegistry registry = new();
        FakeDefinitionRegistry definitions = new();
        definitions.GetHandler = reference => Result<DefinitionRecord>.Success(new DefinitionRecord(
            reference,
            new Gsr.Abstractions.Serialization.SchemaId("mod.other.schema"),
            1,
            "mod.other",
            true,
            new ReadOnlyMemory<byte>(new byte[] { 9, 9, 9 })));
        ModLifecycleCoordinator coordinator = LifecycleTestSupport.Coordinator(
            registry,
            definitionRegistry: definitions);
        ModActivationPlan plan = LifecycleTestSupport.PlanFrom(
            coordinator,
            LifecycleTestSupport.CreatePackage("mod.a"));
        Assert.True(registry.Register(plan).IsSuccess);

        Result<Unit> result = coordinator.ApplyAtSafePoint(plan);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
        Assert.Contains(
            ModLifecycleDiagnosticCodes.DefinitionConflict,
            result.Error.Detail,
            StringComparison.Ordinal);
        Assert.Empty(definitions.RegisterCalls);
        Assert.Equal(ModRuntimeState.Registered, registry.Get("mod.a").Value.State);
        Assert.Equal(0, registry.DefinitionEpoch);
    }

    [Fact]
    public void ApplyAtSafePoint_MissingDefinitionRegistryPort_ReturnsDomainRejected()
    {
        ModRegistry registry = new();
        ModLifecycleCoordinator coordinator = LifecycleTestSupport.Coordinator(registry);
        ModActivationPlan plan = LifecycleTestSupport.PlanFrom(
            coordinator,
            LifecycleTestSupport.CreatePackage("mod.a"));
        Assert.True(registry.Register(plan).IsSuccess);

        Result<Unit> result = coordinator.ApplyAtSafePoint(plan);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.DomainRejected, result.Error.Code);
        Assert.Contains(
            ModLifecycleDiagnosticCodes.DefinitionRegistryMissing,
            result.Error.Detail,
            StringComparison.Ordinal);
        Assert.Equal(ModRuntimeState.Registered, registry.Get("mod.a").Value.State);
        Assert.Equal(0, registry.DefinitionEpoch);
    }

    [Fact]
    public void ApplyAtSafePoint_DeltaCommitFailure_RollsBackDefinitionRegistration()
    {
        ControllableExecutionProbe registryProbe = new();
        ControllableExecutionProbe coordinatorProbe = new();
        ModRegistry registry = new(new ExecutionSafePointGate(registryProbe));
        FakeDefinitionRegistry definitions = new();
        definitions.RegisterHandler = definition =>
        {
            ModRegistryState current = registry.GetState();
            Result<ModRegistryEntry> entry = current.FindEntry("mod.a");
            RegistryDelta retirement = new RegistryDeltaBuilder()
                .UpsertMod(entry.Value with { State = ModRuntimeState.Retiring })
                .Build(current)
                .Value;
            Result<Unit> applied = registry.ApplyDelta(retirement);
            return applied.IsSuccess
                ? definitions.Store(definition)
                : applied;
        };
        ModLifecycleCoordinator coordinator = LifecycleTestSupport.Coordinator(
            registry,
            definitionRegistry: definitions,
            safePointGate: new ExecutionSafePointGate(coordinatorProbe));
        ModActivationPlan plan = LifecycleTestSupport.PlanFrom(
            coordinator,
            LifecycleTestSupport.CreatePackage("mod.a"));
        Assert.True(registry.Register(plan).IsSuccess);

        Result<Unit> result = coordinator.ApplyAtSafePoint(plan);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.InvalidState, result.Error.Code);
        Assert.Contains(
            ModLifecycleDiagnosticCodes.DeltaApplyFailed,
            result.Error.Detail,
            StringComparison.Ordinal);
        Assert.Equal(ModRuntimeState.Retiring, registry.Get("mod.a").Value.State);
        Assert.Equal(0, registry.DefinitionEpoch);
        Assert.Empty(registry.GetState().Definitions);
        Assert.Equal(0, definitions.ActiveCount);
    }

    [Fact]
    public void ApplyAtSafePoint_AfterActivationOldPlan_ReturnsConcurrencyConflict()
    {
        ModRegistry registry = new();
        ModLifecycleCoordinator coordinator = LifecycleTestSupport.Coordinator(
            registry,
            definitionRegistry: new FakeDefinitionRegistry());
        ModPackage packageA = LifecycleTestSupport.CreatePackage("mod.a");
        ModActivationPlan planA = LifecycleTestSupport.PlanFrom(coordinator, packageA);
        ModPackage packageB = LifecycleTestSupport.CreateNonDefinitionPackage("mod.b");
        ModActivationPlan planB = LifecycleTestSupport.PlanFrom(coordinator, packageB);
        Assert.Equal(0, planA.ExpectedDefinitionEpoch);
        Assert.Equal(0, planB.ExpectedDefinitionEpoch);
        Assert.True(registry.Register(planA).IsSuccess);
        Assert.True(registry.Register(planB).IsSuccess);
        Assert.True(coordinator.ApplyAtSafePoint(planA).IsSuccess);
        Assert.Equal(1, registry.DefinitionEpoch);

        Result<Unit> reapply = coordinator.ApplyAtSafePoint(planA);
        Result<Unit> oldEpoch = coordinator.ApplyAtSafePoint(planB);

        Assert.False(reapply.IsSuccess);
        Assert.Equal(ErrorCode.ConcurrencyConflict, reapply.Error.Code);
        Assert.False(oldEpoch.IsSuccess);
        Assert.Equal(ErrorCode.ConcurrencyConflict, oldEpoch.Error.Code);
        Assert.Equal(ModRuntimeState.Registered, registry.Get("mod.b").Value.State);
        Assert.Equal(1, registry.DefinitionEpoch);
    }

    [Theory]
    [InlineData("tick")]
    [InlineData("batch")]
    [InlineData("transaction")]
    [InlineData("barrier")]
    public void ApplyAtSafePoint_BusyRuntimeActivity_ReturnsConcurrencyConflictWithoutSideEffects(string activity)
    {
        ControllableExecutionProbe probe = new();
        ModRegistry registry = new(new ExecutionSafePointGate(probe));
        FakeDefinitionRegistry definitions = new();
        ModLifecycleCoordinator coordinator = LifecycleTestSupport.Coordinator(
            registry,
            definitionRegistry: definitions);
        ModActivationPlan plan = LifecycleTestSupport.PlanFrom(
            coordinator,
            LifecycleTestSupport.CreatePackage("mod.a"));
        Assert.True(registry.Register(plan).IsSuccess);
        switch (activity)
        {
            case "tick":
                probe.IsTickExecuting = true;
                break;
            case "batch":
                probe.HasActiveActionBatch = true;
                probe.ActiveBatchCount = 1;
                break;
            case "transaction":
                probe.HasActiveDomainTransaction = true;
                break;
            default:
                probe.InFlightDefinitionsEpoch = 0;
                break;
        }

        Result<Unit> result = coordinator.ApplyAtSafePoint(plan);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ConcurrencyConflict, result.Error.Code);
        Assert.Equal(ModRuntimeState.Registered, registry.Get("mod.a").Value.State);
        Assert.Equal(0, registry.DefinitionEpoch);
        Assert.Empty(definitions.RegisterCalls);
        probe.ReleaseAllActivity();
        Assert.True(coordinator.ApplyAtSafePoint(plan).IsSuccess);
    }

    [Fact]
    public void ApplyAtSafePoint_CallbackContext_ReturnsInvalidState()
    {
        ControllableExecutionProbe probe = new();
        ModRegistry registry = new(new ExecutionSafePointGate(probe));
        FakeDefinitionRegistry definitions = new();
        ModLifecycleCoordinator coordinator = LifecycleTestSupport.Coordinator(
            registry,
            definitionRegistry: definitions);
        ModActivationPlan plan = LifecycleTestSupport.PlanFrom(
            coordinator,
            LifecycleTestSupport.CreatePackage("mod.a"));
        Assert.True(registry.Register(plan).IsSuccess);
        probe.IsInCallback = true;

        Result<Unit> result = coordinator.ApplyAtSafePoint(plan);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.InvalidState, result.Error.Code);
        Assert.Contains(
            ModLifecycleDiagnosticCodes.CallbackReentry,
            result.Error.Detail,
            StringComparison.Ordinal);
        Assert.Equal(ModRuntimeState.Registered, registry.Get("mod.a").Value.State);
        Assert.Empty(definitions.RegisterCalls);
    }

    [Fact]
    public void ApplyAtSafePoint_CallbackReentry_RejectedAndOuterFailsCleanly()
    {
        ModRegistry registry = new();
        FakeDefinitionRegistry definitions = new();
        ModActivationPlan? planA = null;
        ModActivationPlan? planB = null;
        ModLifecycleCoordinator? coordinator = null;
        definitions.RegisterHandler = _ =>
        {
            return coordinator!.ApplyAtSafePoint(planB!);
        };
        coordinator = LifecycleTestSupport.Coordinator(
            registry,
            definitionRegistry: definitions);
        planA = LifecycleTestSupport.PlanFrom(
            coordinator,
            LifecycleTestSupport.CreatePackage("mod.a"));
        planB = LifecycleTestSupport.PlanFrom(
            coordinator,
            LifecycleTestSupport.CreateNonDefinitionPackage("mod.b"));
        Assert.True(registry.Register(planA).IsSuccess);
        Assert.True(registry.Register(planB).IsSuccess);

        Result<Unit> result = coordinator.ApplyAtSafePoint(planA);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.InvalidState, result.Error.Code);
        Assert.Contains(
            ModLifecycleDiagnosticCodes.CallbackReentry,
            result.Error.Detail,
            StringComparison.Ordinal);
        Assert.Equal(ModRuntimeState.Registered, registry.Get("mod.a").Value.State);
        Assert.Equal(ModRuntimeState.Registered, registry.Get("mod.b").Value.State);
        Assert.Equal(0, registry.DefinitionEpoch);
        Assert.Equal(0, definitions.ActiveCount);
    }

    [Fact]
    public void WaitForBatchBarrier_BusyBarrier_ReturnsConcurrencyConflictThenSucceeds()
    {
        ControllableExecutionProbe probe = new();
        ModRegistry registry = new(new ExecutionSafePointGate(probe));
        ModLifecycleCoordinator coordinator = LifecycleTestSupport.Coordinator(registry);
        probe.SetActiveBatch(1);

        Result<Unit> busy = coordinator.WaitForBatchBarrier();

        Assert.False(busy.IsSuccess);
        Assert.Equal(ErrorCode.ConcurrencyConflict, busy.Error.Code);
        probe.ReleaseAllActivity();
        Result<Unit> released = coordinator.WaitForBatchBarrier();
        Assert.True(released.IsSuccess);
    }

    [Fact]
    public void OldEpochBatchInFlight_RetainsOldViewAndRejectsStalePlans()
    {
        ControllableExecutionProbe probe = new();
        ModRegistry registry = new(new ExecutionSafePointGate(probe));
        FakeDefinitionRegistry definitions = new();
        ModLifecycleCoordinator coordinator = LifecycleTestSupport.Coordinator(
            registry,
            definitionRegistry: definitions);
        ModPackage packageA = LifecycleTestSupport.CreatePackage("mod.a", definitionCount: 1);
        ModActivationPlan planA = LifecycleTestSupport.PlanFrom(coordinator, packageA);
        Assert.True(registry.Register(planA).IsSuccess);
        Assert.True(coordinator.ApplyAtSafePoint(planA).IsSuccess);
        Assert.Equal(1, registry.DefinitionEpoch);
        ModPackage packageB = LifecycleTestSupport.CreatePackage("mod.b", definitionCount: 2);
        ModActivationPlan planB = LifecycleTestSupport.PlanFrom(coordinator, packageB);
        Assert.True(registry.Register(planB).IsSuccess);
        probe.SetActiveBatch(1);

        Result<Unit> applyBusy = coordinator.ApplyAtSafePoint(planB);
        ModPackage packageC = LifecycleTestSupport.CreateNonDefinitionPackage("mod.c");
        Result<Unit> validateC = coordinator.ValidateAndPlan(
            packageC,
            out ModActivationPlan? planC,
            out IReadOnlyList<ModValidationDiagnostic> diagnostics);
        Result<Unit> registerWhileBusy = registry.Register(planC!);

        Assert.False(applyBusy.IsSuccess);
        Assert.Equal(ErrorCode.ConcurrencyConflict, applyBusy.Error.Code);
        Assert.True(validateC.IsSuccess);
        Assert.Empty(diagnostics);
        Assert.Equal(1, planC!.ExpectedDefinitionEpoch);
        Assert.False(registerWhileBusy.IsSuccess);
        Assert.Equal(ErrorCode.ConcurrencyConflict, registerWhileBusy.Error.Code);
        Assert.Equal(ModRuntimeState.Registered, registry.Get("mod.b").Value.State);
        Assert.Equal(ErrorCode.NotFound, registry.Get("mod.c").Error.Code);
        ModRegistryState oldView = registry.GetState(1).Value;
        Assert.Equal(1, oldView.DefinitionEpoch);
        Assert.Equal(ModRuntimeState.Active, oldView.FindEntry("mod.a").Value.State);
        Assert.Equal(ModRuntimeState.Registered, oldView.FindEntry("mod.b").Value.State);
        Assert.Single(oldView.Definitions);
        probe.ReleaseAllActivity();

        Result<Unit> applied = coordinator.ApplyAtSafePoint(planB);

        Assert.True(applied.IsSuccess);
        Assert.Equal(2, registry.DefinitionEpoch);
        ModRegistryState epochOne = registry.GetState(1).Value;
        Assert.Equal(1, epochOne.DefinitionEpoch);
        Assert.Single(epochOne.Definitions);
        Assert.Equal(ModRuntimeState.Registered, epochOne.FindEntry("mod.b").Value.State);
        ModRegistryState epochTwo = registry.GetState(2).Value;
        Assert.Equal(2, epochTwo.DefinitionEpoch);
        Assert.Equal(3, epochTwo.Definitions.Count);
        Assert.Equal(ModRuntimeState.Active, epochTwo.FindEntry("mod.b").Value.State);
        Result<Unit> staleRegister = registry.Register(planC!);
        Assert.False(staleRegister.IsSuccess);
        Assert.Equal(ErrorCode.ConcurrencyConflict, staleRegister.Error.Code);
        Result<Unit> revalidate = coordinator.ValidateAndPlan(
            packageC,
            out ModActivationPlan? freshPlanC,
            out IReadOnlyList<ModValidationDiagnostic> freshDiagnostics);
        Assert.True(revalidate.IsSuccess);
        Assert.Empty(freshDiagnostics);
        Assert.Equal(2, freshPlanC!.ExpectedDefinitionEpoch);
        Assert.True(registry.Register(freshPlanC).IsSuccess);
        Assert.True(coordinator.ApplyAtSafePoint(freshPlanC).IsSuccess);
        Assert.Equal(3, registry.DefinitionEpoch);
    }

    [Fact]
    public void DisableEnable_ActiveModWithDefinitions_TogglesActiveViewWithoutReRegisteringDefinitions()
    {
        ModRegistry registry = new();
        FakeDefinitionRegistry definitions = new();
        ModLifecycleCoordinator coordinator = LifecycleTestSupport.Coordinator(
            registry,
            definitionRegistry: definitions);
        ModPackage package = LifecycleTestSupport.CreatePackage("mod.a", definitionCount: 2);
        ModActivationPlan plan = LifecycleTestSupport.PlanFrom(coordinator, package);
        Assert.True(registry.Register(plan).IsSuccess);
        Assert.True(coordinator.ApplyAtSafePoint(plan).IsSuccess);
        Assert.Equal(2, definitions.RegisterCalls.Count);

        Result<Unit> disable = registry.Disable("mod.a");
        Assert.True(disable.IsSuccess);
        Assert.Equal(ModRuntimeState.Disabled, registry.Get("mod.a").Value.State);
        Assert.Empty(registry.EnumerateActive());
        Assert.Equal(2, registry.DefinitionEpoch);
        Assert.Equal(2, definitions.ActiveCount);
        Assert.Equal(2, registry.GetState().Definitions.Count);
        Result<Unit> enable = registry.Enable("mod.a");
        Assert.True(enable.IsSuccess);
        Assert.Equal(ModRuntimeState.Active, registry.Get("mod.a").Value.State);
        Assert.Single(registry.EnumerateActive());
        Assert.Equal(3, registry.DefinitionEpoch);
        Assert.Equal(2, definitions.RegisterCalls.Count);
    }

    [Fact]
    public void UnloadAtSafePoint_BusyRuntimeActivity_ReturnsConcurrencyConflictWithoutInspection()
    {
        ControllableExecutionProbe probe = new();
        ModRegistry registry = new(new ExecutionSafePointGate(probe));
        StubReferenceProbe referenceProbe = new();
        ModLifecycleCoordinator coordinator = LifecycleTestSupport.Coordinator(
            registry,
            referenceProbe: referenceProbe);
        ModActivationPlan plan = LifecycleTestSupport.PlanFrom(
            coordinator,
            LifecycleTestSupport.CreateNonDefinitionPackage("mod.a"));
        Assert.True(registry.Register(plan).IsSuccess);
        Assert.True(coordinator.ApplyAtSafePoint(plan).IsSuccess);
        probe.SetActiveBatch(1);

        Result<Unit> result = coordinator.UnloadAtSafePoint("mod.a");

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ConcurrencyConflict, result.Error.Code);
        Assert.Equal(0, referenceProbe.InspectCount);
        Assert.Equal(ModRuntimeState.Active, registry.Get("mod.a").Value.State);
        probe.ReleaseAllActivity();
        Result<Unit> released = coordinator.UnloadAtSafePoint("mod.a");
        Assert.True(released.IsSuccess);
        Assert.Equal(ModRuntimeState.Unloaded, registry.Get("mod.a").Value.State);
    }

}
