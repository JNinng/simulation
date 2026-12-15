using Gsr.Abstractions.Serialization;
using Gsr.Mods.Contracts;
using Xunit;

namespace Gsr.Mods.UnitTests.Manifest;

public sealed class ModManifestTests
{
    [Fact]
    public void ValidateManifest_ValidL0Manifest_ReturnsValid()
    {
        ModManifest manifest = ModTestFixtures.CreateManifest(trustLevel: ModTrustLevel.L0Data);

        ModValidationResult result = ModPackageValidator.ValidateManifest(
            manifest,
            ModTestFixtures.HostApiVersion,
            ModTestFixtures.EmptyPolicy());

        Assert.True(result.IsValid);
        Assert.Empty(result.Diagnostics);
    }

    [Fact]
    public void ValidateManifest_ValidL1Manifest_ReturnsValid()
    {
        ModManifest manifest = ModTestFixtures.CreateManifest(trustLevel: ModTrustLevel.L1Rules);

        ModValidationResult result = ModPackageValidator.ValidateManifest(
            manifest,
            ModTestFixtures.HostApiVersion,
            ModTestFixtures.EmptyPolicy());

        Assert.True(result.IsValid);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData("Publisher.Mod")]
    [InlineData("publisher..mod")]
    [InlineData("publisher.mod-")]
    [InlineData("publisher.mod_")]
    [InlineData("publisher mod")]
    [InlineData("publisher/mod")]
    [InlineData("publisher.mod.")]
    public void ValidateManifest_InvalidModId_ReturnsInvalidModId(string? modId)
    {
        ModManifest manifest = ModTestFixtures.CreateManifest(modId: modId!);

        ModValidationResult result = ModPackageValidator.ValidateManifest(
            manifest,
            ModTestFixtures.HostApiVersion,
            ModTestFixtures.EmptyPolicy());

        ModValidationDiagnostic diagnostic = Assert.Single(result.Diagnostics);
        Assert.Equal(ModDiagnosticCodes.InvalidModId, diagnostic.Code);
    }

    [Fact]
    public void ValidateManifest_OverlongModId_ReturnsInvalidModId()
    {
        ModManifest manifest = ModTestFixtures.CreateManifest(modId: new string('a', 129));

        ModValidationResult result = ModPackageValidator.ValidateManifest(
            manifest,
            ModTestFixtures.HostApiVersion,
            ModTestFixtures.EmptyPolicy());

        Assert.Equal(ModDiagnosticCodes.InvalidModId, Assert.Single(result.Diagnostics).Code);
    }

    [Fact]
    public void ValidateManifest_InvalidVersion_ReturnsInvalidVersion()
    {
        ModManifest manifest = ModTestFixtures.CreateManifest(version: "1.2");

        ModValidationResult result = ModPackageValidator.ValidateManifest(
            manifest,
            ModTestFixtures.HostApiVersion,
            ModTestFixtures.EmptyPolicy());

        Assert.Equal(ModDiagnosticCodes.InvalidVersion, Assert.Single(result.Diagnostics).Code);
    }

    [Fact]
    public void ValidateManifest_InvalidApiRange_ReturnsInvalidApiRange()
    {
        ModManifest manifest = ModTestFixtures.CreateManifest(apiRange: ">=1.0.0");

        ModValidationResult result = ModPackageValidator.ValidateManifest(
            manifest,
            ModTestFixtures.HostApiVersion,
            ModTestFixtures.EmptyPolicy());

        Assert.Equal(ModDiagnosticCodes.InvalidApiRange, Assert.Single(result.Diagnostics).Code);
    }

    [Fact]
    public void ValidateManifest_HostOutsideApiRange_ReturnsIncompatibleApiVersion()
    {
        ModManifest manifest = ModTestFixtures.CreateManifest(apiRange: ">=2.0.0 <3.0.0");

        ModValidationResult result = ModPackageValidator.ValidateManifest(
            manifest,
            ModTestFixtures.HostApiVersion,
            ModTestFixtures.EmptyPolicy());

        Assert.Equal(ModDiagnosticCodes.IncompatibleApiVersion, Assert.Single(result.Diagnostics).Code);
    }

    [Fact]
    public void ValidateManifest_L2Sandbox_ReturnsUnsupportedTrustLevel()
    {
        ModManifest manifest = ModTestFixtures.CreateManifest(trustLevel: ModTrustLevel.L2Sandbox);

        ModValidationResult result = ModPackageValidator.ValidateManifest(
            manifest,
            ModTestFixtures.HostApiVersion,
            ModTestFixtures.EmptyPolicy());

        Assert.Equal(ModDiagnosticCodes.UnsupportedTrustLevel, Assert.Single(result.Diagnostics).Code);
    }

    [Fact]
    public void ValidateManifest_L3TrustedAssembly_ReturnsTrustedAssemblyNotApproved()
    {
        ModManifest manifest = ModTestFixtures.CreateManifest(trustLevel: ModTrustLevel.L3TrustedAssembly);

        ModValidationResult result = ModPackageValidator.ValidateManifest(
            manifest,
            ModTestFixtures.HostApiVersion,
            ModTestFixtures.EmptyPolicy());

        Assert.Equal(ModDiagnosticCodes.TrustedAssemblyNotApproved, Assert.Single(result.Diagnostics).Code);
    }

    [Fact]
    public void ValidateManifest_UndefinedTrustLevel_ReturnsInvalidTrustLevel()
    {
        ModManifest manifest = ModTestFixtures.CreateManifest(trustLevel: (ModTrustLevel)99);

        ModValidationResult result = ModPackageValidator.ValidateManifest(
            manifest,
            ModTestFixtures.HostApiVersion,
            ModTestFixtures.EmptyPolicy());

        Assert.Equal(ModDiagnosticCodes.InvalidTrustLevel, Assert.Single(result.Diagnostics).Code);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("sha256:1234")]
    [InlineData("md5:0000000000000000000000000000000000000000000000000000000000000000")]
    [InlineData("sha256:000000000000000000000000000000000000000000000000000000000000000A")]
    [InlineData("000000000000000000000000000000000000000000000000000000000000000")]
    public void ValidateManifest_InvalidContentHashFormat_ReturnsInvalidContentHash(string contentHash)
    {
        ModManifest manifest = ModTestFixtures.CreateManifest(contentHash: contentHash);

        ModValidationResult result = ModPackageValidator.ValidateManifest(
            manifest,
            ModTestFixtures.HostApiVersion,
            ModTestFixtures.EmptyPolicy());

        Assert.Equal(ModDiagnosticCodes.InvalidContentHash, Assert.Single(result.Diagnostics).Code);
    }

    [Fact]
    public void ValidateManifest_RawHexContentHash_ReturnsValid()
    {
        ModManifest manifest = ModTestFixtures.CreateManifest(contentHash: new string('0', 64));

        ModValidationResult result = ModPackageValidator.ValidateManifest(
            manifest,
            ModTestFixtures.HostApiVersion,
            ModTestFixtures.EmptyPolicy());

        Assert.True(result.IsValid);
    }

    [Fact]
    public void ValidateManifest_InvalidDependencyModId_ReturnsInvalidDependency()
    {
        ModManifest manifest = ModTestFixtures.CreateManifest(
            dependencies: new[] { new ModDependency("Bad.Id", ">=1.0.0 <2.0.0", false) });

        ModValidationResult result = ModPackageValidator.ValidateManifest(
            manifest,
            ModTestFixtures.HostApiVersion,
            ModTestFixtures.EmptyPolicy());

        Assert.Equal(ModDiagnosticCodes.InvalidDependency, Assert.Single(result.Diagnostics).Code);
    }

    [Fact]
    public void ValidateManifest_InvalidDependencyVersionRange_ReturnsInvalidVersionRange()
    {
        ModManifest manifest = ModTestFixtures.CreateManifest(
            dependencies: new[] { new ModDependency("other.mod", ">=1.0.0", false) });

        ModValidationResult result = ModPackageValidator.ValidateManifest(
            manifest,
            ModTestFixtures.HostApiVersion,
            ModTestFixtures.EmptyPolicy());

        Assert.Equal(ModDiagnosticCodes.InvalidVersionRange, Assert.Single(result.Diagnostics).Code);
    }

    [Fact]
    public void ValidateManifest_DuplicateDependency_ReturnsDuplicateDependency()
    {
        ModManifest manifest = ModTestFixtures.CreateManifest(
            dependencies: new[]
            {
                new ModDependency("other.mod", ">=1.0.0 <2.0.0", false),
                new ModDependency("other.mod", ">=1.1.0 <2.0.0", true),
            });

        ModValidationResult result = ModPackageValidator.ValidateManifest(
            manifest,
            ModTestFixtures.HostApiVersion,
            ModTestFixtures.EmptyPolicy());

        Assert.Equal(ModDiagnosticCodes.DuplicateDependency, Assert.Single(result.Diagnostics).Code);
    }

    [Fact]
    public void ValidateManifest_SelfDependency_ReturnsSelfDependency()
    {
        ModManifest manifest = ModTestFixtures.CreateManifest(
            dependencies: new[] { new ModDependency("publisher.mod", ">=1.0.0 <2.0.0", false) });

        ModValidationResult result = ModPackageValidator.ValidateManifest(
            manifest,
            ModTestFixtures.HostApiVersion,
            ModTestFixtures.EmptyPolicy());

        Assert.Equal(ModDiagnosticCodes.SelfDependency, Assert.Single(result.Diagnostics).Code);
    }

    [Fact]
    public void ValidateManifest_NullDependencyEntry_ReturnsInvalidDependency()
    {
        ModManifest manifest = ModTestFixtures.CreateManifest(
            dependencies: new ModDependency[] { null! });

        ModValidationResult result = ModPackageValidator.ValidateManifest(
            manifest,
            ModTestFixtures.HostApiVersion,
            ModTestFixtures.EmptyPolicy());

        Assert.Equal(ModDiagnosticCodes.InvalidDependency, Assert.Single(result.Diagnostics).Code);
    }

    [Fact]
    public void ValidateManifest_NullDependencyList_ReturnsInvalidDependencies()
    {
        ModManifest manifest = new(
            "publisher.mod",
            "1.0.0",
            ">=1.0.0 <2.0.0",
            ModTrustLevel.L1Rules,
            null!,
            Array.Empty<string>(),
            "sha256:" + new string('0', 64),
            new[] { new SchemaId("publisher.mod.schema") });

        ModValidationResult result = ModPackageValidator.ValidateManifest(
            manifest,
            ModTestFixtures.HostApiVersion,
            ModTestFixtures.EmptyPolicy());

        Assert.Equal(ModDiagnosticCodes.InvalidDependencies, Assert.Single(result.Diagnostics).Code);
    }

    [Fact]
    public void ValidateManifest_GrantedCapabilities_ReturnsHostGrants()
    {
        ModManifest manifest = ModTestFixtures.CreateManifest(
            requestedCapabilities: new[] { "query.spatial.read", "action.agriculture.add-soil-amendment" });
        ModHostCapabilityPolicy policy = ModTestFixtures.CreatePolicy(
            known: new[] { "query.spatial.read", "action.agriculture.add-soil-amendment" },
            grants: new[]
            {
                new CapabilityGrant("query.spatial.read", true, "host"),
                new CapabilityGrant("action.agriculture.add-soil-amendment", true, "host"),
            });

        ModValidationResult result = ModPackageValidator.ValidateManifest(
            manifest,
            ModTestFixtures.HostApiVersion,
            policy);

        Assert.True(result.IsValid);
        Assert.Equal(
            new[]
            {
                new CapabilityGrant("action.agriculture.add-soil-amendment", true, "host"),
                new CapabilityGrant("query.spatial.read", true, "host"),
            },
            result.CapabilityGrants.ToArray());
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData("Query.Read")]
    [InlineData("bad cap")]
    [InlineData("cap..read")]
    [InlineData("cap.")]
    public void ValidateManifest_InvalidCapabilityId_ReturnsInvalidCapability(string capabilityId)
    {
        ModManifest manifest = ModTestFixtures.CreateManifest(
            requestedCapabilities: new[] { capabilityId });

        ModValidationResult result = ModPackageValidator.ValidateManifest(
            manifest,
            ModTestFixtures.HostApiVersion,
            ModTestFixtures.EmptyPolicy());

        Assert.Equal(ModDiagnosticCodes.InvalidCapability, Assert.Single(result.Diagnostics).Code);
    }

    [Fact]
    public void ValidateManifest_DuplicateCapability_ReturnsDuplicateCapability()
    {
        ModManifest manifest = ModTestFixtures.CreateManifest(
            requestedCapabilities: new[] { "query.spatial.read", "query.spatial.read" });
        ModHostCapabilityPolicy policy = ModTestFixtures.CreatePolicy(
            known: new[] { "query.spatial.read" },
            grants: new[] { new CapabilityGrant("query.spatial.read", true, "host") });

        ModValidationResult result = ModPackageValidator.ValidateManifest(
            manifest,
            ModTestFixtures.HostApiVersion,
            policy);

        Assert.Equal(ModDiagnosticCodes.DuplicateCapability, Assert.Single(result.Diagnostics).Code);
    }

    [Fact]
    public void ValidateManifest_UnknownCapability_ReturnsUnknownCapabilityAndDeniedGrant()
    {
        ModManifest manifest = ModTestFixtures.CreateManifest(
            requestedCapabilities: new[] { "query.unknown" });
        ModHostCapabilityPolicy policy = ModTestFixtures.CreatePolicy(
            known: new[] { "query.spatial.read" },
            grants: new[] { new CapabilityGrant("query.spatial.read", true, "host") });

        ModValidationResult result = ModPackageValidator.ValidateManifest(
            manifest,
            ModTestFixtures.HostApiVersion,
            policy);

        Assert.Equal(ModDiagnosticCodes.UnknownCapability, Assert.Single(result.Diagnostics).Code);
        CapabilityGrant grant = Assert.Single(result.CapabilityGrants);
        Assert.False(grant.Granted);
        Assert.Equal("host", grant.GrantedBy);
    }

    [Fact]
    public void ValidateManifest_KnownUngrantedCapability_ReturnsCapabilityDeniedAndDeniedGrant()
    {
        ModManifest manifest = ModTestFixtures.CreateManifest(
            requestedCapabilities: new[] { "query.spatial.read" });
        ModHostCapabilityPolicy policy = ModTestFixtures.CreatePolicy(
            known: new[] { "query.spatial.read" });

        ModValidationResult result = ModPackageValidator.ValidateManifest(
            manifest,
            ModTestFixtures.HostApiVersion,
            policy);

        Assert.Equal(ModDiagnosticCodes.CapabilityDenied, Assert.Single(result.Diagnostics).Code);
        CapabilityGrant grant = Assert.Single(result.CapabilityGrants);
        Assert.False(grant.Granted);
        Assert.Equal("host", grant.GrantedBy);
    }

    [Fact]
    public void ValidateManifest_ExplicitlyDeniedCapability_ReturnsCapabilityDenied()
    {
        ModManifest manifest = ModTestFixtures.CreateManifest(
            requestedCapabilities: new[] { "query.spatial.read" });
        ModHostCapabilityPolicy policy = ModTestFixtures.CreatePolicy(
            known: new[] { "query.spatial.read" },
            grants: new[] { new CapabilityGrant("query.spatial.read", false, "host") });

        ModValidationResult result = ModPackageValidator.ValidateManifest(
            manifest,
            ModTestFixtures.HostApiVersion,
            policy);

        Assert.Equal(ModDiagnosticCodes.CapabilityDenied, Assert.Single(result.Diagnostics).Code);
    }

    [Fact]
    public void ValidateManifest_ModSelfGrantedCapability_ReturnsUntrustedGrantAuthority()
    {
        ModManifest manifest = ModTestFixtures.CreateManifest(
            modId: "publisher.mod",
            requestedCapabilities: new[] { "query.spatial.read" });
        ModHostCapabilityPolicy policy = ModTestFixtures.CreatePolicy(
            known: new[] { "query.spatial.read" },
            grants: new[] { new CapabilityGrant("query.spatial.read", true, "publisher.mod") });

        ModValidationResult result = ModPackageValidator.ValidateManifest(
            manifest,
            ModTestFixtures.HostApiVersion,
            policy);

        Assert.Equal(ModDiagnosticCodes.UntrustedGrantAuthority, Assert.Single(result.Diagnostics).Code);
        Assert.False(Assert.Single(result.CapabilityGrants).Granted);
    }

    [Fact]
    public void ValidateManifest_ConflictingCapabilityGrants_ReturnsConflictingCapabilityGrant()
    {
        ModManifest manifest = ModTestFixtures.CreateManifest(
            requestedCapabilities: new[] { "query.spatial.read" });
        ModHostCapabilityPolicy policy = ModTestFixtures.CreatePolicy(
            known: new[] { "query.spatial.read" },
            grants: new[]
            {
                new CapabilityGrant("query.spatial.read", true, "host"),
                new CapabilityGrant("query.spatial.read", false, "host"),
            });

        ModValidationResult result = ModPackageValidator.ValidateManifest(
            manifest,
            ModTestFixtures.HostApiVersion,
            policy);

        Assert.Equal(ModDiagnosticCodes.ConflictingCapabilityGrant, Assert.Single(result.Diagnostics).Code);
    }

    [Fact]
    public void ValidateManifest_NullCapabilityPolicy_ReturnsInvalidHostPolicy()
    {
        ModManifest manifest = ModTestFixtures.CreateManifest();

        ModValidationResult result = ModPackageValidator.ValidateManifest(
            manifest,
            ModTestFixtures.HostApiVersion,
            null);

        Assert.Equal(ModDiagnosticCodes.InvalidHostPolicy, Assert.Single(result.Diagnostics).Code);
    }

    [Fact]
    public void ValidateManifest_EmptyOwnedSchemas_ReturnsEmptyOwnedSchemas()
    {
        ModManifest manifest = ModTestFixtures.CreateManifest(ownedSchemas: Array.Empty<SchemaId>());

        ModValidationResult result = ModPackageValidator.ValidateManifest(
            manifest,
            ModTestFixtures.HostApiVersion,
            ModTestFixtures.EmptyPolicy());

        Assert.Equal(ModDiagnosticCodes.EmptyOwnedSchemas, Assert.Single(result.Diagnostics).Code);
    }

    [Fact]
    public void ValidateManifest_DuplicateOwnedSchema_ReturnsDuplicateOwnedSchema()
    {
        ModManifest manifest = ModTestFixtures.CreateManifest(
            ownedSchemas: new[] { new SchemaId("publisher.mod.schema"), new SchemaId("publisher.mod.schema") });

        ModValidationResult result = ModPackageValidator.ValidateManifest(
            manifest,
            ModTestFixtures.HostApiVersion,
            ModTestFixtures.EmptyPolicy());

        Assert.Equal(ModDiagnosticCodes.DuplicateOwnedSchema, Assert.Single(result.Diagnostics).Code);
    }

    [Fact]
    public void ValidateManifest_BlankOwnedSchema_ReturnsInvalidOwnedSchema()
    {
        ModManifest manifest = ModTestFixtures.CreateManifest(
            ownedSchemas: new[] { new SchemaId(" ") });

        ModValidationResult result = ModPackageValidator.ValidateManifest(
            manifest,
            ModTestFixtures.HostApiVersion,
            ModTestFixtures.EmptyPolicy());

        Assert.Equal(ModDiagnosticCodes.InvalidOwnedSchema, Assert.Single(result.Diagnostics).Code);
    }

    [Fact]
    public void ValidateManifest_NullOwnedSchemaList_ReturnsInvalidOwnedSchemas()
    {
        ModManifest manifest = new(
            "publisher.mod",
            "1.0.0",
            ">=1.0.0 <2.0.0",
            ModTrustLevel.L1Rules,
            Array.Empty<ModDependency>(),
            Array.Empty<string>(),
            "sha256:" + new string('0', 64),
            null!);

        ModValidationResult result = ModPackageValidator.ValidateManifest(
            manifest,
            ModTestFixtures.HostApiVersion,
            ModTestFixtures.EmptyPolicy());

        Assert.Equal(ModDiagnosticCodes.InvalidOwnedSchemas, Assert.Single(result.Diagnostics).Code);
    }

    [Fact]
    public void ValidateManifest_NullManifest_ReturnsInvalidManifest()
    {
        ModValidationResult result = ModPackageValidator.ValidateManifest(
            null,
            ModTestFixtures.HostApiVersion,
            ModTestFixtures.EmptyPolicy());

        Assert.Equal(ModDiagnosticCodes.InvalidManifest, Assert.Single(result.Diagnostics).Code);
    }

    [Fact]
    public void ValidatePackage_ValidPackage_ReturnsValid()
    {
        ModPackage package = ModTestFixtures.CreatePackage();

        ModValidationResult result = ModPackageValidator.ValidatePackage(
            package,
            ModTestFixtures.HostApiVersion,
            ModTestFixtures.EmptyPolicy());

        Assert.True(result.IsValid);
        Assert.Empty(result.Diagnostics);
    }

    [Fact]
    public void ValidatePackage_NullPackage_ReturnsInvalidPackage()
    {
        ModValidationResult result = ModPackageValidator.ValidatePackage(
            null,
            ModTestFixtures.HostApiVersion,
            ModTestFixtures.EmptyPolicy());

        Assert.Equal(ModDiagnosticCodes.InvalidPackage, Assert.Single(result.Diagnostics).Code);
    }

    [Fact]
    public void ValidatePackage_UndefinedContentKind_ReturnsInvalidContentKind()
    {
        ModPackage package = ModTestFixtures.CreatePackage(
            contents: new[] { ModTestFixtures.CreateContent(kind: (ModContentKind)99) });

        ModValidationResult result = ModPackageValidator.ValidatePackage(
            package,
            ModTestFixtures.HostApiVersion,
            ModTestFixtures.EmptyPolicy());

        Assert.Equal(ModDiagnosticCodes.InvalidContentKind, Assert.Single(result.Diagnostics).Code);
    }

    [Fact]
    public void ValidatePackage_EmptyContentId_ReturnsInvalidContentId()
    {
        ModPackage package = ModTestFixtures.CreatePackage(
            contents: new[] { ModTestFixtures.CreateContent(contentId: "") });

        ModValidationResult result = ModPackageValidator.ValidatePackage(
            package,
            ModTestFixtures.HostApiVersion,
            ModTestFixtures.EmptyPolicy());

        Assert.Equal(ModDiagnosticCodes.InvalidContentId, Assert.Single(result.Diagnostics).Code);
    }

    [Fact]
    public void ValidatePackage_ContentIdOutsideModNamespace_ReturnsInvalidContentNamespace()
    {
        ModPackage package = ModTestFixtures.CreatePackage(
            contents: new[] { ModTestFixtures.CreateContent(contentId: "other.mod.definition.item") });

        ModValidationResult result = ModPackageValidator.ValidatePackage(
            package,
            ModTestFixtures.HostApiVersion,
            ModTestFixtures.EmptyPolicy());

        Assert.Equal(ModDiagnosticCodes.InvalidContentNamespace, Assert.Single(result.Diagnostics).Code);
    }

    [Fact]
    public void ValidatePackage_DuplicateContentId_ReturnsDuplicateContentId()
    {
        ModPackage package = ModTestFixtures.CreatePackage(
            contents: new[]
            {
                ModTestFixtures.CreateContent(),
                ModTestFixtures.CreateContent(),
            });

        ModValidationResult result = ModPackageValidator.ValidatePackage(
            package,
            ModTestFixtures.HostApiVersion,
            ModTestFixtures.EmptyPolicy());

        Assert.Equal(ModDiagnosticCodes.DuplicateContentId, Assert.Single(result.Diagnostics).Code);
    }

    [Fact]
    public void ValidatePackage_EmptyContentSchema_ReturnsInvalidContentSchema()
    {
        ModPackage package = ModTestFixtures.CreatePackage(
            contents: new[] { ModTestFixtures.CreateContent(schema: new SchemaId("")) });

        ModValidationResult result = ModPackageValidator.ValidatePackage(
            package,
            ModTestFixtures.HostApiVersion,
            ModTestFixtures.EmptyPolicy());

        Assert.Equal(ModDiagnosticCodes.InvalidContentSchema, Assert.Single(result.Diagnostics).Code);
    }

    [Fact]
    public void ValidatePackage_UndeclaredContentSchema_ReturnsUndeclaredContentSchema()
    {
        ModPackage package = ModTestFixtures.CreatePackage(
            contents: new[] { ModTestFixtures.CreateContent(schema: new SchemaId("publisher.mod.other")) });

        ModValidationResult result = ModPackageValidator.ValidatePackage(
            package,
            ModTestFixtures.HostApiVersion,
            ModTestFixtures.EmptyPolicy());

        Assert.Equal(ModDiagnosticCodes.UndeclaredContentSchema, Assert.Single(result.Diagnostics).Code);
    }

    [Fact]
    public void ValidatePackage_NonPositiveContentSchemaVersion_ReturnsInvalidContentSchemaVersion()
    {
        ModPackage package = ModTestFixtures.CreatePackage(
            contents: new[] { ModTestFixtures.CreateContent(schemaVersion: 0) });

        ModValidationResult result = ModPackageValidator.ValidatePackage(
            package,
            ModTestFixtures.HostApiVersion,
            ModTestFixtures.EmptyPolicy());

        Assert.Equal(ModDiagnosticCodes.InvalidContentSchemaVersion, Assert.Single(result.Diagnostics).Code);
    }

    [Fact]
    public void ValidatePackage_RequiredEmptyPayload_ReturnsEmptyContentPayload()
    {
        ModPackage package = ModTestFixtures.CreatePackage(
            contents: new[]
            {
                ModTestFixtures.CreateContent(payload: Array.Empty<byte>(), requiredForActivation: true),
            });

        ModValidationResult result = ModPackageValidator.ValidatePackage(
            package,
            ModTestFixtures.HostApiVersion,
            ModTestFixtures.EmptyPolicy());

        Assert.Equal(ModDiagnosticCodes.EmptyContentPayload, Assert.Single(result.Diagnostics).Code);
    }

    [Fact]
    public void ValidatePackage_OptionalEmptyPayload_ReturnsValid()
    {
        ModPackage package = ModTestFixtures.CreatePackage(
            contents: new[]
            {
                ModTestFixtures.CreateContent(payload: Array.Empty<byte>(), requiredForActivation: false),
            });

        ModValidationResult result = ModPackageValidator.ValidatePackage(
            package,
            ModTestFixtures.HostApiVersion,
            ModTestFixtures.EmptyPolicy());

        Assert.True(result.IsValid);
    }

    [Fact]
    public void ValidatePackage_NullContentEntry_ReturnsInvalidContent()
    {
        ModPackage package = ModTestFixtures.CreatePackage(
            contents: new ModContentRecord[] { null! });

        ModValidationResult result = ModPackageValidator.ValidatePackage(
            package,
            ModTestFixtures.HostApiVersion,
            ModTestFixtures.EmptyPolicy());

        Assert.Equal(ModDiagnosticCodes.InvalidContent, Assert.Single(result.Diagnostics).Code);
    }

    [Fact]
    public void ValidatePackage_NullContentList_ReturnsInvalidContents()
    {
        ModManifest manifest = ModTestFixtures.CreateManifest();
        string hash = ModContentHash.Compute(new ModPackage(
            manifest,
            Array.Empty<ModContentRecord>(),
            new[] { "content/definition.json" }));
        ModManifest finalManifest = new(
            manifest.ModId,
            manifest.Version,
            manifest.ApiRange,
            manifest.TrustLevel,
            manifest.Dependencies,
            manifest.RequestedCapabilities,
            hash,
            manifest.OwnedSchemas);
        ModPackage package = new(finalManifest, null!, new[] { "content/definition.json" });

        ModValidationResult result = ModPackageValidator.ValidatePackage(
            package,
            ModTestFixtures.HostApiVersion,
            ModTestFixtures.EmptyPolicy());

        Assert.Equal(ModDiagnosticCodes.InvalidContents, Assert.Single(result.Diagnostics).Code);
    }

    [Theory]
    [InlineData("/etc/passwd")]
    [InlineData("C:/secret.txt")]
    [InlineData("C:secret.txt")]
    [InlineData("\\server\\share")]
    [InlineData("../secret.txt")]
    [InlineData("content/../secret.txt")]
    [InlineData("./content/a.json")]
    [InlineData("content//a.json")]
    [InlineData("content/a/")]
    [InlineData("content\\a.json")]
    [InlineData("content/a?b.json")]
    [InlineData("")]
    [InlineData(" ")]
    public void ValidatePackage_UnsafeRelativeFilePath_ReturnsInvalidRelativeFilePath(string path)
    {
        ModPackage package = ModTestFixtures.CreatePackage(
            relativeFilePaths: new[] { path });

        ModValidationResult result = ModPackageValidator.ValidatePackage(
            package,
            ModTestFixtures.HostApiVersion,
            ModTestFixtures.EmptyPolicy());

        Assert.Equal(ModDiagnosticCodes.InvalidRelativeFilePath, Assert.Single(result.Diagnostics).Code);
    }

    [Fact]
    public void ValidatePackage_DuplicateRelativeFilePath_ReturnsDuplicateRelativeFilePath()
    {
        ModPackage package = ModTestFixtures.CreatePackage(
            relativeFilePaths: new[] { "content/a.json", "content/a.json" });

        ModValidationResult result = ModPackageValidator.ValidatePackage(
            package,
            ModTestFixtures.HostApiVersion,
            ModTestFixtures.EmptyPolicy());

        Assert.Equal(ModDiagnosticCodes.DuplicateRelativeFilePath, Assert.Single(result.Diagnostics).Code);
    }

    [Fact]
    public void ValidatePackage_NullRelativeFilePathList_ReturnsInvalidFilePaths()
    {
        ModManifest manifest = ModTestFixtures.CreateManifest();
        ModContentRecord content = ModTestFixtures.CreateContent();
        string hash = ModContentHash.Compute(new ModPackage(
            manifest,
            new[] { content },
            Array.Empty<string>()));
        ModManifest finalManifest = new(
            manifest.ModId,
            manifest.Version,
            manifest.ApiRange,
            manifest.TrustLevel,
            manifest.Dependencies,
            manifest.RequestedCapabilities,
            hash,
            manifest.OwnedSchemas);
        ModPackage package = new(finalManifest, new[] { content }, null!);

        ModValidationResult result = ModPackageValidator.ValidatePackage(
            package,
            ModTestFixtures.HostApiVersion,
            ModTestFixtures.EmptyPolicy());

        Assert.Equal(ModDiagnosticCodes.InvalidFilePaths, Assert.Single(result.Diagnostics).Code);
    }

    [Fact]
    public void ValidatePackage_TamperedContentHash_ReturnsContentHashMismatch()
    {
        ModPackage package = ModTestFixtures.CreatePackage(
            contentHashOverride: "sha256:" + new string('0', 64));

        ModValidationResult result = ModPackageValidator.ValidatePackage(
            package,
            ModTestFixtures.HostApiVersion,
            ModTestFixtures.EmptyPolicy());

        Assert.Equal(ModDiagnosticCodes.ContentHashMismatch, Assert.Single(result.Diagnostics).Code);
    }

    [Fact]
    public void ValidatePackage_RawHexContentHash_MatchesComputedHash()
    {
        ModPackage first = ModTestFixtures.CreatePackage();
        string rawHex = first.Manifest.ContentHash[7..];
        ModPackage package = ModTestFixtures.CreatePackage(
            manifest: first.Manifest,
            contents: first.Contents,
            relativeFilePaths: first.RelativeFilePaths,
            contentHashOverride: rawHex);

        ModValidationResult result = ModPackageValidator.ValidatePackage(
            package,
            ModTestFixtures.HostApiVersion,
            ModTestFixtures.EmptyPolicy());

        Assert.True(result.IsValid);
    }

    [Fact]
    public void Compute_SameContent_ReturnsSameHash()
    {
        ModPackage first = ModTestFixtures.CreatePackage();
        ModPackage second = ModTestFixtures.CreatePackage();

        Assert.Equal(ModContentHash.Compute(first), ModContentHash.Compute(second));
    }

    [Fact]
    public void Compute_DifferentPayload_ReturnsDifferentHash()
    {
        ModPackage first = ModTestFixtures.CreatePackage(
            contents: new[] { ModTestFixtures.CreateContent(payload: new byte[] { 1, 2, 3 }) });
        ModPackage second = ModTestFixtures.CreatePackage(
            contents: new[] { ModTestFixtures.CreateContent(payload: new byte[] { 1, 2, 4 }) });

        Assert.NotEqual(ModContentHash.Compute(first), ModContentHash.Compute(second));
    }

    [Fact]
    public void Compute_HashFormat_IsSha256LowercaseHex()
    {
        string hash = ModTestFixtures.CreatePackage().Manifest.ContentHash;

        Assert.StartsWith("sha256:", hash, StringComparison.Ordinal);
        Assert.Equal(71, hash.Length);
    }

    [Fact]
    public void ModContentRecord_PayloadArrayMutated_PayloadIsUnchanged()
    {
        byte[] payload = { 1, 2, 3 };
        ModContentRecord record = ModTestFixtures.CreateContent(payload: payload);

        payload[0] = 9;

        Assert.Equal(new byte[] { 1, 2, 3 }, record.Payload.ToArray());
    }

    [Fact]
    public void ModPackage_OriginalCollectionsMutated_ContentsAreUnchanged()
    {
        List<ModContentRecord> contents = new() { ModTestFixtures.CreateContent() };
        List<string> paths = new() { "content/definition.json" };
        ModPackage package = ModTestFixtures.CreatePackage(
            contents: contents,
            relativeFilePaths: paths);

        contents.Clear();
        paths.Clear();

        Assert.Single(package.Contents);
        Assert.Single(package.RelativeFilePaths);
    }

    [Fact]
    public void ModManifest_OriginalListsMutated_ManifestIsUnchanged()
    {
        List<string> capabilities = new() { "query.spatial.read" };
        List<ModDependency> dependencies = new() { new ModDependency("other.mod", ">=1.0.0 <2.0.0", false) };
        ModManifest manifest = ModTestFixtures.CreateManifest(
            dependencies: dependencies,
            requestedCapabilities: capabilities);

        capabilities.Add("query.other");
        dependencies.Clear();

        Assert.Single(manifest.RequestedCapabilities);
        Assert.Single(manifest.Dependencies);
    }

    [Fact]
    public void ModPackage_EqualContentWithDistinctCollections_AreEqual()
    {
        ModPackage first = ModTestFixtures.CreatePackage();
        ModPackage second = ModTestFixtures.CreatePackage();

        Assert.Equal(first, second);
        Assert.Equal(first.GetHashCode(), second.GetHashCode());
    }
}

internal static class ModTestFixtures
{
    public static ModSemanticVersion HostApiVersion => new(1, 2, 0);

    public static ModHostCapabilityPolicy EmptyPolicy()
    {
        return new ModHostCapabilityPolicy(
            Array.Empty<string>(),
            Array.Empty<CapabilityGrant>(),
            "host");
    }

    public static ModHostCapabilityPolicy CreatePolicy(
        IEnumerable<string>? known = null,
        IEnumerable<CapabilityGrant>? grants = null,
        string hostAuthorityId = "host")
    {
        return new ModHostCapabilityPolicy(known, grants, hostAuthorityId);
    }

    public static ModManifest CreateManifest(
        string modId = "publisher.mod",
        string version = "1.0.0",
        string apiRange = ">=1.0.0 <2.0.0",
        ModTrustLevel trustLevel = ModTrustLevel.L1Rules,
        IReadOnlyList<ModDependency>? dependencies = null,
        IReadOnlyList<string>? requestedCapabilities = null,
        string? contentHash = null,
        IReadOnlyList<SchemaId>? ownedSchemas = null)
    {
        IReadOnlyList<SchemaId> schemas = ownedSchemas ?? new[] { new SchemaId(modId + ".schema") };
        return new ModManifest(
            modId!,
            version,
            apiRange,
            trustLevel,
            dependencies ?? Array.Empty<ModDependency>(),
            requestedCapabilities ?? Array.Empty<string>(),
            contentHash ?? "sha256:" + new string('0', 64),
            schemas);
    }

    public static ModContentRecord CreateContent(
        string modId = "publisher.mod",
        string? contentId = null,
        ModContentKind kind = ModContentKind.Definition,
        SchemaId? schema = null,
        int schemaVersion = 1,
        byte[]? payload = null,
        bool requiredForActivation = true)
    {
        SchemaId effectiveSchema = schema ?? new SchemaId(modId + ".schema");
        return new ModContentRecord(
            kind,
            contentId ?? modId + ".definition.item",
            effectiveSchema,
            schemaVersion,
            payload ?? new byte[] { 1, 2, 3 },
            requiredForActivation);
    }

    public static ModPackage CreatePackage(
        ModManifest? manifest = null,
        IReadOnlyList<ModContentRecord>? contents = null,
        IReadOnlyList<string>? relativeFilePaths = null,
        string? contentHashOverride = null)
    {
        ModManifest effectiveManifest = manifest ?? CreateManifest();
        string modId = effectiveManifest.ModId ?? string.Empty;
        SchemaId defaultSchema = effectiveManifest.OwnedSchemas is { Count: > 0 }
            ? effectiveManifest.OwnedSchemas[0]
            : new SchemaId("publisher.mod.schema");
        IReadOnlyList<ModContentRecord> effectiveContents = contents ?? new[]
        {
            new ModContentRecord(
                ModContentKind.Definition,
                modId + ".definition.item",
                defaultSchema,
                1,
                new byte[] { 1, 2, 3 },
                true),
        };
        IReadOnlyList<string> effectivePaths = relativeFilePaths ?? new[] { "content/definition.json" };
        string hash = contentHashOverride ?? ModContentHash.Compute(new ModPackage(
            effectiveManifest,
            effectiveContents,
            effectivePaths));
        ModManifest finalManifest = new(
            effectiveManifest.ModId!,
            effectiveManifest.Version,
            effectiveManifest.ApiRange,
            effectiveManifest.TrustLevel,
            effectiveManifest.Dependencies,
            effectiveManifest.RequestedCapabilities,
            hash,
            effectiveManifest.OwnedSchemas);
        return new ModPackage(finalManifest, effectiveContents, effectivePaths);
    }
}
