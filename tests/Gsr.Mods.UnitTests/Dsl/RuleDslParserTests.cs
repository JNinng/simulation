using System.Text;
using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Messages;
using Gsr.Abstractions.Numerics;
using Gsr.Mods.Contracts;
using Gsr.Mods.Dsl;
using Gsr.Rules.Abstractions;
using Xunit;

namespace Gsr.Mods.UnitTests.Dsl;

public sealed class RuleDslParserTests
{
    [Fact]
    public void Parse_RichDocument_MapsTopLevelFieldsExactly()
    {
        RuleDslParseResult result = DslTestSupport.Parse(DslTestSupport.RichDocumentJson);

        Assert.True(result.IsSuccess);
        RuleDslDocument document = Assert.IsType<RuleDslDocument>(result.Document);
        Assert.Equal("example.mod", document.Namespace);
        Assert.Equal("fire-fertilizes-soil", document.Id);
        Assert.Equal(new DefinitionVersion(1, 0, 0), document.Version);
        Assert.Equal(ModTrustLevel.L1Rules, document.TrustLevel);
        Assert.Equal(RuleScopeKind.World, document.ScopePolicy);
        Assert.Equal(TargetBindingMode.SnapshotAtTrigger, document.TargetBinding);
        Assert.Equal(OwnedStateRemovalPolicy.RemoveOwnedState, document.RemovalPolicy);
        Assert.Equal(RuleConflictPolicy.StablePriorityWinner, document.ConflictPolicy);
        Assert.Equal(10, document.Priority);
        Assert.Equal("gsr.test.group", document.ConflictGroup);
        Assert.Equal(RuleLifecycleMode.Repeating, document.Lifecycle.Mode);
        Assert.Equal(RuleRefreshPolicy.KeepExisting, document.Lifecycle.RefreshPolicy);
        Assert.Equal(0, document.Lifecycle.MaximumActivations);
        Assert.Null(document.Lifecycle.Duration);
        Assert.Equal(96, document.Budget.MaxInstructions);
        Assert.Equal(12, document.Budget.MaxTargets);
        Assert.Equal(12, document.Budget.MaxCommands);
        Assert.Equal(24, document.Budget.MaxEvents);
        Assert.Equal((ushort)4, document.Budget.MaxCausalDepth);
        Assert.Equal(32, document.Budget.MaxActivationsPerWindow);
        Assert.Equal(new[] { DslTestSupport.Capability }, document.RequiredCapabilities);
        Assert.Empty(document.OpaqueFields);
        Assert.StartsWith("sha256:", document.ContentHash, StringComparison.Ordinal);
        Assert.Equal("sha256:".Length + 64, document.ContentHash.Length);
        Assert.False(document.CanonicalJson.IsEmpty);
    }

    [Fact]
    public void Parse_RichDocument_ComputesCanonicalSemanticContentHash()
    {
        RuleDslParseResult first = DslTestSupport.Parse(DslTestSupport.RichDocumentJson);
        RuleDslParseResult second = DslTestSupport.Parse(DslTestSupport.RichDocumentJson);

        Assert.True(first.IsSuccess);
        Assert.True(second.IsSuccess);
        Assert.Equal(first.Document!.ContentHash, second.Document!.ContentHash);
        byte[] semantic = Encoding.UTF8.GetBytes(
            """{"actions":[{"capability":"action.gsr.agriculture.add-soil-amendment","inputs":{"gsr.agriculture.input.damage-amount":{"field":"gsr.combat.damage.amount-applied","from":"trigger_field","resultType":"Fixed64","schema":"gsr.combat.damage-resolved","schemaVersion":1},"gsr.agriculture.input.damage-source":{"field":"gsr.combat.damage.source","from":"trigger_field","resultType":"ObjectRef","schema":"gsr.combat.damage-resolved","schemaVersion":1},"gsr.agriculture.input.plot":{"from":"target_object"}},"kind":"gsr.agriculture.add-soil-amendment","parameters":{"amountPerAppliedDamage":0.025,"maximumPerPlot":2.0},"schema":"gsr.agriculture.add-soil-amendment","schemaVersion":1}],"budget":{"maxActivationsPerWindow":32,"maxCausalDepth":4,"maxCommands":12,"maxEvents":24,"maxInstructions":96,"maxTargets":12},"condition":{"children":[{"comparison":"equal","left":{"field":"gsr.combat.damage.type","op":"read_trigger_field","resultType":"EnumId","schema":"gsr.combat.damage-resolved","schemaVersion":1},"op":"compare","right":{"enumNamespace":"gsr.damage-type","op":"enum_constant","value":"fire"}},{"comparison":"greater_than","left":{"field":"gsr.combat.damage.amount-applied","op":"read_trigger_field","resultType":"Fixed64","schema":"gsr.combat.damage-resolved","schemaVersion":1},"op":"compare","right":{"op":"fixed64_constant","raw":0}}],"op":"and"},"conflictGroup":"gsr.test.group","conflictPolicy":"StablePriorityWinner","id":"fire-fertilizes-soil","lifecycle":{"maximumActivations":0,"mode":"Repeating","refreshPolicy":"KeepExisting"},"namespace":"example.mod","priority":10,"removalPolicy":"RemoveOwnedState","requiredCapabilities":["action.gsr.agriculture.add-soil-amendment"],"scopePolicy":"World","targetBinding":"SnapshotAtTrigger","targets":{"binding":"SnapshotAtTrigger","maxTargets":12,"parameters":{"radiusQuantized":3000},"resolver":"gsr.spatial.plots-within-radius-of-event-subject","schema":"gsr.spatial.query.plots","schemaVersion":1},"triggers":[{"kind":"gsr.events.event-type","parameters":{"eventType":"gsr.combat.damage-resolved"},"schema":"gsr.combat.damage-resolved","schemaVersion":1}],"trustLevel":"L1","version":"1.0.0"}""");
        byte[] digest = System.Security.Cryptography.SHA256.HashData(semantic);
        Assert.Equal(
            "sha256:" + Convert.ToHexString(digest).ToLowerInvariant(),
            first.Document.ContentHash);
    }

    [Fact]
    public void Parse_RichDocument_MapsTriggersAndTargetsExactly()
    {
        RuleDslParseResult result = DslTestSupport.Parse(DslTestSupport.RichDocumentJson);

        RuleDslDocument document = Assert.IsType<RuleDslDocument>(result.Document);
        RuleDslTrigger trigger = Assert.Single(document.Triggers);
        Assert.Equal(new TriggerKindId(DslTestSupport.TriggerKind), trigger.Kind);
        Assert.Equal(new Gsr.Abstractions.Serialization.SchemaId(DslTestSupport.TriggerSchema), trigger.Schema);
        Assert.Equal(1, trigger.SchemaVersion);
        Assert.Equal(
            """{"eventType":"gsr.combat.damage-resolved"}""",
            Encoding.UTF8.GetString(trigger.Parameters.Span));

        Assert.Equal(new TargetResolverId(DslTestSupport.ResolverId), document.Targets.Resolver);
        Assert.Equal(new Gsr.Abstractions.Serialization.SchemaId(DslTestSupport.TargetSchema), document.Targets.Schema);
        Assert.Equal(1, document.Targets.SchemaVersion);
        Assert.Equal(12, document.Targets.MaxTargets);
        Assert.Equal(TargetBindingMode.SnapshotAtTrigger, document.Targets.BindingMode);
        Assert.Equal("""{"radiusQuantized":3000}""", Encoding.UTF8.GetString(document.Targets.Parameters.Span));
    }

    [Fact]
    public void Parse_RichDocument_MapsActionsAndSortedInputsExactly()
    {
        RuleDslParseResult result = DslTestSupport.Parse(DslTestSupport.RichDocumentJson);

        RuleDslDocument document = Assert.IsType<RuleDslDocument>(result.Document);
        RuleDslAction action = Assert.Single(document.Actions);
        Assert.Equal(new ActionKindId(DslTestSupport.ActionKind), action.Kind);
        Assert.Equal(new Gsr.Abstractions.Serialization.SchemaId(DslTestSupport.ActionSchema), action.Schema);
        Assert.Equal(1, action.SchemaVersion);
        Assert.Equal(
            """{"amountPerAppliedDamage":0.025,"maximumPerPlot":2.0}""",
            Encoding.UTF8.GetString(action.Parameters.Span));
        Assert.Equal(DslTestSupport.Capability, action.RequiredCapability);
        Assert.Equal(3, action.Inputs.Count);
        Assert.Equal(DslTestSupport.ParameterDamageAmount, action.Inputs[0].NamespacedParameterId);
        Assert.Equal(DslTestSupport.ParameterDamageSource, action.Inputs[1].NamespacedParameterId);
        Assert.Equal(DslTestSupport.ParameterPlot, action.Inputs[2].NamespacedParameterId);

        RuleDslTriggerFieldBinding amount = Assert.IsType<RuleDslTriggerFieldBinding>(action.Inputs[0].Value);
        Assert.Equal(new Gsr.Abstractions.Serialization.SchemaId(DslTestSupport.TriggerSchema), amount.PayloadSchema);
        Assert.Equal(1, amount.PayloadSchemaVersion);
        Assert.Equal(DslTestSupport.DamageAmountField, amount.NamespacedFieldId);
        Assert.Equal(RuleValueType.Fixed64, amount.ExpectedType);

        RuleDslTriggerFieldBinding source = Assert.IsType<RuleDslTriggerFieldBinding>(action.Inputs[1].Value);
        Assert.Equal(DslTestSupport.DamageSourceField, source.NamespacedFieldId);
        Assert.Equal(RuleValueType.ObjectRef, source.ExpectedType);

        Assert.IsType<RuleDslTargetObjectBinding>(action.Inputs[2].Value);
    }

    [Fact]
    public void Parse_RichDocument_MapsConditionTreeExactly()
    {
        RuleDslParseResult result = DslTestSupport.Parse(DslTestSupport.RichDocumentJson);

        RuleDslDocument document = Assert.IsType<RuleDslDocument>(result.Document);
        RuleDslLogical root = Assert.IsType<RuleDslLogical>(document.Condition);
        Assert.Equal(ConditionOp.And, root.Op);
        Assert.Equal(2, root.Children.Count);

        RuleDslCompare typeCompare = Assert.IsType<RuleDslCompare>(root.Children[0]);
        Assert.Equal(ComparisonOperator.Equal, typeCompare.Operator);
        RuleDslTriggerFieldRead typeRead = Assert.IsType<RuleDslTriggerFieldRead>(typeCompare.Left);
        Assert.Equal(new Gsr.Abstractions.Serialization.SchemaId(DslTestSupport.TriggerSchema), typeRead.PayloadSchema);
        Assert.Equal(1, typeRead.PayloadSchemaVersion);
        Assert.Equal(DslTestSupport.DamageTypeField, typeRead.NamespacedFieldId);
        Assert.Equal(RuleValueType.EnumId, typeRead.ExpectedType);
        RuleDslEnumIdConstant enumConstant = Assert.IsType<RuleDslEnumIdConstant>(typeCompare.Right);
        Assert.Equal("gsr.damage-type", enumConstant.EnumNamespace);
        Assert.Equal("fire", enumConstant.Value);

        RuleDslCompare amountCompare = Assert.IsType<RuleDslCompare>(root.Children[1]);
        Assert.Equal(ComparisonOperator.GreaterThan, amountCompare.Operator);
        RuleDslTriggerFieldRead amountRead = Assert.IsType<RuleDslTriggerFieldRead>(amountCompare.Left);
        Assert.Equal(DslTestSupport.DamageAmountField, amountRead.NamespacedFieldId);
        Assert.Equal(RuleValueType.Fixed64, amountRead.ExpectedType);
        RuleDslFixed64Constant fixedConstant = Assert.IsType<RuleDslFixed64Constant>(amountCompare.Right);
        Assert.Equal(0, fixedConstant.Raw);
    }

    [Fact]
    public void Parse_ActionWithoutCapability_DefaultsToActionPrefixedCapability()
    {
        RuleDslParseResult result = DslTestSupport.Parse(DslTestSupport.CreateDocumentJson());

        Assert.True(result.IsSuccess);
        RuleDslAction action = Assert.Single(result.Document!.Actions);
        Assert.Equal("action." + DslTestSupport.ActionKind, action.RequiredCapability);
    }

    [Fact]
    public void Parse_OpaqueRootFields_PreservesCanonicalBytesAndRoundTrips()
    {
        string json = DslTestSupport.CreateDocumentJson(
            extraRoot: ", \"x-revision\": 3, \"x-author\": { \"tags\": [\"a\", \"b\"], \"name\": \"modder\" }");

        RuleDslParseResult result = DslTestSupport.Parse(json);

        Assert.True(result.IsSuccess);
        RuleDslDocument document = result.Document!;
        Assert.Equal(2, document.OpaqueFields.Count);
        OpaqueDslField author = document.OpaqueFields[0];
        Assert.Equal("x-author", author.Name);
        Assert.Equal("/x-author", author.JsonPointer);
        Assert.Equal(
            """{"name":"modder","tags":["a","b"]}""",
            Encoding.UTF8.GetString(author.CanonicalJson.Span));
        byte[] lengthPrefixed = author.EncodeLengthPrefixedUtf8();
        Assert.Equal(author.CanonicalJson.Length + sizeof(int), lengthPrefixed.Length);
        var decoded = OpaqueDslField.DecodeLengthPrefixedUtf8(lengthPrefixed);
        Assert.True(decoded.IsSuccess);
        Assert.Equal(author.CanonicalJson.ToArray(), decoded.Value.ToArray());

        OpaqueDslField revision = document.OpaqueFields[1];
        Assert.Equal("x-revision", revision.Name);
        Assert.Equal("/x-revision", revision.JsonPointer);
        Assert.Equal("3", Encoding.UTF8.GetString(revision.CanonicalJson.Span));
        Assert.Contains("\"x-author\":{\"name\":\"modder\",\"tags\":[\"a\",\"b\"]}", Encoding.UTF8.GetString(document.CanonicalJson.Span));

        RuleDslParseResult reparsed = DslTestSupport.CreateParser().Parse(document.CanonicalJson);
        Assert.True(reparsed.IsSuccess);
        Assert.Equal(document.OpaqueFields, reparsed.Document!.OpaqueFields);
        Assert.Equal(document.CanonicalJson.ToArray(), reparsed.Document.CanonicalJson.ToArray());
    }

    [Fact]
    public void Parse_OpaqueFieldsInDifferentOrder_ProducesSameCanonicalDocument()
    {
        string firstJson = DslTestSupport.CreateDocumentJson(
            extraRoot: ", \"x-a\": { \"b\": 1, \"a\": 2 }, \"x-b\": [1, 2]");
        string secondJson = DslTestSupport.CreateDocumentJson(
            extraRoot: ", \"x-b\": [1, 2], \"x-a\": { \"a\": 2, \"b\": 1 }");

        RuleDslParseResult first = DslTestSupport.Parse(firstJson);
        RuleDslParseResult second = DslTestSupport.Parse(secondJson);

        Assert.True(first.IsSuccess);
        Assert.True(second.IsSuccess);
        Assert.Equal(first.Document!.OpaqueFields, second.Document!.OpaqueFields);
        Assert.Equal(first.Document.CanonicalJson.ToArray(), second.Document.CanonicalJson.ToArray());
    }

    [Fact]
    public void Parse_ReorderedConditionObjectFields_ProducesSameCanonicalDocument()
    {
        string defaultJson = DslTestSupport.CreateDocumentJson();
        const string reorderedCondition =
            """{"right":{"op":"fixed64_constant","raw":0},"comparison":"greater_than","op":"compare","left":{"resultType":"Fixed64","field":"gsr.combat.damage.amount-applied","schemaVersion":1,"schema":"gsr.combat.damage-resolved","op":"read_trigger_field"}}""";
        string reorderedJson = DslTestSupport.CreateDocumentJson(conditionJson: reorderedCondition);

        RuleDslParseResult first = DslTestSupport.Parse(defaultJson);
        RuleDslParseResult second = DslTestSupport.Parse(reorderedJson);

        Assert.True(first.IsSuccess);
        Assert.True(second.IsSuccess);
        Assert.Equal(first.Document!.CanonicalJson.ToArray(), second.Document!.CanonicalJson.ToArray());
    }

    [Fact]
    public void Parse_ReorderedActionInputs_ProducesSameSortedInputOrder()
    {
        const string reorderedInputs =
            """{"gsr.agriculture.input.plot":{"from":"target_object"},"gsr.agriculture.input.damage-source":{"from":"trigger_field","schema":"gsr.combat.damage-resolved","schemaVersion":1,"field":"gsr.combat.damage.source","resultType":"ObjectRef"},"gsr.agriculture.input.damage-amount":{"from":"trigger_field","schema":"gsr.combat.damage-resolved","schemaVersion":1,"field":"gsr.combat.damage.amount-applied","resultType":"Fixed64"}}""";

        RuleDslParseResult defaultResult = DslTestSupport.Parse(DslTestSupport.CreateDocumentJson());
        RuleDslParseResult reorderedResult = DslTestSupport.Parse(
            DslTestSupport.CreateDocumentJson(inputsJson: reorderedInputs));

        Assert.True(defaultResult.IsSuccess);
        Assert.True(reorderedResult.IsSuccess);
        string[] defaultIds = defaultResult.Document!.Actions[0].Inputs
            .Select(static input => input.NamespacedParameterId)
            .ToArray();
        string[] reorderedIds = reorderedResult.Document!.Actions[0].Inputs
            .Select(static input => input.NamespacedParameterId)
            .ToArray();
        Assert.Equal(defaultIds, reorderedIds);
    }

    [Fact]
    public void Parse_DuplicateRootKey_ReturnsDuplicateKeyDiagnostic()
    {
        string json = DslTestSupport.CreateDocumentJson().Replace(
            "\"id\": \"rule-one\",",
            "\"id\": \"rule-one\",\r\n  \"id\": \"other\",",
            StringComparison.Ordinal);

        RuleDslParseResult result = DslTestSupport.Parse(json);

        Assert.False(result.IsSuccess);
        Assert.Null(result.Document);
        RuleDiagnostic diagnostic = Assert.Single(result.Diagnostics);
        Assert.Equal(DslDiagnosticCodes.DuplicateKey, diagnostic.Code);
        Assert.Equal("/id", diagnostic.JsonPointer);
    }

    [Fact]
    public void Parse_DuplicateConditionOpKey_ReturnsDuplicateKeyDiagnostic()
    {
        const string duplicateOpCondition =
            """{"op":"boolean_constant","op":"boolean_constant","value":true}""";

        RuleDslParseResult result = DslTestSupport.Parse(
            DslTestSupport.CreateDocumentJson(conditionJson: duplicateOpCondition));

        Assert.False(result.IsSuccess);
        RuleDiagnostic diagnostic = Assert.Single(result.Diagnostics);
        Assert.Equal(DslDiagnosticCodes.DuplicateKey, diagnostic.Code);
        Assert.Equal("/condition/op", diagnostic.JsonPointer);
    }

    [Fact]
    public void Parse_MissingRequiredField_ReturnsMissingRequiredFieldDiagnostic()
    {
        RuleDslParseResult result = DslTestSupport.Parse("""{"id":"rule-one"}""");

        Assert.False(result.IsSuccess);
        RuleDiagnostic diagnostic = Assert.Single(result.Diagnostics);
        Assert.Equal(DslDiagnosticCodes.MissingRequiredField, diagnostic.Code);
        Assert.Equal("/namespace", diagnostic.JsonPointer);
    }

    [Fact]
    public void Parse_UnknownRootField_ReturnsUnknownFieldDiagnostic()
    {
        RuleDslParseResult result = DslTestSupport.Parse(
            DslTestSupport.CreateDocumentJson(extraRoot: ", \"unknownRequiredField\": 1"));

        Assert.False(result.IsSuccess);
        RuleDiagnostic diagnostic = Assert.Single(result.Diagnostics);
        Assert.Equal(DslDiagnosticCodes.UnknownField, diagnostic.Code);
        Assert.Equal("/unknownRequiredField", diagnostic.JsonPointer);
    }

    [Fact]
    public void Parse_UnknownNestedField_ReturnsUnknownFieldDiagnostic()
    {
        string json = DslTestSupport.CreateDocumentJson().Replace(
            "\"maxTargets\": 4,",
            "\"maxTargets\": 4,\r\n    \"extra\": 1,",
            StringComparison.Ordinal);

        RuleDslParseResult result = DslTestSupport.Parse(json);

        Assert.False(result.IsSuccess);
        RuleDiagnostic diagnostic = Assert.Single(result.Diagnostics);
        Assert.Equal(DslDiagnosticCodes.UnknownField, diagnostic.Code);
        Assert.Equal("/targets/extra", diagnostic.JsonPointer);
    }

    [Fact]
    public void Parse_UnknownConditionNodeType_ReturnsUnknownNodeTypeDiagnostic()
    {
        RuleDslParseResult result = DslTestSupport.Parse(
            DslTestSupport.CreateDocumentJson(conditionJson: """{"op":"method_call"}"""));

        Assert.False(result.IsSuccess);
        RuleDiagnostic diagnostic = Assert.Single(result.Diagnostics);
        Assert.Equal(DslDiagnosticCodes.UnknownNodeType, diagnostic.Code);
        Assert.Equal("/condition/op", diagnostic.JsonPointer);
    }

    [Fact]
    public void Parse_UnknownActionBindingSource_ReturnsUnknownActionBindingDiagnostic()
    {
        const string inputs = """{"gsr.agriculture.input.plot":{"from":"script_call"}}""";

        RuleDslParseResult result = DslTestSupport.Parse(
            DslTestSupport.CreateDocumentJson(inputsJson: inputs));

        Assert.False(result.IsSuccess);
        RuleDiagnostic diagnostic = Assert.Single(result.Diagnostics);
        Assert.Equal(DslDiagnosticCodes.UnknownActionBinding, diagnostic.Code);
        Assert.Equal("/actions/0/inputs/gsr.agriculture.input.plot/from", diagnostic.JsonPointer);
    }

    [Fact]
    public void Parse_UnknownConditionField_ReturnsUnknownFieldDiagnostic()
    {
        const string condition = """{"op":"boolean_constant","value":true,"handler":"x"}""";

        RuleDslParseResult result = DslTestSupport.Parse(
            DslTestSupport.CreateDocumentJson(conditionJson: condition));

        Assert.False(result.IsSuccess);
        RuleDiagnostic diagnostic = Assert.Single(result.Diagnostics);
        Assert.Equal(DslDiagnosticCodes.UnknownField, diagnostic.Code);
        Assert.Equal("/condition/handler", diagnostic.JsonPointer);
    }

    [Fact]
    public void Parse_InvalidJson_ReturnsInvalidJsonDiagnostic()
    {
        RuleDslParseResult result = DslTestSupport.Parse("""{"id": """);

        Assert.False(result.IsSuccess);
        RuleDiagnostic diagnostic = Assert.Single(result.Diagnostics);
        Assert.Equal(DslDiagnosticCodes.InvalidJson, diagnostic.Code);
        Assert.Equal("/", diagnostic.JsonPointer);
    }

    [Fact]
    public void Parse_InvalidUtf8Bytes_ReturnsInvalidUtf8Diagnostic()
    {
        byte[] invalid = { (byte)'{', (byte)'"', 0xFF, (byte)'"', (byte)':', (byte)'1', (byte)'}' };

        RuleDslParseResult result = DslTestSupport.CreateParser().Parse(invalid);

        Assert.False(result.IsSuccess);
        RuleDiagnostic diagnostic = Assert.Single(result.Diagnostics);
        Assert.Equal(DslDiagnosticCodes.InvalidUtf8, diagnostic.Code);
        Assert.Equal("/", diagnostic.JsonPointer);
    }

    [Fact]
    public void Parse_TrailingContent_ReturnsTrailingDataDiagnostic()
    {
        RuleDslParseResult result = DslTestSupport.Parse("{} {}");

        Assert.False(result.IsSuccess);
        RuleDiagnostic diagnostic = Assert.Single(result.Diagnostics);
        Assert.Equal(DslDiagnosticCodes.TrailingData, diagnostic.Code);
        Assert.Equal("/", diagnostic.JsonPointer);
    }

    [Fact]
    public void Parse_InputExceedsByteLimit_ReturnsInputTooLargeDiagnostic()
    {
        RuleDslParseResult result = DslTestSupport.Parse(
            DslTestSupport.CreateDocumentJson(),
            new RuleDslParserLimits(MaxBytes: 64));

        Assert.False(result.IsSuccess);
        RuleDiagnostic diagnostic = Assert.Single(result.Diagnostics);
        Assert.Equal(DslDiagnosticCodes.InputTooLarge, diagnostic.Code);
        Assert.Equal("/", diagnostic.JsonPointer);
    }

    [Fact]
    public void Parse_NestingExceedsDepthLimit_ReturnsDepthExceededDiagnostic()
    {
        RuleDslParseResult result = DslTestSupport.Parse(
            """{"a":{"b":{"c":1}}}""",
            new RuleDslParserLimits(MaxDepth: 2));

        Assert.False(result.IsSuccess);
        RuleDiagnostic diagnostic = Assert.Single(result.Diagnostics);
        Assert.Equal(DslDiagnosticCodes.DepthExceeded, diagnostic.Code);
        Assert.Equal("/a/b", diagnostic.JsonPointer);
    }

    [Fact]
    public void Parse_NodeCountExceedsLimit_ReturnsNodeLimitExceededDiagnostic()
    {
        RuleDslParseResult result = DslTestSupport.Parse(
            DslTestSupport.CreateDocumentJson(),
            new RuleDslParserLimits(MaxNodes: 5));

        Assert.False(result.IsSuccess);
        RuleDiagnostic diagnostic = Assert.Single(result.Diagnostics);
        Assert.Equal(DslDiagnosticCodes.NodeLimitExceeded, diagnostic.Code);
        Assert.Equal("/scopePolicy", diagnostic.JsonPointer);
    }

    [Fact]
    public void Parse_PropertiesExceedLimit_ReturnsPropertyLimitExceededDiagnostic()
    {
        RuleDslParseResult result = DslTestSupport.Parse(
            DslTestSupport.CreateDocumentJson(),
            new RuleDslParserLimits(MaxPropertiesPerObject: 3));

        Assert.False(result.IsSuccess);
        RuleDiagnostic diagnostic = Assert.Single(result.Diagnostics);
        Assert.Equal(DslDiagnosticCodes.PropertyLimitExceeded, diagnostic.Code);
        Assert.Equal("/", diagnostic.JsonPointer);
    }

    [Fact]
    public void Parse_ArrayItemsExceedLimit_ReturnsArrayLimitExceededDiagnostic()
    {
        RuleDslParseResult result = DslTestSupport.Parse(
            """{"a":[1,2]}""",
            new RuleDslParserLimits(MaxArrayItems: 1));

        Assert.False(result.IsSuccess);
        RuleDiagnostic diagnostic = Assert.Single(result.Diagnostics);
        Assert.Equal(DslDiagnosticCodes.ArrayLimitExceeded, diagnostic.Code);
        Assert.Equal("/a", diagnostic.JsonPointer);
    }

    [Fact]
    public void Parse_StringExceedsLimit_ReturnsStringLimitExceededDiagnostic()
    {
        RuleDslParseResult result = DslTestSupport.Parse(
            DslTestSupport.CreateDocumentJson(),
            new RuleDslParserLimits(MaxStringLength: 8));

        Assert.False(result.IsSuccess);
        RuleDiagnostic diagnostic = Assert.Single(result.Diagnostics);
        Assert.Equal(DslDiagnosticCodes.StringLimitExceeded, diagnostic.Code);
        Assert.Equal("/namespace", diagnostic.JsonPointer);
    }

    [Fact]
    public void Parse_OpaqueFieldCountExceedsLimit_ReturnsOpaqueFieldLimitExceededDiagnostic()
    {
        RuleDslParseResult result = DslTestSupport.Parse(
            DslTestSupport.CreateDocumentJson(extraRoot: ", \"x-a\": 1, \"x-b\": 2"),
            new RuleDslParserLimits(MaxOpaqueFields: 1));

        Assert.False(result.IsSuccess);
        RuleDiagnostic diagnostic = Assert.Single(result.Diagnostics);
        Assert.Equal(DslDiagnosticCodes.OpaqueFieldLimitExceeded, diagnostic.Code);
        Assert.Equal("/x-b", diagnostic.JsonPointer);
    }

    [Fact]
    public void Parse_OpaqueFieldWithExecutionKey_ReturnsOpaqueDisguisedExecutionDiagnostic()
    {
        RuleDslParseResult result = DslTestSupport.Parse(
            DslTestSupport.CreateDocumentJson(extraRoot: ", \"x-meta\": { \"script\": \"hello\" }"));

        Assert.False(result.IsSuccess);
        RuleDiagnostic diagnostic = Assert.Single(result.Diagnostics);
        Assert.Equal(DslDiagnosticCodes.OpaqueDisguisedExecution, diagnostic.Code);
        Assert.Equal("/x-meta/script", diagnostic.JsonPointer);
    }

    [Fact]
    public void Parse_OpaqueFieldNameWithExecutionToken_ReturnsOpaqueDisguisedExecutionDiagnostic()
    {
        RuleDslParseResult result = DslTestSupport.Parse(
            DslTestSupport.CreateDocumentJson(extraRoot: ", \"x-script\": { \"a\": 1 }"));

        Assert.False(result.IsSuccess);
        RuleDiagnostic diagnostic = Assert.Single(result.Diagnostics);
        Assert.Equal(DslDiagnosticCodes.OpaqueDisguisedExecution, diagnostic.Code);
        Assert.Equal("/x-script", diagnostic.JsonPointer);
    }

    [Fact]
    public void Parse_DollarRefRootField_ReturnsForbiddenContentDiagnostic()
    {
        RuleDslParseResult result = DslTestSupport.Parse(
            DslTestSupport.CreateDocumentJson(extraRoot: ", \"$ref\": \"#/condition\""));

        Assert.False(result.IsSuccess);
        RuleDiagnostic diagnostic = Assert.Single(result.Diagnostics);
        Assert.Equal(DslDiagnosticCodes.ForbiddenContent, diagnostic.Code);
        Assert.Equal("/$ref", diagnostic.JsonPointer);
    }

    [Fact]
    public void Parse_NonCanonicalOpaqueKey_ReturnsInvalidOpaqueFieldDiagnostic()
    {
        RuleDslParseResult result = DslTestSupport.Parse(
            DslTestSupport.CreateDocumentJson(extraRoot: ", \"X-meta\": 1"));

        Assert.False(result.IsSuccess);
        RuleDiagnostic diagnostic = Assert.Single(result.Diagnostics);
        Assert.Equal(DslDiagnosticCodes.InvalidOpaqueField, diagnostic.Code);
        Assert.Equal("/X-meta", diagnostic.JsonPointer);
    }

    [Theory]
    [InlineData("System.Reflection.MethodInfo")]
    [InlineData("Assembly.Load")]
    [InlineData("MethodInfo.Invoke(x)")]
    [InlineData("eval(1+1)")]
    [InlineData("../secret")]
    [InlineData("http://evil.example")]
    [InlineData("#!/bin/sh")]
    [InlineData("C:/Windows/System32")]
    [InlineData("Gsr.Rules.Runtime.Compiler")]
    [InlineData("Some.Library.dll")]
    public void Parse_ConditionStringConstantWithAttackPayload_ReturnsForbiddenContentDiagnostic(
        string payload)
    {
        string condition = "{\"op\":\"string_id_constant\",\"value\":\"" + payload + "\"}";

        RuleDslParseResult result = DslTestSupport.Parse(
            DslTestSupport.CreateDocumentJson(conditionJson: condition));

        Assert.False(result.IsSuccess);
        RuleDiagnostic diagnostic = Assert.Single(result.Diagnostics);
        Assert.Equal(DslDiagnosticCodes.ForbiddenContent, diagnostic.Code);
        Assert.Equal("/condition/value", diagnostic.JsonPointer);
    }

    [Fact]
    public void Parse_ConditionStringWithControlCharacter_ReturnsForbiddenContentDiagnostic()
    {
        const string condition = """{"op":"string_id_constant","value":"a\u0000b"}""";

        RuleDslParseResult result = DslTestSupport.Parse(
            DslTestSupport.CreateDocumentJson(conditionJson: condition));

        Assert.False(result.IsSuccess);
        RuleDiagnostic diagnostic = Assert.Single(result.Diagnostics);
        Assert.Equal(DslDiagnosticCodes.ForbiddenContent, diagnostic.Code);
        Assert.Equal("/condition/value", diagnostic.JsonPointer);
    }

    [Fact]
    public void Parse_TrustLevelL2_ReturnsUnsupportedTrustLevelDiagnostic()
    {
        string json = DslTestSupport.CreateDocumentJson().Replace(
            "\"trustLevel\": \"L1\"",
            "\"trustLevel\": \"L2\"",
            StringComparison.Ordinal);

        RuleDslParseResult result = DslTestSupport.Parse(json);

        Assert.False(result.IsSuccess);
        RuleDiagnostic diagnostic = Assert.Single(result.Diagnostics);
        Assert.Equal(DslDiagnosticCodes.UnsupportedTrustLevel, diagnostic.Code);
        Assert.Equal("/trustLevel", diagnostic.JsonPointer);
    }

    [Fact]
    public void Parse_TrustLevelL3_ReturnsTrustedAssemblyNotApprovedDiagnostic()
    {
        string json = DslTestSupport.CreateDocumentJson().Replace(
            "\"trustLevel\": \"L1\"",
            "\"trustLevel\": \"L3\"",
            StringComparison.Ordinal);

        RuleDslParseResult result = DslTestSupport.Parse(json);

        Assert.False(result.IsSuccess);
        RuleDiagnostic diagnostic = Assert.Single(result.Diagnostics);
        Assert.Equal(DslDiagnosticCodes.TrustedAssemblyNotApproved, diagnostic.Code);
        Assert.Equal("/trustLevel", diagnostic.JsonPointer);
    }

    [Fact]
    public void Parse_TargetBindingMismatch_ReturnsTargetBindingMismatchDiagnostic()
    {
        string json = DslTestSupport.CreateDocumentJson().Replace(
            "\"binding\": \"SnapshotAtTrigger\"",
            "\"binding\": \"ResolveAtExecution\"",
            StringComparison.Ordinal);

        RuleDslParseResult result = DslTestSupport.Parse(json);

        Assert.False(result.IsSuccess);
        RuleDiagnostic diagnostic = Assert.Single(result.Diagnostics);
        Assert.Equal(DslDiagnosticCodes.TargetBindingMismatch, diagnostic.Code);
        Assert.Equal("/targets/binding", diagnostic.JsonPointer);
    }

    [Fact]
    public void Parse_RequiredCapabilitiesDuplicate_ReturnsDuplicateCapabilityDiagnostic()
    {
        RuleDslParseResult result = DslTestSupport.Parse(
            DslTestSupport.CreateDocumentJson(
                extraRoot: ", \"requiredCapabilities\": [\"action.a.b\", \"action.a.b\"]"));

        Assert.False(result.IsSuccess);
        RuleDiagnostic diagnostic = Assert.Single(result.Diagnostics);
        Assert.Equal(DslDiagnosticCodes.DuplicateCapability, diagnostic.Code);
        Assert.Equal("/requiredCapabilities/1", diagnostic.JsonPointer);
    }

    [Fact]
    public void Parse_BooleanConstant_MapsTypedNode()
    {
        RuleDslParseResult result = DslTestSupport.Parse(
            DslTestSupport.CreateDocumentJson(
                conditionJson: """{"op":"boolean_constant","value":true}"""));

        RuleDslBooleanConstant constant = Assert.IsType<RuleDslBooleanConstant>(result.Document!.Condition);
        Assert.True(constant.Value);
    }

    [Fact]
    public void Parse_Int64Constant_MapsTypedNode()
    {
        RuleDslParseResult result = DslTestSupport.Parse(
            DslTestSupport.CreateDocumentJson(
                conditionJson: """{"op":"int64_constant","value":-42}"""));

        RuleDslInt64Constant constant = Assert.IsType<RuleDslInt64Constant>(result.Document!.Condition);
        Assert.Equal(-42, constant.Value);
    }

    [Fact]
    public void Parse_StringIdConstant_MapsTypedNode()
    {
        RuleDslParseResult result = DslTestSupport.Parse(
            DslTestSupport.CreateDocumentJson(
                conditionJson: """{"op":"string_id_constant","value":"some-id"}"""));

        RuleDslStringIdConstant constant = Assert.IsType<RuleDslStringIdConstant>(result.Document!.Condition);
        Assert.Equal("some-id", constant.Value);
    }

    [Fact]
    public void Parse_ObjectRefConstant_MapsTypedReference()
    {
        const string condition =
            """{"op":"object_ref_constant","worldHigh":1,"worldLow":2,"objectKind":"gsr.test.entity","stableHigh":3,"stableLow":4}""";

        RuleDslParseResult result = DslTestSupport.Parse(
            DslTestSupport.CreateDocumentJson(conditionJson: condition));

        RuleDslObjectRefConstant constant = Assert.IsType<RuleDslObjectRefConstant>(result.Document!.Condition);
        Assert.Equal(new WorldId(1, 2), constant.Value.World);
        Assert.Equal("gsr.test.entity", constant.Value.Kind.Value);
        Assert.Equal(new StableId(3, 4), constant.Value.Id);
    }

    [Fact]
    public void Parse_ObjectRefConstantWithEmptyIdentity_ReturnsInvalidFieldValueDiagnostic()
    {
        const string condition =
            """{"op":"object_ref_constant","worldHigh":0,"worldLow":0,"objectKind":"gsr.test.entity","stableHigh":3,"stableLow":4}""";

        RuleDslParseResult result = DslTestSupport.Parse(
            DslTestSupport.CreateDocumentJson(conditionJson: condition));

        Assert.False(result.IsSuccess);
        RuleDiagnostic diagnostic = Assert.Single(result.Diagnostics);
        Assert.Equal(DslDiagnosticCodes.InvalidFieldValue, diagnostic.Code);
        Assert.Equal("/condition", diagnostic.JsonPointer);
    }

    [Fact]
    public void Parse_Fixed64ConstantRawOverflow_ReturnsInvalidFieldValueDiagnostic()
    {
        const string condition = """{"op":"fixed64_constant","raw":9223372036854775808}""";

        RuleDslParseResult result = DslTestSupport.Parse(
            DslTestSupport.CreateDocumentJson(conditionJson: condition));

        Assert.False(result.IsSuccess);
        RuleDiagnostic diagnostic = Assert.Single(result.Diagnostics);
        Assert.Equal(DslDiagnosticCodes.InvalidFieldValue, diagnostic.Code);
        Assert.Equal("/condition/raw", diagnostic.JsonPointer);
    }

    [Fact]
    public void Parse_LogicalNodes_MapsOperatorsAndChildren()
    {
        const string condition =
            """{"op":"and","children":[{"op":"boolean_constant","value":true},{"op":"not","children":[{"op":"boolean_constant","value":false}]}]}""";

        RuleDslParseResult result = DslTestSupport.Parse(
            DslTestSupport.CreateDocumentJson(conditionJson: condition));

        RuleDslLogical root = Assert.IsType<RuleDslLogical>(result.Document!.Condition);
        Assert.Equal(ConditionOp.And, root.Op);
        Assert.Equal(2, root.Children.Count);
        RuleDslLogical notNode = Assert.IsType<RuleDslLogical>(root.Children[1]);
        Assert.Equal(ConditionOp.Not, notNode.Op);
        RuleDslBooleanConstant child = Assert.IsType<RuleDslBooleanConstant>(Assert.Single(notNode.Children));
        Assert.False(child.Value);
    }

    [Fact]
    public void Parse_AllWrapper_MapsLogicalAnd()
    {
        const string condition = """{"all":[{"op":"boolean_constant","value":true}]}""";

        RuleDslParseResult result = DslTestSupport.Parse(
            DslTestSupport.CreateDocumentJson(conditionJson: condition));

        RuleDslLogical root = Assert.IsType<RuleDslLogical>(result.Document!.Condition);
        Assert.Equal(ConditionOp.And, root.Op);
        Assert.Single(root.Children);
    }

    [Fact]
    public void Parse_NotWithTwoChildren_ReturnsInvalidConditionArityDiagnostic()
    {
        const string condition =
            """{"op":"not","children":[{"op":"boolean_constant","value":true},{"op":"boolean_constant","value":false}]}""";

        RuleDslParseResult result = DslTestSupport.Parse(
            DslTestSupport.CreateDocumentJson(conditionJson: condition));

        Assert.False(result.IsSuccess);
        RuleDiagnostic diagnostic = Assert.Single(result.Diagnostics);
        Assert.Equal(DslDiagnosticCodes.InvalidConditionArity, diagnostic.Code);
        Assert.Equal("/condition/children", diagnostic.JsonPointer);
    }

    [Theory]
    [InlineData("equal", ComparisonOperator.Equal)]
    [InlineData("not_equal", ComparisonOperator.NotEqual)]
    [InlineData("less_than", ComparisonOperator.LessThan)]
    [InlineData("less_or_equal", ComparisonOperator.LessOrEqual)]
    [InlineData("greater_than", ComparisonOperator.GreaterThan)]
    [InlineData("greater_or_equal", ComparisonOperator.GreaterOrEqual)]
    public void Parse_ComparisonOperator_MapsExpectedOperator(
        string comparison,
        ComparisonOperator expected)
    {
        string condition =
            "{\"op\":\"compare\",\"left\":{\"op\":\"int64_constant\",\"value\":1},\"comparison\":\"" +
            comparison +
            "\",\"right\":{\"op\":\"int64_constant\",\"value\":2}}";

        RuleDslParseResult result = DslTestSupport.Parse(
            DslTestSupport.CreateDocumentJson(conditionJson: condition));

        RuleDslCompare compare = Assert.IsType<RuleDslCompare>(result.Document!.Condition);
        Assert.Equal(expected, compare.Operator);
    }

    [Fact]
    public void Parse_ReadNodes_MapsBindingsAndIdentifiers()
    {
        const string condition =
            """{"op":"and","children":[{"op":"read_attribute","binding":{"kind":"scope_anchor"},"attributeId":"gsr.attr.health"},{"op":"has_tag","binding":{"kind":"event_source"},"tagId":"gsr.tag.burning"},{"op":"read_field","binding":{"kind":"event_subject"},"fieldId":"gsr.field.fertility"},{"op":"read_relation_count","binding":{"kind":"event_target"},"relationTypeId":"gsr.relation.owner"}]}""";

        RuleDslParseResult result = DslTestSupport.Parse(
            DslTestSupport.CreateDocumentJson(conditionJson: condition));

        RuleDslLogical root = Assert.IsType<RuleDslLogical>(result.Document!.Condition);
        RuleDslAttributeRead attribute = Assert.IsType<RuleDslAttributeRead>(root.Children[0]);
        Assert.Equal(ObjectBindingKind.ScopeAnchor, attribute.Binding.Kind);
        Assert.Equal("gsr.attr.health", attribute.AttributeId);
        RuleDslTagCheck tag = Assert.IsType<RuleDslTagCheck>(root.Children[1]);
        Assert.Equal(ObjectBindingKind.EventSource, tag.Binding.Kind);
        Assert.Equal("gsr.tag.burning", tag.TagId);
        RuleDslFieldRead field = Assert.IsType<RuleDslFieldRead>(root.Children[2]);
        Assert.Equal(SpatialBindingKind.EventSubject, field.Binding.Kind);
        Assert.Equal("gsr.field.fertility", field.FieldId);
        RuleDslRelationCount relation = Assert.IsType<RuleDslRelationCount>(root.Children[3]);
        Assert.Equal(ObjectBindingKind.EventTarget, relation.Binding.Kind);
        Assert.Equal("gsr.relation.owner", relation.RelationTypeId);
    }

    [Fact]
    public void Parse_ExplicitObjectBinding_MapsObjectRef()
    {
        const string condition =
            """{"op":"read_attribute","binding":{"kind":"explicit","worldHigh":1,"worldLow":2,"objectKind":"gsr.test.entity","stableHigh":3,"stableLow":4},"attributeId":"gsr.attr.health"}""";

        RuleDslParseResult result = DslTestSupport.Parse(
            DslTestSupport.CreateDocumentJson(conditionJson: condition));

        RuleDslAttributeRead read = Assert.IsType<RuleDslAttributeRead>(result.Document!.Condition);
        Assert.Equal(ObjectBindingKind.Explicit, read.Binding.Kind);
        Assert.NotNull(read.Binding.ExplicitReference);
        Assert.Equal(new WorldId(1, 2), read.Binding.ExplicitReference.Value.World);
        Assert.Equal(new StableId(3, 4), read.Binding.ExplicitReference.Value.Id);
    }

    [Fact]
    public void Parse_ExplicitSpatialBinding_MapsObjectRef()
    {
        const string condition =
            """{"op":"read_field","binding":{"kind":"explicit","worldHigh":1,"worldLow":2,"objectKind":"gsr.test.entity","stableHigh":3,"stableLow":4},"fieldId":"gsr.field.fertility"}""";

        RuleDslParseResult result = DslTestSupport.Parse(
            DslTestSupport.CreateDocumentJson(conditionJson: condition));

        RuleDslFieldRead read = Assert.IsType<RuleDslFieldRead>(result.Document!.Condition);
        Assert.Equal(SpatialBindingKind.Explicit, read.Binding.Kind);
        Assert.NotNull(read.Binding.ExplicitReference);
        Assert.Equal(new WorldId(1, 2), read.Binding.ExplicitReference.Value.World);
    }

    [Fact]
    public void Parse_LiteralActionBindings_MapsClosedRuleValues()
    {
        const string inputs =
            """{"gsr.input.boolean":{"from":"literal","type":"Boolean","value":true},"gsr.input.int64":{"from":"literal","type":"Int64","value":-7},"gsr.input.fixed64":{"from":"literal","type":"Fixed64","raw":123},"gsr.input.string_id":{"from":"literal","type":"StringId","value":"abc"},"gsr.input.enum_id":{"from":"literal","type":"EnumId","enumNamespace":"gsr.damage-type","value":"fire"},"gsr.input.object_ref":{"from":"literal","type":"ObjectRef","worldHigh":1,"worldLow":2,"objectKind":"gsr.test.entity","stableHigh":3,"stableLow":4},"gsr.input.vector3_fixed":{"from":"literal","type":"Vector3Fixed","x":1,"y":2,"z":3}}""";

        RuleDslParseResult result = DslTestSupport.Parse(
            DslTestSupport.CreateDocumentJson(inputsJson: inputs));

        Assert.True(result.IsSuccess);
        RuleDslAction action = Assert.Single(result.Document!.Actions);
        Assert.Equal(7, action.Inputs.Count);
        RuleDslLiteralBinding boolean = Assert.IsType<RuleDslLiteralBinding>(
            FindInput(action, "gsr.input.boolean").Value);
        Assert.True(Assert.IsType<BooleanRuleValue>(boolean.Value).Value);
        Assert.Equal(-7, Assert.IsType<Int64RuleValue>(FindInput(action, "gsr.input.int64").IsLiteral()).Value);
        Fixed64RuleValue fixedValue = Assert.IsType<Fixed64RuleValue>(
            Assert.IsType<RuleDslLiteralBinding>(FindInput(action, "gsr.input.fixed64").Value).Value);
        Assert.Equal(123, fixedValue.Value.Raw);
        StringIdRuleValue stringValue = Assert.IsType<StringIdRuleValue>(
            Assert.IsType<RuleDslLiteralBinding>(FindInput(action, "gsr.input.string_id").Value).Value);
        Assert.Equal("abc", stringValue.Value);
        EnumIdRuleValue enumValue = Assert.IsType<EnumIdRuleValue>(
            Assert.IsType<RuleDslLiteralBinding>(FindInput(action, "gsr.input.enum_id").Value).Value);
        Assert.Equal("gsr.damage-type", enumValue.EnumNamespace);
        Assert.Equal("fire", enumValue.Value);
        ObjectRefRuleValue objectRefValue = Assert.IsType<ObjectRefRuleValue>(
            Assert.IsType<RuleDslLiteralBinding>(FindInput(action, "gsr.input.object_ref").Value).Value);
        Assert.Equal(new WorldId(1, 2), objectRefValue.Value.World);
        Vector3FixedRuleValue vectorValue = Assert.IsType<Vector3FixedRuleValue>(
            Assert.IsType<RuleDslLiteralBinding>(FindInput(action, "gsr.input.vector3_fixed").Value).Value);
        Assert.Equal(1, vectorValue.X.Raw);
        Assert.Equal(2, vectorValue.Y.Raw);
        Assert.Equal(3, vectorValue.Z.Raw);
    }

    [Fact]
    public void Parse_LifecycleWithDuration_MapsTimeDuration()
    {
        string json = DslTestSupport.CreateDocumentJson().Replace(
            "\"mode\": \"Repeating\"",
            "\"mode\": \"Persistent\", \"refreshPolicy\": \"StackCapped\", \"maximumActivations\": 3, \"duration\": {\"domain\": \"gsr.time.game\", \"units\": 50}",
            StringComparison.Ordinal);

        RuleDslParseResult result = DslTestSupport.Parse(json);

        Assert.True(result.IsSuccess);
        RuleDslLifecycle lifecycle = result.Document!.Lifecycle;
        Assert.Equal(RuleLifecycleMode.Persistent, lifecycle.Mode);
        Assert.Equal(RuleRefreshPolicy.StackCapped, lifecycle.RefreshPolicy);
        Assert.Equal(3, lifecycle.MaximumActivations);
        Assert.Equal(new TimeDuration(new TimeDomainId("gsr.time.game"), 50), lifecycle.Duration);
    }

    [Fact]
    public void Parse_ExplicitContentHash_NormalizesAndUsesProvidedValue()
    {
        RuleDslParseResult result = DslTestSupport.Parse(
            DslTestSupport.CreateDocumentJson(
                extraRoot: ", \"contentHash\": \"" + DslTestSupport.ContentHash + "\""));

        Assert.True(result.IsSuccess);
        Assert.Equal(DslTestSupport.ContentHash, result.Document!.ContentHash);
    }

    [Fact]
    public void Parse_InvalidContentHash_ReturnsInvalidFieldValueDiagnostic()
    {
        RuleDslParseResult result = DslTestSupport.Parse(
            DslTestSupport.CreateDocumentJson(extraRoot: ", \"contentHash\": \"bad\""));

        Assert.False(result.IsSuccess);
        RuleDiagnostic diagnostic = Assert.Single(result.Diagnostics);
        Assert.Equal(DslDiagnosticCodes.InvalidFieldValue, diagnostic.Code);
        Assert.Equal("/contentHash", diagnostic.JsonPointer);
    }

    [Fact]
    public void Parse_DiagnosticsWithMultipleErrors_AreStableAcrossRuns()
    {
        string json = DslTestSupport.CreateDocumentJson(
            extraRoot: ", \"unknownRequiredField\": 1");

        RuleDslParseResult first = DslTestSupport.Parse(json);
        RuleDslParseResult second = DslTestSupport.Parse(json);

        Assert.Equal(first.Diagnostics, second.Diagnostics);
    }

    private static RuleDslActionInput FindInput(RuleDslAction action, string id)
    {
        foreach (RuleDslActionInput input in action.Inputs)
        {
            if (string.Equals(input.NamespacedParameterId, id, StringComparison.Ordinal))
            {
                return input;
            }
        }

        throw new InvalidOperationException("Input not found: " + id);
    }
}

internal static class RuleDslActionInputTestExtensions
{
    public static RuleValue IsLiteral(this RuleDslActionInput input)
        => Assert.IsType<RuleDslLiteralBinding>(input.Value).Value;
}
