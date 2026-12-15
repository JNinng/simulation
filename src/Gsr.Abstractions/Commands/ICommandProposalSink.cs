using Gsr.Abstractions.Results;

namespace Gsr.Abstractions.Commands;

/// <summary>
/// Write port through which event handlers and infrastructure propose typed commands. Proposals do not carry
/// commit authority; the single commit coordinator validates and commits them later.
/// </summary>
public interface ICommandProposalSink
{
    Result<Unit> Add(ICommand command);
}
