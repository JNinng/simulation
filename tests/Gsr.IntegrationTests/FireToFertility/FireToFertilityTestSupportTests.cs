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

namespace Gsr.IntegrationTests.FireToFertility;

internal sealed record TestPlotSpec(
    StableId PlotId,
    long X,
    long Y,
    int CellX,
    int CellY,
    Fixed64 InitialFertility);

internal sealed record CompiledFixture(
    ModManifest Manifest,
    ModPackage Package,
    RuleDslParseResult ParseResult,
    RuleDefinition Definition,
    CompiledRulePlan Plan);

internal static class FireToFertilityTestFixture
{
    public const string ActionKindValue = "gsr.agriculture.add-soil-amendment";
    public const string ActionSchemaValue = "gsr.agriculture.add-soil-amendment";
    public const int ActionSchemaVersion = 1;
    public const string TriggerKindValue = "gsr.events.event-type";
    public const string TriggerSchemaValue = "gsr.combat.damage-resolved";
    public const int TriggerSchemaVersion = 1;
    public const string ResolverIdValue = "gsr.spatial.plots-within-radius-of-event-subject";
    public const string TargetSchemaValue = "gsr.spatial.query.plots";
    public const int TargetSchemaVersion = 1;
    public const string CapabilityId = "action.gsr.agriculture.add-soil-amendment";
    public const string ContentIdSuffix = "rule-dsl";
    public const string RuleRelativeFilePath = "rules/fire-to-fertility.json";
    public const string CalendarKey = "gsr.sample.calendar";
    public const string CalendarSeasonSpring = "spring";
    public const string CalendarSeasonSummer = "summer";
    public const string ThresholdId = "fertile";
    public const string FrameIdValue = "gsr.sample.spatial.frame";
    public const string Issuer = "gsr.integration-tests.fire-to-fertility";
    public const string RuntimeVersion = "1.0.0";
    public const string DamageTypeField = "gsr.combat.damage.type";
    public const string DamageAmountField = "gsr.combat.damage.amount-applied";
    public const string DamageSourceField = "gsr.combat.damage.source";
    public const string DamageTargetField = "gsr.combat.damage.target";
    public const string DamageHealthDeltaField = "gsr.combat.damage.health-delta";
    public const string DamageComponentOrdinalField = "gsr.combat.damage.component-ordinal";
    public const string DamageAmountInput = "gsr.agriculture.input.damage-amount";
    public const string DamageSourceInput = "gsr.agriculture.input.damage-source";
    public const string PlotInput = "gsr.agriculture.input.plot";

    public static WorldId DefaultWorld { get; } = new(0x1001, 0x2002);

    public static Fixed64 ThresholdFertility => FixedMath.Divide(
        Fixed64.FromInt64(6),
        Fixed64.FromInt64(5),
        FixedRoundingMode.ToEven);

    public static IReadOnlyList<TestPlotSpec> DefaultPlotSpecs { get; } =
    [
        new TestPlotSpec(new StableId(0x3001, 1), 600, 0, 0, 0, Fixed64.One),
        new TestPlotSpec(new StableId(0x3001, 2), -600, 0, 1, 0, Fixed64.One),
    ];

    public static string FindFixturePath()
    {
        string relative = Path.Combine("samples", "Gsr.Sample.FireToFertility", "fire-to-fertility.json");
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

        string current = Path.Combine(Directory.GetCurrentDirectory(), relative);
        if (File.Exists(current))
        {
            return current;
        }

        throw new InvalidOperationException("Fire-to-fertility fixture could not be located.");
    }

    public static byte[] LoadRuleJson() => File.ReadAllBytes(FindFixturePath());

    public static string LoadRuleText() => Encoding.UTF8.GetString(LoadRuleJson());

    public static TriggerPayloadSchemaRegistry CreateTriggerSchemas()
    {
        TriggerPayloadSchemaRegistry registry = new();
        Result<Unit> registered = registry.Register(new TriggerPayloadSchemaDefinition(
            new SchemaId(TriggerSchemaValue),
            TriggerSchemaVersion,
            [
                new TriggerPayloadFieldDefinition(DamageSourceField, RuleValueType.ObjectRef, true),
                new TriggerPayloadFieldDefinition(DamageTargetField, RuleValueType.ObjectRef, true),
                new TriggerPayloadFieldDefinition(DamageTypeField, RuleValueType.EnumId, true),
                new TriggerPayloadFieldDefinition(DamageAmountField, RuleValueType.Fixed64, true),
                new TriggerPayloadFieldDefinition(DamageHealthDeltaField, RuleValueType.Fixed64, true),
                new TriggerPayloadFieldDefinition(DamageComponentOrdinalField, RuleValueType.Int64, true),
            ]));
        if (!registered.IsSuccess)
        {
            throw new InvalidOperationException(registered.Error.Message);
        }

        return registry;
    }

    public static ActionParameterSchemaRegistry CreateActionSchemas()
    {
        ActionParameterSchemaRegistry registry = new();
        Result<Unit> registered = registry.Register(new ActionParameterSchemaDefinition(
            new ActionKindId(ActionKindValue),
            new SchemaId(ActionSchemaValue),
            ActionSchemaVersion,
            [
                new ActionParameterDefinition(DamageAmountInput, RuleValueType.Fixed64, true),
                new ActionParameterDefinition(DamageSourceInput, RuleValueType.ObjectRef, true),
                new ActionParameterDefinition(PlotInput, RuleValueType.ObjectRef, true),
            ]));
        if (!registered.IsSuccess)
        {
            throw new InvalidOperationException(registered.Error.Message);
        }

        return registry;
    }

    public static ModHostCapabilityPolicy CreateHostPolicy()
    {
        return new ModHostCapabilityPolicy(
            [CapabilityId],
            [new CapabilityGrant(CapabilityId, true, ModHostCapabilityPolicy.DefaultHostAuthorityId)],
            ModHostCapabilityPolicy.DefaultHostAuthorityId);
    }

    public static CompiledFixture Compile(
        byte[] ruleJson,
        ModManifest? expectedManifest = null,
        string? expectedPlanHash = null)
    {
        RuleDslParseResult parsed = new RuleDslParser().Parse(ruleJson);
        if (!parsed.IsSuccess || parsed.Document is null)
        {
            RuleDiagnostic? first = parsed.Diagnostics.Count > 0 ? parsed.Diagnostics[0] : null;
            throw new InvalidOperationException(
                "Rule DSL parse failed: " + (first is null ? "unknown" : first.Code + ": " + first.Message));
        }

        RuleDslDocument document = parsed.Document;
        ModHostCapabilityPolicy policy = CreateHostPolicy();
        ModSemanticVersion hostVersion = new(1, 0, 0);
        SchemaId ownedSchema = new(document.Namespace + "." + ContentIdSuffix);
        if (expectedManifest is not null && expectedManifest.OwnedSchemas.Count > 0)
        {
            ownedSchema = expectedManifest.OwnedSchemas[0];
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
        ModPackage draftPackage = new(draft, [content], [RuleRelativeFilePath]);
        string computedHash = ModContentHash.Compute(draftPackage);
        if (expectedManifest is not null &&
            !string.Equals(expectedManifest.ContentHash, computedHash, StringComparison.Ordinal))
        {
            throw new InvalidOperationException("Manifest content hash mismatch during fixture compile.");
        }

        ModManifest manifest = expectedManifest ?? (draft with { ContentHash = computedHash });
        ModPackage package = draftPackage with { Manifest = manifest };
        ModValidationResult validation = ModPackageValidator.ValidatePackage(package, hostVersion, policy);
        if (!validation.IsValid)
        {
            throw new InvalidOperationException(
                "Mod package validation failed: " + validation.Diagnostics[0].Code + ": " +
                validation.Diagnostics[0].Message);
        }

        ModPackageSource source = new(hostVersion, policy);
        ModValidationResult register = source.Register(package);
        if (!register.IsValid)
        {
            throw new InvalidOperationException(
                "Mod package registration failed: " + register.Diagnostics[0].Code + ": " +
                register.Diagnostics[0].Message);
        }

        TriggerPayloadSchemaRegistry triggerSchemas = CreateTriggerSchemas();
        ActionParameterSchemaRegistry actionSchemas = CreateActionSchemas();
        RuleDslCompiler compiler = new(
            new RuleCompiler(),
            triggerSchemas,
            actionSchemas,
            [new TriggerKindId(TriggerKindValue)],
            [new ActionKindId(ActionKindValue)],
            [new TargetResolverId(ResolverIdValue)],
            policy,
            maximumInstructionBudget: 256,
            maximumTargetBudget: 32);
        RuleDslCompileResult compiled = compiler.Compile(parsed, manifest);
        if (!compiled.IsSuccess || compiled.Plan is null || compiled.Definition is null)
        {
            RuleDiagnostic? first = compiled.Diagnostics.Count > 0 ? compiled.Diagnostics[0] : null;
            throw new InvalidOperationException(
                "Rule DSL compile failed: " + (first is null ? "unknown" : first.Code + ": " + first.Message));
        }

        if (expectedPlanHash is not null &&
            !string.Equals(compiled.Plan.PlanHash, expectedPlanHash, StringComparison.Ordinal))
        {
            throw new InvalidOperationException("Compiled plan hash does not match expected snapshot hash.");
        }

        return new CompiledFixture(manifest, package, parsed, compiled.Definition, compiled.Plan);
    }

    public static string ReplaceActionParameter(string ruleText, string oldFragment, string newFragment)
    {
        string normalizedText = NormalizeLineEndings(ruleText);
        string normalizedOld = NormalizeLineEndings(oldFragment);
        string normalizedNew = NormalizeLineEndings(newFragment);
        if (!normalizedText.Contains(normalizedOld, StringComparison.Ordinal))
        {
            throw new InvalidOperationException($"Fixture fragment '{normalizedOld}' was not found.");
        }

        return normalizedText.Replace(normalizedOld, normalizedNew, StringComparison.Ordinal);
    }

    private static string NormalizeLineEndings(string text) => text.Replace("\r\n", "\n", StringComparison.Ordinal);
}

internal sealed record TestDamageStep(
    DamageResult DamageResult,
    IReadOnlyList<RuleDiagnostic> Diagnostics,
    IReadOnlyList<ICommand> Commands);

internal sealed record TestSeasonStep(
    IReadOnlyList<SeasonStarted> SeasonEvents,
    IReadOnlyList<ICommand> Commands,
    IReadOnlyList<RuleDiagnostic> Diagnostics);

internal sealed record TestWorldSnapshot(
    WorldId World,
    ulong Seed,
    ReadOnlyMemory<byte> RuleJson,
    ModManifest Manifest,
    string PlanHash,
    long CompletedTick,
    IReadOnlyList<TimeDomainState> TimeDomains,
    HealthResourceStoreSnapshot Health,
    IReadOnlyList<SnapshotChunk> AgricultureChunks,
    CropSnapshot Crop,
    SpatialIndexSnapshot Spatial,
    CalendarWeatherProcessorSnapshot Calendar,
    IReadOnlyList<RuleInstanceRecord> RuleInstances,
    IReadOnlyList<OpaqueRecord> OpaqueRecords);

internal sealed class TestWorld
{
    private static readonly TimeDomainId GameDomain = new("gsr.time.game");
    private static readonly TimeDomainId SimulationTickDomain = new("gsr.tick");
    private static readonly ObjectKindId ActorKind = ObjectKindId.Create("gsr.test.actor").Value;
    private static readonly ObjectKindId PlotKind = ObjectKindId.Create(AgricultureObjectKinds.Plot).Value;
    private static readonly StableId SourceId = new(0x2001, 1);
    private static readonly StableId TargetId = new(0x2001, 2);

    private readonly WorldId _world;
    private readonly ulong _seed;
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
    private readonly TestQueryContext _queryContext;
    private readonly SeasonStartedAgricultureHandler _seasonHandler;
    private readonly OpaqueRecordStore _opaqueRecords;
    private readonly List<EventEnvelope> _eventLog = new();
    private readonly HashSet<EventId> _eventIds = new();
    private readonly List<DamageResolved> _damageLog = new();
    private readonly HashSet<EventId> _damageIds = new();

    private TestWorld(
        WorldId world,
        ulong seed,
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
        TestQueryContext queryContext,
        SeasonStartedAgricultureHandler seasonHandler,
        OpaqueRecordStore opaqueRecords)
    {
        _world = world;
        _seed = seed;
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

    public WorldId World => _world;

    public ulong Seed => _seed;

    public long CurrentTick => _timeService.CurrentTick.Value;

    public long CurrentGameTime
    {
        get
        {
            Result<TimeDomainState> state = _timeService.GetDomain(GameDomain);
            return state.IsSuccess ? state.Value.ElapsedUnits : 0;
        }
    }

    public ObjectRef Source => CreateRef(_world, ActorKind, SourceId);

    public ObjectRef Target => CreateRef(_world, ActorKind, TargetId);

    public IReadOnlyList<ObjectRef> PlotRefs => _plots.Enumerate().Select(static plot => plot.Plot).ToArray();

    public StableId RuleInstanceId => _ruleInstanceStore.GetAll()[0].InstanceId;

    public SoilFertilityCommandHandler SoilHandler => _soilHandler;

    public CropGrowthProcessor CropProcessor => _cropProcessor;

    public PlotRegistry Plots => _plots;

    public GridSpatialIndex SpatialIndex => _spatialIndex;

    public static TestWorld Create(
        byte[]? ruleJson = null,
        TargetMissingPolicy missingPolicy = TargetMissingPolicy.Ignore,
        IReadOnlyList<TestPlotSpec>? plotSpecs = null,
        bool sowCrops = true,
        WorldId? world = null,
        ulong seed = 0x5EEDUL)
    {
        WorldId effectiveWorld = world ?? FireToFertilityTestFixture.DefaultWorld;
        byte[] effectiveRuleJson = ruleJson ?? FireToFertilityTestFixture.LoadRuleJson();
        CompiledFixture fixture = FireToFertilityTestFixture.Compile(effectiveRuleJson);
        IReadOnlyList<TestPlotSpec> specs = plotSpecs ?? FireToFertilityTestFixture.DefaultPlotSpecs;
        TimeDomainService timeService = CreateTimeService();
        CalendarService calendars = new(timeService, GameDomain);
        Result<Unit> registered = calendars.RegisterCalendar(CreateCalendarDefinition());
        if (!registered.IsSuccess)
        {
            throw new InvalidOperationException(registered.Error.Message);
        }

        SeasonBoundaryProcessor calendarProcessor = new(calendars);
        Result<SeasonBoundaryProcessResult> baseline = calendarProcessor.AdvanceTo(0);
        if (!baseline.IsSuccess)
        {
            throw new InvalidOperationException(baseline.Error.Message);
        }

        HealthResourceStore healthStore = new();
        ObjectRef target = CreateRef(effectiveWorld, ActorKind, TargetId);
        Result<Unit> health = healthStore.Create(
            target,
            Fixed64.FromInt64(100),
            Fixed64.FromInt64(100),
            Fixed64.Zero);
        if (!health.IsSuccess)
        {
            throw new InvalidOperationException(health.Error.Message);
        }

        DamagePipeline damagePipeline = new(healthStore);
        FieldStore fieldStore = new();
        PlotRegistry plots = new();
        SoilFertilityFieldDefinition soilDefinition = CreateSoilDefinition();
        Result<Unit> soilRegistered = SoilFertilityFields.Register(fieldStore, soilDefinition);
        if (!soilRegistered.IsSuccess)
        {
            throw new InvalidOperationException(soilRegistered.Error.Message);
        }

        Result<SpatialFrameId> frameResult = SpatialFrameId.Create(FireToFertilityTestFixture.FrameIdValue);
        if (!frameResult.IsSuccess)
        {
            throw new InvalidOperationException(frameResult.Error.Message);
        }

        SpatialFrameId frameId = frameResult.Value;
        List<(ObjectRef Plot, SpatialAnchor Anchor)> anchors = RegisterPlots(
            effectiveWorld,
            fieldStore,
            plots,
            soilDefinition,
            frameId,
            specs);
        GridSpatialIndex spatialIndex = CreateSpatialIndex(
            effectiveWorld,
            frameId,
            anchors,
            target);
        SoilFertilityCommandHandler soilHandler = new(fieldStore, plots, soilDefinition);
        SoilFertilityReader soilReader = new(soilHandler);
        CropDefinitionRegistry cropDefinitions = new();
        CropDefinition cropDefinition = CreateCropDefinition();
        Result<Unit> cropRegistered = cropDefinitions.Register(cropDefinition);
        if (!cropRegistered.IsSuccess)
        {
            throw new InvalidOperationException(cropRegistered.Error.Message);
        }

        RngService random = new(effectiveWorld, seed);
        CropGrowthProcessor cropProcessor = new(
            effectiveWorld,
            cropDefinitions,
            plots,
            new CropQualityCalculator(),
            soilReader,
            random);
        AgricultureCommandService agriculture = new(soilHandler, cropProcessor);
        if (sowCrops)
        {
            SowCrops(effectiveWorld, cropProcessor, plots, cropDefinition);
        }

        StableId ruleInstanceId = DeriveStableId(
            effectiveWorld,
            "gsr.integrationtests.firetofertility.rule-instance",
            1);
        TestRuleRuntimeParts runtime = CreateRuleRuntimeParts(
            effectiveWorld,
            timeService,
            fixture.Plan,
            ruleInstanceId,
            restoredInstances: null,
            agriculture,
            spatialIndex,
            plots,
            soilHandler,
            cropProcessor,
            FireToFertilityTestFixture.CreateTriggerSchemas(),
            FireToFertilityTestFixture.CreateActionSchemas(),
            missingPolicy);
        TestWorld worldResult = new(
            effectiveWorld,
            seed,
            effectiveRuleJson,
            fixture.Manifest,
            fixture.Plan,
            timeService,
            calendarProcessor,
            healthStore,
            damagePipeline,
            plots,
            soilHandler,
            cropProcessor,
            spatialIndex,
            runtime.TriggerIndex,
            runtime.RuleInstances,
            runtime.Evaluator,
            runtime.RecordingCoordinator,
            runtime.QueryContext,
            runtime.SeasonHandler,
            new OpaqueRecordStore());
        return worldResult;
    }

    public static TestWorld Restore(TestWorldSnapshot snapshot)
    {
        if (snapshot is null)
        {
            throw new ArgumentNullException(nameof(snapshot));
        }

        TimeDomainService timeService = new(
            new SimulationTick(snapshot.CompletedTick),
            snapshot.TimeDomains);
        HealthResourceStore healthStore = new();
        Result<Unit> restoredHealth = healthStore.Restore(snapshot.Health);
        if (!restoredHealth.IsSuccess)
        {
            throw new InvalidOperationException(restoredHealth.Error.Message);
        }

        FieldStore fieldStore = new();
        PlotRegistry plots = new();
        SoilFertilityFieldDefinition initialSoil = CreateSoilDefinition();
        SoilFertilityCommandHandler soilHandler = new(fieldStore, plots, initialSoil);
        AgricultureSnapshotParticipant participant = new(soilHandler);
        SnapshotContext captureContext = new(
            snapshot.World,
            snapshot.CompletedTick,
            0,
            FireToFertilityTestFixture.RuntimeVersion,
            snapshot.Manifest.ContentHash);
        RestoreIdentityDirectory identities = new(snapshot.World);
        Result<Unit> primary = participant.RestorePrimary(in captureContext, snapshot.AgricultureChunks, identities);
        if (!primary.IsSuccess)
        {
            throw new InvalidOperationException(primary.Error.Message);
        }

        Result<Unit> references = participant.RestoreReferences(in captureContext, identities);
        if (!references.IsSuccess)
        {
            throw new InvalidOperationException(references.Error.Message);
        }

        Result<Unit> validated = participant.ValidateRestored(in captureContext);
        if (!validated.IsSuccess)
        {
            throw new InvalidOperationException(validated.Error.Message);
        }

        SoilFertilityReader soilReader = new(soilHandler);
        CropDefinitionRegistry cropDefinitions = new();
        RngService random = new(snapshot.World, snapshot.Seed);
        CropGrowthProcessor cropProcessor = new(
            snapshot.World,
            cropDefinitions,
            plots,
            new CropQualityCalculator(),
            soilReader,
            random);
        Result<Unit> restoredCrop = cropProcessor.RestoreSnapshot(snapshot.Crop);
        if (!restoredCrop.IsSuccess)
        {
            throw new InvalidOperationException(restoredCrop.Error.Message);
        }

        Result<Unit> validatedAfterCrop = participant.ValidateRestored(in captureContext);
        if (!validatedAfterCrop.IsSuccess)
        {
            throw new InvalidOperationException(validatedAfterCrop.Error.Message);
        }

        AgricultureCommandService agriculture = new(soilHandler, cropProcessor);
        Result<GridSpatialIndex> spatial = GridSpatialIndex.Restore(snapshot.Spatial, [PlotKind, ActorKind]);
        if (!spatial.IsSuccess)
        {
            throw new InvalidOperationException(spatial.Error.Message);
        }

        Result<SeasonBoundaryProcessor> calendar = SeasonBoundaryProcessor.RestoreSnapshot(
            snapshot.Calendar,
            timeService);
        if (!calendar.IsSuccess)
        {
            throw new InvalidOperationException(calendar.Error.Message);
        }

        DamagePipeline damagePipeline = new(healthStore);
        CompiledFixture fixture = FireToFertilityTestFixture.Compile(
            snapshot.RuleJson.ToArray(),
            snapshot.Manifest,
            snapshot.PlanHash);
        TriggerPayloadSchemaRegistry triggerSchemas = FireToFertilityTestFixture.CreateTriggerSchemas();
        ActionParameterSchemaRegistry actionSchemas = FireToFertilityTestFixture.CreateActionSchemas();
        TestRuleRuntimeParts runtime = CreateRuleRuntimeParts(
            snapshot.World,
            timeService,
            fixture.Plan,
            initialRuleInstanceId: null,
            snapshot.RuleInstances,
            agriculture,
            spatial.Value,
            plots,
            soilHandler,
            cropProcessor,
            triggerSchemas,
            actionSchemas,
            TargetMissingPolicy.Ignore);
        OpaqueRecordStore opaqueRecords = new();
        Result<Unit> opaque = opaqueRecords.AddRange(snapshot.OpaqueRecords);
        if (!opaque.IsSuccess)
        {
            throw new InvalidOperationException(opaque.Error.Message);
        }

        return new TestWorld(
            snapshot.World,
            snapshot.Seed,
            snapshot.RuleJson.ToArray(),
            fixture.Manifest,
            fixture.Plan,
            timeService,
            calendar.Value,
            healthStore,
            damagePipeline,
            plots,
            soilHandler,
            cropProcessor,
            spatial.Value,
            runtime.TriggerIndex,
            runtime.RuleInstances,
            runtime.Evaluator,
            runtime.RecordingCoordinator,
            runtime.QueryContext,
            runtime.SeasonHandler,
            opaqueRecords);
    }

    public TestWorldSnapshot ExportSnapshot()
    {
        SnapshotContext context = new(
            _world,
            CurrentTick,
            0,
            FireToFertilityTestFixture.RuntimeVersion,
            _manifest.ContentHash);
        AgricultureSnapshotParticipant participant = new(_soilHandler);
        IReadOnlyList<SnapshotChunk> agricultureChunks = participant.Capture(in context);
        Result<TimeDomainState> game = _timeService.GetDomain(GameDomain);
        TimeDomainState[] timeStates = game.IsSuccess ? [game.Value] : [];
        OpaqueRecord[] opaque = _opaqueRecords.GetAll().ToArray();
        Array.Sort(opaque, CompareOpaqueRecords);
        return new TestWorldSnapshot(
            _world,
            _seed,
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
            _ruleInstanceStore.GetAll(),
            Array.AsReadOnly(opaque));
    }

    public Result<Unit> AddOptionalOpaqueRecord(OpaqueRecord record) => _opaqueRecords.Add(record);

    public IReadOnlyList<OpaqueRecord> ExportOpaqueRecords() => _opaqueRecords.GetAll();

    public IReadOnlyList<EventEnvelope> Events => Array.AsReadOnly(_eventLog.ToArray());

    public IReadOnlyList<DamageResolved> DamageEvents => Array.AsReadOnly(_damageLog.ToArray());

    public IReadOnlyList<RuleInstanceRecord> RuleInstances => _ruleInstanceStore.GetAll();

    public int CountEvents(string eventTypeValue)
        => _eventLog.Count(envelope =>
            string.Equals(envelope.Type.Value, eventTypeValue, StringComparison.Ordinal));

    public IReadOnlyList<EventEnvelope> EventsOfType(string eventTypeValue)
        => _eventLog.Where(envelope =>
            string.Equals(envelope.Type.Value, eventTypeValue, StringComparison.Ordinal)).ToArray();

    public Fixed64 ReadFertility(ObjectRef plot)
    {
        Result<Fixed64> result = _soilHandler.ReadSoilFertility(plot);
        if (!result.IsSuccess)
        {
            throw new InvalidOperationException(result.Error.Message);
        }

        return result.Value;
    }

    public long ReadPlotVersion(ObjectRef plot)
    {
        Result<long> result = _soilHandler.ReadPlotVersion(plot);
        if (!result.IsSuccess)
        {
            throw new InvalidOperationException(result.Error.Message);
        }

        return result.Value;
    }

    public CropInstance GetCrop(StableId cropId)
    {
        Result<CropInstance> result = _cropProcessor.GetCrop(cropId);
        if (!result.IsSuccess)
        {
            throw new InvalidOperationException(result.Error.Message);
        }

        return result.Value;
    }

    public IReadOnlyList<CropInstance> EnumerateCrops() => _cropProcessor.EnumerateCrops();

    public Result<PlotSnapshot> RetirePlot(ObjectRef plot, long expectedVersion)
        => _plots.Retire(plot, expectedVersion);

    public Result<Unit> ConfigureTargetHealth(Fixed64 current, Fixed64 max, Fixed64 shield)
        => _healthStore.Set(Target, current, max, shield);

    public Result<Unit> RetireSourcePlot(ObjectRef plot)
    {
        Result<PlotSnapshot> snapshot = _plots.Get(plot);
        if (!snapshot.IsSuccess)
        {
            return Result<Unit>.Failure(snapshot.Error);
        }

        Result<PlotSnapshot> retired = _plots.Retire(plot, snapshot.Value.Version);
        return retired.IsSuccess
            ? Result<Unit>.Success(Unit.Value)
            : Result<Unit>.Failure(retired.Error);
    }

    public Result<TestDamageStep> DeliverDamage(DamagePacket packet, long tick)
    {
        if (packet is null)
        {
            return Result<TestDamageStep>.Failure(new GsrError(ErrorCode.InvalidArgument, "Damage packet is null."));
        }

        Result<Unit> advance = AdvanceTo(tick);
        if (!advance.IsSuccess)
        {
            return Result<TestDamageStep>.Failure(advance.Error);
        }

        CombatReadContext combatContext = new(tick, packet.Causality);
        DamageResult result = _damagePipeline.Resolve(packet, in combatContext);
        if (!result.Succeeded)
        {
            return Result<TestDamageStep>.Failure(new GsrError(
                result.ErrorCode == ErrorCode.None ? ErrorCode.DomainRejected : result.ErrorCode,
                result.Reason ?? "Combat damage resolution failed."));
        }

        List<RuleDiagnostic> diagnostics = new();
        List<ICommand> commands = new();
        for (int index = 0; index < result.DamageEvents.Count; index++)
        {
            DamageResolved damage = result.DamageEvents[index];
            EventEnvelope envelope = CreateDamageEnvelope(damage, tick);
            AddEvent(envelope);
            if (_damageIds.Add(envelope.Id))
            {
                _damageLog.Add(damage);
            }

            Result<IReadOnlyList<ICommand>> dispatch = DispatchCombatEvent(envelope, damage, tick, diagnostics);
            if (!dispatch.IsSuccess)
            {
                return Result<TestDamageStep>.Failure(dispatch.Error);
            }

            commands.AddRange(dispatch.Value);
        }

        CollectCommittedEvents(diagnostics);
        return Result<TestDamageStep>.Success(new TestDamageStep(
            result,
            Array.AsReadOnly(diagnostics.ToArray()),
            Array.AsReadOnly(commands.ToArray())));
    }

    public Result<TestDamageStep> DeliverDamage(
        IReadOnlyList<DamageComponent> components,
        CausalityId causality,
        long tick,
        ObjectRef? target = null)
    {
        DamagePacket packet = new(
            Source,
            target ?? Target,
            components,
            causality,
            null,
            0);
        return DeliverDamage(packet, tick);
    }

    public Result<TestDamageStep> RedeliverCombatEvent(EventEnvelope envelope, long tick)
    {
        Result<Unit> advance = AdvanceTo(tick);
        if (!advance.IsSuccess)
        {
            return Result<TestDamageStep>.Failure(advance.Error);
        }

        Result<DamageResolved> decoded = TestDamagePayloadCodec.Decode(envelope.Payload);
        if (!decoded.IsSuccess)
        {
            return Result<TestDamageStep>.Failure(decoded.Error);
        }

        List<RuleDiagnostic> diagnostics = new();
        Result<IReadOnlyList<ICommand>> dispatch = DispatchCombatEvent(envelope, decoded.Value, tick, diagnostics);
        if (!dispatch.IsSuccess)
        {
            return Result<TestDamageStep>.Failure(dispatch.Error);
        }

        CollectCommittedEvents(diagnostics);
        DamageResult result = new(true, null, ErrorCode.None, null)
        {
            DamageEvents = Array.AsReadOnly(new[] { decoded.Value }),
        };
        return Result<TestDamageStep>.Success(new TestDamageStep(result, diagnostics, dispatch.Value));
    }

    public Result<TestSeasonStep> ProcessSeasonBoundary(long tick)
    {
        Result<Unit> advance = AdvanceTo(tick);
        if (!advance.IsSuccess)
        {
            return Result<TestSeasonStep>.Failure(advance.Error);
        }

        Result<SeasonBoundaryProcessResult> processed = _calendarProcessor.AdvanceToCurrentTime();
        if (!processed.IsSuccess)
        {
            return Result<TestSeasonStep>.Failure(processed.Error);
        }

        List<SeasonStarted> seasonEvents = new();
        List<ICommand> commands = new();
        List<RuleDiagnostic> diagnostics = new();
        for (int index = 0; index < processed.Value.EventIntents.Count; index++)
        {
            SeasonStarted season = processed.Value.EventIntents[index];
            if (season.SeasonOrdinal <= 0)
            {
                continue;
            }

            seasonEvents.Add(season);
            Result<TestSeasonStep> delivered = DeliverSeasonStarted(
                season,
                DeriveSeasonEventId(season),
                DeriveSeasonCausality(season.SeasonOrdinal),
                tick);
            if (!delivered.IsSuccess)
            {
                return delivered;
            }

            commands.AddRange(delivered.Value.Commands);
            diagnostics.AddRange(delivered.Value.Diagnostics);
        }

        return Result<TestSeasonStep>.Success(new TestSeasonStep(
            Array.AsReadOnly(seasonEvents.ToArray()),
            Array.AsReadOnly(commands.ToArray()),
            Array.AsReadOnly(diagnostics.ToArray())));
    }

    public Result<TestSeasonStep> DeliverSeasonStarted(
        SeasonStarted gameEvent,
        EventId eventId,
        CausalityId causality,
        long tick)
    {
        Result<Unit> advance = AdvanceTo(tick);
        if (!advance.IsSuccess)
        {
            return Result<TestSeasonStep>.Failure(advance.Error);
        }

        EventHandlingContext handlingContext = new(
            _world,
            tick,
            eventId,
            SimulationTickDomain,
            causality,
            null,
            0,
            0,
            64);
        TestProposalSink sink = new();
        Result<Unit> handled = _seasonHandler.Handle(in gameEvent, in handlingContext, sink);
        if (!handled.IsSuccess)
        {
            return Result<TestSeasonStep>.Failure(handled.Error);
        }

        IntentBuffer buffer = new("gsr.integrationtests.season-adapter", 0);
        for (int index = 0; index < sink.Commands.Count; index++)
        {
            Result<Unit> add = buffer.Add(sink.Commands[index]);
            if (!add.IsSuccess)
            {
                return Result<TestSeasonStep>.Failure(add.Error);
            }
        }

        _recordingCoordinator.Commit(tick, [buffer]);
        List<RuleDiagnostic> diagnostics = new();
        CollectCommittedEvents(diagnostics);
        return Result<TestSeasonStep>.Success(new TestSeasonStep(
            Array.AsReadOnly(new[] { gameEvent }),
            Array.AsReadOnly(sink.Commands.ToArray()),
            Array.AsReadOnly(diagnostics.ToArray())));
    }

    public EventEnvelope? FindEvent(string eventTypeValue)
        => _eventLog.FirstOrDefault(envelope =>
            string.Equals(envelope.Type.Value, eventTypeValue, StringComparison.Ordinal));

    public string ComputeStateHash()
    {
        TestWorldSnapshot snapshot = ExportSnapshot();
        TestStateHashWriter writer = new("GSR-IT-FIRE-STATE", 1);
        writer.AddUInt64(snapshot.World.High);
        writer.AddUInt64(snapshot.World.Low);
        writer.AddUInt64(snapshot.Seed);
        writer.AddInt64(snapshot.CompletedTick);
        writer.AddString(snapshot.Manifest.ContentHash);
        writer.AddString(snapshot.PlanHash);
        writer.AddInt32(snapshot.TimeDomains.Count);
        foreach (TimeDomainState state in snapshot.TimeDomains)
        {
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
        foreach (HealthResourceState entry in snapshot.Health.Entries)
        {
            writer.AddObjectRef(entry.Target);
            writer.AddInt64(entry.Current.Raw);
            writer.AddInt64(entry.Max.Raw);
            writer.AddInt64(entry.Shield.Raw);
            writer.AddBool(entry.IsDead);
            writer.AddBool(entry.IsDestroyed);
            writer.AddInt64(entry.Version);
        }

        writer.AddInt32(snapshot.AgricultureChunks.Count);
        foreach (SnapshotChunk chunk in snapshot.AgricultureChunks)
        {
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

        writer.AddInt32(snapshot.Spatial.Anchors.Count);
        foreach (SpatialAnchorSnapshot anchor in snapshot.Spatial.Anchors)
        {
            writer.AddObjectRef(anchor.Target);
            writer.AddString(anchor.Anchor.Frame.Value);
            writer.AddInt64(anchor.Anchor.Coordinate.X);
            writer.AddInt64(anchor.Anchor.Coordinate.Y);
            writer.AddInt64(anchor.Anchor.Coordinate.Z);
        }

        writer.AddInt64(snapshot.Calendar.CurrentGameTime);
        writer.AddBool(snapshot.Calendar.Started);
        writer.AddInt32(snapshot.Calendar.Progress.Count);
        foreach (CalendarProgressSnapshot progress in snapshot.Calendar.Progress)
        {
            writer.AddString(progress.Calendar.Value);
            writer.AddInt64(progress.NextSeasonOrdinal);
        }

        writer.AddInt32(snapshot.RuleInstances.Count);
        foreach (RuleInstanceRecord instance in snapshot.RuleInstances)
        {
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
            foreach (OwnedResourceKey resource in instance.OwnedResources)
            {
                writer.AddStableId(resource.OwnerInstanceId);
                writer.AddString(resource.ResourceKindId);
                writer.AddStableId(resource.ResourceId);
            }
        }

        writer.AddInt32(snapshot.OpaqueRecords.Count);
        foreach (OpaqueRecord record in snapshot.OpaqueRecords)
        {
            writer.AddString(record.Schema.Value);
            writer.AddInt32(record.SchemaVersion);
            writer.AddString(record.OwnerModuleId);
            writer.AddBool(record.Required);
            writer.AddString(record.Checksum);
            writer.AddBytes(record.RawPayload.Span);
        }

        return "sha256:" + Convert.ToHexString(SHA256.HashData(writer.ToArray())).ToLowerInvariant();
    }

    private Result<Unit> AdvanceTo(long tick)
    {
        if (tick < 0)
        {
            return Result<Unit>.Failure(new GsrError(ErrorCode.ValidationFailed, "Tick must be non-negative."));
        }

        long current = CurrentTick;
        if (tick < current)
        {
            return Result<Unit>.Failure(new GsrError(
                ErrorCode.ValidationFailed,
                "Target tick precedes current tick.",
                $"Current={current}; Target={tick}."));
        }

        return tick == current
            ? Result<Unit>.Success(Unit.Value)
            : _timeService.AdvanceTo(new SimulationTick(tick));
    }

    private Result<IReadOnlyList<ICommand>> DispatchCombatEvent(
        EventEnvelope envelope,
        DamageResolved damage,
        long tick,
        List<RuleDiagnostic> diagnostics)
    {
        TriggerSignal signal = new(
            new TriggerKindId(FireToFertilityTestFixture.TriggerKindValue),
            tick,
            new TimePoint(SimulationTickDomain, tick),
            envelope.Id,
            envelope.Schema,
            envelope.SchemaVersion,
            envelope.Payload,
            damage.Target,
            envelope.Causality);
        IReadOnlyList<StableId> candidates = _triggerIndex.FindCandidates(in signal);
        Result<IReadOnlyList<RuleWakeup>> wakeups = RuleWakeupFactory.Create(candidates, signal);
        if (!wakeups.IsSuccess)
        {
            return Result<IReadOnlyList<ICommand>>.Failure(wakeups.Error);
        }

        RuleEvaluationContext context = new(_world, tick, _queryContext, envelope.Causality, 10000);
        List<ICommand> commands = new();
        for (int index = 0; index < wakeups.Value.Count; index++)
        {
            RuleWakeup wakeup = wakeups.Value[index];
            RuleEvaluationResult evaluation = _ruleEvaluator.Evaluate(
                wakeup.RuleInstanceId,
                in wakeup,
                in context);
            diagnostics.AddRange(evaluation.Diagnostics);
            commands.AddRange(evaluation.Commands);
        }

        return Result<IReadOnlyList<ICommand>>.Success(Array.AsReadOnly(commands.ToArray()));
    }

    private void CollectCommittedEvents(List<RuleDiagnostic>? diagnostics)
    {
        IReadOnlyList<CommitBatchResult> batches = _recordingCoordinator.Drain();
        foreach (CommitBatchResult batch in batches)
        {
            foreach (CommandResult result in batch.Results)
            {
                if (!result.Accepted)
                {
                    if (diagnostics is not null && !string.IsNullOrWhiteSpace(result.Reason))
                    {
                        diagnostics.Add(new RuleDiagnostic("COMMAND_REJECTED", result.Reason!, "/commands", true));
                    }

                    continue;
                }

                foreach (EventEnvelope envelope in result.Events)
                {
                    AddEvent(envelope);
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

    private EventEnvelope CreateDamageEnvelope(DamageResolved damage, long tick)
    {
        Result<byte[]> payload = TestDamagePayloadCodec.Encode(damage);
        if (!payload.IsSuccess)
        {
            throw new InvalidOperationException(payload.Error.Message);
        }

        return new EventEnvelope(
            DeriveDamageEventId(damage),
            damage.TypeId,
            _world,
            tick,
            SimulationTickDomain,
            tick,
            damage.Source,
            damage.Causality,
            null,
            0,
            damage.ComponentOrdinal,
            CombatEventSchemas.DamageResolved,
            CombatEventSchemas.DamageResolvedVersion,
            payload.Value);
    }

    private EventId DeriveDamageEventId(DamageResolved damage)
    {
        TestStateHashWriter writer = new("GSR-IT-DAMAGE-EVENT", 1);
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
            "gsr.integrationtests.damage-event",
            ordinal);
        if (!derived.IsSuccess)
        {
            throw new InvalidOperationException(derived.Error.Message);
        }

        return new EventId(derived.Value);
    }

    private EventId DeriveSeasonEventId(SeasonStarted season)
    {
        TestStateHashWriter writer = new("GSR-IT-SEASON-EVENT", 1);
        writer.AddString(season.Calendar.Value);
        writer.AddString(season.Season.Value);
        writer.AddInt64(season.SeasonOrdinal);
        writer.AddInt64(season.StartGameTime);
        ulong ordinal = BinaryPrimitives.ReadUInt64LittleEndian(
            SHA256.HashData(writer.ToArray()).AsSpan(0, sizeof(ulong)));
        Result<StableId> derived = StableIdDerivation.Derive(
            new StableId(_world.High, _world.Low),
            "gsr.integrationtests.season-event",
            ordinal);
        if (!derived.IsSuccess)
        {
            throw new InvalidOperationException(derived.Error.Message);
        }

        return new EventId(derived.Value);
    }

    private CausalityId DeriveSeasonCausality(long seasonOrdinal)
        => new(DeriveStableId(
            _world,
            "gsr.integrationtests.season-causality",
            unchecked((ulong)seasonOrdinal)));

    private static TimeDomainService CreateTimeService()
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
        => new(
            new CalendarId(FireToFertilityTestFixture.CalendarKey),
            30,
            [
                (new SeasonId(FireToFertilityTestFixture.CalendarSeasonSpring), 0),
                (new SeasonId(FireToFertilityTestFixture.CalendarSeasonSummer), 10),
            ],
            1);

    private static SoilFertilityFieldDefinition CreateSoilDefinition()
    {
        Result<FieldId> fieldId = FieldId.Create(SoilFertilityFields.DefaultFieldIdValue);
        if (!fieldId.IsSuccess)
        {
            throw new InvalidOperationException(fieldId.Error.Message);
        }

        Result<SoilFertilityFieldDefinition> definition = SoilFertilityFields.CreateDefinition(
            fieldId.Value,
            SoilFertilityFields.DefaultUnitId,
            1000,
            16,
            true,
            Fixed64.Zero,
            Fixed64.FromInt64(10),
            [new SoilFertilityThreshold(FireToFertilityTestFixture.ThresholdId, FireToFertilityTestFixture.ThresholdFertility)]);
        if (!definition.IsSuccess)
        {
            throw new InvalidOperationException(definition.Error.Message);
        }

        return definition.Value;
    }

    private static CropDefinition CreateCropDefinition()
    {
        Result<DefinitionId> id = DefinitionId.Create("gsr.sample.crops", "grain");
        if (!id.IsSuccess)
        {
            throw new InvalidOperationException(id.Error.Message);
        }

        Fixed64 half = new(Fixed64.One.Raw / 2);
        return new CropDefinition(
            new DefinitionRef(id.Value, new DefinitionVersion(1, 0, 0), "sha256:" + new string('0', 64)),
            [
                new CropStageDefinition("seedling", 10),
                new CropStageDefinition("mature", 0),
            ],
            1,
            half,
            half,
            Fixed64.Zero,
            Fixed64.One,
            Fixed64.Zero,
            CropQualityCalculator.Id,
            CropQualityCalculator.Version,
            CropStateContract.Schema,
            CropStateContract.SchemaVersion,
            CropRngPolicy.Default);
    }

    private static List<(ObjectRef Plot, SpatialAnchor Anchor)> RegisterPlots(
        WorldId world,
        FieldStore fieldStore,
        PlotRegistry plots,
        SoilFertilityFieldDefinition soilDefinition,
        SpatialFrameId frameId,
        IReadOnlyList<TestPlotSpec> specs)
    {
        ObjectRef[] refs = new ObjectRef[specs.Count];
        for (int index = 0; index < specs.Count; index++)
        {
            refs[index] = CreateRef(world, PlotKind, specs[index].PlotId);
        }

        Dictionary<FieldChunkKey, List<(int LocalX, int LocalY, int LocalZ, Fixed64 Value)>> writes = new();
        List<(ObjectRef Plot, SpatialAnchor Anchor)> anchors = new();
        for (int index = 0; index < specs.Count; index++)
        {
            TestPlotSpec spec = specs[index];
            PlotSoilCell cell = new(soilDefinition.Field.Id, spec.CellX, spec.CellY, 0);
            Result<PlotCellAddress> address = cell.Resolve(soilDefinition.Field);
            if (!address.IsSuccess)
            {
                throw new InvalidOperationException(address.Error.Message);
            }

            if (!writes.TryGetValue(address.Value.Chunk, out List<(int, int, int, Fixed64)>? list))
            {
                list = new List<(int, int, int, Fixed64)>();
                writes.Add(address.Value.Chunk, list);
            }

            list.Add((address.Value.LocalX, address.Value.LocalY, address.Value.LocalZ, spec.InitialFertility));
        }

        foreach (KeyValuePair<FieldChunkKey, List<(int LocalX, int LocalY, int LocalZ, Fixed64 Value)>> entry in writes
            .OrderBy(static item => item.Key.ChunkX)
            .ThenBy(static item => item.Key.ChunkY)
            .ThenBy(static item => item.Key.ChunkZ))
        {
            Result<FieldWriteBatch> batchResult = fieldStore.BeginWrite(
                entry.Key,
                0,
                SoilFertilityFields.WriterId);
            if (!batchResult.IsSuccess)
            {
                throw new InvalidOperationException(batchResult.Error.Message);
            }

            using FieldWriteBatch batch = batchResult.Value;
            foreach ((int localX, int localY, int localZ, Fixed64 value) in entry.Value)
            {
                Result<Unit> write = batch.SetValue(localX, localY, localZ, value);
                if (!write.IsSuccess)
                {
                    throw new InvalidOperationException(write.Error.Message);
                }
            }

            Result<Unit> commit = fieldStore.Commit(batch);
            if (!commit.IsSuccess)
            {
                throw new InvalidOperationException(commit.Error.Message);
            }
        }

        for (int index = 0; index < specs.Count; index++)
        {
            TestPlotSpec spec = specs[index];
            SpatialAnchor anchor = new(frameId, new SpatialCoordinate(spec.X, spec.Y, 0));
            PlotDefinition definition = new(
                refs[index],
                Owner: null,
                PlotLandState.Owned,
                new PlotSoilCell(soilDefinition.Field.Id, spec.CellX, spec.CellY, 0),
                SoilFertilityFields.DefaultUnitId,
                anchor);
            Result<PlotSnapshot> registered = plots.Register(definition);
            if (!registered.IsSuccess)
            {
                throw new InvalidOperationException(registered.Error.Message);
            }

            anchors.Add((refs[index], anchor));
        }

        return anchors;
    }

    private static GridSpatialIndex CreateSpatialIndex(
        WorldId world,
        SpatialFrameId frameId,
        IReadOnlyList<(ObjectRef Plot, SpatialAnchor Anchor)> anchors,
        ObjectRef target)
    {
        GridSpatialIndex index = new(world, [PlotKind, ActorKind]);
        Result<Unit> frame = index.RegisterFrame(new SpatialFrame(
            frameId,
            SpatialDimension.Two,
            "gsr.unit.quantized",
            "xy",
            1));
        if (!frame.IsSuccess)
        {
            throw new InvalidOperationException(frame.Error.Message);
        }

        foreach ((ObjectRef plot, SpatialAnchor anchor) in anchors)
        {
            Result<Unit> added = index.UpsertAnchor(plot, anchor);
            if (!added.IsSuccess)
            {
                throw new InvalidOperationException(added.Error.Message);
            }
        }

        Result<Unit> targetAdded = index.UpsertAnchor(
            target,
            new SpatialAnchor(frameId, new SpatialCoordinate(0, 0, 0)));
        if (!targetAdded.IsSuccess)
        {
            throw new InvalidOperationException(targetAdded.Error.Message);
        }

        return index;
    }

    private static void SowCrops(
        WorldId world,
        CropGrowthProcessor cropProcessor,
        PlotRegistry plots,
        CropDefinition definition)
    {
        CausalityId causality = new(DeriveStableId(
            world,
            "gsr.integrationtests.sow-causality",
            0));
        foreach (PlotSnapshot plot in plots.Enumerate())
        {
            Result<StableId> cropId = StableIdDerivation.Derive(
                plot.Plot.Id,
                "gsr.integrationtests.crop",
                1);
            if (!cropId.IsSuccess)
            {
                throw new InvalidOperationException(cropId.Error.Message);
            }

            Result<StableId> commandId = StableIdDerivation.Derive(
                cropId.Value,
                "gsr.integrationtests.sow-command",
                1);
            if (!commandId.IsSuccess)
            {
                throw new InvalidOperationException(commandId.Error.Message);
            }

            string key = string.Create(
                CultureInfo.InvariantCulture,
                $"gsr.integrationtests.sow:{plot.Plot.Id.High:x16}:{plot.Plot.Id.Low:x16}");
            SowCropCommand command = new(
                new CommandId(commandId.Value),
                CropCommandSchemas.SowCrop,
                CropCommandSchemas.SowCropVersion,
                cropId.Value,
                plot.Plot,
                definition.Definition,
                FireToFertilityTestFixture.CalendarKey,
                new IdempotencyKey(key),
                causality);
            CommandContext context = new(
                world,
                0,
                FireToFertilityTestFixture.Issuer,
                causality,
                IsCommitAuthorized: true);
            CommandResult result = cropProcessor.SowCrop(in command, in context);
            if (!result.Accepted)
            {
                throw new InvalidOperationException(result.Reason ?? "Default crop sowing failed.");
            }
        }
    }

    private static TestRuleRuntimeParts CreateRuleRuntimeParts(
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
        ActionParameterSchemaRegistry actionSchemas,
        TargetMissingPolicy missingPolicy)
    {
        RulePlanRegistry planRegistry = new();
        Require(planRegistry.Register(plan));
        RuleInstanceStore instances = new();
        List<RuleInstanceRecord> active = new();
        if (restoredInstances is null)
        {
            StableId instanceId = initialRuleInstanceId
                ?? throw new ArgumentException("Initial rule instance identifier is missing.");
            RuleInstanceRecord record = new(
                instanceId,
                plan.Definition.Definition,
                new RuleScope(RuleScopeKind.World, null, "gsr.integrationtests.world"),
                RuleInstanceState.Active,
                0,
                null,
                0,
                null,
                0,
                0,
                null,
                new SchemaId("gsr.integrationtests.rule-state"),
                1,
                ReadOnlyMemory<byte>.Empty,
                Array.Empty<OwnedResourceKey>());
            Require(instances.Add(record));
            active.Add(record);
        }
        else
        {
            foreach (RuleInstanceRecord record in restoredInstances)
            {
                Require(instances.Add(record));
                active.Add(record);
            }
        }

        RuleActionProviderRegistry providers = new();
        Require(providers.Register(new FireToFertilityActionProvider(
            new AddSoilAmendmentParametersCodec(),
            agriculture,
            new StableIntegrationCommandIdentityFactory())));

        TargetResolverRegistry resolvers = new(new TargetResolverOptions
        {
            RegisteredKinds = new HashSet<ObjectKindId> { PlotKind },
            MissingPolicy = missingPolicy,
        });
        Require(resolvers.Register(new PlotsWithinRadiusResolver(spatialIndex)));

        OwnedResourceLedger ownedResources = new();
        TriggerIndex triggerIndex = new(instances);
        foreach (RuleInstanceRecord record in active)
        {
            Require(ownedResources.RegisterOwnedResources(record));
            for (int ordinal = 0; ordinal < plan.Definition.Triggers.Count; ordinal++)
            {
                Result<string> key = RuleOwnedResourceKeys.CreateStableTriggerSubscriptionKey(
                    ordinal,
                    plan.Definition.Triggers[ordinal]);
                if (!key.IsSuccess)
                {
                    throw new InvalidOperationException(key.Error.Message);
                }

                Require(triggerIndex.Subscribe(
                    record.InstanceId,
                    new TriggerSubscription(plan.Definition.Triggers[ordinal], key.Value)));
            }
        }

        CommandHandlerRegistry handlers = new();
        Require(handlers.Register<AddSoilAmendmentCommand>(
            AgricultureCommandSchemas.AddSoilAmendment,
            AgricultureCommandSchemas.AddSoilAmendmentVersion,
            soilHandler));
        Require(handlers.Register<ProcessCropSeasonCommand>(
            AgricultureCommandSchemas.ProcessCropSeason,
            AgricultureCommandSchemas.ProcessCropSeasonVersion,
            new TestProcessCropSeasonHandler(cropProcessor)));

        TestEnvelopeProvider envelopeProvider = new(world, timeService);
        CommitCoordinator coordinator = new(
            world,
            handlers,
            envelopeProvider,
            idempotencyCache: null,
            new TestVersionSource(soilHandler));
        RecordingCommitCoordinator recording = new(coordinator);
        TestQueryContext queryContext = new(world, plots);
        RuleEvaluator evaluator = new(
            instances,
            planRegistry,
            triggerSchemas,
            actionSchemas,
            providers,
            resolvers,
            ownedResources,
            recording);
        return new TestRuleRuntimeParts(
            instances,
            triggerIndex,
            evaluator,
            recording,
            queryContext,
            new SeasonStartedAgricultureHandler(new StableSeasonCommandIdentityFactory()));
    }

    private static void Require(Result<Unit> result)
    {
        if (!result.IsSuccess)
        {
            throw new InvalidOperationException(result.Error.Message + " " + result.Error.Detail);
        }
    }

    private static ObjectRef CreateRef(WorldId world, ObjectKindId kind, StableId id)
    {
        Result<ObjectRef> reference = ObjectRef.Create(world, kind, id);
        if (!reference.IsSuccess)
        {
            throw new InvalidOperationException(reference.Error.Message);
        }

        return reference.Value;
    }

    private static ObjectRef CreateRef(ObjectKindId kind, StableId id)
        => CreateRef(FireToFertilityTestFixture.DefaultWorld, kind, id);

    private static StableId DeriveStableId(WorldId world, string creationNamespace, ulong ordinal)
    {
        Result<StableId> derived = StableIdDerivation.Derive(
            new StableId(world.High, world.Low),
            creationNamespace,
            ordinal);
        if (!derived.IsSuccess)
        {
            throw new InvalidOperationException(derived.Error.Message);
        }

        return derived.Value;
    }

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
        return comparison != 0 ? comparison : string.CompareOrdinal(left.Checksum, right.Checksum);
    }

    private sealed record TestRuleRuntimeParts(
        RuleInstanceStore RuleInstances,
        TriggerIndex TriggerIndex,
        RuleEvaluator Evaluator,
        RecordingCommitCoordinator RecordingCoordinator,
        TestQueryContext QueryContext,
        SeasonStartedAgricultureHandler SeasonHandler);
}

internal static class TestDamagePayloadCodec
{
    private const int FormatVersion = 1;

    public static Result<byte[]> Encode(DamageResolved damage)
    {
        TestBinaryWriter writer = new();
        writer.WriteInt32(FormatVersion);
        WriteObjectRef(writer, damage.Source);
        WriteObjectRef(writer, damage.Target);
        writer.WriteString(damage.DamageType.Value);
        writer.WriteInt64(damage.AmountApplied.Raw);
        writer.WriteInt64(damage.HealthDelta.Raw);
        writer.WriteUInt16(damage.ComponentOrdinal);
        writer.WriteInt64(damage.TargetVersion);
        writer.WriteStableId(damage.Causality.Value);
        return Result<byte[]>.Success(writer.ToArray());
    }

    public static Result<DamageResolved> Decode(ReadOnlyMemory<byte> payload)
    {
        try
        {
            TestBinaryReader reader = new(payload);
            if (reader.ReadInt32() != FormatVersion)
            {
                return Result<DamageResolved>.Failure(new GsrError(
                    ErrorCode.SchemaMismatch,
                    "Unsupported damage payload version."));
            }

            ObjectRef source = ReadObjectRef(reader);
            ObjectRef target = ReadObjectRef(reader);
            Result<DamageTypeId> type = DamageTypeId.Create(reader.ReadString());
            if (!type.IsSuccess)
            {
                return Result<DamageResolved>.Failure(type.Error);
            }

            Fixed64 amount = new(reader.ReadInt64());
            Fixed64 delta = new(reader.ReadInt64());
            ushort ordinal = reader.ReadUInt16();
            long targetVersion = reader.ReadInt64();
            StableId causality = reader.ReadStableId();
            reader.EnsureEnd();
            return Result<DamageResolved>.Success(new DamageResolved(
                source,
                target,
                type.Value,
                amount,
                delta,
                ordinal,
                targetVersion,
                new CausalityId(causality)));
        }
        catch (FormatException exception)
        {
            return Result<DamageResolved>.Failure(new GsrError(
                ErrorCode.CorruptData,
                "Damage payload is corrupt.",
                exception.Message));
        }
        catch (ArgumentException exception)
        {
            return Result<DamageResolved>.Failure(new GsrError(
                ErrorCode.CorruptData,
                "Damage payload is invalid.",
                exception.Message));
        }
    }

    private static void WriteObjectRef(TestBinaryWriter writer, ObjectRef reference)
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

    private static ObjectRef ReadObjectRef(TestBinaryReader reader)
    {
        WorldId world = new(reader.ReadUInt64(), reader.ReadUInt64());
        Result<ObjectKindId> kind = ObjectKindId.Create(reader.ReadString());
        if (!kind.IsSuccess)
        {
            throw new FormatException(kind.Error.Message);
        }

        StableId id = reader.ReadStableId();
        Result<ObjectRef> reference = ObjectRef.Create(world, kind.Value, id);
        if (!reference.IsSuccess)
        {
            throw new FormatException(reference.Error.Message);
        }

        return reference.Value;
    }
}

internal sealed class TestQueryContext : IRuleQueryContext
{
    private readonly WorldId _world;
    private readonly PlotRegistry _plots;

    public TestQueryContext(WorldId world, PlotRegistry plots)
    {
        _world = world;
        _plots = plots;
    }

    public Result<bool> IsAlive(ObjectRef target)
    {
        if (target.World != _world)
        {
            return Result<bool>.Failure(new GsrError(ErrorCode.WrongWorld, "Target belongs to another world."));
        }

        Result<PlotSnapshot> plot = _plots.Get(target);
        if (plot.IsSuccess)
        {
            return Result<bool>.Success(plot.Value.LandState != PlotLandState.Retired);
        }

        return plot.Error.Code == ErrorCode.NotFound
            ? Result<bool>.Success(false)
            : Result<bool>.Failure(plot.Error);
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
        if (signal is null ||
            expectedSchema != CombatEventSchemas.DamageResolved ||
            expectedSchemaVersion != CombatEventSchemas.DamageResolvedVersion ||
            signal.PayloadSchema != expectedSchema ||
            signal.PayloadSchemaVersion != expectedSchemaVersion)
        {
            return Result<RuleValue>.Failure(new GsrError(
                ErrorCode.SchemaMismatch,
                "Trigger payload schema/version is not DamageResolved@1."));
        }

        Result<DamageResolved> decoded = TestDamagePayloadCodec.Decode(signal.Payload);
        if (!decoded.IsSuccess)
        {
            return Result<RuleValue>.Failure(decoded.Error);
        }

        DamageResolved damage = decoded.Value;
        RuleValue? value = namespacedFieldId switch
        {
            FireToFertilityTestFixture.DamageSourceField => new ObjectRefRuleValue(damage.Source),
            FireToFertilityTestFixture.DamageTargetField => new ObjectRefRuleValue(damage.Target),
            FireToFertilityTestFixture.DamageTypeField => new EnumIdRuleValue("gsr.damage-type", damage.DamageType.Value),
            FireToFertilityTestFixture.DamageAmountField => new Fixed64RuleValue(damage.AmountApplied),
            FireToFertilityTestFixture.DamageHealthDeltaField => new Fixed64RuleValue(damage.HealthDelta),
            FireToFertilityTestFixture.DamageComponentOrdinalField => new Int64RuleValue(damage.ComponentOrdinal),
            _ => null,
        };
        if (value is null || value.Type != expectedType)
        {
            return Result<RuleValue>.Failure(new GsrError(
                ErrorCode.SchemaMismatch,
                "Trigger payload field or type is not valid.",
                $"Field={namespacedFieldId}; Expected={expectedType}."));
        }

        return Result<RuleValue>.Success(value);
    }

    private static Result<T> Unsupported<T>(string kind)
        => Result<T>.Failure(new GsrError(
            ErrorCode.NotFound,
            $"Query resource '{kind}' is not available in this test scenario."));
}

internal sealed class PlotsWithinRadiusResolver : ITargetResolver, ITargetResolverOrderComparer
{
    private readonly ISpatialQueryService _spatial;

    public PlotsWithinRadiusResolver(ISpatialQueryService spatial)
    {
        _spatial = spatial;
    }

    public TargetResolverId ResolverKindId => new(FireToFertilityTestFixture.ResolverIdValue);

    public Result<TargetSnapshot> Resolve(
        in TargetQueryPlan plan,
        in RuleScope scope,
        in RuleWakeup wakeup,
        IRuleQueryContext query)
    {
        if (plan is null || wakeup is null || wakeup.Signal is null || scope is null)
        {
            return Result<TargetSnapshot>.Failure(new GsrError(ErrorCode.InvalidArgument, "Inputs are null."));
        }

        if (plan.Schema.Value != FireToFertilityTestFixture.TargetSchemaValue ||
            plan.SchemaVersion != FireToFertilityTestFixture.TargetSchemaVersion)
        {
            return Result<TargetSnapshot>.Failure(new GsrError(
                ErrorCode.SchemaMismatch,
                "Target query plan schema is not gsr.spatial.query.plots@1."));
        }

        if (wakeup.Signal.Subject is not { } subject)
        {
            return Result<TargetSnapshot>.Failure(new GsrError(
                ErrorCode.ValidationFailed,
                "Trigger subject is missing."));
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

        BigInteger leftDistance = DistanceSquared(subjectAnchor.Value.Coordinate, leftAnchor.Value.Coordinate);
        BigInteger rightDistance = DistanceSquared(subjectAnchor.Value.Coordinate, rightAnchor.Value.Coordinate);
        int comparison = leftDistance.CompareTo(rightDistance);
        return comparison != 0 ? comparison : left.Id.CompareTo(right.Id);
    }

    private static Result<long> ParseRadius(ReadOnlyMemory<byte> parameters)
    {
        if (parameters.IsEmpty)
        {
            return Result<long>.Failure(new GsrError(ErrorCode.ValidationFailed, "Target parameters are empty."));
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
                return Failure("Target parameters must be a JSON object.");
            }

            long? radius = null;
            while (reader.Read())
            {
                if (reader.TokenType == JsonTokenType.EndObject)
                {
                    if (reader.Read())
                    {
                        return Failure("Target parameters contain trailing data.");
                    }

                    return radius.HasValue
                        ? Result<long>.Success(radius.Value)
                        : Failure("Spatial target parameter 'radiusQuantized' is missing.");
                }

                if (reader.TokenType != JsonTokenType.PropertyName)
                {
                    return Failure("Spatial target parameter 'radiusQuantized' is invalid.");
                }

                string? name = reader.GetString();
                if (!reader.Read() || reader.TokenType != JsonTokenType.Number ||
                    !reader.TryGetInt64(out long value) ||
                    !string.Equals(name, "radiusQuantized", StringComparison.Ordinal))
                {
                    return Failure("Spatial target parameter 'radiusQuantized' is invalid.");
                }

                if (radius.HasValue)
                {
                    return Failure("Spatial target parameter 'radiusQuantized' is duplicated.");
                }

                if (value < 0)
                {
                    return Failure("Spatial target parameter 'radiusQuantized' must be non-negative.");
                }

                radius = value;
            }

            return Failure("Target parameter payload is truncated.");
        }
        catch (JsonException exception)
        {
            return Failure("Target parameters are not valid JSON: " + exception.Message);
        }
    }

    private static Result<long> Failure(string message)
        => Result<long>.Failure(new GsrError(ErrorCode.ValidationFailed, message));

    private static BigInteger DistanceSquared(SpatialCoordinate left, SpatialCoordinate right)
    {
        BigInteger dx = new BigInteger(left.X) - new BigInteger(right.X);
        BigInteger dy = new BigInteger(left.Y) - new BigInteger(right.Y);
        BigInteger dz = new BigInteger(left.Z) - new BigInteger(right.Z);
        return (dx * dx) + (dy * dy) + (dz * dz);
    }
}

internal sealed class TestEnvelopeProvider : ICommandEnvelopeProvider
{
    private readonly WorldId _world;
    private readonly TimeDomainService _timeService;

    public TestEnvelopeProvider(WorldId world, TimeDomainService timeService)
    {
        _world = world;
        _timeService = timeService;
    }

    public Result<CommandEnvelope> Resolve(ICommand command)
    {
        long tick = _timeService.CurrentTick.Value;
        if (command is AddSoilAmendmentCommand amendment)
        {
            return Result<CommandEnvelope>.Success(new CommandEnvelope(
                amendment.Id,
                _world,
                tick,
                FireToFertilityTestFixture.Issuer,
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
                FireToFertilityTestFixture.Issuer,
                season.IdempotencyKey,
                null,
                season.Causality,
                season.Schema,
                season.SchemaVersion,
                ReadOnlyMemory<byte>.Empty));
        }

        return Result<CommandEnvelope>.Failure(new GsrError(
            ErrorCode.SchemaMismatch,
            "Command type is not supported by the test envelope provider."));
    }
}

internal sealed class TestVersionSource : ICommandVersionSource
{
    private readonly SoilFertilityCommandHandler _soilHandler;

    public TestVersionSource(SoilFertilityCommandHandler soilHandler)
    {
        _soilHandler = soilHandler;
    }

    public Result<long> GetCurrentVersion(ICommand command)
        => command is AddSoilAmendmentCommand amendment
            ? _soilHandler.ReadPlotVersion(amendment.Plot)
            : Result<long>.Failure(new GsrError(ErrorCode.SchemaMismatch, "Unsupported command version source."));
}

internal sealed class TestProcessCropSeasonHandler : ICommandHandler<ProcessCropSeasonCommand>
{
    private readonly CropGrowthProcessor _cropProcessor;

    public TestProcessCropSeasonHandler(CropGrowthProcessor cropProcessor)
    {
        _cropProcessor = cropProcessor;
    }

    public CommandResult Handle(in ProcessCropSeasonCommand command, in CommandContext context)
        => _cropProcessor.ProcessCropSeason(in command, in context);
}

internal sealed class RecordingCommitCoordinator : ICommitCoordinator
{
    private readonly ICommitCoordinator _inner;
    private readonly List<CommitBatchResult> _batches = new();

    public RecordingCommitCoordinator(ICommitCoordinator inner)
    {
        _inner = inner;
    }

    public CommitBatchResult Commit(long tick, IReadOnlyList<IntentBuffer> buffers)
    {
        CommitBatchResult result = _inner.Commit(tick, buffers);
        _batches.Add(result);
        return result;
    }

    public IReadOnlyList<CommitBatchResult> Drain()
    {
        CommitBatchResult[] drained = _batches.ToArray();
        _batches.Clear();
        return Array.AsReadOnly(drained);
    }
}

internal sealed class TestProposalSink : ICommandProposalSink
{
    public List<ICommand> Commands { get; } = new();

    public Result<Unit> Add(ICommand command)
    {
        if (command is null)
        {
            return Result<Unit>.Failure(new GsrError(ErrorCode.InvalidArgument, "Command is null."));
        }

        Commands.Add(command);
        return Result<Unit>.Success(Unit.Value);
    }
}

internal sealed class TestBinaryWriter
{
    private readonly List<byte> _buffer = new();

    public void WriteUInt16(ushort value)
    {
        Span<byte> bytes = stackalloc byte[sizeof(ushort)];
        BinaryPrimitives.WriteUInt16LittleEndian(bytes, value);
        _buffer.AddRange(bytes.ToArray());
    }

    public void WriteInt32(int value)
    {
        Span<byte> bytes = stackalloc byte[sizeof(int)];
        BinaryPrimitives.WriteInt32LittleEndian(bytes, value);
        _buffer.AddRange(bytes.ToArray());
    }

    public void WriteInt64(long value)
    {
        Span<byte> bytes = stackalloc byte[sizeof(long)];
        BinaryPrimitives.WriteInt64LittleEndian(bytes, value);
        _buffer.AddRange(bytes.ToArray());
    }

    public void WriteUInt64(ulong value)
    {
        Span<byte> bytes = stackalloc byte[sizeof(ulong)];
        BinaryPrimitives.WriteUInt64LittleEndian(bytes, value);
        _buffer.AddRange(bytes.ToArray());
    }

    public void WriteStableId(StableId id)
    {
        WriteUInt64(id.High);
        WriteUInt64(id.Low);
    }

    public void WriteString(string value)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(value);
        WriteInt32(bytes.Length);
        _buffer.AddRange(bytes);
    }

    public byte[] ToArray() => _buffer.ToArray();
}

internal sealed class TestBinaryReader
{
    private readonly byte[] _data;
    private int _offset;

    public TestBinaryReader(ReadOnlyMemory<byte> payload)
    {
        _data = payload.ToArray();
    }

    public int ReadInt32() => BinaryPrimitives.ReadInt32LittleEndian(Take(sizeof(int)));

    public long ReadInt64() => BinaryPrimitives.ReadInt64LittleEndian(Take(sizeof(long)));

    public ulong ReadUInt64() => BinaryPrimitives.ReadUInt64LittleEndian(Take(sizeof(ulong)));

    public ushort ReadUInt16() => BinaryPrimitives.ReadUInt16LittleEndian(Take(sizeof(ushort)));

    public StableId ReadStableId() => new(ReadUInt64(), ReadUInt64());

    public string ReadString()
    {
        int length = ReadInt32();
        if (length < 0 || length > 1024)
        {
            throw new FormatException("Invalid string length.");
        }

        return new UTF8Encoding(false, true).GetString(Take(length));
    }

    public void EnsureEnd()
    {
        if (_offset != _data.Length)
        {
            throw new FormatException("Trailing bytes.");
        }
    }

    private ReadOnlySpan<byte> Take(int count)
    {
        if (count < 0 || _offset + count > _data.Length)
        {
            throw new FormatException("Truncated payload.");
        }

        ReadOnlySpan<byte> slice = _data.AsSpan(_offset, count);
        _offset += count;
        return slice;
    }
}

internal sealed class TestStateHashWriter
{
    private readonly List<byte> _buffer = new();

    public TestStateHashWriter(string domain, int version)
    {
        AddString(domain);
        AddInt32(version);
    }

    public void AddBool(bool value) => _buffer.Add(value ? (byte)1 : (byte)0);

    public void AddInt32(int value)
    {
        Span<byte> bytes = stackalloc byte[sizeof(int)];
        BinaryPrimitives.WriteInt32LittleEndian(bytes, value);
        Append(bytes);
    }

    public void AddInt64(long value)
    {
        Span<byte> bytes = stackalloc byte[sizeof(long)];
        BinaryPrimitives.WriteInt64LittleEndian(bytes, value);
        Append(bytes);
    }

    public void AddUInt64(ulong value)
    {
        Span<byte> bytes = stackalloc byte[sizeof(ulong)];
        BinaryPrimitives.WriteUInt64LittleEndian(bytes, value);
        Append(bytes);
    }

    public void AddStableId(StableId id)
    {
        AddUInt64(id.High);
        AddUInt64(id.Low);
    }

    public void AddObjectRef(ObjectRef reference)
    {
        AddUInt64(reference.World.High);
        AddUInt64(reference.World.Low);
        AddString(reference.Kind.Value);
        AddStableId(reference.Id);
    }

    public void AddString(string? value)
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

    public void AddBytes(ReadOnlySpan<byte> bytes)
    {
        AddInt32(bytes.Length);
        Append(bytes);
    }

    public byte[] ToArray() => _buffer.ToArray();

    private void Append(ReadOnlySpan<byte> bytes)
    {
        for (int index = 0; index < bytes.Length; index++)
        {
            _buffer.Add(bytes[index]);
        }
    }
}
