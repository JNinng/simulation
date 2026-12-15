using Gsr.Abstractions.Commands;
using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Messages;
using Gsr.Abstractions.Numerics;
using Gsr.Abstractions.Random;
using Gsr.Abstractions.Results;
using Gsr.Abstractions.Serialization;
using Gsr.Domains.Agriculture.Contracts;
using Gsr.Domains.Agriculture.Runtime;
using Gsr.Events.Contracts;
using Gsr.Fields.Contracts;
using Gsr.Runtime.Commands;
using Gsr.Runtime.Random;
using Xunit;

namespace Gsr.Agriculture.UnitTests.Crops;

internal static class CropTestSupport
{
    internal const ulong WorldSeed = 0xABCDEF0123456789UL;
    internal static readonly WorldId World = Soil.SoilTestSupport.World;
    internal static readonly WorldId OtherWorld = Soil.SoilTestSupport.OtherWorld;
    internal static readonly TimeDomainId TickDomain = new(AgricultureEventSchemas.SimulationTickTimeDomainIdValue);
    internal static readonly TimeDomainId OtherDomain = new("test.crop.domain");

    internal static Fixed64 Fixed(long value) => Fixed64.FromInt64(value);
    internal static Fixed64 Raw(long raw) => Fixed64.FromRaw(raw);
    internal static Fixed64 Half => Fixed64.FromRaw(1L << 31);
    internal static Fixed64 Quarter => Fixed64.FromRaw(1L << 30);
    internal static Fixed64 ThreeQuarters => Fixed64.FromRaw((1L << 31) + (1L << 30));
    internal static Fixed64 TenPercent => new(-429_496_729L);
    internal static Fixed64 TwentyPercent => new(858_993_459L);

    internal static DefinitionRef DefRef(
        string name = "wheat",
        string hash = "hash-1",
        int major = 1,
        int minor = 0,
        int patch = 0)
    {
        DefinitionId id = DefinitionId.Create("gsr.test.crops", name).Value;
        return new DefinitionRef(id, new DefinitionVersion(major, minor, patch), hash);
    }

    internal static CropDefinition Definition(
        DefinitionRef? definition = null,
        IReadOnlyList<CropStageDefinition>? stages = null,
        int stagesPerSeason = 0,
        Fixed64? baseQuality = null,
        Fixed64? sensitivity = null,
        Fixed64? minimumQuality = null,
        Fixed64? maximumQuality = null,
        Fixed64? jitter = null,
        string? calculatorId = null,
        int calculatorVersion = CropQualityCalculator.Version,
        SchemaId? stateSchema = null,
        int stateSchemaVersion = CropStateContract.SchemaVersion,
        CropRngPolicy? rng = null)
    {
        return new CropDefinition(
            definition ?? DefRef(),
            stages ?? DefaultStages(),
            stagesPerSeason,
            baseQuality ?? Half,
            sensitivity ?? Fixed64.One,
            minimumQuality ?? Fixed64.Zero,
            maximumQuality ?? Fixed64.One,
            jitter ?? Fixed64.Zero,
            calculatorId ?? CropQualityCalculator.Id,
            calculatorVersion,
            stateSchema ?? CropStateContract.Schema,
            stateSchemaVersion,
            rng);
    }

    internal static IReadOnlyList<CropStageDefinition> DefaultStages()
    {
        return
        [
            new CropStageDefinition("seedling", 10),
            new CropStageDefinition("growing", 10),
            new CropStageDefinition("mature", 0),
        ];
    }

    internal static StableId CropId(ulong low, ulong high = 0) => new(high, low);

    internal static CommandId CommandId(ulong ordinal) => new(new StableId(0x7100, ordinal));

    internal static IdempotencyKey Key(string value) => new(value);

    internal static CausalityId Causality(ulong ordinal = 1) => new(new StableId(0x8100, ordinal));

    internal static ObjectRef Plot(ulong ordinal, WorldId? world = null)
        => Soil.SoilTestSupport.PlotRef(ordinal, world);

    internal static CommandContext Context(
        WorldId? world = null,
        long tick = 0,
        bool authorized = true,
        string issuer = "issuer.agriculture",
        CausalityId? causality = null)
        => new CommandContext(
            world ?? World,
            tick,
            issuer,
            causality ?? Causality(),
            authorized);

    internal static SowCropCommand SowCommand(
        StableId cropId,
        ObjectRef plot,
        DefinitionRef definition,
        string calendarKey = "calendar.main",
        ulong ordinal = 1,
        string? key = null,
        CausalityId? causality = null,
        CommandId? commandId = null)
    {
        return new SowCropCommand(
            commandId ?? CommandId(ordinal),
            CropCommandSchemas.SowCrop,
            CropCommandSchemas.SowCropVersion,
            cropId,
            plot,
            definition,
            calendarKey,
            Key(key ?? $"sow.key.{ordinal}"),
            causality ?? Causality(ordinal));
    }

    internal static ProcessCropSeasonCommand SeasonCommand(
        string calendarKey = "calendar.main",
        string seasonKey = "spring",
        long seasonOrdinal = 1,
        ulong ordinal = 100,
        string? key = null,
        CausalityId? causality = null,
        CommandId? commandId = null)
    {
        return new ProcessCropSeasonCommand(
            commandId ?? CommandId(ordinal),
            AgricultureCommandSchemas.ProcessCropSeason,
            AgricultureCommandSchemas.ProcessCropSeasonVersion,
            calendarKey,
            seasonKey,
            seasonOrdinal,
            Key(key ?? $"season.key.{ordinal}"),
            causality ?? Causality(ordinal));
    }

    internal static CropGrowthTickInput Tick(
        long tick,
        long units,
        CausalityId? causality = null,
        bool paused = false,
        int speed = 1,
        TimeDomainId? domain = null)
    {
        return new CropGrowthTickInput(
            tick,
            domain ?? TickDomain,
            units,
            causality ?? Causality(1),
            paused,
            speed);
    }

    internal sealed class CropEnvironment
    {
        internal required SoilFertilityFieldDefinition SoilDefinition { get; init; }
        internal required FieldStore FieldStore { get; init; }
        internal required PlotRegistry Plots { get; init; }
        internal required SoilFertilityCommandHandler SoilHandler { get; init; }
        internal required CropDefinitionRegistry Definitions { get; init; }
        internal required ICropQualityCalculator Calculator { get; init; }
        internal required ISoilFertilityReader SoilReader { get; init; }
        internal required IRandomService Random { get; init; }
        internal required CropGrowthProcessor Processor { get; init; }
        internal required AgricultureCommandService Service { get; init; }
    }

    internal static CropEnvironment CreateEnvironment(
        IReadOnlyList<CropDefinition>? definitions = null,
        ICropQualityCalculator? calculator = null,
        ISoilFertilityReader? reader = null,
        IRandomService? random = null,
        PlotRegistry? plots = null,
        FieldStore? store = null,
        SoilFertilityCommandHandler? soilHandler = null,
        SoilFertilityFieldDefinition? soilDefinition = null,
        WorldId? world = null)
    {
        WorldId effectiveWorld = world ?? World;
        SoilFertilityFieldDefinition effectiveSoil = soilDefinition ??
            Soil.SoilTestSupport.Definition(thresholds: [new SoilFertilityThreshold("high", Fixed(2))]);
        FieldStore effectiveStore = store ?? Soil.SoilTestSupport.Store(effectiveSoil);
        PlotRegistry effectivePlots = plots ?? new PlotRegistry();
        SoilFertilityCommandHandler effectiveSoilHandler =
            soilHandler ?? new SoilFertilityCommandHandler(effectiveStore, effectivePlots, effectiveSoil);
        CropDefinitionRegistry registry = new();
        if (definitions is not null)
        {
            foreach (CropDefinition definition in definitions)
            {
                Result<Unit> registered = registry.Register(definition);
                Assert.True(registered.IsSuccess, registered.Error.Message);
            }
        }

        ICropQualityCalculator effectiveCalculator = calculator ?? new CropQualityCalculator();
        ISoilFertilityReader effectiveReader = reader ?? new SoilFertilityReader(effectiveSoilHandler);
        IRandomService effectiveRandom = random ?? new RngService(effectiveWorld, WorldSeed);
        CropGrowthProcessor processor = new(
            effectiveWorld,
            registry,
            effectivePlots,
            effectiveCalculator,
            effectiveReader,
            effectiveRandom);
        AgricultureCommandService service = new(effectiveSoilHandler, processor);
        return new CropEnvironment
        {
            SoilDefinition = effectiveSoil,
            FieldStore = effectiveStore,
            Plots = effectivePlots,
            SoilHandler = effectiveSoilHandler,
            Definitions = registry,
            Calculator = effectiveCalculator,
            SoilReader = effectiveReader,
            Random = effectiveRandom,
            Processor = processor,
            Service = service,
        };
    }

    internal static ObjectRef RegisterPlot(
        CropEnvironment environment,
        ulong plotOrdinal,
        int x = 0,
        int y = 0,
        int z = 0,
        WorldId? world = null)
    {
        ObjectRef plot = Plot(plotOrdinal, world);
        Soil.SoilTestSupport.RegisterPlot(environment.Plots, plot, x, y, z);
        return plot;
    }

    internal static void SetSoil(
        CropEnvironment environment,
        ObjectRef plot,
        Fixed64 value)
    {
        PlotSnapshot snapshot = environment.Plots.Get(plot).Value;
        PlotCellAddress address = snapshot.SoilCell.Resolve(environment.SoilDefinition.Field).Value;
        long version = environment.FieldStore.GetChunkVersion(address.Chunk);
        Result<FieldWriteBatch> begin = environment.FieldStore.BeginWrite(
            address.Chunk,
            version,
            "test.crops");
        Assert.True(begin.IsSuccess, begin.Error.Message);
        using FieldWriteBatch batch = begin.Value;
        Result<Unit> set = batch.SetValue(address.LocalX, address.LocalY, address.LocalZ, value);
        Assert.True(set.IsSuccess, set.Error.Message);
        Result<Unit> commit = environment.FieldStore.Commit(batch);
        Assert.True(commit.IsSuccess, commit.Error.Message);
    }

    internal static CommandResult Sow(
        CropEnvironment environment,
        StableId cropId,
        ObjectRef plot,
        DefinitionRef definition,
        string calendarKey = "calendar.main",
        ulong ordinal = 1,
        string? key = null,
        long tick = 0,
        CausalityId? causality = null,
        CommandContext? context = null)
    {
        SowCropCommand command = SowCommand(
            cropId,
            plot,
            definition,
            calendarKey,
            ordinal,
            key,
            causality);
        CommandContext effective = context ?? Context(tick: tick, causality: causality ?? Causality(ordinal));
        return environment.Processor.SowCrop(in command, in effective);
    }

    internal static CommandResult Season(
        CropEnvironment environment,
        string calendarKey = "calendar.main",
        string seasonKey = "spring",
        long seasonOrdinal = 1,
        ulong ordinal = 100,
        string? key = null,
        long tick = 0,
        CausalityId? causality = null,
        CommandContext? context = null)
    {
        ProcessCropSeasonCommand command = SeasonCommand(
            calendarKey,
            seasonKey,
            seasonOrdinal,
            ordinal,
            key,
            causality);
        CommandContext effective = context ?? Context(tick: tick, causality: causality ?? Causality(ordinal));
        return environment.Processor.ProcessCropSeason(in command, in effective);
    }

    internal static CropStageChanged DecodeStageChanged(EventEnvelope envelope)
    {
        Result<CropStageChanged> decoded = CropEventPayloadCodec.DecodeStageChanged(envelope.Payload);
        Assert.True(decoded.IsSuccess, decoded.Error.Message);
        return decoded.Value;
    }

    internal static CropQualityCommitted DecodeQualityCommitted(EventEnvelope envelope)
    {
        Result<CropQualityCommitted> decoded = CropEventPayloadCodec.DecodeQualityCommitted(envelope.Payload);
        Assert.True(decoded.IsSuccess, decoded.Error.Message);
        return decoded.Value;
    }

    internal static CropSeasonProcessed DecodeSeasonProcessed(EventEnvelope envelope)
    {
        Result<CropSeasonProcessed> decoded = CropEventPayloadCodec.DecodeSeasonProcessed(envelope.Payload);
        Assert.True(decoded.IsSuccess, decoded.Error.Message);
        return decoded.Value;
    }

    internal static void AssertAccepted(CommandResult result)
    {
        Assert.True(result.Accepted, result.Reason);
        Assert.Equal(ErrorCode.None, result.ErrorCode);
        Assert.Null(result.Reason);
        Assert.NotNull(result.Events);
    }

    internal static void AssertRejected(CommandResult result, ErrorCode code, string reasonPrefix)
    {
        Assert.False(result.Accepted, "Command unexpectedly succeeded.");
        Assert.Equal(code, result.ErrorCode);
        Assert.NotNull(result.Reason);
        Assert.StartsWith(reasonPrefix, result.Reason, StringComparison.Ordinal);
        Assert.Empty(result.Events);
        Assert.Null(result.NewVersion);
    }

    internal static void AssertFailure<T>(Result<T> result, ErrorCode code, string reasonPrefix)
    {
        Assert.False(result.IsSuccess, "Result unexpectedly succeeded.");
        Assert.Equal(code, result.Error.Code);
        Assert.StartsWith(reasonPrefix, result.Error.Message, StringComparison.Ordinal);
    }

    internal static CropQualityInput QualityInput(
        ObjectRef plot,
        StableId cropId,
        DefinitionRef definition,
        Fixed64 baseQuality,
        Fixed64 soilFertility,
        Fixed64 sensitivity,
        string calendarKey = "calendar.main",
        string seasonKey = "spring",
        long seasonOrdinal = 1,
        long plotVersion = 1,
        long cropVersion = 1)
    {
        return new CropQualityInput(
            plot,
            cropId,
            definition,
            calendarKey,
            seasonKey,
            seasonOrdinal,
            baseQuality,
            soilFertility,
            sensitivity,
            plotVersion,
            cropVersion);
    }
}

internal sealed class StubSoilFertilityReader : ISoilFertilityReader
{
    internal Dictionary<ObjectRef, Fixed64> Values { get; } = new();

    internal Fixed64 DefaultValue { get; set; } = Fixed64.One;

    internal GsrError? Failure { get; set; }

    internal HashSet<ObjectRef> FailingPlots { get; } = new();

    internal int ReadCount { get; private set; }

    public Result<Fixed64> ReadSoilFertility(ObjectRef plot)
    {
        ReadCount++;
        if (Failure is { } failure)
        {
            return Result<Fixed64>.Failure(failure);
        }

        if (FailingPlots.Contains(plot))
        {
            return Result<Fixed64>.Failure(new GsrError(
                ErrorCode.NotFound,
                AgricultureErrorReasons.PlotNotFound,
                $"Plot '{plot.Id.High:x16}:{plot.Id.Low:x16}' is missing."));
        }

        return Values.TryGetValue(plot, out Fixed64 value)
            ? Result<Fixed64>.Success(value)
            : Result<Fixed64>.Success(DefaultValue);
    }
}

internal sealed class StubQualityCalculator : ICropQualityCalculator
{
    private readonly CropQualityCalculator _inner = new();

    internal string CalculatorId { get; set; } = CropQualityCalculator.Id;

    internal int CalculatorVersion { get; set; } = CropQualityCalculator.Version;

    internal Func<CropQualityInput, Result<CropQualityResult>>? OnCalculate { get; set; }

    public string CalculatorIdValue => CalculatorId;

    string ICropQualityCalculator.CalculatorId => CalculatorId;

    int ICropQualityCalculator.CalculatorVersion => CalculatorVersion;

    public Result<CropQualityResult> Calculate(in CropQualityInput input)
    {
        if (OnCalculate is null)
        {
            return _inner.Calculate(in input);
        }

        CropQualityInput copy = input;
        return OnCalculate(copy);
    }
}
