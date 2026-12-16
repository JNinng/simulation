using Gsr.Abstractions.Commands;
using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Messages;
using Gsr.Abstractions.Numerics;
using Gsr.Abstractions.Results;
using Gsr.Abstractions.Serialization;
using Gsr.Domains.Agriculture.Contracts;
using Gsr.Domains.CalendarWeather.Contracts;
using Gsr.Domains.Combat.Contracts;
using Gsr.Events.Contracts;
using Gsr.Integrations.CombatAgriculture;
using Gsr.Persistence.Contracts;
using Gsr.Persistence.Json;
using Gsr.Rules.Abstractions;
using Gsr.Rules.Runtime.Targets;
using Xunit;

namespace Gsr.IntegrationTests.FireToFertility;

public sealed class FireToFertilityE2ETests
{
    private const string ThresholdCrossedEventType = "gsr.agriculture.soil-fertility-threshold-crossed";
    private const long ExpectedDeltaRawForTenFire = 1_073_741_820L;
    private const long ExpectedQualityRawDefault = 2_684_354_558L;
    private const long ExpectedQualityRawSmall = 2_254_857_830L;
    private const long ExpectedQualityRawDoubleFactor = 3_006_477_107L;

    private static CausalityId Causality(ulong ordinal)
        => new(new StableId(0x9001, ordinal));

    [Fact]
    public void Run_FireDamageWithinRangeAndSeasonBoundary_ProducesGoldenFertilityThresholdAndQuality()
    {
        TestWorld world = TestWorld.Create();
        DamagePacket packet = FirePacket(world, Fixed64.FromInt64(10), Causality(1));

        Result<TestDamageStep> damage = world.DeliverDamage(packet, tick: 1);

        Assert.True(damage.IsSuccess, damage.Error.Message);
        Assert.True(damage.Value.DamageResult.Succeeded, damage.Value.DamageResult.Reason);
        DamageResolved resolved = Assert.Single(damage.Value.DamageResult.DamageEvents);
        Assert.Equal("fire", resolved.DamageType.Value);
        Assert.Equal(Fixed64.FromInt64(10), resolved.AmountApplied);
        Assert.Equal(Fixed64.FromInt64(-10), resolved.HealthDelta);
        Assert.Equal(2, resolved.TargetVersion);

        long expectedFertilityRaw = Fixed64.One.Raw + ExpectedDeltaRawForTenFire;
        foreach (ObjectRef plot in world.PlotRefs)
        {
            Assert.Equal(new Fixed64(expectedFertilityRaw), world.ReadFertility(plot));
            Assert.Equal(2, world.ReadPlotVersion(plot));
        }

        Assert.Equal(2, world.CountEvents("gsr.agriculture.soil-fertility-changed"));
        Assert.Equal(2, world.CountEvents(ThresholdCrossedEventType));
        foreach (EventEnvelope thresholdEvent in world.EventsOfType(ThresholdCrossedEventType))
        {
            Result<SoilFertilityThresholdCrossed> decoded =
                SoilFertilityEventPayloadCodec.DecodeThresholdCrossed(thresholdEvent.Payload);
            Assert.True(decoded.IsSuccess, decoded.Error.Message);
            Assert.Equal(FireToFertilityTestFixture.ThresholdId, decoded.Value.ThresholdId);
            Assert.Equal(Fixed64.One, decoded.Value.Previous);
            Assert.Equal(new Fixed64(expectedFertilityRaw), decoded.Value.Current);
        }

        Result<TestSeasonStep> season = world.ProcessSeasonBoundary(tick: 10);

        Assert.True(season.IsSuccess, season.Error.Message);
        SeasonStarted seasonStarted = Assert.Single(season.Value.SeasonEvents);
        Assert.Equal(1, seasonStarted.SeasonOrdinal);
        Assert.Equal(FireToFertilityTestFixture.CalendarSeasonSummer, seasonStarted.Season.Value);
        ProcessCropSeasonCommand command = Assert.IsType<ProcessCropSeasonCommand>(
            Assert.Single(season.Value.Commands));
        Assert.Equal(FireToFertilityTestFixture.CalendarKey, command.CalendarKey);
        Assert.Equal(FireToFertilityTestFixture.CalendarSeasonSummer, command.SeasonKey);
        Assert.Equal(1, command.SeasonOrdinal);
        Assert.Equal(AgricultureCommandSchemas.ProcessCropSeason, command.Schema);
        Assert.Equal(AgricultureCommandSchemas.ProcessCropSeasonVersion, command.SchemaVersion);

        Assert.Equal(2, world.CountEvents("gsr.agriculture.crop-quality-committed"));
        Assert.Equal(2, world.CountEvents("gsr.agriculture.crop-season-processed"));
        Assert.Equal(2, world.CountEvents("gsr.agriculture.crop-stage-changed"));
        CropInstance[] crops = world.EnumerateCrops().ToArray();
        Assert.Equal(2, crops.Length);
        foreach (CropInstance crop in crops)
        {
            Assert.Equal(new Fixed64(ExpectedQualityRawDefault), crop.Quality);
            Assert.Equal(1, crop.LastProcessedSeasonOrdinal);
            Assert.Equal(FireToFertilityTestFixture.CalendarSeasonSummer, crop.LastProcessedSeasonKey);
            Assert.Equal("mature", crop.GrowthStageId);
            Assert.Equal(2, crop.Version);
        }
    }

    [Fact]
    public void DeliverDamage_MixedFireAndPhysicalComponents_OnlyFireTriggersRule()
    {
        TestWorld world = TestWorld.Create();
        DamagePacket packet = new(
            world.Source,
            world.Target,
            [
                new DamageComponent(new DamageTypeId("fire"), Fixed64.FromInt64(10), Fixed64.Zero),
                new DamageComponent(new DamageTypeId("physical"), Fixed64.FromInt64(5), Fixed64.Zero),
            ],
            Causality(2),
            null,
            0);

        Result<TestDamageStep> result = world.DeliverDamage(packet, tick: 1);

        Assert.True(result.IsSuccess, result.Error.Message);
        Assert.Equal(2, result.Value.DamageResult.DamageEvents.Count);
        Assert.Equal("fire", result.Value.DamageResult.DamageEvents[0].DamageType.Value);
        Assert.Equal("physical", result.Value.DamageResult.DamageEvents[1].DamageType.Value);
        Assert.Equal(2, world.CountEvents("gsr.agriculture.soil-fertility-changed"));
        Assert.Equal(2, world.CountEvents("gsr.agriculture.soil-fertility-threshold-crossed"));
        Assert.Equal(1, world.RuleInstances[0].ActivationCount);
        long expectedRaw = Fixed64.One.Raw + ExpectedDeltaRawForTenFire;
        foreach (ObjectRef plot in world.PlotRefs)
        {
            Assert.Equal(new Fixed64(expectedRaw), world.ReadFertility(plot));
        }
    }

    [Fact]
    public void DeliverDamage_FullyShieldAbsorbed_EmitsNoDamageResolvedAndNoFertility()
    {
        TestWorld world = TestWorld.Create();
        Assert.True(world.ConfigureTargetHealth(
            Fixed64.FromInt64(100),
            Fixed64.FromInt64(100),
            Fixed64.FromInt64(50)).IsSuccess);
        DamagePacket packet = FirePacket(world, Fixed64.FromInt64(10), Causality(3));

        Result<TestDamageStep> result = world.DeliverDamage(packet, tick: 1);

        Assert.True(result.IsSuccess, result.Error.Message);
        Assert.True(result.Value.DamageResult.Succeeded, result.Value.DamageResult.Reason);
        Assert.Empty(result.Value.DamageResult.DamageEvents);
        Assert.Equal(0, world.CountEvents("gsr.agriculture.soil-fertility-changed"));
        Assert.Equal(0, world.CountEvents("gsr.agriculture.soil-fertility-threshold-crossed"));
        foreach (ObjectRef plot in world.PlotRefs)
        {
            Assert.Equal(Fixed64.One, world.ReadFertility(plot));
            Assert.Equal(1, world.ReadPlotVersion(plot));
        }
    }

    [Fact]
    public void ProcessSeasonBoundary_SmallFireBelowThreshold_EmitsNoThresholdAndReducedQuality()
    {
        TestWorld world = TestWorld.Create();
        DamagePacket packet = FirePacket(world, Fixed64.FromInt64(2), Causality(4));

        Result<TestDamageStep> damage = world.DeliverDamage(packet, tick: 1);

        Assert.True(damage.IsSuccess, damage.Error.Message);
        Assert.Equal(2, world.CountEvents("gsr.agriculture.soil-fertility-changed"));
        Assert.Equal(0, world.CountEvents("gsr.agriculture.soil-fertility-threshold-crossed"));
        Result<TestSeasonStep> season = world.ProcessSeasonBoundary(tick: 10);
        Assert.True(season.IsSuccess, season.Error.Message);
        foreach (CropInstance crop in world.EnumerateCrops())
        {
            Assert.Equal(new Fixed64(ExpectedQualityRawSmall), crop.Quality);
        }
    }

    [Fact]
    public void DeliverDamage_SecondFireAfterThreshold_DoesNotReemitThresholdCrossed()
    {
        TestWorld world = TestWorld.Create();

        Assert.True(world.DeliverDamage(
            FirePacket(world, Fixed64.FromInt64(10), Causality(5)),
            tick: 1).IsSuccess);
        Assert.Equal(2, world.CountEvents("gsr.agriculture.soil-fertility-threshold-crossed"));
        Assert.True(world.DeliverDamage(
            FirePacket(world, Fixed64.FromInt64(10), Causality(6)),
            tick: 2).IsSuccess);

        Assert.Equal(2, world.CountEvents("gsr.agriculture.soil-fertility-threshold-crossed"));
        Assert.Equal(4, world.CountEvents("gsr.agriculture.soil-fertility-changed"));
        long expectedRaw = Fixed64.One.Raw + (2 * ExpectedDeltaRawForTenFire);
        foreach (ObjectRef plot in world.PlotRefs)
        {
            Assert.Equal(new Fixed64(expectedRaw), world.ReadFertility(plot));
            Assert.Equal(3, world.ReadPlotVersion(plot));
        }
    }

    [Fact]
    public void RedeliverCombatEvent_SameEvent_IsIdempotentForFertilityAndThresholdEvents()
    {
        TestWorld world = TestWorld.Create();
        Assert.True(world.DeliverDamage(
            FirePacket(world, Fixed64.FromInt64(10), Causality(7)),
            tick: 1).IsSuccess);
        EventEnvelope envelope = Assert.Single(world.EventsOfType("gsr.combat.damage-resolved"));
        long fertilityBefore = world.ReadFertility(world.PlotRefs[0]).Raw;
        long versionBefore = world.ReadPlotVersion(world.PlotRefs[0]);
        int changedBefore = world.CountEvents("gsr.agriculture.soil-fertility-changed");
        int thresholdBefore = world.CountEvents("gsr.agriculture.soil-fertility-threshold-crossed");

        Result<TestDamageStep> redelivery = world.RedeliverCombatEvent(envelope, tick: 1);

        Assert.True(redelivery.IsSuccess, redelivery.Error.Message);
        Assert.Equal(fertilityBefore, world.ReadFertility(world.PlotRefs[0]).Raw);
        Assert.Equal(versionBefore, world.ReadPlotVersion(world.PlotRefs[0]));
        Assert.Equal(changedBefore, world.CountEvents("gsr.agriculture.soil-fertility-changed"));
        Assert.Equal(thresholdBefore, world.CountEvents("gsr.agriculture.soil-fertility-threshold-crossed"));
    }

    [Fact]
    public void Run_RepeatedFromSameInitialState_ProducesSameStateHashAndResults()
    {
        TestWorld first = TestWorld.Create();
        TestWorld second = TestWorld.Create();
        DamagePacket firstPacket = FirePacket(first, Fixed64.FromInt64(10), Causality(8));
        DamagePacket secondPacket = FirePacket(second, Fixed64.FromInt64(10), Causality(8));

        Assert.True(first.DeliverDamage(firstPacket, tick: 1).IsSuccess);
        Assert.True(second.DeliverDamage(secondPacket, tick: 1).IsSuccess);
        Assert.True(first.ProcessSeasonBoundary(tick: 10).IsSuccess);
        Assert.True(second.ProcessSeasonBoundary(tick: 10).IsSuccess);

        Assert.Equal(first.ComputeStateHash(), second.ComputeStateHash());
        Assert.Equal(
            first.PlotRefs.Select(plot => first.ReadFertility(plot).Raw).ToArray(),
            second.PlotRefs.Select(plot => second.ReadFertility(plot).Raw).ToArray());
        Assert.Equal(
            first.EnumerateCrops().Select(crop => crop.Quality.Raw).ToArray(),
            second.EnumerateCrops().Select(crop => crop.Quality.Raw).ToArray());
        Assert.Equal(
            first.Events.Select(envelope => envelope.Id).ToArray(),
            second.Events.Select(envelope => envelope.Id).ToArray());
        Assert.Equal(
            first.Events.Select(envelope => envelope.Type).ToArray(),
            second.Events.Select(envelope => envelope.Type).ToArray());
    }

    [Fact]
    public void SaveSnapshotAndRestore_ContinueAcrossNextSeason_MatchesUninterruptedRunAndPreservesOpaqueData()
    {
        OpaqueRecord optional = CreateOptionalOpaqueRecord();
        TestWorld uninterrupted = TestWorld.Create();
        Assert.True(uninterrupted.AddOptionalOpaqueRecord(optional).IsSuccess);
        Assert.True(uninterrupted.DeliverDamage(
            FirePacket(uninterrupted, Fixed64.FromInt64(10), Causality(9)),
            tick: 1).IsSuccess);
        Assert.True(uninterrupted.ProcessSeasonBoundary(tick: 10).IsSuccess);
        Assert.True(uninterrupted.DeliverDamage(
            FirePacket(uninterrupted, Fixed64.FromInt64(5), Causality(10)),
            tick: 11).IsSuccess);
        Assert.True(uninterrupted.ProcessSeasonBoundary(tick: 30).IsSuccess);

        TestWorld interrupted = TestWorld.Create();
        Assert.True(interrupted.DeliverDamage(
            FirePacket(interrupted, Fixed64.FromInt64(10), Causality(9)),
            tick: 1).IsSuccess);
        Assert.True(interrupted.ProcessSeasonBoundary(tick: 10).IsSuccess);
        Assert.True(interrupted.AddOptionalOpaqueRecord(optional).IsSuccess);
        TestWorldSnapshot snapshot = interrupted.ExportSnapshot();
        TestWorld restored = TestWorld.Restore(snapshot);
        Assert.True(restored.DeliverDamage(
            FirePacket(restored, Fixed64.FromInt64(5), Causality(10)),
            tick: 11).IsSuccess);
        Assert.True(restored.ProcessSeasonBoundary(tick: 30).IsSuccess);

        Assert.Equal(uninterrupted.ComputeStateHash(), restored.ComputeStateHash());
        Assert.Equal(
            uninterrupted.PlotRefs.Select(plot => uninterrupted.ReadFertility(plot).Raw).ToArray(),
            restored.PlotRefs.Select(plot => restored.ReadFertility(plot).Raw).ToArray());
        Assert.Equal(
            uninterrupted.EnumerateCrops().Select(crop => crop.Quality.Raw).ToArray(),
            restored.EnumerateCrops().Select(crop => crop.Quality.Raw).ToArray());
        OpaqueRecord restoredOpaque = Assert.Single(restored.ExportOpaqueRecords());
        Assert.Equal(optional.Schema, restoredOpaque.Schema);
        Assert.Equal(optional.SchemaVersion, restoredOpaque.SchemaVersion);
        Assert.Equal(optional.OwnerModuleId, restoredOpaque.OwnerModuleId);
        Assert.Equal(optional.Required, restoredOpaque.Required);
        Assert.Equal(optional.Checksum, restoredOpaque.Checksum);
        Assert.Equal(optional.RawPayload.ToArray(), restoredOpaque.RawPayload.ToArray());
    }

    [Fact]
    public void Run_ModifiedActionParameterInRuleDsl_ChangesFertilityAndQualityWithoutCoreChanges()
    {
        byte[] defaultJson = FireToFertilityTestFixture.LoadRuleJson();
        string modifiedText = FireToFertilityTestFixture.ReplaceActionParameter(
            FireToFertilityTestFixture.LoadRuleText(),
            "\"amountPerAppliedDamage\": 0.025",
            "\"amountPerAppliedDamage\": 0.05");
        byte[] modifiedJson = System.Text.Encoding.UTF8.GetBytes(modifiedText);

        TestWorld baseline = TestWorld.Create(defaultJson);
        TestWorld modified = TestWorld.Create(modifiedJson);
        Assert.True(baseline.DeliverDamage(
            FirePacket(baseline, Fixed64.FromInt64(10), Causality(11)),
            tick: 1).IsSuccess);
        Assert.True(modified.DeliverDamage(
            FirePacket(modified, Fixed64.FromInt64(10), Causality(11)),
            tick: 1).IsSuccess);
        Assert.True(baseline.ProcessSeasonBoundary(tick: 10).IsSuccess);
        Assert.True(modified.ProcessSeasonBoundary(tick: 10).IsSuccess);

        Assert.NotEqual(
            baseline.ReadFertility(baseline.PlotRefs[0]).Raw,
            modified.ReadFertility(modified.PlotRefs[0]).Raw);
        Assert.Equal(
            new Fixed64(ExpectedQualityRawDefault),
            baseline.EnumerateCrops().First().Quality);
        Assert.Equal(
            new Fixed64(ExpectedQualityRawDoubleFactor),
            modified.EnumerateCrops().First().Quality);
    }

    [Fact]
    public void DeliverDamage_RuleCommandBudgetExceeded_RollsBackWithoutSoilStateOrEvents()
    {
        string modifiedText = FireToFertilityTestFixture.ReplaceActionParameter(
            FireToFertilityTestFixture.LoadRuleText(),
            "\"maxCommands\": 12",
            "\"maxCommands\": 1");
        TestWorld world = TestWorld.Create(System.Text.Encoding.UTF8.GetBytes(modifiedText));

        Result<TestDamageStep> damage = world.DeliverDamage(
            FirePacket(world, Fixed64.FromInt64(10), Causality(12)),
            tick: 1);

        Assert.True(damage.IsSuccess, damage.Error.Message);
        Assert.Contains(
            damage.Value.Diagnostics,
            diagnostic => diagnostic.IsError &&
                diagnostic.Code.Contains("BUDGET", StringComparison.Ordinal));
        foreach (ObjectRef plot in world.PlotRefs)
        {
            Assert.Equal(Fixed64.One, world.ReadFertility(plot));
            Assert.Equal(1, world.ReadPlotVersion(plot));
        }

        Assert.Equal(0, world.CountEvents("gsr.agriculture.soil-fertility-changed"));
        Assert.Equal(0, world.CountEvents("gsr.agriculture.soil-fertility-threshold-crossed"));
        Assert.Equal(RuleInstanceState.Faulted, world.RuleInstances[0].State);
    }

    [Fact]
    public void DeliverDamage_RetiredPlotWithIgnorePolicy_AmendsRemainingPlotsAndDiagnosesMissingTarget()
    {
        TestWorld world = TestWorld.Create(missingPolicy: TargetMissingPolicy.Ignore);
        ObjectRef retiredPlot = world.PlotRefs[0];
        ObjectRef livePlot = world.PlotRefs[1];
        Assert.True(world.RetireSourcePlot(retiredPlot).IsSuccess);

        Result<TestDamageStep> damage = world.DeliverDamage(
            FirePacket(world, Fixed64.FromInt64(10), Causality(13)),
            tick: 1);

        Assert.True(damage.IsSuccess, damage.Error.Message);
        Assert.Equal(Fixed64.One, world.ReadFertility(retiredPlot));
        Assert.Equal(2, world.ReadPlotVersion(retiredPlot));
        Assert.Equal(
            new Fixed64(Fixed64.One.Raw + ExpectedDeltaRawForTenFire),
            world.ReadFertility(livePlot));
        Assert.Equal(2, world.ReadPlotVersion(livePlot));
        Assert.Contains(
            damage.Value.Diagnostics,
            diagnostic => !diagnostic.IsError &&
                string.Equals(diagnostic.Code, "TARGET_MISSING", StringComparison.Ordinal));
    }

    [Fact]
    public void DeliverDamage_RetiredPlotWithRejectPolicy_ProducesNoCommandsAndNoStateChange()
    {
        TestWorld world = TestWorld.Create(missingPolicy: TargetMissingPolicy.Reject);
        ObjectRef retiredPlot = world.PlotRefs[0];
        ObjectRef livePlot = world.PlotRefs[1];
        Assert.True(world.RetireSourcePlot(retiredPlot).IsSuccess);

        Result<TestDamageStep> damage = world.DeliverDamage(
            FirePacket(world, Fixed64.FromInt64(10), Causality(14)),
            tick: 1);

        Assert.True(damage.IsSuccess, damage.Error.Message);
        Assert.Empty(damage.Value.Commands);
        Assert.Equal(Fixed64.One, world.ReadFertility(retiredPlot));
        Assert.Equal(Fixed64.One, world.ReadFertility(livePlot));
        Assert.Equal(0, world.CountEvents("gsr.agriculture.soil-fertility-changed"));
        Assert.Contains(
            damage.Value.Diagnostics,
            diagnostic => diagnostic.IsError &&
                string.Equals(diagnostic.Code, "RULE_TARGET_RESOLUTION_FAILED", StringComparison.Ordinal));
    }

    [Fact]
    public void ProcessSeasonBoundary_DuplicateSeasonDelivery_DoesNotRepeatCropQualityUpdate()
    {
        TestWorld world = TestWorld.Create();
        Assert.True(world.DeliverDamage(
            FirePacket(world, Fixed64.FromInt64(10), Causality(15)),
            tick: 1).IsSuccess);
        Assert.True(world.ProcessSeasonBoundary(tick: 10).IsSuccess);
        CropInstance before = world.EnumerateCrops().First();
        EventId seasonEventId = new(new StableId(0xA001, 1));
        CausalityId seasonCausality = new(new StableId(0xA002, 1));
        SeasonStarted seasonStarted = new(
            new CalendarId(FireToFertilityTestFixture.CalendarKey),
            new SeasonId(FireToFertilityTestFixture.CalendarSeasonSummer),
            1,
            10);

        Result<TestSeasonStep> duplicateSameEvent = world.DeliverSeasonStarted(
            seasonStarted,
            seasonEventId,
            seasonCausality,
            tick: 10);
        Result<TestSeasonStep> duplicateDifferentEvent = world.DeliverSeasonStarted(
            seasonStarted,
            new EventId(new StableId(0xA001, 2)),
            new CausalityId(new StableId(0xA002, 2)),
            tick: 10);

        Assert.True(duplicateSameEvent.IsSuccess, duplicateSameEvent.Error.Message);
        Assert.True(duplicateDifferentEvent.IsSuccess, duplicateDifferentEvent.Error.Message);
        CropInstance after = world.EnumerateCrops().First();
        Assert.Equal(before.Version, after.Version);
        Assert.Equal(before.Quality, after.Quality);
        Assert.Equal(before.LastProcessedSeasonOrdinal, after.LastProcessedSeasonOrdinal);
        Assert.Equal(2, world.CountEvents("gsr.agriculture.crop-quality-committed"));
    }

    [Fact]
    public void ProcessSeasonBoundary_NextSeasonOrdinal_UpdatesCropQualityOnce()
    {
        TestWorld world = TestWorld.Create();
        Assert.True(world.DeliverDamage(
            FirePacket(world, Fixed64.FromInt64(10), Causality(16)),
            tick: 1).IsSuccess);
        Assert.True(world.ProcessSeasonBoundary(tick: 10).IsSuccess);
        CropInstance firstSeason = world.EnumerateCrops().First();
        Assert.Equal(1, firstSeason.LastProcessedSeasonOrdinal);

        Result<TestSeasonStep> secondSeason = world.ProcessSeasonBoundary(tick: 30);

        Assert.True(secondSeason.IsSuccess, secondSeason.Error.Message);
        SeasonStarted season = Assert.Single(secondSeason.Value.SeasonEvents);
        Assert.Equal(2, season.SeasonOrdinal);
        Assert.Equal(FireToFertilityTestFixture.CalendarSeasonSpring, season.Season.Value);
        CropInstance after = world.EnumerateCrops().First();
        Assert.Equal(2, after.LastProcessedSeasonOrdinal);
        Assert.Equal(3, after.Version);
        Assert.Equal(new Fixed64(ExpectedQualityRawDefault), after.Quality);
        Assert.Equal(4, world.CountEvents("gsr.agriculture.crop-quality-committed"));
    }

    private static DamagePacket FirePacket(TestWorld world, Fixed64 amount, CausalityId causality)
        => new(
            world.Source,
            world.Target,
            [new DamageComponent(new DamageTypeId("fire"), amount, Fixed64.Zero)],
            causality,
            null,
            0);

    private static OpaqueRecord CreateOptionalOpaqueRecord()
    {
        byte[] payload = [1, 2, 3, 4, 5];
        string checksum = SnapshotChecksum.ComputeChunkChecksum(payload);
        return new OpaqueRecord(
            new SchemaId("sample.unknown.optional"),
            1,
            "sample.unknown.mod",
            null,
            Required: false,
            new ReadOnlyMemory<byte>(payload),
            checksum);
    }
}
