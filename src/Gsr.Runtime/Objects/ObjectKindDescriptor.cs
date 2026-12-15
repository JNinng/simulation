using Gsr.Abstractions.Identity;

namespace Gsr.Runtime.Objects;

/// <summary>
/// Visibility state of an object registered in a world object catalog.
/// </summary>
public enum ObjectLifeState : byte
{
    Alive = 1,
    Retiring = 2,
}

/// <summary>
/// Catalog descriptor for an object kind. A kind is owned by exactly one module and registered once per world.
/// </summary>
public sealed record ObjectKindDescriptor(
    ObjectKindId KindId,
    string OwnerModuleId,
    bool IsRequiredForRestore);
