using System.Text.Json.Serialization;

namespace Gsr.Benchmarks.Persistence;

internal sealed record BenchEntityStateDto(
    long Id,
    long Kind,
    long X,
    long Y,
    long Health,
    long Version);

internal sealed record BenchSnapshotDto(
    int FormatVersion,
    long CompletedTick,
    ulong WorldSeed,
    string RuntimeVersion,
    string DeterminismProfile,
    BenchEntityStateDto[] Entities);

[JsonSourceGenerationOptions(
    WriteIndented = false,
    DefaultIgnoreCondition = JsonIgnoreCondition.Never,
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(BenchSnapshotDto))]
internal sealed partial class PersistenceBenchJsonContext : JsonSerializerContext
{
}
