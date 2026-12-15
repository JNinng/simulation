using System.Collections.Concurrent;
using Gsr.Abstractions.Commands;
using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Messages;
using Gsr.Abstractions.Results;
using Gsr.Domains.Projectiles.Contracts;
using Gsr.Domains.Projectiles.Runtime;
using Gsr.Spatial.Contracts;
using Xunit;

namespace Gsr.Projectiles.UnitTests;

public sealed class ProjectileBatchAndConcurrencyTests
{
    [Fact]
    public void ProcessTick_TenThousandProjectiles_ProcessesInDeterministicStableIdOrder()
    {
        const int count = 10_000;
        ProjectileTestHarness harness = new();
        ProjectileDefinition definition = ProjectileTestData.Definition(lifetimeUnits: 1000);
        harness.Register(definition);
        Dictionary<StableId, long> initialXById = new(count);
        for (int index = 1; index <= count; index++)
        {
            Result<StableId> spawned = harness.Spawn(
                definition.Definition,
                ProjectileTestData.Anchor(index, 0, 0),
                new SpatialCoordinate(1, 0, 0));
            Assert.True(spawned.IsSuccess, spawned.Error.Message);
            initialXById.Add(spawned.Value, index);
        }

        Result<BatchUpdateResult> tick = harness.Processor.ProcessTick(ProjectileTestData.Domain, 1, 1);

        Assert.True(tick.IsSuccess);
        Assert.Equal(count, tick.Value.ProcessedCount);
        Assert.Empty(tick.Value.Errors);
        Assert.Empty(tick.Value.Intents);
        Assert.Empty(tick.Value.Events);
        IReadOnlyList<ProjectileState> active = harness.Registry.EnumerateActive();
        Assert.Equal(count, active.Count);
        for (int index = 0; index < active.Count; index++)
        {
            ProjectileState state = active[index];
            if (index > 0)
            {
                Assert.True(active[index - 1].ProjectileId.CompareTo(state.ProjectileId) < 0);
            }

            Assert.Equal(initialXById[state.ProjectileId] + 1, state.Position.Coordinate.X);
            Assert.Equal(1, state.AgeUnits);
            Assert.Equal(999, state.RemainingLifetimeUnits);
        }
    }

    [Fact]
    public void ProcessTick_DeterministicBatch_MatchesAcrossIdenticalHarnesses()
    {
        const int count = 500;
        ProjectileDefinition definition = ProjectileTestData.Definition(
            lifetimeUnits: 1000,
            maxHits: 3,
            maxHitSetSize: 3,
            hitRadiusQuantized: 20);
        ProjectileTestHarness first = new();
        ProjectileTestHarness second = new();
        first.Register(definition);
        second.Register(definition);
        for (int index = 1; index <= count; index++)
        {
            ProjectileSpawnCommand command = new(
                new CommandId(ProjectileTestData.Stable(0x10000 + (ulong)index)),
                ProjectileSchemas.SpawnCommandSchema,
                ProjectileSchemas.SpawnCommandSchemaVersion,
                definition.Definition,
                ProjectileTestData.Owner((ulong)index),
                null,
                ProjectileTestData.Anchor(index, 0, 0),
                new SpatialCoordinate(1, index % 5, 0),
                new CausalityId(ProjectileTestData.Stable(0x20000 + (ulong)index)));
            ObjectRef target = ProjectileTestData.Target(0x30000 + (ulong)index);
            SpatialAnchor targetAnchor = new(
                ProjectileTestData.Frame3D.Id,
                new SpatialCoordinate(index + 1, index % 5, 0));
            first.Spatial.SetAnchor(target, targetAnchor);
            second.Spatial.SetAnchor(target, targetAnchor);
            Assert.True(first.Registry.Spawn(command).IsSuccess);
            Assert.True(second.Registry.Spawn(command).IsSuccess);
        }

        Result<BatchUpdateResult> firstTick = first.Processor.ProcessTick(ProjectileTestData.Domain, 1, 1);
        Result<BatchUpdateResult> secondTick = second.Processor.ProcessTick(ProjectileTestData.Domain, 1, 1);

        Assert.True(firstTick.IsSuccess);
        Assert.True(secondTick.IsSuccess);
        Assert.Equal(count, firstTick.Value.ProcessedCount);
        Assert.Equal(firstTick.Value.Intents, secondTick.Value.Intents);
        Assert.Equal(firstTick.Value.Events, secondTick.Value.Events);
        Assert.Equal(firstTick.Value.RetiredProjectileIds, secondTick.Value.RetiredProjectileIds);
        Assert.Equal(first.Registry.EnumerateActive(), second.Registry.EnumerateActive());
    }

    [Fact]
    public void ProcessTick_SameTimeParallelCalls_ProcessExactlyOnceWithoutDuplicateHits()
    {
        ProjectileTestHarness harness = new();
        ProjectileDefinition definition = ProjectileTestData.Definition(
            maxHits: 1,
            maxHitSetSize: 1,
            hitRadiusQuantized: 10);
        harness.Register(definition);
        ObjectRef target = ProjectileTestData.Target(301);
        harness.Spatial.SetAnchor(target, new SpatialCoordinate(0, 0, 0));
        StableId id = harness.SpawnOk(
            definition.Definition,
            ProjectileTestData.Anchor(0),
            new SpatialCoordinate(0, 0, 0));
        ConcurrentBag<Result<BatchUpdateResult>> results = new();
        ProjectileTickInput input = new(1, ProjectileTestData.Domain, 1);

        Parallel.For(0, 8, _ => results.Add(harness.Processor.ProcessTick(input)));

        Assert.Equal(8, results.Count);
        Assert.All(results, result => Assert.True(result.IsSuccess));
        Assert.Equal(1, results.Count(result => result.Value.ProcessedCount > 0));
        Assert.Equal(1, results.Sum(result => result.Value.Intents.Count));
        Assert.Equal(2, results.Sum(result => result.Value.Events.Count));
        Assert.Equal(1, results.Sum(result => result.Value.RetiredProjectileIds.Count));
        Assert.Equal(2, harness.Registry.DrainCommittedEvents().Events.Count);
        Assert.False(harness.Registry.Get(id).IsSuccess);
    }

    [Fact]
    public async Task ProcessTick_ConcurrentWithRetire_EndsRetiredWithSingleEvent()
    {
        ProjectileTestHarness harness = new();
        ProjectileDefinition definition = ProjectileTestData.Definition(
            lifetimeUnits: 100,
            maxHits: 3,
            maxHitSetSize: 3);
        harness.Register(definition);
        StableId id = harness.SpawnOk(
            definition.Definition,
            ProjectileTestData.Anchor(0),
            new SpatialCoordinate(1, 0, 0));

        Task<Result<BatchUpdateResult>> processTask = Task.Run(
            () => harness.Processor.ProcessTick(ProjectileTestData.Domain, 1, 1));
        Task<Result<Unit>> retireTask = Task.Run(
            () => harness.Registry.Retire(id, "manual"));
        Result<BatchUpdateResult> processResult = await processTask;
        Result<Unit> retireResult = await retireTask;

        Assert.True(processResult.IsSuccess);
        Assert.True(retireResult.IsSuccess);
        Assert.False(harness.Registry.Get(id).IsSuccess);
        ProjectileRetired retired = Assert.IsType<ProjectileRetired>(
            Assert.Single(harness.Registry.DrainCommittedEvents().Events));
        Assert.Equal("manual", retired.Reason);
        Assert.Equal(
            ProjectileLifecycleState.Retired,
            harness.Registry.ExportSnapshot().Projectiles[0].Lifecycle);
    }

    [Fact]
    public void Spawn_ConcurrentSameCommand_CreatesSingleProjectileWithSingleId()
    {
        ProjectileTestHarness harness = new();
        ProjectileDefinition definition = ProjectileTestData.Definition();
        harness.Register(definition);
        ProjectileSpawnCommand command = harness.NextCommand(
            definition.Definition,
            ProjectileTestData.Owner(),
            null,
            ProjectileTestData.Anchor(0),
            new SpatialCoordinate(1, 0, 0));
        ConcurrentBag<Result<StableId>> results = new();

        Parallel.For(0, 8, _ => results.Add(harness.Registry.Spawn(command)));

        Assert.All(results, result => Assert.True(result.IsSuccess));
        StableId id = results.First().Value;
        Assert.All(results, result => Assert.Equal(id, result.Value));
        Assert.Single(harness.Registry.EnumerateActive());
        Assert.Empty(harness.Registry.DrainCommittedEvents().Events);
    }
}
