using Gsr.Abstractions.Commands;
using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Messages;
using Gsr.Abstractions.Numerics;
using Gsr.Abstractions.Results;
using Gsr.Abstractions.Serialization;
using Gsr.Domains.Agriculture.Contracts;
using Gsr.Domains.Agriculture.Runtime;
using Gsr.Events.Contracts;
using Gsr.Fields.Contracts;
using Gsr.Runtime.Commands;
using Xunit;

namespace Gsr.Agriculture.UnitTests.Soil;

public sealed class SoilFertilityAmendmentTests
{
    [Fact]
    public void AddSoilAmendment_ValidPositiveAmount_UpdatesFieldVersionAndChangedEvent()
    {
        SoilFertilityFieldDefinition definition = SoilTestSupport.Definition();
        SoilFertilityCommandHandler handler = SoilTestSupport.Handler(definition, out FieldStore store, out PlotRegistry plots);
        ObjectRef plot = SoilTestSupport.PlotRef(1);
        SoilTestSupport.RegisterPlot(plots, plot, x: 1, y: 2, z: 3);
        ObjectRef source = SoilTestSupport.OtherRef(1);
        CausalityId causality = SoilTestSupport.Causality(5);
        AddSoilAmendmentCommand command = SoilTestSupport.Amendment(
            plot,
            SoilTestSupport.Fixed(25),
            expectedVersion: 1,
            ordinal: 1,
            source: source,
            causality: causality);

        CommandResult result = SoilTestSupport.Execute(handler, command, SoilTestSupport.Context(tick: 42));

        SoilTestSupport.AssertAccepted(result);
        Assert.Equal(2, result.NewVersion);
        Assert.Equal(SoilTestSupport.Fixed(25), SoilTestSupport.ReadValue(store, definition.Field, 1, 2, 3));
        Assert.Equal(2, handler.ReadPlotVersion(plot).Value);
        Assert.Equal(SoilTestSupport.Fixed(25), handler.ReadSoilFertility(plot).Value);
        EventEnvelope envelope = Assert.Single(result.Events);
        Assert.Equal(new EventTypeId("gsr.agriculture.soil-fertility-changed"), envelope.Type);
        Assert.Equal(AgricultureEventSchemas.SoilFertilityChanged, envelope.Schema);
        Assert.Equal(1, envelope.SchemaVersion);
        Assert.Equal(SoilTestSupport.World, envelope.World);
        Assert.Equal(42, envelope.SimulationTick);
        Assert.Equal(AgricultureEventSchemas.SimulationTickTimeDomain, envelope.TimeDomain);
        Assert.Equal(42, envelope.DomainTimestamp);
        Assert.Equal(plot, envelope.Source);
        Assert.Equal(causality, envelope.Causality);
        Assert.Null(envelope.ParentEvent);
        Assert.Equal(0, envelope.CausalDepth);
        Assert.Equal(0U, envelope.Sequence);
        SoilFertilityChanged changed = SoilTestSupport.DecodeChanged(envelope);
        Assert.Equal(plot, changed.Plot);
        Assert.Equal(SoilTestSupport.Fixed(0), changed.Previous);
        Assert.Equal(SoilTestSupport.Fixed(25), changed.Current);
        Assert.Equal(2, changed.NewVersion);
        Assert.Equal(1, store.GetChunkVersion(new FieldChunkKey(SoilTestSupport.FieldId, 0, 0, 0)));
    }

    [Fact]
    public void AddSoilAmendment_NegativeAmount_DecrementsFertilityWithinRange()
    {
        SoilFertilityFieldDefinition definition = SoilTestSupport.Definition(minimum: -10, maximum: 10);
        SoilFertilityCommandHandler handler = SoilTestSupport.Handler(definition, out FieldStore store, out PlotRegistry plots);
        ObjectRef plot = SoilTestSupport.PlotRef(1);
        SoilTestSupport.RegisterPlot(plots, plot);
        CommandResult first = SoilTestSupport.Execute(
            handler,
            SoilTestSupport.Amendment(plot, 6, expectedVersion: 1, ordinal: 1));
        Assert.True(first.Accepted, first.Reason);

        CommandResult second = SoilTestSupport.Execute(
            handler,
            SoilTestSupport.Amendment(plot, -4, expectedVersion: 2, ordinal: 2));

        SoilTestSupport.AssertAccepted(second);
        Assert.Equal(3, second.NewVersion);
        Assert.Equal(SoilTestSupport.Fixed(2), SoilTestSupport.ReadValue(store, definition.Field, 0, 0, 0));
        Assert.Equal(3, handler.ReadPlotVersion(plot).Value);
        SoilFertilityChanged changed = SoilTestSupport.DecodeChanged(Assert.Single(second.Events));
        Assert.Equal(SoilTestSupport.Fixed(6), changed.Previous);
        Assert.Equal(SoilTestSupport.Fixed(2), changed.Current);
    }

    [Fact]
    public void AddSoilAmendment_FractionalRawAmount_PreservesExactFixed64Delta()
    {
        SoilFertilityFieldDefinition definition = SoilTestSupport.Definition(minimum: 0, maximum: 10);
        SoilFertilityCommandHandler handler = SoilTestSupport.Handler(definition, out FieldStore store, out PlotRegistry plots);
        ObjectRef plot = SoilTestSupport.PlotRef(1);
        SoilTestSupport.RegisterPlot(plots, plot);
        Fixed64 quarter = SoilTestSupport.Raw(1L << 30);

        CommandResult result = SoilTestSupport.Execute(
            handler,
            SoilTestSupport.Amendment(plot, quarter, expectedVersion: 1, ordinal: 1));

        SoilTestSupport.AssertAccepted(result);
        Assert.Equal(quarter, SoilTestSupport.ReadValue(store, definition.Field, 0, 0, 0));
        SoilFertilityChanged changed = SoilTestSupport.DecodeChanged(Assert.Single(result.Events));
        Assert.Equal(Fixed64.Zero, changed.Previous);
        Assert.Equal(quarter, changed.Current);
    }

    [Fact]
    public void AddSoilAmendment_ExistingStoredValue_AppliesDeltaOnTopOfFieldValue()
    {
        SoilFertilityFieldDefinition definition = SoilTestSupport.Definition(minimum: 0, maximum: 100);
        SoilFertilityCommandHandler handler = SoilTestSupport.Handler(definition, out FieldStore store, out PlotRegistry plots);
        ObjectRef plot = SoilTestSupport.PlotRef(1);
        SoilTestSupport.RegisterPlot(plots, plot);
        SoilTestSupport.WriteValue(store, definition.Field, 0, 0, 0, SoilTestSupport.Fixed(10));

        CommandResult result = SoilTestSupport.Execute(
            handler,
            SoilTestSupport.Amendment(plot, 5, expectedVersion: 1, ordinal: 1));

        SoilTestSupport.AssertAccepted(result);
        Assert.Equal(SoilTestSupport.Fixed(15), SoilTestSupport.ReadValue(store, definition.Field, 0, 0, 0));
        Assert.Equal(2, store.GetChunkVersion(new FieldChunkKey(SoilTestSupport.FieldId, 0, 0, 0)));
        SoilFertilityChanged changed = SoilTestSupport.DecodeChanged(Assert.Single(result.Events));
        Assert.Equal(SoilTestSupport.Fixed(10), changed.Previous);
        Assert.Equal(SoilTestSupport.Fixed(15), changed.Current);
    }

    [Fact]
    public void AddSoilAmendment_ZeroAmount_ReturnsDomainRejectedWithoutChanges()
    {
        SoilFertilityFieldDefinition definition = SoilTestSupport.Definition();
        SoilFertilityCommandHandler handler = SoilTestSupport.Handler(definition, out FieldStore store, out PlotRegistry plots);
        ObjectRef plot = SoilTestSupport.PlotRef(1);
        SoilTestSupport.RegisterPlot(plots, plot);

        CommandResult result = SoilTestSupport.Execute(
            handler,
            SoilTestSupport.Amendment(plot, Fixed64.Zero, expectedVersion: 1, ordinal: 1));

        SoilTestSupport.AssertRejected(result, ErrorCode.DomainRejected, AgricultureErrorReasons.ZeroAmendmentAmount);
        Assert.Equal(Fixed64.Zero, SoilTestSupport.ReadValue(store, definition.Field, 0, 0, 0));
        Assert.Equal(1, handler.ReadPlotVersion(plot).Value);
        Assert.Equal(0, store.GetChunkVersion(new FieldChunkKey(SoilTestSupport.FieldId, 0, 0, 0)));
    }

    [Fact]
    public void AddSoilAmendment_ToMinimumBoundary_SucceedsInclusive()
    {
        SoilFertilityFieldDefinition definition = SoilTestSupport.Definition(minimum: -5, maximum: 5);
        SoilFertilityCommandHandler handler = SoilTestSupport.Handler(definition, out FieldStore store, out PlotRegistry plots);
        ObjectRef plot = SoilTestSupport.PlotRef(1);
        SoilTestSupport.RegisterPlot(plots, plot);

        CommandResult result = SoilTestSupport.Execute(
            handler,
            SoilTestSupport.Amendment(plot, -5, expectedVersion: 1, ordinal: 1));

        SoilTestSupport.AssertAccepted(result);
        Assert.Equal(SoilTestSupport.Fixed(-5), SoilTestSupport.ReadValue(store, definition.Field, 0, 0, 0));
    }

    [Fact]
    public void AddSoilAmendment_ToMaximumBoundary_SucceedsInclusive()
    {
        SoilFertilityFieldDefinition definition = SoilTestSupport.Definition(minimum: -5, maximum: 5);
        SoilFertilityCommandHandler handler = SoilTestSupport.Handler(definition, out FieldStore store, out PlotRegistry plots);
        ObjectRef plot = SoilTestSupport.PlotRef(1);
        SoilTestSupport.RegisterPlot(plots, plot);

        CommandResult result = SoilTestSupport.Execute(
            handler,
            SoilTestSupport.Amendment(plot, 5, expectedVersion: 1, ordinal: 1));

        SoilTestSupport.AssertAccepted(result);
        Assert.Equal(SoilTestSupport.Fixed(5), SoilTestSupport.ReadValue(store, definition.Field, 0, 0, 0));
    }

    [Fact]
    public void AddSoilAmendment_ResultBelowMinimum_ReturnsDomainRejectedWithoutClamp()
    {
        SoilFertilityFieldDefinition definition = SoilTestSupport.Definition(minimum: 0, maximum: 10);
        SoilFertilityCommandHandler handler = SoilTestSupport.Handler(definition, out FieldStore store, out PlotRegistry plots);
        ObjectRef plot = SoilTestSupport.PlotRef(1);
        SoilTestSupport.RegisterPlot(plots, plot);

        CommandResult result = SoilTestSupport.Execute(
            handler,
            SoilTestSupport.Amendment(plot, -1, expectedVersion: 1, ordinal: 1));

        SoilTestSupport.AssertRejected(result, ErrorCode.DomainRejected, AgricultureErrorReasons.ValueOutOfRange);
        Assert.Equal(Fixed64.Zero, SoilTestSupport.ReadValue(store, definition.Field, 0, 0, 0));
        Assert.Equal(1, handler.ReadPlotVersion(plot).Value);
        Assert.Equal(0, store.GetChunkVersion(new FieldChunkKey(SoilTestSupport.FieldId, 0, 0, 0)));
    }

    [Fact]
    public void AddSoilAmendment_ResultAboveMaximum_ReturnsDomainRejectedWithoutClamp()
    {
        SoilFertilityFieldDefinition definition = SoilTestSupport.Definition(minimum: 0, maximum: 10);
        SoilFertilityCommandHandler handler = SoilTestSupport.Handler(definition, out FieldStore store, out PlotRegistry plots);
        ObjectRef plot = SoilTestSupport.PlotRef(1);
        SoilTestSupport.RegisterPlot(plots, plot);

        CommandResult result = SoilTestSupport.Execute(
            handler,
            SoilTestSupport.Amendment(plot, 11, expectedVersion: 1, ordinal: 1));

        SoilTestSupport.AssertRejected(result, ErrorCode.DomainRejected, AgricultureErrorReasons.ValueOutOfRange);
        Assert.Equal(Fixed64.Zero, SoilTestSupport.ReadValue(store, definition.Field, 0, 0, 0));
        Assert.Equal(1, handler.ReadPlotVersion(plot).Value);
        Assert.Empty(result.Events);
    }

    [Fact]
    public void AddSoilAmendment_PositiveRawOverflow_ReturnsDomainRejectedWithoutWrap()
    {
        SoilFertilityFieldDefinition definition = SoilTestSupport.RawDefinition(long.MinValue, long.MaxValue);
        SoilFertilityCommandHandler handler = SoilTestSupport.Handler(definition, out FieldStore store, out PlotRegistry plots);
        ObjectRef plot = SoilTestSupport.PlotRef(1);
        SoilTestSupport.RegisterPlot(plots, plot);
        SoilTestSupport.WriteValue(store, definition.Field, 0, 0, 0, SoilTestSupport.Raw(long.MaxValue));
        long chunkVersionBefore = store.GetChunkVersion(new FieldChunkKey(SoilTestSupport.FieldId, 0, 0, 0));

        CommandResult result = SoilTestSupport.Execute(
            handler,
            SoilTestSupport.Amendment(plot, SoilTestSupport.Raw(1), expectedVersion: 1, ordinal: 1));

        SoilTestSupport.AssertRejected(result, ErrorCode.DomainRejected, AgricultureErrorReasons.ValueOverflow);
        Assert.Equal(SoilTestSupport.Raw(long.MaxValue), SoilTestSupport.ReadValue(store, definition.Field, 0, 0, 0));
        Assert.Equal(chunkVersionBefore, store.GetChunkVersion(new FieldChunkKey(SoilTestSupport.FieldId, 0, 0, 0)));
        Assert.Equal(1, handler.ReadPlotVersion(plot).Value);
    }

    [Fact]
    public void AddSoilAmendment_NegativeRawOverflow_ReturnsDomainRejectedWithoutWrap()
    {
        SoilFertilityFieldDefinition definition = SoilTestSupport.RawDefinition(long.MinValue, long.MaxValue);
        SoilFertilityCommandHandler handler = SoilTestSupport.Handler(definition, out FieldStore store, out PlotRegistry plots);
        ObjectRef plot = SoilTestSupport.PlotRef(1);
        SoilTestSupport.RegisterPlot(plots, plot);
        SoilTestSupport.WriteValue(store, definition.Field, 0, 0, 0, SoilTestSupport.Raw(long.MinValue));

        CommandResult result = SoilTestSupport.Execute(
            handler,
            SoilTestSupport.Amendment(plot, SoilTestSupport.Raw(-1), expectedVersion: 1, ordinal: 1));

        SoilTestSupport.AssertRejected(result, ErrorCode.DomainRejected, AgricultureErrorReasons.ValueOverflow);
        Assert.Equal(SoilTestSupport.Raw(long.MinValue), SoilTestSupport.ReadValue(store, definition.Field, 0, 0, 0));
        Assert.Equal(1, handler.ReadPlotVersion(plot).Value);
    }

    [Fact]
    public void AddSoilAmendment_PlotUnitMismatch_ReturnsValidationFailedWithoutChanges()
    {
        SoilFertilityFieldDefinition definition = SoilTestSupport.Definition();
        SoilFertilityCommandHandler handler = SoilTestSupport.Handler(definition, out FieldStore store, out PlotRegistry plots);
        ObjectRef plot = SoilTestSupport.PlotRef(1);
        SoilTestSupport.RegisterPlot(plots, plot, unitId: "gsr.unit.other");

        CommandResult result = SoilTestSupport.Execute(
            handler,
            SoilTestSupport.Amendment(plot, 5, expectedVersion: 1, ordinal: 1));

        SoilTestSupport.AssertRejected(result, ErrorCode.ValidationFailed, AgricultureErrorReasons.UnitMismatch);
        Assert.Equal(Fixed64.Zero, SoilTestSupport.ReadValue(store, definition.Field, 0, 0, 0));
        Assert.Equal(1, handler.ReadPlotVersion(plot).Value);
        Assert.Equal(0, store.GetChunkVersion(new FieldChunkKey(SoilTestSupport.FieldId, 0, 0, 0)));
    }

    [Fact]
    public void AddSoilAmendment_PlotFieldMismatch_ReturnsValidationFailedWithoutChanges()
    {
        SoilFertilityFieldDefinition definition = SoilTestSupport.Definition();
        SoilFertilityCommandHandler handler = SoilTestSupport.Handler(definition, out _, out PlotRegistry plots);
        ObjectRef plot = SoilTestSupport.PlotRef(1);
        SoilTestSupport.RegisterPlot(plots, plot, fieldId: new FieldId("field.other"));

        CommandResult result = SoilTestSupport.Execute(
            handler,
            SoilTestSupport.Amendment(plot, 5, expectedVersion: 1, ordinal: 1));

        SoilTestSupport.AssertRejected(result, ErrorCode.ValidationFailed, AgricultureErrorReasons.FieldMismatch);
        Assert.Equal(1, handler.ReadPlotVersion(plot).Value);
    }

    [Fact]
    public void AddSoilAmendment_FieldNotRegistered_ReturnsNotFoundWithoutPlotChange()
    {
        SoilFertilityFieldDefinition definition = SoilTestSupport.Definition();
        FieldStore emptyStore = new();
        PlotRegistry plots = new();
        ObjectRef plot = SoilTestSupport.PlotRef(1);
        SoilTestSupport.RegisterPlot(plots, plot);
        SoilFertilityCommandHandler handler = new(emptyStore, plots, definition);

        CommandResult result = SoilTestSupport.Execute(
            handler,
            SoilTestSupport.Amendment(plot, 5, expectedVersion: 1, ordinal: 1));

        SoilTestSupport.AssertRejected(result, ErrorCode.NotFound, FieldErrorReasons.FieldNotRegistered);
        Assert.Equal(1, handler.ReadPlotVersion(plot).Value);
        Assert.Equal(0, emptyStore.GetChunkVersion(new FieldChunkKey(SoilTestSupport.FieldId, 0, 0, 0)));
    }

    [Fact]
    public void AddSoilAmendment_UnknownPlot_ReturnsNotFoundWithoutEvents()
    {
        SoilFertilityFieldDefinition definition = SoilTestSupport.Definition();
        SoilFertilityCommandHandler handler = SoilTestSupport.Handler(definition, out _, out _);

        CommandResult result = SoilTestSupport.Execute(
            handler,
            SoilTestSupport.Amendment(SoilTestSupport.PlotRef(77), 5, expectedVersion: 1, ordinal: 1));

        SoilTestSupport.AssertRejected(result, ErrorCode.NotFound, AgricultureErrorReasons.PlotNotFound);
    }

    [Fact]
    public void AddSoilAmendment_RetiredPlot_ReturnsDomainRejectedWithoutFieldOrVersionChange()
    {
        SoilFertilityFieldDefinition definition = SoilTestSupport.Definition();
        SoilFertilityCommandHandler handler = SoilTestSupport.Handler(definition, out FieldStore store, out PlotRegistry plots);
        ObjectRef plot = SoilTestSupport.PlotRef(1);
        SoilTestSupport.RegisterPlot(plots, plot);
        Result<PlotSnapshot> retired = plots.Retire(plot, expectedVersion: 1);
        Assert.True(retired.IsSuccess);

        CommandResult result = SoilTestSupport.Execute(
            handler,
            SoilTestSupport.Amendment(plot, 5, expectedVersion: 2, ordinal: 1));

        SoilTestSupport.AssertRejected(result, ErrorCode.DomainRejected, AgricultureErrorReasons.PlotRetired);
        Assert.Equal(Fixed64.Zero, SoilTestSupport.ReadValue(store, definition.Field, 0, 0, 0));
        Assert.Equal(2, handler.ReadPlotVersion(plot).Value);
        Assert.Equal(0, store.GetChunkVersion(new FieldChunkKey(SoilTestSupport.FieldId, 0, 0, 0)));
    }

    [Fact]
    public void AddSoilAmendment_PlotInOtherWorld_ReturnsWrongWorld()
    {
        SoilFertilityFieldDefinition definition = SoilTestSupport.Definition();
        SoilFertilityCommandHandler handler = SoilTestSupport.Handler(definition, out _, out PlotRegistry plots);
        ObjectRef plot = SoilTestSupport.PlotRef(1, SoilTestSupport.OtherWorld);
        SoilTestSupport.RegisterPlot(plots, plot);

        CommandResult result = SoilTestSupport.Execute(
            handler,
            SoilTestSupport.Amendment(plot, 5, expectedVersion: 1, ordinal: 1));

        SoilTestSupport.AssertRejected(result, ErrorCode.WrongWorld, AgricultureErrorReasons.PlotWorldMismatch);
        Assert.Equal(1, handler.ReadPlotVersion(plot).Value);
    }

    [Fact]
    public void AddSoilAmendment_SourceInOtherWorld_ReturnsWrongWorld()
    {
        SoilFertilityFieldDefinition definition = SoilTestSupport.Definition();
        SoilFertilityCommandHandler handler = SoilTestSupport.Handler(definition, out _, out PlotRegistry plots);
        ObjectRef plot = SoilTestSupport.PlotRef(1);
        SoilTestSupport.RegisterPlot(plots, plot);
        ObjectRef source = SoilTestSupport.OtherRef(1, SoilTestSupport.OtherWorld);

        CommandResult result = SoilTestSupport.Execute(
            handler,
            SoilTestSupport.Amendment(plot, 5, expectedVersion: 1, ordinal: 1, source: source));

        SoilTestSupport.AssertRejected(result, ErrorCode.WrongWorld, AgricultureErrorReasons.SourceWorldMismatch);
        Assert.Equal(1, handler.ReadPlotVersion(plot).Value);
    }

    [Fact]
    public void AddSoilAmendment_UnauthorizedContext_ReturnsPermissionDeniedWithoutChanges()
    {
        SoilFertilityFieldDefinition definition = SoilTestSupport.Definition();
        SoilFertilityCommandHandler handler = SoilTestSupport.Handler(definition, out _, out PlotRegistry plots);
        ObjectRef plot = SoilTestSupport.PlotRef(1);
        SoilTestSupport.RegisterPlot(plots, plot);

        CommandResult result = SoilTestSupport.Execute(
            handler,
            SoilTestSupport.Amendment(plot, 5, expectedVersion: 1, ordinal: 1),
            SoilTestSupport.Context(authorized: false));

        SoilTestSupport.AssertRejected(result, ErrorCode.PermissionDenied, AgricultureErrorReasons.PermissionDenied);
        Assert.Equal(1, handler.ReadPlotVersion(plot).Value);
    }

    [Fact]
    public void AddSoilAmendment_EmptyContextWorld_ReturnsValidationFailed()
    {
        SoilFertilityFieldDefinition definition = SoilTestSupport.Definition();
        SoilFertilityCommandHandler handler = SoilTestSupport.Handler(definition, out _, out PlotRegistry plots);
        ObjectRef plot = SoilTestSupport.PlotRef(1);
        SoilTestSupport.RegisterPlot(plots, plot);

        CommandResult result = SoilTestSupport.Execute(
            handler,
            SoilTestSupport.Amendment(plot, 5, expectedVersion: 1, ordinal: 1),
            SoilTestSupport.Context(world: new WorldId(0, 0)));

        SoilTestSupport.AssertRejected(result, ErrorCode.ValidationFailed, AgricultureErrorReasons.EmptyWorld);
    }

    [Fact]
    public void AddSoilAmendment_NegativeContextTick_ReturnsValidationFailed()
    {
        SoilFertilityFieldDefinition definition = SoilTestSupport.Definition();
        SoilFertilityCommandHandler handler = SoilTestSupport.Handler(definition, out _, out PlotRegistry plots);
        ObjectRef plot = SoilTestSupport.PlotRef(1);
        SoilTestSupport.RegisterPlot(plots, plot);

        CommandResult result = SoilTestSupport.Execute(
            handler,
            SoilTestSupport.Amendment(plot, 5, expectedVersion: 1, ordinal: 1),
            SoilTestSupport.Context(tick: -1));

        SoilTestSupport.AssertRejected(result, ErrorCode.ValidationFailed, AgricultureErrorReasons.InvalidTick);
    }

    [Fact]
    public void AddSoilAmendment_EmptyContextIssuer_ReturnsValidationFailed()
    {
        SoilFertilityFieldDefinition definition = SoilTestSupport.Definition();
        SoilFertilityCommandHandler handler = SoilTestSupport.Handler(definition, out _, out PlotRegistry plots);
        ObjectRef plot = SoilTestSupport.PlotRef(1);
        SoilTestSupport.RegisterPlot(plots, plot);

        CommandResult result = SoilTestSupport.Execute(
            handler,
            SoilTestSupport.Amendment(plot, 5, expectedVersion: 1, ordinal: 1),
            SoilTestSupport.Context(issuer: " "));

        SoilTestSupport.AssertRejected(result, ErrorCode.ValidationFailed, AgricultureErrorReasons.EmptyIssuer);
    }

    [Fact]
    public void AddSoilAmendment_InvalidSchema_ReturnsSchemaMismatch()
    {
        SoilFertilityFieldDefinition definition = SoilTestSupport.Definition();
        SoilFertilityCommandHandler handler = SoilTestSupport.Handler(definition, out _, out PlotRegistry plots);
        ObjectRef plot = SoilTestSupport.PlotRef(1);
        SoilTestSupport.RegisterPlot(plots, plot);
        AddSoilAmendmentCommand command = SoilTestSupport.Amendment(plot, 5, expectedVersion: 1, ordinal: 1) with
        {
            Schema = new SchemaId("gsr.agriculture.other-command"),
        };

        CommandResult result = SoilTestSupport.Execute(handler, command);

        SoilTestSupport.AssertRejected(result, ErrorCode.SchemaMismatch, AgricultureErrorReasons.CommandSchemaMismatch);
    }

    [Fact]
    public void AddSoilAmendment_WrongSchemaVersion_ReturnsSchemaMismatch()
    {
        SoilFertilityFieldDefinition definition = SoilTestSupport.Definition();
        SoilFertilityCommandHandler handler = SoilTestSupport.Handler(definition, out _, out PlotRegistry plots);
        ObjectRef plot = SoilTestSupport.PlotRef(1);
        SoilTestSupport.RegisterPlot(plots, plot);
        AddSoilAmendmentCommand command = SoilTestSupport.Amendment(plot, 5, expectedVersion: 1, ordinal: 1) with
        {
            SchemaVersion = 2,
        };

        CommandResult result = SoilTestSupport.Execute(handler, command);

        SoilTestSupport.AssertRejected(result, ErrorCode.SchemaMismatch, AgricultureErrorReasons.CommandSchemaMismatch);
    }

    [Fact]
    public void AddSoilAmendment_EmptyCommandId_ReturnsValidationFailed()
    {
        SoilFertilityFieldDefinition definition = SoilTestSupport.Definition();
        SoilFertilityCommandHandler handler = SoilTestSupport.Handler(definition, out _, out PlotRegistry plots);
        ObjectRef plot = SoilTestSupport.PlotRef(1);
        SoilTestSupport.RegisterPlot(plots, plot);
        AddSoilAmendmentCommand command = SoilTestSupport.Amendment(plot, 5, expectedVersion: 1, ordinal: 1) with
        {
            Id = default,
        };

        CommandResult result = SoilTestSupport.Execute(handler, command);

        SoilTestSupport.AssertRejected(result, ErrorCode.ValidationFailed, AgricultureErrorReasons.EmptyCommandId);
    }

    [Fact]
    public void AddSoilAmendment_EmptyIdempotencyKey_ReturnsValidationFailed()
    {
        SoilFertilityFieldDefinition definition = SoilTestSupport.Definition();
        SoilFertilityCommandHandler handler = SoilTestSupport.Handler(definition, out _, out PlotRegistry plots);
        ObjectRef plot = SoilTestSupport.PlotRef(1);
        SoilTestSupport.RegisterPlot(plots, plot);
        AddSoilAmendmentCommand command = SoilTestSupport.Amendment(plot, 5, expectedVersion: 1, ordinal: 1) with
        {
            IdempotencyKey = new IdempotencyKey(" "),
        };

        CommandResult result = SoilTestSupport.Execute(handler, command);

        SoilTestSupport.AssertRejected(result, ErrorCode.ValidationFailed, AgricultureErrorReasons.EmptyIdempotencyKey);
    }

    [Fact]
    public void AddSoilAmendment_EmptyCausality_ReturnsValidationFailed()
    {
        SoilFertilityFieldDefinition definition = SoilTestSupport.Definition();
        SoilFertilityCommandHandler handler = SoilTestSupport.Handler(definition, out _, out PlotRegistry plots);
        ObjectRef plot = SoilTestSupport.PlotRef(1);
        SoilTestSupport.RegisterPlot(plots, plot);
        AddSoilAmendmentCommand command = SoilTestSupport.Amendment(plot, 5, expectedVersion: 1, ordinal: 1) with
        {
            Causality = default,
        };

        CommandResult result = SoilTestSupport.Execute(handler, command);

        SoilTestSupport.AssertRejected(result, ErrorCode.ValidationFailed, AgricultureErrorReasons.EmptyCausality);
    }

    [Fact]
    public void AddSoilAmendment_ExpectedVersionConflict_ReturnsConcurrencyConflictWithoutOverwrite()
    {
        SoilFertilityFieldDefinition definition = SoilTestSupport.Definition();
        SoilFertilityCommandHandler handler = SoilTestSupport.Handler(definition, out FieldStore store, out PlotRegistry plots);
        ObjectRef plot = SoilTestSupport.PlotRef(1);
        SoilTestSupport.RegisterPlot(plots, plot);
        CommandResult first = SoilTestSupport.Execute(
            handler,
            SoilTestSupport.Amendment(plot, 5, expectedVersion: 1, ordinal: 1));
        Assert.True(first.Accepted, first.Reason);

        CommandResult conflict = SoilTestSupport.Execute(
            handler,
            SoilTestSupport.Amendment(plot, 7, expectedVersion: 1, ordinal: 2));

        SoilTestSupport.AssertRejected(
            conflict,
            ErrorCode.ConcurrencyConflict,
            AgricultureErrorReasons.ExpectedVersionMismatch);
        Assert.Equal(SoilTestSupport.Fixed(5), SoilTestSupport.ReadValue(store, definition.Field, 0, 0, 0));
        Assert.Equal(2, handler.ReadPlotVersion(plot).Value);
        Assert.Equal(1, store.GetChunkVersion(new FieldChunkKey(SoilTestSupport.FieldId, 0, 0, 0)));
    }

    [Fact]
    public void AddSoilAmendment_ExpectedVersionStaleToCurrent_ReturnsConflict()
    {
        SoilFertilityFieldDefinition definition = SoilTestSupport.Definition();
        SoilFertilityCommandHandler handler = SoilTestSupport.Handler(definition, out _, out PlotRegistry plots);
        ObjectRef plot = SoilTestSupport.PlotRef(1);
        SoilTestSupport.RegisterPlot(plots, plot);

        CommandResult result = SoilTestSupport.Execute(
            handler,
            SoilTestSupport.Amendment(plot, 5, expectedVersion: 0, ordinal: 1));

        SoilTestSupport.AssertRejected(
            result,
            ErrorCode.ConcurrencyConflict,
            AgricultureErrorReasons.ExpectedVersionMismatch);
    }

    [Fact]
    public void AddSoilAmendment_SparseField_UsesSparseChunkAndClearsZeroCell()
    {
        SoilFertilityFieldDefinition definition = SoilTestSupport.Definition(
            sparse: true,
            minimum: -10,
            maximum: 10);
        SoilFertilityCommandHandler handler = SoilTestSupport.Handler(definition, out FieldStore store, out PlotRegistry plots);
        ObjectRef plot = SoilTestSupport.PlotRef(1);
        SoilTestSupport.RegisterPlot(plots, plot);

        CommandResult add = SoilTestSupport.Execute(
            handler,
            SoilTestSupport.Amendment(plot, 5, expectedVersion: 1, ordinal: 1));
        CommandResult subtract = SoilTestSupport.Execute(
            handler,
            SoilTestSupport.Amendment(plot, -5, expectedVersion: 2, ordinal: 2));

        Assert.True(add.Accepted, add.Reason);
        Assert.True(subtract.Accepted, subtract.Reason);
        FieldStoreSnapshot snapshot = store.ExportSnapshot();
        FieldChunkSnapshot chunk = Assert.Single(snapshot.Chunks);
        Assert.True(chunk.IsSparse);
        Assert.Empty(chunk.Cells);
        Assert.Equal(2, chunk.Version);
        Assert.Equal(Fixed64.Zero, handler.ReadSoilFertility(plot).Value);
    }

    [Fact]
    public void ReadSoilFertility_UnknownPlot_ReturnsNotFound()
    {
        SoilFertilityFieldDefinition definition = SoilTestSupport.Definition();
        SoilFertilityCommandHandler handler = SoilTestSupport.Handler(definition, out _, out _);

        Result<Fixed64> result = handler.ReadSoilFertility(SoilTestSupport.PlotRef(99));

        SoilTestSupport.AssertFailure(result, ErrorCode.NotFound, AgricultureErrorReasons.PlotNotFound);
    }

    [Fact]
    public void ReadPlotVersion_UnknownPlot_ReturnsNotFound()
    {
        SoilFertilityFieldDefinition definition = SoilTestSupport.Definition();
        SoilFertilityCommandHandler handler = SoilTestSupport.Handler(definition, out _, out _);

        Result<long> result = handler.ReadPlotVersion(SoilTestSupport.PlotRef(99));

        SoilTestSupport.AssertFailure(result, ErrorCode.NotFound, AgricultureErrorReasons.PlotNotFound);
    }

    [Fact]
    public void AddSoilAmendment_ResultEvents_AreReadOnly()
    {
        SoilFertilityFieldDefinition definition = SoilTestSupport.Definition();
        SoilFertilityCommandHandler handler = SoilTestSupport.Handler(definition, out _, out PlotRegistry plots);
        ObjectRef plot = SoilTestSupport.PlotRef(1);
        SoilTestSupport.RegisterPlot(plots, plot);

        CommandResult result = SoilTestSupport.Execute(
            handler,
            SoilTestSupport.Amendment(plot, 5, expectedVersion: 1, ordinal: 1));

        SoilTestSupport.AssertAccepted(result);
        Assert.Throws<NotSupportedException>(() =>
            ((IList<EventEnvelope>)result.Events)[0] = result.Events[0]);
    }
}
