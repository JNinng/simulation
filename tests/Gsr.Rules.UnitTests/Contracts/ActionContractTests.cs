using System.Reflection;
using Gsr.Abstractions.Commands;
using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Lifecycle;
using Gsr.Abstractions.Messages;
using Gsr.Abstractions.Numerics;
using Gsr.Abstractions.Results;
using Gsr.Abstractions.Serialization;
using Gsr.Rules.Abstractions;
using Xunit;

namespace Gsr.Rules.UnitTests.Contracts;

public sealed class ActionContractTests
{
    [Fact]
    public void ActionValueBinding_DerivedTypes_AreClosedSealedContractSet()
    {
        Type[] derived = typeof(ActionValueBinding)
            .Assembly
            .GetExportedTypes()
            .Where(type => typeof(ActionValueBinding).IsAssignableFrom(type) && type != typeof(ActionValueBinding))
            .OrderBy(type => type.Name, StringComparer.Ordinal)
            .ToArray();

        string[] expectedNames =
        [
            "LiteralActionValueBinding",
            "ScopeAnchorActionValueBinding",
            "TargetObjectActionValueBinding",
            "TriggerFieldActionValueBinding",
            "TriggerSubjectActionValueBinding",
        ];
        Assert.Equal(expectedNames, derived.Select(type => type.Name).ToArray());
        Assert.All(derived, type => Assert.True(type.IsSealed));
        Assert.All(derived, type => Assert.False(type.IsAbstract));
    }

    [Fact]
    public void ActionValueBinding_BaseConstructor_IsPrivateProtectedAndNotPublic()
    {
        Type type = typeof(ActionValueBinding);

        Assert.True(type.IsAbstract);
        ConstructorInfo[] constructors = type.GetConstructors(
            BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        ConstructorInfo constructor = Assert.Single(constructors, item => item.IsFamilyAndAssembly);
        Assert.True(constructor.IsFamilyAndAssembly);
        Assert.False(constructor.IsPublic);
        Assert.False(constructor.IsFamily);
        Assert.Empty(type.GetConstructors(BindingFlags.Instance | BindingFlags.Public));
    }

    [Theory]
    [InlineData("literal", RuleValueType.Fixed64)]
    [InlineData("trigger-field", RuleValueType.EnumId)]
    [InlineData("target-object", RuleValueType.ObjectRef)]
    [InlineData("scope-anchor", RuleValueType.ObjectRef)]
    [InlineData("trigger-subject", RuleValueType.ObjectRef)]
    public void ActionValueBinding_ResultType_MatchesBindingContract(
        string bindingKind,
        RuleValueType expectedType)
    {
        ActionValueBinding binding = CreateBinding(bindingKind);

        Assert.Equal(expectedType, binding.ResultType);
    }

    [Fact]
    public void LiteralActionValueBinding_Construction_PreservesRuleValueAndType()
    {
        Fixed64RuleValue value = new(Fixed64.FromRaw(123));

        LiteralActionValueBinding binding = new(value);

        Assert.Same(value, binding.Value);
        Assert.Equal(RuleValueType.Fixed64, binding.ResultType);
    }

    [Fact]
    public void TriggerFieldActionValueBinding_Construction_PreservesAllFields()
    {
        SchemaId schema = new("gsr.combat.damage-resolved");
        TriggerFieldActionValueBinding binding = new(
            schema,
            2,
            "gsr.combat.damage.amount-applied",
            RuleValueType.Fixed64);

        Assert.Equal(schema, binding.PayloadSchema);
        Assert.Equal(2, binding.PayloadSchemaVersion);
        Assert.Equal("gsr.combat.damage.amount-applied", binding.NamespacedFieldId);
        Assert.Equal(RuleValueType.Fixed64, binding.ExpectedType);
        Assert.Equal(RuleValueType.Fixed64, binding.ResultType);
    }

    [Fact]
    public void TargetObjectActionValueBinding_Construction_ReportsObjectRefType()
    {
        TargetObjectActionValueBinding binding = new();

        Assert.Equal(RuleValueType.ObjectRef, binding.ResultType);
    }

    [Fact]
    public void ScopeAnchorActionValueBinding_Construction_ReportsObjectRefType()
    {
        ScopeAnchorActionValueBinding binding = new();

        Assert.Equal(RuleValueType.ObjectRef, binding.ResultType);
    }

    [Fact]
    public void TriggerSubjectActionValueBinding_Construction_ReportsObjectRefType()
    {
        TriggerSubjectActionValueBinding binding = new();

        Assert.Equal(RuleValueType.ObjectRef, binding.ResultType);
    }

    [Fact]
    public void ActionParameterBinding_Construction_PreservesParameterIdAndValue()
    {
        ActionValueBinding value = new TargetObjectActionValueBinding();

        ActionParameterBinding binding = new("gsr.agriculture.input.plot", value);

        Assert.Equal("gsr.agriculture.input.plot", binding.NamespacedParameterId);
        Assert.Same(value, binding.Value);
    }

    [Fact]
    public void ActionParameterDefinition_Construction_PreservesAllFields()
    {
        ActionParameterDefinition definition = new(
            "gsr.agriculture.input.damage-amount",
            RuleValueType.Fixed64,
            true);

        Assert.Equal("gsr.agriculture.input.damage-amount", definition.NamespacedParameterId);
        Assert.Equal(RuleValueType.Fixed64, definition.ValueType);
        Assert.True(definition.IsRequired);
    }

    [Fact]
    public void ActionParameterSchemaDefinition_Construction_PreservesFields()
    {
        ActionParameterSchemaDefinition schema = RuleContractTestData.ActionSchema();

        Assert.Equal(new ActionKindId(RuleContractTestData.ActionKindIdValue), schema.Kind);
        Assert.Equal(new SchemaId(RuleContractTestData.ActionParameterSchemaId), schema.Schema);
        Assert.Equal(1, schema.SchemaVersion);
        Assert.Equal(3, schema.Parameters.Count);
        Assert.Equal("gsr.agriculture.input.damage-amount", schema.Parameters[0].NamespacedParameterId);
        Assert.True(schema.Parameters[0].IsRequired);
        Assert.False(schema.Parameters[2].IsRequired);
    }

    [Fact]
    public void ActionParameterSchemaDefinition_Parameters_AreReadOnlyCopyOfInputList()
    {
        List<ActionParameterDefinition> parameters = new()
        {
            new ActionParameterDefinition("gsr.test.param", RuleValueType.Boolean, true),
        };
        ActionParameterSchemaDefinition schema = new(
            new ActionKindId("gsr.test.action"),
            new SchemaId("gsr.test.action.schema"),
            1,
            parameters);

        parameters.Clear();

        Assert.Single(schema.Parameters);
        Assert.Throws<NotSupportedException>(() =>
            ((IList<ActionParameterDefinition>)schema.Parameters).Add(
                new ActionParameterDefinition("gsr.test.other", RuleValueType.Int64, false)));
    }

    [Fact]
    public void ActionParameterSchemaDefinition_EquivalentContent_IsValueEqual()
    {
        ActionParameterSchemaDefinition first = RuleContractTestData.ActionSchema();
        ActionParameterSchemaDefinition second = RuleContractTestData.ActionSchema();

        Assert.Equal(first, second);
        Assert.Equal(first.GetHashCode(), second.GetHashCode());
    }

    [Fact]
    public void ActionNode_Construction_PreservesAllFields()
    {
        ActionNode node = RuleContractTestData.ActionNode();

        Assert.Equal(new ActionKindId(RuleContractTestData.ActionKindIdValue), node.Kind);
        Assert.Equal(new SchemaId(RuleContractTestData.ActionSchemaId), node.Schema);
        Assert.Equal(1, node.SchemaVersion);
        Assert.Equal(new byte[] { 9 }, node.Parameters.ToArray());
        Assert.Single(node.Inputs);
        Assert.Equal("gsr.agriculture.input.damage-amount", node.Inputs[0].NamespacedParameterId);
    }

    [Fact]
    public void ActionNode_Parameters_AreDefensivelyCopiedFromCallerBuffer()
    {
        byte[] source = new byte[] { 3, 4 };
        ActionNode node = RuleContractTestData.ActionNode() with { Parameters = source };

        source[0] = 77;

        Assert.Equal(new byte[] { 3, 4 }, node.Parameters.ToArray());
    }

    [Fact]
    public void ActionNode_Inputs_AreReadOnlyCopyOfInputList()
    {
        List<ActionParameterBinding> inputs = new()
        {
            new ActionParameterBinding("gsr.test.param", new TargetObjectActionValueBinding()),
        };
        ActionNode node = RuleContractTestData.ActionNode() with { Inputs = inputs };

        inputs.Clear();

        Assert.Single(node.Inputs);
        Assert.Throws<NotSupportedException>(() =>
            ((IList<ActionParameterBinding>)node.Inputs).Add(
                new ActionParameterBinding("gsr.test.other", new ScopeAnchorActionValueBinding())));
    }

    [Fact]
    public void ActionNode_EquivalentContent_IsValueEqualWithEqualHashCode()
    {
        ActionNode first = new(
            new ActionKindId("gsr.test.action"),
            new SchemaId("gsr.test.action.schema"),
            1,
            new byte[] { 1, 2 },
            new[]
            {
                new ActionParameterBinding("gsr.test.param", new TargetObjectActionValueBinding()),
            });
        ActionNode second = new(
            new ActionKindId("gsr.test.action"),
            new SchemaId("gsr.test.action.schema"),
            1,
            new byte[] { 1, 2 },
            new[]
            {
                new ActionParameterBinding("gsr.test.param", new TargetObjectActionValueBinding()),
            });

        Assert.Equal(first, second);
        Assert.Equal(first.GetHashCode(), second.GetHashCode());
    }

    [Fact]
    public void ActionNode_DifferentParameters_IsNotEqual()
    {
        ActionNode first = RuleContractTestData.ActionNode(1);
        ActionNode second = RuleContractTestData.ActionNode(2);

        Assert.NotEqual(first, second);
    }

    [Fact]
    public void RuleActionExecutionContext_Construction_PreservesAllFields()
    {
        StubRuleQueryContext query = new();
        TriggerSignal signal = RuleContractTestData.Signal();
        ObjectRef target = RuleContractTestData.CreateObjectRef(8);
        RuleScope scope = RuleContractTestData.Scope();
        CausalityId causality = new(RuleContractTestData.Stable(41));

        RuleActionExecutionContext context = new(
            RuleContractTestData.World,
            12,
            RuleContractTestData.Stable(13),
            3,
            scope,
            target,
            signal,
            query,
            causality);

        Assert.Equal(RuleContractTestData.World, context.WorldId);
        Assert.Equal(12, context.SimulationTick);
        Assert.Equal(RuleContractTestData.Stable(13), context.RuleInstanceId);
        Assert.Equal(3, context.ActionOrdinal);
        Assert.Equal(scope, context.Scope);
        Assert.Equal(target, context.Target);
        Assert.Same(signal, context.Signal);
        Assert.Same(query, context.Query);
        Assert.Equal(causality, context.Causality);
    }

    [Fact]
    public void IRuleActionProvider_PublicShape_MatchesApiRule002()
    {
        Type type = typeof(IRuleActionProvider);

        Assert.Equal(typeof(ActionKindId), type.GetProperty("KindId")!.PropertyType);
        Assert.Equal(typeof(SchemaId), type.GetProperty("Schema")!.PropertyType);
        Assert.Equal(typeof(int), type.GetProperty("SchemaVersion")!.PropertyType);

        MethodInfo build = type.GetMethod("BuildCommands")!;
        Assert.Equal(typeof(Result<IReadOnlyList<ICommand>>), build.ReturnType);
        ParameterInfo[] parameters = build.GetParameters();
        Assert.Equal(3, parameters.Length);
        Assert.Equal(typeof(ReadOnlyMemory<byte>), parameters[0].ParameterType);
        Assert.Equal(typeof(IReadOnlyList<ResolvedActionParameter>), parameters[1].ParameterType);
        Assert.True(parameters[2].ParameterType.IsByRef);
        Assert.Equal(typeof(RuleActionExecutionContext), parameters[2].ParameterType.GetElementType());
    }

    [Fact]
    public void RuleDiagnostic_Construction_PreservesAllFields()
    {
        RuleDiagnostic diagnostic = new("RULE001", "Type mismatch.", "/condition/0", true);

        Assert.Equal("RULE001", diagnostic.Code);
        Assert.Equal("Type mismatch.", diagnostic.Message);
        Assert.Equal("/condition/0", diagnostic.JsonPointer);
        Assert.True(diagnostic.IsError);
    }

    [Theory]
    [InlineData(OwnedResourceOperation.Add, 1)]
    [InlineData(OwnedResourceOperation.Remove, 2)]
    [InlineData(OwnedResourceOperation.Transfer, 3)]
    public void OwnedResourceOperation_DefinedValue_MatchesContractNumber(
        OwnedResourceOperation operation,
        int expected)
    {
        Assert.Equal((byte)expected, (byte)operation);
    }

    [Fact]
    public void OwnedResourceIntent_Construction_PreservesOperationAndKey()
    {
        OwnedResourceKey key = new(
            RuleContractTestData.Stable(10),
            "gsr.time.timer",
            RuleContractTestData.Stable(20));

        OwnedResourceIntent intent = new(OwnedResourceOperation.Add, key);

        Assert.Equal(OwnedResourceOperation.Add, intent.Operation);
        Assert.Equal(key, intent.Key);
    }

    private static ActionValueBinding CreateBinding(string bindingKind)
    {
        return bindingKind switch
        {
            "literal" => new LiteralActionValueBinding(new Fixed64RuleValue(Fixed64.FromRaw(1))),
            "trigger-field" => new TriggerFieldActionValueBinding(
                new SchemaId("gsr.test.payload"),
                1,
                "gsr.test.field",
                RuleValueType.EnumId),
            "target-object" => new TargetObjectActionValueBinding(),
            "scope-anchor" => new ScopeAnchorActionValueBinding(),
            "trigger-subject" => new TriggerSubjectActionValueBinding(),
            _ => throw new ArgumentOutOfRangeException(nameof(bindingKind), bindingKind, "Unknown binding fixture."),
        };
    }

    private sealed class StubRuleQueryContext : IRuleQueryContext
    {
        public Result<bool> IsAlive(ObjectRef target)
            => Unconfigured<bool>();

        public Result<Fixed64> ReadAttribute(ObjectRef target, string namespacedAttributeId)
            => Unconfigured<Fixed64>();

        public Result<Fixed64> ReadField(ObjectRef target, string namespacedFieldId)
            => Unconfigured<Fixed64>();

        public Result<long> ReadRelationCount(ObjectRef source, string namespacedRelationTypeId)
            => Unconfigured<long>();

        public Result<bool> HasTag(ObjectRef target, string namespacedTagId)
            => Unconfigured<bool>();

        public Result<RuleValue> ReadTriggerField(
            in TriggerSignal signal,
            SchemaId expectedSchema,
            int expectedSchemaVersion,
            string namespacedFieldId,
            RuleValueType expectedType)
            => Unconfigured<RuleValue>();

        private static Result<T> Unconfigured<T>()
            => Result<T>.Failure(new GsrError(
                ErrorCode.NotFound,
                "Stub rule query context is intentionally unconfigured."));
    }
}
