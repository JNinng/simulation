using System.Runtime.InteropServices;
using Gsr.Abstractions.Definitions;
using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Results;
using Gsr.Abstractions.Serialization;
using Gsr.Runtime.Definitions;
using Xunit;

namespace Gsr.Runtime.UnitTests.Definitions;

public sealed class DefinitionRegistryPayloadIsolationTests
{
    [Fact]
    public void Register_ExternalPayloadMutation_DoesNotChangeStoredPayload()
    {
        using DefinitionRegistry registry = new();
        byte[] payload = [1, 2, 3];
        DefinitionRecord definition = Definition(payload);
        registry.Register(definition);
        payload[0] = 99;

        Result<DefinitionRecord> result = registry.Get(definition.Reference);

        Assert.Equal(new byte[] { 1, 2, 3 }, result.Value.Payload.Span.ToArray());
    }

    [Fact]
    public void Get_MutatingReturnedPayload_DoesNotChangeStoredPayload()
    {
        using DefinitionRegistry registry = new();
        DefinitionRecord definition = Definition([1, 2, 3]);
        registry.Register(definition);
        Result<DefinitionRecord> first = registry.Get(definition.Reference);
        MemoryMarshal.AsMemory(first.Value.Payload).Span[0] = 99;

        Result<DefinitionRecord> second = registry.Get(definition.Reference);

        Assert.Equal(new byte[] { 1, 2, 3 }, second.Value.Payload.Span.ToArray());
    }

    [Fact]
    public void Get_SuccessiveCalls_ReturnIndependentPayloadCopies()
    {
        using DefinitionRegistry registry = new();
        DefinitionRecord definition = Definition([1, 2, 3]);
        registry.Register(definition);
        Result<DefinitionRecord> first = registry.Get(definition.Reference);
        Result<DefinitionRecord> second = registry.Get(definition.Reference);

        Assert.NotSame(
            MemoryMarshal.TryGetArray(first.Value.Payload, out ArraySegment<byte> firstSegment) ? firstSegment.Array : null,
            MemoryMarshal.TryGetArray(second.Value.Payload, out ArraySegment<byte> secondSegment) ? secondSegment.Array : null);
    }

    [Fact]
    public void RebuildFromContentSet_ExternalPayloadMutation_DoesNotChangeStoredPayload()
    {
        byte[] payload = [1, 2, 3];
        DefinitionRecord definition = Definition(payload);
        Result<DefinitionRegistry> rebuild = DefinitionRegistry.RebuildFromContentSet([definition]);
        using DefinitionRegistry registry = rebuild.Value;
        payload[0] = 99;

        Result<DefinitionRecord> result = registry.Get(definition.Reference);

        Assert.Equal(new byte[] { 1, 2, 3 }, result.Value.Payload.Span.ToArray());
    }

    private static DefinitionRecord Definition(byte[] payload)
    {
        DefinitionId id = DefinitionId.Create("gsr.combat", "weapon").Value;
        DefinitionRef reference = new(id, new DefinitionVersion(1, 0, 0), "sha256:aaa");
        return new DefinitionRecord(
            reference,
            new SchemaId("gsr.schema.weapon"),
            1,
            "gsr.test.module",
            false,
            new ReadOnlyMemory<byte>(payload));
    }
}
