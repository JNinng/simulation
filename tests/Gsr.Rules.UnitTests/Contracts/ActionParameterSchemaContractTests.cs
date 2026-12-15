using Gsr.Abstractions.Numerics;
using Gsr.Abstractions.Results;
using Gsr.Abstractions.Serialization;
using Gsr.Rules.Abstractions;
using Xunit;

namespace Gsr.Rules.UnitTests.Contracts;

public sealed class ActionParameterSchemaContractTests
{
    private static readonly ActionKindId ActionKind = new(RuleContractTestData.ActionKindIdValue);
    private static readonly SchemaId ActionSchemaId = new(RuleContractTestData.ActionParameterSchemaId);
    private static readonly SchemaId DamageSchemaId = new(RuleContractTestData.DamageSchemaId);

    [Fact]
    public void Register_ValidSchema_ReturnsSuccess()
    {
        ActionParameterSchemaRegistry registry = new();

        Result<Unit> result = registry.Register(RuleContractTestData.ActionSchema());

        Assert.True(result.IsSuccess);
        Assert.Equal(Unit.Value, result.Value);
    }

    [Fact]
    public void Register_NullDefinition_ReturnsInvalidArgument()
    {
        ActionParameterSchemaRegistry registry = new();

        Result<Unit> result = registry.Register(null!);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.InvalidArgument, result.Error.Code);
    }

    [Fact]
    public void Register_EmptyKind_ReturnsValidationFailed()
    {
        ActionParameterSchemaRegistry registry = new();
        ActionParameterSchemaDefinition schema = new(
            new ActionKindId(" "),
            ActionSchemaId,
            1,
            Array.Empty<ActionParameterDefinition>());

        Result<Unit> result = registry.Register(schema);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Fact]
    public void Register_EmptySchema_ReturnsValidationFailed()
    {
        ActionParameterSchemaRegistry registry = new();
        ActionParameterSchemaDefinition schema = new(
            ActionKind,
            new SchemaId(""),
            1,
            Array.Empty<ActionParameterDefinition>());

        Result<Unit> result = registry.Register(schema);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void Register_NonPositiveSchemaVersion_ReturnsValidationFailed(int version)
    {
        ActionParameterSchemaRegistry registry = new();
        ActionParameterSchemaDefinition schema = new(
            ActionKind,
            ActionSchemaId,
            version,
            Array.Empty<ActionParameterDefinition>());

        Result<Unit> result = registry.Register(schema);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Fact]
    public void Register_NullParameterList_ReturnsValidationFailed()
    {
        ActionParameterSchemaRegistry registry = new();
        ActionParameterSchemaDefinition schema = new(ActionKind, ActionSchemaId, 1, null!);

        Result<Unit> result = registry.Register(schema);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Fact]
    public void Register_NullParameterDefinition_ReturnsValidationFailed()
    {
        ActionParameterSchemaRegistry registry = new();
        ActionParameterSchemaDefinition schema = new(
            ActionKind,
            ActionSchemaId,
            1,
            new ActionParameterDefinition[] { null! });

        Result<Unit> result = registry.Register(schema);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Fact]
    public void Register_EmptyParameterId_ReturnsValidationFailed()
    {
        ActionParameterSchemaRegistry registry = new();
        ActionParameterSchemaDefinition schema = new(
            ActionKind,
            ActionSchemaId,
            1,
            new[]
            {
                new ActionParameterDefinition(" ", RuleValueType.Fixed64, true),
            });

        Result<Unit> result = registry.Register(schema);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Fact]
    public void Register_DuplicateParameterId_ReturnsValidationFailed()
    {
        ActionParameterSchemaRegistry registry = new();
        ActionParameterSchemaDefinition schema = new(
            ActionKind,
            ActionSchemaId,
            1,
            new[]
            {
                new ActionParameterDefinition("gsr.test.param", RuleValueType.Fixed64, true),
                new ActionParameterDefinition("gsr.test.param", RuleValueType.Int64, false),
            });

        Result<Unit> result = registry.Register(schema);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Fact]
    public void Register_UndefinedParameterValueType_ReturnsValidationFailed()
    {
        ActionParameterSchemaRegistry registry = new();
        ActionParameterSchemaDefinition schema = new(
            ActionKind,
            ActionSchemaId,
            1,
            new[]
            {
                new ActionParameterDefinition("gsr.test.param", (RuleValueType)99, true),
            });

        Result<Unit> result = registry.Register(schema);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Fact]
    public void Register_DuplicateSchemaVersion_ReturnsDuplicateIdentityAndPreservesOriginal()
    {
        ActionParameterSchemaRegistry registry = RuleContractTestData.CreateActionRegistry();
        ActionParameterSchemaDefinition conflicting = new(
            ActionKind,
            ActionSchemaId,
            1,
            new[]
            {
                new ActionParameterDefinition("gsr.test.other", RuleValueType.Int64, true),
            });

        Result<Unit> result = registry.Register(conflicting);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.DuplicateIdentity, result.Error.Code);
        Result<ActionParameterSchemaDefinition> existing = registry.Get(ActionKind, ActionSchemaId, 1);
        Assert.True(existing.IsSuccess);
        Assert.Equal(RuleContractTestData.ActionSchema(), existing.Value);
    }

    [Fact]
    public void Register_SameKindDifferentVersions_BothAreRetrievable()
    {
        ActionParameterSchemaRegistry registry = RuleContractTestData.CreateActionRegistry();
        ActionParameterSchemaDefinition secondVersion = new(
            ActionKind,
            ActionSchemaId,
            2,
            new[]
            {
                new ActionParameterDefinition("gsr.test.param", RuleValueType.Int64, true),
            });

        Result<Unit> registerResult = registry.Register(secondVersion);

        Assert.True(registerResult.IsSuccess);
        Assert.Equal(2, registry.Get(ActionKind, ActionSchemaId, 2).Value.SchemaVersion);
        Assert.Equal(3, registry.Get(ActionKind, ActionSchemaId, 1).Value.Parameters.Count);
    }

    [Fact]
    public void Get_RegisteredSchema_ReturnsImmutableDefinitionCopy()
    {
        ActionParameterSchemaRegistry registry = new();
        List<ActionParameterDefinition> parameters = new()
        {
            new ActionParameterDefinition("gsr.test.param", RuleValueType.Boolean, true),
        };
        ActionParameterSchemaDefinition input = new(ActionKind, ActionSchemaId, 1, parameters);
        Assert.True(registry.Register(input).IsSuccess);

        parameters.Clear();
        ActionParameterSchemaDefinition stored = registry.Get(ActionKind, ActionSchemaId, 1).Value;

        Assert.Single(stored.Parameters);
        Assert.Throws<NotSupportedException>(() =>
            ((IList<ActionParameterDefinition>)stored.Parameters).Add(
                new ActionParameterDefinition("gsr.test.other", RuleValueType.Int64, false)));
    }

    [Fact]
    public void Get_UnknownActionKind_ReturnsNotFound()
    {
        ActionParameterSchemaRegistry registry = RuleContractTestData.CreateActionRegistry();

        Result<ActionParameterSchemaDefinition> result =
            registry.Get(new ActionKindId("gsr.unknown.action"), ActionSchemaId, 1);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.NotFound, result.Error.Code);
    }

    [Fact]
    public void Get_KnownKindWrongVersion_ReturnsSchemaMismatch()
    {
        ActionParameterSchemaRegistry registry = RuleContractTestData.CreateActionRegistry();

        Result<ActionParameterSchemaDefinition> result = registry.Get(ActionKind, ActionSchemaId, 2);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.SchemaMismatch, result.Error.Code);
    }

    [Fact]
    public void Get_KnownKindUnknownSchema_ReturnsSchemaMismatch()
    {
        ActionParameterSchemaRegistry registry = RuleContractTestData.CreateActionRegistry();

        Result<ActionParameterSchemaDefinition> result =
            registry.Get(ActionKind, new SchemaId("gsr.unknown.action.schema"), 1);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.SchemaMismatch, result.Error.Code);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Get_EmptyActionKind_ReturnsInvalidArgument(string? kind)
    {
        ActionParameterSchemaRegistry registry = RuleContractTestData.CreateActionRegistry();

        Result<ActionParameterSchemaDefinition> result =
            registry.Get(new ActionKindId(kind!), ActionSchemaId, 1);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.InvalidArgument, result.Error.Code);
    }

    [Fact]
    public void Get_EmptySchema_ReturnsInvalidArgument()
    {
        ActionParameterSchemaRegistry registry = RuleContractTestData.CreateActionRegistry();

        Result<ActionParameterSchemaDefinition> result = registry.Get(ActionKind, new SchemaId(""), 1);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.InvalidArgument, result.Error.Code);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void Get_NonPositiveSchemaVersion_ReturnsInvalidArgument(int version)
    {
        ActionParameterSchemaRegistry registry = RuleContractTestData.CreateActionRegistry();

        Result<ActionParameterSchemaDefinition> result = registry.Get(ActionKind, ActionSchemaId, version);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.InvalidArgument, result.Error.Code);
    }

    [Fact]
    public void Validate_AllRequiredBindingsAndTriggerFieldBinding_ReturnsSuccess()
    {
        ActionParameterSchemaRegistry actionRegistry = RuleContractTestData.CreateActionRegistry();
        TriggerPayloadSchemaRegistry triggerRegistry = RuleContractTestData.CreateTriggerRegistry();
        ActionNode node = BuildAction(
            new ActionParameterBinding(
                "gsr.agriculture.input.damage-amount",
                new TriggerFieldActionValueBinding(
                    DamageSchemaId,
                    1,
                    "gsr.combat.damage.amount-applied",
                    RuleValueType.Fixed64)),
            new ActionParameterBinding(
                "gsr.agriculture.input.plot",
                new TargetObjectActionValueBinding()));

        Result<Unit> result = ActionParameterBindingValidator.Validate(node, actionRegistry, triggerRegistry);

        Assert.True(result.IsSuccess);
        Assert.Equal(Unit.Value, result.Value);
    }

    [Fact]
    public void Validate_LiteralAndOptionalBindings_ReturnsSuccess()
    {
        ActionParameterSchemaRegistry actionRegistry = RuleContractTestData.CreateActionRegistry();
        ActionNode node = BuildAction(
            new ActionParameterBinding(
                "gsr.agriculture.input.damage-amount",
                new LiteralActionValueBinding(new Fixed64RuleValue(Fixed64.FromRaw(10)))),
            new ActionParameterBinding(
                "gsr.agriculture.input.plot",
                new ScopeAnchorActionValueBinding()),
            new ActionParameterBinding(
                "gsr.agriculture.input.note",
                new LiteralActionValueBinding(new StringIdRuleValue("gsr.note"))));

        Result<Unit> result = ActionParameterBindingValidator.Validate(node, actionRegistry);

        Assert.True(result.IsSuccess);
    }

    [Fact]
    public void Validate_DuplicateParameterBinding_ReturnsDuplicateIdentity()
    {
        ActionParameterSchemaRegistry actionRegistry = RuleContractTestData.CreateActionRegistry();
        ActionNode node = BuildAction(
            new ActionParameterBinding(
                "gsr.agriculture.input.damage-amount",
                new LiteralActionValueBinding(new Fixed64RuleValue(Fixed64.FromRaw(1)))),
            new ActionParameterBinding(
                "gsr.agriculture.input.damage-amount",
                new LiteralActionValueBinding(new Fixed64RuleValue(Fixed64.FromRaw(2)))),
            new ActionParameterBinding(
                "gsr.agriculture.input.plot",
                new TargetObjectActionValueBinding()));

        Result<Unit> result = ActionParameterBindingValidator.Validate(node, actionRegistry);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.DuplicateIdentity, result.Error.Code);
    }

    [Fact]
    public void Validate_MissingRequiredParameter_ReturnsValidationFailed()
    {
        ActionParameterSchemaRegistry actionRegistry = RuleContractTestData.CreateActionRegistry();
        ActionNode node = BuildAction(
            new ActionParameterBinding(
                "gsr.agriculture.input.damage-amount",
                new LiteralActionValueBinding(new Fixed64RuleValue(Fixed64.FromRaw(1)))));

        Result<Unit> result = ActionParameterBindingValidator.Validate(node, actionRegistry);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
        Assert.Contains("gsr.agriculture.input.plot", result.Error.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public void Validate_UnknownParameterBinding_ReturnsValidationFailed()
    {
        ActionParameterSchemaRegistry actionRegistry = RuleContractTestData.CreateActionRegistry();
        ActionNode node = BuildAction(
            new ActionParameterBinding(
                "gsr.agriculture.input.damage-amount",
                new LiteralActionValueBinding(new Fixed64RuleValue(Fixed64.FromRaw(1)))),
            new ActionParameterBinding(
                "gsr.agriculture.input.plot",
                new TargetObjectActionValueBinding()),
            new ActionParameterBinding(
                "gsr.agriculture.input.unknown",
                new LiteralActionValueBinding(new StringIdRuleValue("gsr.note"))));

        Result<Unit> result = ActionParameterBindingValidator.Validate(node, actionRegistry);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Fact]
    public void Validate_LiteralBindingTypeMismatch_ReturnsSchemaMismatch()
    {
        ActionParameterSchemaRegistry actionRegistry = RuleContractTestData.CreateActionRegistry();
        ActionNode node = BuildAction(
            new ActionParameterBinding(
                "gsr.agriculture.input.damage-amount",
                new LiteralActionValueBinding(new Int64RuleValue(1))),
            new ActionParameterBinding(
                "gsr.agriculture.input.plot",
                new TargetObjectActionValueBinding()));

        Result<Unit> result = ActionParameterBindingValidator.Validate(node, actionRegistry);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.SchemaMismatch, result.Error.Code);
    }

    [Fact]
    public void Validate_TargetObjectBindingTypeMismatch_ReturnsSchemaMismatch()
    {
        ActionParameterSchemaRegistry actionRegistry = RuleContractTestData.CreateActionRegistry();
        ActionNode node = BuildAction(
            new ActionParameterBinding(
                "gsr.agriculture.input.damage-amount",
                new LiteralActionValueBinding(new Fixed64RuleValue(Fixed64.FromRaw(1)))),
            new ActionParameterBinding(
                "gsr.agriculture.input.plot",
                new LiteralActionValueBinding(new Int64RuleValue(2))));

        Result<Unit> result = ActionParameterBindingValidator.Validate(node, actionRegistry);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.SchemaMismatch, result.Error.Code);
    }

    [Fact]
    public void Validate_TriggerFieldBindingTypeMismatchAgainstPayload_ReturnsSchemaMismatch()
    {
        ActionParameterSchemaRegistry actionRegistry = RuleContractTestData.CreateActionRegistry();
        TriggerPayloadSchemaRegistry triggerRegistry = RuleContractTestData.CreateTriggerRegistry();
        ActionNode node = BuildAction(
            new ActionParameterBinding(
                "gsr.agriculture.input.damage-amount",
                new TriggerFieldActionValueBinding(
                    DamageSchemaId,
                    1,
                    "gsr.combat.damage.type",
                    RuleValueType.Fixed64)),
            new ActionParameterBinding(
                "gsr.agriculture.input.plot",
                new TargetObjectActionValueBinding()));

        Result<Unit> result = ActionParameterBindingValidator.Validate(node, actionRegistry, triggerRegistry);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.SchemaMismatch, result.Error.Code);
    }

    [Fact]
    public void Validate_TriggerFieldBindingNonQueryableField_ReturnsValidationFailed()
    {
        ActionParameterSchemaRegistry actionRegistry = RuleContractTestData.CreateActionRegistry();
        TriggerPayloadSchemaRegistry triggerRegistry = RuleContractTestData.CreateTriggerRegistry();
        ActionNode node = BuildAction(
            new ActionParameterBinding(
                "gsr.agriculture.input.damage-amount",
                new TriggerFieldActionValueBinding(
                    DamageSchemaId,
                    1,
                    "gsr.combat.damage.internal",
                    RuleValueType.Fixed64)),
            new ActionParameterBinding(
                "gsr.agriculture.input.plot",
                new TargetObjectActionValueBinding()));

        Result<Unit> result = ActionParameterBindingValidator.Validate(node, actionRegistry, triggerRegistry);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Fact]
    public void Validate_TriggerFieldBindingMissingField_ReturnsNotFound()
    {
        ActionParameterSchemaRegistry actionRegistry = RuleContractTestData.CreateActionRegistry();
        TriggerPayloadSchemaRegistry triggerRegistry = RuleContractTestData.CreateTriggerRegistry();
        ActionNode node = BuildAction(
            new ActionParameterBinding(
                "gsr.agriculture.input.damage-amount",
                new TriggerFieldActionValueBinding(
                    DamageSchemaId,
                    1,
                    "gsr.combat.damage.missing",
                    RuleValueType.Fixed64)),
            new ActionParameterBinding(
                "gsr.agriculture.input.plot",
                new TargetObjectActionValueBinding()));

        Result<Unit> result = ActionParameterBindingValidator.Validate(node, actionRegistry, triggerRegistry);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.NotFound, result.Error.Code);
    }

    [Fact]
    public void Validate_TriggerFieldBindingUnregisteredSchemaVersion_ReturnsSchemaMismatch()
    {
        ActionParameterSchemaRegistry actionRegistry = RuleContractTestData.CreateActionRegistry();
        TriggerPayloadSchemaRegistry triggerRegistry = RuleContractTestData.CreateTriggerRegistry();
        ActionNode node = BuildAction(
            new ActionParameterBinding(
                "gsr.agriculture.input.damage-amount",
                new TriggerFieldActionValueBinding(
                    DamageSchemaId,
                    2,
                    "gsr.combat.damage.amount-applied",
                    RuleValueType.Fixed64)),
            new ActionParameterBinding(
                "gsr.agriculture.input.plot",
                new TargetObjectActionValueBinding()));

        Result<Unit> result = ActionParameterBindingValidator.Validate(node, actionRegistry, triggerRegistry);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.SchemaMismatch, result.Error.Code);
    }

    [Fact]
    public void Validate_UnknownActionSchema_ReturnsNotFound()
    {
        ActionParameterSchemaRegistry actionRegistry = new();
        ActionNode node = BuildAction(
            new ActionParameterBinding(
                "gsr.agriculture.input.damage-amount",
                new LiteralActionValueBinding(new Fixed64RuleValue(Fixed64.FromRaw(1)))));

        Result<Unit> result = ActionParameterBindingValidator.Validate(node, actionRegistry);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.NotFound, result.Error.Code);
    }

    [Fact]
    public void Validate_NullNode_ReturnsInvalidArgument()
    {
        ActionParameterSchemaRegistry actionRegistry = RuleContractTestData.CreateActionRegistry();

        Result<Unit> result = ActionParameterBindingValidator.Validate(null, actionRegistry);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.InvalidArgument, result.Error.Code);
    }

    [Fact]
    public void Validate_NullRegistry_ReturnsInvalidArgument()
    {
        ActionNode node = BuildAction();

        Result<Unit> result = ActionParameterBindingValidator.Validate(node, null!);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.InvalidArgument, result.Error.Code);
    }

    [Fact]
    public void ValidateBindings_NullInputs_ReturnsValidationFailed()
    {
        ActionParameterSchemaDefinition schema = RuleContractTestData.ActionSchema();

        Result<Unit> result = ActionParameterBindingValidator.ValidateBindings(null, schema);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Fact]
    public void ValidateBindings_NullSchema_ReturnsInvalidArgument()
    {
        Result<Unit> result = ActionParameterBindingValidator.ValidateBindings(
            Array.Empty<ActionParameterBinding>(),
            null);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.InvalidArgument, result.Error.Code);
    }

    [Fact]
    public void ValidateBindings_NullInputElement_ReturnsValidationFailed()
    {
        ActionParameterSchemaDefinition schema = RuleContractTestData.ActionSchema();

        Result<Unit> result = ActionParameterBindingValidator.ValidateBindings(
            new ActionParameterBinding[] { null! },
            schema);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Fact]
    public void ValidateBindings_NullValueBinding_ReturnsValidationFailed()
    {
        ActionParameterSchemaDefinition schema = RuleContractTestData.ActionSchema();

        Result<Unit> result = ActionParameterBindingValidator.ValidateBindings(
            new[] { new ActionParameterBinding("gsr.agriculture.input.damage-amount", null!) },
            schema);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Fact]
    public void ValidateBindings_EmptyParameterId_ReturnsValidationFailed()
    {
        ActionParameterSchemaDefinition schema = RuleContractTestData.ActionSchema();

        Result<Unit> result = ActionParameterBindingValidator.ValidateBindings(
            new[]
            {
                new ActionParameterBinding(" ", new LiteralActionValueBinding(new Fixed64RuleValue(Fixed64.FromRaw(1)))),
            },
            schema);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Fact]
    public void ValidateBindings_NullSchemaParameterElement_ReturnsValidationFailed()
    {
        ActionParameterSchemaDefinition schema = new(
            ActionKind,
            ActionSchemaId,
            1,
            new ActionParameterDefinition[] { null! });

        Result<Unit> result = ActionParameterBindingValidator.ValidateBindings(
            Array.Empty<ActionParameterBinding>(),
            schema);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    private static ActionNode BuildAction(params ActionParameterBinding[] inputs)
    {
        return new ActionNode(
            ActionKind,
            ActionSchemaId,
            1,
            Array.Empty<byte>(),
            inputs);
    }
}
