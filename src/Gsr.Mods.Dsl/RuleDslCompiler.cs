using System.Buffers.Binary;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Messages;
using Gsr.Abstractions.Numerics;
using Gsr.Abstractions.Results;
using Gsr.Mods.Contracts;
using Gsr.Rules.Abstractions;

namespace Gsr.Mods.Dsl;

/// <summary>Strongly typed result of compiling one restricted DSL document for a validated Mod manifest.</summary>
public sealed record RuleDslCompileResult
{
    private readonly IReadOnlyList<OpaqueDslField> _opaqueFields;
    private readonly IReadOnlyList<RuleDiagnostic> _diagnostics;

    public RuleDslCompileResult(
        RuleDefinition? definition,
        CompiledRulePlan? plan,
        IReadOnlyList<OpaqueDslField>? opaqueFields,
        IReadOnlyList<RuleDiagnostic>? diagnostics,
        string? dslPlanHash)
    {
        Definition = definition;
        Plan = plan;
        _opaqueFields = opaqueFields is null
            ? Array.AsReadOnly(Array.Empty<OpaqueDslField>())
            : Array.AsReadOnly(opaqueFields.ToArray());
        _diagnostics = RuleDslDiagnosticOrder.Normalize(diagnostics);
        DslPlanHash = dslPlanHash;
    }

    public RuleDefinition? Definition { get; }

    public CompiledRulePlan? Plan { get; }

    public IReadOnlyList<OpaqueDslField> OpaqueFields => _opaqueFields;

    public IReadOnlyList<RuleDiagnostic> Diagnostics => _diagnostics;

    /// <summary>
    /// Deterministic SHA-256 plan digest over canonical DSL bytes, the rule plan hash, provider schema/version
    /// metadata, Mod identity, trust level, and capability decisions. Null when compilation fails.
    /// </summary>
    public string? DslPlanHash { get; }

    public bool IsSuccess =>
        Plan is not null &&
        DslPlanHash is not null &&
        _diagnostics.All(static diagnostic => !diagnostic.IsError);
}

/// <summary>
/// Compiles restricted L0/L1 rule DSL documents into <see cref="RuleDefinition"/> and delegates AST/provider
/// validation to the injected <see cref="IRuleCompiler"/> contract. It also enforces Mod trust level,
/// capability boundaries, and deterministic plan identity without referencing Rules.Runtime.
/// </summary>
/// <remarks>
/// Security checklist enforced by this compiler:
/// <list type="bullet">
/// <item>Only L0/L1 content is accepted; L2/L3 manifests or documents are rejected as unsupported/not approved.</item>
/// <item>DSL-required capabilities must be declared by the Mod manifest and granted by the host authority;
/// Mods cannot extend their own grants.</item>
/// <item>No reflection, assembly loading, file/network/process access, arbitrary C#/script evaluation, or
/// unbounded loops are used; all validation loops are bounded by parsed document limits.</item>
/// <item>Any parse, capability, mapping, or compiler error yields no plan and no DSL plan hash.</item>
/// <item>Opaque extension fields are retained and hashed for identity but never mapped into authoritative
/// rule execution semantics.</item>
/// </list>
/// </remarks>
public sealed class RuleDslCompiler
{
    private const string DslPlanHashDomain = "GSR-MODS-DSL-PLAN";
    private const int DslPlanHashEncodingVersion = 1;

    private static readonly UTF8Encoding Utf8 = new(
        encoderShouldEmitUTF8Identifier: false,
        throwOnInvalidBytes: false);

    private readonly IRuleCompiler _ruleCompiler;
    private readonly ITriggerPayloadSchemaRegistry _triggerPayloadSchemas;
    private readonly IActionParameterSchemaRegistry _actionParameterSchemas;
    private readonly ModHostCapabilityPolicy _hostCapabilityPolicy;
    private readonly RuleCompileContext _compileContext;
    private readonly string[] _sortedTriggerKinds;
    private readonly string[] _sortedActionKinds;
    private readonly string[] _sortedResolvers;

    public RuleDslCompiler(
        IRuleCompiler ruleCompiler,
        ITriggerPayloadSchemaRegistry triggerPayloadSchemas,
        IActionParameterSchemaRegistry actionParameterSchemas,
        IEnumerable<TriggerKindId> registeredTriggers,
        IEnumerable<ActionKindId> registeredActions,
        IEnumerable<TargetResolverId> registeredResolvers,
        ModHostCapabilityPolicy hostCapabilityPolicy,
        int maximumInstructionBudget,
        int maximumTargetBudget)
    {
        ArgumentNullException.ThrowIfNull(ruleCompiler);
        ArgumentNullException.ThrowIfNull(triggerPayloadSchemas);
        ArgumentNullException.ThrowIfNull(actionParameterSchemas);
        ArgumentNullException.ThrowIfNull(registeredTriggers);
        ArgumentNullException.ThrowIfNull(registeredActions);
        ArgumentNullException.ThrowIfNull(registeredResolvers);
        ArgumentNullException.ThrowIfNull(hostCapabilityPolicy);

        _ruleCompiler = ruleCompiler;
        _triggerPayloadSchemas = triggerPayloadSchemas;
        _actionParameterSchemas = actionParameterSchemas;
        _hostCapabilityPolicy = hostCapabilityPolicy;

        HashSet<TriggerKindId> triggers = new();
        HashSet<ActionKindId> actions = new();
        HashSet<TargetResolverId> resolvers = new();
        HashSet<string> triggerNames = new(StringComparer.Ordinal);
        HashSet<string> actionNames = new(StringComparer.Ordinal);
        HashSet<string> resolverNames = new(StringComparer.Ordinal);
        foreach (TriggerKindId trigger in registeredTriggers)
        {
            triggers.Add(trigger);
            triggerNames.Add(trigger.Value);
        }

        foreach (ActionKindId action in registeredActions)
        {
            actions.Add(action);
            actionNames.Add(action.Value);
        }

        foreach (TargetResolverId resolver in registeredResolvers)
        {
            resolvers.Add(resolver);
            resolverNames.Add(resolver.Value);
        }

        _sortedTriggerKinds = SortedStrings(triggerNames);
        _sortedActionKinds = SortedStrings(actionNames);
        _sortedResolvers = SortedStrings(resolverNames);
        _compileContext = new RuleCompileContext(
            triggers,
            actions,
            resolvers,
            triggerPayloadSchemas,
            actionParameterSchemas,
            maximumInstructionBudget,
            maximumTargetBudget);
    }

    /// <summary>Compiles raw strict UTF-8 DSL JSON for a validated Mod manifest.</summary>
    public RuleDslCompileResult Compile(ReadOnlyMemory<byte> utf8Json, ModManifest manifest)
    {
        RuleDslParseResult parsed = new RuleDslParser().Parse(utf8Json);
        return Compile(parsed, manifest);
    }

    /// <summary>Compiles a previously parsed DSL result for a validated Mod manifest.</summary>
    public RuleDslCompileResult Compile(RuleDslParseResult parseResult, ModManifest manifest)
    {
        if (parseResult is null)
        {
            return Failure(
                null,
                null,
                new[]
                {
                    Diagnostic(
                        DslDiagnosticCodes.InvalidArgument,
                        "DSL parse result is null.",
                        "/parseResult"),
                });
        }

        if (manifest is null)
        {
            List<RuleDiagnostic> manifestDiagnostics = new(parseResult.Diagnostics)
            {
                Diagnostic(DslDiagnosticCodes.InvalidArgument, "Mod manifest is null.", "/manifest"),
            };
            return Failure(null, parseResult.Document?.OpaqueFields, manifestDiagnostics);
        }

        if (!parseResult.IsSuccess || parseResult.Document is null)
        {
            IReadOnlyList<OpaqueDslField> opaque = parseResult.Document is null
                ? Array.AsReadOnly(Array.Empty<OpaqueDslField>())
                : parseResult.Document.OpaqueFields;
            return Failure(null, opaque, parseResult.Diagnostics);
        }

        RuleDslDocument document = parseResult.Document;
        List<RuleDiagnostic> diagnostics = new(parseResult.Diagnostics);
        ValidateTrustAndCapabilities(document, manifest, diagnostics);

        if (!TryMapDefinition(document, out RuleDefinition? definition, out RuleDiagnostic? mappingDiagnostic))
        {
            if (mappingDiagnostic is not null)
            {
                diagnostics.Add(mappingDiagnostic);
            }

            return Failure(null, document.OpaqueFields, diagnostics);
        }

        RuleDefinition mappedDefinition = definition!;
        RuleCompileResult? compileResult = null;
        try
        {
            compileResult = _ruleCompiler.Compile(mappedDefinition, _compileContext);
        }
        catch (Exception)
        {
            diagnostics.Add(Diagnostic(
                DslDiagnosticCodes.CompilerFailed,
                "Rule compiler threw an unexpected exception.",
                "/"));
        }

        if (compileResult is null)
        {
            if (diagnostics.All(static item => item.Code != DslDiagnosticCodes.CompilerFailed))
            {
                diagnostics.Add(Diagnostic(
                    DslDiagnosticCodes.CompilerFailed,
                    "Rule compiler returned a null result.",
                    "/"));
            }
        }
        else
        {
            if (compileResult.Diagnostics is not null)
            {
                for (int index = 0; index < compileResult.Diagnostics.Count; index++)
                {
                    RuleDiagnostic? diagnostic = compileResult.Diagnostics[index];
                    if (diagnostic is not null)
                    {
                        diagnostics.Add(diagnostic);
                    }
                }
            }

            if (compileResult.Plan is null &&
                (compileResult.Diagnostics is null ||
                 compileResult.Diagnostics.All(static item => item is null || !item.IsError)))
            {
                diagnostics.Add(Diagnostic(
                    DslDiagnosticCodes.CompilerReturnedNoPlan,
                    "Rule compiler returned no plan without an error diagnostic.",
                    "/"));
            }
        }

        IReadOnlyList<RuleDiagnostic> normalized = RuleDslDiagnosticOrder.Normalize(diagnostics);
        bool success = compileResult?.Plan is not null &&
            normalized.All(static item => !item.IsError);
        if (!success)
        {
            return new RuleDslCompileResult(
                definition,
                null,
                document.OpaqueFields,
                normalized,
                null);
        }

        CompiledRulePlan plan = compileResult!.Plan!;
        string dslPlanHash = BuildDslPlanHash(document, manifest, mappedDefinition, plan);
        return new RuleDslCompileResult(
            mappedDefinition,
            plan,
            document.OpaqueFields,
            normalized,
            dslPlanHash);
    }

    private void ValidateTrustAndCapabilities(
        RuleDslDocument document,
        ModManifest manifest,
        List<RuleDiagnostic> diagnostics)
    {
        bool manifestTrustSupported = AddTrustDiagnostic(
            manifest.TrustLevel,
            "/manifest/trustLevel",
            diagnostics);
        bool documentTrustSupported = AddTrustDiagnostic(
            document.TrustLevel,
            "/trustLevel",
            diagnostics);
        if (manifestTrustSupported &&
            documentTrustSupported &&
            manifest.TrustLevel != document.TrustLevel)
        {
            diagnostics.Add(Diagnostic(
                DslDiagnosticCodes.TrustLevelMismatch,
                FormattableString.Invariant(
                    $"DSL trust level {document.TrustLevel} does not match manifest trust level {manifest.TrustLevel}."),
                "/trustLevel"));
        }

        HashSet<string> requested = new(StringComparer.Ordinal);
        if (manifest.RequestedCapabilities is not null)
        {
            for (int index = 0; index < manifest.RequestedCapabilities.Count; index++)
            {
                string? capability = manifest.RequestedCapabilities[index];
                if (!string.IsNullOrEmpty(capability))
                {
                    requested.Add(capability);
                }
            }
        }

        for (int index = 0; index < document.RequiredCapabilities.Count; index++)
        {
            string capability = document.RequiredCapabilities[index];
            string pointer = DslJsonPath.Index("/requiredCapabilities", index);
            if (!DslIdentifiers.IsCanonicalCapability(capability))
            {
                diagnostics.Add(Diagnostic(
                    DslDiagnosticCodes.InvalidIdentifier,
                    FormattableString.Invariant(
                        $"DSL required capability '{capability}' is not canonical."),
                    pointer));
                continue;
            }

            if (!requested.Contains(capability))
            {
                diagnostics.Add(Diagnostic(
                    DslDiagnosticCodes.CapabilityNotRequested,
                    FormattableString.Invariant(
                        $"DSL required capability '{capability}' is not declared in the Mod manifest."),
                    pointer));
                continue;
            }

            CapabilityEvaluation evaluation = EvaluateCapability(
                capability,
                manifest.ModId,
                _hostCapabilityPolicy);
            if (evaluation == CapabilityEvaluation.Granted)
            {
                continue;
            }

            string code;
            string message;
            switch (evaluation)
            {
                case CapabilityEvaluation.Unknown:
                    code = DslDiagnosticCodes.UnknownCapability;
                    message = FormattableString.Invariant(
                        $"Required capability '{capability}' is not known to the host.");
                    break;
                case CapabilityEvaluation.UntrustedAuthority:
                    code = DslDiagnosticCodes.UntrustedGrantAuthority;
                    message = FormattableString.Invariant(
                        $"Capability grant for '{capability}' has an untrusted authority; only the host may grant capabilities.");
                    break;
                case CapabilityEvaluation.Conflicting:
                    code = DslDiagnosticCodes.ConflictingCapabilityGrant;
                    message = FormattableString.Invariant(
                        $"Host capability policy contains conflicting decisions for '{capability}'.");
                    break;
                default:
                    code = DslDiagnosticCodes.CapabilityDenied;
                    message = FormattableString.Invariant(
                        $"Required capability '{capability}' is denied or not granted by host policy.");
                    break;
            }

            diagnostics.Add(Diagnostic(code, message, pointer));
        }
    }

    private static bool AddTrustDiagnostic(
        ModTrustLevel trustLevel,
        string pointer,
        List<RuleDiagnostic> diagnostics)
    {
        switch (trustLevel)
        {
            case ModTrustLevel.L0Data:
            case ModTrustLevel.L1Rules:
                return true;
            case ModTrustLevel.L2Sandbox:
                diagnostics.Add(Diagnostic(
                    DslDiagnosticCodes.UnsupportedTrustLevel,
                    "Mod trust level L2Sandbox is not approved; L2 script execution is disabled in this release.",
                    pointer));
                return false;
            case ModTrustLevel.L3TrustedAssembly:
                diagnostics.Add(Diagnostic(
                    DslDiagnosticCodes.TrustedAssemblyNotApproved,
                    "Mod trust level L3TrustedAssembly is not approved; trusted in-process assemblies are rejected by default.",
                    pointer));
                return false;
            default:
                diagnostics.Add(Diagnostic(
                    DslDiagnosticCodes.InvalidTrustLevel,
                    FormattableString.Invariant(
                        $"Mod trust level value {(byte)trustLevel} is not defined."),
                    pointer));
                return false;
        }
    }

    private static CapabilityEvaluation EvaluateCapability(
        string capability,
        string modId,
        ModHostCapabilityPolicy policy)
    {
        bool inKnown = false;
        if (policy.KnownCapabilities is not null)
        {
            for (int index = 0; index < policy.KnownCapabilities.Count; index++)
            {
                if (string.Equals(policy.KnownCapabilities[index], capability, StringComparison.Ordinal))
                {
                    inKnown = true;
                    break;
                }
            }
        }

        bool hasAnyGrant = false;
        bool hasUntrustedGrant = false;
        bool seenGrantedTrue = false;
        bool seenGrantedFalse = false;
        if (policy.Grants is not null)
        {
            for (int index = 0; index < policy.Grants.Count; index++)
            {
                CapabilityGrant? grant = policy.Grants[index];
                if (grant is null ||
                    !string.Equals(grant.CapabilityId, capability, StringComparison.Ordinal))
                {
                    continue;
                }

                hasAnyGrant = true;
                bool authorityMatchesHost = string.Equals(
                    grant.GrantedBy,
                    policy.HostAuthorityId,
                    StringComparison.Ordinal);
                bool authorityMatchesMod = string.Equals(grant.GrantedBy, modId, StringComparison.Ordinal);
                if (!authorityMatchesHost || authorityMatchesMod)
                {
                    hasUntrustedGrant = true;
                    continue;
                }

                if (grant.Granted)
                {
                    seenGrantedTrue = true;
                }
                else
                {
                    seenGrantedFalse = true;
                }
            }
        }

        bool known = inKnown || hasAnyGrant;
        if (!known)
        {
            return CapabilityEvaluation.Unknown;
        }

        if (hasUntrustedGrant)
        {
            return CapabilityEvaluation.UntrustedAuthority;
        }

        if (seenGrantedTrue && seenGrantedFalse)
        {
            return CapabilityEvaluation.Conflicting;
        }

        return seenGrantedTrue ? CapabilityEvaluation.Granted : CapabilityEvaluation.Denied;
    }

    private static bool TryMapDefinition(
        RuleDslDocument document,
        out RuleDefinition? definition,
        out RuleDiagnostic? diagnostic)
    {
        definition = null;
        diagnostic = null;

        Result<DefinitionId> idResult = DefinitionId.Create(document.Namespace, document.Id);
        if (!idResult.IsSuccess)
        {
            diagnostic = Diagnostic(
                DslDiagnosticCodes.DefinitionMappingFailed,
                idResult.Error.Message,
                "/id");
            return false;
        }

        DefinitionRef definitionRef = new(idResult.Value, document.Version, document.ContentHash);
        TriggerPlan[] triggers = new TriggerPlan[document.Triggers.Count];
        for (int index = 0; index < document.Triggers.Count; index++)
        {
            RuleDslTrigger trigger = document.Triggers[index];
            triggers[index] = new TriggerPlan(
                trigger.Kind,
                trigger.Schema,
                trigger.SchemaVersion,
                trigger.Parameters);
        }

        RuleDslTargets targetsDto = document.Targets;
        TargetQueryPlan targets = new(
            targetsDto.Resolver,
            targetsDto.Schema,
            targetsDto.SchemaVersion,
            targetsDto.Parameters,
            targetsDto.MaxTargets,
            targetsDto.BindingMode);

        ActionNode[] actions = new ActionNode[document.Actions.Count];
        for (int index = 0; index < document.Actions.Count; index++)
        {
            RuleDslAction action = document.Actions[index];
            ActionParameterBinding[] inputs = new ActionParameterBinding[action.Inputs.Count];
            for (int inputIndex = 0; inputIndex < action.Inputs.Count; inputIndex++)
            {
                RuleDslActionInput input = action.Inputs[inputIndex];
                inputs[inputIndex] = new ActionParameterBinding(
                    input.NamespacedParameterId,
                    MapBinding(input.Value));
            }

            actions[index] = new ActionNode(
                action.Kind,
                action.Schema,
                action.SchemaVersion,
                action.Parameters,
                Array.AsReadOnly(inputs));
        }

        ConditionNode condition = MapCondition(document.Condition);
        RuleLifecyclePolicy lifecycle = new(
            document.Lifecycle.Mode,
            document.Lifecycle.RefreshPolicy,
            document.Lifecycle.MaximumActivations,
            document.Lifecycle.Duration);
        RuleExecutionBudget budget = new(
            document.Budget.MaxInstructions,
            document.Budget.MaxTargets,
            document.Budget.MaxCommands,
            document.Budget.MaxEvents,
            document.Budget.MaxCausalDepth,
            document.Budget.MaxActivationsPerWindow);

        definition = new RuleDefinition(
            definitionRef,
            document.ScopePolicy,
            Array.AsReadOnly(triggers),
            condition,
            targets,
            Array.AsReadOnly(actions),
            document.TargetBinding,
            document.RemovalPolicy,
            lifecycle,
            document.ConflictPolicy,
            document.Priority,
            document.ConflictGroup,
            budget);
        return true;
    }

    private static ConditionNode MapCondition(RuleDslCondition condition)
    {
        switch (condition)
        {
            case RuleDslBooleanConstant boolean:
                return new BooleanConstantNode(boolean.Value);
            case RuleDslInt64Constant int64:
                return new Int64ConstantNode(int64.Value);
            case RuleDslFixed64Constant fixed64:
                return new Fixed64ConstantNode(new Fixed64(fixed64.Raw));
            case RuleDslStringIdConstant stringId:
                return new StringIdConstantNode(stringId.Value);
            case RuleDslObjectRefConstant objectRef:
                return new ObjectRefConstantNode(objectRef.Value);
            case RuleDslEnumIdConstant enumId:
                return new EnumIdConstantNode(enumId.EnumNamespace, enumId.Value);
            case RuleDslLogical logical:
                {
                    ConditionNode[] children = new ConditionNode[logical.Children.Count];
                    for (int index = 0; index < logical.Children.Count; index++)
                    {
                        children[index] = MapCondition(logical.Children[index]);
                    }

                    return new LogicalNode(logical.Op, Array.AsReadOnly(children));
                }

            case RuleDslCompare compare:
                return new CompareNode(
                    MapCondition(compare.Left),
                    compare.Operator,
                    MapCondition(compare.Right));
            case RuleDslAttributeRead attributeRead:
                return new AttributeReadNode(attributeRead.Binding, attributeRead.AttributeId);
            case RuleDslTagCheck tagCheck:
                return new TagCheckNode(tagCheck.Binding, tagCheck.TagId);
            case RuleDslFieldRead fieldRead:
                return new FieldReadNode(fieldRead.Binding, fieldRead.FieldId);
            case RuleDslRelationCount relationCount:
                return new RelationCountNode(relationCount.Binding, relationCount.RelationTypeId);
            case RuleDslTriggerFieldRead triggerField:
                return new TriggerPayloadFieldNode(
                    triggerField.PayloadSchema,
                    triggerField.PayloadSchemaVersion,
                    triggerField.NamespacedFieldId,
                    triggerField.ExpectedType);
            default:
                throw new InvalidOperationException("Unsupported restricted condition DTO node.");
        }
    }

    private static ActionValueBinding MapBinding(RuleDslActionValueBinding binding)
    {
        switch (binding)
        {
            case RuleDslLiteralBinding literal:
                return new LiteralActionValueBinding(literal.Value);
            case RuleDslTriggerFieldBinding triggerField:
                return new TriggerFieldActionValueBinding(
                    triggerField.PayloadSchema,
                    triggerField.PayloadSchemaVersion,
                    triggerField.NamespacedFieldId,
                    triggerField.ExpectedType);
            case RuleDslTargetObjectBinding:
                return new TargetObjectActionValueBinding();
            case RuleDslScopeAnchorBinding:
                return new ScopeAnchorActionValueBinding();
            case RuleDslTriggerSubjectBinding:
                return new TriggerSubjectActionValueBinding();
            default:
                throw new InvalidOperationException("Unsupported restricted action binding DTO.");
        }
    }

    private string BuildDslPlanHash(
        RuleDslDocument document,
        ModManifest manifest,
        RuleDefinition definition,
        CompiledRulePlan plan)
    {
        List<byte> buffer = new();
        WriteString(buffer, DslPlanHashDomain);
        WriteInt32(buffer, DslPlanHashEncodingVersion);
        WriteBytes(buffer, document.CanonicalJson.Span);
        WriteString(buffer, plan.PlanHash);
        WriteString(buffer, manifest.ModId);
        WriteInt32(buffer, (byte)document.TrustLevel);

        string[] requiredCapabilities = document.RequiredCapabilities
            .Distinct(StringComparer.Ordinal)
            .OrderBy(static capability => capability, StringComparer.Ordinal)
            .ToArray();
        WriteStrings(buffer, requiredCapabilities);

        SortedSet<string> grantedCapabilities = new(StringComparer.Ordinal);
        if (manifest.RequestedCapabilities is not null)
        {
            for (int index = 0; index < manifest.RequestedCapabilities.Count; index++)
            {
                string? capability = manifest.RequestedCapabilities[index];
                if (string.IsNullOrEmpty(capability) || !DslIdentifiers.IsCanonicalCapability(capability))
                {
                    continue;
                }

                if (EvaluateCapability(capability, manifest.ModId, _hostCapabilityPolicy) ==
                    CapabilityEvaluation.Granted)
                {
                    grantedCapabilities.Add(capability);
                }
            }
        }

        WriteStrings(buffer, grantedCapabilities.ToArray());

        WriteInt32(buffer, definition.Triggers.Count);
        for (int index = 0; index < definition.Triggers.Count; index++)
        {
            TriggerPlan trigger = definition.Triggers[index];
            WriteString(buffer, trigger.Kind.Value);
            WriteString(buffer, trigger.Schema.Value);
            WriteInt32(buffer, trigger.SchemaVersion);
            Result<TriggerPayloadSchemaDefinition> schemaResult =
                _triggerPayloadSchemas.Get(trigger.Schema, trigger.SchemaVersion);
            if (schemaResult.IsSuccess && schemaResult.Value is not null)
            {
                buffer.Add(1);
                WriteTriggerSchema(buffer, schemaResult.Value);
            }
            else
            {
                buffer.Add(0);
            }
        }

        WriteInt32(buffer, definition.Actions.Count);
        for (int index = 0; index < definition.Actions.Count; index++)
        {
            ActionNode action = definition.Actions[index];
            WriteString(buffer, action.Kind.Value);
            WriteString(buffer, action.Schema.Value);
            WriteInt32(buffer, action.SchemaVersion);
            Result<ActionParameterSchemaDefinition> schemaResult =
                _actionParameterSchemas.Get(action.Kind, action.Schema, action.SchemaVersion);
            if (schemaResult.IsSuccess && schemaResult.Value is not null)
            {
                buffer.Add(1);
                WriteActionSchema(buffer, schemaResult.Value);
            }
            else
            {
                buffer.Add(0);
            }
        }

        WriteStrings(buffer, _sortedTriggerKinds);
        WriteStrings(buffer, _sortedActionKinds);
        WriteStrings(buffer, _sortedResolvers);

        byte[] digest = SHA256.HashData(buffer.ToArray());
        return "sha256:" + Convert.ToHexString(digest).ToLowerInvariant();
    }

    private static void WriteTriggerSchema(
        List<byte> buffer,
        TriggerPayloadSchemaDefinition schema)
    {
        WriteString(buffer, schema.Schema.Value);
        WriteInt32(buffer, schema.SchemaVersion);
        List<TriggerPayloadFieldDefinition> fields = new();
        if (schema.Fields is not null)
        {
            for (int index = 0; index < schema.Fields.Count; index++)
            {
                TriggerPayloadFieldDefinition? field = schema.Fields[index];
                if (field is not null)
                {
                    fields.Add(field);
                }
            }
        }

        fields.Sort(static (left, right) =>
        {
            int idComparison = string.CompareOrdinal(left.NamespacedFieldId, right.NamespacedFieldId);
            if (idComparison != 0)
            {
                return idComparison;
            }

            int typeComparison = ((byte)left.ValueType).CompareTo((byte)right.ValueType);
            return typeComparison != 0
                ? typeComparison
                : left.IsRuleQueryable.CompareTo(right.IsRuleQueryable);
        });
        WriteInt32(buffer, fields.Count);
        for (int index = 0; index < fields.Count; index++)
        {
            TriggerPayloadFieldDefinition field = fields[index];
            WriteString(buffer, field.NamespacedFieldId);
            WriteInt32(buffer, (byte)field.ValueType);
            WriteInt32(buffer, field.IsRuleQueryable ? 1 : 0);
        }
    }

    private static void WriteActionSchema(
        List<byte> buffer,
        ActionParameterSchemaDefinition schema)
    {
        WriteString(buffer, schema.Kind.Value);
        WriteString(buffer, schema.Schema.Value);
        WriteInt32(buffer, schema.SchemaVersion);
        List<ActionParameterDefinition> parameters = new();
        if (schema.Parameters is not null)
        {
            for (int index = 0; index < schema.Parameters.Count; index++)
            {
                ActionParameterDefinition? parameter = schema.Parameters[index];
                if (parameter is not null)
                {
                    parameters.Add(parameter);
                }
            }
        }

        parameters.Sort(static (left, right) =>
        {
            int idComparison = string.CompareOrdinal(
                left.NamespacedParameterId,
                right.NamespacedParameterId);
            if (idComparison != 0)
            {
                return idComparison;
            }

            int typeComparison = ((byte)left.ValueType).CompareTo((byte)right.ValueType);
            return typeComparison != 0
                ? typeComparison
                : left.IsRequired.CompareTo(right.IsRequired);
        });
        WriteInt32(buffer, parameters.Count);
        for (int index = 0; index < parameters.Count; index++)
        {
            ActionParameterDefinition parameter = parameters[index];
            WriteString(buffer, parameter.NamespacedParameterId);
            WriteInt32(buffer, (byte)parameter.ValueType);
            WriteInt32(buffer, parameter.IsRequired ? 1 : 0);
        }
    }

    private static void WriteString(List<byte> buffer, string value)
    {
        byte[] bytes = Utf8.GetBytes(value);
        WriteInt32(buffer, bytes.Length);
        for (int index = 0; index < bytes.Length; index++)
        {
            buffer.Add(bytes[index]);
        }
    }

    private static void WriteBytes(List<byte> buffer, ReadOnlySpan<byte> bytes)
    {
        WriteInt32(buffer, bytes.Length);
        for (int index = 0; index < bytes.Length; index++)
        {
            buffer.Add(bytes[index]);
        }
    }

    private static void WriteStrings(List<byte> buffer, string[] values)
    {
        WriteInt32(buffer, values.Length);
        for (int index = 0; index < values.Length; index++)
        {
            WriteString(buffer, values[index]);
        }
    }

    private static void WriteInt32(List<byte> buffer, int value)
    {
        Span<byte> bytes = stackalloc byte[sizeof(int)];
        BinaryPrimitives.WriteInt32LittleEndian(bytes, value);
        for (int index = 0; index < bytes.Length; index++)
        {
            buffer.Add(bytes[index]);
        }
    }

    private static string[] SortedStrings(HashSet<string> values)
    {
        string[] result = values.ToArray();
        Array.Sort(result, StringComparer.Ordinal);
        return result;
    }

    private static RuleDiagnostic Diagnostic(string code, string message, string pointer)
        => new(code, message, pointer, true);

    private static RuleDslCompileResult Failure(
        RuleDefinition? definition,
        IReadOnlyList<OpaqueDslField>? opaqueFields,
        IReadOnlyList<RuleDiagnostic> diagnostics)
        => new(definition, null, opaqueFields, diagnostics, null);

    private enum CapabilityEvaluation
    {
        Granted,
        Unknown,
        UntrustedAuthority,
        Conflicting,
        Denied,
    }
}
