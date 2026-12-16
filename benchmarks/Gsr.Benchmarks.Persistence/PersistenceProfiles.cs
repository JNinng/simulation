namespace Gsr.Benchmarks.Persistence;

/// <summary>Scale parameters for one Persistence benchmark profile.</summary>
public sealed record PersistenceProfile
{
    public string Name { get; init; } = "p0";

    public int SnapshotEntities { get; init; }

    public int FieldChunks { get; init; }

    public int FieldEdgeLength { get; init; }

    public int DefaultWarmup { get; init; }

    public int DefaultMeasure { get; init; }

    public double SnapshotBudgetMs { get; init; }
}

/// <summary>Fixed P0/P1/P2/smoke profiles for the Persistence benchmark project.</summary>
public static class PersistenceProfiles
{
    public static PersistenceProfile Resolve(string name)
    {
        return name switch
        {
            "smoke" => new PersistenceProfile
            {
                Name = "smoke",
                SnapshotEntities = 100,
                FieldChunks = 4,
                FieldEdgeLength = 16,
                DefaultWarmup = 1,
                DefaultMeasure = 2,
                SnapshotBudgetMs = 0,
            },
            "p0" => new PersistenceProfile
            {
                Name = "p0",
                SnapshotEntities = 2_000,
                FieldChunks = 64,
                FieldEdgeLength = 16,
                DefaultWarmup = 1,
                DefaultMeasure = 10,
                SnapshotBudgetMs = 250,
            },
            "p1" => new PersistenceProfile
            {
                Name = "p1",
                SnapshotEntities = 10_000,
                FieldChunks = 512,
                FieldEdgeLength = 16,
                DefaultWarmup = 1,
                DefaultMeasure = 5,
                SnapshotBudgetMs = 1_500,
            },
            "p2" => new PersistenceProfile
            {
                Name = "p2",
                SnapshotEntities = 50_000,
                FieldChunks = 2_048,
                FieldEdgeLength = 16,
                DefaultWarmup = 1,
                DefaultMeasure = 3,
                SnapshotBudgetMs = 6_000,
            },
            _ => throw new ArgumentOutOfRangeException(nameof(name), name, "Unsupported Persistence profile."),
        };
    }
}
