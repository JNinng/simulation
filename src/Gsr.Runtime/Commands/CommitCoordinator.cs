using Gsr.Abstractions.Commands;
using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Messages;
using Gsr.Abstractions.Results;
using Gsr.Events.Contracts;
using Gsr.Scheduling.Contracts;

namespace Gsr.Runtime.Commands;

/// <summary>
/// Policy used to translate an unexpected exception thrown by a command handler into a typed rejection.
/// </summary>
public enum HandlerExceptionPolicy : byte
{
    CoreInvariantViolation = 1,
    InternalError = 2,
}

/// <summary>
/// Configuration for <see cref="CommitCoordinator"/>. <see cref="CommitPhaseOrdinal"/> defaults to the fixed
/// Commit phase ordinal (50).
/// </summary>
public sealed record CommitCoordinatorOptions
{
    public bool IsCommitAuthorized { get; init; } = true;

    public int MaxCommands { get; init; } = int.MaxValue;

    public int CommitPhaseOrdinal { get; init; } = 50;

    public HandlerExceptionPolicy HandlerExceptionPolicy { get; init; } =
        HandlerExceptionPolicy.CoreInvariantViolation;
}

/// <summary>
/// Persistent-replaceable idempotency result cache. Implementations must match either the command identifier or
/// the idempotency key and return the original accepted result.
/// </summary>
public interface ICommandIdempotencyCache
{
    bool TryGet(CommandId commandId, IdempotencyKey idempotencyKey, out CommandResult? result);

    void Store(CommandId commandId, IdempotencyKey idempotencyKey, CommandResult result);
}

/// <summary>
/// Supplies the current authoritative version for a command target so the coordinator can enforce
/// <see cref="CommandEnvelope.ExpectedVersion"/> before dispatching the handler.
/// </summary>
public interface ICommandVersionSource
{
    Result<long> GetCurrentVersion(ICommand command);
}

/// <summary>
/// Single logical commit coordinator for one World. It freezes all intent buffers, merges and sorts proposals
/// by <see cref="CommandOrderKey"/>, validates metadata, permission, schema, budget, idempotency, and expected
/// version, then dispatches each command independently to its typed handler. A rejected or failing command does
/// not prevent later commands from committing.
/// </summary>
public sealed class CommitCoordinator : ICommitCoordinator
{
    private readonly WorldId _worldId;
    private readonly CommandHandlerRegistry _handlers;
    private readonly ICommandEnvelopeProvider _envelopes;
    private readonly ICommandIdempotencyCache _idempotencyCache;
    private readonly ICommandVersionSource? _versionSource;
    private readonly CommitCoordinatorOptions _options;

    public CommitCoordinator(
        WorldId worldId,
        CommandHandlerRegistry handlers,
        ICommandEnvelopeProvider envelopes,
        ICommandIdempotencyCache? idempotencyCache = null,
        ICommandVersionSource? versionSource = null,
        CommitCoordinatorOptions? options = null)
    {
        if (worldId.IsEmpty)
        {
            throw new ArgumentException("WorldId must not be empty.", nameof(worldId));
        }

        _worldId = worldId;
        _handlers = handlers ?? throw new ArgumentNullException(nameof(handlers));
        _envelopes = envelopes ?? throw new ArgumentNullException(nameof(envelopes));
        _idempotencyCache = idempotencyCache ?? new InMemoryCommandIdempotencyCache();
        _versionSource = versionSource;
        _options = options ?? new CommitCoordinatorOptions();

        if (_options.MaxCommands <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(options), "MaxCommands must be positive.");
        }

        if (_options.CommitPhaseOrdinal < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(options), "CommitPhaseOrdinal must be non-negative.");
        }
    }

    public CommitBatchResult Commit(long tick, IReadOnlyList<IntentBuffer> buffers)
    {
        if (buffers is null)
        {
            throw new ArgumentNullException(nameof(buffers));
        }

        List<MergedCommand> merged = MergeBuffers(tick, buffers);
        merged.Sort(MergedCommandComparer.Instance);

        List<CommandResult> results = new(merged.Count);
        List<EventId> publishedEvents = new();
        int acceptedCount = 0;
        int rejectedCount = 0;

        for (int index = 0; index < merged.Count; index++)
        {
            ICommand command = merged[index].Command;
            CommandResult result;
            bool isFreshAccepted = false;

            if (index >= _options.MaxCommands)
            {
                result = Rejected(
                    command.Id,
                    ErrorCode.BudgetExceeded,
                    $"Command budget of {_options.MaxCommands} exceeded.");
            }
            else
            {
                result = ProcessCommand(tick, command, out isFreshAccepted);
                if (isFreshAccepted)
                {
                    AddEventIds(result.Events, publishedEvents);
                }
            }

            results.Add(result);
            if (result.Accepted)
            {
                acceptedCount++;
            }
            else
            {
                rejectedCount++;
            }
        }

        return new CommitBatchResult(
            tick,
            acceptedCount,
            rejectedCount,
            Array.AsReadOnly(results.ToArray()),
            Array.AsReadOnly(publishedEvents.ToArray()));
    }

    private static void AddEventIds(IReadOnlyList<EventEnvelope> events, List<EventId> destination)
    {
        for (int index = 0; index < events.Count; index++)
        {
            destination.Add(events[index].Id);
        }
    }

    private List<MergedCommand> MergeBuffers(long tick, IReadOnlyList<IntentBuffer> buffers)
    {
        List<MergedCommand> merged = new();
        for (int bufferIndex = 0; bufferIndex < buffers.Count; bufferIndex++)
        {
            IntentBuffer? buffer = buffers[bufferIndex];
            if (buffer is null)
            {
                throw new ArgumentException("Intent buffer list contains a null entry.", nameof(buffers));
            }

            IReadOnlyList<ICommand> frozen = buffer.Freeze();
            for (int localSequence = 0; localSequence < frozen.Count; localSequence++)
            {
                ICommand? command = frozen[localSequence];
                if (command is null)
                {
                    throw new InvalidOperationException("Frozen intent buffer contains a null command.");
                }

                CommandOrderKey orderKey = new(
                    tick,
                    _options.CommitPhaseOrdinal,
                    buffer.ProcessorId,
                    buffer.PartitionId,
                    localSequence,
                    command.Id);
                merged.Add(new MergedCommand(orderKey, command));
            }
        }

        return merged;
    }

    private CommandResult ProcessCommand(long tick, ICommand command, out bool isFreshAccepted)
    {
        isFreshAccepted = false;

        Result<CommandEnvelope> envelopeResult = _envelopes.Resolve(command);
        if (!envelopeResult.IsSuccess)
        {
            return RejectFromError(command.Id, envelopeResult.Error);
        }

        CommandEnvelope? envelope = envelopeResult.Value;
        if (envelope is null)
        {
            return Rejected(
                command.Id,
                ErrorCode.ValidationFailed,
                "Command envelope provider returned a null envelope.");
        }

        if (!TryValidateEnvelope(command, envelope, tick, out GsrError envelopeError))
        {
            return RejectFromError(command.Id, envelopeError);
        }

        Result<Unit> validation = _handlers.Validate(command);
        if (!validation.IsSuccess)
        {
            return RejectFromError(command.Id, validation.Error);
        }

        if (!_options.IsCommitAuthorized)
        {
            return Rejected(
                command.Id,
                ErrorCode.PermissionDenied,
                "Commit context is not authorized to execute commands.");
        }

        if (_idempotencyCache.TryGet(command.Id, envelope.IdempotencyKey, out CommandResult? cached))
        {
            if (cached is null)
            {
                return Rejected(
                    command.Id,
                    ErrorCode.CoreInvariantViolation,
                    "Idempotency cache returned a null command result.");
            }

            return cached;
        }

        if (envelope.ExpectedVersion.HasValue && _versionSource is not null)
        {
            Result<long> currentVersion = _versionSource.GetCurrentVersion(command);
            if (!currentVersion.IsSuccess)
            {
                return RejectFromError(command.Id, currentVersion.Error);
            }

            if (currentVersion.Value != envelope.ExpectedVersion.Value)
            {
                return Rejected(
                    command.Id,
                    ErrorCode.ConcurrencyConflict,
                    $"Expected version {envelope.ExpectedVersion.Value} does not match current version " +
                    $"{currentVersion.Value}.");
            }
        }

        CommandContext context = new(
            _worldId,
            tick,
            envelope.IssuerId,
            envelope.Causality,
            _options.IsCommitAuthorized);

        CommandResult? handlerResult;
        try
        {
            Result<CommandResult> dispatch = _handlers.Dispatch(command, in context);
            if (!dispatch.IsSuccess)
            {
                return RejectFromError(command.Id, dispatch.Error);
            }

            handlerResult = dispatch.Value;
        }
        catch (Exception exception)
        {
            ErrorCode errorCode = _options.HandlerExceptionPolicy == HandlerExceptionPolicy.InternalError
                ? ErrorCode.InternalError
                : ErrorCode.CoreInvariantViolation;
            return Rejected(
                command.Id,
                errorCode,
                $"{exception.GetType().Name}: {exception.Message}");
        }

        if (handlerResult is null)
        {
            return Rejected(
                command.Id,
                ErrorCode.CoreInvariantViolation,
                "Command handler returned a null result.");
        }

        if (handlerResult.CommandId != command.Id)
        {
            return Rejected(
                command.Id,
                ErrorCode.CoreInvariantViolation,
                "Command handler returned a result for a different command.");
        }

        if (handlerResult.Accepted)
        {
            if (handlerResult.Events is null)
            {
                return Rejected(
                    command.Id,
                    ErrorCode.CoreInvariantViolation,
                    "Accepted command result has a null event list.");
            }

            _idempotencyCache.Store(command.Id, envelope.IdempotencyKey, handlerResult);
            isFreshAccepted = true;
            return handlerResult;
        }

        if (handlerResult.Events is null)
        {
            return Rejected(
                command.Id,
                ErrorCode.CoreInvariantViolation,
                "Rejected command result has a null event list.");
        }

        if (handlerResult.Events.Count > 0)
        {
            return Rejected(
                command.Id,
                ErrorCode.CoreInvariantViolation,
                "Rejected command result must not carry events.");
        }

        return handlerResult;
    }

    private bool TryValidateEnvelope(
        ICommand command,
        CommandEnvelope envelope,
        long tick,
        out GsrError error)
    {
        if (envelope.CommandId != command.Id)
        {
            error = new GsrError(
                ErrorCode.ValidationFailed,
                "Command envelope identifier does not match the command identifier.");
            return false;
        }

        if (envelope.Schema != command.Schema || envelope.SchemaVersion != command.SchemaVersion)
        {
            error = new GsrError(
                ErrorCode.SchemaMismatch,
                "Command envelope schema/version does not match the command.");
            return false;
        }

        if (envelope.WorldId != _worldId)
        {
            error = new GsrError(
                ErrorCode.WrongWorld,
                "Command target world does not match this commit coordinator's world.");
            return false;
        }

        if (envelope.TargetTick < tick)
        {
            error = new GsrError(
                ErrorCode.ValidationFailed,
                "Command target tick is stale for the commit tick.",
                $"TargetTick {envelope.TargetTick}; commit tick {tick}.");
            return false;
        }

        if (envelope.TargetTick > tick)
        {
            error = new GsrError(
                ErrorCode.ValidationFailed,
                "Command target tick is in the future for the commit tick.",
                $"TargetTick {envelope.TargetTick}; commit tick {tick}.");
            return false;
        }

        if (string.IsNullOrWhiteSpace(envelope.IssuerId))
        {
            error = new GsrError(ErrorCode.ValidationFailed, "Command issuer identifier is empty.");
            return false;
        }

        if (string.IsNullOrWhiteSpace(envelope.IdempotencyKey.Value))
        {
            error = new GsrError(ErrorCode.ValidationFailed, "Command idempotency key is empty.");
            return false;
        }

        if (envelope.Causality.Value.IsEmpty)
        {
            error = new GsrError(ErrorCode.ValidationFailed, "Command causality identifier is empty.");
            return false;
        }

        error = default;
        return true;
    }

    private static CommandResult RejectFromError(CommandId commandId, GsrError error)
    {
        ErrorCode code = error.Code == ErrorCode.None ? ErrorCode.InternalError : error.Code;
        string reason = string.IsNullOrWhiteSpace(error.Message) ? "Command was rejected." : error.Message;
        if (!string.IsNullOrWhiteSpace(error.Detail))
        {
            reason = reason + " " + error.Detail;
        }

        return Rejected(commandId, code, reason);
    }

    private static CommandResult Rejected(CommandId commandId, ErrorCode errorCode, string reason)
    {
        return new CommandResult(
            commandId,
            false,
            errorCode,
            reason,
            null,
            Array.Empty<EventEnvelope>());
    }

    private sealed class MergedCommand
    {
        public MergedCommand(CommandOrderKey orderKey, ICommand command)
        {
            OrderKey = orderKey;
            Command = command;
        }

        public CommandOrderKey OrderKey { get; }

        public ICommand Command { get; }
    }

    private sealed class MergedCommandComparer : IComparer<MergedCommand>
    {
        public static MergedCommandComparer Instance { get; } = new();

        private MergedCommandComparer()
        {
        }

        public int Compare(MergedCommand? x, MergedCommand? y)
        {
            if (ReferenceEquals(x, y))
            {
                return 0;
            }

            if (x is null)
            {
                return -1;
            }

            if (y is null)
            {
                return 1;
            }

            int comparison = CommandOrderKeyComparer.Instance.Compare(x.OrderKey, y.OrderKey);
            if (comparison != 0)
            {
                return comparison;
            }

            comparison = string.CompareOrdinal(x.Command.Schema.Value, y.Command.Schema.Value);
            if (comparison != 0)
            {
                return comparison;
            }

            comparison = x.Command.SchemaVersion.CompareTo(y.Command.SchemaVersion);
            if (comparison != 0)
            {
                return comparison;
            }

            return string.CompareOrdinal(x.Command.GetType().FullName, y.Command.GetType().FullName);
        }
    }

    private sealed class InMemoryCommandIdempotencyCache : ICommandIdempotencyCache
    {
        private readonly object _sync = new();
        private readonly Dictionary<CommandId, CommandResult> _byCommandId = new();
        private readonly Dictionary<IdempotencyKey, CommandResult> _byIdempotencyKey = new();

        public bool TryGet(CommandId commandId, IdempotencyKey idempotencyKey, out CommandResult? result)
        {
            lock (_sync)
            {
                if (_byCommandId.TryGetValue(commandId, out CommandResult? commandResult))
                {
                    result = commandResult;
                    return true;
                }

                if (_byIdempotencyKey.TryGetValue(idempotencyKey, out CommandResult? keyResult))
                {
                    result = keyResult;
                    return true;
                }
            }

            result = null;
            return false;
        }

        public void Store(CommandId commandId, IdempotencyKey idempotencyKey, CommandResult result)
        {
            if (result is null)
            {
                throw new ArgumentNullException(nameof(result));
            }

            lock (_sync)
            {
                _byCommandId[commandId] = result;
                _byIdempotencyKey[idempotencyKey] = result;
            }
        }
    }
}
