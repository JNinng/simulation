using System.Reflection;
using System.Runtime.CompilerServices;
using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Results;
using Gsr.Abstractions.Serialization;
using Gsr.Persistence.Contracts;
using Xunit;

namespace Gsr.Persistence.UnitTests.Contracts;

public sealed class PersistenceContractSurfaceTests
{
    private const string ContractsNamespace = "Gsr.Persistence.Contracts";

    [Fact]
    public void ExportedTypes_AllUsePersistenceContractsNamespace()
    {
        Type[] exportedTypes = typeof(SnapshotChunk).Assembly.GetExportedTypes();

        Assert.All(exportedTypes, type => Assert.Equal(ContractsNamespace, type.Namespace));
    }

    [Fact]
    public void ExportedTypes_MatchApprovedContractSet()
    {
        string[] names = typeof(SnapshotChunk)
            .Assembly
            .GetExportedTypes()
            .Select(type => type.Name)
            .OrderBy(name => name, StringComparer.Ordinal)
            .ToArray();

        Assert.Equal(
            new[]
            {
                "IMigrationStep",
                "IRestoreIdentityDirectory",
                "ISnapshotCodec",
                "ISnapshotParticipant",
                "ISnapshotStore",
                "OpaqueRecord",
                "RestoreIdentityDirectory",
                "RestoreLocator",
                "RestoreOptions",
                "RestoreStoreId",
                "SnapshotChunk",
                "SnapshotChunkId",
                "SnapshotContext",
                "SnapshotContractValidator",
                "SnapshotHeader",
                "SnapshotManifest",
                "SnapshotParticipantRegistry",
            },
            names);
    }

    [Fact]
    public void ApiPersist002Types_AreExportedFromPersistenceAbstractionsAssembly()
    {
        Type[] apiPersist002Types =
        [
            typeof(SnapshotHeader),
            typeof(SnapshotManifest),
            typeof(ISnapshotStore),
            typeof(ISnapshotCodec),
            typeof(IMigrationStep),
            typeof(RestoreOptions),
            typeof(OpaqueRecord),
        ];

        Assert.All(apiPersist002Types, type =>
        {
            Assert.Equal(ContractsNamespace, type.Namespace);
            Assert.Equal("Gsr.Persistence.Abstractions", type.Assembly.GetName().Name);
        });
    }

    [Fact]
    public void PersistenceJsonAssembly_DoesNotExportPersistenceContractsTypes()
    {
        string[] jsonExportedTypeNames = typeof(Gsr.Persistence.Json.SnapshotEnvelopeSerializer)
            .Assembly
            .GetExportedTypes()
            .Select(type => type.FullName ?? type.Name)
            .ToArray();

        Assert.DoesNotContain(ContractsNamespace + ".SnapshotHeader", jsonExportedTypeNames);
        Assert.DoesNotContain(ContractsNamespace + ".SnapshotManifest", jsonExportedTypeNames);
        Assert.DoesNotContain(ContractsNamespace + ".ISnapshotStore", jsonExportedTypeNames);
        Assert.DoesNotContain(ContractsNamespace + ".ISnapshotCodec", jsonExportedTypeNames);
        Assert.DoesNotContain(ContractsNamespace + ".IMigrationStep", jsonExportedTypeNames);
        Assert.DoesNotContain(ContractsNamespace + ".RestoreOptions", jsonExportedTypeNames);
        Assert.DoesNotContain(ContractsNamespace + ".OpaqueRecord", jsonExportedTypeNames);
    }

    [Fact]
    public void SnapshotContext_PublicProperties_MatchContract()
    {
        PropertyInfo[] properties = typeof(SnapshotContext)
            .GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .OrderBy(property => property.Name, StringComparer.Ordinal)
            .ToArray();

        Assert.Equal(
            new[] { "CompletedTick", "ContentSetHash", "RuntimeVersion", "SnapshotGeneration", "WorldId" },
            properties.Select(property => property.Name).ToArray());
        Assert.Equal(
            new[] { typeof(long), typeof(string), typeof(string), typeof(long), typeof(WorldId) },
            properties.Select(property => property.PropertyType).ToArray());
    }

    [Fact]
    public void SnapshotChunk_PublicProperties_MatchContract()
    {
        PropertyInfo[] properties = typeof(SnapshotChunk)
            .GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .OrderBy(property => property.Name, StringComparer.Ordinal)
            .ToArray();

        Assert.Equal(
            new[] { "Checksum", "ChunkId", "OwnerModuleId", "Payload", "Required", "Schema", "SchemaVersion" },
            properties.Select(property => property.Name).ToArray());
        Assert.Equal(
            new[]
            {
                typeof(string),
                typeof(SnapshotChunkId),
                typeof(string),
                typeof(ReadOnlyMemory<byte>),
                typeof(bool),
                typeof(SchemaId),
                typeof(int),
            },
            properties.Select(property => property.PropertyType).ToArray());
    }

    [Fact]
    public void RestoreLocator_PublicProperties_MatchContract()
    {
        PropertyInfo[] properties = typeof(RestoreLocator)
            .GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .OrderBy(property => property.Name, StringComparer.Ordinal)
            .ToArray();

        Assert.Equal(
            new[] { "Kind", "OwnerRecordId", "Store" },
            properties.Select(property => property.Name).ToArray());
        Assert.Equal(
            new[] { typeof(ObjectKindId), typeof(StableId), typeof(RestoreStoreId) },
            properties.Select(property => property.PropertyType).ToArray());
    }

    [Fact]
    public void SnapshotContext_Type_IsSealedClass()
    {
        Assert.True(typeof(SnapshotContext).IsSealed);
        Assert.False(typeof(SnapshotContext).IsValueType);
    }

    [Fact]
    public void SnapshotChunk_Type_IsSealedClass()
    {
        Assert.True(typeof(SnapshotChunk).IsSealed);
        Assert.False(typeof(SnapshotChunk).IsValueType);
    }

    [Theory]
    [InlineData(typeof(SnapshotContext))]
    [InlineData(typeof(SnapshotChunk))]
    public void SnapshotDto_PublicProperties_AreInitOnly(Type type)
    {
        PropertyInfo[] properties = type.GetProperties(BindingFlags.Public | BindingFlags.Instance);

        Assert.All(properties, property =>
        {
            MethodInfo? setter = property.SetMethod;
            Assert.NotNull(setter);
            Assert.Contains(
                typeof(IsExternalInit),
                setter.ReturnParameter.GetRequiredCustomModifiers());
        });
    }

    [Theory]
    [InlineData(typeof(SnapshotChunkId))]
    [InlineData(typeof(RestoreStoreId))]
    [InlineData(typeof(RestoreLocator))]
    public void StrongIdTypes_AreValueTypes(Type type)
    {
        Assert.True(type.IsValueType);
    }

    [Fact]
    public void ISnapshotParticipant_PublicShape_MatchesApiPersist001()
    {
        Type type = typeof(ISnapshotParticipant);

        Assert.Equal(ContractsNamespace, type.Namespace);
        Assert.Equal(typeof(string), type.GetProperty("ParticipantId")!.PropertyType);
        Assert.Equal(typeof(int), type.GetProperty("CaptureOrder")!.PropertyType);

        MethodInfo capture = type.GetMethod("Capture")!;
        Assert.Equal(typeof(IReadOnlyList<SnapshotChunk>), capture.ReturnType);
        ParameterInfo captureContext = Assert.Single(capture.GetParameters());
        Assert.True(captureContext.ParameterType.IsByRef);
        Assert.Equal(typeof(SnapshotContext), UnwrapByRef(captureContext.ParameterType));

        MethodInfo restorePrimary = type.GetMethod("RestorePrimary")!;
        Assert.Equal(typeof(Result<Unit>), restorePrimary.ReturnType);
        ParameterInfo[] primaryParameters = restorePrimary.GetParameters();
        Assert.Equal(3, primaryParameters.Length);
        Assert.True(primaryParameters[0].ParameterType.IsByRef);
        Assert.Equal(typeof(SnapshotContext), UnwrapByRef(primaryParameters[0].ParameterType));
        Assert.Equal(typeof(IReadOnlyList<SnapshotChunk>), primaryParameters[1].ParameterType);
        Assert.Equal(typeof(IRestoreIdentityDirectory), primaryParameters[2].ParameterType);

        MethodInfo restoreReferences = type.GetMethod("RestoreReferences")!;
        Assert.Equal(typeof(Result<Unit>), restoreReferences.ReturnType);
        ParameterInfo[] referenceParameters = restoreReferences.GetParameters();
        Assert.Equal(2, referenceParameters.Length);
        Assert.True(referenceParameters[0].ParameterType.IsByRef);
        Assert.Equal(typeof(SnapshotContext), UnwrapByRef(referenceParameters[0].ParameterType));
        Assert.Equal(typeof(IRestoreIdentityDirectory), referenceParameters[1].ParameterType);

        MethodInfo validateRestored = type.GetMethod("ValidateRestored")!;
        Assert.Equal(typeof(Result<Unit>), validateRestored.ReturnType);
        ParameterInfo validateContext = Assert.Single(validateRestored.GetParameters());
        Assert.True(validateContext.ParameterType.IsByRef);
        Assert.Equal(typeof(SnapshotContext), UnwrapByRef(validateContext.ParameterType));
    }

    [Fact]
    public void IRestoreIdentityDirectory_PublicShape_MatchesApiPersist001()
    {
        Type type = typeof(IRestoreIdentityDirectory);

        Assert.Equal(ContractsNamespace, type.Namespace);

        MethodInfo add = type.GetMethod("Add")!;
        Assert.Equal(typeof(Result<Unit>), add.ReturnType);
        ParameterInfo[] addParameters = add.GetParameters();
        Assert.Equal(2, addParameters.Length);
        Assert.Equal(typeof(ObjectRef), addParameters[0].ParameterType);
        Assert.Equal(typeof(RestoreLocator), addParameters[1].ParameterType);

        MethodInfo find = type.GetMethod("Find")!;
        Assert.Equal(typeof(Result<RestoreLocator>), find.ReturnType);
        ParameterInfo findReference = Assert.Single(find.GetParameters());
        Assert.Equal(typeof(ObjectRef), findReference.ParameterType);

        MethodInfo contains = type.GetMethod("Contains")!;
        Assert.Equal(typeof(bool), contains.ReturnType);
        ParameterInfo containsReference = Assert.Single(contains.GetParameters());
        Assert.Equal(typeof(ObjectRef), containsReference.ParameterType);
    }

    [Fact]
    public void ContractsAssembly_PublicSurface_DoesNotExposeRuntimeHandle()
    {
        List<string> violations = new();
        Type forbidden = typeof(RuntimeHandle);
        foreach (Type type in GetExportedTypesOrdered())
        {
            CollectTypeReference(type, forbidden, type.FullName ?? type.Name, violations);
        }

        Assert.Empty(violations);
    }

    [Fact]
    public void ContractsAssembly_PublicSurface_DoesNotUseObjectOrDynamic()
    {
        List<string> violations = new();
        foreach (Type type in GetExportedTypesOrdered())
        {
            CollectObjectOrDynamicUsage(type, violations);
        }

        Assert.Empty(violations);
    }

    private static Type[] GetExportedTypesOrdered()
    {
        return typeof(SnapshotChunk)
            .Assembly
            .GetExportedTypes()
            .OrderBy(type => type.FullName, StringComparer.Ordinal)
            .ToArray();
    }

    private static void CollectTypeReference(Type type, Type forbidden, string location, List<string> violations)
    {
        CheckTypeForReference(type, forbidden, location, violations);

        if (type.BaseType is not null)
        {
            CheckTypeForReference(type.BaseType, forbidden, location, violations);
        }

        foreach (Type implementedInterface in type.GetInterfaces())
        {
            CheckTypeForReference(implementedInterface, forbidden, location, violations);
        }

        foreach (FieldInfo field in type.GetFields(
            BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly))
        {
            CheckTypeForReference(field.FieldType, forbidden, location + "." + field.Name, violations);
        }

        foreach (PropertyInfo property in type.GetProperties(
            BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly))
        {
            CheckTypeForReference(property.PropertyType, forbidden, location + "." + property.Name, violations);
            foreach (ParameterInfo indexParameter in property.GetIndexParameters())
            {
                CheckTypeForReference(
                    indexParameter.ParameterType,
                    forbidden,
                    location + "." + property.Name + "[]",
                    violations);
            }
        }

        foreach (ConstructorInfo constructor in type.GetConstructors(
            BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly))
        {
            foreach (ParameterInfo parameter in constructor.GetParameters())
            {
                CheckTypeForReference(
                    parameter.ParameterType,
                    forbidden,
                    location + "..ctor(" + parameter.Name + ")",
                    violations);
            }
        }

        foreach (MethodInfo method in type.GetMethods(
            BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly))
        {
            CheckTypeForReference(
                method.ReturnType,
                forbidden,
                location + "." + method.Name + "()",
                violations);
            foreach (ParameterInfo parameter in method.GetParameters())
            {
                CheckTypeForReference(
                    parameter.ParameterType,
                    forbidden,
                    location + "." + method.Name + "(" + parameter.Name + ")",
                    violations);
            }
        }
    }

    private static void CheckTypeForReference(Type type, Type forbidden, string location, List<string> violations)
    {
        if (type.IsByRef || type.IsPointer || type.IsArray)
        {
            Type? elementType = type.GetElementType();
            if (elementType is not null)
            {
                CheckTypeForReference(elementType, forbidden, location, violations);
            }

            return;
        }

        if (type == forbidden)
        {
            violations.Add(location + " exposes " + forbidden.FullName + ".");
            return;
        }

        if (type.IsGenericParameter)
        {
            return;
        }

        if (type.IsGenericType)
        {
            if (!type.IsGenericTypeDefinition)
            {
                CheckTypeForReference(type.GetGenericTypeDefinition(), forbidden, location, violations);
            }

            foreach (Type argument in type.GetGenericArguments())
            {
                CheckTypeForReference(argument, forbidden, location, violations);
            }
        }
    }

    private static void CollectObjectOrDynamicUsage(Type type, List<string> violations)
    {
        foreach (FieldInfo field in type.GetFields(
            BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly))
        {
            string location = (type.FullName ?? type.Name) + "." + field.Name;
            CheckTypeForObjectOrDynamic(field.FieldType, location, violations);
            CheckDynamicAttribute(field, location, violations);
        }

        foreach (PropertyInfo property in type.GetProperties(
            BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly))
        {
            string location = (type.FullName ?? type.Name) + "." + property.Name;
            CheckTypeForObjectOrDynamic(property.PropertyType, location, violations);
            CheckDynamicAttribute(property, location, violations);
        }

        foreach (ConstructorInfo constructor in type.GetConstructors(
            BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly))
        {
            string location = (type.FullName ?? type.Name) + "..ctor";
            foreach (ParameterInfo parameter in constructor.GetParameters())
            {
                CheckTypeForObjectOrDynamic(parameter.ParameterType, location + "(" + parameter.Name + ")", violations);
                CheckDynamicAttribute(parameter, location + "(" + parameter.Name + ")", violations);
            }
        }

        foreach (MethodInfo method in type.GetMethods(
            BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly))
        {
            if (method.GetBaseDefinition().DeclaringType == typeof(object))
            {
                continue;
            }

            string location = (type.FullName ?? type.Name) + "." + method.Name;
            CheckTypeForObjectOrDynamic(method.ReturnType, location + "()", violations);
            CheckDynamicAttribute(method.ReturnParameter, location + "()", violations);
            foreach (ParameterInfo parameter in method.GetParameters())
            {
                CheckTypeForObjectOrDynamic(parameter.ParameterType, location + "(" + parameter.Name + ")", violations);
                CheckDynamicAttribute(parameter, location + "(" + parameter.Name + ")", violations);
            }
        }
    }

    private static void CheckTypeForObjectOrDynamic(Type type, string location, List<string> violations)
    {
        if (type.IsByRef || type.IsPointer || type.IsArray)
        {
            Type? elementType = type.GetElementType();
            if (elementType is not null)
            {
                CheckTypeForObjectOrDynamic(elementType, location, violations);
            }

            return;
        }

        if (type == typeof(object))
        {
            violations.Add(location + " uses object.");
            return;
        }

        if (type.IsGenericParameter)
        {
            return;
        }

        if (type.IsGenericType)
        {
            if (!type.IsGenericTypeDefinition)
            {
                CheckTypeForObjectOrDynamic(type.GetGenericTypeDefinition(), location, violations);
            }

            foreach (Type argument in type.GetGenericArguments())
            {
                CheckTypeForObjectOrDynamic(argument, location, violations);
            }
        }
    }

    private static void CheckDynamicAttribute(ICustomAttributeProvider provider, string location, List<string> violations)
    {
        if (provider.GetCustomAttributes(typeof(System.Runtime.CompilerServices.DynamicAttribute), false).Length > 0)
        {
            violations.Add(location + " uses dynamic.");
        }
    }

    private static Type UnwrapByRef(Type type)
    {
        return type.IsByRef ? type.GetElementType()! : type;
    }
}
