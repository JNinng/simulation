namespace Gsr.Benchmarks.EndToEnd;

/// <summary>Scale parameters for the Fire-to-Fertility E2E benchmark profile.</summary>
public sealed record EndToEndProfile
{
    public string Name { get; init; } = "p0";

    public int WorldCount { get; init; }

    public int DamagePacketsPerWorld { get; init; }

    public long SeasonTick { get; init; }

    public int TimersPerWorld { get; init; }

    public int DefaultWarmup { get; init; }

    public int DefaultMeasure { get; init; }
}

/// <summary>Fixed P0/P1/P2/smoke profiles for BENCH-E2E-001 and soak configuration for BENCH-LONGRUN-001.</summary>
public static class EndToEndProfiles
{
    public const long DefaultSoakTicks = 1_000_000L;
    public const double MaxSoakHeapSlopeBytesPerTick = 64.0;

    public static EndToEndProfile Resolve(string name)
    {
        return name switch
        {
            "smoke" => new EndToEndProfile
            {
                Name = "smoke",
                WorldCount = 2,
                DamagePacketsPerWorld = 1,
                SeasonTick = 10,
                TimersPerWorld = 2,
                DefaultWarmup = 1,
                DefaultMeasure = 2,
            },
            "p0" => new EndToEndProfile
            {
                Name = "p0",
                WorldCount = 8,
                DamagePacketsPerWorld = 2,
                SeasonTick = 10,
                TimersPerWorld = 2,
                DefaultWarmup = 1,
                DefaultMeasure = 10,
            },
            "p1" => new EndToEndProfile
            {
                Name = "p1",
                WorldCount = 24,
                DamagePacketsPerWorld = 4,
                SeasonTick = 10,
                TimersPerWorld = 2,
                DefaultWarmup = 1,
                DefaultMeasure = 5,
            },
            "p2" => new EndToEndProfile
            {
                Name = "p2",
                WorldCount = 64,
                DamagePacketsPerWorld = 8,
                SeasonTick = 10,
                TimersPerWorld = 2,
                DefaultWarmup = 1,
                DefaultMeasure = 3,
            },
            "soak" => new EndToEndProfile
            {
                Name = "soak",
                WorldCount = 1,
                DamagePacketsPerWorld = 1,
                SeasonTick = 10,
                TimersPerWorld = 4,
                DefaultWarmup = 0,
                DefaultMeasure = 1,
            },
            _ => throw new ArgumentOutOfRangeException(nameof(name), name, "Unsupported EndToEnd profile."),
        };
    }
}
