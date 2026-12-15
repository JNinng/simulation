using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Results;
using Gsr.Domains.Agriculture.Contracts;
using Gsr.Domains.Agriculture.Runtime;
using Gsr.Fields.Contracts;
using Gsr.Spatial.Contracts;
using Xunit;

namespace Gsr.Agriculture.UnitTests.Soil;

public sealed class PlotAggregateTests
{
    [Fact]
    public void Register_ValidPlot_StartsAtVersionOneWithConfiguredFields()
    {
        PlotRegistry registry = new();
        ObjectRef plot = SoilTestSupport.PlotRef(1);
        ObjectRef owner = SoilTestSupport.OtherRef(1, kind: "gsr.test.owner");
        SpatialAnchor anchor = new(new SpatialFrameId("gsr.frame.world"), new SpatialCoordinate(10, 20, 0));

        PlotSnapshot snapshot = SoilTestSupport.RegisterPlot(
            registry,
            plot,
            x: -3,
            y: 5,
            z: 9,
            owner: owner,
            landState: PlotLandState.Leased,
            anchor: anchor);

        Assert.Equal(plot, snapshot.Plot);
        Assert.Equal(plot.Id, snapshot.PlotId);
        Assert.Equal(owner, snapshot.Owner);
        Assert.Equal(PlotLandState.Leased, snapshot.LandState);
        Assert.Equal(new PlotSoilCell(SoilTestSupport.FieldId, -3, 5, 9), snapshot.SoilCell);
        Assert.Equal(SoilFertilityFields.DefaultUnitId, snapshot.SoilUnitId);
        Assert.Equal(anchor, snapshot.Anchor);
        Assert.Equal(1, snapshot.Version);
    }

    [Fact]
    public void Register_DuplicatePlot_ReturnsDuplicateIdentityWithoutReplacingState()
    {
        PlotRegistry registry = new();
        ObjectRef plot = SoilTestSupport.PlotRef(1);
        SoilTestSupport.RegisterPlot(registry, plot, x: 2, y: 3, z: 4);

        Result<PlotSnapshot> duplicate = registry.Register(SoilTestSupport.PlotDefinition(plot, x: 99));

        SoilTestSupport.AssertFailure(duplicate, ErrorCode.DuplicateIdentity, AgricultureErrorReasons.PlotAlreadyRegistered);
        Result<PlotSnapshot> stored = registry.Get(plot);
        Assert.True(stored.IsSuccess);
        Assert.Equal(new PlotSoilCell(SoilTestSupport.FieldId, 2, 3, 4), stored.Value.SoilCell);
        Assert.Equal(1, stored.Value.Version);
    }

    [Fact]
    public void Register_RetiredInitialState_ReturnsDomainRejected()
    {
        PlotRegistry registry = new();
        PlotDefinition definition = SoilTestSupport.PlotDefinition(
            SoilTestSupport.PlotRef(1),
            landState: PlotLandState.Retired);

        Result<PlotSnapshot> result = registry.Register(definition);

        SoilTestSupport.AssertFailure(result, ErrorCode.DomainRejected, AgricultureErrorReasons.PlotCannotStartRetired);
    }

    [Fact]
    public void Register_OwnerInOtherWorld_ReturnsWrongWorld()
    {
        PlotRegistry registry = new();
        ObjectRef plot = SoilTestSupport.PlotRef(1);
        ObjectRef owner = SoilTestSupport.OtherRef(1, SoilTestSupport.OtherWorld, "gsr.test.owner");

        Result<PlotSnapshot> result = registry.Register(
            SoilTestSupport.PlotDefinition(plot, owner: owner));

        SoilTestSupport.AssertFailure(result, ErrorCode.WrongWorld, AgricultureErrorReasons.PlotOwnerWorldMismatch);
    }

    [Fact]
    public void Register_OwnerEqualsPlot_ReturnsDomainRejected()
    {
        PlotRegistry registry = new();
        ObjectRef plot = SoilTestSupport.PlotRef(1);

        Result<PlotSnapshot> result = registry.Register(
            SoilTestSupport.PlotDefinition(plot, owner: plot));

        SoilTestSupport.AssertFailure(result, ErrorCode.DomainRejected, AgricultureErrorReasons.PlotOwnerCannotBePlot);
    }

    [Fact]
    public void Register_NonPlotKind_ReturnsDomainRejected()
    {
        PlotRegistry registry = new();
        ObjectRef notAPlot = SoilTestSupport.OtherRef(1, kind: "gsr.test.not-plot");

        Result<PlotSnapshot> result = registry.Register(SoilTestSupport.PlotDefinition(notAPlot));

        SoilTestSupport.AssertFailure(result, ErrorCode.DomainRejected, AgricultureErrorReasons.InvalidPlotKind);
    }

    [Fact]
    public void Register_InvalidSoilUnitId_ReturnsValidationFailed()
    {
        PlotRegistry registry = new();

        Result<PlotSnapshot> result = registry.Register(
            SoilTestSupport.PlotDefinition(SoilTestSupport.PlotRef(1), unitId: " "));

        SoilTestSupport.AssertFailure(result, ErrorCode.ValidationFailed, AgricultureErrorReasons.InvalidSoilUnitId);
    }

    [Fact]
    public void Register_InvalidSpatialAnchorFrame_ReturnsValidationFailed()
    {
        PlotRegistry registry = new();
        SpatialAnchor invalidAnchor = new(new SpatialFrameId("invalid frame"), new SpatialCoordinate(0, 0, 0));

        Result<PlotSnapshot> result = registry.Register(
            SoilTestSupport.PlotDefinition(SoilTestSupport.PlotRef(1), anchor: invalidAnchor));

        SoilTestSupport.AssertFailure(result, ErrorCode.ValidationFailed, AgricultureErrorReasons.InvalidSpatialAnchor);
    }

    [Fact]
    public void Register_InvalidSoilFieldId_ReturnsValidationFailed()
    {
        PlotRegistry registry = new();

        Result<PlotSnapshot> result = registry.Register(
            SoilTestSupport.PlotDefinition(SoilTestSupport.PlotRef(1), fieldId: new FieldId("bad field")));

        SoilTestSupport.AssertFailure(result, ErrorCode.ValidationFailed, AgricultureErrorReasons.InvalidFieldId);
    }

    [Fact]
    public void Enumerate_RegisteredOutOfOrder_ReturnsSortedByStableId()
    {
        PlotRegistry registry = new();
        ObjectRef plot3 = SoilTestSupport.PlotRef(3);
        ObjectRef plot1 = SoilTestSupport.PlotRef(1);
        ObjectRef plot2 = SoilTestSupport.PlotRef(2);
        SoilTestSupport.RegisterPlot(registry, plot3);
        SoilTestSupport.RegisterPlot(registry, plot1);
        SoilTestSupport.RegisterPlot(registry, plot2);

        IReadOnlyList<PlotSnapshot> snapshots = registry.Enumerate();

        Assert.Equal([plot1, plot2, plot3], snapshots.Select(snapshot => snapshot.Plot).ToArray());
        Assert.Throws<NotSupportedException>(() =>
            ((IList<PlotSnapshot>)snapshots)[0] = snapshots[0]);
    }

    [Fact]
    public void Get_ReturnedSnapshot_IsNotMutatedByLaterRetire()
    {
        PlotRegistry registry = new();
        ObjectRef plot = SoilTestSupport.PlotRef(1);
        PlotSnapshot before = SoilTestSupport.RegisterPlot(registry, plot);

        Result<PlotSnapshot> retired = registry.Retire(plot, expectedVersion: 1);

        Assert.True(retired.IsSuccess);
        Assert.Equal(1, before.Version);
        Assert.Equal(PlotLandState.Owned, before.LandState);
        Result<PlotSnapshot> current = registry.Get(plot);
        Assert.True(current.IsSuccess);
        Assert.Equal(2, current.Value.Version);
        Assert.Equal(PlotLandState.Retired, current.Value.LandState);
    }

    [Fact]
    public void Retire_ValidVersion_IncrementsVersionAndTransitionsToRetired()
    {
        PlotRegistry registry = new();
        ObjectRef plot = SoilTestSupport.PlotRef(1);
        SoilTestSupport.RegisterPlot(registry, plot);

        Result<PlotSnapshot> result = registry.Retire(plot, expectedVersion: 1);

        Assert.True(result.IsSuccess, result.Error.Message);
        Assert.Equal(PlotLandState.Retired, result.Value.LandState);
        Assert.Equal(2, result.Value.Version);
    }

    [Fact]
    public void Retire_StaleVersion_ReturnsConcurrencyConflictAndKeepsActiveState()
    {
        PlotRegistry registry = new();
        ObjectRef plot = SoilTestSupport.PlotRef(1);
        SoilTestSupport.RegisterPlot(registry, plot);

        Result<PlotSnapshot> result = registry.Retire(plot, expectedVersion: 0);

        SoilTestSupport.AssertFailure(result, ErrorCode.ConcurrencyConflict, AgricultureErrorReasons.ExpectedVersionMismatch);
        Result<PlotSnapshot> stored = registry.Get(plot);
        Assert.True(stored.IsSuccess);
        Assert.Equal(PlotLandState.Owned, stored.Value.LandState);
        Assert.Equal(1, stored.Value.Version);
    }

    [Fact]
    public void Retire_AlreadyRetired_ReturnsDomainRejected()
    {
        PlotRegistry registry = new();
        ObjectRef plot = SoilTestSupport.PlotRef(1);
        SoilTestSupport.RegisterPlot(registry, plot);
        Result<PlotSnapshot> first = registry.Retire(plot, expectedVersion: 1);
        Assert.True(first.IsSuccess);

        Result<PlotSnapshot> second = registry.Retire(plot, expectedVersion: 2);

        SoilTestSupport.AssertFailure(second, ErrorCode.DomainRejected, AgricultureErrorReasons.PlotAlreadyRetired);
    }

    [Fact]
    public void Retire_UnknownPlot_ReturnsNotFound()
    {
        PlotRegistry registry = new();

        Result<PlotSnapshot> result = registry.Retire(SoilTestSupport.PlotRef(9), expectedVersion: 1);

        SoilTestSupport.AssertFailure(result, ErrorCode.NotFound, AgricultureErrorReasons.PlotNotFound);
    }

    [Fact]
    public void Retire_NegativeExpectedVersion_ReturnsValidationFailed()
    {
        PlotRegistry registry = new();
        ObjectRef plot = SoilTestSupport.PlotRef(1);
        SoilTestSupport.RegisterPlot(registry, plot);

        Result<PlotSnapshot> result = registry.Retire(plot, expectedVersion: -1);

        SoilTestSupport.AssertFailure(result, ErrorCode.ValidationFailed, AgricultureErrorReasons.InvalidExpectedVersion);
    }

    [Fact]
    public void Get_InvalidPlotKind_ReturnsDomainRejected()
    {
        PlotRegistry registry = new();

        Result<PlotSnapshot> result = registry.Get(SoilTestSupport.OtherRef(1));

        SoilTestSupport.AssertFailure(result, ErrorCode.DomainRejected, AgricultureErrorReasons.InvalidPlotKind);
    }

    [Fact]
    public void Resolve_NegativeCoordinates_MapsToFloorChunkAndLocalCell()
    {
        FieldDefinition definition = new(
            SoilTestSupport.FieldId,
            SoilFertilityFields.DefaultUnitId,
            FieldNumericKind.Fixed64,
            1000,
            4,
            false,
            SoilTestSupport.Fixed(-100),
            SoilTestSupport.Fixed(100));

        Result<PlotCellAddress> negative = new PlotSoilCell(SoilTestSupport.FieldId, -1, -4, -5).Resolve(definition);
        Result<PlotCellAddress> positive = new PlotSoilCell(SoilTestSupport.FieldId, 4, 7, int.MaxValue).Resolve(definition);

        Assert.True(negative.IsSuccess);
        Assert.Equal(new FieldChunkKey(SoilTestSupport.FieldId, -1, -1, -2), negative.Value.Chunk);
        Assert.Equal(3, negative.Value.LocalX);
        Assert.Equal(0, negative.Value.LocalY);
        Assert.Equal(3, negative.Value.LocalZ);
        Assert.True(positive.IsSuccess);
        Assert.Equal(new FieldChunkKey(SoilTestSupport.FieldId, 1, 1, 536870911), positive.Value.Chunk);
        Assert.Equal(0, positive.Value.LocalX);
        Assert.Equal(3, positive.Value.LocalY);
        Assert.Equal(3, positive.Value.LocalZ);
    }

    [Fact]
    public void Resolve_MismatchedFieldDefinition_ReturnsValidationFailed()
    {
        FieldDefinition definition = new(
            new FieldId("field.other"),
            SoilFertilityFields.DefaultUnitId,
            FieldNumericKind.Fixed64,
            1000,
            4,
            false,
            SoilTestSupport.Fixed(0),
            SoilTestSupport.Fixed(1));

        Result<PlotCellAddress> result = new PlotSoilCell(SoilTestSupport.FieldId, 0, 0, 0).Resolve(definition);

        SoilTestSupport.AssertFailure(result, ErrorCode.ValidationFailed, AgricultureErrorReasons.FieldMismatch);
    }

    [Fact]
    public void ValidateConsistency_AfterRegisterAndRetire_ReturnsSuccess()
    {
        PlotRegistry registry = new();
        ObjectRef plot = SoilTestSupport.PlotRef(1);
        SoilTestSupport.RegisterPlot(registry, plot);
        Result<PlotSnapshot> retired = registry.Retire(plot, expectedVersion: 1);
        Assert.True(retired.IsSuccess);

        Result<Unit> result = registry.ValidateConsistency();

        Assert.True(result.IsSuccess, result.Error.Message);
    }

    [Fact]
    public async Task Register_ConcurrentSamePlot_AllowsExactlyOneSuccess()
    {
        PlotRegistry registry = new();
        ObjectRef plot = SoilTestSupport.PlotRef(1);
        int successes = 0;
        int duplicates = 0;
        using ManualResetEventSlim start = new(false);
        Task[] tasks = new Task[8];
        for (int index = 0; index < tasks.Length; index++)
        {
            tasks[index] = Task.Run(() =>
            {
                start.Wait();
                Result<PlotSnapshot> result = registry.Register(SoilTestSupport.PlotDefinition(plot));
                if (result.IsSuccess)
                {
                    Interlocked.Increment(ref successes);
                }
                else if (result.Error.Code == ErrorCode.DuplicateIdentity)
                {
                    Interlocked.Increment(ref duplicates);
                }
            });
        }

        start.Set();
        await Task.WhenAll(tasks);

        Assert.Equal(1, successes);
        Assert.Equal(7, duplicates);
    }
}
