using Gsr.Abstractions.Definitions;
using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Results;
using Gsr.Abstractions.Serialization;
using Gsr.Runtime.Definitions;
using Xunit;

namespace Gsr.Runtime.UnitTests.Definitions;

public sealed class DefinitionRegistryRegistrationTests
{
    [Fact]
    public void Register_ValidDefinition_ReturnsSuccess()
    {
        using DefinitionRegistry registry = new();

        Result<Unit> result = registry.Register(Definition());

        Assert.True(result.IsSuccess);
        Assert.Equal(Unit.Value, result.Value);
    }

    [Fact]
    public void Register_NullDefinition_ReturnsInvalidArgument()
    {
        using DefinitionRegistry registry = new();

        Result<Unit> result = registry.Register(null!);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.InvalidArgument, result.Error.Code);
    }

    [Fact]
    public void Register_DefaultDefinitionId_ReturnsValidationFailed()
    {
        using DefinitionRegistry registry = new();
        DefinitionRecord definition = Definition() with { Reference = new DefinitionRef(default, new DefinitionVersion(1, 0, 0), "sha256:aaa") };

        Result<Unit> result = registry.Register(definition);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Theory]
    [InlineData(-1, 0, 0)]
    [InlineData(0, -1, 0)]
    [InlineData(0, 0, -1)]
    public void Register_NegativeDefinitionVersion_ReturnsValidationFailed(int major, int minor, int patch)
    {
        using DefinitionRegistry registry = new();
        DefinitionRef reference = new(
            DefinitionId.Create("gsr.combat", "weapon").Value,
            new DefinitionVersion(major, minor, patch),
            "sha256:aaa");
        DefinitionRecord definition = Definition() with { Reference = reference };

        Result<Unit> result = registry.Register(definition);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Register_BlankContentHash_ReturnsValidationFailed(string? contentHash)
    {
        using DefinitionRegistry registry = new();
        DefinitionRecord definition = Definition(contentHash: contentHash!);

        Result<Unit> result = registry.Register(definition);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Register_BlankPayloadSchema_ReturnsValidationFailed(string? payloadSchema)
    {
        using DefinitionRegistry registry = new();
        DefinitionRecord definition = Definition() with { PayloadSchema = new SchemaId(payloadSchema!) };

        Result<Unit> result = registry.Register(definition);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void Register_NonPositivePayloadSchemaVersion_ReturnsValidationFailed(int payloadSchemaVersion)
    {
        using DefinitionRegistry registry = new();
        DefinitionRecord definition = Definition() with { PayloadSchemaVersion = payloadSchemaVersion };

        Result<Unit> result = registry.Register(definition);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Register_BlankOwnerModuleId_ReturnsValidationFailed(string? ownerModuleId)
    {
        using DefinitionRegistry registry = new();
        DefinitionRecord definition = Definition() with { OwnerModuleId = ownerModuleId! };

        Result<Unit> result = registry.Register(definition);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Fact]
    public void Register_EmptyPayload_ReturnsValidationFailed()
    {
        using DefinitionRegistry registry = new();
        DefinitionRecord definition = Definition(payload: []);

        Result<Unit> result = registry.Register(definition);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Fact]
    public void Register_DefaultPayload_ReturnsValidationFailed()
    {
        using DefinitionRegistry registry = new();
        DefinitionRecord definition = Definition() with { Payload = default };

        Result<Unit> result = registry.Register(definition);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Fact]
    public void Register_DuplicateSameIdVersionHash_IsIdempotentSuccess()
    {
        using DefinitionRegistry registry = new();
        DefinitionRecord definition = Definition();
        registry.Register(definition);

        Result<Unit> result = registry.Register(Definition());

        Assert.True(result.IsSuccess);
        Assert.Equal(Unit.Value, result.Value);
    }

    [Fact]
    public void Register_DuplicateSameIdVersionHash_KeepsSingleCatalogEntry()
    {
        using DefinitionRegistry registry = new();
        DefinitionRecord definition = Definition();
        registry.Register(definition);
        registry.Register(Definition());

        IReadOnlyList<DefinitionRef> entries = registry.Enumerate("gsr");

        Assert.Equal(new[] { definition.Reference }, entries.ToArray());
    }

    [Fact]
    public void Register_SameIdVersionDifferentHash_ReturnsDuplicateIdentity()
    {
        using DefinitionRegistry registry = new();
        registry.Register(Definition(contentHash: "sha256:first"));

        Result<Unit> result = registry.Register(Definition(contentHash: "sha256:second"));

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.DuplicateIdentity, result.Error.Code);
    }

    [Fact]
    public void Register_SameIdVersionDifferentHash_ReportsBothHashesInDetail()
    {
        using DefinitionRegistry registry = new();
        registry.Register(Definition(contentHash: "sha256:first"));

        Result<Unit> result = registry.Register(Definition(contentHash: "sha256:second"));

        Assert.Contains("sha256:first", result.Error.Detail, StringComparison.Ordinal);
        Assert.Contains("sha256:second", result.Error.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public void Register_SameIdVersionDifferentHash_KeepsOriginalDefinition()
    {
        using DefinitionRegistry registry = new();
        DefinitionRecord original = Definition(contentHash: "sha256:first", payload: [1, 2, 3]);
        registry.Register(original);
        registry.Register(Definition(contentHash: "sha256:second", payload: [9, 9, 9]));

        Result<DefinitionRecord> stored = registry.Get(original.Reference);

        Assert.Equal(new byte[] { 1, 2, 3 }, stored.Value.Payload.Span.ToArray());
    }

    [Fact]
    public void Register_SameIdVersionHashDifferentPayload_ReturnsValidationFailed()
    {
        using DefinitionRegistry registry = new();
        registry.Register(Definition(payload: [1, 2, 3]));

        Result<Unit> result = registry.Register(Definition(payload: [1, 2, 4]));

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Fact]
    public void Register_SameIdVersionHashDifferentOwnerModule_ReturnsValidationFailed()
    {
        using DefinitionRegistry registry = new();
        registry.Register(Definition(ownerModuleId: "gsr.owner.a"));

        Result<Unit> result = registry.Register(Definition(ownerModuleId: "gsr.owner.b"));

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Fact]
    public void Register_DifferentVersions_ReturnsSuccessForEach()
    {
        using DefinitionRegistry registry = new();
        registry.Register(Definition(major: 1, contentHash: "sha256:v1"));

        Result<Unit> result = registry.Register(Definition(major: 2, contentHash: "sha256:v2"));

        Assert.True(result.IsSuccess);
        Assert.Equal(Unit.Value, result.Value);
    }

    [Fact]
    public void Register_SameVersionDifferentDefinitionId_ReturnsSuccess()
    {
        using DefinitionRegistry registry = new();
        registry.Register(Definition(name: "weapon"));
        DefinitionRecord armor = Definition(name: "armor", payloadSchema: "gsr.schema.armor", payload: [4, 5, 6]);

        Result<Unit> result = registry.Register(armor);

        Assert.True(result.IsSuccess);
        Assert.Equal(Unit.Value, result.Value);
    }

    [Fact]
    public void Register_AfterRetireSameContent_ReactivatesDefinition()
    {
        using DefinitionRegistry registry = new();
        DefinitionRecord definition = Definition();
        registry.Register(definition);
        registry.Retire(definition.Reference);

        Result<Unit> result = registry.Register(definition);

        Assert.True(result.IsSuccess);
        Assert.Equal(definition.Reference, registry.Resolve(definition.Reference.Id).Value);
    }

    [Fact]
    public void Register_AfterRetireDifferentHash_ReturnsDuplicateIdentity()
    {
        using DefinitionRegistry registry = new();
        DefinitionRecord definition = Definition(contentHash: "sha256:first");
        registry.Register(definition);
        registry.Retire(definition.Reference);

        Result<Unit> result = registry.Register(Definition(contentHash: "sha256:second"));

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.DuplicateIdentity, result.Error.Code);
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
}
