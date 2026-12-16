using System.Collections;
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
    private const int InitialCapacity = 4;

    private static readonly IReadOnlyList<ICommand> EmptySnapshot =
        new FrozenCommandList(Array.Empty<ICommand>(), 0);

    private readonly object _sync = new();
    private ICommand[]? _commands;
    private int _count;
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
                return _count;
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

            ICommand[] commands = _commands ??= new ICommand[InitialCapacity];
            if (_count == commands.Length)
            {
                Array.Resize(ref commands, commands.Length * 2);
                _commands = commands;
            }

            commands[_count++] = command;
            return Result<Unit>.Success(Unit.Value);
        }
    }

    /// <summary>
    /// Freezes the buffer and detaches its storage as the immutable snapshot. The buffer keeps only its count, so
    /// the snapshot is handed off without copying and stays valid for the lifetime of the returned list.
    /// </summary>
    public IReadOnlyList<ICommand> Freeze()
    {
        lock (_sync)
        {
            if (_frozen)
            {
                throw new InvalidOperationException("IntentBuffer has already been frozen.");
            }

            _frozen = true;
            ICommand[]? commands = _commands;
            if (commands is null || _count == 0)
            {
                return EmptySnapshot;
            }

            _commands = null;
            return new FrozenCommandList(commands, _count);
        }
    }

    /// <summary>Read-only fixed-length view over the first <c>count</c> items of a detached command array.</summary>
    private sealed class FrozenCommandList : IReadOnlyList<ICommand>, IList<ICommand>
    {
        private readonly ICommand[] _items;
        private readonly int _count;

        public FrozenCommandList(ICommand[] items, int count)
        {
            _items = items;
            _count = count;
        }

        public int Count => _count;

        public ICommand this[int index]
        {
            get
            {
                if ((uint)index >= (uint)_count)
                {
                    throw new ArgumentOutOfRangeException(nameof(index));
                }

                return _items[index];
            }
        }

        ICommand IList<ICommand>.this[int index]
        {
            get => this[index];
            set => throw new NotSupportedException("The frozen intent buffer snapshot is read-only.");
        }

        bool ICollection<ICommand>.IsReadOnly => true;

        public IEnumerator<ICommand> GetEnumerator()
        {
            for (int index = 0; index < _count; index++)
            {
                yield return _items[index];
            }
        }

        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

        void ICollection<ICommand>.Add(ICommand item) =>
            throw new NotSupportedException("The frozen intent buffer snapshot is read-only.");

        void ICollection<ICommand>.Clear() =>
            throw new NotSupportedException("The frozen intent buffer snapshot is read-only.");

        bool ICollection<ICommand>.Contains(ICommand item) => Array.IndexOf(_items, item, 0, _count) >= 0;

        void ICollection<ICommand>.CopyTo(ICommand[] array, int arrayIndex) =>
            Array.Copy(_items, 0, array, arrayIndex, _count);

        bool ICollection<ICommand>.Remove(ICommand item) =>
            throw new NotSupportedException("The frozen intent buffer snapshot is read-only.");

        int IList<ICommand>.IndexOf(ICommand item) => Array.IndexOf(_items, item, 0, _count);

        void IList<ICommand>.Insert(int index, ICommand item) =>
            throw new NotSupportedException("The frozen intent buffer snapshot is read-only.");

        void IList<ICommand>.RemoveAt(int index) =>
            throw new NotSupportedException("The frozen intent buffer snapshot is read-only.");
    }
}
