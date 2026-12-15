using System.Reflection;
using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Results;
using Gsr.Storage.Abstractions;
using Xunit;

namespace Gsr.Storage.UnitTests;

public sealed class StorageContractSurfaceTests
{
    [Fact]
    public void ComponentTypeId_Construction_PreservesValueAndEquality()
    {
        ComponentTypeId first = new("gsr.test.position");
        ComponentTypeId second = new("gsr.test.position");

        Assert.Equal("gsr.test.position", first.Value);
        Assert.Equal(first, second);
    }

    [Fact]
    public void QueryDescriptor_Construction_PreservesAllOfAndNoneOf()
    {
        ComponentTypeId[] allOf = [new ComponentTypeId("gsr.test.position")];
        ComponentTypeId[] noneOf = [new ComponentTypeId("gsr.test.disabled")];

        QueryDescriptor descriptor = new(allOf, noneOf);

        Assert.Same(allOf, descriptor.AllOf);
        Assert.Same(noneOf, descriptor.NoneOf);
    }

    [Fact]
    public void IEntityStore_WorldEpoch_IsGetOnlyUInt64()
    {
        PropertyInfo property = typeof(IEntityStore).GetProperty(nameof(IEntityStore.WorldEpoch))!;

        Assert.Equal(typeof(ulong), property.PropertyType);
        Assert.True(property.CanRead);
        Assert.False(property.CanWrite);
    }

    [Fact]
    public void IEntityStore_PublicMethodNames_MatchContractSurface()
    {
        string[] names = typeof(IEntityStore)
            .GetMethods(BindingFlags.Public | BindingFlags.Instance)
            .Where(static method => !method.IsSpecialName)
            .Select(static method => method.Name)
            .OrderBy(static name => name, StringComparer.Ordinal)
            .ToArray();

        Assert.Equal(
            [
                "ApplyStructuralChanges",
                "CreateEntity",
                "DestroyEntity",
                "IsAlive",
                "Query",
                "Read",
                "Remove",
                "Set",
            ],
            names);
    }

    [Fact]
    public void IEntityStore_ComponentAccessMethods_ConstrainStructComponentData()
    {
        foreach (string methodName in new[] { "Read", "Set", "Remove" })
        {
            MethodInfo method = Assert.Single(
                typeof(IEntityStore).GetMethods(BindingFlags.Public | BindingFlags.Instance),
                candidate => candidate.Name == methodName);
            Type genericArgument = Assert.Single(method.GetGenericArguments());

            Assert.True(genericArgument.GenericParameterAttributes.HasFlag(
                GenericParameterAttributes.NotNullableValueTypeConstraint));
            Assert.Contains(typeof(IComponentData), genericArgument.GetGenericParameterConstraints());
        }
    }

    [Fact]
    public void EntityCommandBuffer_PublicOperations_ReturnResultUnit()
    {
        MethodInfo[] operations = typeof(EntityCommandBuffer)
            .GetMethods(BindingFlags.Public | BindingFlags.Instance)
            .Where(static method => method.Name is "Create" or "Destroy" or "Set" or "Remove")
            .ToArray();

        Assert.Equal(4, operations.Length);
        Assert.All(operations, static operation => Assert.Equal(typeof(Result<Unit>), operation.ReturnType));
    }
}
