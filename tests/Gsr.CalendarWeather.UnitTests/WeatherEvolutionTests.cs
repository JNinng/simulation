using Gsr.Abstractions.Random;
using Gsr.Abstractions.Results;
using Gsr.Domains.CalendarWeather.Contracts;
using Gsr.Domains.CalendarWeather.Runtime;
using Xunit;

namespace Gsr.CalendarWeather.UnitTests;

public sealed class WeatherEvolutionTests
{
    private static readonly CalendarId CalendarA = new("cal.a");
    private static readonly WeatherZoneId ZoneA = new("zone.a");

    [Fact]
    public void AdvanceTo_OneInterval_AppliesExactDeterministicTransition()
    {
        WeatherTestRandomStream stream = new(CalendarWeatherTestSupport.WeatherStreamKey);
        WeatherEvolutionProcessor processor = CalendarWeatherTestSupport.CreateWeatherProcessor(stream);
        WeatherState initial = processor.CurrentState;

        Result<WeatherEvolutionResult> result = processor.AdvanceTo(10);

        Assert.True(result.IsSuccess, result.Error.Message);
        Assert.Equal(0, result.Value.FromGameTime);
        Assert.Equal(10, result.Value.ToGameTime);
        Assert.Equal(1, result.Value.StepsAdvanced);
        Assert.Equal(initial, result.Value.PreviousState);
        Assert.Equal(
            new WeatherState(
                CalendarA,
                ZoneA,
                10,
                CalendarWeatherTestSupport.Fixed(1),
                CalendarWeatherTestSupport.Raw(1L << 31),
                CalendarWeatherTestSupport.Raw(5L << 31),
                CalendarWeatherTestSupport.Raw(1L << 31),
                WeatherCondition.Rain,
                1),
            result.Value.State);
        Assert.Equal(result.Value.State, processor.CurrentState);
        Assert.Equal(5UL, stream.DrawCount);
        Assert.Equal(5UL, processor.ExportSnapshot().RngState.DrawCount);
    }

    [Fact]
    public void AdvanceTo_BeforeFullInterval_DoesNotTransitionOrDraw()
    {
        WeatherTestRandomStream stream = new(CalendarWeatherTestSupport.WeatherStreamKey);
        WeatherEvolutionProcessor processor = CalendarWeatherTestSupport.CreateWeatherProcessor(stream);
        WeatherState initial = processor.CurrentState;

        Result<WeatherEvolutionResult> result = processor.AdvanceTo(5);

        Assert.True(result.IsSuccess, result.Error.Message);
        Assert.Equal(0, result.Value.StepsAdvanced);
        Assert.Equal(initial, result.Value.State);
        Assert.Equal(initial, processor.CurrentState);
        Assert.Equal(0UL, stream.DrawCount);
        Assert.Equal(5, processor.ExportSnapshot().LastAdvancedGameTime);
    }

    [Fact]
    public void AdvanceTo_IntermediateCalls_MatchesSingleJump()
    {
        WeatherEvolutionProcessor stepwise =
            CalendarWeatherTestSupport.CreateWeatherProcessor();
        WeatherEvolutionProcessor jumped =
            CalendarWeatherTestSupport.CreateWeatherProcessor();
        Assert.True(stepwise.AdvanceTo(5).IsSuccess);
        Assert.True(stepwise.AdvanceTo(15).IsSuccess);
        Assert.True(stepwise.AdvanceTo(25).IsSuccess);

        Assert.True(jumped.AdvanceTo(25).IsSuccess);

        Assert.Equal(jumped.CurrentState, stepwise.CurrentState);
        Assert.Equal(20, stepwise.CurrentState.GameTime);
        Assert.Equal(2, stepwise.CurrentState.EvolutionStep);
        Assert.Equal(jumped.ExportSnapshot().RngState, stepwise.ExportSnapshot().RngState);
        Assert.Equal(10UL, stepwise.ExportSnapshot().RngState.DrawCount);
        Assert.Equal(25, stepwise.ExportSnapshot().LastAdvancedGameTime);
        Assert.Equal(25, jumped.ExportSnapshot().LastAdvancedGameTime);
    }

    [Fact]
    public void AdvanceTo_BackwardsTime_ReturnsValidationFailedAndLeavesState()
    {
        WeatherTestRandomStream stream = new(CalendarWeatherTestSupport.WeatherStreamKey);
        WeatherEvolutionProcessor processor = CalendarWeatherTestSupport.CreateWeatherProcessor(stream);
        Assert.True(processor.AdvanceTo(20).IsSuccess);
        WeatherSnapshot before = processor.ExportSnapshot();

        Result<WeatherEvolutionResult> result = processor.AdvanceTo(19);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
        Assert.Equal(before, processor.ExportSnapshot());
        Assert.Equal(10UL, stream.DrawCount);
    }

    [Fact]
    public void AdvanceTo_NegativeTime_ReturnsValidationFailed()
    {
        WeatherEvolutionProcessor processor =
            CalendarWeatherTestSupport.CreateWeatherProcessor();

        Result<WeatherEvolutionResult> result = processor.AdvanceTo(-1);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Fact]
    public void AdvanceTo_ExcessiveSteps_ReturnsBudgetExceededWithoutDrawing()
    {
        WeatherTestRandomStream stream = new(CalendarWeatherTestSupport.WeatherStreamKey);
        WeatherEvolutionProcessor processor = CalendarWeatherTestSupport.CreateWeatherProcessor(
            stream,
            interval: 1);
        WeatherSnapshot before = processor.ExportSnapshot();

        Result<WeatherEvolutionResult> result = processor.AdvanceTo(
            WeatherEvolutionProcessor.MaxEvolutionStepsPerAdvance + 1L);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.BudgetExceeded, result.Error.Code);
        Assert.Equal(0UL, stream.DrawCount);
        Assert.Equal(before, processor.ExportSnapshot());
    }

    [Fact]
    public void AdvanceTo_ManySteps_ClampsValuesToBounds()
    {
        WeatherEvolutionProcessor processor = CalendarWeatherTestSupport.CreateWeatherProcessor(
            interval: 1);

        Result<WeatherEvolutionResult> result = processor.AdvanceTo(100);

        Assert.True(result.IsSuccess, result.Error.Message);
        WeatherState state = processor.CurrentState;
        Assert.Equal(CalendarWeatherTestSupport.Fixed(50), state.Temperature);
        Assert.Equal(CalendarWeatherTestSupport.Fixed(1), state.Humidity);
        Assert.Equal(CalendarWeatherTestSupport.Fixed(50), state.WindSpeed);
        Assert.Equal(CalendarWeatherTestSupport.Fixed(5), state.Precipitation);
        Assert.Equal(WeatherCondition.Rain, state.Condition);
        Assert.Equal(100, state.GameTime);
        Assert.Equal(100, state.EvolutionStep);
        Assert.Equal(500UL, processor.ExportSnapshot().RngState.DrawCount);
    }

    [Fact]
    public void ExportRestore_AfterAdvance_ContinuesIdentical()
    {
        WeatherEvolutionProcessor original =
            CalendarWeatherTestSupport.CreateWeatherProcessor();
        Assert.True(original.AdvanceTo(20).IsSuccess);
        WeatherSnapshot snapshot = original.ExportSnapshot();
        Assert.Equal(CalendarWeatherSnapshotSchema.WeatherSchema, snapshot.Schema);
        Assert.Equal(CalendarWeatherSnapshotSchema.WeatherSchemaVersion, snapshot.SchemaVersion);
        WeatherTestRandomStream restoredStream =
            CalendarWeatherTestSupport.RestoredWeatherStream(snapshot);
        Result<WeatherEvolutionProcessor> restoredResult =
            WeatherEvolutionProcessor.RestoreSnapshot(snapshot, restoredStream);
        Assert.True(restoredResult.IsSuccess, restoredResult.Error.Message);
        WeatherEvolutionProcessor restored = restoredResult.Value;

        Result<WeatherEvolutionResult> originalResult = original.AdvanceTo(50);
        Result<WeatherEvolutionResult> restoredResultAdvance = restored.AdvanceTo(50);

        Assert.True(originalResult.IsSuccess, originalResult.Error.Message);
        Assert.True(restoredResultAdvance.IsSuccess, restoredResultAdvance.Error.Message);
        Assert.Equal(3, originalResult.Value.StepsAdvanced);
        Assert.Equal(originalResult.Value, restoredResultAdvance.Value);
        Assert.Equal(original.CurrentState, restored.CurrentState);
        Assert.Equal(original.ExportSnapshot(), restored.ExportSnapshot());
        Assert.Equal(25UL, restored.ExportSnapshot().RngState.DrawCount);
    }

    [Fact]
    public void ExportSnapshot_LaterEvolution_LeavesPreviousSnapshotUnchanged()
    {
        WeatherEvolutionProcessor processor =
            CalendarWeatherTestSupport.CreateWeatherProcessor();
        WeatherSnapshot snapshot = processor.ExportSnapshot();

        Assert.True(processor.AdvanceTo(20).IsSuccess);

        Assert.Equal(0, snapshot.State.EvolutionStep);
        Assert.Equal(0, snapshot.State.GameTime);
        Assert.Equal(0UL, snapshot.RngState.DrawCount);
        Assert.Equal(0, snapshot.LastAdvancedGameTime);
        Assert.Equal(2, processor.CurrentState.EvolutionStep);
    }

    [Fact]
    public void RestoreSnapshot_NullSnapshot_ReturnsInvalidArgument()
    {
        WeatherTestRandomStream stream = new(CalendarWeatherTestSupport.WeatherStreamKey);

        Result<WeatherEvolutionProcessor> result =
            WeatherEvolutionProcessor.RestoreSnapshot(null, stream);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.InvalidArgument, result.Error.Code);
    }

    [Fact]
    public void RestoreSnapshot_NullStream_ReturnsInvalidArgument()
    {
        WeatherEvolutionProcessor original =
            CalendarWeatherTestSupport.CreateWeatherProcessor();
        WeatherSnapshot snapshot = original.ExportSnapshot();

        Result<WeatherEvolutionProcessor> result =
            WeatherEvolutionProcessor.RestoreSnapshot(snapshot, null);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.InvalidArgument, result.Error.Code);
    }

    [Fact]
    public void RestoreSnapshot_UnknownSchema_ReturnsSchemaMismatch()
    {
        WeatherEvolutionProcessor original =
            CalendarWeatherTestSupport.CreateWeatherProcessor();
        WeatherSnapshot snapshot = original.ExportSnapshot();
        WeatherSnapshot unknownSchema = snapshot with { Schema = new("gsr.unknown") };
        WeatherSnapshot unknownVersion = snapshot with { SchemaVersion = 2 };

        Result<WeatherEvolutionProcessor> wrongSchema = WeatherEvolutionProcessor.RestoreSnapshot(
            unknownSchema,
            CalendarWeatherTestSupport.RestoredWeatherStream(snapshot));
        Result<WeatherEvolutionProcessor> wrongVersion = WeatherEvolutionProcessor.RestoreSnapshot(
            unknownVersion,
            CalendarWeatherTestSupport.RestoredWeatherStream(snapshot));

        Assert.False(wrongSchema.IsSuccess);
        Assert.Equal(ErrorCode.SchemaMismatch, wrongSchema.Error.Code);
        Assert.False(wrongVersion.IsSuccess);
        Assert.Equal(ErrorCode.SchemaMismatch, wrongVersion.Error.Code);
    }

    [Fact]
    public void RestoreSnapshot_MismatchedStreamState_ReturnsValidationFailed()
    {
        WeatherEvolutionProcessor original =
            CalendarWeatherTestSupport.CreateWeatherProcessor();
        Assert.True(original.AdvanceTo(10).IsSuccess);
        WeatherSnapshot snapshot = original.ExportSnapshot();
        WeatherTestRandomStream unadvancedStream =
            new(CalendarWeatherTestSupport.WeatherStreamKey);

        Result<WeatherEvolutionProcessor> result =
            WeatherEvolutionProcessor.RestoreSnapshot(snapshot, unadvancedStream);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
        Assert.Equal(0UL, unadvancedStream.DrawCount);
    }

    [Fact]
    public void RestoreSnapshot_MismatchedStreamKey_ReturnsValidationFailed()
    {
        WeatherEvolutionProcessor original =
            CalendarWeatherTestSupport.CreateWeatherProcessor();
        WeatherSnapshot snapshot = original.ExportSnapshot();
        WeatherTestRandomStream otherKeyStream = new(
            new RngStreamKey(
                CalendarWeatherTestSupport.TestWorld,
                CalendarWeatherTestSupport.TestOwner,
                "gsr.test.other-weather",
                1),
            snapshot.RngState);

        Result<WeatherEvolutionProcessor> result =
            WeatherEvolutionProcessor.RestoreSnapshot(snapshot, otherKeyStream);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Fact]
    public void RestoreSnapshot_InvalidWeatherState_ReturnsCorruptData()
    {
        WeatherEvolutionProcessor original =
            CalendarWeatherTestSupport.CreateWeatherProcessor();
        WeatherSnapshot snapshot = original.ExportSnapshot();
        WeatherSnapshot corrupt = snapshot with
        {
            State = snapshot.State with { Humidity = CalendarWeatherTestSupport.Fixed(2) },
        };

        Result<WeatherEvolutionProcessor> result = WeatherEvolutionProcessor.RestoreSnapshot(
            corrupt,
            CalendarWeatherTestSupport.RestoredWeatherStream(snapshot));

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.CorruptData, result.Error.Code);
    }

    [Fact]
    public void RestoreSnapshot_NullState_ReturnsCorruptData()
    {
        WeatherEvolutionProcessor original =
            CalendarWeatherTestSupport.CreateWeatherProcessor();
        WeatherSnapshot snapshot = original.ExportSnapshot();
        WeatherSnapshot corrupt = snapshot with { State = null! };

        Result<WeatherEvolutionProcessor> result = WeatherEvolutionProcessor.RestoreSnapshot(
            corrupt,
            CalendarWeatherTestSupport.RestoredWeatherStream(snapshot));

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.CorruptData, result.Error.Code);
    }

    [Fact]
    public void RebuildSnapshot_CorruptSnapshot_LeavesCurrentStateUnchanged()
    {
        WeatherEvolutionProcessor processor =
            CalendarWeatherTestSupport.CreateWeatherProcessor();
        Assert.True(processor.AdvanceTo(10).IsSuccess);
        WeatherSnapshot before = processor.ExportSnapshot();
        WeatherSnapshot corrupt = before with
        {
            State = before.State with { Temperature = CalendarWeatherTestSupport.Fixed(100) },
        };
        WeatherTestRandomStream stream = CalendarWeatherTestSupport.RestoredWeatherStream(before);

        Result<Unit> result = processor.RebuildSnapshot(corrupt, stream);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.CorruptData, result.Error.Code);
        Assert.Equal(before, processor.ExportSnapshot());
        Assert.Equal(before.State, processor.CurrentState);
        Assert.Equal(5UL, stream.DrawCount);
    }

    [Fact]
    public void Construct_InvalidInterval_ThrowsArgumentOutOfRangeException()
    {
        WeatherTestRandomStream stream = new(CalendarWeatherTestSupport.WeatherStreamKey);

        Assert.Throws<ArgumentOutOfRangeException>(() => new WeatherEvolutionProcessor(
            CalendarA,
            ZoneA,
            0,
            stream));
    }

    [Fact]
    public void Construct_MismatchedInitialStateCalendar_ThrowsArgumentException()
    {
        WeatherTestRandomStream stream = new(CalendarWeatherTestSupport.WeatherStreamKey);
        WeatherState state = new(
            new CalendarId("cal.other"),
            ZoneA,
            0,
            CalendarWeatherTestSupport.Fixed(0),
            CalendarWeatherTestSupport.Fixed(0),
            CalendarWeatherTestSupport.Fixed(0),
            CalendarWeatherTestSupport.Fixed(0),
            WeatherCondition.Clear,
            0);

        Assert.Throws<ArgumentException>(() => new WeatherEvolutionProcessor(
            CalendarA,
            ZoneA,
            10,
            stream,
            state));
    }
}
