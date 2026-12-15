using System.Reflection;
using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Results;
using Xunit;

namespace Gsr.Abstractions.UnitTests.Identity;

public sealed class ObjectRefTests
{
    private static readonly WorldId WorldA = new(1, 1);
    private static readonly WorldId WorldB = new(2, 2);
    private static readonly ObjectKindId Kind = ObjectKindId.Create("gsr.entity").Value;
    private static readonly StableId Id = new(10, 20);

    [Fact]
    public void Create_ValidParts_ReturnsObjectRefWithParts()
    {
        Result<ObjectRef> result = ObjectRef.Create(WorldA, Kind, Id);

        Assert.True(result.IsSuccess);
        Assert.Equal(WorldA, result.Value.World);
        Assert.Equal(Kind, result.Value.Kind);
        Assert.Equal(Id, result.Value.Id);
    }

    [Fact]
    public void Create_EmptyWorld_ReturnsInvalidArgumentFailure()
    {
        Result<ObjectRef> result = ObjectRef.Create(new WorldId(0, 0), Kind, Id);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.InvalidArgument, result.Error.Code);
        Assert.Equal("ObjectRef has an empty identity part.", result.Error.Message);
    }

    [Fact]
    public void Create_EmptyStableId_ReturnsInvalidArgumentFailure()
    {
        Result<ObjectRef> result = ObjectRef.Create(WorldA, Kind, new StableId(0, 0));

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.InvalidArgument, result.Error.Code);
        Assert.Equal("ObjectRef has an empty identity part.", result.Error.Message);
    }

    [Fact]
    public void Create_DefaultKind_ReturnsInvalidArgumentFailure()
    {
        Result<ObjectRef> result = ObjectRef.Create(WorldA, default, Id);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.InvalidArgument, result.Error.Code);
        Assert.Equal("ObjectRef has an empty identity part.", result.Error.Message);
    }

    [Fact]
    public void Create_SameStableIdInDifferentWorlds_ProducesDistinctRefs()
    {
        ObjectRef first = ObjectRef.Create(WorldA, Kind, Id).Value;
        ObjectRef second = ObjectRef.Create(WorldB, Kind, Id).Value;

        Assert.NotEqual(first, second);
    }

    [Fact]
    public void Equality_SameParts_AreEqual()
    {
        ObjectRef first = ObjectRef.Create(WorldA, Kind, Id).Value;
        ObjectRef second = ObjectRef.Create(WorldA, Kind, Id).Value;

        Assert.Equal(first, second);
    }

    [Fact]
    public void DefinitionRef_Construct_PreservesIdVersionAndContentHash()
    {
        DefinitionId definitionId = DefinitionId.Create("gsr", "rule.damage").Value;
        DefinitionVersion version = new(1, 2, 3);
        DefinitionRef reference = new(definitionId, version, "sha256:abc");

        Assert.Equal(definitionId, reference.Id);
        Assert.Equal(version, reference.Version);
        Assert.Equal("sha256:abc", reference.ContentHash);
    }

    [Fact]
    public void WorldLink_Construct_PreservesSourceTargetAndLinkId()
    {
        StableId linkId = new(99, 100);
        WorldLink link = new(WorldA, WorldB, linkId);

        Assert.Equal(WorldA, link.SourceWorld);
        Assert.Equal(WorldB, link.TargetWorld);
        Assert.Equal(linkId, link.LinkId);
    }

    [Fact]
    public void PublicSurface_ContainsNoRuntimeHandleToObjectRefConversion()
    {
        const BindingFlags Flags = BindingFlags.Public | BindingFlags.Static;
        MethodInfo[] runtimeHandleConversions = typeof(RuntimeHandle)
            .GetMethods(Flags)
            .Where(method => method.Name is "op_Implicit" or "op_Explicit")
            .ToArray();
        MethodInfo[] objectRefConversions = typeof(ObjectRef)
            .GetMethods(Flags)
            .Where(method => method.Name is "op_Implicit" or "op_Explicit")
            .ToArray();

        Assert.Empty(runtimeHandleConversions);
        Assert.Empty(objectRefConversions);
    }
}
