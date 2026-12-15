using System.Text;
using Gsr.Abstractions.Commands;
using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Messages;
using Gsr.Abstractions.Numerics;
using Gsr.Abstractions.Results;
using Gsr.Abstractions.Serialization;
using Gsr.Mods.Contracts;
using Gsr.Mods.Dsl;
using Gsr.Rules.Abstractions;
using Xunit;

namespace Gsr.Mods.UnitTests.Dsl;

public sealed class CapabilityContextTests
{
    [Fact]
    public void RuleBudgetContext_ConsumeInstructions_DecrementsRemaining()
    {
        RuleBudgetContext budget = DslTestSupport.CreateBudget(instructions: 5);

        Result<Unit> result = budget.ConsumeInstructions(2);

        Assert.True(result.IsSuccess);
        Assert.Equal(3, budget.RemainingInstructions);
        Assert.Equal(2, budget.UsedInstructions);
        Assert.Equal(5, budget.Limits.MaxInstructions);
    }

    [Fact]
    public void RuleBudgetContext_ConsumeTargets_DecrementsRemaining()
    {
        RuleBudgetContext budget = DslTestSupport.CreateBudget(targets: 4);

        Result<Unit> result = budget.ConsumeTargets(3);

        Assert.True(result.IsSuccess);
        Assert.Equal(1, budget.RemainingTargets);
        Assert.Equal(3, budget.UsedTargets);
    }

    [Fact]
    public void RuleBudgetContext_ConsumeCommands_DecrementsRemaining()
    {
        RuleBudgetContext budget = DslTestSupport.CreateBudget(commands: 3);

        Result<Unit> result = budget.ConsumeCommands(1);

        Assert.True(result.IsSuccess);
        Assert.Equal(2, budget.RemainingCommands);
        Assert.Equal(1, budget.UsedCommands);
    }

    [Fact]
    public void RuleBudgetContext_ConsumeEvents_DecrementsRemaining()
    {
        RuleBudgetContext budget = DslTestSupport.CreateBudget(events: 2);

        Result<Unit> result = budget.ConsumeEvents(2);

        Assert.True(result.IsSuccess);
        Assert.Equal(0, budget.RemainingEvents);
        Assert.Equal(2, budget.UsedEvents);
    }

    [Fact]
    public void RuleBudgetContext_ConsumeZero_SucceedsWithoutChange()
    {
        RuleBudgetContext budget = DslTestSupport.CreateBudget(instructions: 5);

        Result<Unit> result = budget.ConsumeInstructions(0);

        Assert.True(result.IsSuccess);
        Assert.Equal(5, budget.RemainingInstructions);
    }

    [Fact]
    public void RuleBudgetContext_ConsumeNegative_ReturnsInvalidArgumentWithoutChange()
    {
        RuleBudgetContext budget = DslTestSupport.CreateBudget(instructions: 5);

        Result<Unit> result = budget.ConsumeInstructions(-1);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.InvalidArgument, result.Error.Code);
        Assert.Equal(5, budget.RemainingInstructions);
    }

    [Fact]
    public void RuleBudgetContext_ConsumeInstructionsBeyondLimit_ReturnsBudgetExceededWithoutOverrun()
    {
        RuleBudgetContext budget = DslTestSupport.CreateBudget(instructions: 2);

        Result<Unit> result = budget.ConsumeInstructions(3);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.BudgetExceeded, result.Error.Code);
        Assert.Equal(2, budget.RemainingInstructions);
        Assert.Equal(0, budget.UsedInstructions);
    }

    [Fact]
    public void RuleBudgetContext_ConsumeCommandsBeyondLimit_ReturnsBudgetExceededWithoutOverrun()
    {
        RuleBudgetContext budget = DslTestSupport.CreateBudget(commands: 1);

        Result<Unit> result = budget.ConsumeCommands(2);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.BudgetExceeded, result.Error.Code);
        Assert.Equal(1, budget.RemainingCommands);
    }

    [Fact]
    public void RuleBudgetContext_ConsumeBatchValid_DecrementsAllCounters()
    {
        RuleBudgetContext budget = DslTestSupport.CreateBudget(
            instructions: 10,
            targets: 5,
            commands: 4,
            events: 3);

        Result<Unit> result = budget.ConsumeBatch(4, 2, 1, 3);

        Assert.True(result.IsSuccess);
        Assert.Equal(6, budget.RemainingInstructions);
        Assert.Equal(3, budget.RemainingTargets);
        Assert.Equal(3, budget.RemainingCommands);
        Assert.Equal(0, budget.RemainingEvents);
    }

    [Fact]
    public void RuleBudgetContext_ConsumeBatchExceedsOneResource_ReturnsBudgetExceededWithoutMutatingAnyCounter()
    {
        RuleBudgetContext budget = DslTestSupport.CreateBudget(
            instructions: 10,
            targets: 5,
            commands: 1,
            events: 3);

        Result<Unit> result = budget.ConsumeBatch(4, 2, 2, 3);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.BudgetExceeded, result.Error.Code);
        Assert.Equal(10, budget.RemainingInstructions);
        Assert.Equal(5, budget.RemainingTargets);
        Assert.Equal(1, budget.RemainingCommands);
        Assert.Equal(3, budget.RemainingEvents);
    }

    [Fact]
    public void RuleBudgetContext_CheckAvailableExceeds_ReturnsBudgetExceededWithoutMutation()
    {
        RuleBudgetContext budget = DslTestSupport.CreateBudget(instructions: 3);

        Result<Unit> result = budget.CheckAvailable(4, 0, 0, 0);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.BudgetExceeded, result.Error.Code);
        Assert.Equal(3, budget.RemainingInstructions);
    }

    [Fact]
    public void RuleBudgetContext_ConsumeNearMaxInt_DoesNotOverflow()
    {
        RuleBudgetContext budget = new(new RuleExecutionBudget(
            int.MaxValue,
            int.MaxValue,
            int.MaxValue,
            int.MaxValue,
            4,
            16));

        Result<Unit> first = budget.ConsumeInstructions(1);
        Result<Unit> second = budget.ConsumeInstructions(int.MaxValue);

        Assert.True(first.IsSuccess);
        Assert.False(second.IsSuccess);
        Assert.Equal(ErrorCode.BudgetExceeded, second.Error.Code);
        Assert.Equal(int.MaxValue - 1, budget.RemainingInstructions);
    }

    [Fact]
    public void RuleBudgetContext_NegativeLimit_ThrowsArgumentOutOfRangeException()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new RuleBudgetContext(
            new RuleExecutionBudget(-1, 1, 1, 1, 1, 1)));
    }

    [Fact]
    public void Create_ValidHostGrants_BuildsSortedGrantedSet()
    {
        RuleBudgetContext budget = DslTestSupport.CreateBudget();
        CapabilityContext context = DslTestSupport.CreateCapabilityContext(
            budget,
            grants: new[]
            {
                new CapabilityGrant("action.b", true, DslTestSupport.HostAuthority),
                new CapabilityGrant("action.a", true, DslTestSupport.HostAuthority),
            },
            known: new[] { "action.a", "action.b" });

        Assert.Equal(new[] { "action.a", "action.b" }, context.GrantedCapabilities);
        Assert.True(context.HasCapability("action.a"));
        Assert.False(context.HasCapability("action.c"));
        Assert.True(context.RequireCapability("action.b").IsSuccess);
        Assert.Equal(DslTestSupport.ModId, context.ModId);
        Assert.Equal(DslTestSupport.RuleInstance, context.RuleInstanceId);
        Assert.Equal(DslTestSupport.Causality, context.CausalityId);
        Assert.Same(budget, context.Budget);
    }

    [Fact]
    public void RequireCapability_DeniedGrant_ReturnsPermissionDenied()
    {
        CapabilityContext context = DslTestSupport.CreateCapabilityContext(
            grants: new[]
            {
                new CapabilityGrant(DslTestSupport.Capability, false, DslTestSupport.HostAuthority),
            },
            known: new[] { DslTestSupport.Capability });

        Result<Unit> result = context.RequireCapability(DslTestSupport.Capability);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.PermissionDenied, result.Error.Code);
    }

    [Fact]
    public void RequireCapability_KnownButUngranted_ReturnsPermissionDenied()
    {
        CapabilityContext context = DslTestSupport.CreateCapabilityContext(
            grants: Array.Empty<CapabilityGrant>(),
            known: new[] { DslTestSupport.Capability });

        Result<Unit> result = context.RequireCapability(DslTestSupport.Capability);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.PermissionDenied, result.Error.Code);
    }

    [Fact]
    public void RequireCapability_UnknownCapability_ReturnsNotFound()
    {
        CapabilityContext context = DslTestSupport.CreateCapabilityContext();

        Result<Unit> result = context.RequireCapability("action.unknown.capability");

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.NotFound, result.Error.Code);
    }

    [Fact]
    public void RequireCapability_EmptyCapability_ReturnsInvalidArgument()
    {
        CapabilityContext context = DslTestSupport.CreateCapabilityContext();

        Result<Unit> result = context.RequireCapability("");

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.InvalidArgument, result.Error.Code);
    }

    [Fact]
    public void Create_SelfGrantedCapability_ReturnsPermissionDenied()
    {
        Result<CapabilityContext> result = CapabilityContext.Create(
            DslTestSupport.ModId,
            DslTestSupport.RuleInstance,
            DslTestSupport.Causality,
            DslTestSupport.CreateBudget(),
            new[]
            {
                new CapabilityGrant(DslTestSupport.Capability, true, DslTestSupport.ModId),
            },
            new[] { DslTestSupport.Capability },
            DslTestSupport.HostAuthority);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.PermissionDenied, result.Error.Code);
    }

    [Fact]
    public void Create_UntrustedGrantAuthority_ReturnsPermissionDenied()
    {
        Result<CapabilityContext> result = CapabilityContext.Create(
            DslTestSupport.ModId,
            DslTestSupport.RuleInstance,
            DslTestSupport.Causality,
            DslTestSupport.CreateBudget(),
            new[]
            {
                new CapabilityGrant(DslTestSupport.Capability, true, "other.host"),
            },
            new[] { DslTestSupport.Capability },
            DslTestSupport.HostAuthority);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.PermissionDenied, result.Error.Code);
    }

    [Fact]
    public void Create_ConflictingGrants_ReturnsValidationFailed()
    {
        Result<CapabilityContext> result = CapabilityContext.Create(
            DslTestSupport.ModId,
            DslTestSupport.RuleInstance,
            DslTestSupport.Causality,
            DslTestSupport.CreateBudget(),
            new[]
            {
                new CapabilityGrant(DslTestSupport.Capability, true, DslTestSupport.HostAuthority),
                new CapabilityGrant(DslTestSupport.Capability, false, DslTestSupport.HostAuthority),
            },
            new[] { DslTestSupport.Capability },
            DslTestSupport.HostAuthority);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Fact]
    public void Create_EmptyRuleInstanceId_ReturnsInvalidArgument()
    {
        Result<CapabilityContext> result = CapabilityContext.Create(
            DslTestSupport.ModId,
            default,
            DslTestSupport.Causality,
            DslTestSupport.CreateBudget(),
            Array.Empty<CapabilityGrant>(),
            Array.Empty<string>(),
            DslTestSupport.HostAuthority);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.InvalidArgument, result.Error.Code);
    }

    [Fact]
    public void Create_CallerMutatesGrantList_ContextRemainsUnchanged()
    {
        List<CapabilityGrant> grants = new()
        {
            new CapabilityGrant(DslTestSupport.Capability, true, DslTestSupport.HostAuthority),
        };
        CapabilityContext context = DslTestSupport.CreateCapabilityContext(
            grants: grants,
            known: new[] { DslTestSupport.Capability, "action.extra" });
        grants.Add(new CapabilityGrant("action.extra", true, DslTestSupport.HostAuthority));

        Assert.False(context.HasCapability("action.extra"));
        Assert.Equal(new[] { DslTestSupport.Capability }, context.GrantedCapabilities);
    }

    [Fact]
    public void ExecuteAction_ValidProviderAndProposalSink_SubmitsCommandsAndConsumesBudget()
    {
        RuleBudgetContext budget = DslTestSupport.CreateBudget(
            instructions: 10,
            targets: 5,
            commands: 5,
            events: 4);
        CapabilityContext context = DslTestSupport.CreateCapabilityContext(budget);
        TestCommand firstCommand = DslTestSupport.CreateCommand(1);
        TestCommand secondCommand = DslTestSupport.CreateCommand(2);
        FakeActionProvider provider = new(build: (_, _, _) =>
            Result<IReadOnlyList<ICommand>>.Success(new ICommand[] { firstCommand, secondCommand }));
        RecordingProposalSink sink = new();
        RuleActionExecutionContext actionContext = DslTestSupport.CreateActionContext();
        ActionNode action = DslTestSupport.CreateActionNode(
            parameters: Encoding.UTF8.GetBytes("""{"amount":1}"""));

        Result<IReadOnlyList<ICommand>> result = context.ExecuteAction(
            provider,
            action,
            DslTestSupport.CreateResolvedInputs(),
            in actionContext,
            DslTestSupport.Capability,
            sink,
            instructionCost: 2,
            targetCost: 1,
            eventCost: 2);

        Assert.True(result.IsSuccess);
        Assert.Equal(new ICommand[] { firstCommand, secondCommand }, result.Value);
        Assert.Equal(new ICommand[] { firstCommand, secondCommand }, sink.Added);
        Assert.Equal(2, sink.AddCalls);
        Assert.Equal(8, budget.RemainingInstructions);
        Assert.Equal(4, budget.RemainingTargets);
        Assert.Equal(3, budget.RemainingCommands);
        Assert.Equal(2, budget.RemainingEvents);
        Assert.Equal(1, provider.CallCount);
        Assert.Equal(action.Parameters.ToArray(), provider.LastParameters);
        Assert.Equal(actionContext, provider.LastContext);
    }

    [Fact]
    public void ExecuteAction_ValidProviderAndCapabilitySink_SubmitsBatchAndConsumesBudget()
    {
        RuleBudgetContext budget = DslTestSupport.CreateBudget(commands: 4, events: 3);
        CapabilityContext context = DslTestSupport.CreateCapabilityContext(budget);
        TestCommand firstCommand = DslTestSupport.CreateCommand(1);
        TestCommand secondCommand = DslTestSupport.CreateCommand(2);
        FakeActionProvider provider = new(build: (_, _, _) =>
            Result<IReadOnlyList<ICommand>>.Success(new ICommand[] { firstCommand, secondCommand }));
        RecordingCapabilitySink sink = new();
        RuleActionExecutionContext actionContext = DslTestSupport.CreateActionContext();

        Result<IReadOnlyList<ICommand>> result = context.ExecuteAction(
            provider,
            DslTestSupport.CreateActionNode(),
            DslTestSupport.CreateResolvedInputs(),
            in actionContext,
            DslTestSupport.Capability,
            sink,
            instructionCost: 1,
            targetCost: 0,
            eventCost: 2);

        Assert.True(result.IsSuccess);
        Assert.Equal(1, sink.BatchCalls);
        Assert.Equal(new ICommand[] { firstCommand, secondCommand }, sink.Added);
        Assert.Equal(2, budget.RemainingCommands);
        Assert.Equal(1, budget.RemainingEvents);
    }

    [Fact]
    public void ExecuteAction_ProviderKindMismatch_ReturnsSchemaMismatchWithoutSideEffects()
    {
        RuleBudgetContext budget = DslTestSupport.CreateBudget();
        CapabilityContext context = DslTestSupport.CreateCapabilityContext(budget);
        FakeActionProvider provider = new(kind: new ActionKindId("gsr.other.action"));
        RecordingProposalSink sink = new();
        RuleActionExecutionContext actionContext = DslTestSupport.CreateActionContext();

        Result<IReadOnlyList<ICommand>> result = context.ExecuteAction(
            provider,
            DslTestSupport.CreateActionNode(),
            DslTestSupport.CreateResolvedInputs(),
            in actionContext,
            DslTestSupport.Capability,
            sink);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.SchemaMismatch, result.Error.Code);
        Assert.Equal(0, provider.CallCount);
        Assert.Equal(0, sink.AddCalls);
        Assert.Equal(8, budget.RemainingCommands);
    }

    [Fact]
    public void ExecuteAction_ProviderSchemaVersionMismatch_ReturnsSchemaMismatchWithoutSideEffects()
    {
        CapabilityContext context = DslTestSupport.CreateCapabilityContext();
        FakeActionProvider provider = new(schemaVersion: 2);
        RecordingProposalSink sink = new();
        RuleActionExecutionContext actionContext = DslTestSupport.CreateActionContext();

        Result<IReadOnlyList<ICommand>> result = context.ExecuteAction(
            provider,
            DslTestSupport.CreateActionNode(schemaVersion: 1),
            DslTestSupport.CreateResolvedInputs(),
            in actionContext,
            DslTestSupport.Capability,
            sink);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.SchemaMismatch, result.Error.Code);
        Assert.Equal(0, provider.CallCount);
        Assert.Equal(0, sink.AddCalls);
    }

    [Fact]
    public void ExecuteAction_RequiredCapabilityNotGranted_ReturnsPermissionDeniedWithoutProviderCall()
    {
        RuleBudgetContext budget = DslTestSupport.CreateBudget();
        CapabilityContext context = DslTestSupport.CreateCapabilityContext(
            budget,
            grants: Array.Empty<CapabilityGrant>(),
            known: new[] { DslTestSupport.Capability });
        FakeActionProvider provider = new();
        RecordingProposalSink sink = new();
        RuleActionExecutionContext actionContext = DslTestSupport.CreateActionContext();

        Result<IReadOnlyList<ICommand>> result = context.ExecuteAction(
            provider,
            DslTestSupport.CreateActionNode(),
            DslTestSupport.CreateResolvedInputs(),
            in actionContext,
            DslTestSupport.Capability,
            sink);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.PermissionDenied, result.Error.Code);
        Assert.Equal(0, provider.CallCount);
        Assert.Equal(0, sink.AddCalls);
        Assert.Equal(8, budget.RemainingInstructions);
    }

    [Fact]
    public void ExecuteAction_UnknownRequiredCapability_ReturnsNotFoundWithoutProviderCall()
    {
        CapabilityContext context = DslTestSupport.CreateCapabilityContext();
        FakeActionProvider provider = new();
        RecordingProposalSink sink = new();
        RuleActionExecutionContext actionContext = DslTestSupport.CreateActionContext();

        Result<IReadOnlyList<ICommand>> result = context.ExecuteAction(
            provider,
            DslTestSupport.CreateActionNode(),
            DslTestSupport.CreateResolvedInputs(),
            in actionContext,
            "action.unknown.capability",
            sink);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.NotFound, result.Error.Code);
        Assert.Equal(0, provider.CallCount);
        Assert.Equal(0, sink.AddCalls);
    }

    [Fact]
    public void ExecuteAction_ContextRuleInstanceMismatch_ReturnsInvalidArgument()
    {
        CapabilityContext context = DslTestSupport.CreateCapabilityContext();
        FakeActionProvider provider = new();
        RecordingProposalSink sink = new();
        RuleActionExecutionContext actionContext = DslTestSupport.CreateActionContext(
            ruleInstanceId: new StableId(9, 9));

        Result<IReadOnlyList<ICommand>> result = context.ExecuteAction(
            provider,
            DslTestSupport.CreateActionNode(),
            DslTestSupport.CreateResolvedInputs(),
            in actionContext,
            DslTestSupport.Capability,
            sink);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.InvalidArgument, result.Error.Code);
        Assert.Equal(0, provider.CallCount);
        Assert.Equal(0, sink.AddCalls);
    }

    [Fact]
    public void ExecuteAction_ContextCausalityMismatch_ReturnsInvalidArgument()
    {
        CapabilityContext context = DslTestSupport.CreateCapabilityContext();
        FakeActionProvider provider = new();
        RecordingProposalSink sink = new();
        RuleActionExecutionContext actionContext = DslTestSupport.CreateActionContext(
            causality: new CausalityId(new StableId(8, 8)));

        Result<IReadOnlyList<ICommand>> result = context.ExecuteAction(
            provider,
            DslTestSupport.CreateActionNode(),
            DslTestSupport.CreateResolvedInputs(),
            in actionContext,
            DslTestSupport.Capability,
            sink);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.InvalidArgument, result.Error.Code);
        Assert.Equal(0, provider.CallCount);
        Assert.Equal(0, sink.AddCalls);
    }

    [Fact]
    public void ExecuteAction_DuplicatedInputParameter_ReturnsValidationFailedWithoutProviderCall()
    {
        CapabilityContext context = DslTestSupport.CreateCapabilityContext();
        FakeActionProvider provider = new();
        RecordingProposalSink sink = new();
        RuleActionExecutionContext actionContext = DslTestSupport.CreateActionContext();
        IReadOnlyList<ResolvedActionParameter> inputs = new[]
        {
            new ResolvedActionParameter(
                DslTestSupport.ParameterDamageAmount,
                new Fixed64RuleValue(Fixed64.One)),
            new ResolvedActionParameter(
                DslTestSupport.ParameterDamageAmount,
                new Fixed64RuleValue(Fixed64.One)),
        };

        Result<IReadOnlyList<ICommand>> result = context.ExecuteAction(
            provider,
            DslTestSupport.CreateActionNode(),
            inputs,
            in actionContext,
            DslTestSupport.Capability,
            sink);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
        Assert.Equal(0, provider.CallCount);
        Assert.Equal(0, sink.AddCalls);
    }

    [Fact]
    public void ExecuteAction_InstructionBudgetExceeded_ReturnsBudgetExceededWithoutProviderOrSink()
    {
        RuleBudgetContext budget = DslTestSupport.CreateBudget(instructions: 0);
        CapabilityContext context = DslTestSupport.CreateCapabilityContext(budget);
        FakeActionProvider provider = new();
        RecordingProposalSink sink = new();
        RuleActionExecutionContext actionContext = DslTestSupport.CreateActionContext();

        Result<IReadOnlyList<ICommand>> result = context.ExecuteAction(
            provider,
            DslTestSupport.CreateActionNode(),
            DslTestSupport.CreateResolvedInputs(),
            in actionContext,
            DslTestSupport.Capability,
            sink,
            instructionCost: 1);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.BudgetExceeded, result.Error.Code);
        Assert.Equal(0, provider.CallCount);
        Assert.Equal(0, sink.AddCalls);
        Assert.Equal(0, budget.RemainingInstructions);
    }

    [Fact]
    public void ExecuteAction_TargetBudgetExceeded_ReturnsBudgetExceededWithoutProviderOrSink()
    {
        RuleBudgetContext budget = DslTestSupport.CreateBudget(targets: 1);
        CapabilityContext context = DslTestSupport.CreateCapabilityContext(budget);
        FakeActionProvider provider = new();
        RecordingProposalSink sink = new();
        RuleActionExecutionContext actionContext = DslTestSupport.CreateActionContext();

        Result<IReadOnlyList<ICommand>> result = context.ExecuteAction(
            provider,
            DslTestSupport.CreateActionNode(),
            DslTestSupport.CreateResolvedInputs(),
            in actionContext,
            DslTestSupport.Capability,
            sink,
            targetCost: 2);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.BudgetExceeded, result.Error.Code);
        Assert.Equal(0, provider.CallCount);
        Assert.Equal(0, sink.AddCalls);
        Assert.Equal(1, budget.RemainingTargets);
    }

    [Fact]
    public void ExecuteAction_EventBudgetExceeded_ReturnsBudgetExceededWithoutProviderOrSink()
    {
        RuleBudgetContext budget = DslTestSupport.CreateBudget(events: 1);
        CapabilityContext context = DslTestSupport.CreateCapabilityContext(budget);
        FakeActionProvider provider = new();
        RecordingProposalSink sink = new();
        RuleActionExecutionContext actionContext = DslTestSupport.CreateActionContext();

        Result<IReadOnlyList<ICommand>> result = context.ExecuteAction(
            provider,
            DslTestSupport.CreateActionNode(),
            DslTestSupport.CreateResolvedInputs(),
            in actionContext,
            DslTestSupport.Capability,
            sink,
            eventCost: 2);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.BudgetExceeded, result.Error.Code);
        Assert.Equal(0, provider.CallCount);
        Assert.Equal(0, sink.AddCalls);
        Assert.Equal(1, budget.RemainingEvents);
    }

    [Fact]
    public void ExecuteAction_CommandBudgetExceeded_ReturnsBudgetExceededWithoutSinkAndKeepsCounters()
    {
        RuleBudgetContext budget = DslTestSupport.CreateBudget(
            instructions: 5,
            targets: 5,
            commands: 1,
            events: 5);
        CapabilityContext context = DslTestSupport.CreateCapabilityContext(budget);
        FakeActionProvider provider = new(build: (_, _, _) =>
            Result<IReadOnlyList<ICommand>>.Success(new ICommand[]
            {
                DslTestSupport.CreateCommand(1),
                DslTestSupport.CreateCommand(2),
            }));
        RecordingProposalSink sink = new();
        RuleActionExecutionContext actionContext = DslTestSupport.CreateActionContext();

        Result<IReadOnlyList<ICommand>> result = context.ExecuteAction(
            provider,
            DslTestSupport.CreateActionNode(),
            DslTestSupport.CreateResolvedInputs(),
            in actionContext,
            DslTestSupport.Capability,
            sink);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.BudgetExceeded, result.Error.Code);
        Assert.Equal(0, sink.AddCalls);
        Assert.Equal(1, provider.CallCount);
        Assert.Equal(5, budget.RemainingInstructions);
        Assert.Equal(5, budget.RemainingTargets);
        Assert.Equal(1, budget.RemainingCommands);
        Assert.Equal(5, budget.RemainingEvents);
    }

    [Fact]
    public void ExecuteAction_ProviderFailure_PropagatesFailureWithoutSinkOrBudgetChange()
    {
        RuleBudgetContext budget = DslTestSupport.CreateBudget();
        CapabilityContext context = DslTestSupport.CreateCapabilityContext(budget);
        FakeActionProvider provider = new(build: (_, _, _) =>
            Result<IReadOnlyList<ICommand>>.Failure(
                new GsrError(ErrorCode.DomainRejected, "provider rejected action.")));
        RecordingProposalSink sink = new();
        RuleActionExecutionContext actionContext = DslTestSupport.CreateActionContext();

        Result<IReadOnlyList<ICommand>> result = context.ExecuteAction(
            provider,
            DslTestSupport.CreateActionNode(),
            DslTestSupport.CreateResolvedInputs(),
            in actionContext,
            DslTestSupport.Capability,
            sink);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.DomainRejected, result.Error.Code);
        Assert.Equal("provider rejected action.", result.Error.Message);
        Assert.Equal(0, sink.AddCalls);
        Assert.Equal(8, budget.RemainingInstructions);
        Assert.Equal(8, budget.RemainingCommands);
    }

    [Fact]
    public void ExecuteAction_ProviderThrows_ReturnsInternalErrorWithoutSinkOrBudgetChange()
    {
        RuleBudgetContext budget = DslTestSupport.CreateBudget();
        CapabilityContext context = DslTestSupport.CreateCapabilityContext(budget);
        FakeActionProvider provider = new(build: (_, _, _) =>
            throw new InvalidOperationException("provider boom"));
        RecordingProposalSink sink = new();
        RuleActionExecutionContext actionContext = DslTestSupport.CreateActionContext();

        Result<IReadOnlyList<ICommand>> result = context.ExecuteAction(
            provider,
            DslTestSupport.CreateActionNode(),
            DslTestSupport.CreateResolvedInputs(),
            in actionContext,
            DslTestSupport.Capability,
            sink);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.InternalError, result.Error.Code);
        Assert.Equal(0, sink.AddCalls);
        Assert.Equal(8, budget.RemainingCommands);
    }

    [Fact]
    public void ExecuteAction_ProviderReturnsNullCommandList_ReturnsValidationFailedWithoutSink()
    {
        RuleBudgetContext budget = DslTestSupport.CreateBudget();
        CapabilityContext context = DslTestSupport.CreateCapabilityContext(budget);
        FakeActionProvider provider = new(build: (_, _, _) =>
            Result<IReadOnlyList<ICommand>>.Success(null!));
        RecordingProposalSink sink = new();
        RuleActionExecutionContext actionContext = DslTestSupport.CreateActionContext();

        Result<IReadOnlyList<ICommand>> result = context.ExecuteAction(
            provider,
            DslTestSupport.CreateActionNode(),
            DslTestSupport.CreateResolvedInputs(),
            in actionContext,
            DslTestSupport.Capability,
            sink);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
        Assert.Equal(0, sink.AddCalls);
        Assert.Equal(8, budget.RemainingCommands);
    }

    [Fact]
    public void ExecuteAction_ProviderReturnsNullCommand_ReturnsValidationFailedWithoutSink()
    {
        CapabilityContext context = DslTestSupport.CreateCapabilityContext();
        FakeActionProvider provider = new(build: (_, _, _) =>
            Result<IReadOnlyList<ICommand>>.Success(new ICommand[] { null! }));
        RecordingProposalSink sink = new();
        RuleActionExecutionContext actionContext = DslTestSupport.CreateActionContext();

        Result<IReadOnlyList<ICommand>> result = context.ExecuteAction(
            provider,
            DslTestSupport.CreateActionNode(),
            DslTestSupport.CreateResolvedInputs(),
            in actionContext,
            DslTestSupport.Capability,
            sink);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
        Assert.Equal(0, sink.AddCalls);
    }

    [Fact]
    public void ExecuteAction_ProviderReturnsDuplicateCommandIds_ReturnsValidationFailedWithoutSink()
    {
        CapabilityContext context = DslTestSupport.CreateCapabilityContext();
        TestCommand duplicated = DslTestSupport.CreateCommand(1);
        FakeActionProvider provider = new(build: (_, _, _) =>
            Result<IReadOnlyList<ICommand>>.Success(new ICommand[] { duplicated, duplicated }));
        RecordingProposalSink sink = new();
        RuleActionExecutionContext actionContext = DslTestSupport.CreateActionContext();

        Result<IReadOnlyList<ICommand>> result = context.ExecuteAction(
            provider,
            DslTestSupport.CreateActionNode(),
            DslTestSupport.CreateResolvedInputs(),
            in actionContext,
            DslTestSupport.Capability,
            sink);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
        Assert.Equal(0, sink.AddCalls);
    }

    [Fact]
    public void ExecuteAction_ProposalSinkAddFails_PropagatesErrorAndDoesNotConsumeBudget()
    {
        RuleBudgetContext budget = DslTestSupport.CreateBudget();
        CapabilityContext context = DslTestSupport.CreateCapabilityContext(budget);
        FakeActionProvider provider = new(build: (_, _, _) =>
            Result<IReadOnlyList<ICommand>>.Success(new ICommand[]
            {
                DslTestSupport.CreateCommand(1),
            }));
        RecordingProposalSink sink = new()
        {
            Failure = new GsrError(ErrorCode.IoFailure, "sink rejected command."),
        };
        RuleActionExecutionContext actionContext = DslTestSupport.CreateActionContext();

        Result<IReadOnlyList<ICommand>> result = context.ExecuteAction(
            provider,
            DslTestSupport.CreateActionNode(),
            DslTestSupport.CreateResolvedInputs(),
            in actionContext,
            DslTestSupport.Capability,
            sink);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.IoFailure, result.Error.Code);
        Assert.Equal("sink rejected command.", result.Error.Message);
        Assert.Equal(1, sink.AddCalls);
        Assert.Empty(sink.Added);
        Assert.Equal(8, budget.RemainingInstructions);
        Assert.Equal(8, budget.RemainingCommands);
    }

    [Fact]
    public void ExecuteAction_CapabilitySinkFails_PropagatesErrorWithoutPartialCommands()
    {
        RuleBudgetContext budget = DslTestSupport.CreateBudget();
        CapabilityContext context = DslTestSupport.CreateCapabilityContext(budget);
        FakeActionProvider provider = new(build: (_, _, _) =>
            Result<IReadOnlyList<ICommand>>.Success(new ICommand[]
            {
                DslTestSupport.CreateCommand(1),
                DslTestSupport.CreateCommand(2),
            }));
        RecordingCapabilitySink sink = new()
        {
            Failure = new GsrError(ErrorCode.IoFailure, "batch rejected."),
        };
        RuleActionExecutionContext actionContext = DslTestSupport.CreateActionContext();

        Result<IReadOnlyList<ICommand>> result = context.ExecuteAction(
            provider,
            DslTestSupport.CreateActionNode(),
            DslTestSupport.CreateResolvedInputs(),
            in actionContext,
            DslTestSupport.Capability,
            sink);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.IoFailure, result.Error.Code);
        Assert.Equal(1, sink.BatchCalls);
        Assert.Empty(sink.Added);
        Assert.Equal(8, budget.RemainingCommands);
    }

    [Fact]
    public void CommandProposalSinkAdapter_AddBatch_ForwardsCommandsInOrder()
    {
        RecordingProposalSink inner = new();
        CommandProposalSinkAdapter adapter = new(inner);
        TestCommand first = DslTestSupport.CreateCommand(1);
        TestCommand second = DslTestSupport.CreateCommand(2);

        Result<Unit> result = adapter.AddBatch(new ICommand[] { first, second });

        Assert.True(result.IsSuccess);
        Assert.Equal(new ICommand[] { first, second }, inner.Added);
        Assert.Equal(2, inner.AddCalls);
    }

    [Fact]
    public void CommandProposalSinkAdapter_AddBatchFailure_PropagatesFirstError()
    {
        RecordingProposalSink inner = new()
        {
            Failure = new GsrError(ErrorCode.IoFailure, "inner failure."),
        };
        CommandProposalSinkAdapter adapter = new(inner);

        Result<Unit> result = adapter.AddBatch(new ICommand[] { DslTestSupport.CreateCommand(1) });

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.IoFailure, result.Error.Code);
        Assert.Equal(1, inner.AddCalls);
    }

    [Fact]
    public void CommandProposalSinkAdapter_AddBatchWithNullCommand_ReturnsInvalidArgumentWithoutCallingSink()
    {
        RecordingProposalSink inner = new();
        CommandProposalSinkAdapter adapter = new(inner);

        Result<Unit> result = adapter.AddBatch(new ICommand[] { DslTestSupport.CreateCommand(1), null! });

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.InvalidArgument, result.Error.Code);
        Assert.Equal(0, inner.AddCalls);
    }

    [Fact]
    public void ExecuteAction_ValidBinder_DeliversExactContextAndProposesCommands()
    {
        RuleBudgetContext budget = DslTestSupport.CreateBudget(
            instructions: 6,
            targets: 3,
            commands: 4,
            events: 2);
        CapabilityContext capability = DslTestSupport.CreateCapabilityContext(budget);
        TestCommand first = DslTestSupport.CreateCommand(1);
        TestCommand second = DslTestSupport.CreateCommand(2);
        FakeActionProvider provider = new(build: (_, _, _) =>
            Result<IReadOnlyList<ICommand>>.Success(new ICommand[] { first, second }));
        RecordingProposalSink sink = new();
        RuleDslExecutionBinder binder = new(DslTestSupport.CreateActionSchemas());
        ActionNode action = DslTestSupport.CreateActionNode(
            parameters: Encoding.UTF8.GetBytes("""{"amountPerAppliedDamage":1}"""));
        IReadOnlyList<ResolvedActionParameter> inputs = DslTestSupport.CreateResolvedInputs();
        ObjectRef target = DslTestSupport.CreateObjectRef(7);
        RuleActionExecutionContext actionContext = DslTestSupport.CreateActionContext(
            target: target,
            actionOrdinal: 7,
            simulationTick: 42);

        Result<IReadOnlyList<ICommand>> result = binder.ExecuteAction(
            capability,
            provider,
            action,
            inputs,
            in actionContext,
            DslTestSupport.Capability,
            sink,
            instructionCost: 2,
            targetCost: 1,
            eventCost: 1);

        Assert.True(result.IsSuccess);
        Assert.Equal(new ICommand[] { first, second }, result.Value);
        Assert.Equal(new ICommand[] { first, second }, sink.Added);
        Assert.Equal(1, provider.CallCount);
        Assert.Equal(action.Parameters.ToArray(), provider.LastParameters);
        Assert.Equal(inputs, provider.LastInputs);
        Assert.NotNull(provider.LastContext);
        Assert.Equal(actionContext.WorldId, provider.LastContext.WorldId);
        Assert.Equal(42, provider.LastContext.SimulationTick);
        Assert.Equal(DslTestSupport.RuleInstance, provider.LastContext.RuleInstanceId);
        Assert.Equal(7, provider.LastContext.ActionOrdinal);
        Assert.Equal(actionContext.Scope, provider.LastContext.Scope);
        Assert.Equal(target, provider.LastContext.Target);
        Assert.Equal(actionContext.Signal, provider.LastContext.Signal);
        Assert.Same(actionContext.Query, provider.LastContext.Query);
        Assert.Equal(DslTestSupport.Causality, provider.LastContext.Causality);
        Assert.Equal(4, budget.RemainingInstructions);
        Assert.Equal(2, budget.RemainingTargets);
        Assert.Equal(2, budget.RemainingCommands);
        Assert.Equal(1, budget.RemainingEvents);
    }

    [Fact]
    public void ExecuteAction_BinderCapabilitySinkOverload_ProposesBatchAtomically()
    {
        CapabilityContext capability = DslTestSupport.CreateCapabilityContext();
        FakeActionProvider provider = new(build: (_, _, _) =>
            Result<IReadOnlyList<ICommand>>.Success(new ICommand[]
            {
                DslTestSupport.CreateCommand(1),
                DslTestSupport.CreateCommand(2),
            }));
        RecordingCapabilitySink sink = new();
        RuleDslExecutionBinder binder = new(DslTestSupport.CreateActionSchemas());
        RuleActionExecutionContext actionContext = DslTestSupport.CreateActionContext();

        Result<IReadOnlyList<ICommand>> result = binder.ExecuteAction(
            capability,
            provider,
            DslTestSupport.CreateActionNode(),
            DslTestSupport.CreateResolvedInputs(),
            in actionContext,
            DslTestSupport.Capability,
            sink);

        Assert.True(result.IsSuccess);
        Assert.Equal(1, sink.BatchCalls);
        Assert.Equal(2, sink.Added.Count);
        Assert.Equal(6, capability.Budget.RemainingCommands);
    }

    [Fact]
    public void ExecuteAction_BinderProviderMismatch_ReturnsSchemaMismatchWithoutProviderCall()
    {
        CapabilityContext capability = DslTestSupport.CreateCapabilityContext();
        FakeActionProvider provider = new(kind: new ActionKindId("gsr.other.action"));
        RecordingProposalSink sink = new();
        RuleDslExecutionBinder binder = new(DslTestSupport.CreateActionSchemas());
        RuleActionExecutionContext actionContext = DslTestSupport.CreateActionContext();

        Result<IReadOnlyList<ICommand>> result = binder.ExecuteAction(
            capability,
            provider,
            DslTestSupport.CreateActionNode(),
            DslTestSupport.CreateResolvedInputs(),
            in actionContext,
            DslTestSupport.Capability,
            sink);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.SchemaMismatch, result.Error.Code);
        Assert.Equal(0, provider.CallCount);
        Assert.Equal(0, sink.AddCalls);
    }

    [Fact]
    public void ExecuteAction_BinderSchemaMissing_ReturnsNotFoundWithoutProviderCall()
    {
        CapabilityContext capability = DslTestSupport.CreateCapabilityContext();
        FakeActionProvider provider = new();
        RecordingProposalSink sink = new();
        RuleDslExecutionBinder binder = new(new ActionParameterSchemaRegistry());
        RuleActionExecutionContext actionContext = DslTestSupport.CreateActionContext();

        Result<IReadOnlyList<ICommand>> result = binder.ExecuteAction(
            capability,
            provider,
            DslTestSupport.CreateActionNode(),
            DslTestSupport.CreateResolvedInputs(),
            in actionContext,
            DslTestSupport.Capability,
            sink);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.NotFound, result.Error.Code);
        Assert.Equal(0, provider.CallCount);
        Assert.Equal(0, sink.AddCalls);
    }

    [Fact]
    public void ExecuteAction_BinderUnknownInputParameter_ReturnsValidationFailedWithoutProviderCall()
    {
        CapabilityContext capability = DslTestSupport.CreateCapabilityContext();
        FakeActionProvider provider = new();
        RecordingProposalSink sink = new();
        RuleDslExecutionBinder binder = new(DslTestSupport.CreateActionSchemas());
        RuleActionExecutionContext actionContext = DslTestSupport.CreateActionContext();
        IReadOnlyList<ResolvedActionParameter> inputs = new[]
        {
            new ResolvedActionParameter(
                DslTestSupport.ParameterDamageAmount,
                new Fixed64RuleValue(Fixed64.One)),
            new ResolvedActionParameter(
                DslTestSupport.ParameterDamageSource,
                new ObjectRefRuleValue(DslTestSupport.CreateObjectRef())),
            new ResolvedActionParameter(
                DslTestSupport.ParameterPlot,
                new ObjectRefRuleValue(DslTestSupport.CreateObjectRef())),
            new ResolvedActionParameter(
                "gsr.other.unknown",
                new Int64RuleValue(1)),
        };

        Result<IReadOnlyList<ICommand>> result = binder.ExecuteAction(
            capability,
            provider,
            DslTestSupport.CreateActionNode(),
            inputs,
            in actionContext,
            DslTestSupport.Capability,
            sink);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
        Assert.Equal(0, provider.CallCount);
        Assert.Equal(0, sink.AddCalls);
    }

    [Fact]
    public void ExecuteAction_BinderRequiredParameterMissing_ReturnsValidationFailedWithoutProviderCall()
    {
        CapabilityContext capability = DslTestSupport.CreateCapabilityContext();
        FakeActionProvider provider = new();
        RecordingProposalSink sink = new();
        RuleDslExecutionBinder binder = new(DslTestSupport.CreateActionSchemas());
        RuleActionExecutionContext actionContext = DslTestSupport.CreateActionContext();
        IReadOnlyList<ResolvedActionParameter> inputs = new[]
        {
            new ResolvedActionParameter(
                DslTestSupport.ParameterDamageAmount,
                new Fixed64RuleValue(Fixed64.One)),
            new ResolvedActionParameter(
                DslTestSupport.ParameterDamageSource,
                new ObjectRefRuleValue(DslTestSupport.CreateObjectRef())),
        };

        Result<IReadOnlyList<ICommand>> result = binder.ExecuteAction(
            capability,
            provider,
            DslTestSupport.CreateActionNode(),
            inputs,
            in actionContext,
            DslTestSupport.Capability,
            sink);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
        Assert.Equal(0, provider.CallCount);
        Assert.Equal(0, sink.AddCalls);
    }

    [Fact]
    public void ExecuteAction_BinderInputTypeMismatch_ReturnsSchemaMismatchWithoutProviderCall()
    {
        CapabilityContext capability = DslTestSupport.CreateCapabilityContext();
        FakeActionProvider provider = new();
        RecordingProposalSink sink = new();
        RuleDslExecutionBinder binder = new(DslTestSupport.CreateActionSchemas());
        RuleActionExecutionContext actionContext = DslTestSupport.CreateActionContext();
        IReadOnlyList<ResolvedActionParameter> inputs = new[]
        {
            new ResolvedActionParameter(
                DslTestSupport.ParameterDamageAmount,
                new Int64RuleValue(1)),
            new ResolvedActionParameter(
                DslTestSupport.ParameterDamageSource,
                new ObjectRefRuleValue(DslTestSupport.CreateObjectRef())),
            new ResolvedActionParameter(
                DslTestSupport.ParameterPlot,
                new ObjectRefRuleValue(DslTestSupport.CreateObjectRef())),
        };

        Result<IReadOnlyList<ICommand>> result = binder.ExecuteAction(
            capability,
            provider,
            DslTestSupport.CreateActionNode(),
            inputs,
            in actionContext,
            DslTestSupport.Capability,
            sink);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.SchemaMismatch, result.Error.Code);
        Assert.Equal(0, provider.CallCount);
        Assert.Equal(0, sink.AddCalls);
    }

    [Fact]
    public void ExecuteAction_BinderContextRuleInstanceMismatch_ReturnsInvalidArgument()
    {
        CapabilityContext capability = DslTestSupport.CreateCapabilityContext();
        FakeActionProvider provider = new();
        RecordingProposalSink sink = new();
        RuleDslExecutionBinder binder = new(DslTestSupport.CreateActionSchemas());
        RuleActionExecutionContext actionContext = DslTestSupport.CreateActionContext(
            ruleInstanceId: new StableId(99, 100));

        Result<IReadOnlyList<ICommand>> result = binder.ExecuteAction(
            capability,
            provider,
            DslTestSupport.CreateActionNode(),
            DslTestSupport.CreateResolvedInputs(),
            in actionContext,
            DslTestSupport.Capability,
            sink);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.InvalidArgument, result.Error.Code);
        Assert.Equal(0, provider.CallCount);
        Assert.Equal(0, sink.AddCalls);
    }
}
