using System.Buffers.Binary;
using System.Globalization;
using System.Numerics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Gsr.Abstractions.Commands;
using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Lifecycle;
using Gsr.Abstractions.Messages;
using Gsr.Abstractions.Numerics;
using Gsr.Abstractions.Results;
using Gsr.Abstractions.Serialization;
using Gsr.Domains.Agriculture.Contracts;
using Gsr.Domains.Agriculture.Runtime;
using Gsr.Domains.CalendarWeather.Contracts;
using Gsr.Domains.CalendarWeather.Runtime;
using Gsr.Domains.Combat.Contracts;
using Gsr.Domains.Combat.Runtime;
using Gsr.Events.Contracts;
using Gsr.Fields.Contracts;
using Gsr.Integrations.CombatAgriculture;
using Gsr.Mods.Contracts;
using Gsr.Mods.Dsl;
using Gsr.Mods.Runtime;
using Gsr.Persistence.Contracts;
using Gsr.Persistence.Json;
using Gsr.Rules.Abstractions;
using Gsr.Rules.Runtime.Compilation;
using Gsr.Rules.Runtime.Execution;
using Gsr.Rules.Runtime.Instances;
using Gsr.Rules.Runtime.Lifecycle;
using Gsr.Rules.Runtime.Targets;
using Gsr.Rules.Runtime.Triggers;
using Gsr.Runtime.Commands;
using Gsr.Runtime.Random;
using Gsr.Scheduling.Contracts;
using Gsr.Spatial.Contracts;
using Gsr.Spatial.Grid;
using Gsr.Time.Contracts;
using Gsr.Time.Runtime;

namespace Gsr.Sample.FireToFertility;

/// <summary>Strongly typed configuration of the fire-to-fertility sample scenario.</summary>
public sealed record FireToFertilityConfig(
    WorldId World,
    ulong WorldSeed,
    ReadOnlyMemory<byte>? RuleDslOverride = null,
    Fixed64? FireDamageAmount = null,
    long SeasonTick = 10)
{
    public static WorldId DefaultWorld { get; } = new(0x1001, 0x2002);

    public static FireToFertilityConfig Default { get; } = new(DefaultWorld, 0x5EEDUL);
}

/// <summary>Committed damage fact recorded by the scenario.</summary>
public sealed record FireToFertilityDamageRecord(
    EventId EventId,
    ObjectRef Source,
    ObjectRef Target,
    string DamageType,
    Fixed64 AmountApplied,
    Fixed64 HealthDelta,
    ushort ComponentOrdinal,
    long TargetVersion);

/// <summary>Committed event metadata recorded by the scenario in deterministic delivery order.</summary>
public sealed record FireToFertilityEventRecord(
    EventId EventId,
    EventTypeId EventType,
    SchemaId Schema,
    int SchemaVersion,
    long Tick);

/// <summary>Final soil fertility state of one plot.</summary>
public sealed record FireToFertilityPlotState(
    ObjectRef Plot,
    Fixed64 Fertility,
    long Version,
    IReadOnlyList<string> CrossedThresholdIds);

/// <summary>Final crop quality state of one crop.</summary>
public sealed record FireToFertilityCropQuality(
    StableId CropId,
    ObjectRef Plot,
    long SeasonOrdinal,
    string SeasonKey,
    Fixed64 Quality,
    string GrowthStageId,
    long Version,
    string CalculatorId,
    int CalculatorVersion);

/// <summary>Strongly typed result of the complete fire-to-fertility scenario.</summary>
public sealed record FireToFertilityResult(
    IReadOnlyList<FireToFertilityDamageRecord> DamageEvents,
    IReadOnlyList<FireToFertilityEventRecord> Events,
    IReadOnlyList<FireToFertilityPlotState> Plots,
    IReadOnlyList<FireToFertilityCropQuality> CropQualities,
    long ActivationCount,
    string ModContentHash,
    string RulePlanHash,
    string StateHash)
{
    public int ThresholdCrossedEventCount => Events.Count(
        static entry => string.Equals(
            entry.EventType.Value,
            AgricultureEventSchemas.SoilFertilityThresholdCrossedEventTypeIdValue,
            StringComparison.Ordinal));
}

/// <summary>Outcome of one combat damage delivery step.</summary>
public sealed record FireToFertilityDamageStep(
    DamageResult DamageResult,
    IReadOnlyList<RuleDiagnostic> Diagnostics,
    IReadOnlyList<ICommand> Commands);

/// <summary>Outcome of one season boundary processing step.</summary>
public sealed record FireToFertilitySeasonStep(
    IReadOnlyList<SeasonStarted> SeasonEvents,
    IReadOnlyList<ICommand> Commands,
    IReadOnlyList<RuleDiagnostic> Diagnostics);

/// <summary>
/// Strongly typed, explicit snapshot of all authoritative scenario state. It composes real domain snapshot DTOs
/// and schema-versioned participant chunks; unknown optional opaque records are preserved verbatim.
/// </summary>
public sealed record FireToFertilitySnapshot(
    WorldId World,
    ulong WorldSeed,
    ReadOnlyMemory<byte> RuleDslJson,
    ModManifest Manifest,
    string RulePlanHash,
    long CompletedTick,
    IReadOnlyList<TimeDomainState> TimeDomains,
    HealthResourceStoreSnapshot Health,
    IReadOnlyList<SnapshotChunk> AgricultureChunks,
    CropSnapshot Crop,
    SpatialIndexSnapshot Spatial,
    CalendarWeatherProcessorSnapshot Calendar,
    IReadOnlyList<RuleInstanceRecord> RuleInstances,
    IReadOnlyList<OpaqueRecord> OpaqueRecords);

/// <summary>
/// Runnable cross-domain composition of combat damage, rule evaluation, spatial target selection, agriculture
/// soil transactions, calendar season boundaries and crop quality settlement. The scenario never modifies core
/// domain contracts: it only composes public domain services and integration adapters.
/// </summary>
public sealed class FireToFertilityScenario
{
    public const string CalendarKey = "gsr.sample.calendar";
    public const string CalendarSeasonSpring = "spring";
    public const string CalendarSeasonSummer = "summer";
    public const string ThresholdId = "fertile";
    public const string FrameIdValue = "gsr.sample.spatial.frame";
    public const string RuleTriggerKindValue = "gsr.events.event-type";
    public const string PlotResolverIdValue = "gsr.spatial.plots-within-radius-of-event-subject";
    public const string PlotTargetSchemaValue = "gsr.spatial.query.plots";
    public const string ActionCapabilityId = "action.gsr.agriculture.add-soil-amendment";
    public const string ModContentIdSuffix = "rule-dsl";
    public const string RuleRelativeFilePath = "rules/fire-to-fertility.json";
    public const string DefaultIssuer = "sample.firetofertility";
    public const string DefaultRuntimeVersion = "1.0.0";

    private static readonly TimeDomainId GameDomain = new("gsr.time.game");
    private static readonly TimeDomainId SimulationTickDomainId = new("gsr.tick");
    private static readonly ObjectKindId ActorKind = ObjectKindId.Create("gsr.test.actor").Value;
    private static readonly ObjectKindId PlotKind = ObjectKindId.Create(AgricultureObjectKinds.Plot).Value;
    private static readonly StableId SourceId = new(0x2001, 1);
    private static readonly StableId TargetId = new(0x2001, 2);
    private static readonly StableId PlotOneId = new(0x3001, 1);
    private static readonly StableId PlotTwoId = new(0x3001, 2);
    private static readonly Fixed64 InitialFertility = Fixed64.One;
    private static readonly Fixed64 ThresholdFertility = FixedMath.Divide(
        Fixed64.FromInt64(6),
        Fixed64.FromInt64(5),
        FixedRoundingMode.ToEven);
    private static readonly Fixed64 DefaultFireDamage = Fixed64.FromInt64(10);

    private readonly WorldId _world;
    private readonly ulong _worldSeed;
    private readonly byte[] _ruleJson;
    private readonly ModManifest _manifest;
    private readonly CompiledRulePlan _plan;
    private readonly TimeDomainService _timeService;
    private readonly SeasonBoundaryProcessor _calendarProcessor;
    private readonly HealthResourceStore _healthStore;
    private readonly DamagePipeline _damagePipeline;
    private readonly PlotRegistry _plots;
    private readonly SoilFertilityCommandHandler _soilHandler;
    private readonly CropGrowthProcessor _cropProcessor;
    private readonly GridSpatialIndex _spatialIndex;
    private readonly TriggerIndex _triggerIndex;
    private readonly RuleInstanceStore _ruleInstanceStore;
    private readonly RuleEvaluator _ruleEvaluator;
    private readonly RecordingCommitCoordinator _recordingCoordinator;
    private readonly FireToFertilityQueryContext _queryContext;
    private readonly SeasonStartedAgricultureHandler _seasonHandler;
    private readonly OpaqueRecordStore _opaqueRecords;
    private readonly List<EventEnvelope> _eventLog = new();
    private readonly HashSet<EventId> _eventIds = new();
    private readonly List<DamageResolved> _damageLog = new();
    private readonly HashSet<EventId> _damageIds = new();

    private FireToFertilityScenario(
        WorldId world,
        ulong worldSeed,
        byte[] ruleJson,
        ModManifest manifest,
        CompiledRulePlan plan,
        TimeDomainService timeService,
        SeasonBoundaryProcessor calendarProcessor,
        HealthResourceStore healthStore,
        DamagePipeline damagePipeline,
        PlotRegistry plots,
        SoilFertilityCommandHandler soilHandler,
        CropGrowthProcessor cropProcessor,
        GridSpatialIndex spatialIndex,
        TriggerIndex triggerIndex,
        RuleInstanceStore ruleInstanceStore,
        RuleEvaluator ruleEvaluator,
        RecordingCommitCoordinator recordingCoordinator,
        FireToFertilityQueryContext queryContext,
        SeasonStartedAgricultureHandler seasonHandler,
        OpaqueRecordStore opaqueRecords)
    {
        _world = world;
        _worldSeed = worldSeed;
        _ruleJson = ruleJson;
        _manifest = manifest;
        _plan = plan;
        _timeService = timeService;
        _calendarProcessor = calendarProcessor;
        _healthStore = healthStore;
        _damagePipeline = damagePipeline;
        _plots = plots;
        _soilHandler = soilHandler;
        _cropProcessor = cropProcessor;
        _spatialIndex = spatialIndex;
        _triggerIndex = triggerIndex;
        _ruleInstanceStore = ruleInstanceStore;
        _ruleEvaluator = ruleEvaluator;
        _recordingCoordinator = recordingCoordinator;
        _queryContext = queryContext;
        _seasonHandler = seasonHandler;
        _opaqueRecords = opaqueRecords;
    }

    /// <summary>Current simulation tick.</summary>
    public long CurrentTick => _timeService.CurrentTick.Value;

    /// <summary>Creates a configured scenario with default plots, crops, definitions, spatial anchors and rule instance.</summary>
    public static Result<FireToFertilityScenario> Create(FireToFertilityConfig? config)
    {
        if (config is null)
        {
            return Failure<FireToFertilityScenario>(ErrorCode.InvalidArgument, "Scenario configuration is null.");
        }

        if (config.World.IsEmpty)
        {
            return Failure<FireToFertilityScenario>(
                ErrorCode.ValidationFailed,
                "Scenario world identifier is empty.");
        }

        if (config.SeasonTick <= 0)
        {
            return Failure<FireToFertilityScenario>(
                ErrorCode.ValidationFailed,
                "Scenario season tick must be positive.");
        }

        Fixed64 configuredDamage = config.FireDamageAmount ?? DefaultFireDamage;
        if (configuredDamage.Raw < 0)
        {
            return Failure<FireToFertilityScenario>(
                ErrorCode.ValidationFailed,
                "Scenario fire damage amount must be non-negative.");
        }

        Result<byte[]> fixtureResult = ResolveRuleJson(config.RuleDslOverride);
        if (!fixtureResult.IsSuccess)
        {
            return Result<FireToFertilityScenario>.Failure(fixtureResult.Error);
        }

        byte[] ruleJson = fixtureResult.Value;
        Result<TriggerPayloadSchemaRegistry> triggerSchemas = CreateTriggerSchemas();
        if (!triggerSchemas.IsSuccess)
        {
            return Result<FireToFertilityScenario>.Failure(triggerSchemas.Error);
        }

        Result<ActionParameterSchemaRegistry> actionSchemas = CreateActionSchemas();
        if (!actionSchemas.IsSuccess)
        {
            return Result<FireToFertilityScenario>.Failure(actionSchemas.Error);
        }

        Result<RuleArtifacts> artifacts = BuildRuleArtifacts(
            ruleJson,
            triggerSchemas.Value,
            actionSchemas.Value,
            expectedManifest: null,
            expectedPlanHash: null);
        if (!artifacts.IsSuccess)
        {
            return Result<FireToFertilityScenario>.Failure(artifacts.Error);
        }

        TimeDomainService timeService = CreateInitialTimeService();
        CalendarService calendars = new(timeService, GameDomain);
        Result<Unit> calendarRegistered = calendars.RegisterCalendar(CreateCalendarDefinition());
        if (!calendarRegistered.IsSuccess)
        {
            return Result<FireToFertilityScenario>.Failure(calendarRegistered.Error);
        }

        SeasonBoundaryProcessor calendarProcessor = new(calendars);
        Result<SeasonBoundaryProcessResult> baseline = calendarProcessor.AdvanceTo(0);
        if (!baseline.IsSuccess)
        {
            return Result<FireToFertilityScenario>.Failure(baseline.Error);
        }

        HealthResourceStore healthStore = new();
        ObjectRef target = CreateObjectRef(config.World, ActorKind, TargetId);
        Result<Unit> healthCreated = healthStore.Create(
            target,
            Fixed64.FromInt64(100),
            Fixed64.FromInt64(100),
            Fixed64.Zero);
        if (!healthCreated.IsSuccess)
        {
            return Result<FireToFertilityScenario>.Failure(healthCreated.Error);
        }

        DamagePipeline damagePipeline = new(healthStore);
        FieldStore fieldStore = new();
        PlotRegistry plots = new();
        Result<SoilFertilityFieldDefinition> soilDefinitionResult = CreateSoilDefinition();
        if (!soilDefinitionResult.IsSuccess)
        {
            return Result<FireToFertilityScenario>.Failure(soilDefinitionResult.Error);
        }

        SoilFertilityFieldDefinition soilDefinition = soilDefinitionResult.Value;
        Result<Unit> soilRegistered = SoilFertilityFields.Register(fieldStore, soilDefinition);
        if (!soilRegistered.IsSuccess)
        {
            return Result<FireToFertilityScenario>.Failure(soilRegistered.Error);
        }

        Result<SpatialFrameId> frameIdResult = SpatialFrameId.Create(FrameIdValue);
        if (!frameIdResult.IsSuccess)
        {
            return Result<FireToFertilityScenario>.Failure(frameIdResult.Error);
        }

        SpatialFrameId frameId = frameIdResult.Value;
        SpatialAnchor plotOneAnchor = new(frameId, new SpatialCoordinate(600, 0, 0));
        SpatialAnchor plotTwoAnchor = new(frameId, new SpatialCoordinate(-600, 0, 0));
        Result<(ObjectRef PlotOne, ObjectRef PlotTwo)> plotsResult = CreateDefaultPlots(
            config.World,
            fieldStore,
            plots,
            soilDefinition,
            plotOneAnchor,
            plotTwoAnchor);
        if (!plotsResult.IsSuccess)
        {
            return Result<FireToFertilityScenario>.Failure(plotsResult.Error);
        }

        ObjectRef plotOne = plotsResult.Value.PlotOne;
        ObjectRef plotTwo = plotsResult.Value.PlotTwo;
        Result<GridSpatialIndex> spatialResult = CreateSpatialIndex(
            config.World,
            plotOne,
            plotOneAnchor,
            plotTwo,
            plotTwoAnchor,
            target);
        if (!spatialResult.IsSuccess)
        {
            return Result<FireToFertilityScenario>.Failure(spatialResult.Error);
        }

        GridSpatialIndex spatialIndex = spatialResult.Value;
        SoilFertilityCommandHandler soilHandler = new(fieldStore, plots, soilDefinition);
        SoilFertilityReader soilReader = new(soilHandler);
        CropDefinitionRegistry cropDefinitions = new();
        Result<CropDefinition> cropDefinition = CreateCropDefinition();
        if (!cropDefinition.IsSuccess)
        {
            return Result<FireToFertilityScenario>.Failure(cropDefinition.Error);
        }

        Result<Unit> cropRegistered = cropDefinitions.Register(cropDefinition.Value);
        if (!cropRegistered.IsSuccess)
        {
            return Result<FireToFertilityScenario>.Failure(cropRegistered.Error);
        }

        RngService random = new(config.World, config.WorldSeed);
        CropGrowthProcessor cropProcessor = new(
            config.World,
            cropDefinitions,
            plots,
            new CropQualityCalculator(),
            soilReader,
            random);
        AgricultureCommandService agriculture = new(soilHandler, cropProcessor);
        Result<Unit> sowResult = SowDefaultCrops(config.World, cropProcessor, plots, cropDefinition.Value);
        if (!sowResult.IsSuccess)
        {
            return Result<FireToFertilityScenario>.Failure(sowResult.Error);
        }

        StableId ruleInstanceId = DeriveWorldStableId(config.World, "sample.firetofertility.rule-instance", 1);
        Result<RuleRuntimeParts> runtime = CreateRuleRuntimeParts(
            config.World,
            timeService,
            artifacts.Value.Plan,
            ruleInstanceId,
            restoredInstances: null,
            agriculture,
            spatialIndex,
            plots,
            soilHandler,
            cropProcessor,
            triggerSchemas.Value,
            actionSchemas.Value);
        if (!runtime.IsSuccess)
        {
            return Result<FireToFertilityScenario>.Failure(runtime.Error);
        }

        RuleRuntimeParts parts = runtime.Value;
        FireToFertilityScenario scenario = new(
            config.World,
            config.WorldSeed,
            ruleJson,
            artifacts.Value.Manifest,
            artifacts.Value.Plan,
            timeService,
            calendarProcessor,
            healthStore,
            damagePipeline,
            plots,
            soilHandler,
            cropProcessor,
            spatialIndex,
            parts.TriggerIndex,
            parts.RuleInstances,
            parts.Evaluator,
            parts.RecordingCoordinator,
            parts.QueryContext,
            parts.SeasonHandler,
            new OpaqueRecordStore());
        return Result<FireToFertilityScenario>.Success(scenario);
    }

    /// <summary>Runs the default E2E script for a world and seed using the checked-in fixture.</summary>
    public static Result<FireToFertilityResult> Run(WorldId world, ulong worldSeed)
        => Run(new FireToFertilityConfig(world, worldSeed));

    /// <summary>Runs the default E2E script: fire damage then the next season boundary, returning typed results.</summary>
    public static Result<FireToFertilityResult> Run(FireToFertilityConfig? config)
    {
        Result<FireToFertilityScenario> created = Create(config);
        if (!created.IsSuccess)
        {
            return Result<FireToFertilityResult>.Failure(created.Error);
        }

        FireToFertilityScenario scenario = created.Value;
        FireToFertilityConfig effective = config!;
        Fixed64 damageAmount = effective.FireDamageAmount ?? DefaultFireDamage;
        ObjectRef source = CreateObjectRef(effective.World, ActorKind, SourceId);
        ObjectRef target = CreateObjectRef(effective.World, ActorKind, TargetId);
        CausalityId damageCausality = DeriveWorldCausality(effective.World, "sample.firetofertility.damage", 1);
        DamagePacket packet = new(
            source,
            target,
            [new DamageComponent(new DamageTypeId("fire"), damageAmount, Fixed64.Zero)],
            damageCausality,
            null,
            0);
        Result<FireToFertilityDamageStep> damage = scenario.DeliverDamage(packet, tick: 1);
        if (!damage.IsSuccess)
        {
            return Result<FireToFertilityResult>.Failure(damage.Error);
        }

        Result<FireToFertilitySeasonStep> season = scenario.ProcessSeasonBoundary(effective.SeasonTick);
        if (!season.IsSuccess)
        {
            return Result<FireToFertilityResult>.Failure(season.Error);
        }

        return Result<FireToFertilityResult>.Success(scenario.BuildResult());
    }

    /// <summary>Advances time to the requested tick, resolving combat and delivering each committed damage event.</summary>
    public Result<FireToFertilityDamageStep> DeliverDamage(DamagePacket packet, long tick)
    {
        if (packet is null)
        {
            return Result<FireToFertilityDamageStep>.Failure(new GsrError(
                ErrorCode.InvalidArgument,
                "Damage packet is null."));
        }

        Result<Unit> advance = AdvanceTickTo(tick);
        if (!advance.IsSuccess)
        {
            return Result<FireToFertilityDamageStep>.Failure(advance.Error);
        }

        CombatReadContext combatContext = new(tick, packet.Causality);
        DamageResult damageResult = _damagePipeline.Resolve(packet, in combatContext);
        if (!damageResult.Succeeded)
        {
            ErrorCode code = damageResult.ErrorCode == ErrorCode.None
                ? ErrorCode.DomainRejected
                : damageResult.ErrorCode;
            return Result<FireToFertilityDamageStep>.Failure(new GsrError(
                code,
                damageResult.Reason ?? "Combat damage resolution failed."));
        }

        List<RuleDiagnostic> diagnostics = new();
        List<ICommand> commands = new();
        for (int index = 0; index < damageResult.DamageEvents.Count; index++)
        {
            DamageResolved damageEvent = damageResult.DamageEvents[index];
            Result<EventEnvelope> envelope = CreateDamageEnvelope(damageEvent, tick);
            if (!envelope.IsSuccess)
            {
                return Result<FireToFertilityDamageStep>.Failure(envelope.Error);
            }

            AddEvent(envelope.Value);
            if (_damageIds.Add(envelope.Value.Id))
            {
                _damageLog.Add(damageEvent);
            }

            Result<IReadOnlyList<ICommand>> dispatch = DispatchCombatEvent(
                envelope.Value,
                damageEvent,
                tick,
                diagnostics);
            if (!dispatch.IsSuccess)
            {
                return Result<FireToFertilityDamageStep>.Failure(dispatch.Error);
            }

            for (int commandIndex = 0; commandIndex < dispatch.Value.Count; commandIndex++)
            {
                commands.Add(dispatch.Value[commandIndex]);
            }
        }

        CollectCommittedEvents(diagnostics);
        return Result<FireToFertilityDamageStep>.Success(new FireToFertilityDamageStep(
            damageResult,
            Array.AsReadOnly(diagnostics.ToArray()),
            Array.AsReadOnly(commands.ToArray())));
    }

    /// <summary>Re-delivers an already built combat event envelope through the rule runtime and commit path.</summary>
    public Result<FireToFertilityDamageStep> RedeliverCombatEvent(EventEnvelope envelope, long tick)
    {
        if (envelope is null)
        {
            return Result<FireToFertilityDamageStep>.Failure(new GsrError(
                ErrorCode.InvalidArgument,
                "Combat event envelope is null."));
        }

        Result<Unit> advance = AdvanceTickTo(tick);
        if (!advance.IsSuccess)
        {
            return Result<FireToFertilityDamageStep>.Failure(advance.Error);
        }

        Result<DamageResolved> decoded = FireToFertilityDamagePayloadCodec.Decode(envelope.Payload);
        if (!decoded.IsSuccess)
        {
            return Result<FireToFertilityDamageStep>.Failure(decoded.Error);
        }

        List<RuleDiagnostic> diagnostics = new();
        Result<IReadOnlyList<ICommand>> dispatch = DispatchCombatEvent(
            envelope,
            decoded.Value,
            tick,
            diagnostics);
        if (!dispatch.IsSuccess)
        {
            return Result<FireToFertilityDamageStep>.Failure(dispatch.Error);
        }

        CollectCommittedEvents(diagnostics);
        DamageResult result = new(
            true,
            null,
            ErrorCode.None,
            null)
        {
            DamageEvents = Array.AsReadOnly(new[] { decoded.Value }),
        };
        return Result<FireToFertilityDamageStep>.Success(new FireToFertilityDamageStep(
            result,
            Array.AsReadOnly(diagnostics.ToArray()),
            dispatch.Value));
    }

    /// <summary>Advances calendar processing to the current logical game time and commits mapped season commands.</summary>
    public Result<FireToFertilitySeasonStep> ProcessSeasonBoundary(long tick)
    {
        Result<Unit> advance = AdvanceTickTo(tick);
        if (!advance.IsSuccess)
        {
            return Result<FireToFertilitySeasonStep>.Failure(advance.Error);
        }

        Result<SeasonBoundaryProcessResult> processed = _calendarProcessor.AdvanceToCurrentTime();
        if (!processed.IsSuccess)
        {
            return Result<FireToFertilitySeasonStep>.Failure(processed.Error);
        }

        List<SeasonStarted> seasonEvents = new();
        List<ICommand> commands = new();
        List<RuleDiagnostic> diagnostics = new();
        for (int index = 0; index < processed.Value.EventIntents.Count; index++)
        {
            SeasonStarted seasonStarted = processed.Value.EventIntents[index];
            if (seasonStarted.SeasonOrdinal <= 0)
            {
                continue;
            }

            seasonEvents.Add(seasonStarted);
            Result<FireToFertilitySeasonStep> delivered = DeliverSeasonStarted(
                seasonStarted,
                DeriveSeasonEventId(seasonStarted),
                DeriveSeasonCausality(seasonStarted.SeasonOrdinal),
                tick);
            if (!delivered.IsSuccess)
            {
                return delivered;
            }

            for (int commandIndex = 0; commandIndex < delivered.Value.Commands.Count; commandIndex++)
            {
                commands.Add(delivered.Value.Commands[commandIndex]);
            }

            for (int diagnosticIndex = 0; diagnosticIndex < delivered.Value.Diagnostics.Count; diagnosticIndex++)
            {
                diagnostics.Add(delivered.Value.Diagnostics[diagnosticIndex]);
            }
        }

        return Result<FireToFertilitySeasonStep>.Success(new FireToFertilitySeasonStep(
            Array.AsReadOnly(seasonEvents.ToArray()),
            Array.AsReadOnly(commands.ToArray()),
            Array.AsReadOnly(diagnostics.ToArray())));
    }

    /// <summary>Delivers one typed season event through the integration handler and commits its proposed commands.</summary>
    public Result<FireToFertilitySeasonStep> DeliverSeasonStarted(
        SeasonStarted gameEvent,
        EventId eventId,
        CausalityId causality,
        long tick)
    {
        if (gameEvent is null)
        {
            return Result<FireToFertilitySeasonStep>.Failure(new GsrError(
                ErrorCode.InvalidArgument,
                "SeasonStarted event is null."));
        }

        Result<Unit> advance = AdvanceTickTo(tick);
        if (!advance.IsSuccess)
        {
            return Result<FireToFertilitySeasonStep>.Failure(advance.Error);
        }

        EventHandlingContext handlingContext = new(
            _world,
            tick,
            eventId,
            SimulationTickDomainId,
            causality,
            null,
            0,
            0,
            64);
        RecordingProposalSink sink = new();
        Result<Unit> handled = _seasonHandler.Handle(in gameEvent, in handlingContext, sink);
        if (!handled.IsSuccess)
        {
            return Result<FireToFertilitySeasonStep>.Failure(handled.Error);
        }

        IntentBuffer buffer = new("sample.firetofertility.season-adapter", 0);
        for (int index = 0; index < sink.Commands.Count; index++)
        {
            Result<Unit> add = buffer.Add(sink.Commands[index]);
            if (!add.IsSuccess)
            {
                return Result<FireToFertilitySeasonStep>.Failure(add.Error);
            }
        }

        _recordingCoordinator.Commit(tick, [buffer]);
        List<RuleDiagnostic> diagnostics = new();
        CollectCommittedEvents(diagnostics);
        return Result<FireToFertilitySeasonStep>.Success(new FireToFertilitySeasonStep(
            Array.AsReadOnly(new[] { gameEvent }),
            Array.AsReadOnly(sink.Commands.ToArray()),
            Array.AsReadOnly(diagnostics.ToArray())));
    }

    /// <summary>Retires a plot through its public registry lifecycle transition.</summary>
    public Result<PlotSnapshot> RetirePlot(ObjectRef plot, long expectedVersion)
        => _plots.Retire(plot, expectedVersion);

    /// <summary>Adds an unknown optional opaque record that must survive snapshot/restore unchanged.</summary>
    public Result<Unit> AddOptionalOpaqueRecord(OpaqueRecord record) => _opaqueRecords.Add(record);

    /// <summary>Exports all opaque records currently preserved by the scenario.</summary>
    public IReadOnlyList<OpaqueRecord> ExportOpaqueRecords() => _opaqueRecords.GetAll();

    /// <summary>Captures a strongly typed snapshot of all authoritative state.</summary>
    public FireToFertilitySnapshot SaveSnapshot()
    {
        SnapshotContext context = new(
            _world,
            CurrentTick,
            0,
            DefaultRuntimeVersion,
            _manifest.ContentHash);
        AgricultureSnapshotParticipant participant = new(_soilHandler);
        IReadOnlyList<SnapshotChunk> agricultureChunks = participant.Capture(in context);
        Result<TimeDomainState> gameDomain = _timeService.GetDomain(GameDomain);
        TimeDomainState[] timeStates = gameDomain.IsSuccess
            ? [gameDomain.Value]
            : [];
        OpaqueRecord[] opaque = _opaqueRecords.GetAll().ToArray();
        Array.Sort(opaque, CompareOpaqueRecords);
        IReadOnlyList<RuleInstanceRecord> instances = _ruleInstanceStore.GetAll();
        return new FireToFertilitySnapshot(
            _world,
            _worldSeed,
            new ReadOnlyMemory<byte>(_ruleJson.ToArray()),
            _manifest,
            _plan.PlanHash,
            CurrentTick,
            Array.AsReadOnly(timeStates),
            _healthStore.ExportSnapshot(),
            agricultureChunks,
            _cropProcessor.ExportSnapshot(),
            _spatialIndex.ExportSnapshot(),
            _calendarProcessor.ExportSnapshot(),
            instances,
            Array.AsReadOnly(opaque));
    }

    /// <summary>Restores a full scenario from a previously captured snapshot.</summary>
    public static Result<FireToFertilityScenario> LoadSnapshot(FireToFertilitySnapshot? snapshot)
    {
        if (snapshot is null)
        {
            return Failure<FireToFertilityScenario>(ErrorCode.InvalidArgument, "Scenario snapshot is null.");
        }

        if (snapshot.World.IsEmpty)
        {
            return Failure<FireToFertilityScenario>(
                ErrorCode.ValidationFailed,
                "Scenario snapshot world identifier is empty.");
        }

        if (snapshot.RuleDslJson.IsEmpty)
        {
            return Failure<FireToFertilityScenario>(
                ErrorCode.ValidationFailed,
                "Scenario snapshot rule DSL bytes are empty.");
        }

        if (snapshot.Manifest is null ||
            snapshot.TimeDomains is null ||
            snapshot.Health is null ||
            snapshot.AgricultureChunks is null ||
            snapshot.Crop is null ||
            snapshot.Spatial is null ||
            snapshot.Calendar is null ||
            snapshot.RuleInstances is null ||
            snapshot.OpaqueRecords is null)
        {
            return Failure<FireToFertilityScenario>(
                ErrorCode.ValidationFailed,
                "Scenario snapshot contains a null component.");
        }

        if (snapshot.CompletedTick < 0)
        {
            return Failure<FireToFertilityScenario>(
                ErrorCode.ValidationFailed,
                "Scenario snapshot completed tick is negative.");
        }

        bool hasGameDomain = false;
        for (int index = 0; index < snapshot.TimeDomains.Count; index++)
        {
            if (snapshot.TimeDomains[index].Id == GameDomain)
            {
                hasGameDomain = true;
                break;
            }
        }

        if (!hasGameDomain)
        {
            return Failure<FireToFertilityScenario>(
                ErrorCode.ValidationFailed,
                "Scenario snapshot does not contain the game time domain.");
        }

        TimeDomainService timeService;
        try
        {
            timeService = new TimeDomainService(
                new SimulationTick(snapshot.CompletedTick),
                snapshot.TimeDomains);
        }
        catch (ArgumentException exception)
        {
            return Failure<FireToFertilityScenario>(
                ErrorCode.CorruptData,
                "Scenario snapshot time domain state is invalid: " + exception.Message);
        }

        HealthResourceStore healthStore = new();
        Result<Unit> healthRestored = healthStore.Restore(snapshot.Health);
        if (!healthRestored.IsSuccess)
        {
            return Result<FireToFertilityScenario>.Failure(healthRestored.Error);
        }

        FieldStore fieldStore = new();
        PlotRegistry plots = new();
        Result<SoilFertilityFieldDefinition> soilDefinitionResult = CreateSoilDefinition();
        if (!soilDefinitionResult.IsSuccess)
        {
            return Result<FireToFertilityScenario>.Failure(soilDefinitionResult.Error);
        }

        SoilFertilityFieldDefinition soilDefinition = soilDefinitionResult.Value;
        SoilFertilityCommandHandler soilHandler = new(fieldStore, plots, soilDefinition);
        AgricultureSnapshotParticipant participant = new(soilHandler);
        SnapshotContext context = new(
            snapshot.World,
            snapshot.CompletedTick,
            0,
            DefaultRuntimeVersion,
            snapshot.Manifest.ContentHash);
        RestoreIdentityDirectory identities = new(snapshot.World);
        Result<Unit> restorePrimary = participant.RestorePrimary(in context, snapshot.AgricultureChunks, identities);
        if (!restorePrimary.IsSuccess)
        {
            return Result<FireToFertilityScenario>.Failure(restorePrimary.Error);
        }

        Result<Unit> restoreReferences = participant.RestoreReferences(in context, identities);
        if (!restoreReferences.IsSuccess)
        {
            return Result<FireToFertilityScenario>.Failure(restoreReferences.Error);
        }

        Result<Unit> validateRestored = participant.ValidateRestored(in context);
        if (!validateRestored.IsSuccess)
        {
            return Result<FireToFertilityScenario>.Failure(validateRestored.Error);
        }

        SoilFertilityReader soilReader = new(soilHandler);
        CropDefinitionRegistry cropDefinitions = new();
        RngService random = new(snapshot.World, snapshot.WorldSeed);
        CropGrowthProcessor cropProcessor = new(
            snapshot.World,
            cropDefinitions,
            plots,
            new CropQualityCalculator(),
            soilReader,
            random);
        Result<Unit> cropRestored = cropProcessor.RestoreSnapshot(snapshot.Crop);
        if (!cropRestored.IsSuccess)
        {
            return Result<FireToFertilityScenario>.Failure(cropRestored.Error);
        }

        Result<Unit> validateAfterCrop = participant.ValidateRestored(in context);
        if (!validateAfterCrop.IsSuccess)
        {
            return Result<FireToFertilityScenario>.Failure(validateAfterCrop.Error);
        }

        AgricultureCommandService agriculture = new(soilHandler, cropProcessor);
        Result<GridSpatialIndex> spatialResult = GridSpatialIndex.Restore(
            snapshot.Spatial,
            [PlotKind, ActorKind]);
        if (!spatialResult.IsSuccess)
        {
            return Result<FireToFertilityScenario>.Failure(spatialResult.Error);
        }

        GridSpatialIndex spatialIndex = spatialResult.Value;
        Result<SeasonBoundaryProcessor> calendarRestored = SeasonBoundaryProcessor.RestoreSnapshot(
            snapshot.Calendar,
            timeService);
        if (!calendarRestored.IsSuccess)
        {
            return Result<FireToFertilityScenario>.Failure(calendarRestored.Error);
        }

        SeasonBoundaryProcessor calendarProcessor = calendarRestored.Value;
        DamagePipeline damagePipeline = new(healthStore);
        Result<TriggerPayloadSchemaRegistry> triggerSchemas = CreateTriggerSchemas();
        if (!triggerSchemas.IsSuccess)
        {
            return Result<FireToFertilityScenario>.Failure(triggerSchemas.Error);
        }

        Result<ActionParameterSchemaRegistry> actionSchemas = CreateActionSchemas();
        if (!actionSchemas.IsSuccess)
        {
            return Result<FireToFertilityScenario>.Failure(actionSchemas.Error);
        }

        byte[] ruleJson = snapshot.RuleDslJson.ToArray();
        Result<RuleArtifacts> artifacts = BuildRuleArtifacts(
            ruleJson,
            triggerSchemas.Value,
            actionSchemas.Value,
            snapshot.Manifest,
            snapshot.RulePlanHash);
        if (!artifacts.IsSuccess)
        {
            return Result<FireToFertilityScenario>.Failure(artifacts.Error);
        }

        if (snapshot.RuleInstances.Count == 0)
        {
            return Failure<FireToFertilityScenario>(
                ErrorCode.CorruptData,
                "Scenario snapshot contains no rule instances.");
        }

        Result<RuleRuntimeParts> runtime = CreateRuleRuntimeParts(
            snapshot.World,
            timeService,
            artifacts.Value.Plan,
            initialRuleInstanceId: null,
            snapshot.RuleInstances,
            agriculture,
            spatialIndex,
            plots,
            soilHandler,
            cropProcessor,
            triggerSchemas.Value,
            actionSchemas.Value);
        if (!runtime.IsSuccess)
        {
            return Result<FireToFertilityScenario>.Failure(runtime.Error);
        }

        OpaqueRecordStore opaqueRecords = new();
        Result<Unit> opaqueRestored = opaqueRecords.AddRange(snapshot.OpaqueRecords);
        if (!opaqueRestored.IsSuccess)
        {
            return Result<FireToFertilityScenario>.Failure(opaqueRestored.Error);
        }

        RuleRuntimeParts parts = runtime.Value;
        FireToFertilityScenario scenario = new(
            snapshot.World,
            snapshot.WorldSeed,
            ruleJson,
            artifacts.Value.Manifest,
            artifacts.Value.Plan,
            timeService,
            calendarProcessor,
            healthStore,
            damagePipeline,
            plots,
            soilHandler,
            cropProcessor,
            spatialIndex,
            parts.TriggerIndex,
            parts.RuleInstances,
            parts.Evaluator,
            parts.RecordingCoordinator,
            parts.QueryContext,
            parts.SeasonHandler,
            opaqueRecords);
        return Result<FireToFertilityScenario>.Success(scenario);
    }

    /// <summary>Builds the strongly typed result view of the current authoritative state.</summary>
    public FireToFertilityResult BuildResult()
    {
        List<FireToFertilityDamageRecord> damageRecords = new(_damageLog.Count);
        for (int index = 0; index < _damageLog.Count; index++)
        {
            DamageResolved damage = _damageLog[index];
            EventId eventId = DeriveDamageEventId(damage);
            damageRecords.Add(new FireToFertilityDamageRecord(
                eventId,
                damage.Source,
                damage.Target,
                damage.DamageType.Value,
                damage.AmountApplied,
                damage.HealthDelta,
                damage.ComponentOrdinal,
                damage.TargetVersion));
        }

        FireToFertilityEventRecord[] eventRecords = new FireToFertilityEventRecord[_eventLog.Count];
        Dictionary<ObjectRef, List<string>> thresholdsByPlot = new();
        for (int index = 0; index < _eventLog.Count; index++)
        {
            EventEnvelope envelope = _eventLog[index];
            eventRecords[index] = new FireToFertilityEventRecord(
                envelope.Id,
                envelope.Type,
                envelope.Schema,
                envelope.SchemaVersion,
                envelope.SimulationTick);
            if (string.Equals(
                    envelope.Type.Value,
                    AgricultureEventSchemas.SoilFertilityThresholdCrossedEventTypeIdValue,
                    StringComparison.Ordinal))
            {
                Result<SoilFertilityThresholdCrossed> decoded =
                    SoilFertilityEventPayloadCodec.DecodeThresholdCrossed(envelope.Payload);
                if (decoded.IsSuccess)
                {
                    if (!thresholdsByPlot.TryGetValue(decoded.Value.Plot, out List<string>? ids))
                    {
                        ids = new List<string>();
                        thresholdsByPlot.Add(decoded.Value.Plot, ids);
                    }

                    ids.Add(decoded.Value.ThresholdId);
                }
            }
        }

        IReadOnlyList<PlotSnapshot> plots = _plots.Enumerate();
        List<FireToFertilityPlotState> plotStates = new(plots.Count);
        for (int index = 0; index < plots.Count; index++)
        {
            PlotSnapshot plot = plots[index];
            Result<Fixed64> fertility = _soilHandler.ReadSoilFertility(plot.Plot);
            thresholdsByPlot.TryGetValue(plot.Plot, out List<string>? thresholdIds);
            plotStates.Add(new FireToFertilityPlotState(
                plot.Plot,
                fertility.IsSuccess ? fertility.Value : Fixed64.Zero,
                plot.Version,
                Array.AsReadOnly(thresholdIds is null ? [] : thresholdIds.ToArray())));
        }

        IReadOnlyList<CropInstance> crops = _cropProcessor.EnumerateCrops();
        List<FireToFertilityCropQuality> cropQualities = new(crops.Count);
        for (int index = 0; index < crops.Count; index++)
        {
            CropInstance crop = crops[index];
            string calculatorId = string.Empty;
            int calculatorVersion = 0;
            Result<CropState> state = _cropProcessor.GetCropState(crop.CropId);
            if (state.IsSuccess)
            {
                calculatorId = state.Value.LastQualityCalculatorId;
                calculatorVersion = state.Value.LastQualityCalculatorVersion;
            }

            cropQualities.Add(new FireToFertilityCropQuality(
                crop.CropId,
                crop.Plot,
                crop.LastProcessedSeasonOrdinal,
                crop.LastProcessedSeasonKey,
                crop.Quality,
                crop.GrowthStageId,
                crop.Version,
                calculatorId,
                calculatorVersion));
        }

        long activationCount = 0;
        IReadOnlyList<RuleInstanceRecord> instances = _ruleInstanceStore.GetAll();
        for (int index = 0; index < instances.Count; index++)
        {
            activationCount += instances[index].ActivationCount;
        }

        return new FireToFertilityResult(
            Array.AsReadOnly(damageRecords.ToArray()),
            Array.AsReadOnly(eventRecords),
            Array.AsReadOnly(plotStates.ToArray()),
            Array.AsReadOnly(cropQualities.ToArray()),
            activationCount,
            _manifest.ContentHash,
            _plan.PlanHash,
            ComputeStateHash());
    }

    private Result<Unit> AdvanceTickTo(long tick)
    {
        if (tick < 0)
        {
            return Result<Unit>.Failure(new GsrError(
                ErrorCode.ValidationFailed,
                "Target tick must be non-negative."));
        }

        long current = CurrentTick;
        if (tick < current)
        {
            return Result<Unit>.Failure(new GsrError(
                ErrorCode.ValidationFailed,
                "Target tick cannot precede the current scenario tick.",
                $"CurrentTick={current}; TargetTick={tick}."));
        }

        if (tick == current)
        {
            return Result<Unit>.Success(Unit.Value);
        }

        return _timeService.AdvanceTo(new SimulationTick(tick));
    }

    private Result<IReadOnlyList<ICommand>> DispatchCombatEvent(
        EventEnvelope envelope,
        DamageResolved damageEvent,
        long tick,
        List<RuleDiagnostic> diagnostics)
    {
        TriggerSignal signal = new(
            new TriggerKindId(RuleTriggerKindValue),
            tick,
            new TimePoint(SimulationTickDomainId, tick),
            envelope.Id,
            envelope.Schema,
            envelope.SchemaVersion,
            envelope.Payload,
            damageEvent.Target,
            envelope.Causality);
        IReadOnlyList<StableId> candidates = _triggerIndex.FindCandidates(in signal);
        Result<IReadOnlyList<RuleWakeup>> wakeups = RuleWakeupFactory.Create(candidates, signal);
        if (!wakeups.IsSuccess)
        {
            return Result<IReadOnlyList<ICommand>>.Failure(wakeups.Error);
        }

        RuleEvaluationContext evaluationContext = new(
            _world,
            tick,
            _queryContext,
            envelope.Causality,
            10000);
        List<ICommand> commands = new();
        for (int index = 0; index < wakeups.Value.Count; index++)
        {
            RuleWakeup wakeup = wakeups.Value[index];
            RuleEvaluationResult evaluation = _ruleEvaluator.Evaluate(
                wakeup.RuleInstanceId,
                in wakeup,
                in evaluationContext);
            for (int diagnosticIndex = 0; diagnosticIndex < evaluation.Diagnostics.Count; diagnosticIndex++)
            {
                diagnostics.Add(evaluation.Diagnostics[diagnosticIndex]);
            }

            for (int commandIndex = 0; commandIndex < evaluation.Commands.Count; commandIndex++)
            {
                commands.Add(evaluation.Commands[commandIndex]);
            }
        }

        return Result<IReadOnlyList<ICommand>>.Success(Array.AsReadOnly(commands.ToArray()));
    }

    private void CollectCommittedEvents(List<RuleDiagnostic>? diagnostics)
    {
        IReadOnlyList<CommitBatchResult> batches = _recordingCoordinator.Drain();
        for (int batchIndex = 0; batchIndex < batches.Count; batchIndex++)
        {
            CommitBatchResult batch = batches[batchIndex];
            for (int resultIndex = 0; resultIndex < batch.Results.Count; resultIndex++)
            {
                CommandResult result = batch.Results[resultIndex];
                if (!result.Accepted)
                {
                    if (diagnostics is not null && !string.IsNullOrWhiteSpace(result.Reason))
                    {
                        diagnostics.Add(new RuleDiagnostic(
                            "COMMAND_REJECTED",
                            result.Reason!,
                            "/commands",
                            true));
                    }

                    continue;
                }

                for (int eventIndex = 0; eventIndex < result.Events.Count; eventIndex++)
                {
                    AddEvent(result.Events[eventIndex]);
                }
            }
        }
    }

    private void AddEvent(EventEnvelope envelope)
    {
        if (_eventIds.Add(envelope.Id))
        {
            _eventLog.Add(envelope);
        }
    }

    private Result<EventEnvelope> CreateDamageEnvelope(DamageResolved damageEvent, long tick)
    {
        Result<byte[]> payload = FireToFertilityDamagePayloadCodec.Encode(damageEvent);
        if (!payload.IsSuccess)
        {
            return Result<EventEnvelope>.Failure(payload.Error);
        }

        EventId eventId = DeriveDamageEventId(damageEvent);
        EventEnvelope envelope = new(
            eventId,
            damageEvent.TypeId,
            _world,
            tick,
            SimulationTickDomainId,
            tick,
            damageEvent.Source,
            damageEvent.Causality,
            null,
            0,
            damageEvent.ComponentOrdinal,
            CombatEventSchemas.DamageResolved,
            CombatEventSchemas.DamageResolvedVersion,
            payload.Value);
        return Result<EventEnvelope>.Success(envelope);
    }

    private EventId DeriveDamageEventId(DamageResolved damage)
    {
        FireToFertilityStateHashWriter writer = new("GSR-FIRE-TO-FERTILITY-DAMAGE-EVENT", 1);
        writer.AddObjectRef(damage.Source);
        writer.AddObjectRef(damage.Target);
        writer.AddString(damage.DamageType.Value);
        writer.AddInt64(damage.AmountApplied.Raw);
        writer.AddInt64(damage.HealthDelta.Raw);
        writer.AddInt32(damage.ComponentOrdinal);
        writer.AddInt64(damage.TargetVersion);
        writer.AddStableId(damage.Causality.Value);
        byte[] digest = SHA256.HashData(writer.ToArray());
        ulong ordinal = BinaryPrimitives.ReadUInt64LittleEndian(digest.AsSpan(0, sizeof(ulong)));
        Result<StableId> derived = StableIdDerivation.Derive(
            damage.Target.Id,
            "sample.firetofertility.combat-event",
            ordinal);
        if (!derived.IsSuccess)
        {
            throw new InvalidOperationException(
                "Damage event identifier derivation failed: " + derived.Error.Message);
        }

        return new EventId(derived.Value);
    }

    private EventId DeriveSeasonEventId(SeasonStarted seasonStarted)
    {
        FireToFertilityStateHashWriter writer = new("GSR-FIRE-TO-FERTILITY-SEASON-EVENT", 1);
        writer.AddString(seasonStarted.Calendar.Value);
        writer.AddString(seasonStarted.Season.Value);
        writer.AddInt64(seasonStarted.SeasonOrdinal);
        writer.AddInt64(seasonStarted.StartGameTime);
        byte[] digest = SHA256.HashData(writer.ToArray());
        ulong ordinal = BinaryPrimitives.ReadUInt64LittleEndian(digest.AsSpan(0, sizeof(ulong)));
        Result<StableId> derived = StableIdDerivation.Derive(
            new StableId(_world.High, _world.Low),
            "sample.firetofertility.season-event",
            ordinal);
        if (!derived.IsSuccess)
        {
            throw new InvalidOperationException(
                "Season event identifier derivation failed: " + derived.Error.Message);
        }

        return new EventId(derived.Value);
    }

    private CausalityId DeriveSeasonCausality(long seasonOrdinal)
        => new(DeriveWorldStableId(
            _world,
            "sample.firetofertility.season-causality",
            unchecked((ulong)seasonOrdinal)));

    private string ComputeStateHash()
    {
        FireToFertilitySnapshot snapshot = SaveSnapshot();
        FireToFertilityStateHashWriter writer = new("GSR-FIRE-TO-FERTILITY-STATE", 1);
        writer.AddUInt64(snapshot.World.High);
        writer.AddUInt64(snapshot.World.Low);
        writer.AddUInt64(snapshot.WorldSeed);
        writer.AddInt64(snapshot.CompletedTick);
        writer.AddString(snapshot.Manifest.ContentHash);
        writer.AddString(snapshot.RulePlanHash);
        writer.AddInt32(snapshot.TimeDomains.Count);
        for (int index = 0; index < snapshot.TimeDomains.Count; index++)
        {
            TimeDomainState state = snapshot.TimeDomains[index];
            writer.AddString(state.Id.Value);
            writer.AddInt64(state.ElapsedUnits);
            writer.AddInt64(state.Remainder);
            writer.AddInt64(state.Rate.Numerator);
            writer.AddInt64(state.Rate.Denominator);
            writer.AddBool(state.IsPaused);
            writer.AddInt32((byte)state.PausePolicy);
            writer.AddInt64(state.LastAdvancedTick);
        }

        writer.AddInt32(snapshot.Health.Entries.Count);
        for (int index = 0; index < snapshot.Health.Entries.Count; index++)
        {
            HealthResourceState entry = snapshot.Health.Entries[index];
            writer.AddObjectRef(entry.Target);
            writer.AddInt64(entry.Current.Raw);
            writer.AddInt64(entry.Max.Raw);
            writer.AddInt64(entry.Shield.Raw);
            writer.AddBool(entry.IsDead);
            writer.AddBool(entry.IsDestroyed);
            writer.AddInt64(entry.Version);
        }

        writer.AddInt32(snapshot.AgricultureChunks.Count);
        for (int index = 0; index < snapshot.AgricultureChunks.Count; index++)
        {
            SnapshotChunk chunk = snapshot.AgricultureChunks[index];
            writer.AddString(chunk.Schema.Value);
            writer.AddInt32(chunk.SchemaVersion);
            writer.AddString(chunk.Checksum);
            writer.AddBytes(chunk.Payload.Span);
        }

        Result<byte[]> cropBytes = CropSnapshotCodec.Encode(snapshot.Crop);
        if (cropBytes.IsSuccess)
        {
            writer.AddBytes(cropBytes.Value);
        }

        writer.AddInt32(snapshot.Spatial.Frames.Count);
        for (int index = 0; index < snapshot.Spatial.Frames.Count; index++)
        {
            SpatialFrame frame = snapshot.Spatial.Frames[index];
            writer.AddString(frame.Id.Value);
            writer.AddInt32((byte)frame.Dimension);
            writer.AddString(frame.UnitId);
            writer.AddString(frame.AxisConvention);
            writer.AddInt64(frame.QuantizationScale);
        }

        writer.AddInt32(snapshot.Spatial.Anchors.Count);
        for (int index = 0; index < snapshot.Spatial.Anchors.Count; index++)
        {
            SpatialAnchorSnapshot anchor = snapshot.Spatial.Anchors[index];
            writer.AddObjectRef(anchor.Target);
            writer.AddString(anchor.Anchor.Frame.Value);
            writer.AddInt64(anchor.Anchor.Coordinate.X);
            writer.AddInt64(anchor.Anchor.Coordinate.Y);
            writer.AddInt64(anchor.Anchor.Coordinate.Z);
        }

        writer.AddInt64(snapshot.Calendar.CurrentGameTime);
        writer.AddBool(snapshot.Calendar.Started);
        writer.AddInt32(snapshot.Calendar.Calendars.Calendars.Count);
        for (int index = 0; index < snapshot.Calendar.Calendars.Calendars.Count; index++)
        {
            CalendarRegistrationSnapshot registration = snapshot.Calendar.Calendars.Calendars[index];
            writer.AddString(registration.Definition.Id.Value);
            writer.AddInt32(registration.Definition.DaysPerYear);
            writer.AddInt32(registration.Definition.TicksPerDay);
            writer.AddInt32(registration.Definition.Seasons.Count);
            for (int seasonIndex = 0; seasonIndex < registration.Definition.Seasons.Count; seasonIndex++)
            {
                writer.AddString(registration.Definition.Seasons[seasonIndex].Season.Value);
                writer.AddInt32(registration.Definition.Seasons[seasonIndex].StartDay);
            }
        }

        writer.AddInt32(snapshot.Calendar.Progress.Count);
        for (int index = 0; index < snapshot.Calendar.Progress.Count; index++)
        {
            CalendarProgressSnapshot progress = snapshot.Calendar.Progress[index];
            writer.AddString(progress.Calendar.Value);
            writer.AddInt64(progress.NextSeasonOrdinal);
        }

        writer.AddInt32(snapshot.RuleInstances.Count);
        for (int index = 0; index < snapshot.RuleInstances.Count; index++)
        {
            RuleInstanceRecord instance = snapshot.RuleInstances[index];
            writer.AddStableId(instance.InstanceId);
            writer.AddString(instance.Definition.Id.Namespace);
            writer.AddString(instance.Definition.Id.Name);
            writer.AddString(instance.Definition.ContentHash);
            writer.AddInt32((byte)instance.State);
            writer.AddInt64(instance.InstalledTick);
            writer.AddInt64(instance.LastEvaluatedTick);
            writer.AddInt32(instance.StackCount);
            writer.AddInt64(instance.ActivationCount);
            writer.AddString(instance.StateSchema.Value);
            writer.AddInt32(instance.StateSchemaVersion);
            writer.AddBytes(instance.StatePayload.Span);
            writer.AddInt32(instance.OwnedResources.Count);
            for (int resourceIndex = 0; resourceIndex < instance.OwnedResources.Count; resourceIndex++)
            {
                OwnedResourceKey resource = instance.OwnedResources[resourceIndex];
                writer.AddStableId(resource.OwnerInstanceId);
                writer.AddString(resource.ResourceKindId);
                writer.AddStableId(resource.ResourceId);
            }
        }

        writer.AddInt32(snapshot.OpaqueRecords.Count);
        for (int index = 0; index < snapshot.OpaqueRecords.Count; index++)
        {
            OpaqueRecord record = snapshot.OpaqueRecords[index];
            writer.AddString(record.Schema.Value);
            writer.AddInt32(record.SchemaVersion);
            writer.AddString(record.OwnerModuleId);
            writer.AddBool(record.Required);
            writer.AddString(record.Checksum);
            writer.AddBytes(record.RawPayload.Span);
        }

        byte[] digest = SHA256.HashData(writer.ToArray());
        return "sha256:" + Convert.ToHexString(digest).ToLowerInvariant();
    }

    private static Result<byte[]> ResolveRuleJson(ReadOnlyMemory<byte>? overrideJson)
    {
        if (overrideJson is { } supplied)
        {
            if (supplied.IsEmpty)
            {
                return Result<byte[]>.Failure(new GsrError(
                    ErrorCode.InvalidArgument,
                    "Rule DSL override is empty."));
            }

            return Result<byte[]>.Success(supplied.ToArray());
        }

        string? path = FindFixturePath();
        if (path is null)
        {
            return Result<byte[]>.Failure(new GsrError(
                ErrorCode.NotFound,
                "Default fire-to-fertility fixture could not be located."));
        }

        try
        {
            return Result<byte[]>.Success(File.ReadAllBytes(path));
        }
        catch (IOException exception)
        {
            return Result<byte[]>.Failure(new GsrError(
                ErrorCode.IoFailure,
                "Failed to read fire-to-fertility fixture.",
                exception.Message));
        }
        catch (UnauthorizedAccessException exception)
        {
            return Result<byte[]>.Failure(new GsrError(
                ErrorCode.IoFailure,
                "Access to fire-to-fertility fixture was denied.",
                exception.Message));
        }
    }

    private static string? FindFixturePath()
    {
        string relative = Path.Combine(
            "samples",
            "Gsr.Sample.FireToFertility",
            "fire-to-fertility.json");
        string? directory = AppContext.BaseDirectory;
        for (int depth = 0; depth < 12 && !string.IsNullOrEmpty(directory); depth++)
        {
            string candidate = Path.Combine(directory, relative);
            if (File.Exists(candidate))
            {
                return candidate;
            }

            DirectoryInfo? parent = Directory.GetParent(directory);
            directory = parent?.FullName;
        }

        string currentCandidate = Path.Combine(Directory.GetCurrentDirectory(), relative);
        return File.Exists(currentCandidate) ? currentCandidate : null;
    }

    private static TimeDomainService CreateInitialTimeService()
    {
        TimeDomainState gameState = new(
            GameDomain,
            0,
            0,
            new RationalRate(1, 1),
            false,
            TimeDomainPausePolicy.Freeze,
            0);
        return new TimeDomainService(new[] { gameState });
    }

    private static CalendarDefinition CreateCalendarDefinition()
    {
        return new CalendarDefinition(
            new CalendarId(CalendarKey),
            30,
            [
                (new SeasonId(CalendarSeasonSpring), 0),
                (new SeasonId(CalendarSeasonSummer), 10),
            ],
            1);
    }

    private static Result<SoilFertilityFieldDefinition> CreateSoilDefinition()
    {
        Result<FieldId> fieldId = FieldId.Create(SoilFertilityFields.DefaultFieldIdValue);
        if (!fieldId.IsSuccess)
        {
            return Result<SoilFertilityFieldDefinition>.Failure(fieldId.Error);
        }

        return SoilFertilityFields.CreateDefinition(
            fieldId.Value,
            SoilFertilityFields.DefaultUnitId,
            cellSizeQuantized: 1000,
            chunkEdgeLength: 16,
            isSparse: true,
            minimum: Fixed64.Zero,
            maximum: Fixed64.FromInt64(10),
            thresholds:
            [
                new SoilFertilityThreshold(ThresholdId, ThresholdFertility),
            ]);
    }

    private static Result<CropDefinition> CreateCropDefinition()
    {
        Result<DefinitionId> definitionId = DefinitionId.Create("gsr.sample.crops", "grain");
        if (!definitionId.IsSuccess)
        {
            return Result<CropDefinition>.Failure(definitionId.Error);
        }

        DefinitionRef reference = new(
            definitionId.Value,
            new DefinitionVersion(1, 0, 0),
            "sha256:" + new string('0', 64));
        Fixed64 half = new(Fixed64.One.Raw / 2);
        return Result<CropDefinition>.Success(new CropDefinition(
            reference,
            [
                new CropStageDefinition("seedling", 10),
                new CropStageDefinition("mature", 0),
            ],
            StagesAdvancedPerSeason: 1,
            BaseQuality: half,
            FertilitySensitivity: half,
            MinimumQuality: Fixed64.Zero,
            MaximumQuality: Fixed64.One,
            SeasonalQualityJitter: Fixed64.Zero,
            QualityCalculatorId: CropQualityCalculator.Id,
            QualityCalculatorVersion: CropQualityCalculator.Version,
            StateSchema: CropStateContract.Schema,
            StateSchemaVersion: CropStateContract.SchemaVersion,
            Rng: CropRngPolicy.Default));
    }

    private static Result<(ObjectRef PlotOne, ObjectRef PlotTwo)> CreateDefaultPlots(
        WorldId world,
        FieldStore fieldStore,
        PlotRegistry plots,
        SoilFertilityFieldDefinition soilDefinition,
        SpatialAnchor plotOneAnchor,
        SpatialAnchor plotTwoAnchor)
    {
        ObjectRef plotOne = CreateObjectRef(world, PlotKind, PlotOneId);
        ObjectRef plotTwo = CreateObjectRef(world, PlotKind, PlotTwoId);
        FieldId fieldId = soilDefinition.Field.Id;
        FieldChunkKey chunk = new(fieldId, 0, 0, 0);
        Result<FieldWriteBatch> batchResult = fieldStore.BeginWrite(chunk, 0, SoilFertilityFields.WriterId);
        if (!batchResult.IsSuccess)
        {
            return Result<(ObjectRef, ObjectRef)>.Failure(batchResult.Error);
        }

        using FieldWriteBatch batch = batchResult.Value;
        Result<Unit> firstValue = batch.SetValue(0, 0, 0, InitialFertility);
        if (!firstValue.IsSuccess)
        {
            return Result<(ObjectRef, ObjectRef)>.Failure(firstValue.Error);
        }

        Result<Unit> secondValue = batch.SetValue(1, 0, 0, InitialFertility);
        if (!secondValue.IsSuccess)
        {
            return Result<(ObjectRef, ObjectRef)>.Failure(secondValue.Error);
        }

        Result<Unit> committed = fieldStore.Commit(batch);
        if (!committed.IsSuccess)
        {
            return Result<(ObjectRef, ObjectRef)>.Failure(committed.Error);
        }

        Result<PlotSnapshot> first = plots.Register(new PlotDefinition(
            plotOne,
            Owner: null,
            PlotLandState.Owned,
            new PlotSoilCell(fieldId, 0, 0, 0),
            SoilFertilityFields.DefaultUnitId,
            plotOneAnchor));
        if (!first.IsSuccess)
        {
            return Result<(ObjectRef, ObjectRef)>.Failure(first.Error);
        }

        Result<PlotSnapshot> second = plots.Register(new PlotDefinition(
            plotTwo,
            Owner: null,
            PlotLandState.Owned,
            new PlotSoilCell(fieldId, 1, 0, 0),
            SoilFertilityFields.DefaultUnitId,
            plotTwoAnchor));
        return second.IsSuccess
            ? Result<(ObjectRef, ObjectRef)>.Success((plotOne, plotTwo))
            : Result<(ObjectRef, ObjectRef)>.Failure(second.Error);
    }

    private static Result<GridSpatialIndex> CreateSpatialIndex(
        WorldId world,
        ObjectRef plotOne,
        SpatialAnchor plotOneAnchor,
        ObjectRef plotTwo,
        SpatialAnchor plotTwoAnchor,
        ObjectRef target)
    {
        GridSpatialIndex index = new(
            world,
            [PlotKind, ActorKind]);
        return CreateSpatialIndexCore(
            index,
            plotOne,
            plotOneAnchor,
            plotTwo,
            plotTwoAnchor,
            target);
    }

    private static Result<GridSpatialIndex> CreateSpatialIndexCore(
        GridSpatialIndex index,
        ObjectRef plotOne,
        SpatialAnchor plotOneAnchor,
        ObjectRef plotTwo,
        SpatialAnchor plotTwoAnchor,
        ObjectRef target)
    {
        Result<Unit> frameRegistered = index.RegisterFrame(new SpatialFrame(
            plotOneAnchor.Frame,
            SpatialDimension.Two,
            "gsr.unit.quantized",
            "xy",
            1));
        if (!frameRegistered.IsSuccess)
        {
            return Result<GridSpatialIndex>.Failure(frameRegistered.Error);
        }

        Result<Unit> plotOneAdded = index.UpsertAnchor(plotOne, plotOneAnchor);
        if (!plotOneAdded.IsSuccess)
        {
            return Result<GridSpatialIndex>.Failure(plotOneAdded.Error);
        }

        Result<Unit> plotTwoAdded = index.UpsertAnchor(plotTwo, plotTwoAnchor);
        if (!plotTwoAdded.IsSuccess)
        {
            return Result<GridSpatialIndex>.Failure(plotTwoAdded.Error);
        }

        SpatialAnchor targetAnchor = new(plotOneAnchor.Frame, new SpatialCoordinate(0, 0, 0));
        Result<Unit> targetAdded = index.UpsertAnchor(target, targetAnchor);
        if (!targetAdded.IsSuccess)
        {
            return Result<GridSpatialIndex>.Failure(targetAdded.Error);
        }

        return Result<GridSpatialIndex>.Success(index);
    }

    private static Result<Unit> SowDefaultCrops(
        WorldId world,
        CropGrowthProcessor cropProcessor,
        PlotRegistry plots,
        CropDefinition definition)
    {
        IReadOnlyList<PlotSnapshot> plotSnapshots = plots.Enumerate();
        CausalityId causality = new(DeriveWorldStableId(
            world,
            "sample.firetofertility.sow-causality",
            0));
        for (int index = 0; index < plotSnapshots.Count; index++)
        {
            PlotSnapshot plot = plotSnapshots[index];
            Result<StableId> cropId = StableIdDerivation.Derive(
                plot.Plot.Id,
                "sample.firetofertility.crop",
                1);
            if (!cropId.IsSuccess)
            {
                return Result<Unit>.Failure(cropId.Error);
            }

            Result<StableId> commandStableId = StableIdDerivation.Derive(
                cropId.Value,
                "sample.firetofertility.sow-command",
                1);
            if (!commandStableId.IsSuccess)
            {
                return Result<Unit>.Failure(commandStableId.Error);
            }

            string key = string.Create(
                CultureInfo.InvariantCulture,
                $"sample.firetofertility.sow:{plot.Plot.Id.High:x16}:{plot.Plot.Id.Low:x16}");
            SowCropCommand command = new(
                new CommandId(commandStableId.Value),
                CropCommandSchemas.SowCrop,
                CropCommandSchemas.SowCropVersion,
                cropId.Value,
                plot.Plot,
                definition.Definition,
                CalendarKey,
                new IdempotencyKey(key),
                causality);
            CommandContext context = new(
                world,
                0,
                DefaultIssuer,
                causality,
                IsCommitAuthorized: true);
            CommandResult result = cropProcessor.SowCrop(in command, in context);
            if (!result.Accepted)
            {
                return Result<Unit>.Failure(new GsrError(
                    result.ErrorCode == ErrorCode.None ? ErrorCode.DomainRejected : result.ErrorCode,
                    result.Reason ?? "Default crop sowing failed."));
            }
        }

        return Result<Unit>.Success(Unit.Value);
    }

    private static Result<TriggerPayloadSchemaRegistry> CreateTriggerSchemas()
    {
        Result<TriggerPayloadSchemaRegistry> registry = Result<TriggerPayloadSchemaRegistry>.Success(
            new TriggerPayloadSchemaRegistry());
        TriggerPayloadSchemaRegistry value = registry.Value;
        Result<Unit> registered = value.Register(new TriggerPayloadSchemaDefinition(
            CombatEventSchemas.DamageResolved,
            CombatEventSchemas.DamageResolvedVersion,
            [
                new TriggerPayloadFieldDefinition("gsr.combat.damage.source", RuleValueType.ObjectRef, true),
                new TriggerPayloadFieldDefinition("gsr.combat.damage.target", RuleValueType.ObjectRef, true),
                new TriggerPayloadFieldDefinition("gsr.combat.damage.type", RuleValueType.EnumId, true),
                new TriggerPayloadFieldDefinition("gsr.combat.damage.amount-applied", RuleValueType.Fixed64, true),
                new TriggerPayloadFieldDefinition("gsr.combat.damage.health-delta", RuleValueType.Fixed64, true),
                new TriggerPayloadFieldDefinition(
                    "gsr.combat.damage.component-ordinal",
                    RuleValueType.Int64,
                    true),
            ]));
        return registered.IsSuccess
            ? registry
            : Result<TriggerPayloadSchemaRegistry>.Failure(registered.Error);
    }

    private static Result<ActionParameterSchemaRegistry> CreateActionSchemas()
    {
        ActionParameterSchemaRegistry registry = new();
        Result<Unit> registered = registry.Register(new ActionParameterSchemaDefinition(
            new ActionKindId("gsr.agriculture.add-soil-amendment"),
            AgricultureCommandSchemas.AddSoilAmendment,
            AgricultureCommandSchemas.AddSoilAmendmentVersion,
            [
                new ActionParameterDefinition(
                    FireToFertilityActionProvider.DamageAmountInputId,
                    RuleValueType.Fixed64,
                    true),
                new ActionParameterDefinition(
                    FireToFertilityActionProvider.DamageSourceInputId,
                    RuleValueType.ObjectRef,
                    true),
                new ActionParameterDefinition(
                    FireToFertilityActionProvider.PlotInputId,
                    RuleValueType.ObjectRef,
                    true),
            ]));
        return registered.IsSuccess
            ? Result<ActionParameterSchemaRegistry>.Success(registry)
            : Result<ActionParameterSchemaRegistry>.Failure(registered.Error);
    }

    private static ModHostCapabilityPolicy CreateHostPolicy()
    {
        return new ModHostCapabilityPolicy(
            [ActionCapabilityId],
            [new CapabilityGrant(ActionCapabilityId, true, ModHostCapabilityPolicy.DefaultHostAuthorityId)],
            ModHostCapabilityPolicy.DefaultHostAuthorityId);
    }

    private static Result<RuleArtifacts> BuildRuleArtifacts(
        byte[] ruleJson,
        TriggerPayloadSchemaRegistry triggerSchemas,
        ActionParameterSchemaRegistry actionSchemas,
        ModManifest? expectedManifest,
        string? expectedPlanHash)
    {
        RuleDslParseResult parsed = new RuleDslParser().Parse(ruleJson);
        if (!parsed.IsSuccess || parsed.Document is null)
        {
            RuleDiagnostic? first = parsed.Diagnostics.Count > 0 ? parsed.Diagnostics[0] : null;
            return Result<RuleArtifacts>.Failure(new GsrError(
                ErrorCode.ValidationFailed,
                "Rule DSL parse failed.",
                first is null ? null : first.Code + ": " + first.Message));
        }

        RuleDslDocument document = parsed.Document;
        ModHostCapabilityPolicy policy = CreateHostPolicy();
        ModSemanticVersion hostVersion = new(1, 0, 0);
        SchemaId ownedSchema = new(document.Namespace + "." + ModContentIdSuffix);
        if (expectedManifest is not null)
        {
            if (!string.Equals(expectedManifest.ModId, document.Namespace, StringComparison.Ordinal))
            {
                return Result<RuleArtifacts>.Failure(new GsrError(
                    ErrorCode.SchemaMismatch,
                    "Snapshot manifest ModId does not match the rule DSL namespace.",
                    $"Manifest={expectedManifest.ModId}; Document={document.Namespace}."));
            }

            if (expectedManifest.OwnedSchemas.Count > 0)
            {
                ownedSchema = expectedManifest.OwnedSchemas[0];
            }
        }

        string version = string.Create(
            CultureInfo.InvariantCulture,
            $"{document.Version.Major}.{document.Version.Minor}.{document.Version.Patch}");
        ModManifest draft = new(
            document.Namespace,
            version,
            ">=1.0.0 <2.0.0",
            document.TrustLevel,
            Array.Empty<ModDependency>(),
            document.RequiredCapabilities,
            "sha256:" + new string('0', 64),
            [ownedSchema]);
        ModContentRecord content = new(
            ModContentKind.Rule,
            document.Namespace + "." + document.Id,
            ownedSchema,
            1,
            new ReadOnlyMemory<byte>(ruleJson),
            RequiredForActivation: true);
        ModPackage draftPackage = new(
            draft,
            [content],
            [RuleRelativeFilePath]);
        string computedHash = ModContentHash.Compute(draftPackage);
        if (expectedManifest is not null &&
            !string.Equals(expectedManifest.ContentHash, computedHash, StringComparison.Ordinal))
        {
            return Result<RuleArtifacts>.Failure(new GsrError(
                ErrorCode.CorruptData,
                "Snapshot manifest content hash does not match the supplied rule DSL content.",
                $"Expected={expectedManifest.ContentHash}; Computed={computedHash}."));
        }

        ModManifest manifest = expectedManifest is null
            ? draft with { ContentHash = computedHash }
            : expectedManifest;
        ModPackage package = draftPackage with { Manifest = manifest };
        ModValidationResult validation = ModPackageValidator.ValidatePackage(package, hostVersion, policy);
        if (!validation.IsValid)
        {
            ModValidationDiagnostic first = validation.Diagnostics[0];
            return Result<RuleArtifacts>.Failure(new GsrError(
                ErrorCode.ValidationFailed,
                "Mod package validation failed.",
                first.Code + ": " + first.Message));
        }

        ModPackageSource packageSource = new(hostVersion, policy);
        ModValidationResult registration = packageSource.Register(package);
        if (!registration.IsValid)
        {
            ModValidationDiagnostic first = registration.Diagnostics[0];
            return Result<RuleArtifacts>.Failure(new GsrError(
                ErrorCode.ValidationFailed,
                "Mod package registration failed.",
                first.Code + ": " + first.Message));
        }

        RuleDslCompiler compiler = new(
            new RuleCompiler(),
            triggerSchemas,
            actionSchemas,
            [new TriggerKindId(RuleTriggerKindValue)],
            [new ActionKindId("gsr.agriculture.add-soil-amendment")],
            [new TargetResolverId(PlotResolverIdValue)],
            policy,
            maximumInstructionBudget: 256,
            maximumTargetBudget: 32);
        RuleDslCompileResult compiled = compiler.Compile(parsed, manifest);
        if (!compiled.IsSuccess || compiled.Plan is null || compiled.Definition is null)
        {
            RuleDiagnostic? first = compiled.Diagnostics.Count > 0 ? compiled.Diagnostics[0] : null;
            return Result<RuleArtifacts>.Failure(new GsrError(
                ErrorCode.ValidationFailed,
                "Rule DSL compilation failed.",
                first is null ? null : first.Code + ": " + first.Message));
        }

        if (expectedPlanHash is not null &&
            !string.Equals(compiled.Plan.PlanHash, expectedPlanHash, StringComparison.Ordinal))
        {
            return Result<RuleArtifacts>.Failure(new GsrError(
                ErrorCode.SchemaMismatch,
                "Compiled rule plan hash does not match the snapshot.",
                $"Expected={expectedPlanHash}; Actual={compiled.Plan.PlanHash}."));
        }

        return Result<RuleArtifacts>.Success(new RuleArtifacts(
            manifest,
            package,
            compiled.Definition,
            compiled.Plan));
    }

    private static Result<RuleRuntimeParts> CreateRuleRuntimeParts(
        WorldId world,
        TimeDomainService timeService,
        CompiledRulePlan plan,
        StableId? initialRuleInstanceId,
        IReadOnlyList<RuleInstanceRecord>? restoredInstances,
        AgricultureCommandService agriculture,
        GridSpatialIndex spatialIndex,
        PlotRegistry plots,
        SoilFertilityCommandHandler soilHandler,
        CropGrowthProcessor cropProcessor,
        TriggerPayloadSchemaRegistry triggerSchemas,
        ActionParameterSchemaRegistry actionSchemas)
    {
        RulePlanRegistry planRegistry = new();
        Result<Unit> planRegistered = planRegistry.Register(plan);
        if (!planRegistered.IsSuccess)
        {
            return Result<RuleRuntimeParts>.Failure(planRegistered.Error);
        }

        RuleInstanceStore instances = new();
        List<RuleInstanceRecord> activeInstances = new();
        if (restoredInstances is null)
        {
            if (!initialRuleInstanceId.HasValue || initialRuleInstanceId.Value.IsEmpty)
            {
                return Failure<RuleRuntimeParts>(
                    ErrorCode.InvalidArgument,
                    "Initial rule instance identifier is missing.");
            }

            RuleInstanceRecord record = new(
                initialRuleInstanceId.Value,
                plan.Definition.Definition,
                new RuleScope(RuleScopeKind.World, null, "sample.firetofertility.world"),
                RuleInstanceState.Active,
                InstalledTick: 0,
                ExpiresAt: null,
                LastEvaluatedTick: 0,
                NextDueTime: null,
                StackCount: 0,
                ActivationCount: 0,
                CooldownUntil: null,
                new SchemaId("sample.firetofertility.rule-state"),
                1,
                ReadOnlyMemory<byte>.Empty,
                Array.Empty<OwnedResourceKey>());
            Result<Unit> added = instances.Add(record);
            if (!added.IsSuccess)
            {
                return Result<RuleRuntimeParts>.Failure(added.Error);
            }

            activeInstances.Add(record);
        }
        else
        {
            for (int index = 0; index < restoredInstances.Count; index++)
            {
                RuleInstanceRecord record = restoredInstances[index];
                if (record.Definition != plan.Definition.Definition)
                {
                    return Failure<RuleRuntimeParts>(
                        ErrorCode.SchemaMismatch,
                        "Restored rule instance definition does not match the compiled plan.");
                }

                Result<Unit> added = instances.Add(record);
                if (!added.IsSuccess)
                {
                    return Result<RuleRuntimeParts>.Failure(added.Error);
                }

                activeInstances.Add(record);
            }
        }

        RuleActionProviderRegistry providerRegistry = new();
        FireToFertilityActionProvider actionProvider = new(
            new AddSoilAmendmentParametersCodec(),
            agriculture,
            new StableIntegrationCommandIdentityFactory());
        Result<Unit> providerRegistered = providerRegistry.Register(actionProvider);
        if (!providerRegistered.IsSuccess)
        {
            return Result<RuleRuntimeParts>.Failure(providerRegistered.Error);
        }

        // Missing or retired plots are dropped by the target resolver with a deterministic TARGET_MISSING
        // diagnostic (Ignore policy). Each remaining plot still executes in its own atomic agriculture transaction.
        TargetResolverRegistry targetResolvers = new(new TargetResolverOptions
        {
            RegisteredKinds = new HashSet<ObjectKindId> { PlotKind },
            MissingPolicy = TargetMissingPolicy.Ignore,
        });
        Result<Unit> resolverRegistered = targetResolvers.Register(new PlotsWithinRadiusResolver(spatialIndex));
        if (!resolverRegistered.IsSuccess)
        {
            return Result<RuleRuntimeParts>.Failure(resolverRegistered.Error);
        }

        OwnedResourceLedger ownedResources = new();
        TriggerIndex triggerIndex = new(instances);
        for (int instanceIndex = 0; instanceIndex < activeInstances.Count; instanceIndex++)
        {
            RuleInstanceRecord record = activeInstances[instanceIndex];
            Result<Unit> resourcesRegistered = ownedResources.RegisterOwnedResources(record);
            if (!resourcesRegistered.IsSuccess)
            {
                return Result<RuleRuntimeParts>.Failure(resourcesRegistered.Error);
            }

            for (int triggerOrdinal = 0; triggerOrdinal < plan.Definition.Triggers.Count; triggerOrdinal++)
            {
                Result<string> stableKey = RuleOwnedResourceKeys.CreateStableTriggerSubscriptionKey(
                    triggerOrdinal,
                    plan.Definition.Triggers[triggerOrdinal]);
                if (!stableKey.IsSuccess)
                {
                    return Result<RuleRuntimeParts>.Failure(stableKey.Error);
                }

                Result<Unit> subscribed = triggerIndex.Subscribe(
                    record.InstanceId,
                    new TriggerSubscription(plan.Definition.Triggers[triggerOrdinal], stableKey.Value));
                if (!subscribed.IsSuccess)
                {
                    return Result<RuleRuntimeParts>.Failure(subscribed.Error);
                }
            }
        }

        CommandHandlerRegistry handlers = new();
        Result<Unit> soilRegistered = handlers.Register<AddSoilAmendmentCommand>(
            AgricultureCommandSchemas.AddSoilAmendment,
            AgricultureCommandSchemas.AddSoilAmendmentVersion,
            soilHandler);
        if (!soilRegistered.IsSuccess)
        {
            return Result<RuleRuntimeParts>.Failure(soilRegistered.Error);
        }

        Result<Unit> seasonRegistered = handlers.Register<ProcessCropSeasonCommand>(
            AgricultureCommandSchemas.ProcessCropSeason,
            AgricultureCommandSchemas.ProcessCropSeasonVersion,
            new ProcessCropSeasonCommandHandler(cropProcessor));
        if (!seasonRegistered.IsSuccess)
        {
            return Result<RuleRuntimeParts>.Failure(seasonRegistered.Error);
        }

        FireToFertilityEnvelopeProvider envelopeProvider = new(world, timeService);
        FireToFertilityVersionSource versionSource = new(soilHandler);
        CommitCoordinator coordinator = new(
            world,
            handlers,
            envelopeProvider,
            idempotencyCache: null,
            versionSource);
        RecordingCommitCoordinator recording = new(coordinator);
        FireToFertilityQueryContext queryContext = new(world, plots);
        RuleEvaluator evaluator = new(
            instances,
            planRegistry,
            triggerSchemas,
            actionSchemas,
            providerRegistry,
            targetResolvers,
            ownedResources,
            recording);
        SeasonStartedAgricultureHandler seasonHandler = new(new StableSeasonCommandIdentityFactory());
        return Result<RuleRuntimeParts>.Success(new RuleRuntimeParts(
            instances,
            triggerIndex,
            evaluator,
            recording,
            queryContext,
            seasonHandler));
    }

    private static ObjectRef CreateObjectRef(WorldId world, ObjectKindId kind, StableId id)
        => ObjectRef.Create(world, kind, id).Value;

    private static StableId DeriveWorldStableId(WorldId world, string creationNamespace, ulong ordinal)
    {
        Result<StableId> derived = StableIdDerivation.Derive(
            new StableId(world.High, world.Low),
            creationNamespace,
            ordinal);
        if (!derived.IsSuccess)
        {
            throw new InvalidOperationException(
                "World stable identifier derivation failed: " + derived.Error.Message);
        }

        return derived.Value;
    }

    private static CausalityId DeriveWorldCausality(WorldId world, string creationNamespace, ulong ordinal)
        => new(DeriveWorldStableId(world, creationNamespace, ordinal));

    private static int CompareOpaqueRecords(OpaqueRecord left, OpaqueRecord right)
    {
        int comparison = string.CompareOrdinal(left.Schema.Value, right.Schema.Value);
        if (comparison != 0)
        {
            return comparison;
        }

        comparison = left.SchemaVersion.CompareTo(right.SchemaVersion);
        if (comparison != 0)
        {
            return comparison;
        }

        comparison = string.CompareOrdinal(left.OwnerModuleId, right.OwnerModuleId);
        if (comparison != 0)
        {
            return comparison;
        }

        return string.CompareOrdinal(left.Checksum, right.Checksum);
    }

    private static Result<T> Failure<T>(ErrorCode code, string message, string? detail = null)
        => Result<T>.Failure(new GsrError(code, message, detail));

    private sealed record RuleArtifacts(
        ModManifest Manifest,
        ModPackage Package,
        RuleDefinition Definition,
        CompiledRulePlan Plan);

    private sealed record RuleRuntimeParts(
        RuleInstanceStore RuleInstances,
        TriggerIndex TriggerIndex,
        RuleEvaluator Evaluator,
        RecordingCommitCoordinator RecordingCoordinator,
        FireToFertilityQueryContext QueryContext,
        SeasonStartedAgricultureHandler SeasonHandler);
}

/// <summary>Deterministic canonical payload codec for committed DamageResolved facts.</summary>
internal static class FireToFertilityDamagePayloadCodec
{
    private const int FormatVersion = 1;

    internal static Result<byte[]> Encode(DamageResolved? gameEvent)
    {
        if (gameEvent is null)
        {
            return Result<byte[]>.Failure(new GsrError(
                ErrorCode.InvalidArgument,
                "DamageResolved event is null."));
        }

        try
        {
            FireToFertilityBinaryWriter writer = new();
            writer.WriteInt32(FormatVersion);
            WriteObjectRef(writer, gameEvent.Source);
            WriteObjectRef(writer, gameEvent.Target);
            writer.WriteString(gameEvent.DamageType.Value);
            writer.WriteInt64(gameEvent.AmountApplied.Raw);
            writer.WriteInt64(gameEvent.HealthDelta.Raw);
            writer.WriteUInt16(gameEvent.ComponentOrdinal);
            writer.WriteInt64(gameEvent.TargetVersion);
            writer.WriteStableId(gameEvent.Causality.Value);
            return Result<byte[]>.Success(writer.ToArray());
        }
        catch (ArgumentException exception)
        {
            return Result<byte[]>.Failure(new GsrError(
                ErrorCode.ValidationFailed,
                "DamageResolved payload encoding failed.",
                exception.Message));
        }
    }

    internal static Result<DamageResolved> Decode(ReadOnlyMemory<byte> payload)
    {
        try
        {
            FireToFertilityBinaryReader reader = new(payload);
            if (reader.ReadInt32() != FormatVersion)
            {
                return Result<DamageResolved>.Failure(new GsrError(
                    ErrorCode.SchemaMismatch,
                    "DamageResolved payload format version is not supported."));
            }

            ObjectRef source = ReadObjectRef(reader);
            ObjectRef target = ReadObjectRef(reader);
            string damageType = reader.ReadString();
            Result<DamageTypeId> typeId = DamageTypeId.Create(damageType);
            if (!typeId.IsSuccess)
            {
                return Result<DamageResolved>.Failure(typeId.Error);
            }

            Fixed64 amountApplied = new(reader.ReadInt64());
            Fixed64 healthDelta = new(reader.ReadInt64());
            ushort componentOrdinal = reader.ReadUInt16();
            long targetVersion = reader.ReadInt64();
            StableId causalityId = reader.ReadStableId();
            reader.EnsureEnd();
            if (causalityId.IsEmpty)
            {
                return Result<DamageResolved>.Failure(new GsrError(
                    ErrorCode.ValidationFailed,
                    "DamageResolved causality is empty."));
            }

            return Result<DamageResolved>.Success(new DamageResolved(
                source,
                target,
                typeId.Value,
                amountApplied,
                healthDelta,
                componentOrdinal,
                targetVersion,
                new CausalityId(causalityId)));
        }
        catch (FormatException exception)
        {
            return Result<DamageResolved>.Failure(new GsrError(
                ErrorCode.CorruptData,
                "DamageResolved payload is corrupt.",
                exception.Message));
        }
    }

    private static void WriteObjectRef(FireToFertilityBinaryWriter writer, ObjectRef reference)
    {
        if (reference.World.IsEmpty || reference.Id.IsEmpty || string.IsNullOrWhiteSpace(reference.Kind.Value))
        {
            throw new ArgumentException("ObjectRef is incomplete.");
        }

        writer.WriteUInt64(reference.World.High);
        writer.WriteUInt64(reference.World.Low);
        writer.WriteString(reference.Kind.Value);
        writer.WriteStableId(reference.Id);
    }

    private static ObjectRef ReadObjectRef(FireToFertilityBinaryReader reader)
    {
        WorldId world = new(reader.ReadUInt64(), reader.ReadUInt64());
        string kindValue = reader.ReadString();
        StableId id = reader.ReadStableId();
        Result<ObjectKindId> kind = ObjectKindId.Create(kindValue);
        if (!kind.IsSuccess)
        {
            throw new FormatException(kind.Error.Message);
        }

        Result<ObjectRef> reference = ObjectRef.Create(world, kind.Value, id);
        if (!reference.IsSuccess)
        {
            throw new FormatException(reference.Error.Message);
        }

        return reference.Value;
    }
}

internal sealed class FireToFertilityBinaryWriter
{
    private readonly List<byte> _buffer = new();

    internal void WriteUInt16(ushort value)
    {
        Span<byte> bytes = stackalloc byte[sizeof(ushort)];
        BinaryPrimitives.WriteUInt16LittleEndian(bytes, value);
        _buffer.AddRange(bytes.ToArray());
    }

    internal void WriteInt32(int value)
    {
        Span<byte> bytes = stackalloc byte[sizeof(int)];
        BinaryPrimitives.WriteInt32LittleEndian(bytes, value);
        _buffer.AddRange(bytes.ToArray());
    }

    internal void WriteInt64(long value)
    {
        Span<byte> bytes = stackalloc byte[sizeof(long)];
        BinaryPrimitives.WriteInt64LittleEndian(bytes, value);
        _buffer.AddRange(bytes.ToArray());
    }

    internal void WriteUInt64(ulong value)
    {
        Span<byte> bytes = stackalloc byte[sizeof(ulong)];
        BinaryPrimitives.WriteUInt64LittleEndian(bytes, value);
        _buffer.AddRange(bytes.ToArray());
    }

    internal void WriteStableId(StableId id)
    {
        WriteUInt64(id.High);
        WriteUInt64(id.Low);
    }

    internal void WriteString(string value)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(value);
        WriteInt32(bytes.Length);
        _buffer.AddRange(bytes);
    }

    internal byte[] ToArray() => _buffer.ToArray();
}

internal sealed class FireToFertilityBinaryReader
{
    private readonly byte[] _data;
    private int _offset;

    internal FireToFertilityBinaryReader(ReadOnlyMemory<byte> payload)
    {
        _data = payload.ToArray();
    }

    internal int ReadInt32() => BinaryPrimitives.ReadInt32LittleEndian(Take(sizeof(int)));

    internal long ReadInt64() => BinaryPrimitives.ReadInt64LittleEndian(Take(sizeof(long)));

    internal ulong ReadUInt64() => BinaryPrimitives.ReadUInt64LittleEndian(Take(sizeof(ulong)));

    internal ushort ReadUInt16() => BinaryPrimitives.ReadUInt16LittleEndian(Take(sizeof(ushort)));

    internal StableId ReadStableId() => new(ReadUInt64(), ReadUInt64());

    internal string ReadString()
    {
        int length = ReadInt32();
        if (length < 0 || length > 1024)
        {
            throw new FormatException("String length is invalid.");
        }

        ReadOnlySpan<byte> bytes = Take(length);
        try
        {
            return new UTF8Encoding(false, true).GetString(bytes);
        }
        catch (DecoderFallbackException exception)
        {
            throw new FormatException("String is not valid UTF-8.", exception);
        }
    }

    internal void EnsureEnd()
    {
        if (_offset != _data.Length)
        {
            throw new FormatException("Payload contains trailing bytes.");
        }
    }

    private ReadOnlySpan<byte> Take(int count)
    {
        if (count < 0 || _offset + count > _data.Length)
        {
            throw new FormatException("Payload is truncated.");
        }

        ReadOnlySpan<byte> slice = _data.AsSpan(_offset, count);
        _offset += count;
        return slice;
    }
}

/// <summary>Read-only rule query context backed by scenario plots and damage payload decoding.</summary>
internal sealed class FireToFertilityQueryContext : IRuleQueryContext
{
    private readonly WorldId _world;
    private readonly PlotRegistry _plots;

    internal FireToFertilityQueryContext(WorldId world, PlotRegistry plots)
    {
        _world = world;
        _plots = plots;
    }

    public Result<bool> IsAlive(ObjectRef target)
    {
        if (target.World.IsEmpty || target.Id.IsEmpty || string.IsNullOrWhiteSpace(target.Kind.Value))
        {
            return Result<bool>.Failure(new GsrError(
                ErrorCode.ValidationFailed,
                "Target reference is incomplete."));
        }

        if (target.World != _world)
        {
            return Result<bool>.Failure(new GsrError(
                ErrorCode.WrongWorld,
                "Target reference belongs to a different world."));
        }

        Result<PlotSnapshot> plot = _plots.Get(target);
        if (plot.IsSuccess)
        {
            return Result<bool>.Success(plot.Value.LandState != PlotLandState.Retired);
        }

        if (plot.Error.Code == ErrorCode.NotFound)
        {
            return Result<bool>.Success(false);
        }

        return Result<bool>.Failure(plot.Error);
    }

    public Result<Fixed64> ReadAttribute(ObjectRef target, string namespacedAttributeId)
        => Unsupported<Fixed64>("attribute");

    public Result<Fixed64> ReadField(ObjectRef target, string namespacedFieldId)
        => Unsupported<Fixed64>("field");

    public Result<long> ReadRelationCount(ObjectRef source, string namespacedRelationTypeId)
        => Unsupported<long>("relation");

    public Result<bool> HasTag(ObjectRef target, string namespacedTagId)
        => Unsupported<bool>("tag");

    public Result<RuleValue> ReadTriggerField(
        in TriggerSignal signal,
        SchemaId expectedSchema,
        int expectedSchemaVersion,
        string namespacedFieldId,
        RuleValueType expectedType)
    {
        if (signal is null)
        {
            return Result<RuleValue>.Failure(new GsrError(
                ErrorCode.InvalidArgument,
                "Trigger signal is null."));
        }

        if (expectedSchema != CombatEventSchemas.DamageResolved ||
            expectedSchemaVersion != CombatEventSchemas.DamageResolvedVersion ||
            signal.PayloadSchema != expectedSchema ||
            signal.PayloadSchemaVersion != expectedSchemaVersion)
        {
            return Result<RuleValue>.Failure(new GsrError(
                ErrorCode.SchemaMismatch,
                "Trigger payload schema/version is not the registered DamageResolved schema."));
        }

        Result<DamageResolved> decoded = FireToFertilityDamagePayloadCodec.Decode(signal.Payload);
        if (!decoded.IsSuccess)
        {
            return Result<RuleValue>.Failure(decoded.Error);
        }

        DamageResolved damage = decoded.Value;
        RuleValue? value = namespacedFieldId switch
        {
            "gsr.combat.damage.source" => new ObjectRefRuleValue(damage.Source),
            "gsr.combat.damage.target" => new ObjectRefRuleValue(damage.Target),
            "gsr.combat.damage.type" => new EnumIdRuleValue("gsr.damage-type", damage.DamageType.Value),
            "gsr.combat.damage.amount-applied" => new Fixed64RuleValue(damage.AmountApplied),
            "gsr.combat.damage.health-delta" => new Fixed64RuleValue(damage.HealthDelta),
            "gsr.combat.damage.component-ordinal" => new Int64RuleValue(damage.ComponentOrdinal),
            _ => null,
        };
        if (value is null)
        {
            return Result<RuleValue>.Failure(new GsrError(
                ErrorCode.NotFound,
                "Trigger payload field is not registered.",
                $"Field={namespacedFieldId}."));
        }

        if (value.Type != expectedType)
        {
            return Result<RuleValue>.Failure(new GsrError(
                ErrorCode.SchemaMismatch,
                "Trigger payload field decoded type does not match the expected type.",
                $"Field={namespacedFieldId}; Expected={expectedType}; Actual={value.Type}."));
        }

        return Result<RuleValue>.Success(value);
    }

    private static Result<T> Unsupported<T>(string resourceKind)
        => Result<T>.Failure(new GsrError(
            ErrorCode.NotFound,
            $"Query resource '{resourceKind}' is not provided by the fire-to-fertility sample.",
            resourceKind));
}

/// <summary>Spatial target resolver selecting plots within a radius around the trigger event subject.</summary>
internal sealed class PlotsWithinRadiusResolver : ITargetResolver, ITargetResolverOrderComparer
{
    private readonly ISpatialQueryService _spatial;

    internal PlotsWithinRadiusResolver(ISpatialQueryService spatial)
    {
        _spatial = spatial;
    }

    public TargetResolverId ResolverKindId => new(FireToFertilityScenario.PlotResolverIdValue);

    public Result<TargetSnapshot> Resolve(
        in TargetQueryPlan plan,
        in RuleScope scope,
        in RuleWakeup wakeup,
        IRuleQueryContext query)
    {
        if (plan is null || wakeup is null || wakeup.Signal is null || scope is null)
        {
            return Result<TargetSnapshot>.Failure(new GsrError(
                ErrorCode.InvalidArgument,
                "Target resolution inputs are null."));
        }

        if (plan.Schema.Value != FireToFertilityScenario.PlotTargetSchemaValue || plan.SchemaVersion != 1)
        {
            return Result<TargetSnapshot>.Failure(new GsrError(
                ErrorCode.SchemaMismatch,
                "Target query plan schema is not gsr.spatial.query.plots@1."));
        }

        if (wakeup.Signal.Subject is not { } subject)
        {
            return Result<TargetSnapshot>.Failure(new GsrError(
                ErrorCode.ValidationFailed,
                "Trigger signal subject is required for spatial plot resolution."));
        }

        Result<long> radius = ParseRadius(plan.Parameters);
        if (!radius.IsSuccess)
        {
            return Result<TargetSnapshot>.Failure(radius.Error);
        }

        Result<SpatialAnchor> anchor = _spatial.GetAnchor(subject);
        if (!anchor.IsSuccess)
        {
            return Result<TargetSnapshot>.Failure(anchor.Error);
        }

        int maxTargets = plan.MaxTargets;
        if (maxTargets <= 0)
        {
            return Result<TargetSnapshot>.Failure(new GsrError(
                ErrorCode.ValidationFailed,
                "Target query plan MaxTargets must be positive."));
        }

        int queryLimit = maxTargets >= GridSpatialIndex.MaxAllowedResults
            ? GridSpatialIndex.MaxAllowedResults
            : Math.Min(maxTargets + 1, GridSpatialIndex.MaxAllowedResults);
        Result<ObjectKindId> plotKind = ObjectKindId.Create(AgricultureObjectKinds.Plot);
        if (!plotKind.IsSuccess)
        {
            return Result<TargetSnapshot>.Failure(plotKind.Error);
        }

        SpatialQuery spatialQuery = new(
            anchor.Value.Frame,
            anchor.Value.Coordinate,
            radius.Value,
            plotKind.Value,
            queryLimit);
        Result<IReadOnlyList<SpatialCandidate>> candidates = _spatial.QueryRadius(in spatialQuery);
        if (!candidates.IsSuccess)
        {
            return Result<TargetSnapshot>.Failure(candidates.Error);
        }

        ObjectRef[] targets = new ObjectRef[candidates.Value.Count];
        for (int index = 0; index < candidates.Value.Count; index++)
        {
            targets[index] = candidates.Value[index].Target;
        }

        return Result<TargetSnapshot>.Success(new TargetSnapshot(
            wakeup.Signal.SimulationTick,
            Array.AsReadOnly(targets),
            string.Empty));
    }

    public int CompareTargets(
        ObjectRef left,
        ObjectRef right,
        in TargetQueryPlan plan,
        in RuleScope scope,
        in RuleWakeup wakeup,
        IRuleQueryContext query)
    {
        if (wakeup?.Signal?.Subject is not { } subject)
        {
            return left.Id.CompareTo(right.Id);
        }

        Result<SpatialAnchor> subjectAnchor = _spatial.GetAnchor(subject);
        Result<SpatialAnchor> leftAnchor = _spatial.GetAnchor(left);
        Result<SpatialAnchor> rightAnchor = _spatial.GetAnchor(right);
        if (!subjectAnchor.IsSuccess || !leftAnchor.IsSuccess || !rightAnchor.IsSuccess)
        {
            return left.Id.CompareTo(right.Id);
        }

        if (subjectAnchor.Value.Frame != leftAnchor.Value.Frame ||
            subjectAnchor.Value.Frame != rightAnchor.Value.Frame)
        {
            return left.Id.CompareTo(right.Id);
        }

        BigInteger leftDistance = DistanceSquared(subjectAnchor.Value.Coordinate, leftAnchor.Value.Coordinate);
        BigInteger rightDistance = DistanceSquared(subjectAnchor.Value.Coordinate, rightAnchor.Value.Coordinate);
        int distanceComparison = leftDistance.CompareTo(rightDistance);
        return distanceComparison != 0 ? distanceComparison : left.Id.CompareTo(right.Id);
    }

    private static Result<long> ParseRadius(ReadOnlyMemory<byte> parameters)
    {
        if (parameters.IsEmpty)
        {
            return Result<long>.Failure(new GsrError(
                ErrorCode.ValidationFailed,
                "Spatial target parameters are empty."));
        }

        try
        {
            JsonReaderOptions options = new()
            {
                AllowTrailingCommas = false,
                CommentHandling = JsonCommentHandling.Disallow,
                MaxDepth = 8,
            };
            Utf8JsonReader reader = new(parameters.Span, options);
            if (!reader.Read() || reader.TokenType != JsonTokenType.StartObject)
            {
                return InvalidRadius("Spatial target parameters must be a JSON object.");
            }

            long? radius = null;
            while (reader.Read())
            {
                if (reader.TokenType == JsonTokenType.EndObject)
                {
                    if (reader.Read())
                    {
                        return InvalidRadius("Spatial target parameters contain trailing data.");
                    }

                    if (!radius.HasValue)
                    {
                        return InvalidRadius("Spatial target parameter 'radiusQuantized' is missing.");
                    }

                    return Result<long>.Success(radius.Value);
                }

                if (reader.TokenType != JsonTokenType.PropertyName)
                {
                    return InvalidRadius("Spatial target parameters must contain an integer radiusQuantized.");
                }

                string? name = reader.GetString();
                if (!reader.Read() || reader.TokenType != JsonTokenType.Number ||
                    !reader.TryGetInt64(out long value))
                {
                    return InvalidRadius("Spatial target parameters must contain an integer radiusQuantized.");
                }

                if (!string.Equals(name, "radiusQuantized", StringComparison.Ordinal))
                {
                    return InvalidRadius($"Spatial target parameter '{name ?? "<null>"}' is not supported.");
                }

                if (radius.HasValue)
                {
                    return InvalidRadius("Spatial target parameter 'radiusQuantized' is duplicated.");
                }

                if (value < 0)
                {
                    return InvalidRadius("Spatial target parameter 'radiusQuantized' must be non-negative.");
                }

                radius = value;
            }

            return InvalidRadius("Spatial target parameter payload is truncated.");
        }
        catch (JsonException exception)
        {
            return InvalidRadius("Spatial target parameters are not valid JSON: " + exception.Message);
        }
    }

    private static Result<long> InvalidRadius(string message)
        => Result<long>.Failure(new GsrError(ErrorCode.ValidationFailed, message));

    private static BigInteger DistanceSquared(SpatialCoordinate left, SpatialCoordinate right)
    {
        BigInteger dx = new BigInteger(left.X) - new BigInteger(right.X);
        BigInteger dy = new BigInteger(left.Y) - new BigInteger(right.Y);
        BigInteger dz = new BigInteger(left.Z) - new BigInteger(right.Z);
        return (dx * dx) + (dy * dy) + (dz * dz);
    }
}

/// <summary>Command envelope provider binding typed commands to the scenario commit metadata.</summary>
internal sealed class FireToFertilityEnvelopeProvider : ICommandEnvelopeProvider
{
    private readonly WorldId _world;
    private readonly TimeDomainService _timeService;

    internal FireToFertilityEnvelopeProvider(WorldId world, TimeDomainService timeService)
    {
        _world = world;
        _timeService = timeService;
    }

    public Result<CommandEnvelope> Resolve(ICommand command)
    {
        if (command is null)
        {
            return Result<CommandEnvelope>.Failure(new GsrError(
                ErrorCode.InvalidArgument,
                "Command is null."));
        }

        long tick = _timeService.CurrentTick.Value;
        if (command is AddSoilAmendmentCommand amendment)
        {
            return Result<CommandEnvelope>.Success(new CommandEnvelope(
                amendment.Id,
                _world,
                tick,
                FireToFertilityScenario.DefaultIssuer,
                amendment.IdempotencyKey,
                amendment.ExpectedVersion,
                amendment.Causality,
                amendment.Schema,
                amendment.SchemaVersion,
                ReadOnlyMemory<byte>.Empty));
        }

        if (command is ProcessCropSeasonCommand season)
        {
            return Result<CommandEnvelope>.Success(new CommandEnvelope(
                season.Id,
                _world,
                tick,
                FireToFertilityScenario.DefaultIssuer,
                season.IdempotencyKey,
                null,
                season.Causality,
                season.Schema,
                season.SchemaVersion,
                ReadOnlyMemory<byte>.Empty));
        }

        return Result<CommandEnvelope>.Failure(new GsrError(
            ErrorCode.SchemaMismatch,
            "Command type is not supported by the fire-to-fertility envelope provider.",
            command.GetType().Name));
    }
}

/// <summary>Command version source delegating plot version reads to the agriculture soil handler.</summary>
internal sealed class FireToFertilityVersionSource : ICommandVersionSource
{
    private readonly SoilFertilityCommandHandler _soilHandler;

    internal FireToFertilityVersionSource(SoilFertilityCommandHandler soilHandler)
    {
        _soilHandler = soilHandler;
    }

    public Result<long> GetCurrentVersion(ICommand command)
    {
        if (command is AddSoilAmendmentCommand amendment)
        {
            return _soilHandler.ReadPlotVersion(amendment.Plot);
        }

        return Result<long>.Failure(new GsrError(
            ErrorCode.SchemaMismatch,
            "Command type has no scenario version source.",
            command?.GetType().Name ?? "<null>"));
    }
}

/// <summary>Command handler adapter delegating ProcessCropSeasonCommand to the crop processor.</summary>
internal sealed class ProcessCropSeasonCommandHandler : ICommandHandler<ProcessCropSeasonCommand>
{
    private readonly CropGrowthProcessor _cropProcessor;

    internal ProcessCropSeasonCommandHandler(CropGrowthProcessor cropProcessor)
    {
        _cropProcessor = cropProcessor;
    }

    public CommandResult Handle(in ProcessCropSeasonCommand command, in CommandContext context)
        => _cropProcessor.ProcessCropSeason(in command, in context);
}

/// <summary>Commit coordinator decorator retaining committed batch results for event logging.</summary>
internal sealed class RecordingCommitCoordinator : ICommitCoordinator
{
    private readonly ICommitCoordinator _inner;
    private readonly List<CommitBatchResult> _batches = new();

    internal RecordingCommitCoordinator(ICommitCoordinator inner)
    {
        _inner = inner;
    }

    public CommitBatchResult Commit(long tick, IReadOnlyList<IntentBuffer> buffers)
    {
        CommitBatchResult result = _inner.Commit(tick, buffers);
        _batches.Add(result);
        return result;
    }

    internal IReadOnlyList<CommitBatchResult> Drain()
    {
        CommitBatchResult[] drained = _batches.ToArray();
        _batches.Clear();
        return Array.AsReadOnly(drained);
    }
}

/// <summary>Proposal sink recording commands proposed by event handlers.</summary>
internal sealed class RecordingProposalSink : ICommandProposalSink
{
    internal List<ICommand> Commands { get; } = new();

    public Result<Unit> Add(ICommand command)
    {
        if (command is null)
        {
            return Result<Unit>.Failure(new GsrError(
                ErrorCode.InvalidArgument,
                "Command proposal is null."));
        }

        Commands.Add(command);
        return Result<Unit>.Success(Unit.Value);
    }
}

/// <summary>Deterministic canonical byte writer used for scenario state hashing.</summary>
internal sealed class FireToFertilityStateHashWriter
{
    private readonly List<byte> _buffer = new();

    internal FireToFertilityStateHashWriter(string domain, int version)
    {
        AddString(domain);
        AddInt32(version);
    }

    internal void AddBool(bool value) => _buffer.Add(value ? (byte)1 : (byte)0);

    internal void AddInt32(int value)
    {
        Span<byte> bytes = stackalloc byte[sizeof(int)];
        BinaryPrimitives.WriteInt32LittleEndian(bytes, value);
        Append(bytes);
    }

    internal void AddInt64(long value)
    {
        Span<byte> bytes = stackalloc byte[sizeof(long)];
        BinaryPrimitives.WriteInt64LittleEndian(bytes, value);
        Append(bytes);
    }

    internal void AddUInt64(ulong value)
    {
        Span<byte> bytes = stackalloc byte[sizeof(ulong)];
        BinaryPrimitives.WriteUInt64LittleEndian(bytes, value);
        Append(bytes);
    }

    internal void AddStableId(StableId id)
    {
        AddUInt64(id.High);
        AddUInt64(id.Low);
    }

    internal void AddObjectRef(ObjectRef reference)
    {
        AddUInt64(reference.World.High);
        AddUInt64(reference.World.Low);
        AddString(reference.Kind.Value);
        AddStableId(reference.Id);
    }

    internal void AddString(string? value)
    {
        if (value is null)
        {
            AddInt32(-1);
            return;
        }

        byte[] bytes = Encoding.UTF8.GetBytes(value);
        AddInt32(bytes.Length);
        Append(bytes);
    }

    internal void AddBytes(ReadOnlySpan<byte> bytes)
    {
        AddInt32(bytes.Length);
        Append(bytes);
    }

    internal byte[] ToArray() => _buffer.ToArray();

    private void Append(ReadOnlySpan<byte> bytes)
    {
        for (int index = 0; index < bytes.Length; index++)
        {
            _buffer.Add(bytes[index]);
        }
    }
}
