using Gsr.Abstractions.Serialization;
using Gsr.Mods.Contracts;
using Gsr.Mods.Runtime;
using Xunit;

namespace Gsr.Mods.UnitTests.Manifest;

public sealed class DependencyResolverTests
{
    [Fact]
    public void Resolve_LinearDependencyChain_OrdersDependenciesBeforeDependents()
    {
        ModPackage modA = CreateMod("mod.a");
        ModPackage modB = CreateMod("mod.b", dependencies: new[] { DependsOn("mod.a") });
        ModPackage modC = CreateMod("mod.c", dependencies: new[] { DependsOn("mod.b") });
        DependencyResolver resolver = new();

        ModResolutionResult result = resolver.Resolve(
            new[] { modC, modA, modB },
            ModTestFixtures.HostApiVersion,
            ModTestFixtures.EmptyPolicy());

        Assert.True(result.IsSuccess);
        Assert.Equal(new[] { "mod.a", "mod.b", "mod.c" }, OrderedModIds(result));
    }

    [Fact]
    public void Resolve_IndependentMods_OrdersByModIdOrdinal()
    {
        ModPackage modB = CreateMod("mod.b");
        ModPackage modA = CreateMod("mod.a");
        ModPackage modC = CreateMod("mod.c");
        DependencyResolver resolver = new();

        ModResolutionResult result = resolver.Resolve(
            new[] { modB, modC, modA },
            ModTestFixtures.HostApiVersion,
            ModTestFixtures.EmptyPolicy());

        Assert.True(result.IsSuccess);
        Assert.Equal(new[] { "mod.a", "mod.b", "mod.c" }, OrderedModIds(result));
    }

    [Fact]
    public void Resolve_InputOrderPermutations_ProducesIdenticalPlanAndHash()
    {
        ModPackage modA = CreateMod("mod.a");
        ModPackage modB = CreateMod("mod.b", dependencies: new[] { DependsOn("mod.a") });
        ModPackage modC = CreateMod("mod.c");
        ModPackage modD = CreateMod(
            "mod.d",
            dependencies: new[] { DependsOn("mod.b"), DependsOn("mod.c") });
        DependencyResolver resolver = new();
        ModPackage[][] inputs =
        {
            new[] { modA, modB, modC, modD },
            new[] { modD, modC, modB, modA },
            new[] { modC, modA, modD, modB },
            new[] { modB, modD, modA, modC },
        };

        ModResolutionResult baseline = resolver.Resolve(
            inputs[0],
            ModTestFixtures.HostApiVersion,
            ModTestFixtures.EmptyPolicy());

        Assert.True(baseline.IsSuccess);
        Assert.Equal(new[] { "mod.a", "mod.b", "mod.c", "mod.d" }, OrderedModIds(baseline));
        for (int index = 1; index < inputs.Length; index++)
        {
            ModResolutionResult current = resolver.Resolve(
                inputs[index],
                ModTestFixtures.HostApiVersion,
                ModTestFixtures.EmptyPolicy());
            Assert.True(current.IsSuccess);
            Assert.Equal(baseline.Plan, current.Plan);
            Assert.Equal(baseline.Plan!.PlanHash, current.Plan!.PlanHash);
            Assert.Equal(OrderedModIds(baseline), OrderedModIds(current));
        }
    }

    [Fact]
    public void Resolve_ManifestOverload_OrdersManifestsWithNullPackages()
    {
        ModManifest modA = ModTestFixtures.CreateManifest(modId: "mod.a");
        ModManifest modB = ModTestFixtures.CreateManifest(
            modId: "mod.b",
            dependencies: new[] { DependsOn("mod.a") });
        DependencyResolver resolver = new();

        ModResolutionResult result = resolver.Resolve(
            new[] { modB, modA },
            ModTestFixtures.HostApiVersion,
            ModTestFixtures.EmptyPolicy());

        Assert.True(result.IsSuccess);
        Assert.Equal(new[] { "mod.a", "mod.b" }, OrderedModIds(result));
        Assert.All(result.Plan!.Mods, mod => Assert.Null(mod.Package));
    }

    [Fact]
    public void Resolve_MissingRequiredDependency_ReturnsMissingDependencyWithoutPlan()
    {
        ModPackage package = CreateMod("mod.a", dependencies: new[] { DependsOn("mod.missing") });
        DependencyResolver resolver = new();

        ModResolutionResult result = resolver.Resolve(
            new[] { package },
            ModTestFixtures.HostApiVersion,
            ModTestFixtures.EmptyPolicy());

        Assert.False(result.IsSuccess);
        Assert.Null(result.Plan);
        ModValidationDiagnostic diagnostic = Assert.Single(result.Diagnostics);
        Assert.Equal(ModDiagnosticCodes.MissingDependency, diagnostic.Code);
        Assert.Equal("mod.a", diagnostic.RelatedModId);
        Assert.Contains("mod.missing", diagnostic.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Resolve_MultipleMissingDependencies_ReturnsCompleteSortedDiagnostics()
    {
        ModPackage modB = CreateMod("mod.b", dependencies: new[] { DependsOn("mod.missing-b") });
        ModPackage modA = CreateMod("mod.a", dependencies: new[] { DependsOn("mod.missing-a") });
        DependencyResolver resolver = new();

        ModResolutionResult result = resolver.Resolve(
            new[] { modB, modA },
            ModTestFixtures.HostApiVersion,
            ModTestFixtures.EmptyPolicy());

        Assert.False(result.IsSuccess);
        Assert.Null(result.Plan);
        Assert.Equal(2, result.Diagnostics.Count);
        Assert.Equal(ModDiagnosticCodes.MissingDependency, result.Diagnostics[0].Code);
        Assert.Equal(ModDiagnosticCodes.MissingDependency, result.Diagnostics[1].Code);
        Assert.Equal("mod.a", result.Diagnostics[0].RelatedModId);
        Assert.Equal("mod.b", result.Diagnostics[1].RelatedModId);
    }

    [Fact]
    public void Resolve_MissingOptionalDependency_ReturnsSuccessWithOptionalDiagnostic()
    {
        ModPackage package = CreateMod(
            "mod.a",
            dependencies: new[] { DependsOn("mod.optional", optional: true) });
        DependencyResolver resolver = new();

        ModResolutionResult result = resolver.Resolve(
            new[] { package },
            ModTestFixtures.HostApiVersion,
            ModTestFixtures.EmptyPolicy());

        Assert.True(result.IsSuccess);
        Assert.Equal(new[] { "mod.a" }, OrderedModIds(result));
        ModValidationDiagnostic diagnostic = Assert.Single(result.Diagnostics);
        Assert.Equal(ModDiagnosticCodes.OptionalDependencyMissing, diagnostic.Code);
        Assert.Equal("mod.a", diagnostic.RelatedModId);
    }

    [Fact]
    public void Resolve_UnsatisfiedVersionRange_ReturnsVersionConflict()
    {
        ModPackage modA = CreateMod(
            "mod.a",
            dependencies: new[] { DependsOn("mod.b", ">=2.0.0 <3.0.0") });
        ModPackage modB = CreateMod("mod.b", version: "1.0.0");
        DependencyResolver resolver = new();

        ModResolutionResult result = resolver.Resolve(
            new[] { modA, modB },
            ModTestFixtures.HostApiVersion,
            ModTestFixtures.EmptyPolicy());

        Assert.False(result.IsSuccess);
        Assert.Null(result.Plan);
        ModValidationDiagnostic diagnostic = Assert.Single(result.Diagnostics);
        Assert.Equal(ModDiagnosticCodes.VersionConflict, diagnostic.Code);
        Assert.Equal("mod.a", diagnostic.RelatedModId);
    }

    [Fact]
    public void Resolve_ConflictingVersionRanges_ReturnsAllVersionConflictDiagnostics()
    {
        ModPackage modA = CreateMod(
            "mod.a",
            dependencies: new[] { DependsOn("mod.b", ">=2.0.0 <3.0.0") });
        ModPackage modB1 = CreateMod("mod.b", version: "1.5.0");
        ModPackage modB2 = CreateMod("mod.b", version: "2.5.0");
        ModPackage modC = CreateMod(
            "mod.c",
            dependencies: new[] { DependsOn("mod.b", ">=1.0.0 <2.0.0") });
        DependencyResolver resolver = new();

        ModResolutionResult result = resolver.Resolve(
            new[] { modA, modB1, modB2, modC },
            ModTestFixtures.HostApiVersion,
            ModTestFixtures.EmptyPolicy());

        Assert.False(result.IsSuccess);
        Assert.Null(result.Plan);
        Assert.Equal(2, result.Diagnostics.Count);
        Assert.All(
            result.Diagnostics,
            diagnostic => Assert.Equal(ModDiagnosticCodes.VersionConflict, diagnostic.Code));
        Assert.Equal("mod.a", result.Diagnostics[0].RelatedModId);
        Assert.Equal("mod.c", result.Diagnostics[1].RelatedModId);
    }

    [Fact]
    public void Resolve_OptionalDependencyPresentWithIncompatibleVersion_ReturnsVersionConflict()
    {
        ModPackage modA = CreateMod(
            "mod.a",
            dependencies: new[] { DependsOn("mod.b", ">=2.0.0 <3.0.0", optional: true) });
        ModPackage modB = CreateMod("mod.b", version: "1.0.0");
        DependencyResolver resolver = new();

        ModResolutionResult result = resolver.Resolve(
            new[] { modA, modB },
            ModTestFixtures.HostApiVersion,
            ModTestFixtures.EmptyPolicy());

        Assert.False(result.IsSuccess);
        Assert.Null(result.Plan);
        Assert.Equal(ModDiagnosticCodes.VersionConflict, Assert.Single(result.Diagnostics).Code);
    }

    [Fact]
    public void Resolve_MultiplePackageVersions_SelectsHighestVersion()
    {
        ModPackage older = CreateMod("mod.b", version: "1.0.0");
        ModPackage newer = CreateMod("mod.b", version: "2.0.0");
        DependencyResolver resolver = new();

        ModResolutionResult result = resolver.Resolve(
            new[] { older, newer },
            ModTestFixtures.HostApiVersion,
            ModTestFixtures.EmptyPolicy());

        Assert.True(result.IsSuccess);
        ResolvedMod selected = Assert.Single(result.Plan!.Mods);
        Assert.Equal("2.0.0", selected.Manifest.Version);
    }

    [Fact]
    public void Resolve_MultiplePackageVersions_SelectsHighestVersionSatisfyingDependencyRange()
    {
        ModPackage modA = CreateMod(
            "mod.a",
            dependencies: new[] { DependsOn("mod.b", ">=1.0.0 <2.0.0") });
        ModPackage modBCompatible = CreateMod("mod.b", version: "1.9.0");
        ModPackage modBTooNew = CreateMod("mod.b", version: "2.0.0");
        DependencyResolver resolver = new();

        ModResolutionResult result = resolver.Resolve(
            new[] { modA, modBTooNew, modBCompatible },
            ModTestFixtures.HostApiVersion,
            ModTestFixtures.EmptyPolicy());

        Assert.True(result.IsSuccess);
        Assert.Equal(new[] { "mod.b", "mod.a" }, OrderedModIds(result));
        Assert.Equal("1.9.0", result.Plan!.Mods[0].Manifest.Version);
        Assert.Equal("1.0.0", result.Plan.Mods[1].Manifest.Version);
    }

    [Fact]
    public void Resolve_DuplicateSameModVersion_ReturnsNamespaceConflict()
    {
        ModPackage first = CreateMod("mod.a", version: "1.0.0");
        ModPackage second = CreateMod("mod.a", version: "1.0.0");
        DependencyResolver resolver = new();

        ModResolutionResult result = resolver.Resolve(
            new[] { first, second },
            ModTestFixtures.HostApiVersion,
            ModTestFixtures.EmptyPolicy());

        Assert.False(result.IsSuccess);
        Assert.Null(result.Plan);
        ModValidationDiagnostic diagnostic = Assert.Single(result.Diagnostics);
        Assert.Equal(ModDiagnosticCodes.NamespaceConflict, diagnostic.Code);
        Assert.Equal("mod.a", diagnostic.RelatedModId);
    }

    [Fact]
    public void Resolve_OverlappingOwnedSchemas_ReturnsSchemaConflictWithoutPlan()
    {
        ModPackage modA = CreateModWithSchema("mod.a", "shared.schema");
        ModPackage modB = CreateModWithSchema("mod.b", "shared.schema");
        DependencyResolver resolver = new();

        ModResolutionResult result = resolver.Resolve(
            new[] { modA, modB },
            ModTestFixtures.HostApiVersion,
            ModTestFixtures.EmptyPolicy());

        Assert.False(result.IsSuccess);
        Assert.Null(result.Plan);
        ModValidationDiagnostic diagnostic = Assert.Single(result.Diagnostics);
        Assert.Equal(ModDiagnosticCodes.SchemaConflict, diagnostic.Code);
        Assert.Contains("mod.a", diagnostic.Message, StringComparison.Ordinal);
        Assert.Contains("mod.b", diagnostic.Message, StringComparison.Ordinal);
        Assert.Contains("shared.schema", diagnostic.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Resolve_NestedModNamespacesSharingContentId_ReturnsContentIdConflict()
    {
        SchemaId schemaOuter = new("mod.a.schema");
        SchemaId schemaInner = new("mod.a.b.schema");
        ModPackage outer = ModTestFixtures.CreatePackage(
            manifest: ModTestFixtures.CreateManifest(modId: "mod.a", ownedSchemas: new[] { schemaOuter }),
            contents: new[]
            {
                ModTestFixtures.CreateContent(
                    modId: "mod.a",
                    contentId: "mod.a.b.item",
                    schema: schemaOuter),
            });
        ModPackage inner = ModTestFixtures.CreatePackage(
            manifest: ModTestFixtures.CreateManifest(modId: "mod.a.b", ownedSchemas: new[] { schemaInner }),
            contents: new[]
            {
                ModTestFixtures.CreateContent(
                    modId: "mod.a.b",
                    contentId: "mod.a.b.item",
                    schema: schemaInner),
            });
        DependencyResolver resolver = new();

        ModResolutionResult result = resolver.Resolve(
            new[] { outer, inner },
            ModTestFixtures.HostApiVersion,
            ModTestFixtures.EmptyPolicy());

        Assert.False(result.IsSuccess);
        Assert.Null(result.Plan);
        Assert.Equal(ModDiagnosticCodes.ContentIdConflict, Assert.Single(result.Diagnostics).Code);
    }

    [Fact]
    public void Resolve_TwoNodeDependencyCycle_ReturnsCyclePathDiagnostic()
    {
        ModPackage modA = CreateMod("mod.a", dependencies: new[] { DependsOn("mod.b") });
        ModPackage modB = CreateMod("mod.b", dependencies: new[] { DependsOn("mod.a") });
        DependencyResolver resolver = new();

        ModResolutionResult result = resolver.Resolve(
            new[] { modA, modB },
            ModTestFixtures.HostApiVersion,
            ModTestFixtures.EmptyPolicy());

        Assert.False(result.IsSuccess);
        Assert.Null(result.Plan);
        ModValidationDiagnostic diagnostic = Assert.Single(result.Diagnostics);
        Assert.Equal(ModDiagnosticCodes.DependencyCycle, diagnostic.Code);
        Assert.Contains("mod.a -> mod.b -> mod.a", diagnostic.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Resolve_ThreeNodeDependencyCycle_ReturnsCyclePathDiagnostic()
    {
        ModPackage modA = CreateMod("mod.a", dependencies: new[] { DependsOn("mod.b") });
        ModPackage modB = CreateMod("mod.b", dependencies: new[] { DependsOn("mod.c") });
        ModPackage modC = CreateMod("mod.c", dependencies: new[] { DependsOn("mod.a") });
        DependencyResolver resolver = new();

        ModResolutionResult result = resolver.Resolve(
            new[] { modA, modB, modC },
            ModTestFixtures.HostApiVersion,
            ModTestFixtures.EmptyPolicy());

        Assert.False(result.IsSuccess);
        Assert.Null(result.Plan);
        ModValidationDiagnostic diagnostic = Assert.Single(result.Diagnostics);
        Assert.Equal(ModDiagnosticCodes.DependencyCycle, diagnostic.Code);
        Assert.Contains(
            "mod.a -> mod.b -> mod.c -> mod.a",
            diagnostic.Message,
            StringComparison.Ordinal);
    }

    [Fact]
    public void Resolve_DeniedCapability_ReturnsCapabilityDeniedWithoutPlan()
    {
        ModManifest manifest = ModTestFixtures.CreateManifest(
            modId: "mod.a",
            requestedCapabilities: new[] { "query.spatial.read" });
        ModPackage package = ModTestFixtures.CreatePackage(manifest: manifest);
        ModHostCapabilityPolicy policy = ModTestFixtures.CreatePolicy(
            known: new[] { "query.spatial.read" });
        DependencyResolver resolver = new();

        ModResolutionResult result = resolver.Resolve(
            new[] { package },
            ModTestFixtures.HostApiVersion,
            policy);

        Assert.False(result.IsSuccess);
        Assert.Null(result.Plan);
        ModValidationDiagnostic diagnostic = Assert.Single(result.Diagnostics);
        Assert.Equal(ModDiagnosticCodes.CapabilityDenied, diagnostic.Code);
        Assert.Equal("mod.a", diagnostic.RelatedModId);
    }

    [Fact]
    public void Resolve_UnknownCapability_ReturnsUnknownCapabilityWithoutPlan()
    {
        ModManifest manifest = ModTestFixtures.CreateManifest(
            modId: "mod.a",
            requestedCapabilities: new[] { "query.unknown" });
        ModPackage package = ModTestFixtures.CreatePackage(manifest: manifest);
        ModHostCapabilityPolicy policy = ModTestFixtures.CreatePolicy(
            known: new[] { "query.spatial.read" },
            grants: new[] { new CapabilityGrant("query.spatial.read", true, "host") });
        DependencyResolver resolver = new();

        ModResolutionResult result = resolver.Resolve(
            new[] { package },
            ModTestFixtures.HostApiVersion,
            policy);

        Assert.False(result.IsSuccess);
        Assert.Null(result.Plan);
        Assert.Equal(ModDiagnosticCodes.UnknownCapability, Assert.Single(result.Diagnostics).Code);
    }

    [Fact]
    public void Resolve_GrantedCapability_PlanContainsHostGrant()
    {
        ModManifest manifest = ModTestFixtures.CreateManifest(
            modId: "mod.a",
            requestedCapabilities: new[] { "query.spatial.read" });
        ModPackage package = ModTestFixtures.CreatePackage(manifest: manifest);
        ModHostCapabilityPolicy policy = ModTestFixtures.CreatePolicy(
            known: new[] { "query.spatial.read" },
            grants: new[] { new CapabilityGrant("query.spatial.read", true, "host") });
        DependencyResolver resolver = new();

        ModResolutionResult result = resolver.Resolve(
            new[] { package },
            ModTestFixtures.HostApiVersion,
            policy);

        Assert.True(result.IsSuccess);
        CapabilityGrant grant = Assert.Single(Assert.Single(result.Plan!.Mods).CapabilityGrants);
        Assert.Equal(new CapabilityGrant("query.spatial.read", true, "host"), grant);
    }

    [Fact]
    public void Resolve_L2SandboxPackage_ReturnsUnsupportedTrustLevel()
    {
        ModPackage package = ModTestFixtures.CreatePackage(
            manifest: ModTestFixtures.CreateManifest(modId: "mod.a", trustLevel: ModTrustLevel.L2Sandbox));
        DependencyResolver resolver = new();

        ModResolutionResult result = resolver.Resolve(
            new[] { package },
            ModTestFixtures.HostApiVersion,
            ModTestFixtures.EmptyPolicy());

        Assert.False(result.IsSuccess);
        Assert.Null(result.Plan);
        Assert.Equal(ModDiagnosticCodes.UnsupportedTrustLevel, Assert.Single(result.Diagnostics).Code);
    }

    [Fact]
    public void Resolve_L3TrustedAssemblyPackage_ReturnsTrustedAssemblyNotApproved()
    {
        ModPackage package = ModTestFixtures.CreatePackage(
            manifest: ModTestFixtures.CreateManifest(
                modId: "mod.a",
                trustLevel: ModTrustLevel.L3TrustedAssembly));
        DependencyResolver resolver = new();

        ModResolutionResult result = resolver.Resolve(
            new[] { package },
            ModTestFixtures.HostApiVersion,
            ModTestFixtures.EmptyPolicy());

        Assert.False(result.IsSuccess);
        Assert.Null(result.Plan);
        Assert.Equal(
            ModDiagnosticCodes.TrustedAssemblyNotApproved,
            Assert.Single(result.Diagnostics).Code);
    }

    [Fact]
    public void Resolve_IncompatibleHostApiVersion_ReturnsIncompatibleApiVersion()
    {
        ModPackage package = ModTestFixtures.CreatePackage(
            manifest: ModTestFixtures.CreateManifest(
                modId: "mod.a",
                apiRange: ">=2.0.0 <3.0.0"));
        DependencyResolver resolver = new();

        ModResolutionResult result = resolver.Resolve(
            new[] { package },
            ModTestFixtures.HostApiVersion,
            ModTestFixtures.EmptyPolicy());

        Assert.False(result.IsSuccess);
        Assert.Null(result.Plan);
        Assert.Equal(ModDiagnosticCodes.IncompatibleApiVersion, Assert.Single(result.Diagnostics).Code);
    }

    [Fact]
    public void Resolve_EmptyPackageList_ReturnsEmptyPlan()
    {
        DependencyResolver resolver = new();

        ModResolutionResult result = resolver.Resolve(
            Array.Empty<ModPackage>(),
            ModTestFixtures.HostApiVersion,
            ModTestFixtures.EmptyPolicy());

        Assert.True(result.IsSuccess);
        Assert.NotNull(result.Plan);
        Assert.Empty(result.Plan!.Mods);
        Assert.Empty(result.Diagnostics);
        Assert.StartsWith("sha256:", result.Plan.PlanHash, StringComparison.Ordinal);
    }

    private static ModDependency DependsOn(
        string modId,
        string range = ">=1.0.0 <2.0.0",
        bool optional = false)
    {
        return new ModDependency(modId, range, optional);
    }

    private static ModPackage CreateMod(
        string modId,
        string version = "1.0.0",
        IReadOnlyList<ModDependency>? dependencies = null)
    {
        ModManifest manifest = ModTestFixtures.CreateManifest(
            modId: modId,
            version: version,
            dependencies: dependencies);
        return ModTestFixtures.CreatePackage(manifest: manifest);
    }

    private static ModPackage CreateModWithSchema(string modId, string schemaValue)
    {
        SchemaId schema = new(schemaValue);
        ModManifest manifest = ModTestFixtures.CreateManifest(
            modId: modId,
            ownedSchemas: new[] { schema });
        ModContentRecord content = ModTestFixtures.CreateContent(modId: modId, schema: schema);
        return ModTestFixtures.CreatePackage(manifest: manifest, contents: new[] { content });
    }

    private static string[] OrderedModIds(ModResolutionResult result)
    {
        return result.Plan!.Mods.Select(mod => mod.Manifest.ModId).ToArray();
    }
}
