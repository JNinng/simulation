using System.Globalization;
using Gsr.Abstractions.Commands;
using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Messages;
using Gsr.Abstractions.Results;
using Gsr.Abstractions.Serialization;
using Gsr.Events.Contracts;
using Gsr.Runtime.Commands;
using Gsr.Scheduling.Contracts;
using Xunit;

namespace Gsr.Runtime.UnitTests.Commands;

public sealed class CommitCoordinatorTests
{
    private const long Tick = 5;
    private const string Issuer = "issuer.test";
    private const string ProcessorA = "proc.alpha";
    private const string ProcessorB = "proc.beta";
    private const string SharedProcessor = "proc.shared";
    private static readonly WorldId WorldA = new(10, 20);
    private static readonly WorldId WorldB = new(30, 40);
    private static readonly SchemaId CommandSchema = new("gsr.test.command");
    private static readonly SchemaId OtherSchema = new("gsr.test.other-command");
    private static readonly CausalityId DefaultCausality = new(new StableId(90, 1));

    [Fact]
    public void Commit_ValidCommand_ReturnsAcceptedResultAndPublishedEvents()
    {
        CommandId id = Id(1);
        TestCommand command = Command(1);
        EventEnvelope firstEvent = Event(10);
        EventEnvelope secondEvent = Event(11);
        StubHandler<TestCommand> handler = new((c, _) =>
            Accepted(c.Id, 7, new[] { firstEvent, secondEvent }));
        CommitCoordinator coordinator = CreateCoordinator(
            RegistryWith(handler),
            ProviderFor(Envelope(id)));

        CommitBatchResult batch = CommitCommand(coordinator, Tick, command);

        CommandResult result = Assert.Single(batch.Results);
        Assert.Equal(Tick, batch.Tick);
        Assert.Equal(1, batch.AcceptedCount);
        Assert.Equal(0, batch.RejectedCount);
        Assert.Equal(id, result.CommandId);
        Assert.True(result.Accepted);
        Assert.Equal(ErrorCode.None, result.ErrorCode);
        Assert.Null(result.Reason);
        Assert.Equal(7, result.NewVersion);
        Assert.Equal(2, result.Events.Count);
        Assert.Equal(new[] { firstEvent.Id, secondEvent.Id }, batch.PublishedEvents.ToArray());
        Assert.Equal(1, handler.CallCount);
    }

    [Fact]
    public void Commit_ValidCommand_InvokesHandlerWithEnvelopeContext()
    {
        TestCommand command = Command(1);
        TestEnvelopeProvider provider = ProviderFor(Envelope(command.Id));
        StubHandler<TestCommand> handler = new();
        CommitCoordinator coordinator = CreateCoordinator(RegistryWith(handler), provider);

        CommitBatchResult batch = CommitCommand(coordinator, Tick, command);

        Assert.Equal(1, batch.AcceptedCount);
        Assert.Equal(1, handler.CallCount);
        CommandContext expectedContext = new(
            WorldA,
            Tick,
            Issuer,
            DefaultCausality,
            true);
        Assert.Equal(expectedContext, Assert.Single(handler.ObservedContexts));
        Assert.Same(command, Assert.Single(handler.ExecutedCommands));
    }

    [Fact]
    public void Commit_TwoBuffersInDifferentListOrder_ProducesSameOrderByOrderKey()
    {
        CommitBatchResult forward = RunMultiBufferCommit(reverseBufferList: false, out IReadOnlyList<CommandId> forwardExecuted);
        CommitBatchResult reverse = RunMultiBufferCommit(reverseBufferList: true, out IReadOnlyList<CommandId> reverseExecuted);
        CommandId[] expected = new[] { Id(1), Id(2), Id(3), Id(4) };

        Assert.Equal(expected, forward.Results.Select(result => result.CommandId).ToArray());
        Assert.Equal(expected, reverse.Results.Select(result => result.CommandId).ToArray());
        Assert.Equal(expected, forwardExecuted.ToArray());
        Assert.Equal(expected, reverseExecuted.ToArray());
    }

    [Fact]
    public void Commit_TwoBuffersSameProcessorDifferentPartitions_OrdersByPartitionBeforeSequence()
    {
        TestCommand partitionOneFirst = Command(1);
        TestCommand partitionOneSecond = Command(2);
        TestCommand partitionZero = Command(3);
        StubHandler<TestCommand> handler = new();
        TestEnvelopeProvider provider = ProviderFor(
            Envelope(partitionOneFirst.Id),
            Envelope(partitionOneSecond.Id),
            Envelope(partitionZero.Id));
        CommitCoordinator coordinator = CreateCoordinator(RegistryWith(handler), provider);
        IntentBuffer partitionOne = BufferWith(SharedProcessor, 1, partitionOneFirst, partitionOneSecond);
        IntentBuffer partitionZeroBuffer = BufferWith(SharedProcessor, 0, partitionZero);

        CommitBatchResult batch = coordinator.Commit(
            Tick,
            new[] { partitionOne, partitionZeroBuffer });

        Assert.Equal(
            new[] { partitionZero.Id, partitionOneFirst.Id, partitionOneSecond.Id },
            batch.Results.Select(result => result.CommandId).ToArray());
        Assert.Equal(3, batch.AcceptedCount);
    }

    [Fact]
    public void Commit_WrongWorld_ReturnsWrongWorldAndDoesNotInvokeHandler()
    {
        TestCommand command = Command(1);
        StubHandler<TestCommand> handler = new();
        CommitCoordinator coordinator = CreateCoordinator(
            RegistryWith(handler),
            ProviderFor(Envelope(command.Id, world: WorldB)));

        CommitBatchResult batch = CommitCommand(coordinator, Tick, command);

        CommandResult result = Assert.Single(batch.Results);
        Assert.False(result.Accepted);
        Assert.Equal(ErrorCode.WrongWorld, result.ErrorCode);
        Assert.Equal(0, batch.AcceptedCount);
        Assert.Equal(1, batch.RejectedCount);
        Assert.Empty(batch.PublishedEvents);
        Assert.Equal(0, handler.CallCount);
    }

    [Fact]
    public void Commit_StaleTargetTick_ReturnsValidationFailedAndDoesNotInvokeHandler()
    {
        TestCommand command = Command(1);
        StubHandler<TestCommand> handler = new();
        CommitCoordinator coordinator = CreateCoordinator(
            RegistryWith(handler),
            ProviderFor(Envelope(command.Id, targetTick: Tick - 1)));

        CommitBatchResult batch = CommitCommand(coordinator, Tick, command);

        CommandResult result = Assert.Single(batch.Results);
        Assert.False(result.Accepted);
        Assert.Equal(ErrorCode.ValidationFailed, result.ErrorCode);
        Assert.Contains("stale", result.Reason, StringComparison.Ordinal);
        Assert.Empty(batch.PublishedEvents);
        Assert.Equal(0, handler.CallCount);
    }

    [Fact]
    public void Commit_FutureTargetTick_ReturnsValidationFailedAndDoesNotInvokeHandler()
    {
        TestCommand command = Command(1);
        StubHandler<TestCommand> handler = new();
        CommitCoordinator coordinator = CreateCoordinator(
            RegistryWith(handler),
            ProviderFor(Envelope(command.Id, targetTick: Tick + 1)));

        CommitBatchResult batch = CommitCommand(coordinator, Tick, command);

        CommandResult result = Assert.Single(batch.Results);
        Assert.False(result.Accepted);
        Assert.Equal(ErrorCode.ValidationFailed, result.ErrorCode);
        Assert.Contains("future", result.Reason, StringComparison.Ordinal);
        Assert.Empty(batch.PublishedEvents);
        Assert.Equal(0, handler.CallCount);
    }

    [Fact]
    public void Commit_UnauthorizedContext_ReturnsPermissionDeniedAndDoesNotInvokeHandler()
    {
        TestCommand command = Command(1);
        StubHandler<TestCommand> handler = new();
        CommitCoordinator coordinator = CreateCoordinator(
            RegistryWith(handler),
            ProviderFor(Envelope(command.Id)),
            options: new CommitCoordinatorOptions { IsCommitAuthorized = false });

        CommitBatchResult batch = CommitCommand(coordinator, Tick, command);

        CommandResult result = Assert.Single(batch.Results);
        Assert.False(result.Accepted);
        Assert.Equal(ErrorCode.PermissionDenied, result.ErrorCode);
        Assert.Empty(batch.PublishedEvents);
        Assert.Equal(0, handler.CallCount);
    }

    [Fact]
    public void Commit_ExpectedVersionMismatch_ReturnsConcurrencyConflictAndDoesNotInvokeHandler()
    {
        TestCommand command = Command(1);
        StubHandler<TestCommand> handler = new();
        TestVersionSource versionSource = new TestVersionSource().Set(command.Id, 5);
        CommitCoordinator coordinator = CreateCoordinator(
            RegistryWith(handler),
            ProviderFor(Envelope(command.Id, expectedVersion: 4)),
            versionSource: versionSource);

        CommitBatchResult batch = CommitCommand(coordinator, Tick, command);

        CommandResult result = Assert.Single(batch.Results);
        Assert.False(result.Accepted);
        Assert.Equal(ErrorCode.ConcurrencyConflict, result.ErrorCode);
        Assert.Empty(batch.PublishedEvents);
        Assert.Equal(0, handler.CallCount);
    }

    [Fact]
    public void Commit_ExpectedVersionMatch_AcceptsAndInvokesHandler()
    {
        TestCommand command = Command(1);
        StubHandler<TestCommand> handler = new();
        TestVersionSource versionSource = new TestVersionSource().Set(command.Id, 5);
        CommitCoordinator coordinator = CreateCoordinator(
            RegistryWith(handler),
            ProviderFor(Envelope(command.Id, expectedVersion: 5)),
            versionSource: versionSource);

        CommitBatchResult batch = CommitCommand(coordinator, Tick, command);

        Assert.Equal(1, batch.AcceptedCount);
        Assert.Equal(0, batch.RejectedCount);
        Assert.Equal(1, handler.CallCount);
    }

    [Fact]
    public void Commit_HandlerReturnsExpectedVersionConflict_PreservesConcurrencyConflict()
    {
        TestCommand command = Command(1, expectedVersion: 3);
        StubHandler<TestCommand> handler = new((c, _) =>
            c.ExpectedVersion == 4
                ? Accepted(c.Id)
                : new CommandResult(
                    c.Id,
                    false,
                    ErrorCode.ConcurrencyConflict,
                    "expected version mismatch",
                    null,
                    Array.Empty<EventEnvelope>()));
        CommitCoordinator coordinator = CreateCoordinator(
            RegistryWith(handler),
            ProviderFor(Envelope(command.Id)));

        CommitBatchResult batch = CommitCommand(coordinator, Tick, command);

        CommandResult result = Assert.Single(batch.Results);
        Assert.False(result.Accepted);
        Assert.Equal(ErrorCode.ConcurrencyConflict, result.ErrorCode);
        Assert.Equal(1, handler.CallCount);
        Assert.Empty(batch.PublishedEvents);
    }

    [Fact]
    public void Commit_UnknownSchema_ReturnsSchemaMismatchAndPublishesNothing()
    {
        TestCommand command = Command(1);
        CommitCoordinator coordinator = CreateCoordinator(
            new CommandHandlerRegistry(),
            ProviderFor(Envelope(command.Id)));

        CommitBatchResult batch = CommitCommand(coordinator, Tick, command);

        CommandResult result = Assert.Single(batch.Results);
        Assert.False(result.Accepted);
        Assert.Equal(ErrorCode.SchemaMismatch, result.ErrorCode);
        Assert.Empty(batch.PublishedEvents);
        Assert.Equal(1, batch.RejectedCount);
    }

    [Fact]
    public void Commit_UnregisteredHandlerForRegisteredSchema_ReturnsNotFound()
    {
        OtherCommand command = new(Id(1), CommandSchema, 1);
        StubHandler<TestCommand> registeredHandler = new();
        CommitCoordinator coordinator = CreateCoordinator(
            RegistryWith(registeredHandler),
            ProviderFor(Envelope(command.Id)));

        CommitBatchResult batch = CommitCommand(coordinator, Tick, command);

        CommandResult result = Assert.Single(batch.Results);
        Assert.False(result.Accepted);
        Assert.Equal(ErrorCode.NotFound, result.ErrorCode);
        Assert.Empty(batch.PublishedEvents);
        Assert.Equal(0, registeredHandler.CallCount);
    }

    [Fact]
    public void Commit_MissingEnvelope_ReturnsEnvelopeProviderFailure()
    {
        TestCommand command = Command(1);
        StubHandler<TestCommand> handler = new();
        CommitCoordinator coordinator = CreateCoordinator(
            RegistryWith(handler),
            new TestEnvelopeProvider());

        CommitBatchResult batch = CommitCommand(coordinator, Tick, command);

        CommandResult result = Assert.Single(batch.Results);
        Assert.False(result.Accepted);
        Assert.Equal(ErrorCode.NotFound, result.ErrorCode);
        Assert.Equal(0, handler.CallCount);
        Assert.Empty(batch.PublishedEvents);
    }

    [Fact]
    public void Commit_EnvelopeProviderReturnsNull_ReturnsValidationFailed()
    {
        TestCommand command = Command(1);
        StubHandler<TestCommand> handler = new();
        CommitCoordinator coordinator = CreateCoordinator(
            RegistryWith(handler),
            new NullEnvelopeProvider());

        CommitBatchResult batch = CommitCommand(coordinator, Tick, command);

        CommandResult result = Assert.Single(batch.Results);
        Assert.False(result.Accepted);
        Assert.Equal(ErrorCode.ValidationFailed, result.ErrorCode);
        Assert.Equal(0, handler.CallCount);
        Assert.Empty(batch.PublishedEvents);
    }

    [Fact]
    public void Commit_EnvelopeCommandIdMismatch_ReturnsValidationFailed()
    {
        TestCommand command = Command(1);
        StubHandler<TestCommand> handler = new();
        TestEnvelopeProvider provider = new TestEnvelopeProvider()
            .With(command.Id, Envelope(Id(99)));
        CommitCoordinator coordinator = CreateCoordinator(RegistryWith(handler), provider);

        CommitBatchResult batch = CommitCommand(coordinator, Tick, command);

        CommandResult result = Assert.Single(batch.Results);
        Assert.False(result.Accepted);
        Assert.Equal(ErrorCode.ValidationFailed, result.ErrorCode);
        Assert.Equal(0, handler.CallCount);
        Assert.Empty(batch.PublishedEvents);
    }

    [Fact]
    public void Commit_EnvelopeSchemaMismatch_ReturnsSchemaMismatch()
    {
        TestCommand command = Command(1);
        StubHandler<TestCommand> handler = new();
        CommitCoordinator coordinator = CreateCoordinator(
            RegistryWith(handler),
            ProviderFor(Envelope(command.Id, schema: OtherSchema)));

        CommitBatchResult batch = CommitCommand(coordinator, Tick, command);

        CommandResult result = Assert.Single(batch.Results);
        Assert.False(result.Accepted);
        Assert.Equal(ErrorCode.SchemaMismatch, result.ErrorCode);
        Assert.Equal(0, handler.CallCount);
        Assert.Empty(batch.PublishedEvents);
    }

    [Fact]
    public void Commit_EnvelopeBlankIssuer_ReturnsValidationFailed()
    {
        TestCommand command = Command(1);
        StubHandler<TestCommand> handler = new();
        CommitCoordinator coordinator = CreateCoordinator(
            RegistryWith(handler),
            ProviderFor(Envelope(command.Id, issuerId: "   ")));

        CommitBatchResult batch = CommitCommand(coordinator, Tick, command);

        CommandResult result = Assert.Single(batch.Results);
        Assert.False(result.Accepted);
        Assert.Equal(ErrorCode.ValidationFailed, result.ErrorCode);
        Assert.Equal(0, handler.CallCount);
    }

    [Fact]
    public void Commit_EnvelopeBlankIdempotencyKey_ReturnsValidationFailed()
    {
        TestCommand command = Command(1);
        StubHandler<TestCommand> handler = new();
        CommitCoordinator coordinator = CreateCoordinator(
            RegistryWith(handler),
            ProviderFor(Envelope(command.Id, idempotencyKey: new IdempotencyKey(" "))));

        CommitBatchResult batch = CommitCommand(coordinator, Tick, command);

        CommandResult result = Assert.Single(batch.Results);
        Assert.False(result.Accepted);
        Assert.Equal(ErrorCode.ValidationFailed, result.ErrorCode);
        Assert.Equal(0, handler.CallCount);
    }

    [Fact]
    public void Commit_EnvelopeEmptyCausality_ReturnsValidationFailed()
    {
        TestCommand command = Command(1);
        StubHandler<TestCommand> handler = new();
        CommitCoordinator coordinator = CreateCoordinator(
            RegistryWith(handler),
            ProviderFor(Envelope(command.Id, causality: new CausalityId(default))));

        CommitBatchResult batch = CommitCommand(coordinator, Tick, command);

        CommandResult result = Assert.Single(batch.Results);
        Assert.False(result.Accepted);
        Assert.Equal(ErrorCode.ValidationFailed, result.ErrorCode);
        Assert.Equal(0, handler.CallCount);
    }

    [Fact]
    public void Commit_HandlerThrowsWithCoreInvariantPolicy_RejectsAndContinuesNextCommand()
    {
        TestCommand throwingCommand = Command(1);
        TestCommand nextCommand = Command(2);
        EventEnvelope nextEvent = Event(20);
        StubHandler<TestCommand> handler = new((command, _) =>
        {
            if (command.Id == throwingCommand.Id)
            {
                throw new InvalidOperationException("boom");
            }

            return Accepted(command.Id, 2, new[] { nextEvent });
        });
        CommitCoordinator coordinator = CreateCoordinator(
            RegistryWith(handler),
            ProviderFor(Envelope(throwingCommand.Id), Envelope(nextCommand.Id)));
        IntentBuffer buffer = BufferWith(ProcessorA, 0, throwingCommand, nextCommand);

        CommitBatchResult batch = coordinator.Commit(Tick, new[] { buffer });

        Assert.Equal(2, batch.Results.Count);
        CommandResult failed = batch.Results[0];
        CommandResult succeeded = batch.Results[1];
        Assert.False(failed.Accepted);
        Assert.Equal(ErrorCode.CoreInvariantViolation, failed.ErrorCode);
        Assert.Contains("InvalidOperationException", failed.Reason, StringComparison.Ordinal);
        Assert.Contains("boom", failed.Reason, StringComparison.Ordinal);
        Assert.True(succeeded.Accepted);
        Assert.Equal(1, batch.AcceptedCount);
        Assert.Equal(1, batch.RejectedCount);
        Assert.Equal(new[] { nextEvent.Id }, batch.PublishedEvents.ToArray());
        Assert.Equal(2, handler.CallCount);
    }

    [Fact]
    public void Commit_HandlerThrowsWithInternalErrorPolicy_ReturnsInternalError()
    {
        TestCommand command = Command(1);
        StubHandler<TestCommand> handler = new((_, _) => throw new InvalidOperationException("handler failure"));
        CommitCoordinator coordinator = CreateCoordinator(
            RegistryWith(handler),
            ProviderFor(Envelope(command.Id)),
            options: new CommitCoordinatorOptions
            {
                HandlerExceptionPolicy = HandlerExceptionPolicy.InternalError,
            });

        CommitBatchResult batch = CommitCommand(coordinator, Tick, command);

        CommandResult result = Assert.Single(batch.Results);
        Assert.False(result.Accepted);
        Assert.Equal(ErrorCode.InternalError, result.ErrorCode);
        Assert.Contains("handler failure", result.Reason, StringComparison.Ordinal);
        Assert.Empty(batch.PublishedEvents);
        Assert.Equal(1, handler.CallCount);
    }

    [Fact]
    public void Commit_CommandsExceedBudget_RejectsOverBudgetCommands()
    {
        TestCommand first = Command(1);
        TestCommand second = Command(2);
        TestCommand third = Command(3);
        EventEnvelope firstEvent = Event(20);
        EventEnvelope secondEvent = Event(21);
        StubHandler<TestCommand> handler = new((command, _) =>
        {
            EventEnvelope eventEnvelope = command.Id == first.Id ? firstEvent : secondEvent;
            return Accepted(command.Id, 2, new[] { eventEnvelope });
        });
        CommitCoordinator coordinator = CreateCoordinator(
            RegistryWith(handler),
            ProviderFor(Envelope(first.Id), Envelope(second.Id), Envelope(third.Id)),
            options: new CommitCoordinatorOptions { MaxCommands = 2 });
        IntentBuffer buffer = BufferWith(ProcessorA, 0, first, second, third);

        CommitBatchResult batch = coordinator.Commit(Tick, new[] { buffer });

        Assert.Equal(3, batch.Results.Count);
        Assert.Equal(2, batch.AcceptedCount);
        Assert.Equal(1, batch.RejectedCount);
        Assert.True(batch.Results[0].Accepted);
        Assert.True(batch.Results[1].Accepted);
        CommandResult overBudget = batch.Results[2];
        Assert.False(overBudget.Accepted);
        Assert.Equal(third.Id, overBudget.CommandId);
        Assert.Equal(ErrorCode.BudgetExceeded, overBudget.ErrorCode);
        Assert.Equal(
            new[] { firstEvent.Id, secondEvent.Id },
            batch.PublishedEvents.ToArray());
        Assert.Equal(2, handler.CallCount);
    }

    [Fact]
    public void Commit_SameCommandIdRepeated_ReturnsCachedResultWithoutReexecutingHandler()
    {
        TestCommand command = Command(1);
        EventEnvelope eventEnvelope = Event(20);
        StubHandler<TestCommand> handler = new((c, _) => Accepted(c.Id, 2, new[] { eventEnvelope }));
        CommitCoordinator coordinator = CreateCoordinator(
            RegistryWith(handler),
            ProviderFor(Envelope(command.Id)));

        CommitBatchResult firstBatch = CommitCommand(coordinator, Tick, command);
        CommitBatchResult replayBatch = CommitCommand(coordinator, Tick, command);

        Assert.Equal(1, firstBatch.AcceptedCount);
        Assert.Equal(new[] { eventEnvelope.Id }, firstBatch.PublishedEvents.ToArray());
        CommandResult replay = Assert.Single(replayBatch.Results);
        Assert.True(replay.Accepted);
        Assert.Equal(command.Id, replay.CommandId);
        Assert.Equal(2, replay.NewVersion);
        Assert.Single(replay.Events);
        Assert.Equal(1, replayBatch.AcceptedCount);
        Assert.Equal(0, replayBatch.RejectedCount);
        Assert.Empty(replayBatch.PublishedEvents);
        Assert.Equal(1, handler.CallCount);
    }

    [Fact]
    public void Commit_SameCommandIdRepeatedWithEventlessResult_ReturnsStoredResultWithoutReexecutingHandler()
    {
        TestCommand command = Command(1);
        StubHandler<TestCommand> handler = new((c, _) => Accepted(c.Id, 3));
        CommitCoordinator coordinator = CreateCoordinator(
            RegistryWith(handler),
            ProviderFor(Envelope(command.Id)));

        CommitCommand(coordinator, Tick, command);
        CommitBatchResult replayBatch = CommitCommand(coordinator, Tick, command);

        Assert.Equal(Accepted(command.Id, 3), Assert.Single(replayBatch.Results));
        Assert.Equal(1, handler.CallCount);
    }

    [Fact]
    public void Commit_DifferentCommandIdSameIdempotencyKey_ReturnsCachedResultWithoutReexecutingHandler()
    {
        TestCommand first = Command(1);
        TestCommand second = Command(2);
        IdempotencyKey sharedKey = new("shared-key");
        EventEnvelope eventEnvelope = Event(20);
        StubHandler<TestCommand> handler = new((c, _) => Accepted(c.Id, 2, new[] { eventEnvelope }));
        TestEnvelopeProvider provider = ProviderFor(
            Envelope(first.Id, idempotencyKey: sharedKey),
            Envelope(second.Id, idempotencyKey: sharedKey));
        CommitCoordinator coordinator = CreateCoordinator(RegistryWith(handler), provider);

        CommitBatchResult firstBatch = CommitCommand(coordinator, Tick, first);
        CommitBatchResult replayBatch = CommitCommand(coordinator, Tick, second);

        Assert.Equal(1, firstBatch.AcceptedCount);
        CommandResult cached = Assert.Single(replayBatch.Results);
        Assert.True(cached.Accepted);
        Assert.Equal(first.Id, cached.CommandId);
        Assert.Equal(2, cached.NewVersion);
        Assert.Empty(replayBatch.PublishedEvents);
        Assert.Equal(1, handler.CallCount);
    }

    [Fact]
    public void Commit_DifferentIdempotencyKeySameCommandId_ReturnsCachedResultWithoutReexecutingHandler()
    {
        TestCommand command = Command(1);
        EventEnvelope eventEnvelope = Event(20);
        StubHandler<TestCommand> handler = new((c, _) => Accepted(c.Id, 2, new[] { eventEnvelope }));
        TestEnvelopeProvider provider = ProviderFor(
            Envelope(command.Id, idempotencyKey: new IdempotencyKey("first-key")));
        CommitCoordinator coordinator = CreateCoordinator(RegistryWith(handler), provider);

        CommitBatchResult firstBatch = CommitCommand(coordinator, Tick, command);
        provider.With(command.Id, Envelope(command.Id, idempotencyKey: new IdempotencyKey("second-key")));
        CommitBatchResult replayBatch = CommitCommand(coordinator, Tick, command);

        Assert.Equal(1, firstBatch.AcceptedCount);
        CommandResult cached = Assert.Single(replayBatch.Results);
        Assert.True(cached.Accepted);
        Assert.Equal(command.Id, cached.CommandId);
        Assert.Equal(2, cached.NewVersion);
        Assert.Empty(replayBatch.PublishedEvents);
        Assert.Equal(1, handler.CallCount);
    }

    [Fact]
    public void Commit_RejectedCommand_IsNotCachedSoRetryExecutesHandler()
    {
        TestCommand command = Command(1);
        bool reject = true;
        StubHandler<TestCommand> handler = new((c, _) =>
            reject ? Rejected(c.Id) : Accepted(c.Id, 2));
        CommitCoordinator coordinator = CreateCoordinator(
            RegistryWith(handler),
            ProviderFor(Envelope(command.Id)));

        CommitBatchResult firstBatch = CommitCommand(coordinator, Tick, command);
        reject = false;
        CommitBatchResult retryBatch = CommitCommand(coordinator, Tick, command);

        CommandResult firstResult = Assert.Single(firstBatch.Results);
        Assert.False(firstResult.Accepted);
        Assert.Equal(ErrorCode.DomainRejected, firstResult.ErrorCode);
        Assert.Empty(firstBatch.PublishedEvents);
        CommandResult retryResult = Assert.Single(retryBatch.Results);
        Assert.True(retryResult.Accepted);
        Assert.Equal(1, retryBatch.AcceptedCount);
        Assert.Equal(2, handler.CallCount);
    }

    [Fact]
    public void Commit_RejectedHandlerResult_DoesNotPublishEventsOrPolluteOtherCommands()
    {
        TestCommand rejectedCommand = Command(1);
        TestCommand acceptedCommand = Command(2);
        EventEnvelope acceptedEvent = Event(20);
        StubHandler<TestCommand> handler = new((command, _) =>
            command.Id == rejectedCommand.Id
                ? Rejected(command.Id, ErrorCode.DomainRejected, "business rejected")
                : Accepted(command.Id, 3, new[] { acceptedEvent }));
        CommitCoordinator coordinator = CreateCoordinator(
            RegistryWith(handler),
            ProviderFor(Envelope(rejectedCommand.Id), Envelope(acceptedCommand.Id)));
        IntentBuffer buffer = BufferWith(ProcessorA, 0, rejectedCommand, acceptedCommand);

        CommitBatchResult batch = coordinator.Commit(Tick, new[] { buffer });

        Assert.Equal(2, batch.Results.Count);
        Assert.False(batch.Results[0].Accepted);
        Assert.Equal(ErrorCode.DomainRejected, batch.Results[0].ErrorCode);
        Assert.True(batch.Results[1].Accepted);
        Assert.Equal(1, batch.AcceptedCount);
        Assert.Equal(1, batch.RejectedCount);
        Assert.Equal(new[] { acceptedEvent.Id }, batch.PublishedEvents.ToArray());
    }

    [Fact]
    public void Commit_RejectedHandlerResultWithEvents_ReturnsCoreInvariantViolation()
    {
        TestCommand command = Command(1);
        EventEnvelope forbiddenEvent = Event(20);
        StubHandler<TestCommand> handler = new((c, _) =>
            Rejected(c.Id, ErrorCode.DomainRejected, "rejected with event", new[] { forbiddenEvent }));
        CommitCoordinator coordinator = CreateCoordinator(
            RegistryWith(handler),
            ProviderFor(Envelope(command.Id)));

        CommitBatchResult batch = CommitCommand(coordinator, Tick, command);

        CommandResult result = Assert.Single(batch.Results);
        Assert.False(result.Accepted);
        Assert.Equal(ErrorCode.CoreInvariantViolation, result.ErrorCode);
        Assert.Contains("must not carry events", result.Reason, StringComparison.Ordinal);
        Assert.Empty(result.Events);
        Assert.Empty(batch.PublishedEvents);
    }

    [Fact]
    public void Commit_HandlerResultCommandIdMismatch_ReturnsCoreInvariantViolation()
    {
        TestCommand command = Command(1);
        StubHandler<TestCommand> handler = new((_, _) => Accepted(Id(99), 2, new[] { Event(20) }));
        CommitCoordinator coordinator = CreateCoordinator(
            RegistryWith(handler),
            ProviderFor(Envelope(command.Id)));

        CommitBatchResult batch = CommitCommand(coordinator, Tick, command);

        CommandResult result = Assert.Single(batch.Results);
        Assert.False(result.Accepted);
        Assert.Equal(ErrorCode.CoreInvariantViolation, result.ErrorCode);
        Assert.Empty(batch.PublishedEvents);
    }

    [Fact]
    public void Commit_PreloadedIdempotencyCache_ReturnsCachedResultWithoutInvokingHandler()
    {
        TestCommand command = Command(1);
        CommandResult cached = Accepted(command.Id, 9);
        PreloadedIdempotencyCache cache = new PreloadedIdempotencyCache().With(cached);
        StubHandler<TestCommand> handler = new();
        CommitCoordinator coordinator = CreateCoordinator(
            RegistryWith(handler),
            ProviderFor(Envelope(command.Id)),
            cache: cache);

        CommitBatchResult batch = CommitCommand(coordinator, Tick, command);

        CommandResult result = Assert.Single(batch.Results);
        Assert.Same(cached, result);
        Assert.Equal(9, result.NewVersion);
        Assert.Equal(1, batch.AcceptedCount);
        Assert.Empty(batch.PublishedEvents);
        Assert.Equal(0, handler.CallCount);
    }

    [Fact]
    public void Commit_NoBuffers_ReturnsEmptyBatchResult()
    {
        CommitCoordinator coordinator = CreateCoordinator(
            new CommandHandlerRegistry(),
            new TestEnvelopeProvider());

        CommitBatchResult batch = coordinator.Commit(7, Array.Empty<IntentBuffer>());

        Assert.Equal(7, batch.Tick);
        Assert.Equal(0, batch.AcceptedCount);
        Assert.Equal(0, batch.RejectedCount);
        Assert.Empty(batch.Results);
        Assert.Empty(batch.PublishedEvents);
    }

    [Fact]
    public void Commit_EmptyBuffer_ReturnsEmptyBatchResultAndFreezesBuffer()
    {
        CommitCoordinator coordinator = CreateCoordinator(
            new CommandHandlerRegistry(),
            new TestEnvelopeProvider());
        IntentBuffer buffer = new(ProcessorA, 0);

        CommitBatchResult batch = coordinator.Commit(Tick, new[] { buffer });

        Assert.Empty(batch.Results);
        Assert.Equal(0, buffer.Count);
        Result<Unit> addAfterCommit = buffer.Add(Command(1));
        Assert.False(addAfterCommit.IsSuccess);
        Assert.Equal(ErrorCode.InvalidState, addAfterCommit.Error.Code);
    }

    [Fact]
    public void Commit_ValidCommand_FreezesIntentBuffer()
    {
        TestCommand command = Command(1);
        StubHandler<TestCommand> handler = new();
        CommitCoordinator coordinator = CreateCoordinator(
            RegistryWith(handler),
            ProviderFor(Envelope(command.Id)));
        IntentBuffer buffer = BufferWith(ProcessorA, 0, command);

        CommitBatchResult batch = coordinator.Commit(Tick, new[] { buffer });

        Assert.Equal(1, batch.AcceptedCount);
        Result<Unit> addAfterCommit = buffer.Add(Command(2));
        Assert.False(addAfterCommit.IsSuccess);
        Assert.Equal(ErrorCode.InvalidState, addAfterCommit.Error.Code);
        Assert.Equal(1, buffer.Count);
    }

    [Fact]
    public void CommitCoordinator_EmptyWorldId_ThrowsArgumentException()
    {
        Assert.Throws<ArgumentException>(() =>
            new CommitCoordinator(default, new CommandHandlerRegistry(), new TestEnvelopeProvider()));
    }

    [Fact]
    public void CommitCoordinator_NullHandlers_ThrowsArgumentNullException()
    {
        Assert.Throws<ArgumentNullException>(() =>
            new CommitCoordinator(WorldA, null!, new TestEnvelopeProvider()));
    }

    [Fact]
    public void CommitCoordinator_NullEnvelopes_ThrowsArgumentNullException()
    {
        Assert.Throws<ArgumentNullException>(() =>
            new CommitCoordinator(WorldA, new CommandHandlerRegistry(), null!));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void CommitCoordinator_NonPositiveMaxCommands_ThrowsArgumentOutOfRangeException(int maxCommands)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new CommitCoordinator(
                WorldA,
                new CommandHandlerRegistry(),
                new TestEnvelopeProvider(),
                options: new CommitCoordinatorOptions { MaxCommands = maxCommands }));
    }

    [Fact]
    public void CommitCoordinator_NegativeCommitPhaseOrdinal_ThrowsArgumentOutOfRangeException()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new CommitCoordinator(
                WorldA,
                new CommandHandlerRegistry(),
                new TestEnvelopeProvider(),
                options: new CommitCoordinatorOptions { CommitPhaseOrdinal = -1 }));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void CommitCoordinator_NonPositiveIdempotencyRetentionTicks_ThrowsArgumentOutOfRangeException(
        int retentionTicks)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new CommitCoordinator(
                WorldA,
                new CommandHandlerRegistry(),
                new TestEnvelopeProvider(),
                options: new CommitCoordinatorOptions { IdempotencyRetentionTicks = retentionTicks }));
    }

    [Fact]
    public void Commit_NullBufferList_ThrowsArgumentNullException()
    {
        CommitCoordinator coordinator = CreateCoordinator(
            new CommandHandlerRegistry(),
            new TestEnvelopeProvider());

        Assert.Throws<ArgumentNullException>(() => coordinator.Commit(Tick, null!));
    }

    [Fact]
    public void Commit_BufferListContainsNull_ThrowsArgumentException()
    {
        CommitCoordinator coordinator = CreateCoordinator(
            new CommandHandlerRegistry(),
            new TestEnvelopeProvider());

        Assert.Throws<ArgumentException>(() =>
            coordinator.Commit(Tick, new IntentBuffer[] { null! }));
    }

    [Fact]
    public void Commit_SameBufferListedTwice_ThrowsArgumentException()
    {
        CommitCoordinator coordinator = CreateCoordinator(
            RegistryWith(new StubHandler<TestCommand>()),
            ProviderFor(Envelope(Id(1))));
        IntentBuffer buffer = BufferWith(ProcessorA, 0, Command(1));

        Assert.Throws<ArgumentException>(() => coordinator.Commit(Tick, new[] { buffer, buffer }));
    }

    [Fact]
    public void Commit_TwoBuffersSharingProcessorAndPartition_ThrowsArgumentException()
    {
        CommitCoordinator coordinator = CreateCoordinator(
            RegistryWith(new StubHandler<TestCommand>()),
            ProviderFor(Envelope(Id(1)), Envelope(Id(2))));
        IntentBuffer first = BufferWith(SharedProcessor, 2, Command(1));
        IntentBuffer second = BufferWith(SharedProcessor, 2, Command(2));

        Assert.Throws<ArgumentException>(() => coordinator.Commit(Tick, new[] { first, second }));
    }

    [Fact]
    public void Commit_MoreBuffersThanPairwiseLimitWithDuplicateIdentity_ThrowsArgumentException()
    {
        CommitCoordinator coordinator = CreateCoordinator(
            new CommandHandlerRegistry(),
            new TestEnvelopeProvider());
        List<IntentBuffer> buffers = new();
        for (int index = 0; index < 16; index++)
        {
            buffers.Add(new IntentBuffer("proc.bulk." + index, 0));
        }

        buffers.Add(new IntentBuffer("proc.bulk.0", 0));

        Assert.Throws<ArgumentException>(() => coordinator.Commit(Tick, buffers));
    }

    [Fact]
    public void Commit_MoreBuffersThanPairwiseLimit_OrdersResultsByProcessor()
    {
        const int bufferCount = 17;
        StubHandler<TestCommand> handler = new();
        TestEnvelopeProvider provider = new();
        List<IntentBuffer> buffers = new();
        for (int index = bufferCount - 1; index >= 0; index--)
        {
            TestCommand command = Command((ulong)(index + 1));
            provider.With(command.Id, Envelope(command.Id));
            buffers.Add(BufferWith(string.Create(CultureInfo.InvariantCulture, $"proc.bulk.{index:D2}"), 0, command));
        }

        CommitBatchResult batch = CreateCoordinator(RegistryWith(handler), provider).Commit(Tick, buffers);

        Assert.Equal(
            Enumerable.Range(1, bufferCount).Select(index => Id((ulong)index)).ToArray(),
            batch.Results.Select(result => result.CommandId).ToArray());
    }

    [Fact]
    public void Commit_SingleBufferWithManyCommands_PreservesLocalSequenceOrder()
    {
        const int commandCount = 100;
        StubHandler<TestCommand> handler = new();
        TestEnvelopeProvider provider = new();
        List<TestCommand> commands = new();
        for (int index = 0; index < commandCount; index++)
        {
            TestCommand command = Command((ulong)(index + 1));
            provider.With(command.Id, Envelope(command.Id));
            commands.Add(command);
        }

        CommitBatchResult batch = CreateCoordinator(RegistryWith(handler), provider).Commit(
            Tick,
            new[] { BufferWith(ProcessorA, 0, commands.ToArray()) });

        Assert.Equal(
            commands.Select(command => command.Id).ToArray(),
            batch.Results.Select(result => result.CommandId).ToArray());
    }

    [Fact]
    public void Commit_CommandsWithDifferentIssuers_ReceiveTheirOwnEnvelopeContext()
    {
        TestCommand first = Command(1);
        TestCommand second = Command(2);
        CausalityId secondCausality = new(new StableId(90, 2));
        StubHandler<TestCommand> handler = new();
        CommitCoordinator coordinator = CreateCoordinator(
            RegistryWith(handler),
            ProviderFor(
                Envelope(first.Id, issuerId: "issuer.first"),
                Envelope(second.Id, issuerId: "issuer.second", causality: secondCausality)));
        IntentBuffer buffer = BufferWith(ProcessorA, 0, first, second);

        CommitBatchResult batch = coordinator.Commit(Tick, new[] { buffer });

        Assert.Equal(2, batch.AcceptedCount);
        Assert.Equal(
            new[]
            {
                new CommandContext(WorldA, Tick, "issuer.first", DefaultCausality, true),
                new CommandContext(WorldA, Tick, "issuer.second", secondCausality, true),
            },
            handler.ObservedContexts.ToArray());
    }

    [Fact]
    public void Commit_CommandsWithSameEnvelopeMetadata_ReceiveEquivalentContexts()
    {
        TestCommand first = Command(1);
        TestCommand second = Command(2);
        StubHandler<TestCommand> handler = new();
        CommitCoordinator coordinator = CreateCoordinator(
            RegistryWith(handler),
            ProviderFor(Envelope(first.Id), Envelope(second.Id)));
        CommandContext expected = new(WorldA, Tick, Issuer, DefaultCausality, true);

        CommitBatchResult batch = coordinator.Commit(Tick, new[] { BufferWith(ProcessorA, 0, first, second) });

        Assert.Equal(2, batch.AcceptedCount);
        Assert.All(handler.ObservedContexts, context => Assert.Equal(expected, context));
    }

    [Fact]
    public void Commit_CommandOnLaterTick_ReceivesContextOfThatTick()
    {
        TestCommand first = Command(1);
        TestCommand second = Command(2);
        StubHandler<TestCommand> handler = new();
        CommitCoordinator coordinator = CreateCoordinator(
            RegistryWith(handler),
            ProviderFor(Envelope(first.Id, targetTick: Tick), Envelope(second.Id, targetTick: Tick + 1)));

        coordinator.Commit(Tick, new[] { BufferWith(ProcessorA, 0, first) });
        CommitBatchResult laterBatch = coordinator.Commit(Tick + 1, new[] { BufferWith(ProcessorA, 0, second) });

        Assert.Equal(1, laterBatch.AcceptedCount);
        Assert.Equal(new CommandContext(WorldA, Tick + 1, Issuer, DefaultCausality, true), handler.ObservedContexts[1]);
    }

    [Fact]
    public void Commit_SameCommandWithEnvelopeForLaterTick_ExecutesHandlerAgain()
    {
        TestCommand command = Command(1);
        StubHandler<TestCommand> handler = new();
        TestEnvelopeProvider provider = ProviderFor(Envelope(command.Id));
        CommitCoordinator coordinator = CreateCoordinator(RegistryWith(handler), provider);

        CommitOnConsecutiveTicks(coordinator, provider, command, retargetEnvelopeForLaterTick: true);

        Assert.Equal(2, handler.CallCount);
    }

    [Fact]
    public void Commit_SameCommandWithEnvelopeForLaterTick_PublishesEventsAgain()
    {
        TestCommand command = Command(1);
        EventEnvelope eventEnvelope = Event(20);
        StubHandler<TestCommand> handler = new((c, _) => Accepted(c.Id, 2, new[] { eventEnvelope }));
        TestEnvelopeProvider provider = ProviderFor(Envelope(command.Id));
        CommitCoordinator coordinator = CreateCoordinator(RegistryWith(handler), provider);

        (_, CommitBatchResult laterBatch) = CommitOnConsecutiveTicks(
            coordinator, provider, command, retargetEnvelopeForLaterTick: true);

        Assert.Equal(new[] { eventEnvelope.Id }, laterBatch.PublishedEvents.ToArray());
    }

    [Fact]
    public void Commit_SameCommandWithOriginalEnvelopeOnLaterTick_RejectsAsStaleWithoutReexecutingHandler()
    {
        TestCommand command = Command(1);
        StubHandler<TestCommand> handler = new();
        TestEnvelopeProvider provider = ProviderFor(Envelope(command.Id));
        CommitCoordinator coordinator = CreateCoordinator(RegistryWith(handler), provider);

        (_, CommitBatchResult laterBatch) = CommitOnConsecutiveTicks(
            coordinator, provider, command, retargetEnvelopeForLaterTick: false);

        CommandResult later = Assert.Single(laterBatch.Results);
        Assert.Equal(ErrorCode.ValidationFailed, later.ErrorCode);
        Assert.Equal(1, handler.CallCount);
        Assert.Empty(laterBatch.PublishedEvents);
    }

    [Fact]
    public void Commit_SameIdempotencyKeyOnLaterTick_ExecutesHandlerForTheNewCommand()
    {
        TestCommand first = Command(1);
        TestCommand second = Command(2);
        IdempotencyKey sharedKey = new("shared-key");
        StubHandler<TestCommand> handler = new();
        TestEnvelopeProvider provider = ProviderFor(
            Envelope(first.Id, idempotencyKey: sharedKey),
            Envelope(second.Id, idempotencyKey: sharedKey, targetTick: Tick + 1));
        CommitCoordinator coordinator = CreateCoordinator(RegistryWith(handler), provider);

        CommitCommand(coordinator, Tick, first);
        CommitBatchResult laterBatch = CommitCommand(coordinator, Tick + 1, second);

        Assert.Equal(second.Id, Assert.Single(laterBatch.Results).CommandId);
    }

    [Fact]
    public void Commit_SameCommandOnNextTickWithTwoTickWindow_ReturnsCachedResultWithoutReexecutingHandler()
    {
        TestCommand command = Command(1);
        StubHandler<TestCommand> handler = new();
        TestEnvelopeProvider provider = ProviderFor(Envelope(command.Id));
        CommitCoordinator coordinator = CreateCoordinator(
            RegistryWith(handler),
            provider,
            options: new CommitCoordinatorOptions { IdempotencyRetentionTicks = 2 });

        CommitOnConsecutiveTicks(coordinator, provider, command, retargetEnvelopeForLaterTick: true);

        Assert.Equal(1, handler.CallCount);
    }

    [Fact]
    public void Commit_SameCommandTwoTicksLaterWithTwoTickWindow_ExecutesHandlerAgain()
    {
        TestCommand command = Command(1);
        StubHandler<TestCommand> handler = new();
        TestEnvelopeProvider provider = ProviderFor(Envelope(command.Id));
        CommitCoordinator coordinator = CreateCoordinator(
            RegistryWith(handler),
            provider,
            options: new CommitCoordinatorOptions { IdempotencyRetentionTicks = 2 });

        CommitCommand(coordinator, Tick, command);
        provider.With(command.Id, Envelope(command.Id, targetTick: Tick + 2));
        CommitCommand(coordinator, Tick + 2, command);

        Assert.Equal(2, handler.CallCount);
    }

    [Fact]
    public void Commit_SameCommandOnLaterTickWithInjectedCache_KeepsCachedResultWithoutReexecutingHandler()
    {
        TestCommand command = Command(1);
        StubHandler<TestCommand> handler = new();
        TestEnvelopeProvider provider = ProviderFor(Envelope(command.Id));
        CommitCoordinator coordinator = CreateCoordinator(
            RegistryWith(handler),
            provider,
            cache: new PreloadedIdempotencyCache());

        CommitOnConsecutiveTicks(coordinator, provider, command, retargetEnvelopeForLaterTick: true);

        Assert.Equal(1, handler.CallCount);
    }

    [Fact]
    public void Commit_EveryCommitIncludingEmptyBatch_ReportsItsTickToTickBoundedCache()
    {
        TickRecordingCache cache = new();
        CommitCoordinator coordinator = CreateCoordinator(
            RegistryWith(new StubHandler<TestCommand>()),
            ProviderFor(Envelope(Id(1))),
            cache: cache);

        CommitCommand(coordinator, Tick, Command(1));
        coordinator.Commit(Tick + 1, Array.Empty<IntentBuffer>());

        Assert.Equal(new long[] { Tick, Tick + 1 }, cache.ReportedTicks.ToArray());
    }

    private static (CommitBatchResult FirstBatch, CommitBatchResult LaterBatch) CommitOnConsecutiveTicks(
        CommitCoordinator coordinator,
        TestEnvelopeProvider provider,
        ICommand command,
        bool retargetEnvelopeForLaterTick)
    {
        CommitBatchResult firstBatch = CommitCommand(coordinator, Tick, command);
        if (retargetEnvelopeForLaterTick)
        {
            provider.With(command.Id, Envelope(command.Id, targetTick: Tick + 1));
        }

        return (firstBatch, CommitCommand(coordinator, Tick + 1, command));
    }

    private static CommitBatchResult RunMultiBufferCommit(
        bool reverseBufferList,
        out IReadOnlyList<CommandId> executedOrder)
    {
        TestCommand firstA = Command(1);
        TestCommand secondA = Command(2);
        TestCommand firstB = Command(3);
        TestCommand secondB = Command(4);
        StubHandler<TestCommand> handler = new();
        TestEnvelopeProvider provider = ProviderFor(
            Envelope(firstA.Id),
            Envelope(secondA.Id),
            Envelope(firstB.Id),
            Envelope(secondB.Id));
        CommitCoordinator coordinator = CreateCoordinator(RegistryWith(handler), provider);
        IntentBuffer bufferA = BufferWith(ProcessorA, 0, firstA, secondA);
        IntentBuffer bufferB = BufferWith(ProcessorB, 0, firstB, secondB);
        IntentBuffer[] buffers = reverseBufferList
            ? new[] { bufferB, bufferA }
            : new[] { bufferA, bufferB };

        CommitBatchResult batch = coordinator.Commit(Tick, buffers);
        executedOrder = handler.ExecutedCommands.Select(command => command.Id).ToArray();
        return batch;
    }

    private static CommitCoordinator CreateCoordinator(
        CommandHandlerRegistry registry,
        ICommandEnvelopeProvider provider,
        ICommandIdempotencyCache? cache = null,
        ICommandVersionSource? versionSource = null,
        CommitCoordinatorOptions? options = null)
    {
        return new CommitCoordinator(WorldA, registry, provider, cache, versionSource, options);
    }

    private static CommandHandlerRegistry RegistryWith(
        ICommandHandler<TestCommand> handler,
        SchemaId? schema = null,
        int schemaVersion = 1)
    {
        CommandHandlerRegistry registry = new();
        Result<Unit> registration = registry.Register(schema ?? CommandSchema, schemaVersion, handler);
        Assert.True(registration.IsSuccess, registration.Error.Message);
        return registry;
    }

    private static CommitBatchResult CommitCommand(
        CommitCoordinator coordinator,
        long tick,
        ICommand command,
        string processorId = ProcessorA,
        int partitionId = 0)
    {
        IntentBuffer buffer = BufferWith(processorId, partitionId, command);
        return coordinator.Commit(tick, new[] { buffer });
    }

    private static IntentBuffer BufferWith(string processorId, int partitionId, params ICommand[] commands)
    {
        IntentBuffer buffer = new(processorId, partitionId);
        foreach (ICommand command in commands)
        {
            Result<Unit> result = buffer.Add(command);
            Assert.True(result.IsSuccess, result.Error.Message);
        }

        return buffer;
    }

    private static TestCommand Command(
        ulong low,
        long? expectedVersion = null,
        SchemaId? schema = null,
        int schemaVersion = 1)
    {
        return new TestCommand(Id(low), schema ?? CommandSchema, schemaVersion, expectedVersion);
    }

    private static CommandId Id(ulong low) => new(new StableId(1, low));

    private static TestEnvelopeProvider ProviderFor(params CommandEnvelope[] envelopes)
    {
        TestEnvelopeProvider provider = new();
        foreach (CommandEnvelope envelope in envelopes)
        {
            provider.With(envelope.CommandId, envelope);
        }

        return provider;
    }

    private static CommandEnvelope Envelope(
        CommandId commandId,
        WorldId? world = null,
        long targetTick = Tick,
        string issuerId = Issuer,
        IdempotencyKey? idempotencyKey = null,
        long? expectedVersion = null,
        CausalityId? causality = null,
        SchemaId? schema = null,
        int schemaVersion = 1,
        byte[]? payload = null)
    {
        return new CommandEnvelope(
            commandId,
            world ?? WorldA,
            targetTick,
            issuerId,
            idempotencyKey ?? new IdempotencyKey("key-" + commandId.Value.Low),
            expectedVersion,
            causality ?? DefaultCausality,
            schema ?? CommandSchema,
            schemaVersion,
            payload ?? Array.Empty<byte>());
    }

    private static EventEnvelope Event(ulong low)
    {
        return new EventEnvelope(
            new EventId(new StableId(2, low)),
            new EventTypeId("gsr.test.event"),
            WorldA,
            Tick,
            new TimeDomainId("gsr.time.game"),
            0,
            null,
            DefaultCausality,
            null,
            0,
            (uint)low,
            new SchemaId("gsr.test.event"),
            1,
            Array.Empty<byte>());
    }

    private static CommandResult Accepted(
        CommandId commandId,
        long? newVersion = 1,
        IReadOnlyList<EventEnvelope>? events = null)
    {
        return new CommandResult(
            commandId,
            true,
            ErrorCode.None,
            null,
            newVersion,
            events ?? Array.Empty<EventEnvelope>());
    }

    private static CommandResult Rejected(
        CommandId commandId,
        ErrorCode errorCode = ErrorCode.DomainRejected,
        string reason = "rejected",
        IReadOnlyList<EventEnvelope>? events = null)
    {
        return new CommandResult(
            commandId,
            false,
            errorCode,
            reason,
            null,
            events ?? Array.Empty<EventEnvelope>());
    }

    private sealed record TestCommand(
        CommandId Id,
        SchemaId Schema,
        int SchemaVersion,
        long? ExpectedVersion) : ICommand;

    private sealed record OtherCommand(
        CommandId Id,
        SchemaId Schema,
        int SchemaVersion) : ICommand;

    private sealed class StubHandler<TCommand> : ICommandHandler<TCommand> where TCommand : ICommand
    {
        private readonly Func<TCommand, CommandContext, CommandResult> _handler;

        public StubHandler(Func<TCommand, CommandContext, CommandResult>? handler = null)
        {
            _handler = handler ?? ((command, _) => Accepted(command.Id));
        }

        public int CallCount { get; private set; }

        public List<TCommand> ExecutedCommands { get; } = new();

        public List<CommandContext> ObservedContexts { get; } = new();

        public CommandResult Handle(in TCommand command, in CommandContext context)
        {
            CallCount++;
            ExecutedCommands.Add(command);
            ObservedContexts.Add(context);
            return _handler(command, context);
        }
    }

    private sealed class TestEnvelopeProvider : ICommandEnvelopeProvider
    {
        private readonly Dictionary<CommandId, CommandEnvelope> _envelopes = new();

        public TestEnvelopeProvider With(CommandId requestedCommandId, CommandEnvelope envelope)
        {
            _envelopes[requestedCommandId] = envelope;
            return this;
        }

        public Result<CommandEnvelope> Resolve(ICommand command)
        {
            if (_envelopes.TryGetValue(command.Id, out CommandEnvelope? envelope))
            {
                return Result<CommandEnvelope>.Success(envelope);
            }

            return Result<CommandEnvelope>.Failure(new GsrError(
                ErrorCode.NotFound,
                $"No envelope registered for command 'low={command.Id.Value.Low}'."));
        }
    }

    private sealed class NullEnvelopeProvider : ICommandEnvelopeProvider
    {
        public Result<CommandEnvelope> Resolve(ICommand command)
        {
            return Result<CommandEnvelope>.Success(null!);
        }
    }

    private sealed class TestVersionSource : ICommandVersionSource
    {
        private readonly Dictionary<CommandId, long> _versions = new();

        public TestVersionSource Set(CommandId commandId, long version)
        {
            _versions[commandId] = version;
            return this;
        }

        public Result<long> GetCurrentVersion(ICommand command)
        {
            if (_versions.TryGetValue(command.Id, out long version))
            {
                return Result<long>.Success(version);
            }

            return Result<long>.Failure(new GsrError(
                ErrorCode.NotFound,
                "No current version registered for command."));
        }
    }

    private sealed class PreloadedIdempotencyCache : ICommandIdempotencyCache
    {
        private readonly Dictionary<CommandId, CommandResult> _byCommandId = new();

        public PreloadedIdempotencyCache With(CommandResult result)
        {
            _byCommandId[result.CommandId] = result;
            return this;
        }

        public bool TryGet(CommandId commandId, IdempotencyKey idempotencyKey, out CommandResult? result)
        {
            if (_byCommandId.TryGetValue(commandId, out CommandResult? cached))
            {
                result = cached;
                return true;
            }

            result = null;
            return false;
        }

        public void Store(CommandId commandId, IdempotencyKey idempotencyKey, CommandResult result)
        {
            _byCommandId[commandId] = result;
        }
    }

    private sealed class TickRecordingCache : ITickBoundedCommandIdempotencyCache
    {
        private readonly TickWindowCommandIdempotencyCache _inner = new();

        public List<long> ReportedTicks { get; } = new();

        public bool TryGet(CommandId commandId, IdempotencyKey idempotencyKey, out CommandResult? result)
        {
            return _inner.TryGet(commandId, idempotencyKey, out result);
        }

        public void Store(CommandId commandId, IdempotencyKey idempotencyKey, CommandResult result)
        {
            _inner.Store(commandId, idempotencyKey, result);
        }

        public void EvictExpired(long tick)
        {
            ReportedTicks.Add(tick);
            _inner.EvictExpired(tick);
        }
    }
}
