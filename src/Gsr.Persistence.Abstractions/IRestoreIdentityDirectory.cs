using System.Globalization;
using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Results;

namespace Gsr.Persistence.Contracts;

/// <summary>
/// Strongly typed identifier of a participant-owned restore store.
/// </summary>
public readonly record struct RestoreStoreId(string Value);

/// <summary>
/// Logical restore index position for an object reference. It identifies a typed store and owner record,
/// never a runtime pointer or in-memory address.
/// </summary>
public readonly record struct RestoreLocator(ObjectKindId Kind, RestoreStoreId Store, StableId OwnerRecordId);

/// <summary>
/// Typed identity directory built during restore Phase A and consumed during Phase B reference resolution.
/// </summary>
public interface IRestoreIdentityDirectory
{
    Result<Unit> Add(ObjectRef reference, RestoreLocator locator);
    Result<RestoreLocator> Find(ObjectRef reference);
    bool Contains(ObjectRef reference);
}

/// <summary>
/// Single-world restore identity directory. Each object reference maps to exactly one logical locator and
/// each locator belongs to exactly one object reference; conflicting registrations fail explicitly.
/// </summary>
public sealed class RestoreIdentityDirectory : IRestoreIdentityDirectory
{
    private readonly object _sync = new();
    private readonly WorldId _worldId;
    private readonly Dictionary<ObjectRef, RestoreLocator> _locatorsByReference = new();
    private readonly Dictionary<RestoreLocator, ObjectRef> _referencesByLocator = new();

    public RestoreIdentityDirectory(WorldId worldId)
    {
        if (worldId.IsEmpty)
        {
            throw new ArgumentException("WorldId must not be empty.", nameof(worldId));
        }

        _worldId = worldId;
    }

    public Result<Unit> Add(ObjectRef reference, RestoreLocator locator)
    {
        if (!IsValidReference(reference))
        {
            return Result<Unit>.Failure(new GsrError(
                ErrorCode.InvalidArgument,
                "Object reference has an empty identity part."));
        }

        if (reference.World != _worldId)
        {
            return Result<Unit>.Failure(new GsrError(
                ErrorCode.WrongWorld,
                "Object reference belongs to another world."));
        }

        if (!TryValidateLocator(locator, out GsrError locatorError))
        {
            return Result<Unit>.Failure(locatorError);
        }

        if (reference.Kind != locator.Kind)
        {
            return Result<Unit>.Failure(new GsrError(
                ErrorCode.ValidationFailed,
                "Restore locator kind does not match object reference kind.",
                "ReferenceKind='" + reference.Kind.Value + "', LocatorKind='" + locator.Kind.Value + "'."));
        }

        lock (_sync)
        {
            if (_locatorsByReference.TryGetValue(reference, out RestoreLocator existingLocator))
            {
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.DuplicateIdentity,
                    "Object reference already has a restore locator.",
                    "Reference=" + FormatReference(reference) + "; Locator=" + FormatLocator(existingLocator) + "."));
            }

            if (_referencesByLocator.TryGetValue(locator, out ObjectRef existingReference))
            {
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.OwnershipConflict,
                    "Restore locator is already assigned to another object reference.",
                    "Locator=" + FormatLocator(locator) + "; Reference=" + FormatReference(existingReference) + "."));
            }

            _locatorsByReference.Add(reference, locator);
            _referencesByLocator.Add(locator, reference);
        }

        return Result<Unit>.Success(Unit.Value);
    }

    public Result<RestoreLocator> Find(ObjectRef reference)
    {
        if (!IsValidReference(reference))
        {
            return Result<RestoreLocator>.Failure(new GsrError(
                ErrorCode.InvalidArgument,
                "Object reference has an empty identity part."));
        }

        if (reference.World != _worldId)
        {
            return Result<RestoreLocator>.Failure(new GsrError(
                ErrorCode.WrongWorld,
                "Object reference belongs to another world."));
        }

        lock (_sync)
        {
            if (_locatorsByReference.TryGetValue(reference, out RestoreLocator locator))
            {
                return Result<RestoreLocator>.Success(locator);
            }
        }

        return Result<RestoreLocator>.Failure(new GsrError(
            ErrorCode.NotFound,
            "Object reference has no restore locator.",
            "Reference=" + FormatReference(reference) + "."));
    }

    public bool Contains(ObjectRef reference)
    {
        if (!IsValidReference(reference) || reference.World != _worldId)
        {
            return false;
        }

        lock (_sync)
        {
            return _locatorsByReference.ContainsKey(reference);
        }
    }

    private static bool IsValidReference(ObjectRef reference)
    {
        return !reference.World.IsEmpty &&
            !reference.Id.IsEmpty &&
            !string.IsNullOrWhiteSpace(reference.Kind.Value);
    }

    private static bool TryValidateLocator(RestoreLocator locator, out GsrError error)
    {
        if (string.IsNullOrWhiteSpace(locator.Kind.Value))
        {
            error = new GsrError(ErrorCode.InvalidArgument, "Restore locator kind identifier is empty.");
            return false;
        }

        if (string.IsNullOrWhiteSpace(locator.Store.Value))
        {
            error = new GsrError(ErrorCode.InvalidArgument, "Restore locator store identifier is empty.");
            return false;
        }

        if (locator.OwnerRecordId.IsEmpty)
        {
            error = new GsrError(ErrorCode.InvalidArgument, "Restore locator owner record identifier is empty.");
            return false;
        }

        error = default;
        return true;
    }

    private static string FormatReference(ObjectRef reference)
    {
        return string.Create(
            CultureInfo.InvariantCulture,
            $"{reference.World.High:x16}:{reference.World.Low:x16}/{reference.Kind.Value}/{reference.Id.High:x16}:{reference.Id.Low:x16}");
    }

    private static string FormatLocator(RestoreLocator locator)
    {
        return string.Create(
            CultureInfo.InvariantCulture,
            $"{locator.Kind.Value}@{locator.Store.Value}#{locator.OwnerRecordId.High:x16}:{locator.OwnerRecordId.Low:x16}");
    }
}
