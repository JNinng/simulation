using System.Reflection;
using System.Runtime.CompilerServices;
using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Messages;
using Gsr.Abstractions.Numerics;
using Gsr.Abstractions.Results;
using Gsr.Abstractions.Serialization;
using Gsr.Rules.Abstractions;
using Xunit;

namespace Gsr.Rules.UnitTests.Contracts;

public sealed class RuleSupportingContractTests
{
    [Fact]
    public void TriggerKindId_Construction_PreservesValue()
    {
        TriggerKindId id = new("gsr.events.event-type");

        Assert.Equal("gsr.events.event-type", id.Value);
    }

    [Fact]
    public void ActionKindId_Construction_PreservesValue()
    {
        ActionKindId id = new("gsr.agriculture.add-soil-amendment");

        Assert.Equal("gsr.agriculture.add-soil-amendment", id.Value);
    }

    [Fact]
    public void TargetResolverId_Construction_PreservesValue()
    {
        TargetResolverId id = new("gsr.spatial.plots");

        Assert.Equal("gsr.spatial.plots", id.Value);
    }

    [Theory]
    [InlineData(RuleDependencyKind.Attribute, 1)]
    [InlineData(RuleDependencyKind.Field, 2)]
    [InlineData(RuleDependencyKind.Relation, 3)]
    [InlineData(RuleDependencyKind.Tag, 4)]
    [InlineData(RuleDependencyKind.Spatial, 5)]
    [InlineData(RuleDependencyKind.Event, 6)]
    [InlineData(RuleDependencyKind.Timer, 7)]
    [InlineData(RuleDependencyKind.Global, 8)]
    public void RuleDependencyKind_DefinedValue_MatchesContractNumber(RuleDependencyKind kind, int expected)
    {
        Assert.Equal((byte)expected, (byte)kind);
    }

    [Fact]
    public void RuleDependencyKey_Construction_PreservesKindAndNamespacedKey()
    {
        RuleDependencyKey key = new(RuleDependencyKind.Event, "gsr.combat.damage-resolved@1/gsr.combat.damage.type");

        Assert.Equal(RuleDependencyKind.Event, key.Kind);
        Assert.Equal("gsr.combat.damage-resolved@1/gsr.combat.damage.type", key.NamespacedKey);
    }

    [Fact]
    public void RulesAbstractionsAssembly_References_DoNotIncludeSchedulingOrRuntimeProjects()
    {
        string[] referenced = typeof(RuleDependencyKey)
            .Assembly
            .GetReferencedAssemblies()
            .Select(name => name.Name ?? string.Empty)
            .ToArray();

        Assert.DoesNotContain("Gsr.Scheduling", referenced);
        Assert.DoesNotContain("Gsr.Time", referenced);
        Assert.DoesNotContain("Gsr.Runtime", referenced);
        Assert.DoesNotContain("Gsr.Attributes", referenced);
        Assert.DoesNotContain("Gsr.Events", referenced);
    }

    [Fact]
    public void TriggerSubscription_Construction_PreservesPlanAndStableKey()
    {
        TriggerPlan plan = RuleContractTestData.TriggerPlan();
        TriggerSubscription subscription = new(plan, "subscription.fire-fertilizes-soil.v1");

        Assert.Same(plan, subscription.Plan);
        Assert.Equal("subscription.fire-fertilizes-soil.v1", subscription.StableSubscriptionKey);
    }

    [Fact]
    public void TriggerSignal_Construction_PreservesAllFields()
    {
        TriggerSignal signal = RuleContractTestData.Signal();

        Assert.Equal(new TriggerKindId("gsr.events.event-type"), signal.Kind);
        Assert.Equal(7, signal.SimulationTick);
        Assert.Equal(new TimePoint(RuleContractTestData.GameDomain, 70), signal.Time);
        Assert.Equal(new EventId(RuleContractTestData.Stable(30)), signal.EventId);
        Assert.Equal(new SchemaId(RuleContractTestData.DamageSchemaId), signal.PayloadSchema);
        Assert.Equal(1, signal.PayloadSchemaVersion);
        Assert.Equal(new byte[] { 4, 5, 6 }, signal.Payload.ToArray());
        Assert.Equal(RuleContractTestData.CreateObjectRef(3), signal.Subject);
        Assert.Equal(new CausalityId(RuleContractTestData.Stable(40)), signal.Causality);
    }

    [Fact]
    public void TriggerSignal_Time_CarriesTimeDomain()
    {
        TriggerSignal signal = RuleContractTestData.Signal();

        Assert.Equal(RuleContractTestData.GameDomain, signal.Time!.Value.Domain);
        Assert.Equal(70, signal.Time.Value.Units);
    }

    [Fact]
    public void TriggerSignal_OptionalFieldsNull_PreserveNull()
    {
        TriggerSignal signal = new(
            new TriggerKindId("gsr.explicit"),
            0,
            null,
            null,
            new SchemaId("gsr.test.payload"),
            1,
            ReadOnlyMemory<byte>.Empty,
            null,
            new CausalityId(RuleContractTestData.Stable(40)));

        Assert.Null(signal.Time);
        Assert.Null(signal.EventId);
        Assert.Null(signal.Subject);
    }

    [Fact]
    public void TriggerSignal_Payload_IsDefensivelyCopiedFromCallerBuffer()
    {
        byte[] source = new byte[] { 1, 2, 3 };
        TriggerSignal signal = RuleContractTestData.Signal() with { Payload = source };

        source[0] = 55;

        Assert.Equal(new byte[] { 1, 2, 3 }, signal.Payload.ToArray());
    }

    [Fact]
    public void TriggerSignal_EquivalentContent_IsValueEqualWithEqualHashCode()
    {
        TriggerSignal first = RuleContractTestData.Signal();
        TriggerSignal second = RuleContractTestData.Signal();

        Assert.Equal(first, second);
        Assert.Equal(first.GetHashCode(), second.GetHashCode());
    }

    [Fact]
    public void TriggerSignal_DifferentPayload_IsNotEqual()
    {
        TriggerSignal first = RuleContractTestData.Signal();
        TriggerSignal second = RuleContractTestData.Signal(payload: new byte[] { 9 });

        Assert.NotEqual(first, second);
    }

    [Fact]
    public void RuleWakeup_Construction_PreservesRuleInstanceAndSignal()
    {
        TriggerSignal signal = RuleContractTestData.Signal();

        RuleWakeup wakeup = new(RuleContractTestData.Stable(10), signal);

        Assert.Equal(RuleContractTestData.Stable(10), wakeup.RuleInstanceId);
        Assert.Same(signal, wakeup.Signal);
    }

    [Fact]
    public void IRuleQueryContext_PublicShape_MatchesApiRule003()
    {
        Type type = typeof(IRuleQueryContext);

        Assert.Equal(typeof(Result<bool>), type.GetMethod("IsAlive")!.ReturnType);
        Assert.Equal(
            new[] { typeof(ObjectRef) },
            type.GetMethod("IsAlive")!.GetParameters().Select(parameter => parameter.ParameterType).ToArray());

        MethodInfo readAttribute = type.GetMethod("ReadAttribute")!;
        Assert.Equal(typeof(Result<Fixed64>), readAttribute.ReturnType);
        Assert.Equal(
            new[] { typeof(ObjectRef), typeof(string) },
            readAttribute.GetParameters().Select(parameter => parameter.ParameterType).ToArray());

        MethodInfo readField = type.GetMethod("ReadField")!;
        Assert.Equal(typeof(Result<Fixed64>), readField.ReturnType);
        Assert.Equal(
            new[] { typeof(ObjectRef), typeof(string) },
            readField.GetParameters().Select(parameter => parameter.ParameterType).ToArray());

        MethodInfo readRelationCount = type.GetMethod("ReadRelationCount")!;
        Assert.Equal(typeof(Result<long>), readRelationCount.ReturnType);
        Assert.Equal(
            new[] { typeof(ObjectRef), typeof(string) },
            readRelationCount.GetParameters().Select(parameter => parameter.ParameterType).ToArray());

        MethodInfo hasTag = type.GetMethod("HasTag")!;
        Assert.Equal(typeof(Result<bool>), hasTag.ReturnType);
        Assert.Equal(
            new[] { typeof(ObjectRef), typeof(string) },
            hasTag.GetParameters().Select(parameter => parameter.ParameterType).ToArray());

        MethodInfo readTriggerField = type.GetMethod("ReadTriggerField")!;
        Assert.Equal(typeof(Result<RuleValue>), readTriggerField.ReturnType);
        ParameterInfo[] parameters = readTriggerField.GetParameters();
        Assert.Equal(5, parameters.Length);
        Assert.True(parameters[0].ParameterType.IsByRef);
        Assert.Equal(typeof(TriggerSignal), parameters[0].ParameterType.GetElementType());
        Assert.Equal(typeof(SchemaId), parameters[1].ParameterType);
        Assert.Equal(typeof(int), parameters[2].ParameterType);
        Assert.Equal(typeof(string), parameters[3].ParameterType);
        Assert.Equal(typeof(RuleValueType), parameters[4].ParameterType);
    }

    [Fact]
    public void CompiledRulePlan_Construction_PreservesAndCopiesDependencies()
    {
        RuleDependencyKey key = new(RuleDependencyKind.Event, "gsr.combat.damage-resolved@1/gsr.combat.damage.type");
        HashSet<RuleDependencyKey> dependencies = new() { key };

        CompiledRulePlan plan = new(RuleContractTestData.CreateDefinition(), dependencies, 12, "sha256:plan");
        dependencies.Clear();

        Assert.Equal(RuleContractTestData.CreateDefinition(), plan.Definition);
        Assert.Single(plan.Dependencies);
        Assert.Contains(key, plan.Dependencies);
        Assert.Equal(12, plan.EstimatedCost);
        Assert.Equal("sha256:plan", plan.PlanHash);
    }

    [Fact]
    public void CompiledRulePlan_EquivalentDependencySets_IsValueEqual()
    {
        RuleDependencyKey firstKey = new(RuleDependencyKind.Event, "a");
        RuleDependencyKey secondKey = new(RuleDependencyKind.Timer, "b");
        CompiledRulePlan first = new(
            RuleContractTestData.CreateDefinition(),
            new HashSet<RuleDependencyKey> { firstKey, secondKey },
            12,
            "sha256:plan");
        CompiledRulePlan second = new(
            RuleContractTestData.CreateDefinition(),
            new HashSet<RuleDependencyKey> { secondKey, firstKey },
            12,
            "sha256:plan");

        Assert.Equal(first, second);
        Assert.Equal(first.GetHashCode(), second.GetHashCode());
    }

    [Fact]
    public void IRuleCompiler_PublicShape_MatchesApiRule002()
    {
        Type type = typeof(IRuleCompiler);

        MethodInfo compile = type.GetMethod("Compile")!;
        Assert.Equal(typeof(RuleCompileResult), compile.ReturnType);
        Assert.Equal(
            new[] { typeof(RuleDefinition), typeof(RuleCompileContext) },
            compile.GetParameters().Select(parameter => parameter.ParameterType).ToArray());
    }

    [Fact]
    public void RuleCompileContext_Construction_PreservesFieldsAndCopiesSets()
    {
        HashSet<TriggerKindId> triggers = new() { new TriggerKindId("gsr.events.event-type") };
        HashSet<ActionKindId> actions = new() { new ActionKindId(RuleContractTestData.ActionKindIdValue) };
        HashSet<TargetResolverId> resolvers = new() { new TargetResolverId("gsr.spatial.plots") };
        TriggerPayloadSchemaRegistry triggerSchemas = RuleContractTestData.CreateTriggerRegistry();
        ActionParameterSchemaRegistry actionSchemas = RuleContractTestData.CreateActionRegistry();

        RuleCompileContext context = new(
            triggers,
            actions,
            resolvers,
            triggerSchemas,
            actionSchemas,
            128,
            16);
        triggers.Clear();
        actions.Clear();
        resolvers.Clear();

        Assert.Single(context.RegisteredTriggers);
        Assert.Single(context.RegisteredActions);
        Assert.Single(context.RegisteredResolvers);
        Assert.Same(triggerSchemas, context.TriggerPayloadSchemas);
        Assert.Same(actionSchemas, context.ActionParameterSchemas);
        Assert.Equal(128, context.MaximumInstructionBudget);
        Assert.Equal(16, context.MaximumTargetBudget);
    }

    [Fact]
    public void RuleCompileContext_EquivalentContent_IsValueEqual()
    {
        TriggerPayloadSchemaRegistry triggerSchemas = RuleContractTestData.CreateTriggerRegistry();
        ActionParameterSchemaRegistry actionSchemas = RuleContractTestData.CreateActionRegistry();
        RuleCompileContext first = CreateCompileContext(triggerSchemas, actionSchemas);
        RuleCompileContext second = CreateCompileContext(triggerSchemas, actionSchemas);

        Assert.Equal(first, second);
        Assert.Equal(first.GetHashCode(), second.GetHashCode());
    }

    [Fact]
    public void RuleCompileResult_PlanWithoutErrorDiagnostics_IsSuccess()
    {
        CompiledRulePlan plan = new(
            RuleContractTestData.CreateDefinition(),
            new HashSet<RuleDependencyKey>(),
            1,
            "sha256:plan");
        RuleCompileResult result = new(
            plan,
            new[] { new RuleDiagnostic("RULE-WARN", "warning", "/", false) });

        Assert.True(result.IsSuccess);
    }

    [Fact]
    public void RuleCompileResult_ErrorDiagnostic_IsNotSuccess()
    {
        CompiledRulePlan plan = new(
            RuleContractTestData.CreateDefinition(),
            new HashSet<RuleDependencyKey>(),
            1,
            "sha256:plan");
        RuleCompileResult result = new(
            plan,
            new[] { new RuleDiagnostic("RULE-ERR", "error", "/", true) });

        Assert.False(result.IsSuccess);
    }

    [Fact]
    public void RuleCompileResult_NullPlan_IsNotSuccess()
    {
        RuleCompileResult result = new(
            null,
            new[] { new RuleDiagnostic("RULE-ERR", "error", "/", true) });

        Assert.False(result.IsSuccess);
    }

    [Fact]
    public void ExportedTypes_AllUseRulesAbstractionsNamespace()
    {
        Type[] exported = typeof(RuleDefinition).Assembly.GetExportedTypes();

        Assert.NotEmpty(exported);
        Assert.All(exported, type => Assert.Equal("Gsr.Rules.Abstractions", type.Namespace));
    }

    [Fact]
    public void ExportedTypes_PublicSurface_DoesNotExposeObjectOrDynamic()
    {
        List<string> violations = new();
        foreach (Type type in typeof(RuleDefinition)
            .Assembly
            .GetExportedTypes()
            .OrderBy(type => type.FullName, StringComparer.Ordinal))
        {
            CollectObjectOrDynamicUsage(type, violations);
        }

        Assert.Empty(violations);
    }

    private static RuleCompileContext CreateCompileContext(
        TriggerPayloadSchemaRegistry triggerSchemas,
        ActionParameterSchemaRegistry actionSchemas)
    {
        return new RuleCompileContext(
            new HashSet<TriggerKindId> { new("gsr.events.event-type") },
            new HashSet<ActionKindId> { new(RuleContractTestData.ActionKindIdValue) },
            new HashSet<TargetResolverId> { new("gsr.spatial.plots") },
            triggerSchemas,
            actionSchemas,
            128,
            16);
    }

    private static void CollectObjectOrDynamicUsage(Type type, List<string> violations)
    {
        foreach (FieldInfo field in type.GetFields(
            BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly))
        {
            CheckTypeForObject(field.FieldType, type.Name + "." + field.Name, violations);
        }

        foreach (PropertyInfo property in type.GetProperties(
            BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly))
        {
            CheckTypeForObject(property.PropertyType, type.Name + "." + property.Name, violations);
        }

        foreach (ConstructorInfo constructor in type.GetConstructors(
            BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly))
        {
            foreach (ParameterInfo parameter in constructor.GetParameters())
            {
                CheckTypeForObject(
                    parameter.ParameterType,
                    type.Name + "..ctor(" + parameter.Name + ")",
                    violations);
            }
        }

        foreach (MethodInfo method in type.GetMethods(
            BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly))
        {
            if (method.GetBaseDefinition().DeclaringType == typeof(object))
            {
                continue;
            }

            CheckTypeForObject(method.ReturnType, type.Name + "." + method.Name + "()", violations);
            foreach (ParameterInfo parameter in method.GetParameters())
            {
                CheckTypeForObject(
                    parameter.ParameterType,
                    type.Name + "." + method.Name + "(" + parameter.Name + ")",
                    violations);
            }

            if (method.ReturnParameter.GetCustomAttributes(typeof(DynamicAttribute), false).Length > 0)
            {
                violations.Add(type.Name + "." + method.Name + "() uses dynamic.");
            }
        }
    }

    private static void CheckTypeForObject(Type type, string location, List<string> violations)
    {
        if (type.IsByRef || type.IsPointer || type.IsArray)
        {
            Type? elementType = type.GetElementType();
            if (elementType is not null)
            {
                CheckTypeForObject(elementType, location, violations);
            }

            return;
        }

        if (type == typeof(object))
        {
            violations.Add(location + " exposes object.");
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
                CheckTypeForObject(type.GetGenericTypeDefinition(), location, violations);
            }

            foreach (Type argument in type.GetGenericArguments())
            {
                CheckTypeForObject(argument, location, violations);
            }
        }
    }
}
