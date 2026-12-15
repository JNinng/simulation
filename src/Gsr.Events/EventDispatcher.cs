using Gsr.Abstractions.Commands;
using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Messages;
using Gsr.Abstractions.Results;
using Gsr.Events.Contracts;

namespace Gsr.Events.Runtime;

/// <summary>
/// Configuration for <see cref="EventDispatcher"/>. <see cref="MaxCommandProposalsPerRound"/> is the shared
/// command proposal budget for one <see cref="EventDispatcher.DispatchRound"/> call; handler contexts observe
/// the remaining budget at invocation time and sink additions consume it deterministically.
/// </summary>
public sealed record EventDispatcherOptions
{
    public int MaxCommandProposalsPerRound { get; init; } = 1024;
}

/// <summary>
/// Deterministic synchronous causal event dispatcher. Dequeues a bounded batch for one tick/causal round,
/// routes by event type to stably ordered subscribers, decodes typed payloads through
/// <see cref="IEventPayloadReader{TEvent}"/>, and invokes handlers with only an
/// <see cref="ICommandProposalSink"/> output. Handler failures and rejected proposals are isolated into typed
/// diagnostics; Required/Critical failures fail the round while Optional/Telemetry failures remain isolated.
/// Recursive dispatch from inside a handler is rejected with an explicit failure result.
/// </summary>
public sealed class EventDispatcher : IEventDispatcher
{
    /// <summary>Maximum number of causal rounds per tick; valid rounds are 0 through 7.</summary>
    public const ushort MaxCausalRounds = 8;

    private readonly EventSchemaRegistry _schemaRegistry;
    private readonly EventSubscriptionIndex _subscriptions;
    private readonly IEventQueue _queue;
    private readonly EventDispatcherOptions _options;
    private bool _isDispatching;

    public EventDispatcher(
        EventSchemaRegistry schemaRegistry,
        EventSubscriptionIndex subscriptions,
        IEventQueue queue,
        EventDispatcherOptions? options = null)
    {
        _schemaRegistry = schemaRegistry ?? throw new ArgumentNullException(nameof(schemaRegistry));
        _subscriptions = subscriptions ?? throw new ArgumentNullException(nameof(subscriptions));
        _queue = queue ?? throw new ArgumentNullException(nameof(queue));
        _options = options ?? new EventDispatcherOptions();
        if (_options.MaxCommandProposalsPerRound < 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(options),
                "Maximum command proposals per round must be non-negative.");
        }
    }

    public DispatchResult DispatchRound(long tick, ushort causalRound, int maxEvents)
    {
        if (_isDispatching)
        {
            return Failed(
                tick,
                causalRound,
                EventDispatchFailureKind.ReentrantDispatch,
                new GsrError(ErrorCode.InvalidState, "Recursive event dispatch is forbidden."));
        }

        if (causalRound >= MaxCausalRounds)
        {
            return Failed(
                tick,
                causalRound,
                EventDispatchFailureKind.CausalRoundExceeded,
                new GsrError(
                    ErrorCode.BudgetExceeded,
                    $"Causal round {causalRound} exceeds the maximum of {MaxCausalRounds} rounds (0..7)."));
        }

        if (maxEvents <= 0)
        {
            return Failed(
                tick,
                causalRound,
                EventDispatchFailureKind.InvalidMaxEvents,
                new GsrError(ErrorCode.InvalidArgument, "Maximum events per dispatch must be positive."));
        }

        _isDispatching = true;
        try
        {
            IReadOnlyList<EventEnvelope> batch = _queue.DequeueBatch(maxEvents, causalRound);
            if (batch is null)
            {
                return Failed(
                    tick,
                    causalRound,
                    EventDispatchFailureKind.QueueInvariantViolation,
                    new GsrError(ErrorCode.CoreInvariantViolation, "Event queue returned a null dispatch batch."));
            }

            List<EventEnvelope> passThrough = new();
            List<ICommand> proposals = new();
            List<EventDispatchFailure> failures = new();
            BudgetCounter budget = new(_options.MaxCommandProposalsPerRound);
            int dispatchedEventCount = 0;
            int handlerInvocationCount = 0;
            bool isSuccess = true;
            ErrorCode errorCode = ErrorCode.None;
            string? errorMessage = null;

            for (int index = 0; index < batch.Count; index++)
            {
                EventEnvelope? envelope = batch[index];
                if (envelope is null)
                {
                    RecordFailure(
                        failures,
                        ref isSuccess,
                        ref errorCode,
                        ref errorMessage,
                        new EventDispatchFailure(
                            EventDispatchFailureKind.QueueInvariantViolation,
                            null,
                            null,
                            null,
                            null,
                            new GsrError(ErrorCode.CoreInvariantViolation, "Event queue batch contains a null envelope.")));
                    continue;
                }

                dispatchedEventCount++;
                Result<EventTypeDescriptor> resolved = _schemaRegistry.Resolve(envelope.Type, envelope.SchemaVersion);
                if (!resolved.IsSuccess)
                {
                    bool versionMissing = resolved.Error.Code == ErrorCode.SchemaMismatch;
                    EventRequirement unknownRequirement = versionMissing
                        ? _schemaRegistry.ResolveUnknownEventRequirement(envelope.Type)
                        : _schemaRegistry.UnknownEventRequirement;
                    if (IsPassThrough(unknownRequirement))
                    {
                        passThrough.Add(envelope);
                        continue;
                    }

                    EventDispatchFailureKind failureKind = versionMissing
                        ? EventDispatchFailureKind.SchemaMismatch
                        : EventDispatchFailureKind.UnknownRequiredEvent;
                    RecordFailure(
                        failures,
                        ref isSuccess,
                        ref errorCode,
                        ref errorMessage,
                        new EventDispatchFailure(
                            failureKind,
                            unknownRequirement,
                            envelope.Id,
                            envelope.Type,
                            null,
                            new GsrError(
                                resolved.Error.Code,
                                versionMissing
                                    ? "Required event type schema version is not registered."
                                    : "Required event type is not registered.",
                                resolved.Error.Message)));
                    continue;
                }

                EventTypeDescriptor descriptor = resolved.Value;
                if (!string.Equals(
                    descriptor.PayloadSchema.Value,
                    envelope.Schema.Value,
                    StringComparison.Ordinal))
                {
                    GsrError mismatchError = new(
                        ErrorCode.SchemaMismatch,
                        "Event envelope schema does not match the registered payload schema.",
                        $"Event type '{envelope.Type.Value}' version {envelope.SchemaVersion} expects schema " +
                        $"'{descriptor.PayloadSchema.Value}' but envelope carries '{envelope.Schema.Value}'.");
                    if (IsPassThrough(descriptor.Requirement))
                    {
                        passThrough.Add(envelope);
                    }

                    RecordFailure(
                        failures,
                        ref isSuccess,
                        ref errorCode,
                        ref errorMessage,
                        new EventDispatchFailure(
                            EventDispatchFailureKind.SchemaMismatch,
                            descriptor.Requirement,
                            envelope.Id,
                            envelope.Type,
                            null,
                            mismatchError));
                    continue;
                }

                IReadOnlyList<IEventSubscription> subscriptions =
                    _subscriptions.GetMatching(envelope.Type, envelope.SchemaVersion);
                if (subscriptions.Count == 0)
                {
                    if (IsPassThrough(descriptor.Requirement))
                    {
                        passThrough.Add(envelope);
                        continue;
                    }

                    RecordFailure(
                        failures,
                        ref isSuccess,
                        ref errorCode,
                        ref errorMessage,
                        new EventDispatchFailure(
                            EventDispatchFailureKind.MissingRequiredHandler,
                            descriptor.Requirement,
                            envelope.Id,
                            envelope.Type,
                            null,
                            new GsrError(
                                ErrorCode.NotFound,
                                "Required event has no matching handler subscription.",
                                $"Event type '{envelope.Type.Value}' version {envelope.SchemaVersion} has no " +
                                "subscriber for this schema version.")));
                    continue;
                }

                for (int subscriberIndex = 0; subscriberIndex < subscriptions.Count; subscriberIndex++)
                {
                    IEventSubscription subscription = subscriptions[subscriberIndex];
                    EventSubscriptionDescriptor subscriptionDescriptor = subscription.Descriptor;
                    EventHandlingContext context = new(
                        envelope.World,
                        tick,
                        envelope.Id,
                        envelope.TimeDomain,
                        envelope.Causality,
                        envelope.ParentEvent,
                        envelope.CausalDepth,
                        causalRound,
                        budget.Remaining);
                    HandlerProposalSink sink = new(budget);
                    SubscriptionInvocationResult outcome = subscription.Invoke(envelope, in context, sink);

                    if (!outcome.PayloadDecoded)
                    {
                        sink.Seal();
                        GsrError decodeError = NormalizeFailure(
                            outcome.DecodeError,
                            "Event payload could not be decoded.");
                        if (IsPassThrough(descriptor.Requirement))
                        {
                            passThrough.Add(envelope);
                        }

                        RecordFailure(
                            failures,
                            ref isSuccess,
                            ref errorCode,
                            ref errorMessage,
                            new EventDispatchFailure(
                                EventDispatchFailureKind.PayloadDecodeFailed,
                                descriptor.Requirement,
                                envelope.Id,
                                envelope.Type,
                                subscriptionDescriptor.SubscriberId,
                                decodeError));
                        break;
                    }

                    if (outcome.HandlerInvoked)
                    {
                        handlerInvocationCount++;
                    }

                    bool handlerSucceeded = !outcome.HandlerThrew &&
                        outcome.HandlerResult.IsSuccess &&
                        sink.RejectedError is null;

                    if (outcome.HandlerThrew)
                    {
                        RecordFailure(
                            failures,
                            ref isSuccess,
                            ref errorCode,
                            ref errorMessage,
                            new EventDispatchFailure(
                                EventDispatchFailureKind.HandlerException,
                                descriptor.Requirement,
                                envelope.Id,
                                envelope.Type,
                                subscriptionDescriptor.SubscriberId,
                                NormalizeFailure(
                                    outcome.HandlerResult.Error,
                                    "Event handler threw an exception.")));
                    }
                    else if (!outcome.HandlerResult.IsSuccess)
                    {
                        RecordFailure(
                            failures,
                            ref isSuccess,
                            ref errorCode,
                            ref errorMessage,
                            new EventDispatchFailure(
                                EventDispatchFailureKind.HandlerReturnedFailure,
                                descriptor.Requirement,
                                envelope.Id,
                                envelope.Type,
                                subscriptionDescriptor.SubscriberId,
                                NormalizeFailure(
                                    outcome.HandlerResult.Error,
                                    "Event handler returned a failure result.")));
                    }

                    if (sink.RejectedError is GsrError rejectedError)
                    {
                        RecordFailure(
                            failures,
                            ref isSuccess,
                            ref errorCode,
                            ref errorMessage,
                            new EventDispatchFailure(
                                EventDispatchFailureKind.ProposalRejected,
                                descriptor.Requirement,
                                envelope.Id,
                                envelope.Type,
                                subscriptionDescriptor.SubscriberId,
                                rejectedError));
                    }

                    sink.Seal();
                    if (handlerSucceeded)
                    {
                        proposals.AddRange(sink.Proposals);
                    }
                    else
                    {
                        budget.Refund(sink.Proposals.Count);
                    }
                }
            }

            return new DispatchResult(
                tick,
                causalRound,
                isSuccess,
                isSuccess ? ErrorCode.None : errorCode,
                isSuccess ? null : errorMessage,
                dispatchedEventCount,
                handlerInvocationCount,
                Array.AsReadOnly(passThrough.ToArray()),
                Array.AsReadOnly(proposals.ToArray()),
                Array.AsReadOnly(failures.ToArray()));
        }
        finally
        {
            _isDispatching = false;
        }
    }

    private static bool IsPassThrough(EventRequirement requirement)
    {
        return requirement is EventRequirement.Optional or EventRequirement.Telemetry;
    }

    private static void RecordFailure(
        List<EventDispatchFailure> failures,
        ref bool isSuccess,
        ref ErrorCode errorCode,
        ref string? errorMessage,
        EventDispatchFailure failure)
    {
        failures.Add(failure);
        bool fatal = failure.Requirement is null or EventRequirement.Required or EventRequirement.Critical;
        if (!fatal)
        {
            return;
        }

        if (isSuccess)
        {
            errorCode = failure.Error.Code;
            errorMessage = failure.Error.Message;
        }

        isSuccess = false;
    }

    private static GsrError NormalizeFailure(GsrError error, string fallbackMessage)
    {
        if (error.Code != ErrorCode.None)
        {
            return error;
        }

        return new GsrError(
            ErrorCode.InternalError,
            fallbackMessage,
            string.IsNullOrEmpty(error.Message) ? null : error.Message);
    }

    private static DispatchResult Failed(
        long tick,
        ushort causalRound,
        EventDispatchFailureKind kind,
        GsrError error)
    {
        EventDispatchFailure failure = new(kind, null, null, null, null, error);
        return new DispatchResult(
            tick,
            causalRound,
            false,
            error.Code,
            error.Message,
            0,
            0,
            Array.Empty<EventEnvelope>(),
            Array.Empty<ICommand>(),
            Array.AsReadOnly(new[] { failure }));
    }

    private sealed class BudgetCounter
    {
        private int _remaining;

        public BudgetCounter(int initial)
        {
            _remaining = initial;
        }

        public int Remaining => _remaining;

        public bool TryConsume()
        {
            if (_remaining <= 0)
            {
                return false;
            }

            _remaining--;
            return true;
        }

        public void Refund(int count)
        {
            if (count > 0)
            {
                _remaining += count;
            }
        }
    }

    private sealed class HandlerProposalSink : ICommandProposalSink
    {
        private readonly BudgetCounter _budget;
        private readonly List<ICommand> _proposals = new();
        private GsrError? _rejectedError;
        private bool _sealed;

        public HandlerProposalSink(BudgetCounter budget)
        {
            _budget = budget;
        }

        public IReadOnlyList<ICommand> Proposals => _proposals;

        public GsrError? RejectedError => _rejectedError;

        public Result<Unit> Add(ICommand command)
        {
            if (_sealed)
            {
                return Reject(new GsrError(
                    ErrorCode.InvalidState,
                    "Command proposal sink is closed."));
            }

            if (command is null)
            {
                return Reject(new GsrError(
                    ErrorCode.InvalidArgument,
                    "Command proposal is null."));
            }

            if (command.Id.IsEmpty)
            {
                return Reject(new GsrError(
                    ErrorCode.ValidationFailed,
                    "Command proposal has an empty command identifier."));
            }

            if (string.IsNullOrWhiteSpace(command.Schema.Value))
            {
                return Reject(new GsrError(
                    ErrorCode.ValidationFailed,
                    "Command proposal has an empty schema identifier."));
            }

            if (command.SchemaVersion <= 0)
            {
                return Reject(new GsrError(
                    ErrorCode.ValidationFailed,
                    "Command proposal schema version must be positive."));
            }

            if (!_budget.TryConsume())
            {
                return Reject(new GsrError(
                    ErrorCode.BudgetExceeded,
                    "Command proposal budget is exhausted for this dispatch round."));
            }

            _proposals.Add(command);
            return Result<Unit>.Success(Unit.Value);
        }

        public void Seal()
        {
            _sealed = true;
        }

        private Result<Unit> Reject(GsrError error)
        {
            _rejectedError ??= error;
            return Result<Unit>.Failure(error);
        }
    }
}
