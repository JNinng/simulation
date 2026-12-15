using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Lifecycle;
using Xunit;

namespace Gsr.Abstractions.UnitTests.Identity;

public sealed class OwnedResourceKeyTests
{
    [Fact]
    public void Construct_PreservesOwnerResourceKindAndResource()
    {
        StableId owner = new(1, 2);
        StableId resource = new(3, 4);
        OwnedResourceKey key = new(owner, "gsr.time.timer", resource);

        Assert.Equal(owner, key.OwnerInstanceId);
        Assert.Equal("gsr.time.timer", key.ResourceKindId);
        Assert.Equal(resource, key.ResourceId);
    }

    [Fact]
    public void Equality_SameValues_AreEqual()
    {
        OwnedResourceKey first = new(new StableId(1, 2), "gsr.attribute.modifier", new StableId(3, 4));
        OwnedResourceKey second = new(new StableId(1, 2), "gsr.attribute.modifier", new StableId(3, 4));

        Assert.Equal(first, second);
    }

    [Fact]
    public void Equality_DifferentResourceKind_IsNotEqual()
    {
        OwnedResourceKey first = new(new StableId(1, 2), "gsr.attribute.modifier", new StableId(3, 4));
        OwnedResourceKey second = new(new StableId(1, 2), "gsr.time.timer", new StableId(3, 4));

        Assert.NotEqual(first, second);
    }
}
