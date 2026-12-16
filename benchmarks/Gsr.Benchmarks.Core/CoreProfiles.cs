namespace Gsr.Benchmarks.Core;

/// <summary>Scale parameters for one Core benchmark profile.</summary>
public sealed record CoreProfile
{
    public string Name { get; init; } = "p0";

    public int EntityTotal { get; init; }

    public int EntityActive { get; init; }

    public int EntityStructuralPerTick { get; init; }

    public int EventBatchPerTick { get; init; }

    public int TimerInitial { get; init; }

    public int TimerBatchPerTick { get; init; }

    public int RelationNodes { get; init; }

    public int RelationInitialEdges { get; init; }

    public int RelationBatchPerTick { get; init; }

    public int DefaultWarmup { get; init; }

    public int DefaultMeasure { get; init; }
}

/// <summary>Fixed P0/P1/P2/smoke profiles for the Core benchmark project.</summary>
public static class CoreProfiles
{
    public static CoreProfile Resolve(string name)
    {
        return name switch
        {
            "smoke" => new CoreProfile
            {
                Name = "smoke",
                EntityTotal = 10_000,
                EntityActive = 2_000,
                EntityStructuralPerTick = 16,
                EventBatchPerTick = 200,
                TimerInitial = 500,
                TimerBatchPerTick = 50,
                RelationNodes = 50,
                RelationInitialEdges = 2_000,
                RelationBatchPerTick = 100,
                DefaultWarmup = 2,
                DefaultMeasure = 3,
            },
            "p0" => new CoreProfile
            {
                Name = "p0",
                EntityTotal = 100_000,
                EntityActive = 20_000,
                EntityStructuralPerTick = 64,
                EventBatchPerTick = 1_000,
                TimerInitial = 10_000,
                TimerBatchPerTick = 500,
                RelationNodes = 200,
                RelationInitialEdges = 20_000,
                RelationBatchPerTick = 500,
                DefaultWarmup = 3,
                DefaultMeasure = 30,
            },
            "p1" => new CoreProfile
            {
                Name = "p1",
                EntityTotal = 100_000,
                EntityActive = 25_000,
                EntityStructuralPerTick = 128,
                EventBatchPerTick = 1_200,
                TimerInitial = 300_000,
                TimerBatchPerTick = 2_000,
                RelationNodes = 1_000,
                RelationInitialEdges = 300_000,
                RelationBatchPerTick = 2_000,
                DefaultWarmup = 2,
                DefaultMeasure = 10,
            },
            "p2" => new CoreProfile
            {
                Name = "p2",
                EntityTotal = 500_000,
                EntityActive = 50_000,
                EntityStructuralPerTick = 256,
                EventBatchPerTick = 10_000,
                TimerInitial = 1_000_000,
                TimerBatchPerTick = 10_000,
                RelationNodes = 2_000,
                RelationInitialEdges = 1_000_000,
                RelationBatchPerTick = 5_000,
                DefaultWarmup = 1,
                DefaultMeasure = 5,
            },
            _ => throw new ArgumentOutOfRangeException(nameof(name), name, "Unsupported Core profile."),
        };
    }

    public static int ResolveWarmup(CoreProfile profile, int? overrideWarmup)
        => overrideWarmup ?? profile.DefaultWarmup;

    public static int ResolveMeasure(CoreProfile profile, int? overrideMeasure)
        => overrideMeasure ?? profile.DefaultMeasure;
}
