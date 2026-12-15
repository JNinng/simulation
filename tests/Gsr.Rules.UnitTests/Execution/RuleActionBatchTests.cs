using Gsr.Abstractions.Commands;
using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Lifecycle;
using Gsr.Abstractions.Messages;
using Gsr.Abstractions.Numerics;
using Gsr.Abstractions.Results;
using Gsr.Abstractions.Serialization;
using Gsr.Events.Contracts;
using Gsr.Rules.Abstractions;
using Gsr.Rules.Runtime.Execution;
using Gsr.Rules.Runtime.Instances;
using Gsr.Runtime.Commands;
using Gsr.Scheduling.Contracts;
using Xunit;

namespace Gsr.Rules.UnitTests.Execution;

public sealed class RuleActionBatchTests
{
    private static TestCommand Command(ulong seed, SchemaId? schema = null, int version = 1)
    {
        return new TestCommand(
            new CommandId(ExecutionTestData.Stable(seed)),
            schema ?? new SchemaId(ExecutionTestData.CommandSchemaIdValue),
            version,
            ExecutionTestData.Stable(10),
            0,
            ExecutionTestData.Ref(5),
            ExecutionTestData.Ref(5),
            Fixed64.FromInt64(1),
            null,
            null,
            ExecutionTestData.DefaultCausality,
            new EventId(ExecutionTestData.Stable(30)));
    }

    private static RuleActionBatch CreateBatch(
        CompiledRulePlan? plan = null,
        RuleInstanceRecord? instance = null,
        RuleEvaluationContext? context = null,
        IReadOnlyList<ICommand>? commands = null,
        IReadOnlyList<OwnedResourceIntent>? resourceIntents = null,
        IReadOnlyList<RuleActionCommandSource>? sources = null,
        ushort causalDepth = 0,
        int reservedCommandBudget = 8,
        string? definitionHash = null,
        long? expectedInstanceVersion = null,
        CausalityId? causality = null,
        long? batchIdSeed = 50)
    {
        CompiledRulePlan effectivePlan = plan ?? ExecutionTestData.Plan(ExecutionTestData.Definition());
        RuleInstanceRecord effectiveInstance =
            instance ?? ExecutionTestData.Instance(definition: effectivePlan.Definition.Definition);
        RuleEvaluationContext effectiveContext = context ?? ExecutionTestData.Context(new ExecutionQueryContext());
        IReadOnlyList<ICommand> effectiveCommands = commands ?? new ICommand[] { Command(1) };
        return new RuleActionBatch(
            ExecutionTestData.Stable((ulong)(batchIdSeed ?? 50)),
            effectiveInstance.InstanceId,
            definitionHash ?? effectivePlan.PlanHash,
            expectedInstanceVersion ?? RuleActionBatch.ComputeInstanceVersion(effectiveInstance),
            causality ?? effectiveContext.Causality,
            new EventId(ExecutionTestData.Stable(30)),
            causalDepth,
            "rule-batch:test:0",
            reservedCommandBudget,
            effectiveCommands,
            resourceIntents ?? Array.Empty<OwnedResourceIntent>())
        {
            CommandSources = sources ?? Array.Empty<RuleActionCommandSource>(),
            Budget = RuleActionBatchBudget.Empty,
            BatchOrdinal = 0,
            BatchHash = string.Empty,
        };
    }

    private static void AssertValidationFailure(
        RuleActionBatchValidationResult result,
        ErrorCode expectedErrorCode,
        string expectedDiagnosticCode)
    {
        Assert.False(result.IsValid);
        Assert.Equal(expectedErrorCode, result.ErrorCode);
        Assert.Contains(
            result.Diagnostics,
            diagnostic => diagnostic.IsError && diagnostic.Code == expectedDiagnosticCode);
    }

    [Fact]
    public void ComputeInstanceVersion_SameRecord_ReturnsDeterministicToken()
    {
        RuleInstanceRecord instance = ExecutionTestData.Instance();

        long first = RuleActionBatch.ComputeInstanceVersion(instance);
        long second = RuleActionBatch.ComputeInstanceVersion(instance);

        Assert.Equal(first, second);
    }

    [Fact]
    public void ComputeInstanceVersion_ChangedRecordField_ChangesToken()
    {
        RuleInstanceRecord instance = ExecutionTestData.Instance();

        long original = RuleActionBatch.ComputeInstanceVersion(instance);
        long changed = RuleActionBatch.ComputeInstanceVersion(instance with { LastEvaluatedTick = 9 });

        Assert.NotEqual(original, changed);
    }

    [Fact]
    public void ComputeInstanceVersion_NullInstance_ReturnsZero()
    {
        Assert.Equal(0, RuleActionBatch.ComputeInstanceVersion(null));
    }

    [Fact]
    public void ComputeBatchHash_SameBatch_ReturnsDeterministicHash()
    {
        RuleActionBatch batch = CreateBatch();

        string first = RuleActionBatch.ComputeBatchHash(batch);
        string second = RuleActionBatch.ComputeBatchHash(batch);

        Assert.Equal(first, second);
        Assert.StartsWith("sha256:", first, StringComparison.Ordinal);
    }

    [Fact]
    public void ComputeBatchHash_ChangedCommand_ChangesHash()
    {
        RuleActionBatch original = CreateBatch(commands: new ICommand[] { Command(1) });
        RuleActionBatch changed = CreateBatch(commands: new ICommand[] { Command(2) });

        Assert.NotEqual(
            RuleActionBatch.ComputeBatchHash(original),
            RuleActionBatch.ComputeBatchHash(changed));
    }

    [Fact]
    public void Validate_ValidBatch_ReturnsValid()
    {
        CompiledRulePlan plan = ExecutionTestData.Plan(ExecutionTestData.Definition());
        RuleEvaluationContext context = ExecutionTestData.Context(new ExecutionQueryContext());
        RuleActionBatch batch = CreateBatch(plan: plan, context: context);

        RuleActionBatchValidationResult result = RuleActionBatchValidator.Validate(
            batch,
            ExecutionTestData.Instance(definition: plan.Definition.Definition),
            plan,
            context,
            10);

        Assert.True(result.IsValid);
        Assert.Equal(ErrorCode.None, result.ErrorCode);
        Assert.Empty(result.Diagnostics);
    }

    [Fact]
    public void Validate_NullBatch_ReturnsInvalidArgument()
    {
        CompiledRulePlan plan = ExecutionTestData.Plan(ExecutionTestData.Definition());
        RuleEvaluationContext context = ExecutionTestData.Context(new ExecutionQueryContext());

        RuleActionBatchValidationResult result = RuleActionBatchValidator.Validate(
            null,
            ExecutionTestData.Instance(definition: plan.Definition.Definition),
            plan,
            context,
            10);

        AssertValidationFailure(result, ErrorCode.InvalidArgument, RuleExecutionDiagnosticCodes.BatchNull);
    }

    [Fact]
    public void Validate_NullInstance_ReturnsInvalidArgument()
    {
        CompiledRulePlan plan = ExecutionTestData.Plan(ExecutionTestData.Definition());
        RuleEvaluationContext context = ExecutionTestData.Context(new ExecutionQueryContext());
        RuleActionBatch batch = CreateBatch(plan: plan, context: context);

        RuleActionBatchValidationResult result =
            RuleActionBatchValidator.Validate(batch, null, plan, context, 10);

        AssertValidationFailure(
            result,
            ErrorCode.InvalidArgument,
            RuleExecutionDiagnosticCodes.BatchInstanceNull);
    }

    [Fact]
    public void Validate_NullPlan_ReturnsInvalidArgument()
    {
        RuleEvaluationContext context = ExecutionTestData.Context(new ExecutionQueryContext());
        RuleActionBatch batch = CreateBatch(context: context);

        RuleActionBatchValidationResult result =
            RuleActionBatchValidator.Validate(batch, ExecutionTestData.Instance(), null, context, 10);

        AssertValidationFailure(
            result,
            ErrorCode.InvalidArgument,
            RuleExecutionDiagnosticCodes.BatchPlanNull);
    }

    [Fact]
    public void Validate_DefinitionHashMismatch_ReturnsValidationFailed()
    {
        CompiledRulePlan plan = ExecutionTestData.Plan(ExecutionTestData.Definition());
        RuleEvaluationContext context = ExecutionTestData.Context(new ExecutionQueryContext());
        RuleActionBatch batch = CreateBatch(plan: plan, context: context, definitionHash: "sha256:other");

        RuleActionBatchValidationResult result = RuleActionBatchValidator.Validate(
            batch,
            ExecutionTestData.Instance(definition: plan.Definition.Definition),
            plan,
            context,
            10);

        AssertValidationFailure(
            result,
            ErrorCode.ValidationFailed,
            RuleExecutionDiagnosticCodes.BatchDefinitionHashMismatch);
    }

    [Fact]
    public void Validate_InstanceVersionMismatch_ReturnsConcurrencyConflict()
    {
        CompiledRulePlan plan = ExecutionTestData.Plan(ExecutionTestData.Definition());
        RuleInstanceRecord instance = ExecutionTestData.Instance(definition: plan.Definition.Definition);
        RuleEvaluationContext context = ExecutionTestData.Context(new ExecutionQueryContext());
        RuleActionBatch batch = CreateBatch(
            plan: plan,
            instance: instance,
            context: context,
            expectedInstanceVersion: RuleActionBatch.ComputeInstanceVersion(instance) + 1);

        RuleActionBatchValidationResult result =
            RuleActionBatchValidator.Validate(batch, instance, plan, context, 10);

        AssertValidationFailure(
            result,
            ErrorCode.ConcurrencyConflict,
            RuleExecutionDiagnosticCodes.BatchInstanceVersionMismatch);
    }

    [Fact]
    public void Validate_CausalityMismatch_ReturnsValidationFailed()
    {
        CompiledRulePlan plan = ExecutionTestData.Plan(ExecutionTestData.Definition());
        RuleInstanceRecord instance = ExecutionTestData.Instance(definition: plan.Definition.Definition);
        RuleEvaluationContext context = ExecutionTestData.Context(new ExecutionQueryContext());
        RuleActionBatch batch = CreateBatch(
            plan: plan,
            instance: instance,
            context: context,
            causality: new CausalityId(ExecutionTestData.Stable(99)));

        RuleActionBatchValidationResult result =
            RuleActionBatchValidator.Validate(batch, instance, plan, context, 10);

        AssertValidationFailure(
            result,
            ErrorCode.ValidationFailed,
            RuleExecutionDiagnosticCodes.BatchCausalityMismatch);
    }

    [Fact]
    public void Validate_CausalDepthExceeded_ReturnsBudgetExceeded()
    {
        CompiledRulePlan plan = ExecutionTestData.Plan(ExecutionTestData.Definition());
        RuleInstanceRecord instance = ExecutionTestData.Instance(definition: plan.Definition.Definition);
        RuleEvaluationContext context = ExecutionTestData.Context(new ExecutionQueryContext());
        RuleActionBatch batch = CreateBatch(
            plan: plan,
            instance: instance,
            context: context,
            causalDepth: 5);

        RuleActionBatchValidationResult result =
            RuleActionBatchValidator.Validate(batch, instance, plan, context, 10);

        AssertValidationFailure(
            result,
            ErrorCode.BudgetExceeded,
            RuleExecutionDiagnosticCodes.BatchCausalDepthExceeded);
    }

    [Fact]
    public void Validate_CommandsExceedReservedBudget_ReturnsBudgetExceeded()
    {
        CompiledRulePlan plan = ExecutionTestData.Plan(ExecutionTestData.Definition());
        RuleInstanceRecord instance = ExecutionTestData.Instance(definition: plan.Definition.Definition);
        RuleEvaluationContext context = ExecutionTestData.Context(new ExecutionQueryContext());
        RuleActionBatch batch = CreateBatch(
            plan: plan,
            instance: instance,
            context: context,
            commands: new ICommand[] { Command(1), Command(2) },
            reservedCommandBudget: 1);

        RuleActionBatchValidationResult result =
            RuleActionBatchValidator.Validate(batch, instance, plan, context, 10);

        AssertValidationFailure(
            result,
            ErrorCode.BudgetExceeded,
            RuleExecutionDiagnosticCodes.BatchCommandBudgetExceeded);
    }

    [Fact]
    public void Validate_CommandsExceedRuleMaxCommands_ReturnsBudgetExceeded()
    {
        RuleDefinition definition = ExecutionTestData.Definition(
            budget: ExecutionTestData.Budget(maxCommands: 1));
        CompiledRulePlan plan = ExecutionTestData.Plan(definition);
        RuleInstanceRecord instance = ExecutionTestData.Instance(definition: definition.Definition);
        RuleEvaluationContext context = ExecutionTestData.Context(new ExecutionQueryContext());
        RuleActionBatch batch = CreateBatch(
            plan: plan,
            instance: instance,
            context: context,
            commands: new ICommand[] { Command(1), Command(2) },
            reservedCommandBudget: 8);

        RuleActionBatchValidationResult result =
            RuleActionBatchValidator.Validate(batch, instance, plan, context, 10);

        AssertValidationFailure(
            result,
            ErrorCode.BudgetExceeded,
            RuleExecutionDiagnosticCodes.BatchCommandBudgetExceeded);
    }

    [Fact]
    public void Validate_CommandsExceedRuleMaxEvents_ReturnsBudgetExceeded()
    {
        RuleDefinition definition = ExecutionTestData.Definition(
            budget: ExecutionTestData.Budget(maxEvents: 1));
        CompiledRulePlan plan = ExecutionTestData.Plan(definition);
        RuleInstanceRecord instance = ExecutionTestData.Instance(definition: definition.Definition);
        RuleEvaluationContext context = ExecutionTestData.Context(new ExecutionQueryContext());
        RuleActionBatch batch = CreateBatch(
            plan: plan,
            instance: instance,
            context: context,
            commands: new ICommand[] { Command(1), Command(2) },
            reservedCommandBudget: 8);

        RuleActionBatchValidationResult result =
            RuleActionBatchValidator.Validate(batch, instance, plan, context, 10);

        AssertValidationFailure(
            result,
            ErrorCode.BudgetExceeded,
            RuleExecutionDiagnosticCodes.BatchEventBudgetExceeded);
    }

    [Fact]
    public void Validate_InvalidCommandMetadata_ReturnsValidationFailed()
    {
        CompiledRulePlan plan = ExecutionTestData.Plan(ExecutionTestData.Definition());
        RuleInstanceRecord instance = ExecutionTestData.Instance(definition: plan.Definition.Definition);
        RuleEvaluationContext context = ExecutionTestData.Context(new ExecutionQueryContext());
        TestCommand invalid = Command(1) with { Id = new CommandId(default) };
        RuleActionBatch batch = CreateBatch(
            plan: plan,
            instance: instance,
            context: context,
            commands: new ICommand[] { invalid });

        RuleActionBatchValidationResult result =
            RuleActionBatchValidator.Validate(batch, instance, plan, context, 10);

        AssertValidationFailure(
            result,
            ErrorCode.ValidationFailed,
            RuleExecutionDiagnosticCodes.BatchCommandsInvalid);
    }

    [Fact]
    public void Validate_DuplicateCommandIds_ReturnsValidationFailed()
    {
        CompiledRulePlan plan = ExecutionTestData.Plan(ExecutionTestData.Definition());
        RuleInstanceRecord instance = ExecutionTestData.Instance(definition: plan.Definition.Definition);
        RuleEvaluationContext context = ExecutionTestData.Context(new ExecutionQueryContext());
        TestCommand command = Command(1);
        RuleActionBatch batch = CreateBatch(
            plan: plan,
            instance: instance,
            context: context,
            commands: new ICommand[] { command, command });

        RuleActionBatchValidationResult result =
            RuleActionBatchValidator.Validate(batch, instance, plan, context, 10);

        AssertValidationFailure(
            result,
            ErrorCode.ValidationFailed,
            RuleExecutionDiagnosticCodes.BatchCommandsInvalid);
    }

    [Fact]
    public void Validate_CommandSourceCountMismatch_ReturnsValidationFailed()
    {
        CompiledRulePlan plan = ExecutionTestData.Plan(ExecutionTestData.Definition());
        RuleInstanceRecord instance = ExecutionTestData.Instance(definition: plan.Definition.Definition);
        RuleEvaluationContext context = ExecutionTestData.Context(new ExecutionQueryContext());
        RuleActionBatch batch = CreateBatch(
            plan: plan,
            instance: instance,
            context: context,
            commands: new ICommand[] { Command(1) },
            sources: new[]
            {
                new RuleActionCommandSource(0, 0, new ActionKindId(ExecutionTestData.ActionKindIdValue),
                    ExecutionTestData.Ref(5)),
                new RuleActionCommandSource(1, 0, new ActionKindId(ExecutionTestData.ActionKindIdValue),
                    ExecutionTestData.Ref(5)),
            });

        RuleActionBatchValidationResult result =
            RuleActionBatchValidator.Validate(batch, instance, plan, context, 10);

        AssertValidationFailure(
            result,
            ErrorCode.ValidationFailed,
            RuleExecutionDiagnosticCodes.BatchCommandSourcesInvalid);
    }

    [Fact]
    public void Validate_ResourceIntentWrongOwner_ReturnsValidationFailed()
    {
        CompiledRulePlan plan = ExecutionTestData.Plan(ExecutionTestData.Definition());
        RuleInstanceRecord instance = ExecutionTestData.Instance(definition: plan.Definition.Definition);
        RuleEvaluationContext context = ExecutionTestData.Context(new ExecutionQueryContext());
        OwnedResourceKey wrongOwner = new(
            ExecutionTestData.Stable(99),
            "gsr.time.timer",
            ExecutionTestData.Stable(200));
        RuleActionBatch batch = CreateBatch(
            plan: plan,
            instance: instance,
            context: context,
            resourceIntents: new[]
            {
                new OwnedResourceIntent(OwnedResourceOperation.Add, wrongOwner),
            });

        RuleActionBatchValidationResult result =
            RuleActionBatchValidator.Validate(batch, instance, plan, context, 10);

        AssertValidationFailure(
            result,
            ErrorCode.ValidationFailed,
            RuleExecutionDiagnosticCodes.BatchResourceIntentsInvalid);
    }

    [Fact]
    public void Validate_NegativeTick_ReturnsValidationFailed()
    {
        CompiledRulePlan plan = ExecutionTestData.Plan(ExecutionTestData.Definition());
        RuleInstanceRecord instance = ExecutionTestData.Instance(definition: plan.Definition.Definition);
        RuleEvaluationContext context = ExecutionTestData.Context(new ExecutionQueryContext());
        RuleActionBatch batch = CreateBatch(plan: plan, instance: instance, context: context);

        RuleActionBatchValidationResult result =
            RuleActionBatchValidator.Validate(batch, instance, plan, context, -1);

        AssertValidationFailure(
            result,
            ErrorCode.ValidationFailed,
            RuleExecutionDiagnosticCodes.BatchTickInvalid);
    }

    [Fact]
    public void Commit_AllCommandsAccepted_ReturnsCommittedResultsInOrderAndEventCount()
    {
        TestCommand first = Command(1);
        TestCommand second = Command(2);
        EventEnvelope firstEvent = Event(20);
        StubCommandHandler handler = new((command, _) =>
            command.Id == first.Id
                ? Accepted(command, 1, new[] { firstEvent })
                : Accepted(command, 2));
        CommitCoordinator coordinator = CreateCoordinator(
            handler,
            Envelope(first, 10),
            Envelope(second, 10));
        RuleActionBatchCommitter committer = new(coordinator);
        OwnedResourceKey resource = new(
            ExecutionTestData.Stable(10),
            "gsr.time.timer",
            ExecutionTestData.Stable(200));
        RuleActionBatch batch = CreateBatch(
            commands: new ICommand[] { first, second },
            resourceIntents: new[]
            {
                new OwnedResourceIntent(OwnedResourceOperation.Add, resource),
            });

        RuleActionBatchResult result = committer.Commit(batch, 10);

        Assert.True(result.Committed);
        Assert.Equal(ErrorCode.None, result.ErrorCode);
        Assert.Null(result.Reason);
        Assert.Equal(2, result.CommandResults.Count);
        Assert.Equal(first.Id, result.CommandResults[0].CommandId);
        Assert.Equal(second.Id, result.CommandResults[1].CommandId);
        Assert.Equal(1, result.EventCount);
        Assert.Equal(new[] { resource }, result.CommittedOwnedResources.ToArray());
        Assert.Equal(2, handler.CallCount);
    }

    [Fact]
    public void Commit_EmptyCommands_ReturnsCommitted()
    {
        StubCommandHandler handler = new((_, _) => Accepted(Command(1), 1));
        CommitCoordinator coordinator = CreateCoordinator(handler);
        RuleActionBatchCommitter committer = new(coordinator);
        RuleActionBatch batch = CreateBatch(
            commands: Array.Empty<ICommand>(),
            reservedCommandBudget: 0);

        RuleActionBatchResult result = committer.Commit(batch, 10);

        Assert.True(result.Committed);
        Assert.Equal(ErrorCode.None, result.ErrorCode);
        Assert.Empty(result.CommandResults);
        Assert.Equal(0, result.EventCount);
    }

    [Fact]
    public void Commit_OneCommandRejectedByHandler_ReturnsNotCommittedWithCollectedResults()
    {
        TestCommand first = Command(1);
        TestCommand second = Command(2);
        StubCommandHandler handler = new((command, _) =>
            command.Id == first.Id
                ? Accepted(command, 1)
                : new CommandResult(
                    command.Id,
                    false,
                    ErrorCode.DomainRejected,
                    "business reject",
                    null,
                    Array.Empty<EventEnvelope>()));
        CommitCoordinator coordinator = CreateCoordinator(
            handler,
            Envelope(first, 10),
            Envelope(second, 10));
        RuleActionBatchCommitter committer = new(coordinator);
        RuleActionBatch batch = CreateBatch(commands: new ICommand[] { first, second });

        RuleActionBatchResult result = committer.Commit(batch, 10);

        Assert.False(result.Committed);
        Assert.Equal(ErrorCode.DomainRejected, result.ErrorCode);
        Assert.Equal("business reject", result.Reason);
        Assert.Equal(2, result.CommandResults.Count);
        Assert.True(result.CommandResults[0].Accepted);
        Assert.False(result.CommandResults[1].Accepted);
        Assert.Contains(
            result.Diagnostics,
            diagnostic => diagnostic.IsError &&
                diagnostic.Code == RuleExecutionDiagnosticCodes.CommitRejected);
    }

    [Fact]
    public void Commit_EnvelopeWrongWorld_ReturnsWrongWorldWithoutInvokingHandler()
    {
        TestCommand command = Command(1);
        StubCommandHandler handler = new((c, _) => Accepted(c, 1));
        CommitCoordinator coordinator = CreateCoordinator(
            handler,
            Envelope(command, 10, world: ExecutionTestData.OtherWorld));
        RuleActionBatchCommitter committer = new(coordinator);
        RuleActionBatch batch = CreateBatch(commands: new ICommand[] { command });

        RuleActionBatchResult result = committer.Commit(batch, 10);

        Assert.False(result.Committed);
        Assert.Equal(ErrorCode.WrongWorld, result.ErrorCode);
        Assert.Equal(0, handler.CallCount);
        Assert.Single(result.CommandResults);
    }

    [Fact]
    public void Commit_CommandsExceedReservedBudget_DoesNotCallCoordinator()
    {
        CountingCommitCoordinator coordinator = new();
        RuleActionBatchCommitter committer = new(coordinator);
        RuleActionBatch batch = CreateBatch(
            commands: new ICommand[] { Command(1), Command(2) },
            reservedCommandBudget: 1);

        RuleActionBatchResult result = committer.Commit(batch, 10);

        Assert.False(result.Committed);
        Assert.Equal(ErrorCode.BudgetExceeded, result.ErrorCode);
        Assert.Equal(0, coordinator.CallCount);
    }

    [Fact]
    public void Commit_InvalidCommandInBuffer_ReturnsValidationFailedWithoutCoordinatorCall()
    {
        CountingCommitCoordinator coordinator = new();
        RuleActionBatchCommitter committer = new(coordinator);
        TestCommand invalid = Command(1) with { Id = new CommandId(default) };
        RuleActionBatch batch = CreateBatch(
            commands: new ICommand[] { invalid },
            reservedCommandBudget: 1);

        RuleActionBatchResult result = committer.Commit(batch, 10);

        Assert.False(result.Committed);
        Assert.Equal(ErrorCode.ValidationFailed, result.ErrorCode);
        Assert.Equal(0, coordinator.CallCount);
    }

    [Fact]
    public void Commit_NullBatch_ReturnsInvalidArgument()
    {
        CountingCommitCoordinator coordinator = new();
        RuleActionBatchCommitter committer = new(coordinator);

        RuleActionBatchResult result = committer.Commit(null!, 10);

        Assert.False(result.Committed);
        Assert.Equal(ErrorCode.InvalidArgument, result.ErrorCode);
        Assert.Contains(
            result.Diagnostics,
            diagnostic => diagnostic.IsError &&
                diagnostic.Code == RuleExecutionDiagnosticCodes.BatchNull);
        Assert.Equal(0, coordinator.CallCount);
    }

    [Fact]
    public void Commit_NegativeTick_ReturnsValidationFailed()
    {
        CountingCommitCoordinator coordinator = new();
        RuleActionBatchCommitter committer = new(coordinator);
        RuleActionBatch batch = CreateBatch(commands: new ICommand[] { Command(1) });

        RuleActionBatchResult result = committer.Commit(batch, -1);

        Assert.False(result.Committed);
        Assert.Equal(ErrorCode.ValidationFailed, result.ErrorCode);
        Assert.Contains(
            result.Diagnostics,
            diagnostic => diagnostic.IsError &&
                diagnostic.Code == RuleExecutionDiagnosticCodes.BatchTickInvalid);
        Assert.Equal(0, coordinator.CallCount);
    }

    [Fact]
    public void ReferenceConstructor_ValidArguments_PreservesBatchFields()
    {
        StableId batchId = ExecutionTestData.Stable(50);
        StableId instanceId = ExecutionTestData.Stable(10);
        CausalityId causality = ExecutionTestData.DefaultCausality;
        TestCommand command = Command(1);
        OwnedResourceKey resource = new(instanceId, "gsr.time.timer", ExecutionTestData.Stable(200));

        RuleActionBatch batch = new(
            batchId,
            instanceId,
            "sha256:test-plan",
            7,
            causality,
            new EventId(ExecutionTestData.Stable(30)),
            2,
            "idempotency-key",
            4,
            new ICommand[] { command },
            new[] { new OwnedResourceIntent(OwnedResourceOperation.Add, resource) });

        Assert.Equal(batchId, batch.BatchId);
        Assert.Equal(instanceId, batch.RuleInstanceId);
        Assert.Equal("sha256:test-plan", batch.DefinitionHash);
        Assert.Equal(7, batch.ExpectedInstanceVersion);
        Assert.Equal(causality, batch.Causality);
        Assert.Equal(2, batch.CausalDepth);
        Assert.Equal("idempotency-key", batch.IdempotencyKey);
        Assert.Equal(4, batch.ReservedCommandBudget);
        Assert.Same(command, Assert.Single(batch.Commands));
        Assert.Equal(resource, Assert.Single(batch.ResourceIntents).Key);
        Assert.Empty(batch.CommandSources);
        Assert.Equal(0, batch.BatchOrdinal);
        Assert.Equal(string.Empty, batch.BatchHash);
    }

    private static EventEnvelope Event(ulong seed)
    {
        return new EventEnvelope(
            new EventId(ExecutionTestData.Stable(seed)),
            new EventTypeId("gsr.test.event"),
            ExecutionTestData.World,
            10,
            ExecutionTestData.GameDomain,
            100,
            ExecutionTestData.Ref(5),
            ExecutionTestData.DefaultCausality,
            null,
            1,
            0,
            new SchemaId("gsr.test.event"),
            1,
            ReadOnlyMemory<byte>.Empty);
    }

    private static CommandResult Accepted(TestCommand command, long version, EventEnvelope[]? events = null)
    {
        return new CommandResult(
            command.Id,
            true,
            ErrorCode.None,
            null,
            version,
            events ?? Array.Empty<EventEnvelope>());
    }

    private static CommandEnvelope Envelope(
        TestCommand command,
        long tick,
        WorldId? world = null,
        long? expectedVersion = null)
    {
        return new CommandEnvelope(
            command.Id,
            world ?? ExecutionTestData.World,
            tick,
            "issuer.test",
            new IdempotencyKey("key-" + command.Id.Value.Low.ToString(System.Globalization.CultureInfo.InvariantCulture)),
            expectedVersion,
            command.Causality,
            command.Schema,
            command.SchemaVersion,
            ReadOnlyMemory<byte>.Empty);
    }

    private static CommitCoordinator CreateCoordinator(
        StubCommandHandler handler,
        params CommandEnvelope[] envelopes)
    {
        CommandHandlerRegistry handlers = new();
        Assert.True(handlers.Register<TestCommand>(
            new SchemaId(ExecutionTestData.CommandSchemaIdValue),
            1,
            handler).IsSuccess);
        MapCommandEnvelopeProvider provider = new(envelopes);
        return new CommitCoordinator(ExecutionTestData.World, handlers, provider);
    }

    private sealed class StubCommandHandler : ICommandHandler<TestCommand>
    {
        private readonly Func<TestCommand, CommandContext, CommandResult> _handler;

        public StubCommandHandler(Func<TestCommand, CommandContext, CommandResult> handler)
        {
            _handler = handler;
        }

        public int CallCount { get; private set; }

        public CommandResult Handle(in TestCommand command, in CommandContext context)
        {
            CallCount++;
            return _handler(command, context);
        }
    }

    private sealed class MapCommandEnvelopeProvider : ICommandEnvelopeProvider
    {
        private readonly Dictionary<CommandId, CommandEnvelope> _envelopes = new();

        public MapCommandEnvelopeProvider(IEnumerable<CommandEnvelope> envelopes)
        {
            foreach (CommandEnvelope envelope in envelopes)
            {
                _envelopes[envelope.CommandId] = envelope;
            }
        }

        public Result<CommandEnvelope> Resolve(ICommand command)
        {
            return _envelopes.TryGetValue(command.Id, out CommandEnvelope? envelope)
                ? Result<CommandEnvelope>.Success(envelope)
                : Result<CommandEnvelope>.Failure(new GsrError(
                    ErrorCode.NotFound,
                    "No command envelope is configured for the command."));
        }
    }

    private sealed class CountingCommitCoordinator : ICommitCoordinator
    {
        public int CallCount { get; private set; }

        public CommitBatchResult Commit(long tick, IReadOnlyList<IntentBuffer> buffers)
        {
            CallCount++;
            _ = tick;
            _ = buffers;
            return new CommitBatchResult(
                tick,
                0,
                0,
                Array.Empty<CommandResult>(),
                Array.Empty<EventId>());
        }
    }
}
