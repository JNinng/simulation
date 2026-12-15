using Gsr.Abstractions.Results;
using Gsr.Abstractions.Serialization;
using Gsr.Mods.Contracts;
using Gsr.Mods.Runtime;
using Gsr.Mods.UnitTests.Manifest;
using Xunit;

namespace Gsr.Mods.UnitTests.Lifecycle;

public sealed class ModActivationPlanTests
{
    [Fact]
    public void ValidateAndPlan_ValidPackage_ReturnsPlanWithCurrentEpochAndHash()
    {
        ModPackage package = LifecycleTestSupport.CreatePackage("mod.a");
        ModRegistry registry = new();
        ModLifecycleCoordinator coordinator = LifecycleTestSupport.Coordinator(registry);

        Result<Unit> result = coordinator.ValidateAndPlan(
            package,
            out ModActivationPlan? plan,
            out IReadOnlyList<ModValidationDiagnostic> diagnostics);

        Assert.True(result.IsSuccess);
        Assert.NotNull(plan);
        Assert.Empty(diagnostics);
        Assert.Equal("mod.a", plan.ModId);
        Assert.Equal(package.Manifest.ContentHash, plan.ContentHash);
        Assert.Equal(0, plan.ExpectedDefinitionEpoch);
        Assert.Empty(plan.DependencyOrder);
        Assert.Empty(plan.Grants);
    }

    [Fact]
    public void ValidateAndPlan_ValidPackage_DoesNotMutateRegistry()
    {
        ModPackage package = LifecycleTestSupport.CreatePackage("mod.a");
        ModRegistry registry = new();
        ModLifecycleCoordinator coordinator = LifecycleTestSupport.Coordinator(registry);

        Result<Unit> result = coordinator.ValidateAndPlan(
            package,
            out _,
            out _);

        Assert.True(result.IsSuccess);
        Assert.Equal(0, registry.DefinitionEpoch);
        Assert.Empty(registry.Enumerate());
        Assert.Empty(registry.GetState().Definitions);
    }

    [Fact]
    public void ValidateAndPlan_AuthorizedCapabilities_ReturnsSortedHostGrants()
    {
        ModPackage package = LifecycleTestSupport.CreatePackage(
            "mod.a",
            requestedCapabilities: new[] { "query.zeta.read", "query.alpha.read" });
        ModHostCapabilityPolicy policy = LifecycleTestSupport.CreatePolicy(
            known: new[] { "query.zeta.read", "query.alpha.read" },
            grants: new[]
            {
                new CapabilityGrant("query.alpha.read", true, "host"),
                new CapabilityGrant("query.zeta.read", true, "host"),
            });
        ModRegistry registry = new();
        ModLifecycleCoordinator coordinator = LifecycleTestSupport.Coordinator(registry, policy: policy);

        Result<Unit> result = coordinator.ValidateAndPlan(
            package,
            out ModActivationPlan? plan,
            out IReadOnlyList<ModValidationDiagnostic> diagnostics);

        Assert.True(result.IsSuccess);
        Assert.NotNull(plan);
        Assert.Empty(diagnostics);
        Assert.Equal(
            new[]
            {
                new CapabilityGrant("query.alpha.read", true, "host"),
                new CapabilityGrant("query.zeta.read", true, "host"),
            },
            plan.Grants);
    }

    [Fact]
    public void ValidateAndPlan_DeniedCapability_ReturnsCapabilityDeniedDiagnostic()
    {
        ModPackage package = LifecycleTestSupport.CreatePackage(
            "mod.a",
            requestedCapabilities: new[] { "query.spatial.read" });
        ModHostCapabilityPolicy policy = LifecycleTestSupport.CreatePolicy(
            known: new[] { "query.spatial.read" });
        ModRegistry registry = new();
        ModLifecycleCoordinator coordinator = LifecycleTestSupport.Coordinator(registry, policy: policy);

        Result<Unit> result = coordinator.ValidateAndPlan(
            package,
            out ModActivationPlan? plan,
            out IReadOnlyList<ModValidationDiagnostic> diagnostics);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
        Assert.Null(plan);
        ModValidationDiagnostic diagnostic = Assert.Single(diagnostics);
        Assert.Equal(ModDiagnosticCodes.CapabilityDenied, diagnostic.Code);
        Assert.Equal("mod.a", diagnostic.RelatedModId);
    }

    [Fact]
    public void ValidateAndPlan_UnknownCapability_ReturnsUnknownCapabilityDiagnostic()
    {
        ModPackage package = LifecycleTestSupport.CreateNonDefinitionPackage(
            "mod.a",
            requestedCapabilities: new[] { "query.unknown.read" });
        ModRegistry registry = new();
        ModLifecycleCoordinator coordinator = LifecycleTestSupport.Coordinator(registry);

        Result<Unit> result = coordinator.ValidateAndPlan(
            package,
            out ModActivationPlan? plan,
            out IReadOnlyList<ModValidationDiagnostic> diagnostics);

        Assert.False(result.IsSuccess);
        Assert.Null(plan);
        ModValidationDiagnostic diagnostic = Assert.Single(diagnostics);
        Assert.Equal(ModDiagnosticCodes.UnknownCapability, diagnostic.Code);
        Assert.Equal("mod.a", diagnostic.RelatedModId);
    }

    [Fact]
    public void ValidateAndPlan_L2SandboxTrust_ReturnsUnsupportedTrustLevelDiagnostic()
    {
        ModPackage package = LifecycleTestSupport.CreatePackage(
            "mod.a",
            trustLevel: ModTrustLevel.L2Sandbox);
        ModRegistry registry = new();
        ModLifecycleCoordinator coordinator = LifecycleTestSupport.Coordinator(registry);

        Result<Unit> result = coordinator.ValidateAndPlan(
            package,
            out ModActivationPlan? plan,
            out IReadOnlyList<ModValidationDiagnostic> diagnostics);

        Assert.False(result.IsSuccess);
        Assert.Null(plan);
        Assert.Equal(ModDiagnosticCodes.UnsupportedTrustLevel, Assert.Single(diagnostics).Code);
    }

    [Fact]
    public void ValidateAndPlan_L3TrustedAssemblyTrust_ReturnsTrustedAssemblyNotApprovedDiagnostic()
    {
        ModPackage package = LifecycleTestSupport.CreatePackage(
            "mod.a",
            trustLevel: ModTrustLevel.L3TrustedAssembly);
        ModRegistry registry = new();
        ModLifecycleCoordinator coordinator = LifecycleTestSupport.Coordinator(registry);

        Result<Unit> result = coordinator.ValidateAndPlan(
            package,
            out ModActivationPlan? plan,
            out IReadOnlyList<ModValidationDiagnostic> diagnostics);

        Assert.False(result.IsSuccess);
        Assert.Null(plan);
        Assert.Equal(ModDiagnosticCodes.TrustedAssemblyNotApproved, Assert.Single(diagnostics).Code);
    }

    [Fact]
    public void ValidateAndPlan_ContentHashMismatch_ReturnsContentHashMismatchDiagnostic()
    {
        ModManifest manifest = ModTestFixtures.CreateManifest(modId: "mod.a");
        ModPackage package = ModTestFixtures.CreatePackage(
            manifest: manifest,
            contentHashOverride: "sha256:" + new string('0', 64));
        ModRegistry registry = new();
        ModLifecycleCoordinator coordinator = LifecycleTestSupport.Coordinator(registry);

        Result<Unit> result = coordinator.ValidateAndPlan(
            package,
            out ModActivationPlan? plan,
            out IReadOnlyList<ModValidationDiagnostic> diagnostics);

        Assert.False(result.IsSuccess);
        Assert.Null(plan);
        Assert.Contains(
            diagnostics,
            static diagnostic => diagnostic.Code == ModDiagnosticCodes.ContentHashMismatch);
    }

    [Fact]
    public void ValidateAndPlan_NullPackage_ReturnsInvalidPackageDiagnostic()
    {
        ModRegistry registry = new();
        ModLifecycleCoordinator coordinator = LifecycleTestSupport.Coordinator(registry);

        Result<Unit> result = coordinator.ValidateAndPlan(
            null!,
            out ModActivationPlan? plan,
            out IReadOnlyList<ModValidationDiagnostic> diagnostics);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
        Assert.Null(plan);
        Assert.Equal(ModDiagnosticCodes.InvalidPackage, Assert.Single(diagnostics).Code);
    }

    [Fact]
    public void ValidateAndPlan_MissingRequiredDependency_ReturnsMissingDependencyDiagnostic()
    {
        ModPackage package = LifecycleTestSupport.CreatePackage(
            "mod.a",
            dependencies: new[] { LifecycleTestSupport.DependsOn("mod.missing") });
        ModRegistry registry = new();
        ModLifecycleCoordinator coordinator = LifecycleTestSupport.Coordinator(registry);

        Result<Unit> result = coordinator.ValidateAndPlan(
            package,
            out ModActivationPlan? plan,
            out IReadOnlyList<ModValidationDiagnostic> diagnostics);

        Assert.False(result.IsSuccess);
        Assert.Null(plan);
        ModValidationDiagnostic diagnostic = Assert.Single(diagnostics);
        Assert.Equal(ModDiagnosticCodes.MissingDependency, diagnostic.Code);
        Assert.Equal("mod.a", diagnostic.RelatedModId);
        Assert.Contains("mod.missing", diagnostic.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ValidateAndPlan_OptionalMissingDependency_SucceedsWithoutDependencyOrder()
    {
        ModPackage package = LifecycleTestSupport.CreatePackage(
            "mod.a",
            dependencies: new[] { LifecycleTestSupport.DependsOn("mod.optional", optional: true) });
        ModRegistry registry = new();
        ModLifecycleCoordinator coordinator = LifecycleTestSupport.Coordinator(registry);

        Result<Unit> result = coordinator.ValidateAndPlan(
            package,
            out ModActivationPlan? plan,
            out IReadOnlyList<ModValidationDiagnostic> diagnostics);

        Assert.True(result.IsSuccess);
        Assert.NotNull(plan);
        Assert.Empty(diagnostics);
        Assert.Empty(plan.DependencyOrder);
    }

    [Fact]
    public void ValidateAndPlan_RegisteredDependency_IncludesDependencyInOrder()
    {
        ModRegistry registry = new();
        ModLifecycleCoordinator coordinator = LifecycleTestSupport.Coordinator(registry);
        ModActivationPlan planA = LifecycleTestSupport.PlanFrom(
            coordinator,
            LifecycleTestSupport.CreatePackage("mod.a"));
        Assert.True(registry.Register(planA).IsSuccess);
        ModPackage packageB = LifecycleTestSupport.CreatePackage(
            "mod.b",
            dependencies: new[] { LifecycleTestSupport.DependsOn("mod.a") });

        Result<Unit> result = coordinator.ValidateAndPlan(
            packageB,
            out ModActivationPlan? plan,
            out IReadOnlyList<ModValidationDiagnostic> diagnostics);

        Assert.True(result.IsSuccess);
        Assert.NotNull(plan);
        Assert.Empty(diagnostics);
        Assert.Equal(new[] { "mod.a" }, plan.DependencyOrder);
    }

    [Fact]
    public void ValidateAndPlan_TransitiveDependencyChain_OrdersDependenciesBeforeDependents()
    {
        ModRegistry registry = new();
        ModLifecycleCoordinator coordinator = LifecycleTestSupport.Coordinator(registry);
        ModActivationPlan planA = LifecycleTestSupport.PlanFrom(
            coordinator,
            LifecycleTestSupport.CreatePackage("mod.a"));
        Assert.True(registry.Register(planA).IsSuccess);
        ModActivationPlan planB = LifecycleTestSupport.PlanFrom(
            coordinator,
            LifecycleTestSupport.CreatePackage(
                "mod.b",
                dependencies: new[] { LifecycleTestSupport.DependsOn("mod.a") }));
        Assert.True(registry.Register(planB).IsSuccess);
        ModPackage packageC = LifecycleTestSupport.CreatePackage(
            "mod.c",
            dependencies: new[] { LifecycleTestSupport.DependsOn("mod.b") });

        Result<Unit> result = coordinator.ValidateAndPlan(
            packageC,
            out ModActivationPlan? plan,
            out IReadOnlyList<ModValidationDiagnostic> diagnostics);

        Assert.True(result.IsSuccess);
        Assert.NotNull(plan);
        Assert.Empty(diagnostics);
        Assert.Equal(new[] { "mod.a", "mod.b" }, plan.DependencyOrder);
    }

    [Fact]
    public void ValidateAndPlan_UnorderedDirectDependencies_ReturnsDeterministicOrdinalOrder()
    {
        ModRegistry registry = new();
        ModLifecycleCoordinator coordinator = LifecycleTestSupport.Coordinator(registry);
        Assert.True(registry.Register(LifecycleTestSupport.PlanFrom(
            coordinator,
            LifecycleTestSupport.CreatePackage("mod.a"))).IsSuccess);
        Assert.True(registry.Register(LifecycleTestSupport.PlanFrom(
            coordinator,
            LifecycleTestSupport.CreatePackage("mod.b"))).IsSuccess);
        ModPackage packageC = LifecycleTestSupport.CreatePackage(
            "mod.c",
            dependencies: new[]
            {
                LifecycleTestSupport.DependsOn("mod.b"),
                LifecycleTestSupport.DependsOn("mod.a"),
            });

        Result<Unit> result = coordinator.ValidateAndPlan(
            packageC,
            out ModActivationPlan? plan,
            out _);

        Assert.True(result.IsSuccess);
        Assert.Equal(new[] { "mod.a", "mod.b" }, plan!.DependencyOrder);
    }

    [Fact]
    public void ValidateAndPlan_DisabledDependency_ReturnsDependencyNotActiveDiagnostic()
    {
        ModRegistry disabledRegistry = new();
        ModLifecycleCoordinator disabledCoordinator = LifecycleTestSupport.Coordinator(disabledRegistry);
        ModPackage packageA = LifecycleTestSupport.CreateNonDefinitionPackage("mod.a");
        ModActivationPlan disabledPlanA = LifecycleTestSupport.PlanFrom(disabledCoordinator, packageA);
        Assert.True(disabledRegistry.Register(disabledPlanA).IsSuccess);
        Assert.True(disabledCoordinator.ApplyAtSafePoint(disabledPlanA).IsSuccess);
        Assert.True(disabledRegistry.Disable("mod.a").IsSuccess);
        ModPackage packageB = LifecycleTestSupport.CreatePackage(
            "mod.b",
            dependencies: new[] { LifecycleTestSupport.DependsOn("mod.a") });

        Result<Unit> result = disabledCoordinator.ValidateAndPlan(
            packageB,
            out ModActivationPlan? plan,
            out IReadOnlyList<ModValidationDiagnostic> diagnostics);

        Assert.False(result.IsSuccess);
        Assert.Null(plan);
        ModValidationDiagnostic diagnostic = Assert.Single(diagnostics);
        Assert.Equal(ModLifecycleDiagnosticCodes.DependencyNotActive, diagnostic.Code);
        Assert.Equal("mod.b", diagnostic.RelatedModId);
    }

    [Fact]
    public void ValidateAndPlan_DependencyVersionConflict_ReturnsVersionConflictDiagnostic()
    {
        ModRegistry registry = new();
        ModLifecycleCoordinator coordinator = LifecycleTestSupport.Coordinator(registry);
        ModActivationPlan planA = LifecycleTestSupport.PlanFrom(
            coordinator,
            LifecycleTestSupport.CreatePackage("mod.a", version: "1.0.0"));
        Assert.True(registry.Register(planA).IsSuccess);
        ModPackage packageB = LifecycleTestSupport.CreatePackage(
            "mod.b",
            version: "1.0.0",
            dependencies: new[] { LifecycleTestSupport.DependsOn("mod.a", ">=2.0.0 <3.0.0") });

        Result<Unit> result = coordinator.ValidateAndPlan(
            packageB,
            out ModActivationPlan? plan,
            out IReadOnlyList<ModValidationDiagnostic> diagnostics);

        Assert.False(result.IsSuccess);
        Assert.Null(plan);
        ModValidationDiagnostic diagnostic = Assert.Single(diagnostics);
        Assert.Equal(ModDiagnosticCodes.VersionConflict, diagnostic.Code);
        Assert.Equal("mod.b", diagnostic.RelatedModId);
    }

    [Fact]
    public void ValidateAndPlan_DuplicateDependency_ReturnsDuplicateDependencyDiagnostic()
    {
        ModPackage package = LifecycleTestSupport.CreatePackage(
            "mod.a",
            dependencies: new[]
            {
                LifecycleTestSupport.DependsOn("mod.b"),
                LifecycleTestSupport.DependsOn("mod.b"),
            });
        ModRegistry registry = new();
        ModLifecycleCoordinator coordinator = LifecycleTestSupport.Coordinator(registry);

        Result<Unit> result = coordinator.ValidateAndPlan(
            package,
            out ModActivationPlan? plan,
            out IReadOnlyList<ModValidationDiagnostic> diagnostics);

        Assert.False(result.IsSuccess);
        Assert.Null(plan);
        Assert.Contains(
            diagnostics,
            static diagnostic => diagnostic.Code == ModDiagnosticCodes.DuplicateDependency);
    }

    [Fact]
    public void ValidateAndPlan_SelfDependency_ReturnsSelfDependencyDiagnostic()
    {
        ModPackage package = LifecycleTestSupport.CreatePackage(
            "mod.a",
            dependencies: new[] { LifecycleTestSupport.DependsOn("mod.a") });
        ModRegistry registry = new();
        ModLifecycleCoordinator coordinator = LifecycleTestSupport.Coordinator(registry);

        Result<Unit> result = coordinator.ValidateAndPlan(
            package,
            out ModActivationPlan? plan,
            out IReadOnlyList<ModValidationDiagnostic> diagnostics);

        Assert.False(result.IsSuccess);
        Assert.Null(plan);
        Assert.Contains(
            diagnostics,
            static diagnostic => diagnostic.Code == ModDiagnosticCodes.SelfDependency);
    }

    [Fact]
    public void ValidateAndPlan_MultipleInvalidFields_ReturnsStableSortedDiagnostics()
    {
        ModPackage package = LifecycleTestSupport.CreatePackage(
            "mod.a",
            trustLevel: ModTrustLevel.L2Sandbox,
            requestedCapabilities: new[] { "query.unknown.read" });
        ModRegistry registry = new();
        ModLifecycleCoordinator coordinator = LifecycleTestSupport.Coordinator(registry);

        Result<Unit> first = coordinator.ValidateAndPlan(
            package,
            out ModActivationPlan? firstPlan,
            out IReadOnlyList<ModValidationDiagnostic> firstDiagnostics);
        Result<Unit> second = coordinator.ValidateAndPlan(
            package,
            out ModActivationPlan? secondPlan,
            out IReadOnlyList<ModValidationDiagnostic> secondDiagnostics);

        Assert.False(first.IsSuccess);
        Assert.False(second.IsSuccess);
        Assert.Null(firstPlan);
        Assert.Null(secondPlan);
        Assert.True(firstDiagnostics.Count >= 2);
        Assert.Equal(firstDiagnostics, secondDiagnostics);
        for (int index = 1; index < firstDiagnostics.Count; index++)
        {
            string[] left = { firstDiagnostics[index - 1].Code, firstDiagnostics[index - 1].RelatedModId ?? string.Empty };
            string[] right = { firstDiagnostics[index].Code, firstDiagnostics[index].RelatedModId ?? string.Empty };
            bool ordered = string.CompareOrdinal(left[0], right[0]) < 0 ||
                (string.CompareOrdinal(left[0], right[0]) == 0 &&
                    string.CompareOrdinal(left[1], right[1]) <= 0);
            Assert.True(ordered);
        }
    }

    [Fact]
    public void ValidateAndPlan_PackageAfterActivation_ReturnsNewEpoch()
    {
        ModRegistry registry = new();
        ModLifecycleCoordinator coordinator = LifecycleTestSupport.Coordinator(registry);
        ModPackage packageA = LifecycleTestSupport.CreateNonDefinitionPackage("mod.a");
        ModActivationPlan planA = LifecycleTestSupport.PlanFrom(coordinator, packageA);
        Assert.True(registry.Register(planA).IsSuccess);
        Assert.True(coordinator.ApplyAtSafePoint(planA).IsSuccess);

        Result<Unit> result = coordinator.ValidateAndPlan(
            LifecycleTestSupport.CreatePackage("mod.b"),
            out ModActivationPlan? plan,
            out IReadOnlyList<ModValidationDiagnostic> diagnostics);

        Assert.True(result.IsSuccess);
        Assert.Empty(diagnostics);
        Assert.Equal(1, plan!.ExpectedDefinitionEpoch);
    }

    [Fact]
    public void ModActivationPlan_MutatingInputLists_DoesNotChangePlan()
    {
        List<string> dependencies = new() { "mod.a" };
        List<CapabilityGrant> grants = new() { new CapabilityGrant("query.read", true, "host") };
        ModActivationPlan plan = new("mod.b", HashFor("mod.b"), 3, dependencies, grants);

        dependencies.Add("mod.c");
        grants.Add(new CapabilityGrant("query.write", true, "host"));

        Assert.Equal(new[] { "mod.a" }, plan.DependencyOrder);
        Assert.Equal(new[] { new CapabilityGrant("query.read", true, "host") }, plan.Grants);
        Assert.Throws<NotSupportedException>(() =>
            ((IList<string>)plan.DependencyOrder).Add("mod.c"));
        Assert.Throws<NotSupportedException>(() =>
            ((IList<CapabilityGrant>)plan.Grants).Add(new CapabilityGrant("query.write", true, "host")));
    }

    [Fact]
    public void ModActivationPlanValidator_InvalidPlanFields_ReturnsValidationFailed()
    {
        string hash = HashFor("mod.a");
        ModActivationPlan[] invalidPlans =
        {
            new("Mod.A", hash, 0, Array.Empty<string>(), Array.Empty<CapabilityGrant>()),
            new("mod.a", "not-a-hash", 0, Array.Empty<string>(), Array.Empty<CapabilityGrant>()),
            new("mod.a", hash, -1, Array.Empty<string>(), Array.Empty<CapabilityGrant>()),
            new("mod.a", hash, 0, new[] { "mod.a" }, Array.Empty<CapabilityGrant>()),
            new("mod.a", hash, 0, new[] { "mod.b", "mod.b" }, Array.Empty<CapabilityGrant>()),
            new(
                "mod.a",
                hash,
                0,
                Array.Empty<string>(),
                new[] { new CapabilityGrant("query.read", true, "host"), new CapabilityGrant("query.read", true, "host") }),
        };

        foreach (ModActivationPlan plan in invalidPlans)
        {
            Result<Unit> result = ModActivationPlanValidator.Validate(plan);
            Assert.False(result.IsSuccess);
            Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
        }
    }

    [Fact]
    public void Register_InvalidPlan_ReturnsValidationFailedAndLeavesRegistryEmpty()
    {
        ModRegistry registry = new();
        ModActivationPlan plan = new(
            "mod.a",
            "invalid",
            0,
            Array.Empty<string>(),
            Array.Empty<CapabilityGrant>());

        Result<Unit> result = registry.Register(plan);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
        Assert.Empty(registry.Enumerate());
        Assert.Equal(0, registry.DefinitionEpoch);
    }

    private static string HashFor(string modId)
        => LifecycleTestSupport.CreatePackage(modId).Manifest.ContentHash;
}
