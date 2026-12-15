using Gsr.Abstractions.Definitions;
using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Results;
using Gsr.Abstractions.Serialization;
using Gsr.Runtime.Definitions;
using Xunit;

namespace Gsr.Runtime.UnitTests.Definitions;

public sealed class DefinitionRegistryResolutionTests
{
    [Fact]
    public void Get_RegisteredDefinition_ReturnsAllFields()
    {
        using DefinitionRegistry registry = new();
        DefinitionRecord definition = Definition(
            payloadSchema: "gsr.schema.weapon",
            payloadSchemaVersion: 7,
            ownerModuleId: "gsr.test.module",
            requiredForActivation: true,
            payload: [4, 5, 6]);
        registry.Register(definition);

        Result<DefinitionRecord> result = registry.Get(definition.Reference);

        Assert.True(result.IsSuccess);
        Assert.Equal(definition.Reference, result.Value.Reference);
        Assert.Equal(new SchemaId("gsr.schema.weapon"), result.Value.PayloadSchema);
        Assert.Equal(7, result.Value.PayloadSchemaVersion);
        Assert.Equal("gsr.test.module", result.Value.OwnerModuleId);
        Assert.True(result.Value.RequiredForActivation);
        Assert.Equal(new byte[] { 4, 5, 6 }, result.Value.Payload.Span.ToArray());
    }

    [Fact]
    public void Get_MatchingIdVersionDifferentHash_ReturnsNotFound()
    {
        using DefinitionRegistry registry = new();
        DefinitionRecord definition = Definition(contentHash: "sha256:registered");
        registry.Register(definition);
        DefinitionRef requested = Reference(
            "gsr.combat",
            "weapon",
            1,
            0,
            0,
            "sha256:other");

        Result<DefinitionRecord> result = registry.Get(requested);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.NotFound, result.Error.Code);
    }

    [Fact]
    public void Get_DifferentVersion_ReturnsNotFound()
    {
        using DefinitionRegistry registry = new();
        DefinitionRecord definition = Definition(major: 1);
        registry.Register(definition);
        DefinitionRef requested = Reference(
            "gsr.combat",
            "weapon",
            2,
            0,
            0,
            "sha256:aaa");

        Result<DefinitionRecord> result = registry.Get(requested);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.NotFound, result.Error.Code);
    }

    [Fact]
    public void Get_UnknownDefinitionId_ReturnsNotFound()
    {
        using DefinitionRegistry registry = new();
        DefinitionRef requested = Reference(
            "gsr.unknown",
            "missing",
            1,
            0,
            0,
            "sha256:aaa");

        Result<DefinitionRecord> result = registry.Get(requested);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.NotFound, result.Error.Code);
    }

    [Fact]
    public void Get_DefaultReference_ReturnsValidationFailed()
    {
        using DefinitionRegistry registry = new();

        Result<DefinitionRecord> result = registry.Get(default);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Fact]
    public void Get_EmptyContentHash_ReturnsValidationFailed()
    {
        using DefinitionRegistry registry = new();
        DefinitionRef requested = Reference("gsr.combat", "weapon", 1, 0, 0, string.Empty);

        Result<DefinitionRecord> result = registry.Get(requested);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Fact]
    public void Get_InvalidVersion_ReturnsValidationFailed()
    {
        using DefinitionRegistry registry = new();
        DefinitionRef requested = Reference("gsr.combat", "weapon", 1, 0, 0, "sha256:aaa") with
        {
            Version = new DefinitionVersion(-1, 0, 0),
        };

        Result<DefinitionRecord> result = registry.Get(requested);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Fact]
    public void Get_RetiredDefinition_ReturnsNotFound()
    {
        using DefinitionRegistry registry = new();
        DefinitionRecord definition = Definition();
        registry.Register(definition);
        registry.Retire(definition.Reference);

        Result<DefinitionRecord> result = registry.Get(definition.Reference);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.NotFound, result.Error.Code);
    }

    [Fact]
    public void Get_MultipleVersions_ReturnsExactVersionAndPayload()
    {
        using DefinitionRegistry registry = new();
        DefinitionRecord first = Definition(major: 1, contentHash: "sha256:v1", payload: [1, 1, 1]);
        DefinitionRecord second = Definition(major: 2, contentHash: "sha256:v2", payload: [2, 2, 2]);
        registry.Register(first);
        registry.Register(second);

        Result<DefinitionRecord> result = registry.Get(first.Reference);

        Assert.Equal(first.Reference, result.Value.Reference);
        Assert.Equal(new byte[] { 1, 1, 1 }, result.Value.Payload.Span.ToArray());
    }

    [Fact]
    public void Resolve_SingleVersion_ReturnsRegisteredReference()
    {
        using DefinitionRegistry registry = new();
        DefinitionRecord definition = Definition();
        registry.Register(definition);

        Result<DefinitionRef> result = registry.Resolve(definition.Reference.Id);

        Assert.True(result.IsSuccess);
        Assert.Equal(definition.Reference, result.Value);
    }

    [Fact]
    public void Resolve_MultipleVersions_ReturnsHighestSemanticVersion()
    {
        using DefinitionRegistry registry = new();
        DefinitionRecord versionOneTwo = Definition(major: 1, minor: 2, contentHash: "sha256:1.2");
        DefinitionRecord versionTwo = Definition(major: 2, minor: 0, contentHash: "sha256:2.0");
        DefinitionRecord versionOneTen = Definition(major: 1, minor: 10, contentHash: "sha256:1.10");
        registry.Register(versionOneTwo);
        registry.Register(versionTwo);
        registry.Register(versionOneTen);

        Result<DefinitionRef> result = registry.Resolve(versionTwo.Reference.Id);

        Assert.Equal(versionTwo.Reference, result.Value);
    }

    [Fact]
    public void Resolve_MinorTenVersusMinorTwo_ReturnsMinorTen()
    {
        using DefinitionRegistry registry = new();
        DefinitionRecord versionOneTwo = Definition(major: 1, minor: 2, contentHash: "sha256:1.2");
        DefinitionRecord versionOneTen = Definition(major: 1, minor: 10, contentHash: "sha256:1.10");
        registry.Register(versionOneTwo);
        registry.Register(versionOneTen);

        Result<DefinitionRef> result = registry.Resolve(versionOneTwo.Reference.Id);

        Assert.Equal(versionOneTen.Reference, result.Value);
    }

    [Fact]
    public void Resolve_LowerVersionRegisteredLast_KeepsHigherVersionActive()
    {
        using DefinitionRegistry registry = new();
        DefinitionRecord higher = Definition(major: 2, contentHash: "sha256:v2");
        DefinitionRecord lower = Definition(major: 1, contentHash: "sha256:v1");
        registry.Register(higher);
        registry.Register(lower);

        Result<DefinitionRef> result = registry.Resolve(higher.Reference.Id);

        Assert.Equal(higher.Reference, result.Value);
    }

    [Fact]
    public void Resolve_RetiredHighestVersion_FallsBackToNextHighest()
    {
        using DefinitionRegistry registry = new();
        DefinitionRecord oldest = Definition(major: 1, minor: 0, contentHash: "sha256:v1");
        DefinitionRecord middle = Definition(major: 1, minor: 1, contentHash: "sha256:v11");
        DefinitionRecord newest = Definition(major: 2, minor: 0, contentHash: "sha256:v2");
        registry.Register(oldest);
        registry.Register(middle);
        registry.Register(newest);
        registry.Retire(newest.Reference);

        Result<DefinitionRef> result = registry.Resolve(newest.Reference.Id);

        Assert.Equal(middle.Reference, result.Value);
    }

    [Fact]
    public void Resolve_AllVersionsRetired_ReturnsNotFound()
    {
        using DefinitionRegistry registry = new();
        DefinitionRecord definition = Definition();
        registry.Register(definition);
        registry.Retire(definition.Reference);

        Result<DefinitionRef> result = registry.Resolve(definition.Reference.Id);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.NotFound, result.Error.Code);
    }

    [Fact]
    public void Resolve_UnknownDefinitionId_ReturnsNotFound()
    {
        using DefinitionRegistry registry = new();
        DefinitionId id = DefinitionId.Create("gsr.unknown", "missing").Value;

        Result<DefinitionRef> result = registry.Resolve(id);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.NotFound, result.Error.Code);
    }

    [Fact]
    public void Resolve_DefaultDefinitionId_ReturnsValidationFailed()
    {
        using DefinitionRegistry registry = new();

        Result<DefinitionRef> result = registry.Resolve(default);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    private static DefinitionRecord Definition(
        string ns = "gsr.combat",
        string name = "weapon",
        int major = 1,
        int minor = 0,
        int patch = 0,
        string contentHash = "sha256:aaa",
        string payloadSchema = "gsr.schema.weapon",
        int payloadSchemaVersion = 1,
        string ownerModuleId = "gsr.test.module",
        bool requiredForActivation = false,
        byte[]? payload = null)
    {
        DefinitionId id = DefinitionId.Create(ns, name).Value;
        DefinitionRef reference = new(id, new DefinitionVersion(major, minor, patch), contentHash);
        return new DefinitionRecord(
            reference,
            new SchemaId(payloadSchema),
            payloadSchemaVersion,
            ownerModuleId,
            requiredForActivation,
            new ReadOnlyMemory<byte>(payload ?? [1, 2, 3]));
    }

    private static DefinitionRef Reference(
        string ns,
        string name,
        int major,
        int minor,
        int patch,
        string contentHash)
    {
        DefinitionId id = DefinitionId.Create(ns, name).Value;
        return new DefinitionRef(id, new DefinitionVersion(major, minor, patch), contentHash);
    }
}
