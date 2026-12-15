using Gsr.Abstractions.Definitions;
using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Lifecycle;
using Gsr.Abstractions.Results;
using Gsr.Mods.Contracts;
using Gsr.Mods.Runtime;
using Gsr.Rules.Abstractions;
using Xunit;

namespace Gsr.Mods.UnitTests.Lifecycle;

public sealed class ModRegistryLifecycleTests
{
    [Fact]
    public void Register_ValidPlan_StoresRegisteredEntryAtCurrentEpoch()
    {
        ModRegistry registry = new();
        ModActivationPlan plan = ManualPlan("mod.a");

        Result<Unit> result = registry.Register(plan);

        Assert.True(result.IsSuccess);
        Assert.Equal(0, registry.DefinitionEpoch);
        Result<ModRegistryEntry> entry = registry.Get("mod.a");
        Assert.True(entry.IsSuccess);
        Assert.Equal(ModRuntimeState.Registered, entry.Value.State);
        Assert.Equal(plan.ContentHash, entry.Value.ContentHash);
        Assert.Empty(registry.EnumerateActive());
    }

    [Fact]
    public void Register_MultiplePlans_EnumeratesOrdinalByModId()
    {
        ModRegistry registry = new();
        Assert.True(registry.Register(ManualPlan("mod.c")).IsSuccess);
        Assert.True(registry.Register(ManualPlan("mod.a")).IsSuccess);
        Assert.True(registry.Register(ManualPlan("mod.b")).IsSuccess);

        IReadOnlyList<ModRegistryEntry> entries = registry.Enumerate();

        Assert.Equal(new[] { "mod.a", "mod.b", "mod.c" }, entries.Select(static entry => entry.ModId));
    }

    [Fact]
    public void Register_DuplicateModId_ReturnsDuplicateIdentityAndLeavesState()
    {
        ModRegistry registry = new();
        ModActivationPlan plan = ManualPlan("mod.a");
        Assert.True(registry.Register(plan).IsSuccess);
        ModRegistryState before = registry.GetState();

        Result<Unit> result = registry.Register(plan);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.DuplicateIdentity, result.Error.Code);
        Assert.Equal(before, registry.GetState());
        Assert.Equal(0, registry.DefinitionEpoch);
    }

    [Fact]
    public void Register_ExpectedEpochMismatch_ReturnsConcurrencyConflict()
    {
        ModRegistry registry = new();
        ModLifecycleCoordinator coordinator = LifecycleTestSupport.Coordinator(registry);
        ModPackage packageA = LifecycleTestSupport.CreateNonDefinitionPackage("mod.a");
        ModActivationPlan planA = LifecycleTestSupport.PlanFrom(coordinator, packageA);
        Assert.True(registry.Register(planA).IsSuccess);
        Assert.True(coordinator.ApplyAtSafePoint(planA).IsSuccess);
        Assert.Equal(1, registry.DefinitionEpoch);

        ModActivationPlan stalePlan = ManualPlan("mod.b");
        Result<Unit> result = registry.Register(stalePlan);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ConcurrencyConflict, result.Error.Code);
        Assert.Contains(
            ModLifecycleDiagnosticCodes.DefinitionEpochMismatch,
            result.Error.Detail,
            StringComparison.Ordinal);
        Assert.Equal(ErrorCode.NotFound, registry.Get("mod.b").Error.Code);
    }

    [Fact]
    public void Register_MissingDependency_ReturnsValidationFailed()
    {
        ModRegistry registry = new();
        ModActivationPlan plan = ManualPlan("mod.b", dependencies: new[] { "mod.missing" });

        Result<Unit> result = registry.Register(plan);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
        Assert.Empty(registry.Enumerate());
    }

    [Fact]
    public void Register_DisabledDependency_ReturnsInvalidState()
    {
        ModRegistry registry = new();
        ModLifecycleCoordinator coordinator = LifecycleTestSupport.Coordinator(registry);
        ModPackage packageA = LifecycleTestSupport.CreateNonDefinitionPackage("mod.a");
        ModActivationPlan planA = LifecycleTestSupport.PlanFrom(coordinator, packageA);
        Assert.True(registry.Register(planA).IsSuccess);
        Assert.True(coordinator.ApplyAtSafePoint(planA).IsSuccess);
        Assert.True(registry.Disable("mod.a").IsSuccess);
        ModActivationPlan planB = ManualPlan(
            "mod.b",
            expectedEpoch: registry.DefinitionEpoch,
            dependencies: new[] { "mod.a" });

        Result<Unit> result = registry.Register(planB);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.InvalidState, result.Error.Code);
        Assert.Equal(ErrorCode.NotFound, registry.Get("mod.b").Error.Code);
    }

    [Fact]
    public void Register_ValidatedSeededEntry_TransitionsToRegistered()
    {
        ModRegistry registry = new();
        string hash = Hash("mod.a");
        ModRegistryState current = registry.GetState();
        RegistryDelta seed = new RegistryDeltaBuilder()
            .UpsertMod(LifecycleTestSupport.Entry("mod.a", hash, ModRuntimeState.Validated))
            .Build(current)
            .Value;
        Assert.True(registry.ApplyDelta(seed).IsSuccess);
        ModActivationPlan plan = ManualPlan("mod.a");

        Result<Unit> result = registry.Register(plan);

        Assert.True(result.IsSuccess);
        Assert.Equal(ModRuntimeState.Registered, registry.Get("mod.a").Value.State);
        Assert.Equal(0, registry.DefinitionEpoch);
    }

    [Fact]
    public void Register_ValidatedSeededEntryWithDifferentHash_ReturnsValidationFailed()
    {
        ModRegistry registry = new();
        string hash = Hash("mod.a");
        RegistryDelta seed = new RegistryDeltaBuilder()
            .UpsertMod(LifecycleTestSupport.Entry("mod.a", hash, ModRuntimeState.Validated))
            .Build(registry.GetState())
            .Value;
        Assert.True(registry.ApplyDelta(seed).IsSuccess);
        ModActivationPlan plan = ManualPlan("mod.a", hash: Hash("mod.other"));

        Result<Unit> result = registry.Register(plan);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
        Assert.Equal(ModRuntimeState.Validated, registry.Get("mod.a").Value.State);
    }

    [Fact]
    public void Register_DiscoveredSeededEntry_TransitionsToRegistered()
    {
        ModRegistry registry = new();
        string hash = Hash("mod.a");
        RegistryDelta seed = new RegistryDeltaBuilder()
            .UpsertMod(LifecycleTestSupport.Entry("mod.a", hash, ModRuntimeState.Discovered))
            .Build(registry.GetState())
            .Value;
        Assert.True(registry.ApplyDelta(seed).IsSuccess);

        Result<Unit> result = registry.Register(ManualPlan("mod.a"));

        Assert.True(result.IsSuccess);
        Assert.Equal(ModRuntimeState.Registered, registry.Get("mod.a").Value.State);
    }

    [Fact]
    public void Register_AfterUnloaded_ReturnsInvalidStateAndPreservesUnloaded()
    {
        ModRegistry registry = new();
        ModActivationPlan firstPlan = ManualPlan("mod.a");
        Assert.True(registry.Register(firstPlan).IsSuccess);
        RegistryDelta activate = new RegistryDeltaBuilder()
            .UpsertMod(LifecycleTestSupport.Entry(
                "mod.a",
                firstPlan.ContentHash,
                ModRuntimeState.Active))
            .Build(registry.GetState())
            .Value;
        Assert.True(registry.ApplyDelta(activate).IsSuccess);
        RegistryDelta unload = new RegistryDeltaBuilder()
            .UpsertMod(LifecycleTestSupport.Entry(
                "mod.a",
                firstPlan.ContentHash,
                ModRuntimeState.Unloaded))
            .Build(registry.GetState())
            .Value;
        Assert.True(registry.ApplyDelta(unload).IsSuccess);
        Assert.Equal(ModRuntimeState.Unloaded, registry.Get("mod.a").Value.State);
        long epoch = registry.DefinitionEpoch;
        string newHash = LifecycleTestSupport.CreateNonDefinitionPackage("mod.a", version: "2.0.0")
            .Manifest.ContentHash;
        ModActivationPlan plan = ManualPlan("mod.a", hash: newHash, expectedEpoch: epoch);

        Result<Unit> result = registry.Register(plan);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.InvalidState, result.Error.Code);
        Assert.Equal(ModRuntimeState.Unloaded, registry.Get("mod.a").Value.State);
        Assert.Equal(epoch, registry.DefinitionEpoch);
    }

    [Fact]
    public void Disable_ActiveMod_TransitionsDisabledAndIncrementsEpochOnce()
    {
        ModRegistry registry = new();
        ModLifecycleCoordinator coordinator = LifecycleTestSupport.Coordinator(registry);
        ModPackage package = LifecycleTestSupport.CreateNonDefinitionPackage("mod.a");
        ModActivationPlan plan = LifecycleTestSupport.PlanFrom(coordinator, package);
        Assert.True(registry.Register(plan).IsSuccess);
        Assert.True(coordinator.ApplyAtSafePoint(plan).IsSuccess);
        long epoch = registry.DefinitionEpoch;

        Result<Unit> first = registry.Disable("mod.a");
        Result<Unit> second = registry.Disable("mod.a");

        Assert.True(first.IsSuccess);
        Assert.True(second.IsSuccess);
        Assert.Equal(ModRuntimeState.Disabled, registry.Get("mod.a").Value.State);
        Assert.Equal(epoch + 1, registry.DefinitionEpoch);
        Assert.Empty(registry.EnumerateActive());
    }

    [Fact]
    public void Disable_RegisteredMod_ReturnsInvalidState()
    {
        ModRegistry registry = new();
        Assert.True(registry.Register(ManualPlan("mod.a")).IsSuccess);

        Result<Unit> result = registry.Disable("mod.a");

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.InvalidState, result.Error.Code);
        Assert.Equal(ModRuntimeState.Registered, registry.Get("mod.a").Value.State);
        Assert.Equal(0, registry.DefinitionEpoch);
    }

    [Fact]
    public void Disable_UnknownMod_ReturnsNotFound()
    {
        ModRegistry registry = new();

        Result<Unit> result = registry.Disable("mod.missing");

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.NotFound, result.Error.Code);
    }

    [Fact]
    public void Enable_DisabledMod_TransitionsActiveAndIncrementsEpochOnce()
    {
        ModRegistry registry = new();
        ModLifecycleCoordinator coordinator = LifecycleTestSupport.Coordinator(registry);
        ModPackage package = LifecycleTestSupport.CreateNonDefinitionPackage("mod.a");
        ModActivationPlan plan = LifecycleTestSupport.PlanFrom(coordinator, package);
        Assert.True(registry.Register(plan).IsSuccess);
        Assert.True(coordinator.ApplyAtSafePoint(plan).IsSuccess);
        Assert.True(registry.Disable("mod.a").IsSuccess);
        long disabledEpoch = registry.DefinitionEpoch;

        Result<Unit> first = registry.Enable("mod.a");
        Result<Unit> second = registry.Enable("mod.a");

        Assert.True(first.IsSuccess);
        Assert.True(second.IsSuccess);
        Assert.Equal(ModRuntimeState.Active, registry.Get("mod.a").Value.State);
        Assert.Equal(disabledEpoch + 1, registry.DefinitionEpoch);
        Assert.Single(registry.EnumerateActive());
    }

    [Fact]
    public void Enable_RegisteredMod_ReturnsInvalidState()
    {
        ModRegistry registry = new();
        Assert.True(registry.Register(ManualPlan("mod.a")).IsSuccess);

        Result<Unit> result = registry.Enable("mod.a");

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.InvalidState, result.Error.Code);
        Assert.Equal(ModRuntimeState.Registered, registry.Get("mod.a").Value.State);
    }

    [Fact]
    public void Enable_UnknownMod_ReturnsNotFound()
    {
        ModRegistry registry = new();

        Result<Unit> result = registry.Enable("mod.missing");

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.NotFound, result.Error.Code);
    }

    [Fact]
    public void Retire_ActiveMod_TransitionsRetiringAndIncrementsEpochOnce()
    {
        ModRegistry registry = new();
        ModLifecycleCoordinator coordinator = LifecycleTestSupport.Coordinator(registry);
        ModPackage package = LifecycleTestSupport.CreateNonDefinitionPackage("mod.a");
        ModActivationPlan plan = LifecycleTestSupport.PlanFrom(coordinator, package);
        Assert.True(registry.Register(plan).IsSuccess);
        Assert.True(coordinator.ApplyAtSafePoint(plan).IsSuccess);
        long epoch = registry.DefinitionEpoch;

        Result<Unit> first = registry.Retire("mod.a");
        Result<Unit> second = registry.Retire("mod.a");

        Assert.True(first.IsSuccess);
        Assert.True(second.IsSuccess);
        Assert.Equal(ModRuntimeState.Retiring, registry.Get("mod.a").Value.State);
        Assert.Equal(epoch + 1, registry.DefinitionEpoch);
    }

    [Fact]
    public void Retire_RegisteredMod_TransitionsRetiringWithoutEpochChange()
    {
        ModRegistry registry = new();
        Assert.True(registry.Register(ManualPlan("mod.a")).IsSuccess);

        Result<Unit> result = registry.Retire("mod.a");

        Assert.True(result.IsSuccess);
        Assert.Equal(ModRuntimeState.Retiring, registry.Get("mod.a").Value.State);
        Assert.Equal(0, registry.DefinitionEpoch);
    }

    [Fact]
    public void Retire_UnloadedMod_IsIdempotent()
    {
        ModRegistry registry = new();
        ModActivationPlan plan = ManualPlan("mod.a");
        Assert.True(registry.Register(plan).IsSuccess);
        Assert.True(registry.ApplyDelta(new RegistryDeltaBuilder()
            .UpsertMod(LifecycleTestSupport.Entry("mod.a", plan.ContentHash, ModRuntimeState.Unloaded))
            .Build(registry.GetState())
            .Value).IsSuccess);
        long epoch = registry.DefinitionEpoch;

        Result<Unit> result = registry.Retire("mod.a");

        Assert.True(result.IsSuccess);
        Assert.Equal(ModRuntimeState.Unloaded, registry.Get("mod.a").Value.State);
        Assert.Equal(epoch, registry.DefinitionEpoch);
    }

    [Fact]
    public void Retire_UnknownMod_ReturnsNotFound()
    {
        ModRegistry registry = new();

        Result<Unit> result = registry.Retire("mod.missing");

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.NotFound, result.Error.Code);
    }

    [Fact]
    public void Retire_DiscoveredMod_ReturnsInvalidState()
    {
        ModRegistry registry = new();
        string hash = Hash("mod.a");
        Assert.True(registry.ApplyDelta(new RegistryDeltaBuilder()
            .UpsertMod(LifecycleTestSupport.Entry("mod.a", hash, ModRuntimeState.Discovered))
            .Build(registry.GetState())
            .Value).IsSuccess);

        Result<Unit> result = registry.Retire("mod.a");

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.InvalidState, result.Error.Code);
        Assert.Equal(ModRuntimeState.Discovered, registry.Get("mod.a").Value.State);
    }

    [Theory]
    [InlineData("tick")]
    [InlineData("batch")]
    [InlineData("transaction")]
    [InlineData("barrier")]
    public void Register_RuntimeActivityBusy_ReturnsConcurrencyConflict(string activity)
    {
        ControllableExecutionProbe probe = new();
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
                probe.InFlightDefinitionsEpoch = 1;
                break;
        }

        ModRegistry registry = new(new ExecutionSafePointGate(probe));

        Result<Unit> result = registry.Register(ManualPlan("mod.a"));

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ConcurrencyConflict, result.Error.Code);
        Assert.Empty(registry.Enumerate());
        probe.ReleaseAllActivity();
        Assert.True(registry.Register(ManualPlan("mod.a")).IsSuccess);
    }

    [Fact]
    public void Register_CallbackContextBusy_ReturnsInvalidState()
    {
        ControllableExecutionProbe probe = new() { IsInCallback = true };
        ModRegistry registry = new(new ExecutionSafePointGate(probe));

        Result<Unit> result = registry.Register(ManualPlan("mod.a"));

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.InvalidState, result.Error.Code);
        Assert.Contains(
            ModLifecycleDiagnosticCodes.CallbackReentry,
            result.Error.Detail,
            StringComparison.Ordinal);
        Assert.Empty(registry.Enumerate());
    }

    [Fact]
    public void ModRuntimeStateMachine_UndefinedTransition_ReturnsInvalidState()
    {
        Result<ModRuntimeState> result = ModRuntimeStateMachine.Transition(
            ModRuntimeState.Registered,
            ModRuntimeState.Disabled);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.InvalidState, result.Error.Code);
        Assert.Equal(ModRuntimeState.Active, ModRuntimeStateMachine.Transition(
            ModRuntimeState.Registered,
            ModRuntimeState.Active).Value);
        Assert.True(ModRuntimeStateMachine.IsTransitionAllowed(
            ModRuntimeState.Active,
            ModRuntimeState.Retiring));
        Assert.True(ModRuntimeStateMachine.IsTransitionAllowed(
            ModRuntimeState.Retiring,
            ModRuntimeState.Unloaded));
        Assert.False(ModRuntimeStateMachine.IsTransitionAllowed(
            ModRuntimeState.Unloaded,
            ModRuntimeState.Active));
        Assert.False(ModRuntimeStateMachine.IsTransitionAllowed(
            ModRuntimeState.Unloaded,
            ModRuntimeState.Registered));
    }

    [Fact]
    public void DeltaBuilder_DuplicateModUpsert_ReturnsDuplicateIdentity()
    {
        ModRegistryState state = ModRegistryState.Empty;
        ModRegistryEntry entry = LifecycleTestSupport.Entry(
            "mod.a",
            Hash("mod.a"),
            ModRuntimeState.Registered);

        Result<RegistryDelta> result = new RegistryDeltaBuilder()
            .UpsertMod(entry)
            .UpsertMod(entry)
            .Build(state);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.DuplicateIdentity, result.Error.Code);
    }

    [Fact]
    public void DeltaBuilder_InvalidStateTransition_ReturnsInvalidState()
    {
        ModRegistryState state = ModRegistryState.Empty;
        ModRegistryEntry registered = LifecycleTestSupport.Entry(
            "mod.a",
            Hash("mod.a"),
            ModRuntimeState.Registered);
        ModRegistryState seeded = new RegistryDeltaBuilder()
            .UpsertMod(registered)
            .Build(state)
            .Value
            .ApplyTo(state)
            .Value;
        ModRegistryEntry disabled = registered with { State = ModRuntimeState.Disabled };

        Result<RegistryDelta> result = new RegistryDeltaBuilder()
            .UpsertMod(disabled)
            .Build(seeded);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.InvalidState, result.Error.Code);
    }

    [Fact]
    public void DeltaBuilder_NewEntryStartingActive_ReturnsInvalidState()
    {
        Result<RegistryDelta> result = new RegistryDeltaBuilder()
            .UpsertMod(LifecycleTestSupport.Entry(
                "mod.a",
                Hash("mod.a"),
                ModRuntimeState.Active))
            .Build(ModRegistryState.Empty);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.InvalidState, result.Error.Code);
    }

    [Fact]
    public void DeltaBuilder_DependencyReferenceMissing_ReturnsValidationFailed()
    {
        ModRegistryEntry entry = LifecycleTestSupport.Entry(
            "mod.b",
            Hash("mod.b"),
            ModRuntimeState.Registered,
            dependencies: new[] { "mod.missing" });

        Result<RegistryDelta> result = new RegistryDeltaBuilder()
            .UpsertMod(entry)
            .Build(ModRegistryState.Empty);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Fact]
    public void DeltaBuilder_DependencyOrderNotTopological_ReturnsValidationFailed()
    {
        ModRegistryState state = ModRegistryState.Empty;
        ModRegistryEntry a = LifecycleTestSupport.Entry("mod.a", Hash("mod.a"), ModRuntimeState.Registered);
        ModRegistryEntry b = LifecycleTestSupport.Entry(
            "mod.b",
            Hash("mod.b"),
            ModRuntimeState.Registered,
            dependencies: new[] { "mod.a" });
        ModRegistryState seeded = new RegistryDeltaBuilder()
            .UpsertMod(a)
            .UpsertMod(b)
            .Build(state)
            .Value
            .ApplyTo(state)
            .Value;
        ModRegistryEntry c = LifecycleTestSupport.Entry(
            "mod.c",
            Hash("mod.c"),
            ModRuntimeState.Registered,
            dependencies: new[] { "mod.b", "mod.a" });

        Result<RegistryDelta> result = new RegistryDeltaBuilder()
            .UpsertMod(c)
            .Build(seeded);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Fact]
    public void DeltaBuilder_DefinitionOwnerMissing_ReturnsValidationFailed()
    {
        ModDefinitionEntry definition = new(
            new DefinitionRef(
                DefinitionId.Create("mod.a", "item").Value,
                new DefinitionVersion(1, 0, 0),
                "sha256:" + new string('a', 64)),
            "mod.missing");

        Result<RegistryDelta> result = new RegistryDeltaBuilder()
            .AddDefinition(definition)
            .Build(ModRegistryState.Empty);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Fact]
    public void DeltaBuilder_UnloadedModRetainingDefinitions_ReturnsInvalidState()
    {
        ModRegistryState state = ModRegistryState.Empty;
        ModRegistryEntry registered = LifecycleTestSupport.Entry(
            "mod.a",
            Hash("mod.a"),
            ModRuntimeState.Registered);
        ModDefinitionEntry definition = new(
            new DefinitionRef(
                DefinitionId.Create("mod.a", "item").Value,
                new DefinitionVersion(1, 0, 0),
                "sha256:" + new string('a', 64)),
            "mod.a");
        ModRegistryState seeded = new RegistryDeltaBuilder()
            .UpsertMod(registered)
            .Build(state)
            .Value
            .ApplyTo(state)
            .Value;
        ModRegistryState activeWithDefinition = new RegistryDeltaBuilder()
            .UpsertMod(registered with { State = ModRuntimeState.Active })
            .AddDefinition(definition)
            .Build(seeded)
            .Value
            .ApplyTo(seeded)
            .Value;
        Assert.Single(activeWithDefinition.Definitions);

        Result<RegistryDelta> result = new RegistryDeltaBuilder()
            .UpsertMod(registered with { State = ModRuntimeState.Unloaded })
            .Build(activeWithDefinition);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.InvalidState, result.Error.Code);
    }

    [Fact]
    public void DeltaBuilder_DifferentOperationOrder_ProducesIdenticalHashAndContent()
    {
        ModRegistryState state = ModRegistryState.Empty;
        ModRegistryEntry a = LifecycleTestSupport.Entry("mod.a", Hash("mod.a"), ModRuntimeState.Registered);
        ModRegistryEntry b = LifecycleTestSupport.Entry("mod.b", Hash("mod.b"), ModRuntimeState.Registered);

        RegistryDelta first = new RegistryDeltaBuilder()
            .UpsertMod(b)
            .UpsertMod(a)
            .Build(state)
            .Value;
        RegistryDelta second = new RegistryDeltaBuilder()
            .UpsertMod(a)
            .UpsertMod(b)
            .Build(state)
            .Value;

        Assert.Equal(first.DeltaHash, second.DeltaHash);
        Assert.Equal(first, second);
        Assert.Equal(first.TargetDefinitionEpoch, second.TargetDefinitionEpoch);
        Assert.Equal(0, first.DefinitionEpochIncrement);
    }

    [Fact]
    public void RegistryDelta_CollectionsAreReadOnly()
    {
        RegistryDelta delta = new RegistryDeltaBuilder()
            .UpsertMod(LifecycleTestSupport.Entry("mod.a", Hash("mod.a"), ModRuntimeState.Registered))
            .Build(ModRegistryState.Empty)
            .Value;

        Assert.Throws<NotSupportedException>(() =>
            ((IList<ModRegistryEntry>)delta.ModUpserts).Add(
                LifecycleTestSupport.Entry("mod.b", Hash("mod.b"), ModRuntimeState.Registered)));
        Assert.Throws<NotSupportedException>(() =>
            ((IList<string>)delta.ModRemovals).Add("mod.b"));
    }

    [Fact]
    public void DeltaBuilder_ActivationWithDefinitions_IncrementsEpochExactlyOnce()
    {
        ModRegistryState state = ModRegistryState.Empty;
        ModRegistryEntry registered = LifecycleTestSupport.Entry(
            "mod.a",
            Hash("mod.a"),
            ModRuntimeState.Registered);
        ModRegistryState seeded = new RegistryDeltaBuilder()
            .UpsertMod(registered)
            .Build(state)
            .Value
            .ApplyTo(state)
            .Value;
        ModDefinitionEntry definition = new(
            new DefinitionRef(
                DefinitionId.Create("mod.a", "item").Value,
                new DefinitionVersion(1, 0, 0),
                "sha256:" + new string('b', 64)),
            "mod.a");

        Result<RegistryDelta> result = new RegistryDeltaBuilder()
            .UpsertMod(registered with { State = ModRuntimeState.Active })
            .AddDefinition(definition)
            .Build(seeded);

        Assert.True(result.IsSuccess);
        Assert.Equal(1, result.Value.DefinitionEpochIncrement);
        ModRegistryState applied = result.Value.ApplyTo(seeded).Value;
        Assert.Equal(1, applied.DefinitionEpoch);
        Assert.Single(applied.Definitions);
    }

    [Fact]
    public void DeltaBuilder_DefinitionRemoval_IncrementsEpochExactlyOnce()
    {
        ModRegistryState state = ModRegistryState.Empty;
        ModRegistryEntry registered = LifecycleTestSupport.Entry(
            "mod.a",
            Hash("mod.a"),
            ModRuntimeState.Registered);
        ModDefinitionEntry definition = new(
            new DefinitionRef(
                DefinitionId.Create("mod.a", "item").Value,
                new DefinitionVersion(1, 0, 0),
                "sha256:" + new string('c', 64)),
            "mod.a");
        ModRegistryState seeded = new RegistryDeltaBuilder()
            .UpsertMod(registered)
            .Build(state)
            .Value
            .ApplyTo(state)
            .Value;
        ModRegistryState active = new RegistryDeltaBuilder()
            .UpsertMod(registered with { State = ModRuntimeState.Active })
            .AddDefinition(definition)
            .Build(seeded)
            .Value
            .ApplyTo(seeded)
            .Value;
        Assert.Equal(1, active.DefinitionEpoch);

        Result<RegistryDelta> result = new RegistryDeltaBuilder()
            .UpsertMod(registered with { State = ModRuntimeState.Unloaded })
            .RemoveDefinition(definition.Reference)
            .Build(active);

        Assert.True(result.IsSuccess);
        Assert.Equal(1, result.Value.DefinitionEpochIncrement);
        ModRegistryState applied = result.Value.ApplyTo(active).Value;
        Assert.Equal(2, applied.DefinitionEpoch);
        Assert.Empty(applied.Definitions);
    }

    [Fact]
    public void ApplyDelta_StaleDelta_ReturnsConcurrencyConflictAndLeavesState()
    {
        ModRegistry registry = new();
        ModLifecycleCoordinator coordinator = LifecycleTestSupport.Coordinator(registry);
        ModPackage packageA = LifecycleTestSupport.CreateNonDefinitionPackage("mod.a");
        ModActivationPlan planA = LifecycleTestSupport.PlanFrom(coordinator, packageA);
        Assert.True(registry.Register(planA).IsSuccess);
        Assert.True(coordinator.ApplyAtSafePoint(planA).IsSuccess);
        ModRegistryState beforeDelta = registry.GetState();
        RegistryDelta delta = new RegistryDeltaBuilder()
            .UpsertMod(LifecycleTestSupport.Entry("mod.b", Hash("mod.b"), ModRuntimeState.Registered))
            .Build(beforeDelta)
            .Value;
        // Registering a mod does not change the epoch, but disabling mod.a does.
        Assert.True(registry.Disable("mod.a").IsSuccess);
        ModRegistryState afterDisable = registry.GetState();

        Result<Unit> result = registry.ApplyDelta(delta);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ConcurrencyConflict, result.Error.Code);
        Assert.Equal(afterDisable, registry.GetState());
    }

    [Fact]
    public void ApplyDelta_MultiModActivation_IsAtomicAndIncrementsEpochOnce()
    {
        ModRegistry registry = new();
        ModActivationPlan planA = ManualPlan("mod.a");
        ModActivationPlan planB = ManualPlan("mod.b", dependencies: new[] { "mod.a" });
        Assert.True(registry.Register(planA).IsSuccess);
        Assert.True(registry.Register(planB).IsSuccess);
        ModRegistryState state = registry.GetState();

        RegistryDelta delta = new RegistryDeltaBuilder()
            .UpsertMod(LifecycleTestSupport.Entry("mod.a", planA.ContentHash, ModRuntimeState.Active))
            .UpsertMod(LifecycleTestSupport.Entry(
                "mod.b",
                planB.ContentHash,
                ModRuntimeState.Active,
                dependencies: new[] { "mod.a" }))
            .Build(state)
            .Value;
        Assert.Equal(1, delta.DefinitionEpochIncrement);

        Result<Unit> result = registry.ApplyDelta(delta);

        Assert.True(result.IsSuccess);
        Assert.Equal(1, registry.DefinitionEpoch);
        Assert.Equal(ModRuntimeState.Active, registry.Get("mod.a").Value.State);
        Assert.Equal(ModRuntimeState.Active, registry.Get("mod.b").Value.State);
        Assert.Equal(2, registry.EnumerateActive().Count);
    }

    [Fact]
    public void ApplyDelta_MultiModDeltaWithInvalidSecondEntry_AppliesNothing()
    {
        ModRegistry registry = new();
        ModRegistryState state = registry.GetState();
        ModRegistryEntry valid = LifecycleTestSupport.Entry("mod.a", Hash("mod.a"), ModRuntimeState.Registered);
        ModRegistryEntry invalid = LifecycleTestSupport.Entry(
            "mod.b",
            Hash("mod.b"),
            ModRuntimeState.Registered,
            dependencies: new[] { "mod.missing" });

        Result<RegistryDelta> build = new RegistryDeltaBuilder()
            .UpsertMod(valid)
            .UpsertMod(invalid)
            .Build(state);

        Assert.False(build.IsSuccess);
        Assert.Empty(registry.Enumerate());
        Assert.Equal(0, registry.DefinitionEpoch);
    }

    [Fact]
    public void DeltaApplyTo_ValidDelta_ReturnsNewStateWithoutMutatingCurrent()
    {
        ModRegistryState current = ModRegistryState.Empty;
        ModRegistryEntry entry = LifecycleTestSupport.Entry("mod.a", Hash("mod.a"), ModRuntimeState.Registered);
        RegistryDelta delta = new RegistryDeltaBuilder().UpsertMod(entry).Build(current).Value;

        Result<ModRegistryState> result = delta.ApplyTo(current);

        Assert.True(result.IsSuccess);
        Assert.Empty(current.Entries);
        Assert.Single(result.Value.Entries);
        Assert.Equal(0, result.Value.DefinitionEpoch);
    }

    [Fact]
    public void ApplyAtSafePoint_ConcurrentSamePlan_OneSuccessAndSingleEpochIncrement()
    {
        ModRegistry registry = new();
        ModLifecycleCoordinator coordinator = LifecycleTestSupport.Coordinator(registry);
        ModPackage package = LifecycleTestSupport.CreateNonDefinitionPackage("mod.a");
        ModActivationPlan plan = LifecycleTestSupport.PlanFrom(coordinator, package);
        Assert.True(registry.Register(plan).IsSuccess);
        Result<Unit>[] results = new Result<Unit>[8];

        Parallel.For(0, results.Length, index =>
        {
            results[index] = coordinator.ApplyAtSafePoint(plan);
        });

        Assert.Equal(1, results.Count(static result => result.IsSuccess));
        Assert.Equal(1, registry.DefinitionEpoch);
        Assert.Equal(ModRuntimeState.Active, registry.Get("mod.a").Value.State);
        Assert.All(
            results.Where(static result => !result.IsSuccess),
            static result => Assert.Equal(ErrorCode.ConcurrencyConflict, result.Error.Code));
    }

    [Fact]
    public void Register_ConcurrentDistinctPlans_AllSucceedInDeterministicOrder()
    {
        ModRegistry registry = new();
        const int count = 16;
        Result<Unit>[] results = new Result<Unit>[count];

        Parallel.For(0, count, index =>
        {
            string modId = "mod." + index.ToString(System.Globalization.CultureInfo.InvariantCulture);
            results[index] = registry.Register(ManualPlan(modId));
        });

        Assert.All(results, static result => Assert.True(result.IsSuccess));
        Assert.Equal(0, registry.DefinitionEpoch);
        string[] expected = Enumerable.Range(0, count)
            .Select(static index => "mod." + index.ToString(System.Globalization.CultureInfo.InvariantCulture))
            .OrderBy(static id => id, StringComparer.Ordinal)
            .ToArray();
        Assert.Equal(expected, registry.Enumerate().Select(static entry => entry.ModId));
    }

    [Fact]
    public void Enable_ConcurrentCalls_TransitionsOnceAndEpochIncrementsOnce()
    {
        ModRegistry registry = new();
        ModLifecycleCoordinator coordinator = LifecycleTestSupport.Coordinator(registry);
        ModPackage package = LifecycleTestSupport.CreateNonDefinitionPackage("mod.a");
        ModActivationPlan plan = LifecycleTestSupport.PlanFrom(coordinator, package);
        Assert.True(registry.Register(plan).IsSuccess);
        Assert.True(coordinator.ApplyAtSafePoint(plan).IsSuccess);
        Assert.True(registry.Disable("mod.a").IsSuccess);
        Assert.Equal(2, registry.DefinitionEpoch);
        Result<Unit>[] results = new Result<Unit>[8];

        Parallel.For(0, results.Length, index =>
        {
            results[index] = registry.Enable("mod.a");
        });

        Assert.All(results, static result => Assert.True(result.IsSuccess));
        Assert.Equal(ModRuntimeState.Active, registry.Get("mod.a").Value.State);
        Assert.Equal(3, registry.DefinitionEpoch);
    }

    [Fact]
    public void Disable_ConcurrentCalls_TransitionsOnceAndEpochIncrementsOnce()
    {
        ModRegistry registry = new();
        ModLifecycleCoordinator coordinator = LifecycleTestSupport.Coordinator(registry);
        ModPackage package = LifecycleTestSupport.CreateNonDefinitionPackage("mod.a");
        ModActivationPlan plan = LifecycleTestSupport.PlanFrom(coordinator, package);
        Assert.True(registry.Register(plan).IsSuccess);
        Assert.True(coordinator.ApplyAtSafePoint(plan).IsSuccess);
        Result<Unit>[] results = new Result<Unit>[8];

        Parallel.For(0, results.Length, index =>
        {
            results[index] = registry.Disable("mod.a");
        });

        Assert.All(results, static result => Assert.True(result.IsSuccess));
        Assert.Equal(ModRuntimeState.Disabled, registry.Get("mod.a").Value.State);
        Assert.Equal(2, registry.DefinitionEpoch);
    }

    private static ModActivationPlan ManualPlan(
        string modId,
        string? hash = null,
        long expectedEpoch = 0,
        IReadOnlyList<string>? dependencies = null,
        IReadOnlyList<CapabilityGrant>? grants = null)
    {
        return LifecycleTestSupport.CreateManualPlan(
            modId,
            hash ?? Hash(modId),
            expectedEpoch,
            dependencies,
            grants);
    }

    private static string Hash(string modId)
        => LifecycleTestSupport.CreateNonDefinitionPackage(modId).Manifest.ContentHash;
}
