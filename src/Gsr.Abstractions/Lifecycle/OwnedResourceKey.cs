using Gsr.Abstractions.Identity;

namespace Gsr.Abstractions.Lifecycle;

/// <summary>
/// Stable ownership index entry for a resource derived by a rule, effect, or workflow instance.
/// ResourceKindId must be a registered namespace-qualified identifier such as <c>gsr.time.timer</c>.
/// </summary>
public readonly record struct OwnedResourceKey(
    StableId OwnerInstanceId,
    string ResourceKindId,
    StableId ResourceId);
