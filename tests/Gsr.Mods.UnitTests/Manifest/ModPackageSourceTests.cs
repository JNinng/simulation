using System.Runtime.InteropServices;
using Gsr.Abstractions.Results;
using Gsr.Mods.Contracts;
using Gsr.Mods.Runtime;
using Xunit;

namespace Gsr.Mods.UnitTests.Manifest;

public sealed class ModPackageSourceTests
{
    [Fact]
    public void Register_ValidPackage_StoresLoadablePackage()
    {
        ModPackageSource source = CreateSource();
        ModPackage package = CreatePackage("mod.a");

        ModValidationResult result = source.Register(package);
        Result<ModPackage> loaded = source.Load("mod.a", "1.0.0");

        Assert.True(result.IsValid);
        Assert.True(loaded.IsSuccess);
        Assert.Equal(package, loaded.Value);
    }

    [Fact]
    public void Register_GrantedCapability_ReturnsHostGrant()
    {
        ModManifest manifest = ModTestFixtures.CreateManifest(
            modId: "mod.a",
            requestedCapabilities: new[] { "query.spatial.read" });
        ModPackage package = ModTestFixtures.CreatePackage(manifest: manifest);
        ModPackageSource source = new(
            ModTestFixtures.HostApiVersion,
            ModTestFixtures.CreatePolicy(
                known: new[] { "query.spatial.read" },
                grants: new[] { new CapabilityGrant("query.spatial.read", true, "host") }));

        ModValidationResult result = source.Register(package);

        Assert.True(result.IsValid);
        Assert.Equal(
            new CapabilityGrant("query.spatial.read", true, "host"),
            Assert.Single(result.CapabilityGrants));
    }

    [Fact]
    public void Register_NullPackage_ReturnsInvalidPackageAndStoresNothing()
    {
        ModPackageSource source = CreateSource();

        ModValidationResult result = source.Register(null!);

        Assert.False(result.IsValid);
        Assert.Equal(ModDiagnosticCodes.InvalidPackage, Assert.Single(result.Diagnostics).Code);
        Assert.Empty(source.GetPackages());
    }

    [Fact]
    public void Register_InvalidManifest_ReturnsDiagnosticsAndStoresNothing()
    {
        ModPackageSource source = CreateSource();
        ModPackage package = ModTestFixtures.CreatePackage(
            manifest: ModTestFixtures.CreateManifest(
                modId: "mod.a",
                trustLevel: ModTrustLevel.L2Sandbox));

        ModValidationResult result = source.Register(package);

        Assert.False(result.IsValid);
        Assert.Equal(ModDiagnosticCodes.UnsupportedTrustLevel, Assert.Single(result.Diagnostics).Code);
        Assert.Empty(source.GetPackages());
        Assert.Equal(ErrorCode.NotFound, source.Load("mod.a", "1.0.0").Error.Code);
    }

    [Fact]
    public void Register_ContentHashMismatch_ReturnsDiagnosticsAndStoresNothing()
    {
        ModPackageSource source = CreateSource();
        ModPackage package = ModTestFixtures.CreatePackage(
            manifest: ModTestFixtures.CreateManifest(modId: "mod.a"),
            contentHashOverride: "sha256:" + new string('0', 64));

        ModValidationResult result = source.Register(package);

        Assert.False(result.IsValid);
        Assert.Equal(ModDiagnosticCodes.ContentHashMismatch, Assert.Single(result.Diagnostics).Code);
        Assert.Empty(source.GetPackages());
    }

    [Fact]
    public void Register_DuplicatePackageVersion_ReturnsNamespaceConflict()
    {
        ModPackageSource source = CreateSource();
        ModPackage package = CreatePackage("mod.a");

        ModValidationResult first = source.Register(package);
        ModValidationResult second = source.Register(package);

        Assert.True(first.IsValid);
        Assert.False(second.IsValid);
        Assert.Equal(ModDiagnosticCodes.NamespaceConflict, Assert.Single(second.Diagnostics).Code);
        Assert.Single(source.GetPackages());
    }

    [Fact]
    public void Load_ExactVersion_ReturnsMatchingVersion()
    {
        ModPackageSource source = CreateSource();
        ModPackage older = CreatePackage("mod.a", version: "1.0.0");
        ModPackage newer = CreatePackage("mod.a", version: "2.0.0");
        Assert.True(source.Register(older).IsValid);
        Assert.True(source.Register(newer).IsValid);

        Result<ModPackage> loadedOlder = source.Load("mod.a", "1.0.0");
        Result<ModPackage> loadedNewer = source.Load("mod.a", "2.0.0");

        Assert.True(loadedOlder.IsSuccess);
        Assert.Equal("1.0.0", loadedOlder.Value.Manifest.Version);
        Assert.True(loadedNewer.IsSuccess);
        Assert.Equal("2.0.0", loadedNewer.Value.Manifest.Version);
    }

    [Fact]
    public void Load_MissingMod_ReturnsNotFound()
    {
        ModPackageSource source = CreateSource();

        Result<ModPackage> result = source.Load("mod.missing", "1.0.0");

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.NotFound, result.Error.Code);
    }

    [Fact]
    public void Load_MissingVersion_ReturnsNotFound()
    {
        ModPackageSource source = CreateSource();
        Assert.True(source.Register(CreatePackage("mod.a", version: "1.0.0")).IsValid);

        Result<ModPackage> result = source.Load("mod.a", "2.0.0");

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.NotFound, result.Error.Code);
    }

    [Fact]
    public void Load_InvalidVersionSyntax_ReturnsInvalidArgument()
    {
        ModPackageSource source = CreateSource();
        Assert.True(source.Register(CreatePackage("mod.a")).IsValid);

        Result<ModPackage> result = source.Load("mod.a", "1.2");

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.InvalidArgument, result.Error.Code);
    }

    [Fact]
    public void Load_EmptyModId_ReturnsInvalidArgument()
    {
        ModPackageSource source = CreateSource();

        Result<ModPackage> result = source.Load(" ", "1.0.0");

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.InvalidArgument, result.Error.Code);
    }

    [Fact]
    public void GetAvailableVersions_MultipleVersions_ReturnsSemanticVersionOrder()
    {
        ModPackageSource source = CreateSource();
        Assert.True(source.Register(CreatePackage("mod.a", version: "2.0.0")).IsValid);
        Assert.True(source.Register(CreatePackage("mod.a", version: "1.10.0")).IsValid);
        Assert.True(source.Register(CreatePackage("mod.a", version: "1.2.0")).IsValid);

        IReadOnlyList<string> versions = source.GetAvailableVersions("mod.a");

        Assert.Equal(new[] { "1.2.0", "1.10.0", "2.0.0" }, versions.ToArray());
    }

    [Fact]
    public void GetAvailableVersions_UnknownMod_ReturnsEmpty()
    {
        ModPackageSource source = CreateSource();

        IReadOnlyList<string> versions = source.GetAvailableVersions("mod.missing");

        Assert.Empty(versions);
    }

    [Fact]
    public void GetPackages_DifferentRegistrationOrders_ReturnSameStableOrder()
    {
        ModPackage a1 = CreatePackage("mod.a", version: "1.0.0");
        ModPackage a2 = CreatePackage("mod.a", version: "2.0.0");
        ModPackage b1 = CreatePackage("mod.b", version: "1.0.0");
        ModPackageSource first = CreateSource();
        ModPackageSource second = CreateSource();
        Assert.True(first.Register(b1).IsValid);
        Assert.True(first.Register(a2).IsValid);
        Assert.True(first.Register(a1).IsValid);
        Assert.True(second.Register(a1).IsValid);
        Assert.True(second.Register(b1).IsValid);
        Assert.True(second.Register(a2).IsValid);

        string[] expected = { "mod.a@1.0.0", "mod.a@2.0.0", "mod.b@1.0.0" };
        string[] firstOrder = Describe(first.GetPackages());
        string[] secondOrder = Describe(second.GetPackages());

        Assert.Equal(expected, firstOrder);
        Assert.Equal(expected, secondOrder);
    }

    [Fact]
    public void Register_OriginalPayloadArrayMutated_StoredPayloadIsUnchanged()
    {
        ModPackageSource source = CreateSource();
        byte[] payload = { 1, 2, 3 };
        ModContentRecord content = ModTestFixtures.CreateContent(payload: payload);
        ModPackage package = ModTestFixtures.CreatePackage(contents: new[] { content });
        Assert.True(source.Register(package).IsValid);

        payload[0] = 9;

        Result<ModPackage> loaded = source.Load("publisher.mod", "1.0.0");
        Assert.True(loaded.IsSuccess);
        Assert.Equal(new byte[] { 1, 2, 3 }, loaded.Value.Contents[0].Payload.ToArray());
    }

    [Fact]
    public void Load_ReturnedPayloadBackingArrayMutated_ReloadReturnsOriginalPayload()
    {
        ModPackageSource source = CreateSource();
        ModPackage package = CreatePackage("mod.a");
        Assert.True(source.Register(package).IsValid);
        Result<ModPackage> loaded = source.Load("mod.a", "1.0.0");
        Assert.True(loaded.IsSuccess);
        bool hasArray = MemoryMarshal.TryGetArray(loaded.Value.Contents[0].Payload, out ArraySegment<byte> segment);
        Assert.True(hasArray);
        Assert.NotNull(segment.Array);

        segment.Array![segment.Offset] = 99;

        Result<ModPackage> reloaded = source.Load("mod.a", "1.0.0");
        Assert.True(reloaded.IsSuccess);
        Assert.Equal(new byte[] { 1, 2, 3 }, reloaded.Value.Contents[0].Payload.ToArray());
    }

    [Fact]
    public void Register_OriginalListsMutated_StoredCollectionsAreUnchanged()
    {
        ModPackageSource source = CreateSource();
        List<ModContentRecord> contents = new() { ModTestFixtures.CreateContent() };
        List<string> paths = new() { "content/definition.json" };
        ModPackage package = ModTestFixtures.CreatePackage(
            contents: contents,
            relativeFilePaths: paths);
        Assert.True(source.Register(package).IsValid);

        contents.Clear();
        paths.Clear();

        Result<ModPackage> loaded = source.Load("publisher.mod", "1.0.0");
        Assert.True(loaded.IsSuccess);
        Assert.Single(loaded.Value.Contents);
        Assert.Single(loaded.Value.RelativeFilePaths);
    }

    [Fact]
    public void Register_ConcurrentSamePackage_AllowsSingleSuccess()
    {
        ModPackageSource source = CreateSource();
        ModPackage package = CreatePackage("mod.a");
        int successes = 0;
        int failures = 0;
        int namespaceConflicts = 0;

        Parallel.For(0, 32, _ =>
        {
            ModValidationResult result = source.Register(package);
            if (result.IsValid)
            {
                Interlocked.Increment(ref successes);
            }
            else
            {
                Interlocked.Increment(ref failures);
                if (result.Diagnostics.Any(
                    diagnostic => diagnostic.Code == ModDiagnosticCodes.NamespaceConflict))
                {
                    Interlocked.Increment(ref namespaceConflicts);
                }
            }
        });

        Assert.Equal(1, successes);
        Assert.Equal(31, failures);
        Assert.Equal(31, namespaceConflicts);
        Assert.Single(source.GetPackages());
    }

    [Fact]
    public void Load_ConcurrentReads_AllReturnRegisteredPackage()
    {
        ModPackageSource source = CreateSource();
        ModPackage package = CreatePackage("mod.a");
        Assert.True(source.Register(package).IsValid);
        Result<ModPackage>[] results = new Result<ModPackage>[64];

        Parallel.For(0, results.Length, index => results[index] = source.Load("mod.a", "1.0.0"));

        Assert.All(results, result => Assert.True(result.IsSuccess));
        Assert.All(results, result => Assert.Equal(package, result.Value));
    }

    [Fact]
    public void Register_ConcurrentDifferentPackages_StoresAllPackages()
    {
        ModPackageSource source = CreateSource();
        ModPackage[] packages = Enumerable
            .Range(0, 16)
            .Select(index => CreatePackage("mod.m" + index))
            .ToArray();
        bool[] results = new bool[packages.Length];

        Parallel.For(0, packages.Length, index => results[index] = source.Register(packages[index]).IsValid);

        Assert.All(results, value => Assert.True(value));
        Assert.Equal(16, source.GetPackages().Count);
    }

    private static ModPackageSource CreateSource()
    {
        return new ModPackageSource(
            ModTestFixtures.HostApiVersion,
            ModTestFixtures.EmptyPolicy());
    }

    private static ModPackage CreatePackage(string modId, string version = "1.0.0")
    {
        return ModTestFixtures.CreatePackage(
            manifest: ModTestFixtures.CreateManifest(modId: modId, version: version));
    }

    private static string[] Describe(IReadOnlyList<ModPackage> packages)
    {
        return packages
            .Select(package => package.Manifest.ModId + "@" + package.Manifest.Version)
            .ToArray();
    }
}
