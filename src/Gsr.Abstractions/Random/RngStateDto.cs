using Gsr.Abstractions.Identity;

namespace Gsr.Abstractions.Random;

/// <summary>
/// Persistent snapshot of one deterministic random stream. Algorithm and seed derivation identifiers are stored
/// with their versions so restoration can reject unsupported implementations instead of silently changing a stream.
/// <see cref="DrawCount"/> counts accepted and rejected underlying algorithm draws since the stream was opened.
/// </summary>
public sealed record RngStateDto(
    string AlgorithmId,
    int AlgorithmVersion,
    string SeedDerivationId,
    int SeedDerivationVersion,
    ulong S0,
    ulong S1,
    ulong S2,
    ulong S3,
    ulong DrawCount);

/// <summary>
/// Stable identity of an independent random stream owned by one world object and one named business purpose.
/// <see cref="StreamName"/> is a stable business identifier (for example <c>combat.hit-roll</c>), not a method
/// name or source location.
/// </summary>
public readonly record struct RngStreamKey(
    WorldId WorldId,
    StableId OwnerId,
    string StreamName,
    int StreamVersion);
