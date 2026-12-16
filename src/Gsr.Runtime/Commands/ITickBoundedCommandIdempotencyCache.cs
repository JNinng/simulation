namespace Gsr.Runtime.Commands;

/// <summary>
/// Optional hook for an <see cref="ICommandIdempotencyCache"/> whose records have a bounded lifetime tied to the
/// commit tick. <see cref="CommitCoordinator"/> calls <see cref="EvictExpired"/> at the start of every commit,
/// before any command is validated or dispatched, so records outside the retention window cannot be matched.
/// </summary>
public interface ITickBoundedCommandIdempotencyCache : ICommandIdempotencyCache
{
    /// <summary>
    /// Releases every record that is no longer within the retention window ending at <paramref name="tick"/>.
    /// </summary>
    void EvictExpired(long tick);
}
