using Gsr.Abstractions.Definitions;
using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Results;
using Gsr.Abstractions.Serialization;
using Gsr.Runtime.Definitions;
using Xunit;

namespace Gsr.Runtime.UnitTests.Definitions;

public sealed class DefinitionRegistryContractTests
{
    [Fact]
    public void DefinitionRecord_Construction_PreservesAllFields()
    {
        DefinitionId id = DefinitionId.Create("gsr.combat", "weapon").Value;
        DefinitionRef reference = new(id, new DefinitionVersion(1, 2, 3), "sha256:aaa");
        byte[] payload = [1, 2, 3];

        DefinitionRecord record = new(
            reference,
            new SchemaId("gsr.schema.weapon"),
            4,
            "gsr.test.module",
            true,
            new ReadOnlyMemory<byte>(payload));

        Assert.Equal(reference, record.Reference);
        Assert.Equal(new SchemaId("gsr.schema.weapon"), record.PayloadSchema);
        Assert.Equal(4, record.PayloadSchemaVersion);
        Assert.Equal("gsr.test.module", record.OwnerModuleId);
        Assert.True(record.RequiredForActivation);
        Assert.Equal(new byte[] { 1, 2, 3 }, record.Payload.Span.ToArray());
    }

    [Fact]
    public void DefinitionReferenceDiagnostic_Construction_PreservesFields()
    {
        ObjectKindId kind = ObjectKindId.Create("gsr.rule-instance").Value;
        StableId id = new(1, 2);
        DefinitionReferenceDiagnostic diagnostic = new(kind, id);

        Assert.Equal(kind, diagnostic.ReferenceKind);
        Assert.Equal(id, diagnostic.ReferenceId);
    }

    [Fact]
    public void DefinitionRegistry_ImplementsDefinitionRegistryContract()
    {
        using DefinitionRegistry registry = new();

        Assert.IsAssignableFrom<IDefinitionRegistry>(registry);
    }

    [Fact]
    public void Dispose_RepeatedCalls_DoNotThrow()
    {
        DefinitionRegistry registry = new();

        Exception? exception = Record.Exception(() =>
        {
            registry.Dispose();
            registry.Dispose();
        });

        Assert.Null(exception);
    }

    [Fact]
    public void Get_AfterDispose_ThrowsObjectDisposedException()
    {
        DefinitionRegistry registry = new();
        DefinitionRef reference = Reference("gsr.combat", "weapon", 1, 0, 0, "sha256:aaa");
        registry.Dispose();

        Assert.Throws<ObjectDisposedException>(() => registry.Get(reference));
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
