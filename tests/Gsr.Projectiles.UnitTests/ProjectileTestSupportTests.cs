using Gsr.Abstractions.Commands;
using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Messages;
using Gsr.Abstractions.Numerics;
using Gsr.Abstractions.Random;
using Gsr.Abstractions.Results;
using Gsr.Abstractions.Serialization;
using Gsr.Domains.Projectiles.Contracts;
using Gsr.Domains.Projectiles.Runtime;
using Gsr.Spatial.Contracts;
using Gsr.Storage.Abstractions;
using Xunit;

namespace Gsr.Projectiles.UnitTests;

internal static class ProjectileTestData
{
    public static readonly WorldId World = new(0x1111111111111111UL, 0x2222222222222222UL);
    public static readonly WorldId OtherWorld = new(0x3333333333333333UL, 0x4444444444444444UL);
    public const ulong DefaultSeed = 0x9E3779B97F4A7C15UL;
    public static readonly TimeDomainId Domain = new("test.domain");
    public static readonly ObjectKindId TargetKind = ObjectKindId.Create("test.target").Value;
    public static readonly ObjectKindId OwnerKind = ObjectKindId.Create("test.owner").Value;

    public static readonly SpatialFrame Frame3D = new(
        new SpatialFrameId("test.frame3d"),
        SpatialDimension.Three,
        "unit",
        "xyz",
        1);

    public static readonly SpatialFrame Frame2D = new(
        new SpatialFrameId("test.frame2d"),
        SpatialDimension.Two,
        "unit",
        "xy",
        1);

    public static StableId Stable(ulong low, ulong high = 0) => new(high, low);

    public static ObjectRef Object(ulong id, string kind, WorldId? world = null)
    {
        ObjectKindId kindId = ObjectKindId.Create(kind).Value;
        return ObjectRef.Create(world ?? World, kindId, new StableId(0, id)).Value;
    }

    public static ObjectRef Owner(ulong id = 1) => Object(id, "test.owner");

    public static ObjectRef Target(ulong id) => Object(id, "test.target");

    public static SpatialAnchor Anchor(long x, long y = 0, long z = 0, SpatialFrame? frame = null)
    {
        return new SpatialAnchor((frame ?? Frame3D).Id, new SpatialCoordinate(x, y, z));
    }

    public static DefinitionRef DefRef(
        string name = "bolt",
        string hash = "hash-1",
        int major = 1,
        int minor = 0,
        int patch = 0)
    {
        DefinitionId id = DefinitionId.Create("test.projectiles", name).Value;
        return new DefinitionRef(id, new DefinitionVersion(major, minor, patch), hash);
    }

    public static ProjectileDefinition Definition(
        DefinitionRef? definition = null,
        MotionModelKindId? motionModel = null,
        SpatialFrame? frame = null,
        long lifetimeUnits = 100,
        long hitRadiusQuantized = 10,
        long lethalRadiusQuantized = 5,
        ObjectKindId? targetKind = null,
        int maxHits = 1,
        int maxHitSetSize = 1,
        Fixed64? baseDamage = null,
        Fixed64? penetration = null,
        byte[]? damagePayload = null,
        ProjectileTargetLostPolicy targetLostPolicy = ProjectileTargetLostPolicy.Destroy,
        long retargetSearchRadiusQuantized = 0,
        ParabolicMotionParameters? parabolic = null,
        HomingMotionParameters? homing = null,
        SchemaId? customMotionParameterSchema = null,
        int customMotionParameterSchemaVersion = 0,
        byte[]? customMotionParameters = null,
        ProjectileRngPolicy? rng = null,
        DefinitionVersion? definitionVersion = null)
    {
        return new ProjectileDefinition(
            definition ?? DefRef(),
            motionModel ?? ProjectileMotionModelKinds.Linear,
            frame ?? Frame3D,
            Domain,
            lifetimeUnits,
            hitRadiusQuantized,
            lethalRadiusQuantized,
            targetKind ?? TargetKind,
            maxHits,
            maxHitSetSize,
            baseDamage ?? Fixed64.FromInt64(7),
            penetration ?? Fixed64.FromInt64(2),
            new SchemaId("test.damage"),
            1,
            damagePayload ?? new byte[] { 1, 2, 3 },
            targetLostPolicy,
            retargetSearchRadiusQuantized,
            parabolic,
            homing,
            customMotionParameterSchema ?? default,
            customMotionParameterSchemaVersion,
            customMotionParameters ?? Array.Empty<byte>(),
            rng,
            ProjectileSchemas.StateSchema,
            ProjectileSchemas.StateSchemaVersion);
    }
}

internal sealed class FakeProjectileClock : IProjectileClock
{
    public long Tick { get; set; }

    public long Units { get; set; }

    public bool Fail { get; set; }

    public bool IsPaused { get; set; }

    public int SpeedMultiplier { get; set; } = 1;

    public GsrError Failure { get; set; } = new(ErrorCode.IoFailure, "clock unavailable");

    public Result<ProjectileTimeReading> GetNow(TimeDomainId domain)
    {
        if (Fail)
        {
            return Result<ProjectileTimeReading>.Failure(Failure);
        }

        return Result<ProjectileTimeReading>.Success(
            new ProjectileTimeReading(Tick, Units, IsPaused, SpeedMultiplier));
    }

    public void Set(long tick, long units)
    {
        Tick = tick;
        Units = units;
    }
}

internal sealed class FakeSpatialQueryService : ISpatialQueryService
{
    private readonly Dictionary<ObjectRef, SpatialAnchor> _anchors = new();

    public bool FailQueries { get; set; }

    public GsrError QueryFailure { get; set; } = new(ErrorCode.IoFailure, "spatial query failed");

    public bool FailGetAnchor { get; set; }

    public GsrError AnchorFailure { get; set; } = new(ErrorCode.IoFailure, "spatial anchor failed");

    public bool IgnoreRadiusFilter { get; set; }

    public int QueryCount { get; private set; }

    public int GetAnchorCount { get; private set; }

    public SpatialQuery? LastQuery { get; private set; }

    public void SetAnchor(ObjectRef target, SpatialCoordinate coordinate)
    {
        _anchors[target] = new SpatialAnchor(ProjectileTestData.Frame3D.Id, coordinate);
    }

    public void SetAnchor(ObjectRef target, SpatialAnchor anchor)
    {
        _anchors[target] = anchor;
    }

    public void RemoveAnchor(ObjectRef target)
    {
        _anchors.Remove(target);
    }

    public Result<IReadOnlyList<SpatialCandidate>> QueryRadius(in SpatialQuery query)
    {
        QueryCount++;
        LastQuery = query;
        if (FailQueries)
        {
            return Result<IReadOnlyList<SpatialCandidate>>.Failure(QueryFailure);
        }

        if (query.RadiusQuantized < 0 || query.MaxResults <= 0)
        {
            return Result<IReadOnlyList<SpatialCandidate>>.Failure(new GsrError(
                ErrorCode.InvalidArgument,
                "Invalid spatial query."));
        }

        UInt128 radiusSquared = Square(query.RadiusQuantized);
        List<SpatialCandidate> candidates = new();
        foreach (KeyValuePair<ObjectRef, SpatialAnchor> pair in _anchors)
        {
            if (pair.Value.Frame != query.Frame || pair.Key.Kind != query.TargetKind)
            {
                continue;
            }

            UInt128 distanceSquared = DistanceSquared(pair.Value.Coordinate, query.Center);
            if (!IgnoreRadiusFilter && distanceSquared > radiusSquared)
            {
                continue;
            }

            candidates.Add(new SpatialCandidate(pair.Key, distanceSquared));
        }

        candidates.Sort(static (left, right) =>
        {
            int comparison = left.DistanceSquaredQuantized.CompareTo(right.DistanceSquaredQuantized);
            if (comparison != 0)
            {
                return comparison;
            }

            comparison = left.Target.Id.CompareTo(right.Target.Id);
            if (comparison != 0)
            {
                return comparison;
            }

            comparison = string.CompareOrdinal(left.Target.Kind.Value, right.Target.Kind.Value);
            return comparison != 0
                ? comparison
                : left.Target.World.High.CompareTo(right.Target.World.High) != 0
                    ? left.Target.World.High.CompareTo(right.Target.World.High)
                    : left.Target.World.Low.CompareTo(right.Target.World.Low);
        });
        if (candidates.Count > query.MaxResults)
        {
            candidates.RemoveRange(query.MaxResults, candidates.Count - query.MaxResults);
        }

        return Result<IReadOnlyList<SpatialCandidate>>.Success(Array.AsReadOnly(candidates.ToArray()));
    }

    public Result<SpatialAnchor> GetAnchor(ObjectRef target)
    {
        GetAnchorCount++;
        if (FailGetAnchor)
        {
            return Result<SpatialAnchor>.Failure(AnchorFailure);
        }

        if (_anchors.TryGetValue(target, out SpatialAnchor? anchor))
        {
            return Result<SpatialAnchor>.Success(anchor);
        }

        return Result<SpatialAnchor>.Failure(new GsrError(
            ErrorCode.NotFound,
            "Anchor not found.",
            $"Kind='{target.Kind.Value}'; Id={target.Id.Low}."));
    }

    private static UInt128 Square(long value)
    {
        if (value <= 0)
        {
            return 0;
        }

        return checked((UInt128)(ulong)value * (ulong)value);
    }

    private static UInt128 DistanceSquared(SpatialCoordinate left, SpatialCoordinate right)
    {
        Int128 dx = (Int128)left.X - right.X;
        Int128 dy = (Int128)left.Y - right.Y;
        Int128 dz = (Int128)left.Z - right.Z;
        UInt128 ax = dx < 0 ? (UInt128)(-dx) : (UInt128)dx;
        UInt128 ay = dy < 0 ? (UInt128)(-dy) : (UInt128)dy;
        UInt128 az = dz < 0 ? (UInt128)(-dz) : (UInt128)dz;
        return checked((ax * ax) + (ay * ay) + (az * az));
    }
}

internal sealed class FakeTargetResolver : IProjectileTargetResolver
{
    private readonly HashSet<ObjectRef> _missing = new();
    private readonly Dictionary<ObjectRef, GsrError> _validationFailures = new();
    private readonly Dictionary<ObjectRef, Result<ObjectRef>> _retargets = new();

    public List<ProjectileRetargetQuery> RetargetQueries { get; } = new();

    public int ValidateCallCount { get; private set; }

    public void MarkMissing(ObjectRef target)
    {
        _missing.Add(target);
    }

    public void MarkAlive(ObjectRef target)
    {
        _missing.Remove(target);
    }

    public void SetValidationFailure(ObjectRef target, GsrError error)
    {
        _validationFailures[target] = error;
    }

    public void SetRetargetResult(ObjectRef previousTarget, Result<ObjectRef> result)
    {
        _retargets[previousTarget] = result;
    }

    public Result<ProjectileTargetStatus> ValidateTarget(ObjectRef target)
    {
        ValidateCallCount++;
        if (_validationFailures.TryGetValue(target, out GsrError failure))
        {
            return Result<ProjectileTargetStatus>.Failure(failure);
        }

        ProjectileTargetState state = _missing.Contains(target)
            ? ProjectileTargetState.Missing
            : ProjectileTargetState.Alive;
        return Result<ProjectileTargetStatus>.Success(new ProjectileTargetStatus(target, state));
    }

    public Result<ObjectRef> SelectRetargetTarget(in ProjectileRetargetQuery query)
    {
        RetargetQueries.Add(query);
        if (_retargets.TryGetValue(query.PreviousTarget, out Result<ObjectRef> configured))
        {
            return configured;
        }

        return Result<ObjectRef>.Failure(new GsrError(
            ErrorCode.NotFound,
            "No retarget candidate configured."));
    }
}

internal sealed class FakeProjectileProjection : IProjectileKinematicsProjection
{
    public List<ProjectileState> Upserts { get; } = new();

    public List<StableId> Removes { get; } = new();

    public int RebuildCount { get; private set; }

    public IReadOnlyList<ProjectileState>? LastRebuild { get; private set; }

    public GsrError? UpsertFailure { get; set; }

    public GsrError? RemoveFailure { get; set; }

    public GsrError? RebuildFailure { get; set; }

    public Result<Unit> Upsert(ProjectileState state)
    {
        if (UpsertFailure.HasValue)
        {
            return Result<Unit>.Failure(UpsertFailure.Value);
        }

        Upserts.Add(state);
        return Result<Unit>.Success(Unit.Value);
    }

    public Result<Unit> Remove(StableId projectileId)
    {
        if (RemoveFailure.HasValue)
        {
            return Result<Unit>.Failure(RemoveFailure.Value);
        }

        Removes.Add(projectileId);
        return Result<Unit>.Success(Unit.Value);
    }

    public Result<Unit> Rebuild(IReadOnlyList<ProjectileState> activeProjectiles)
    {
        if (RebuildFailure.HasValue)
        {
            return Result<Unit>.Failure(RebuildFailure.Value);
        }

        RebuildCount++;
        LastRebuild = Array.AsReadOnly(activeProjectiles.ToArray());
        return Result<Unit>.Success(Unit.Value);
    }
}

internal sealed class FakeEntityStore : IEntityStore
{
    private readonly Dictionary<StableId, bool> _tombstones = new();
    private readonly Dictionary<int, EntitySlot> _slots = new();
    private int _nextIndex;

    public ulong WorldEpoch => 0x55UL;

    public int CreateCount { get; private set; }

    public int DestroyCount { get; private set; }

    public Result<RuntimeHandle> CreateEntity(StableId stableId)
    {
        if (stableId.IsEmpty)
        {
            return Result<RuntimeHandle>.Failure(new GsrError(ErrorCode.InvalidArgument, "StableId is empty."));
        }

        if (_tombstones.ContainsKey(stableId))
        {
            return Result<RuntimeHandle>.Failure(new GsrError(
                ErrorCode.DuplicateIdentity,
                "StableId already used."));
        }

        int index = _nextIndex++;
        EntitySlot slot = new(stableId, index, generation: 1);
        _slots.Add(index, slot);
        _tombstones.Add(stableId, true);
        CreateCount++;
        return RuntimeHandle.Create(index, 1, WorldEpoch);
    }

    public Result<Unit> DestroyEntity(RuntimeHandle entity)
    {
        if (!TryResolve(entity, out EntitySlot? slot))
        {
            return Result<Unit>.Failure(new GsrError(ErrorCode.StaleHandle, "Handle is stale."));
        }

        slot!.Alive = false;
        slot.Generation++;
        DestroyCount++;
        return Result<Unit>.Success(Unit.Value);
    }

    public bool IsAlive(RuntimeHandle entity)
    {
        return TryResolve(entity, out _);
    }

    public Result<T> Read<T>(RuntimeHandle entity) where T : struct, IComponentData
    {
        if (!TryResolve(entity, out EntitySlot? slot))
        {
            return Result<T>.Failure(new GsrError(ErrorCode.StaleHandle, "Handle is stale."));
        }

        if (!slot!.Components.TryGetValue(typeof(T), out object? value))
        {
            return Result<T>.Failure(new GsrError(ErrorCode.NotFound, "Component not found."));
        }

        return Result<T>.Success((T)value);
    }

    public Result<Unit> Set<T>(RuntimeHandle entity, in T value) where T : struct, IComponentData
    {
        if (!TryResolve(entity, out EntitySlot? slot))
        {
            return Result<Unit>.Failure(new GsrError(ErrorCode.StaleHandle, "Handle is stale."));
        }

        slot!.Components[typeof(T)] = value;
        return Result<Unit>.Success(Unit.Value);
    }

    public Result<Unit> Remove<T>(RuntimeHandle entity) where T : struct, IComponentData
    {
        if (!TryResolve(entity, out EntitySlot? slot))
        {
            return Result<Unit>.Failure(new GsrError(ErrorCode.StaleHandle, "Handle is stale."));
        }

        slot!.Components.Remove(typeof(T));
        return Result<Unit>.Success(Unit.Value);
    }

    public IReadOnlyList<RuntimeHandle> Query(QueryDescriptor descriptor)
    {
        return Array.Empty<RuntimeHandle>();
    }

    public Result<Unit> ApplyStructuralChanges(EntityCommandBuffer buffer)
    {
        return Result<Unit>.Failure(new GsrError(
            ErrorCode.InvalidState,
            "Fake entity store does not support structural changes."));
    }

    public bool TryGetHandle(StableId stableId, out RuntimeHandle handle)
    {
        foreach (EntitySlot slot in _slots.Values)
        {
            if (slot.Alive && slot.StableId == stableId)
            {
                Result<RuntimeHandle> created = RuntimeHandle.Create(slot.Index, slot.Generation, WorldEpoch);
                handle = created.Value;
                return created.IsSuccess;
            }
        }

        handle = default;
        return false;
    }

    private bool TryResolve(RuntimeHandle entity, out EntitySlot? slot)
    {
        slot = null;
        if (entity.WorldEpoch != WorldEpoch || !_slots.TryGetValue(entity.Index, out EntitySlot? candidate))
        {
            return false;
        }

        if (!candidate.Alive || candidate.Generation != entity.Generation)
        {
            return false;
        }

        slot = candidate;
        return true;
    }

    private sealed class EntitySlot
    {
        public EntitySlot(StableId stableId, int index, uint generation)
        {
            StableId = stableId;
            Index = index;
            Generation = generation;
            Alive = true;
        }

        public StableId StableId { get; }

        public int Index { get; }

        public uint Generation { get; set; }

        public bool Alive { get; set; }

        public Dictionary<Type, object> Components { get; } = new();
    }
}

internal sealed class ProjectileTestHarness
{
    private int _sequence;

    public ProjectileTestHarness(
        bool registerBuiltIns = true,
        bool useProjection = false,
        ulong seed = ProjectileTestData.DefaultSeed,
        WorldId? world = null,
        MotionModelRegistry? models = null)
    {
        Models = models ?? new MotionModelRegistry(registerBuiltIns);
        Definitions = new ProjectileDefinitionRegistry(Models);
        Clock = new FakeProjectileClock();
        World = world ?? ProjectileTestData.World;
        Random = new ProjectileRandomService(World, seed);
        Spatial = new FakeSpatialQueryService();
        Resolver = new FakeTargetResolver();
        Projection = useProjection ? new FakeProjectileProjection() : null;
        Registry = new ProjectileRegistry(World, seed, Definitions, Clock, Random, Projection);
        Processor = new ProjectileProcessor(Registry, Spatial, Resolver, Clock, Random);
    }

    public WorldId World { get; }

    public MotionModelRegistry Models { get; }

    public ProjectileDefinitionRegistry Definitions { get; }

    public FakeProjectileClock Clock { get; }

    public ProjectileRandomService Random { get; }

    public FakeSpatialQueryService Spatial { get; }

    public FakeTargetResolver Resolver { get; }

    public FakeProjectileProjection? Projection { get; }

    public ProjectileRegistry Registry { get; }

    public ProjectileProcessor Processor { get; }

    public ProjectileDefinition Register(ProjectileDefinition definition)
    {
        Result<Unit> result = Definitions.Register(definition);
        Assert.True(result.IsSuccess, result.Error.Message);
        return definition;
    }

    public ProjectileSpawnCommand NextCommand(
        DefinitionRef definition,
        ObjectRef owner,
        ObjectRef? target,
        SpatialAnchor position,
        SpatialCoordinate velocity,
        CausalityId? causality = null,
        CommandId? commandId = null,
        SchemaId? schema = null,
        int schemaVersion = ProjectileSchemas.SpawnCommandSchemaVersion)
    {
        int sequence = ++_sequence;
        return new ProjectileSpawnCommand(
            commandId ?? new CommandId(ProjectileTestData.Stable(0x100, (ulong)sequence)),
            schema ?? ProjectileSchemas.SpawnCommandSchema,
            schemaVersion,
            definition,
            owner,
            target,
            position,
            velocity,
            causality ?? new CausalityId(ProjectileTestData.Stable(0x200, (ulong)sequence)));
    }

    public Result<StableId> Spawn(
        DefinitionRef definition,
        SpatialAnchor position,
        SpatialCoordinate velocity,
        ObjectRef? owner = null,
        ObjectRef? target = null,
        CausalityId? causality = null,
        CommandId? commandId = null,
        SchemaId? schema = null,
        int schemaVersion = ProjectileSchemas.SpawnCommandSchemaVersion)
    {
        return Registry.Spawn(NextCommand(
            definition,
            owner ?? ProjectileTestData.Owner(),
            target,
            position,
            velocity,
            causality,
            commandId,
            schema,
            schemaVersion));
    }

    public StableId SpawnOk(
        DefinitionRef definition,
        SpatialAnchor position,
        SpatialCoordinate velocity,
        ObjectRef? owner = null,
        ObjectRef? target = null,
        CausalityId? causality = null)
    {
        Result<StableId> result = Spawn(definition, position, velocity, owner, target, causality);
        Assert.True(result.IsSuccess, result.Error.Message);
        return result.Value;
    }

    public ProjectileDefinition RegisterAndSpawnDefinition(
        ProjectileDefinition definition,
        out StableId projectileId,
        SpatialAnchor? position = null,
        SpatialCoordinate? velocity = null,
        ObjectRef? target = null)
    {
        Register(definition);
        projectileId = SpawnOk(
            definition.Definition,
            position ?? ProjectileTestData.Anchor(0),
            velocity ?? new SpatialCoordinate(0, 0, 0),
            target: target);
        return definition;
    }

    public ProjectileState GetOk(StableId projectileId)
    {
        Result<ProjectileState> result = Registry.Get(projectileId);
        Assert.True(result.IsSuccess, result.Error.Message);
        return result.Value;
    }
}

public sealed class ProjectileTestSupportTests
{
    [Fact]
    public void Harness_DefaultConstruction_RegistersBuiltInModelsAndFrame()
    {
        ProjectileTestHarness harness = new();
        Assert.True(harness.Definitions.Register(ProjectileTestData.Definition()).IsSuccess);
        Result<IMotionModel> linear = harness.Models.Get(ProjectileMotionModelKinds.Linear);
        Assert.True(linear.IsSuccess);
        Assert.Equal(ProjectileMotionModelKinds.Linear, linear.Value.Kind);
    }

    [Fact]
    public void FakeEntityStore_CreateSetReadDestroy_BehavesAsEntityStore()
    {
        FakeEntityStore store = new();
        Result<RuntimeHandle> created = store.CreateEntity(ProjectileTestData.Stable(1));
        Assert.True(created.IsSuccess);
        Assert.True(store.Set(created.Value, new ProjectilePositionComponent(1, 2, 3)).IsSuccess);
        Result<ProjectilePositionComponent> read = store.Read<ProjectilePositionComponent>(created.Value);
        Assert.True(read.IsSuccess);
        Assert.Equal(new ProjectilePositionComponent(1, 2, 3), read.Value);
        Assert.True(store.DestroyEntity(created.Value).IsSuccess);
        Assert.False(store.IsAlive(created.Value));
    }
}
