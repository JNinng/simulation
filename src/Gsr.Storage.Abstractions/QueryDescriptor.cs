namespace Gsr.Storage.Abstractions;

/// <summary>
/// Component filter for <see cref="IEntityStore.Query"/>. AllOf requires every listed component to be present;
/// NoneOf excludes any entity owning a listed component. Descriptor lists are treated as read-only sets by
/// stores and are never mutated.
/// </summary>
public sealed record QueryDescriptor(IReadOnlyList<ComponentTypeId> AllOf, IReadOnlyList<ComponentTypeId> NoneOf);
