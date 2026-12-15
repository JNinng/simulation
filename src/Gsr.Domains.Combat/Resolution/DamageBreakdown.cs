using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Numerics;

namespace Gsr.Domains.Combat.Contracts;

/// <summary>
/// Complete deterministic outcome summary for one target packet in a damage transaction. The five positional fields
/// match API-DOMAIN-001:
/// <list type="bullet">
/// <item><description><see cref="TotalBeforeMitigation"/> is the sum of component raw amounts after PreDamage and
/// RedirectAndShare retained shares, immediately before Mitigation.</description></item>
/// <item><description><see cref="TotalAfterMitigation"/> is the sum after resistance/penetration mitigation and
/// before shield absorption.</description></item>
/// <item><description><see cref="HealthDelta"/> is the signed actual health resource change of this target
/// (final minus initial), including overkill capping and lethal interception.</description></item>
/// <item><description><see cref="Stages"/> contains exactly the ten fixed stages in ordinal order, each once.</description></item>
/// </list>
/// Additional init-only properties expose shield/reflection accounting and the post-commit target version without
/// altering the positional contract.
/// </summary>
public sealed record DamageBreakdown(
    ObjectRef Target,
    Fixed64 TotalBeforeMitigation,
    Fixed64 TotalAfterMitigation,
    Fixed64 HealthDelta,
    IReadOnlyList<DamageStageResult> Stages)
{
    public Fixed64 ShieldAbsorbed { get; init; }

    public Fixed64 ReflectedAmount { get; init; }

    public long TargetVersion { get; init; }
}
