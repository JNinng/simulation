using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Results;

namespace Gsr.Storage.Abstractions;

/// <summary>
/// Store-side protocol used by <see cref="EntityCommandBuffer"/> to stage and atomically commit commands.
/// Implementations must validate and stage every command without mutating authoritative state; <see cref="Commit"/>
/// is called only after all commands were accepted and must apply the staged plan atomically.
/// </summary>
public interface IEntityCommandBufferApplier
{
    /// <summary>Validates and stages a create command addressed by persistent identity.</summary>
    Result<Unit> StageCreate(StableId stableId);

    /// <summary>Validates and stages a destroy command addressed by persistent identity.</summary>
    Result<Unit> StageDestroy(StableId stableId);

    /// <summary>Validates and stages a component add/overwrite command, copying the component value.</summary>
    Result<Unit> StageSet<T>(StableId stableId, in T component) where T : struct, IComponentData;

    /// <summary>Validates and stages a component remove command.</summary>
    Result<Unit> StageRemove<T>(StableId stableId) where T : struct, IComponentData;

    /// <summary>Atomically applies the staged plan after every command has passed validation.</summary>
    Result<Unit> Commit();
}

/// <summary>
/// Backend-neutral buffer of pending structural entity commands. Command arguments are captured by value and
/// no store state changes until the buffer is applied through <see cref="IEntityStore.ApplyStructuralChanges"/>.
/// A buffer is single-producer/single-committer and not thread-safe. After a successful apply it is sealed and
/// its command count becomes zero; <see cref="Abort"/> and <see cref="Dispose"/> discard pending commands.
/// </summary>
public sealed class EntityCommandBuffer : IDisposable
{
    private readonly List<BufferedCommand> _commands = new();
    private BufferState _state = BufferState.Open;

    /// <summary>Creates an empty open command buffer.</summary>
    public EntityCommandBuffer()
    {
    }

    /// <summary>Number of pending commands; zero after a successful apply, abort, or dispose.</summary>
    public int Count => _commands.Count;

    /// <summary>Queues creation of an entity identified by <paramref name="stableId"/>.</summary>
    public Result<Unit> Create(StableId stableId)
    {
        Result<Unit> open = EnsureOpen();
        if (!open.IsSuccess)
        {
            return open;
        }

        if (stableId.IsEmpty)
        {
            return Result<Unit>.Failure(new GsrError(ErrorCode.InvalidArgument, "StableId is empty."));
        }

        _commands.Add(new CreateCommand(stableId));
        return Result<Unit>.Success(Unit.Value);
    }

    /// <summary>Queues destruction of the entity identified by <paramref name="stableId"/>.</summary>
    public Result<Unit> Destroy(StableId stableId)
    {
        Result<Unit> open = EnsureOpen();
        if (!open.IsSuccess)
        {
            return open;
        }

        if (stableId.IsEmpty)
        {
            return Result<Unit>.Failure(new GsrError(ErrorCode.InvalidArgument, "StableId is empty."));
        }

        _commands.Add(new DestroyCommand(stableId));
        return Result<Unit>.Success(Unit.Value);
    }

    /// <summary>Queues a component add/overwrite command; the component value is copied into the buffer.</summary>
    public Result<Unit> Set<T>(StableId stableId, in T component) where T : struct, IComponentData
    {
        Result<Unit> open = EnsureOpen();
        if (!open.IsSuccess)
        {
            return open;
        }

        if (stableId.IsEmpty)
        {
            return Result<Unit>.Failure(new GsrError(ErrorCode.InvalidArgument, "StableId is empty."));
        }

        _commands.Add(new SetCommand<T>(stableId, in component));
        return Result<Unit>.Success(Unit.Value);
    }

    /// <summary>Queues a component remove command.</summary>
    public Result<Unit> Remove<T>(StableId stableId) where T : struct, IComponentData
    {
        Result<Unit> open = EnsureOpen();
        if (!open.IsSuccess)
        {
            return open;
        }

        if (stableId.IsEmpty)
        {
            return Result<Unit>.Failure(new GsrError(ErrorCode.InvalidArgument, "StableId is empty."));
        }

        _commands.Add(new RemoveCommand<T>(stableId));
        return Result<Unit>.Success(Unit.Value);
    }

    /// <summary>
    /// Dispatches every buffered command to <paramref name="applier"/> in insertion order and then invokes
    /// <see cref="IEntityCommandBufferApplier.Commit"/> only when all commands were staged successfully.
    /// The buffer becomes sealed and empty only when staging and commit both succeed.
    /// </summary>
    public Result<Unit> Apply(IEntityCommandBufferApplier applier)
    {
        if (applier is null)
        {
            return Result<Unit>.Failure(new GsrError(ErrorCode.InvalidArgument, "Command buffer applier is null."));
        }

        Result<Unit> open = EnsureOpen();
        if (!open.IsSuccess)
        {
            return open;
        }

        foreach (BufferedCommand command in _commands)
        {
            Result<Unit> staged = command.Dispatch(applier);
            if (!staged.IsSuccess)
            {
                return staged;
            }
        }

        Result<Unit> committed = applier.Commit();
        if (!committed.IsSuccess)
        {
            return committed;
        }

        _state = BufferState.Applied;
        _commands.Clear();
        return Result<Unit>.Success(Unit.Value);
    }

    /// <summary>
    /// Discards all pending commands and seals the buffer if it is still open. Repeated calls and calls after
    /// a successful apply are safe no-ops.
    /// </summary>
    public void Abort()
    {
        if (_state == BufferState.Open)
        {
            _state = BufferState.Aborted;
        }

        _commands.Clear();
    }

    /// <summary>Discards pending commands; equivalent to <see cref="Abort"/> and safe to call repeatedly.</summary>
    public void Dispose()
    {
        Abort();
    }

    private Result<Unit> EnsureOpen()
    {
        if (_state != BufferState.Open)
        {
            return Result<Unit>.Failure(new GsrError(
                ErrorCode.InvalidState,
                "Entity command buffer is not open.",
                $"Buffer state is {_state}."));
        }

        return Result<Unit>.Success(Unit.Value);
    }

    private enum BufferState
    {
        Open,
        Applied,
        Aborted,
    }

    private abstract class BufferedCommand
    {
        public abstract Result<Unit> Dispatch(IEntityCommandBufferApplier applier);
    }

    private sealed class CreateCommand : BufferedCommand
    {
        private readonly StableId _stableId;

        public CreateCommand(StableId stableId) => _stableId = stableId;

        public override Result<Unit> Dispatch(IEntityCommandBufferApplier applier) => applier.StageCreate(_stableId);
    }

    private sealed class DestroyCommand : BufferedCommand
    {
        private readonly StableId _stableId;

        public DestroyCommand(StableId stableId) => _stableId = stableId;

        public override Result<Unit> Dispatch(IEntityCommandBufferApplier applier) => applier.StageDestroy(_stableId);
    }

    private sealed class SetCommand<T> : BufferedCommand where T : struct, IComponentData
    {
        private readonly StableId _stableId;
        private readonly T _component;

        public SetCommand(StableId stableId, in T component)
        {
            _stableId = stableId;
            _component = component;
        }

        public override Result<Unit> Dispatch(IEntityCommandBufferApplier applier)
        {
            T component = _component;
            return applier.StageSet(_stableId, in component);
        }
    }

    private sealed class RemoveCommand<T> : BufferedCommand where T : struct, IComponentData
    {
        private readonly StableId _stableId;

        public RemoveCommand(StableId stableId) => _stableId = stableId;

        public override Result<Unit> Dispatch(IEntityCommandBufferApplier applier) => applier.StageRemove<T>(_stableId);
    }
}
