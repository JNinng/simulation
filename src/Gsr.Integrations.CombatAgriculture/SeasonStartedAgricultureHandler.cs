using System.Buffers.Binary;
using Gsr.Abstractions.Commands;
using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Messages;
using Gsr.Abstractions.Results;
using Gsr.Domains.Agriculture.Contracts;
using Gsr.Domains.CalendarWeather.Contracts;
using Gsr.Events.Contracts;

namespace Gsr.Integrations.CombatAgriculture;

/// <summary>
/// Deterministic identity factory for season-processing commands mapped from committed calendar facts.
/// </summary>
public interface ISeasonCommandIdentityFactory
{
    (CommandId CommandId, IdempotencyKey IdempotencyKey) Create(
        WorldId world,
        EventId eventId,
        string calendarKey,
        long seasonOrdinal);
}

/// <summary>
/// Deterministic SHA-256 based season command identity factory. Command and idempotency identities are derived
/// from world, event id, calendar key and season ordinal only; no clock, random source or Guid participates.
/// </summary>
public sealed class StableSeasonCommandIdentityFactory : ISeasonCommandIdentityFactory
{
    private const string DerivationNamespace = "gsr.integration.agriculture.process-crop-season";
    private const string IdempotencyPrefix = "gsr.integration.agriculture.process-crop-season";

    public (CommandId CommandId, IdempotencyKey IdempotencyKey) Create(
        WorldId world,
        EventId eventId,
        string calendarKey,
        long seasonOrdinal)
    {
        if (world.IsEmpty)
        {
            throw new ArgumentException("WorldId must not be empty.", nameof(world));
        }

        if (eventId.Value.IsEmpty)
        {
            throw new ArgumentException("EventId must not be empty.", nameof(eventId));
        }

        if (!IsValidCalendarKey(calendarKey))
        {
            throw new ArgumentException("Calendar key is empty or invalid.", nameof(calendarKey));
        }

        if (seasonOrdinal <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(seasonOrdinal), "Season ordinal must be positive.");
        }

        IntegrationIdentityHash hash = new("GSR-INTEGRATION-SEASON-IDENTITY", 1);
        hash.AddUInt64(world.High);
        hash.AddUInt64(world.Low);
        hash.AddStableId(eventId.Value);
        hash.AddString(calendarKey);
        hash.AddUInt64((ulong)seasonOrdinal);
        byte[] digest = hash.Compute();
        ulong ordinal = BinaryPrimitives.ReadUInt64LittleEndian(digest.AsSpan(0, sizeof(ulong)));
        Result<StableId> derived = StableIdDerivation.Derive(eventId.Value, DerivationNamespace, ordinal);
        if (!derived.IsSuccess)
        {
            throw new InvalidOperationException(
                "Season integration command identifier derivation failed: " + derived.Error.Message);
        }

        string idempotencyKey = IdempotencyPrefix + ":" + Convert.ToHexString(digest).ToLowerInvariant();
        return (new CommandId(derived.Value), new IdempotencyKey(idempotencyKey));
    }

    private static bool IsValidCalendarKey(string? value)
        => !string.IsNullOrWhiteSpace(value) &&
            value.Length <= 256 &&
            string.Equals(value, value.Trim(), StringComparison.Ordinal) &&
            !ContainsControlOrSurrogate(value);

    private static bool ContainsControlOrSurrogate(string value)
    {
        foreach (char character in value)
        {
            if (char.IsControl(character) || char.IsSurrogate(character))
            {
                return true;
            }
        }

        return false;
    }
}

/// <summary>
/// Integration adapter that maps committed <see cref="SeasonStarted"/> facts from the calendar domain into typed
/// <see cref="ProcessCropSeasonCommand"/> proposals for the agriculture domain. The handler only proposes commands
/// through <see cref="ICommandProposalSink"/>; it never modifies fields, plots, crops or any other state.
/// </summary>
public sealed class SeasonStartedAgricultureHandler : IEventHandler<SeasonStarted>
{
    private const int MaximumKeyLength = 256;

    private readonly ISeasonCommandIdentityFactory _identityFactory;

    public SeasonStartedAgricultureHandler(ISeasonCommandIdentityFactory identityFactory)
    {
        _identityFactory = identityFactory ?? throw new ArgumentNullException(nameof(identityFactory));
    }

    public Result<Unit> Handle(
        in SeasonStarted gameEvent,
        in EventHandlingContext context,
        ICommandProposalSink output)
    {
        if (gameEvent is null)
        {
            return Failure(ErrorCode.InvalidArgument, "SeasonStarted event is null.");
        }

        if (context is null)
        {
            return Failure(ErrorCode.InvalidArgument, "Event handling context is null.");
        }

        if (output is null)
        {
            return Failure(ErrorCode.InvalidArgument, "Command proposal sink is null.");
        }

        if (context.WorldId.IsEmpty)
        {
            return Failure(ErrorCode.ValidationFailed, "Event handling world identifier is empty.");
        }

        if (context.EventId.Value.IsEmpty)
        {
            return Failure(ErrorCode.ValidationFailed, "Event handling event identifier is empty.");
        }

        if (context.Causality.Value.IsEmpty)
        {
            return Failure(ErrorCode.ValidationFailed, "Event handling causality is empty.");
        }

        if (!gameEvent.Calendar.IsValid)
        {
            return Failure(ErrorCode.ValidationFailed, "SeasonStarted calendar identifier is invalid.");
        }

        if (!gameEvent.Season.IsValid)
        {
            return Failure(ErrorCode.ValidationFailed, "SeasonStarted season identifier is invalid.");
        }

        string calendarKey = gameEvent.Calendar.Value;
        string seasonKey = gameEvent.Season.Value;
        if (!IsValidStableKey(calendarKey))
        {
            return Failure(
                ErrorCode.ValidationFailed,
                "SeasonStarted calendar key cannot be mapped to an agriculture stable key.");
        }

        if (!IsValidStableKey(seasonKey))
        {
            return Failure(
                ErrorCode.ValidationFailed,
                "SeasonStarted season key cannot be mapped to an agriculture stable key.");
        }

        if (gameEvent.SeasonOrdinal <= 0)
        {
            return Failure(
                ErrorCode.ValidationFailed,
                "SeasonStarted season ordinal must be positive for crop season processing.",
                $"SeasonOrdinal={gameEvent.SeasonOrdinal}.");
        }

        if (gameEvent.StartGameTime < 0)
        {
            return Failure(
                ErrorCode.ValidationFailed,
                "SeasonStarted start game time must be non-negative.",
                $"StartGameTime={gameEvent.StartGameTime}.");
        }

        var identity = _identityFactory.Create(
            context.WorldId,
            context.EventId,
            calendarKey,
            gameEvent.SeasonOrdinal);
        ProcessCropSeasonCommand command = new(
            identity.CommandId,
            AgricultureCommandSchemas.ProcessCropSeason,
            AgricultureCommandSchemas.ProcessCropSeasonVersion,
            calendarKey,
            seasonKey,
            gameEvent.SeasonOrdinal,
            identity.IdempotencyKey,
            context.Causality);
        return output.Add(command);
    }

    private static bool IsValidStableKey(string? value)
        => !string.IsNullOrWhiteSpace(value) &&
            value.Length <= MaximumKeyLength &&
            string.Equals(value, value.Trim(), StringComparison.Ordinal) &&
            !ContainsControlOrSurrogate(value);

    private static bool ContainsControlOrSurrogate(string value)
    {
        foreach (char character in value)
        {
            if (char.IsControl(character) || char.IsSurrogate(character))
            {
                return true;
            }
        }

        return false;
    }

    private static Result<Unit> Failure(ErrorCode code, string message, string? detail = null)
        => Result<Unit>.Failure(new GsrError(code, message, detail));
}
