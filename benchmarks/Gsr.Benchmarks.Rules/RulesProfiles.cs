namespace Gsr.Benchmarks.Rules;

/// <summary>Scale parameters for one Rules benchmark profile.</summary>
public sealed record RulesProfile
{
    public string Name { get; init; } = "p0";

    public int RuleInstances { get; init; }

    public int BucketCount { get; init; }

    public int HotBucketCount { get; init; }

    public int SignalsPerTick { get; init; }

    public int DefaultWarmup { get; init; }

    public int DefaultMeasure { get; init; }

    public int AttributeDerivedDepth { get; init; }

    public int AttributeDerivedFanout { get; init; }

    public int AttributeTargets { get; init; }

    public int AttributeModifierCount { get; init; }

    public int AttributeEvalTargetsPerTick { get; init; }
}

/// <summary>Fixed P0/P1/P2/smoke profiles for the Rules benchmark project.</summary>
public static class RulesProfiles
{
    public static RulesProfile Resolve(string name)
    {
        return name switch
        {
            "smoke" => new RulesProfile
            {
                Name = "smoke",
                RuleInstances = 100,
                BucketCount = 8,
                HotBucketCount = 2,
                SignalsPerTick = 4,
                DefaultWarmup = 1,
                DefaultMeasure = 2,
                AttributeDerivedDepth = 2,
                AttributeDerivedFanout = 2,
                AttributeTargets = 20,
                AttributeModifierCount = 200,
                AttributeEvalTargetsPerTick = 4,
            },
            "p0" => new RulesProfile
            {
                Name = "p0",
                RuleInstances = 1_000,
                BucketCount = 32,
                HotBucketCount = 2,
                SignalsPerTick = 20,
                DefaultWarmup = 30,
                DefaultMeasure = 15,
                AttributeDerivedDepth = 3,
                AttributeDerivedFanout = 2,
                AttributeTargets = 200,
                AttributeModifierCount = 5_000,
                AttributeEvalTargetsPerTick = 8,
            },
            "p1" => new RulesProfile
            {
                Name = "p1",
                RuleInstances = 50_000,
                BucketCount = 128,
                HotBucketCount = 2,
                SignalsPerTick = 40,
                DefaultWarmup = 30,
                DefaultMeasure = 5,
                AttributeDerivedDepth = 4,
                AttributeDerivedFanout = 3,
                AttributeTargets = 2_000,
                AttributeModifierCount = 100_000,
                AttributeEvalTargetsPerTick = 8,
            },
            "p2" => new RulesProfile
            {
                Name = "p2",
                RuleInstances = 150_000,
                BucketCount = 128,
                HotBucketCount = 2,
                SignalsPerTick = 80,
                DefaultWarmup = 30,
                DefaultMeasure = 3,
                AttributeDerivedDepth = 5,
                AttributeDerivedFanout = 2,
                AttributeTargets = 5_000,
                AttributeModifierCount = 500_000,
                AttributeEvalTargetsPerTick = 4,
            },
            _ => throw new ArgumentOutOfRangeException(nameof(name), name, "Unsupported Rules profile."),
        };
    }
}
