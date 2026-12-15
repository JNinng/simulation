using Gsr.Abstractions.Results;

namespace Gsr.Persistence.Contracts;

/// <summary>
/// Explicit snapshot participation boundary for one authoritative data domain. Participants are registered
/// only at composition/restore boundaries and never own persistence codecs or runtime handles.
/// </summary>
public interface ISnapshotParticipant
{
    string ParticipantId { get; }
    int CaptureOrder { get; }
    IReadOnlyList<SnapshotChunk> Capture(in SnapshotContext context);
    Result<Unit> RestorePrimary(in SnapshotContext context, IReadOnlyList<SnapshotChunk> chunks,
        IRestoreIdentityDirectory identities);
    Result<Unit> RestoreReferences(in SnapshotContext context, IRestoreIdentityDirectory identities);
    Result<Unit> ValidateRestored(in SnapshotContext context);
}

/// <summary>
/// Registration boundary for snapshot participants. Participant identifiers are unique and enumeration is
/// deterministic: participants are ordered by <see cref="ISnapshotParticipant.CaptureOrder"/> ascending and
/// then by participant identifier using ordinal string order, independent of registration order.
/// </summary>
public sealed class SnapshotParticipantRegistry
{
    private readonly object _sync = new();
    private readonly List<Registration> _registrations = new();
    private readonly HashSet<string> _participantIds = new(StringComparer.Ordinal);

    public Result<Unit> Register(ISnapshotParticipant participant)
    {
        if (participant is null)
        {
            return Result<Unit>.Failure(new GsrError(ErrorCode.InvalidArgument, "Snapshot participant is null."));
        }

        string participantId = participant.ParticipantId;
        if (string.IsNullOrWhiteSpace(participantId))
        {
            return Result<Unit>.Failure(new GsrError(
                ErrorCode.ValidationFailed,
                "Snapshot participant identifier is empty."));
        }

        int captureOrder = participant.CaptureOrder;
        if (captureOrder < 0)
        {
            return Result<Unit>.Failure(new GsrError(
                ErrorCode.ValidationFailed,
                "Snapshot participant capture order must be non-negative.",
                "ParticipantId='" + participantId + "'."));
        }

        lock (_sync)
        {
            if (!_participantIds.Add(participantId))
            {
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.DuplicateIdentity,
                    "Snapshot participant identifier is already registered.",
                    "ParticipantId='" + participantId + "'."));
            }

            _registrations.Add(new Registration(participantId, captureOrder, participant));
        }

        return Result<Unit>.Success(Unit.Value);
    }

    /// <summary>
    /// Returns an immutable snapshot of registered participants in deterministic capture order.
    /// </summary>
    public IReadOnlyList<ISnapshotParticipant> EnumerateOrdered()
    {
        Registration[] registrations;
        lock (_sync)
        {
            registrations = _registrations.ToArray();
        }

        Array.Sort(registrations, static (left, right) =>
        {
            int orderComparison = left.CaptureOrder.CompareTo(right.CaptureOrder);
            return orderComparison != 0
                ? orderComparison
                : string.CompareOrdinal(left.ParticipantId, right.ParticipantId);
        });

        ISnapshotParticipant[] participants = new ISnapshotParticipant[registrations.Length];
        for (int index = 0; index < registrations.Length; index++)
        {
            participants[index] = registrations[index].Participant;
        }

        return Array.AsReadOnly(participants);
    }

    private sealed class Registration
    {
        public Registration(string participantId, int captureOrder, ISnapshotParticipant participant)
        {
            ParticipantId = participantId;
            CaptureOrder = captureOrder;
            Participant = participant;
        }

        public string ParticipantId { get; }

        public int CaptureOrder { get; }

        public ISnapshotParticipant Participant { get; }
    }
}
