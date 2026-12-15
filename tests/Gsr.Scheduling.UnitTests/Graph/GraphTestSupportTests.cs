using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Gsr.Abstractions.Messages;
using Gsr.Scheduling.Contracts;

namespace Gsr.Scheduling.UnitTests.Graph;

internal static class GraphTestData
{
    public static readonly TimeDomainId DefaultTimeDomain = new("gsr.time.game");

    public static ResourceAccessKey Key(
        string resourceKey,
        string resourceKindId = "component",
        string scopeKey = "world")
    {
        return new ResourceAccessKey(resourceKindId, scopeKey, resourceKey);
    }

    public static ResourceAccess Access(
        string resourceKey,
        AccessMode mode,
        string resourceKindId = "component",
        string scopeKey = "world")
    {
        return new ResourceAccess(Key(resourceKey, resourceKindId, scopeKey), mode);
    }

    public static ProcessorDescriptor Descriptor(
        string processorId,
        string? systemId = null,
        ProcessorPhase phase = ProcessorPhase.DomainPreUpdate,
        IReadOnlyList<ResourceAccess>? accesses = null,
        IReadOnlyList<string>? before = null,
        IReadOnlyList<string>? after = null,
        TimeDomainId? timeDomainId = null,
        int frequencyTicks = 1,
        int maxCommands = 16,
        int maxEvents = 16,
        bool canRunInParallel = true,
        DeterminismClass determinism = DeterminismClass.Deterministic,
        ProcessorFailurePolicy failurePolicy = ProcessorFailurePolicy.FaultWorld)
    {
        return new ProcessorDescriptor(
            systemId ?? string.Create(CultureInfo.InvariantCulture, $"system.{processorId}"),
            processorId,
            phase,
            accesses ?? Array.Empty<ResourceAccess>(),
            before ?? Array.Empty<string>(),
            after ?? Array.Empty<string>(),
            timeDomainId ?? DefaultTimeDomain,
            frequencyTicks,
            canRunInParallel,
            determinism,
            failurePolicy,
            maxCommands,
            maxEvents);
    }

    public static StubSimulationProcessor Processor(
        string processorId,
        string? systemId = null,
        ProcessorPhase phase = ProcessorPhase.DomainPreUpdate,
        IReadOnlyList<ResourceAccess>? accesses = null,
        IReadOnlyList<string>? before = null,
        IReadOnlyList<string>? after = null,
        TimeDomainId? timeDomainId = null,
        int frequencyTicks = 1,
        int maxCommands = 16,
        int maxEvents = 16,
        bool canRunInParallel = true,
        DeterminismClass determinism = DeterminismClass.Deterministic,
        ProcessorFailurePolicy failurePolicy = ProcessorFailurePolicy.FaultWorld)
    {
        return new StubSimulationProcessor(Descriptor(
            processorId,
            systemId,
            phase,
            accesses,
            before,
            after,
            timeDomainId,
            frequencyTicks,
            maxCommands,
            maxEvents,
            canRunInParallel,
            determinism,
            failurePolicy));
    }

    public static string PlanSignature(SchedulePlan plan)
    {
        List<string> levels = new(plan.Levels.Count);
        foreach (IReadOnlyList<ISimulationProcessor> level in plan.Levels)
        {
            List<string> processorIds = new(level.Count);
            foreach (ISimulationProcessor processor in level)
            {
                processorIds.Add(processor.Descriptor.ProcessorId);
            }

            levels.Add(string.Join(",", processorIds));
        }

        return string.Join("|", levels);
    }

    public static string PlanHash(SchedulePlan plan)
    {
        string canonical = string.Create(
            CultureInfo.InvariantCulture,
            $"{plan.DefinitionEpoch}#{PlanSignature(plan)}");
        byte[] digest = SHA256.HashData(Encoding.UTF8.GetBytes(canonical));
        return Convert.ToHexString(digest);
    }

    public static string[] LevelIds(SchedulePlan plan, int levelIndex)
    {
        IReadOnlyList<ISimulationProcessor> level = plan.Levels[levelIndex];
        string[] processorIds = new string[level.Count];
        for (int index = 0; index < level.Count; index++)
        {
            processorIds[index] = level[index].Descriptor.ProcessorId;
        }

        return processorIds;
    }
}

internal sealed class StubSimulationProcessor : ISimulationProcessor
{
    private int _executeCount;

    public StubSimulationProcessor(ProcessorDescriptor descriptor)
    {
        Descriptor = descriptor;
    }

    public ProcessorDescriptor Descriptor { get; }

    public int ExecuteCount => _executeCount;

    public void Execute(in ProcessorContext context, IntentBuffer output)
    {
        _executeCount++;
    }
}
