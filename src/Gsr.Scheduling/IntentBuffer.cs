using Gsr.Abstractions.Commands;
using Gsr.Abstractions.Results;

namespace Gsr.Scheduling.Contracts;

/// <summary>
/// Single-writer buffer of typed command proposals owned by one processor or partition. Only the creating
/// processor or the commit coordinator may write to it; the buffer holds no World, snapshot, or command envelope
/// state. Index in the detached read-only snapshot returned by <see cref="Freeze"/> is the deterministic
/// <c>LocalSequence</c> (monotonic from zero in acceptance order). Once frozen, the buffer rejects writes, keeps
/// the snapshot immutable, and cannot be frozen again. Admission is synchronized defensively so accidental
/// concurrent use cannot corrupt the internal sequence, but the single-writer discipline remains a caller
/// invariant.
/// </summary>
public sealed class IntentBuffer : ICommandProposalSink
{
    private readonly object _sync = new();
    private readonly List<ICommand> _commands = new();
    private bool _frozen;

    public IntentBuffer(string processorId, int partitionId)
    {
        if (string.IsNullOrWhiteSpace(processorId))
        {
            throw new ArgumentException("ProcessorId must not be empty.", nameof(processorId));
        }

        if (partitionId < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(partitionId), "PartitionId must be non-negative.");
        }

        ProcessorId = processorId;
        PartitionId = partitionId;
    }

    public string ProcessorId { get; }

    public int PartitionId { get; }

    public int Count
    {
        get
        {
            lock (_sync)
            {
                return _commands.Count;
            }
        }
    }

    public Result<Unit> Add(ICommand command)
    {
        lock (_sync)
        {
            if (_frozen)
            {
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.InvalidState,
                    "IntentBuffer is frozen and cannot accept additional commands."));
            }

            if (command is null)
            {
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.InvalidArgument,
                    "Command proposal is null."));
            }

            if (command.Id.IsEmpty)
            {
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.ValidationFailed,
                    "Command proposal has an empty command identifier."));
            }

            if (string.IsNullOrWhiteSpace(command.Schema.Value))
            {
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.ValidationFailed,
                    "Command proposal has an empty schema identifier."));
            }

            if (command.SchemaVersion <= 0)
            {
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.ValidationFailed,
                    "Command proposal schema version must be positive."));
            }

            _commands.Add(command);
            return Result<Unit>.Success(Unit.Value);
        }
    }

    public IReadOnlyList<ICommand> Freeze()
    {
        lock (_sync)
        {
            if (_frozen)
            {
                throw new InvalidOperationException("IntentBuffer has already been frozen.");
            }

            _frozen = true;
            return Array.AsReadOnly(_commands.ToArray());
        }
    }
}
