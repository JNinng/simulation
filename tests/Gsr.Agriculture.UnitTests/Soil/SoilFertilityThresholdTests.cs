using Gsr.Abstractions.Commands;
using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Messages;
using Gsr.Abstractions.Numerics;
using Gsr.Abstractions.Results;
using Gsr.Abstractions.Serialization;
using Gsr.Domains.Agriculture.Contracts;
using Gsr.Domains.Agriculture.Runtime;
using Gsr.Events.Contracts;
using Gsr.Runtime.Commands;
using Xunit;

namespace Gsr.Agriculture.UnitTests.Soil;

public sealed class SoilFertilityThresholdTests
{
    [Fact]
    public void AddSoilAmendment_CrossesThreshold_EmitsChangedThenThresholdOnce()
    {
        SoilFertilityFieldDefinition definition = SoilTestSupport.Definition(
            thresholds: [SoilTestSupport.Threshold("mid", 5)]);
        SoilFertilityCommandHandler handler = SoilTestSupport.Handler(definition, out _, out PlotRegistry plots);
        ObjectRef plot = SoilTestSupport.PlotRef(1);
        SoilTestSupport.RegisterPlot(plots, plot);

        CommandResult result = SoilTestSupport.Execute(
            handler,
            SoilTestSupport.Amendment(plot, 6, expectedVersion: 1, ordinal: 1, causality: SoilTestSupport.Causality(9)),
            SoilTestSupport.Context(tick: 7));

        SoilTestSupport.AssertAccepted(result);
        Assert.Equal(2, result.Events.Count);
        EventEnvelope changedEnvelope = result.Events[0];
        EventEnvelope thresholdEnvelope = result.Events[1];
        Assert.Equal(new EventTypeId("gsr.agriculture.soil-fertility-changed"), changedEnvelope.Type);
        Assert.Equal(0U, changedEnvelope.Sequence);
        Assert.Equal(new EventTypeId("gsr.agriculture.soil-fertility-threshold-crossed"), thresholdEnvelope.Type);
        Assert.Equal(AgricultureEventSchemas.SoilFertilityThresholdCrossed, thresholdEnvelope.Schema);
        Assert.Equal(1, thresholdEnvelope.SchemaVersion);
        Assert.Equal(1U, thresholdEnvelope.Sequence);
        Assert.Equal(SoilTestSupport.World, thresholdEnvelope.World);
        Assert.Equal(7, thresholdEnvelope.SimulationTick);
        Assert.Equal(7, thresholdEnvelope.DomainTimestamp);
        Assert.Equal(plot, thresholdEnvelope.Source);
        Assert.Equal(SoilTestSupport.Causality(9), thresholdEnvelope.Causality);
        Assert.Null(thresholdEnvelope.ParentEvent);
        Assert.Equal(0, thresholdEnvelope.CausalDepth);
        SoilFertilityThresholdCrossed crossed = SoilTestSupport.DecodeThreshold(thresholdEnvelope);
        Assert.Equal(plot, crossed.Plot);
        Assert.Equal("mid", crossed.ThresholdId);
        Assert.Equal(SoilTestSupport.Fixed(0), crossed.Previous);
        Assert.Equal(SoilTestSupport.Fixed(6), crossed.Current);
        Assert.Equal(2, crossed.NewVersion);
        SoilFertilityChanged changed = SoilTestSupport.DecodeChanged(changedEnvelope);
        Assert.Equal(crossed.Previous, changed.Previous);
        Assert.Equal(crossed.Current, changed.Current);
        Assert.Equal(crossed.NewVersion, changed.NewVersion);
        Assert.NotEqual(changedEnvelope.Id, thresholdEnvelope.Id);
    }

    [Fact]
    public void AddSoilAmendment_BelowThresholdToBelowThreshold_EmitsOnlyChanged()
    {
        SoilFertilityFieldDefinition definition = SoilTestSupport.Definition(
            thresholds: [SoilTestSupport.Threshold("mid", 5)]);
        SoilFertilityCommandHandler handler = SoilTestSupport.Handler(definition, out _, out PlotRegistry plots);
        ObjectRef plot = SoilTestSupport.PlotRef(1);
        SoilTestSupport.RegisterPlot(plots, plot);

        CommandResult first = SoilTestSupport.Execute(
            handler,
            SoilTestSupport.Amendment(plot, 2, expectedVersion: 1, ordinal: 1));
        CommandResult second = SoilTestSupport.Execute(
            handler,
            SoilTestSupport.Amendment(plot, 2, expectedVersion: 2, ordinal: 2));

        Assert.True(first.Accepted, first.Reason);
        Assert.True(second.Accepted, second.Reason);
        Assert.Single(first.Events);
        Assert.Single(second.Events);
        Assert.Equal("gsr.agriculture.soil-fertility-changed", Assert.Single(second.Events).Type.Value);
    }

    [Fact]
    public void AddSoilAmendment_AlreadyAboveThreshold_StaysAbove_EmitsOnlyChanged()
    {
        SoilFertilityFieldDefinition definition = SoilTestSupport.Definition(
            thresholds: [SoilTestSupport.Threshold("mid", 5)]);
        SoilFertilityCommandHandler handler = SoilTestSupport.Handler(definition, out _, out PlotRegistry plots);
        ObjectRef plot = SoilTestSupport.PlotRef(1);
        SoilTestSupport.RegisterPlot(plots, plot);
        CommandResult first = SoilTestSupport.Execute(
            handler,
            SoilTestSupport.Amendment(plot, 10, expectedVersion: 1, ordinal: 1));
        Assert.Equal(2, first.Events.Count);

        CommandResult second = SoilTestSupport.Execute(
            handler,
            SoilTestSupport.Amendment(plot, 2, expectedVersion: 2, ordinal: 2));

        SoilTestSupport.AssertAccepted(second);
        EventEnvelope only = Assert.Single(second.Events);
        Assert.Equal("gsr.agriculture.soil-fertility-changed", only.Type.Value);
        SoilFertilityChanged changed = SoilTestSupport.DecodeChanged(only);
        Assert.Equal(SoilTestSupport.Fixed(10), changed.Previous);
        Assert.Equal(SoilTestSupport.Fixed(12), changed.Current);
    }

    [Fact]
    public void AddSoilAmendment_ReachesThresholdExactly_EmitsThreshold()
    {
        SoilFertilityFieldDefinition definition = SoilTestSupport.Definition(
            thresholds: [SoilTestSupport.Threshold("mid", 5)]);
        SoilFertilityCommandHandler handler = SoilTestSupport.Handler(definition, out _, out PlotRegistry plots);
        ObjectRef plot = SoilTestSupport.PlotRef(1);
        SoilTestSupport.RegisterPlot(plots, plot);

        CommandResult result = SoilTestSupport.Execute(
            handler,
            SoilTestSupport.Amendment(plot, 5, expectedVersion: 1, ordinal: 1));

        SoilTestSupport.AssertAccepted(result);
        Assert.Equal(2, result.Events.Count);
        Assert.Equal("mid", SoilTestSupport.DecodeThreshold(result.Events[1]).ThresholdId);
    }

    [Fact]
    public void AddSoilAmendment_PreviousValueEqualsThreshold_ThenIncreases_DoesNotEmitThreshold()
    {
        SoilFertilityFieldDefinition definition = SoilTestSupport.Definition(
            thresholds: [SoilTestSupport.Threshold("mid", 5)]);
        SoilFertilityCommandHandler handler = SoilTestSupport.Handler(definition, out _, out PlotRegistry plots);
        ObjectRef plot = SoilTestSupport.PlotRef(1);
        SoilTestSupport.RegisterPlot(plots, plot);
        CommandResult first = SoilTestSupport.Execute(
            handler,
            SoilTestSupport.Amendment(plot, 5, expectedVersion: 1, ordinal: 1));
        Assert.Equal(2, first.Events.Count);

        CommandResult second = SoilTestSupport.Execute(
            handler,
            SoilTestSupport.Amendment(plot, 1, expectedVersion: 2, ordinal: 2));

        SoilTestSupport.AssertAccepted(second);
        Assert.Equal("gsr.agriculture.soil-fertility-changed", Assert.Single(second.Events).Type.Value);
    }

    [Fact]
    public void AddSoilAmendment_DownwardCrossing_EmitsOnlyChangedEvent()
    {
        SoilFertilityFieldDefinition definition = SoilTestSupport.Definition(
            thresholds: [SoilTestSupport.Threshold("mid", 5)]);
        SoilFertilityCommandHandler handler = SoilTestSupport.Handler(definition, out _, out PlotRegistry plots);
        ObjectRef plot = SoilTestSupport.PlotRef(1);
        SoilTestSupport.RegisterPlot(plots, plot);
        CommandResult up = SoilTestSupport.Execute(
            handler,
            SoilTestSupport.Amendment(plot, 10, expectedVersion: 1, ordinal: 1));
        Assert.True(up.Accepted, up.Reason);

        CommandResult down = SoilTestSupport.Execute(
            handler,
            SoilTestSupport.Amendment(plot, -7, expectedVersion: 2, ordinal: 2));

        SoilTestSupport.AssertAccepted(down);
        EventEnvelope envelope = Assert.Single(down.Events);
        Assert.Equal("gsr.agriculture.soil-fertility-changed", envelope.Type.Value);
        SoilFertilityChanged changed = SoilTestSupport.DecodeChanged(envelope);
        Assert.Equal(SoilTestSupport.Fixed(10), changed.Previous);
        Assert.Equal(SoilTestSupport.Fixed(3), changed.Current);
        Assert.Equal(3, changed.NewVersion);
    }

    [Fact]
    public void AddSoilAmendment_CrossesMultipleThresholds_EmitsEachOnceInCanonicalOrder()
    {
        SoilFertilityFieldDefinition definition = SoilTestSupport.Definition(
            thresholds:
            [
                SoilTestSupport.Threshold("high", 9),
                SoilTestSupport.Threshold("low", 3),
                SoilTestSupport.Threshold("mid", 6),
            ]);
        SoilFertilityCommandHandler handler = SoilTestSupport.Handler(definition, out _, out PlotRegistry plots);
        ObjectRef plot = SoilTestSupport.PlotRef(1);
        SoilTestSupport.RegisterPlot(plots, plot);

        CommandResult result = SoilTestSupport.Execute(
            handler,
            SoilTestSupport.Amendment(plot, 10, expectedVersion: 1, ordinal: 1));

        SoilTestSupport.AssertAccepted(result);
        Assert.Equal(4, result.Events.Count);
        Assert.Equal("gsr.agriculture.soil-fertility-changed", result.Events[0].Type.Value);
        Assert.Equal("low", SoilTestSupport.DecodeThreshold(result.Events[1]).ThresholdId);
        Assert.Equal("mid", SoilTestSupport.DecodeThreshold(result.Events[2]).ThresholdId);
        Assert.Equal("high", SoilTestSupport.DecodeThreshold(result.Events[3]).ThresholdId);
        Assert.Equal([0U, 1U, 2U, 3U], result.Events.Select(envelope => envelope.Sequence).ToArray());
        foreach (EventEnvelope envelope in result.Events.Skip(1))
        {
            SoilFertilityThresholdCrossed crossed = SoilTestSupport.DecodeThreshold(envelope);
            Assert.Equal(SoilTestSupport.Fixed(0), crossed.Previous);
            Assert.Equal(SoilTestSupport.Fixed(10), crossed.Current);
            Assert.Equal(2, crossed.NewVersion);
        }
    }

    [Fact]
    public void AddSoilAmendment_EqualThresholdValues_EmitsInThresholdIdOrdinalOrder()
    {
        SoilFertilityFieldDefinition definition = SoilTestSupport.Definition(
            thresholds:
            [
                SoilTestSupport.Threshold("z.threshold", 5),
                SoilTestSupport.Threshold("a.threshold", 5),
            ]);
        SoilFertilityCommandHandler handler = SoilTestSupport.Handler(definition, out _, out PlotRegistry plots);
        ObjectRef plot = SoilTestSupport.PlotRef(1);
        SoilTestSupport.RegisterPlot(plots, plot);

        CommandResult result = SoilTestSupport.Execute(
            handler,
            SoilTestSupport.Amendment(plot, 6, expectedVersion: 1, ordinal: 1));

        SoilTestSupport.AssertAccepted(result);
        Assert.Equal(3, result.Events.Count);
        Assert.Equal("a.threshold", SoilTestSupport.DecodeThreshold(result.Events[1]).ThresholdId);
        Assert.Equal("z.threshold", SoilTestSupport.DecodeThreshold(result.Events[2]).ThresholdId);
    }

    [Fact]
    public void AddSoilAmendment_ZeroThresholdFromZeroToPositive_DoesNotEmitThreshold()
    {
        SoilFertilityFieldDefinition definition = SoilTestSupport.Definition(
            thresholds: [SoilTestSupport.Threshold("zero", 0)]);
        SoilFertilityCommandHandler handler = SoilTestSupport.Handler(definition, out _, out PlotRegistry plots);
        ObjectRef plot = SoilTestSupport.PlotRef(1);
        SoilTestSupport.RegisterPlot(plots, plot);

        CommandResult result = SoilTestSupport.Execute(
            handler,
            SoilTestSupport.Amendment(plot, 1, expectedVersion: 1, ordinal: 1));

        SoilTestSupport.AssertAccepted(result);
        Assert.Equal("gsr.agriculture.soil-fertility-changed", Assert.Single(result.Events).Type.Value);
    }

    [Fact]
    public void AddSoilAmendment_ZeroThresholdFromNegativeToZero_EmitsThreshold()
    {
        SoilFertilityFieldDefinition definition = SoilTestSupport.Definition(
            minimum: -10,
            maximum: 10,
            thresholds: [SoilTestSupport.Threshold("zero", 0)]);
        SoilFertilityCommandHandler handler = SoilTestSupport.Handler(definition, out _, out PlotRegistry plots);
        ObjectRef plot = SoilTestSupport.PlotRef(1);
        SoilTestSupport.RegisterPlot(plots, plot);
        CommandResult down = SoilTestSupport.Execute(
            handler,
            SoilTestSupport.Amendment(plot, -5, expectedVersion: 1, ordinal: 1));
        Assert.True(down.Accepted, down.Reason);

        CommandResult up = SoilTestSupport.Execute(
            handler,
            SoilTestSupport.Amendment(plot, 5, expectedVersion: 2, ordinal: 2));

        SoilTestSupport.AssertAccepted(up);
        Assert.Equal(2, up.Events.Count);
        SoilFertilityThresholdCrossed crossed = SoilTestSupport.DecodeThreshold(up.Events[1]);
        Assert.Equal("zero", crossed.ThresholdId);
        Assert.Equal(SoilTestSupport.Fixed(-5), crossed.Previous);
        Assert.Equal(Fixed64.Zero, crossed.Current);
    }

    [Fact]
    public void AddSoilAmendment_ThresholdAtMaximum_ReachingMaximumEmitsThreshold()
    {
        SoilFertilityFieldDefinition definition = SoilTestSupport.Definition(
            minimum: 0,
            maximum: 10,
            thresholds: [SoilTestSupport.Threshold("cap", 10)]);
        SoilFertilityCommandHandler handler = SoilTestSupport.Handler(definition, out _, out PlotRegistry plots);
        ObjectRef plot = SoilTestSupport.PlotRef(1);
        SoilTestSupport.RegisterPlot(plots, plot);

        CommandResult result = SoilTestSupport.Execute(
            handler,
            SoilTestSupport.Amendment(plot, 10, expectedVersion: 1, ordinal: 1));

        SoilTestSupport.AssertAccepted(result);
        Assert.Equal(2, result.Events.Count);
        Assert.Equal("cap", SoilTestSupport.DecodeThreshold(result.Events[1]).ThresholdId);
        Assert.Equal(SoilTestSupport.Fixed(10), SoilTestSupport.DecodeChanged(result.Events[0]).Current);
    }

    [Fact]
    public void AddSoilAmendment_FailedRangeValidation_EmitsNoEvents()
    {
        SoilFertilityFieldDefinition definition = SoilTestSupport.Definition(
            minimum: 0,
            maximum: 10,
            thresholds: [SoilTestSupport.Threshold("mid", 5)]);
        SoilFertilityCommandHandler handler = SoilTestSupport.Handler(definition, out _, out PlotRegistry plots);
        ObjectRef plot = SoilTestSupport.PlotRef(1);
        SoilTestSupport.RegisterPlot(plots, plot);

        CommandResult result = SoilTestSupport.Execute(
            handler,
            SoilTestSupport.Amendment(plot, 20, expectedVersion: 1, ordinal: 1));

        SoilTestSupport.AssertRejected(result, ErrorCode.DomainRejected, AgricultureErrorReasons.ValueOutOfRange);
        Assert.Empty(result.Events);
    }

    [Fact]
    public void SoilFertilityEventPayloadCodec_ChangedPayload_MatchesGoldenLittleEndianLayout()
    {
        WorldId world = new(0x0102030405060708, 0x1112131415161718);
        ObjectRef plot = ObjectRef.Create(
            world,
            ObjectKindId.Create(AgricultureObjectKinds.Plot).Value,
            new StableId(0x2122232425262728, 0x3132333435363738)).Value;
        SoilFertilityChanged gameEvent = new(
            plot,
            Fixed64.FromRaw(0x0000000100000000),
            Fixed64.FromRaw(0x0000000300000000),
            7);

        byte[] encoded = SoilFertilityEventPayloadCodec.Encode(gameEvent).Value;

        Assert.Equal(
            "08070605040302011817161514131211140000006773722e6167726963756c747572652e706c6f74" +
            "28272625242322213837363534333231000000000100000000000000030000000700000000000000",
            Convert.ToHexString(encoded).ToLowerInvariant());
    }

    [Fact]
    public void SoilFertilityEventPayloadCodec_ThresholdPayload_MatchesGoldenLittleEndianLayout()
    {
        WorldId world = new(0x0102030405060708, 0x1112131415161718);
        ObjectRef plot = ObjectRef.Create(
            world,
            ObjectKindId.Create(AgricultureObjectKinds.Plot).Value,
            new StableId(0x2122232425262728, 0x3132333435363738)).Value;
        SoilFertilityThresholdCrossed gameEvent = new(
            plot,
            "mid",
            Fixed64.FromRaw(0x0000000100000000),
            Fixed64.FromRaw(0x0000000300000000),
            7);

        byte[] encoded = SoilFertilityEventPayloadCodec.Encode(gameEvent).Value;

        Assert.Equal(
            "08070605040302011817161514131211140000006773722e6167726963756c747572652e706c6f74" +
            "28272625242322213837363534333231030000006d69640000000001000000000000000300000007" +
            "00000000000000",
            Convert.ToHexString(encoded).ToLowerInvariant());
    }

    [Fact]
    public void SoilFertilityEventPayloadCodec_ChangedRoundTrip_PreservesAllFields()
    {
        ObjectRef plot = SoilTestSupport.PlotRef(1);
        SoilFertilityChanged original = new(
            plot,
            SoilTestSupport.Raw(123456789),
            SoilTestSupport.Raw(-987654321),
            17);

        Result<byte[]> encoded = SoilFertilityEventPayloadCodec.Encode(original);
        Assert.True(encoded.IsSuccess, encoded.Error.Message);
        Result<byte[]> encodedAgain = SoilFertilityEventPayloadCodec.Encode(original);
        Assert.Equal(encoded.Value, encodedAgain.Value);
        Result<SoilFertilityChanged> decoded = SoilFertilityEventPayloadCodec.DecodeChanged(encoded.Value);

        Assert.True(decoded.IsSuccess, decoded.Error.Message);
        Assert.Equal(original, decoded.Value);
    }

    [Fact]
    public void SoilFertilityEventPayloadCodec_ThresholdRoundTrip_PreservesAllFields()
    {
        ObjectRef plot = SoilTestSupport.PlotRef(2);
        SoilFertilityThresholdCrossed original = new(
            plot,
            "gsr.threshold.fertile",
            SoilTestSupport.Fixed(1),
            SoilTestSupport.Fixed(3),
            9);

        Result<byte[]> encoded = SoilFertilityEventPayloadCodec.Encode(original);
        Assert.True(encoded.IsSuccess, encoded.Error.Message);
        Result<SoilFertilityThresholdCrossed> decoded =
            SoilFertilityEventPayloadCodec.DecodeThresholdCrossed(encoded.Value);

        Assert.True(decoded.IsSuccess, decoded.Error.Message);
        Assert.Equal(original, decoded.Value);
    }

    [Fact]
    public void SoilFertilityEventPayloadCodec_DecodeChangedTruncated_ReturnsCorruptData()
    {
        SoilFertilityChanged original = new(
            SoilTestSupport.PlotRef(1),
            Fixed64.Zero,
            SoilTestSupport.Fixed(1),
            2);
        byte[] encoded = SoilFertilityEventPayloadCodec.Encode(original).Value;

        Result<SoilFertilityChanged> result =
            SoilFertilityEventPayloadCodec.DecodeChanged(encoded.AsMemory(0, encoded.Length - 1));

        SoilTestSupport.AssertFailure(result, ErrorCode.CorruptData, AgricultureErrorReasons.InvalidEventPayload);
    }

    [Fact]
    public void SoilFertilityEventPayloadCodec_DecodeChangedTrailingBytes_ReturnsCorruptData()
    {
        SoilFertilityChanged original = new(
            SoilTestSupport.PlotRef(1),
            Fixed64.Zero,
            SoilTestSupport.Fixed(1),
            2);
        byte[] encoded = SoilFertilityEventPayloadCodec.Encode(original).Value;
        byte[] withTrailing = [.. encoded, 0];

        Result<SoilFertilityChanged> result =
            SoilFertilityEventPayloadCodec.DecodeChanged(withTrailing);

        SoilTestSupport.AssertFailure(result, ErrorCode.CorruptData, AgricultureErrorReasons.InvalidEventPayload);
    }

    [Fact]
    public void SoilFertilityEventPayloadCodec_DecodeThresholdMalformed_ReturnsCorruptData()
    {
        byte[] empty = [];

        Result<SoilFertilityThresholdCrossed> result =
            SoilFertilityEventPayloadCodec.DecodeThresholdCrossed(empty);

        SoilTestSupport.AssertFailure(result, ErrorCode.CorruptData, AgricultureErrorReasons.InvalidEventPayload);
    }

    [Fact]
    public void SoilFertilityEventPayloadCodec_EncodeNull_ReturnsInvalidArgument()
    {
        Result<byte[]> changed = SoilFertilityEventPayloadCodec.Encode((SoilFertilityChanged?)null);
        Result<byte[]> crossed = SoilFertilityEventPayloadCodec.Encode((SoilFertilityThresholdCrossed?)null);

        SoilTestSupport.AssertFailure(changed, ErrorCode.InvalidArgument, AgricultureErrorReasons.InvalidEventPayload);
        SoilTestSupport.AssertFailure(crossed, ErrorCode.InvalidArgument, AgricultureErrorReasons.InvalidEventPayload);
    }

    [Fact]
    public void SoilFertilityEventPayloadReaders_ValidPayload_ReturnTypedEvent()
    {
        SoilFertilityChanged changed = new(
            SoilTestSupport.PlotRef(1),
            Fixed64.Zero,
            SoilTestSupport.Fixed(2),
            2);
        SoilFertilityThresholdCrossed crossed = new(
            SoilTestSupport.PlotRef(1),
            "mid",
            Fixed64.Zero,
            SoilTestSupport.Fixed(2),
            2);
        SoilFertilityChangedPayloadReader changedReader = new();
        SoilFertilityThresholdCrossedPayloadReader crossedReader = new();

        Result<SoilFertilityChanged> changedResult =
            changedReader.Read(SoilFertilityEventPayloadCodec.Encode(changed).Value);
        Result<SoilFertilityThresholdCrossed> crossedResult =
            crossedReader.Read(SoilFertilityEventPayloadCodec.Encode(crossed).Value);

        Assert.True(changedResult.IsSuccess);
        Assert.Equal(changed, changedResult.Value);
        Assert.True(crossedResult.IsSuccess);
        Assert.Equal(crossed, crossedResult.Value);
    }

    [Fact]
    public void AddSoilAmendment_SameSeriesOnTwoHandlers_ProducesIdenticalEvents()
    {
        SoilFertilityFieldDefinition definition = SoilTestSupport.Definition(
            thresholds: [SoilTestSupport.Threshold("mid", 5)]);
        SoilFertilityCommandHandler first = SoilTestSupport.Handler(definition, out _, out PlotRegistry firstPlots);
        SoilFertilityCommandHandler second = SoilTestSupport.Handler(definition, out _, out PlotRegistry secondPlots);
        ObjectRef plot = SoilTestSupport.PlotRef(1);
        SoilTestSupport.RegisterPlot(firstPlots, plot);
        SoilTestSupport.RegisterPlot(secondPlots, plot);
        AddSoilAmendmentCommand command = SoilTestSupport.Amendment(plot, 6, expectedVersion: 1, ordinal: 1);

        CommandResult firstResult = SoilTestSupport.Execute(first, command, SoilTestSupport.Context(tick: 4));
        CommandResult secondResult = SoilTestSupport.Execute(second, command, SoilTestSupport.Context(tick: 4));

        Assert.True(firstResult.Accepted, firstResult.Reason);
        Assert.True(secondResult.Accepted, secondResult.Reason);
        Assert.Equal(firstResult.Events.Count, secondResult.Events.Count);
        for (int index = 0; index < firstResult.Events.Count; index++)
        {
            EventEnvelope left = firstResult.Events[index];
            EventEnvelope right = secondResult.Events[index];
            Assert.Equal(left.Id, right.Id);
            Assert.Equal(left.Type, right.Type);
            Assert.Equal(left.Sequence, right.Sequence);
            Assert.Equal(left.Payload.ToArray(), right.Payload.ToArray());
        }
    }
}
