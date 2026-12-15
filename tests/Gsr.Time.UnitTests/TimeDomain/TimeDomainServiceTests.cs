using Gsr.Abstractions.Messages;
using Gsr.Abstractions.Results;
using Gsr.Time.Contracts;
using Gsr.Time.Runtime;
using Xunit;

namespace Gsr.Time.UnitTests.TimeDomain;

public sealed class TimeDomainServiceTests
{
    private static readonly TimeDomainId GameDomain = new("gsr.time.game");
    private static readonly TimeDomainId CalendarDomain = new("gsr.time.calendar");

    [Fact]
    public void Construct_InitialTickAndDomain_PreservesCurrentTickAndState()
    {
        TimeDomainState state = State(
            elapsedUnits: 3,
            remainder: 1,
            numerator: 3,
            denominator: 2,
            lastAdvancedTick: 4);
        TimeDomainService service = new(new SimulationTick(4), new[] { state });

        Assert.Equal(new SimulationTick(4), service.CurrentTick);
        Result<TimeDomainState> result = service.GetDomain(GameDomain);
        Assert.True(result.IsSuccess);
        Assert.Equal(state, result.Value);
    }

    [Fact]
    public void Construct_DuplicateDomainIds_ThrowsArgumentException()
    {
        Assert.Throws<ArgumentException>(() =>
            new TimeDomainService(new SimulationTick(0), new[] { State(), State() }));
    }

    [Fact]
    public void Construct_DefaultDomainId_ThrowsArgumentException()
    {
        TimeDomainState state = new(
            default,
            0,
            0,
            new RationalRate(1, 1),
            false,
            TimeDomainPausePolicy.Freeze,
            0);

        Assert.Throws<ArgumentException>(() =>
            new TimeDomainService(new SimulationTick(0), new[] { state }));
    }

    [Fact]
    public void Construct_NullInitialDomains_ThrowsArgumentNullException()
    {
        Assert.Throws<ArgumentNullException>(() =>
            new TimeDomainService(new SimulationTick(0), null!));
    }

    [Fact]
    public void Construct_NullStateEntry_ThrowsArgumentException()
    {
        Assert.Throws<ArgumentException>(() =>
            new TimeDomainService(new SimulationTick(0), new TimeDomainState[] { null! }));
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(1)]
    public void Construct_RemainderOutsideRateDenominator_ThrowsArgumentOutOfRangeException(long remainder)
    {
        TimeDomainState state = State(remainder: remainder);

        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new TimeDomainService(new SimulationTick(0), new[] { state }));
    }

    [Fact]
    public void Construct_UndefinedPausePolicy_ThrowsArgumentException()
    {
        TimeDomainState state = State(pausePolicy: (TimeDomainPausePolicy)0);

        Assert.Throws<ArgumentException>(() =>
            new TimeDomainService(new SimulationTick(0), new[] { state }));
    }

    [Fact]
    public void Construct_InvalidRateViaWith_ThrowsArgumentOutOfRangeException()
    {
        RationalRate invalidRate = new RationalRate(1, 1) with { Denominator = 0 };
        TimeDomainState state = new(
            GameDomain,
            0,
            0,
            invalidRate,
            false,
            TimeDomainPausePolicy.Freeze,
            0);

        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new TimeDomainService(new SimulationTick(0), new[] { state }));
    }

    [Fact]
    public void Construct_NonReducedRateViaWith_ThrowsArgumentException()
    {
        RationalRate unreducedRate = new RationalRate(1, 1) with { Numerator = 2, Denominator = 4 };
        TimeDomainState state = new(
            GameDomain,
            0,
            0,
            unreducedRate,
            false,
            TimeDomainPausePolicy.Freeze,
            0);

        Assert.Throws<ArgumentException>(() =>
            new TimeDomainService(new SimulationTick(0), new[] { state }));
    }

    [Fact]
    public void GetDomain_UnknownDomain_ReturnsNotFound()
    {
        TimeDomainService service = CreateService();

        Result<TimeDomainState> result = service.GetDomain(new TimeDomainId("gsr.time.unknown"));

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.NotFound, result.Error.Code);
    }

    [Fact]
    public void GetDomain_DefaultDomainId_ReturnsInvalidArgument()
    {
        TimeDomainService service = CreateService();

        Result<TimeDomainState> result = service.GetDomain(default);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.InvalidArgument, result.Error.Code);
    }

    [Fact]
    public void GetDomain_WhitespaceDomainId_ReturnsInvalidArgument()
    {
        TimeDomainService service = CreateService();

        Result<TimeDomainState> result = service.GetDomain(new TimeDomainId("   "));

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.InvalidArgument, result.Error.Code);
    }

    [Fact]
    public void GetDomain_AfterLaterAdvance_ReturnsEarlierSnapshotValue()
    {
        TimeDomainService service = CreateService();
        Assert.True(service.AdvanceTo(new SimulationTick(5)).IsSuccess);
        TimeDomainState earlier = service.GetDomain(GameDomain).Value;

        Assert.True(service.AdvanceTo(new SimulationTick(6)).IsSuccess);
        TimeDomainState later = service.GetDomain(GameDomain).Value;

        Assert.Equal(5, earlier.ElapsedUnits);
        Assert.Equal(6, later.ElapsedUnits);
    }

    [Fact]
    public void AdvanceTo_SingleTickAtFractionalRate_AccumulatesWholeAndRemainder()
    {
        TimeDomainService service = CreateService(State(numerator: 3, denominator: 2));

        Assert.True(service.AdvanceTo(new SimulationTick(1)).IsSuccess);
        TimeDomainState first = service.GetDomain(GameDomain).Value;
        Assert.Equal(1, first.ElapsedUnits);
        Assert.Equal(1, first.Remainder);
        Assert.Equal(1, first.LastAdvancedTick);
        Assert.Equal(new SimulationTick(1), service.CurrentTick);

        Assert.True(service.AdvanceTo(new SimulationTick(2)).IsSuccess);
        TimeDomainState second = service.GetDomain(GameDomain).Value;
        Assert.Equal(3, second.ElapsedUnits);
        Assert.Equal(0, second.Remainder);
        Assert.Equal(2, second.LastAdvancedTick);
    }

    [Fact]
    public void AdvanceTo_SixtiethRateSixtyTicks_CarriesExactlyOneUnit()
    {
        TimeDomainService service = CreateService(State(numerator: 1, denominator: 60));

        for (long tick = 1; tick <= 60; tick++)
        {
            Assert.True(service.AdvanceTo(new SimulationTick(tick)).IsSuccess);
        }

        TimeDomainState state = service.GetDomain(GameDomain).Value;
        Assert.Equal(1, state.ElapsedUnits);
        Assert.Equal(0, state.Remainder);
    }

    [Fact]
    public void AdvanceTo_SameTick_ReturnsValidationFailedAndLeavesStateUnchanged()
    {
        TimeDomainService service = CreateService();
        Assert.True(service.AdvanceTo(new SimulationTick(5)).IsSuccess);
        TimeDomainState before = service.GetDomain(GameDomain).Value;

        Result<Unit> result = service.AdvanceTo(new SimulationTick(5));

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
        Assert.Equal(new SimulationTick(5), service.CurrentTick);
        Assert.Equal(before, service.GetDomain(GameDomain).Value);
    }

    [Fact]
    public void AdvanceTo_BackwardTick_ReturnsValidationFailedAndLeavesStateUnchanged()
    {
        TimeDomainService service = CreateService();
        Assert.True(service.AdvanceTo(new SimulationTick(5)).IsSuccess);
        TimeDomainState before = service.GetDomain(GameDomain).Value;

        Result<Unit> result = service.AdvanceTo(new SimulationTick(4));

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
        Assert.Equal(new SimulationTick(5), service.CurrentTick);
        Assert.Equal(before, service.GetDomain(GameDomain).Value);
    }

    [Fact]
    public void AdvanceTo_NoDomains_AdvancesCurrentTick()
    {
        TimeDomainService service = new();

        Result<Unit> result = service.AdvanceTo(new SimulationTick(3));

        Assert.True(result.IsSuccess);
        Assert.Equal(new SimulationTick(3), service.CurrentTick);
    }

    [Fact]
    public void AdvanceTo_MultipleTicksInOneCall_MatchesTickByTickAccumulation()
    {
        TimeDomainService direct = CreateService(State(numerator: 2, denominator: 3));
        TimeDomainService stepped = CreateService(State(numerator: 2, denominator: 3));
        Assert.True(direct.AdvanceTo(new SimulationTick(37)).IsSuccess);
        for (long tick = 1; tick <= 37; tick++)
        {
            Assert.True(stepped.AdvanceTo(new SimulationTick(tick)).IsSuccess);
        }

        Assert.Equal(direct.GetDomain(GameDomain).Value, stepped.GetDomain(GameDomain).Value);
        Assert.Equal(direct.CurrentTick, stepped.CurrentTick);
    }

    [Fact]
    public void AdvanceTo_PausedFreezeDomain_SkipsAccumulationAndLastAdvancedTick()
    {
        TimeDomainService service = CreateService(State(remainder: 0));
        Assert.True(service.AdvanceTo(new SimulationTick(5)).IsSuccess);
        Assert.True(service.SetPaused(GameDomain, true).IsSuccess);

        Assert.True(service.AdvanceTo(new SimulationTick(10)).IsSuccess);
        TimeDomainState paused = service.GetDomain(GameDomain).Value;
        Assert.Equal(5, paused.ElapsedUnits);
        Assert.Equal(0, paused.Remainder);
        Assert.Equal(5, paused.LastAdvancedTick);
        Assert.Equal(new SimulationTick(10), service.CurrentTick);

        Assert.True(service.SetPaused(GameDomain, false).IsSuccess);
        Assert.True(service.AdvanceTo(new SimulationTick(11)).IsSuccess);
        TimeDomainState resumed = service.GetDomain(GameDomain).Value;
        Assert.Equal(6, resumed.ElapsedUnits);
        Assert.Equal(11, resumed.LastAdvancedTick);
    }

    [Fact]
    public void AdvanceTo_PausedContinueDomain_ContinuesAccumulation()
    {
        TimeDomainState state = State(
            isPaused: true,
            pausePolicy: TimeDomainPausePolicy.Continue);
        TimeDomainService service = CreateService(state);

        Assert.True(service.AdvanceTo(new SimulationTick(10)).IsSuccess);

        TimeDomainState actual = service.GetDomain(GameDomain).Value;
        Assert.Equal(10, actual.ElapsedUnits);
        Assert.Equal(0, actual.Remainder);
        Assert.Equal(10, actual.LastAdvancedTick);
        Assert.True(actual.IsPaused);
    }

    [Fact]
    public void AdvanceTo_PausedFreezeDomain_PreservesFractionalRemainder()
    {
        TimeDomainService service = CreateService(State(numerator: 2, denominator: 3));
        Assert.True(service.AdvanceTo(new SimulationTick(1)).IsSuccess);
        Assert.True(service.SetPaused(GameDomain, true).IsSuccess);

        Assert.True(service.AdvanceTo(new SimulationTick(10)).IsSuccess);
        TimeDomainState paused = service.GetDomain(GameDomain).Value;
        Assert.Equal(0, paused.ElapsedUnits);
        Assert.Equal(2, paused.Remainder);
        Assert.Equal(1, paused.LastAdvancedTick);

        Assert.True(service.SetPaused(GameDomain, false).IsSuccess);
        Assert.True(service.AdvanceTo(new SimulationTick(11)).IsSuccess);
        TimeDomainState resumed = service.GetDomain(GameDomain).Value;
        Assert.Equal(1, resumed.ElapsedUnits);
        Assert.Equal(1, resumed.Remainder);
        Assert.Equal(11, resumed.LastAdvancedTick);
    }

    [Fact]
    public void AdvanceTo_TwoDomains_MaintainsIndependentElapsedStates()
    {
        TimeDomainService service = CreateService(
            State(domainId: "gsr.time.game", numerator: 1, denominator: 1),
            State(domainId: "gsr.time.calendar", numerator: 3, denominator: 2));

        Assert.True(service.AdvanceTo(new SimulationTick(4)).IsSuccess);
        TimeDomainState game = service.GetDomain(GameDomain).Value;
        TimeDomainState calendar = service.GetDomain(CalendarDomain).Value;
        Assert.Equal(4, game.ElapsedUnits);
        Assert.Equal(0, game.Remainder);
        Assert.Equal(6, calendar.ElapsedUnits);
        Assert.Equal(0, calendar.Remainder);

        Assert.True(service.AdvanceTo(new SimulationTick(5)).IsSuccess);
        game = service.GetDomain(GameDomain).Value;
        calendar = service.GetDomain(CalendarDomain).Value;
        Assert.Equal(5, game.ElapsedUnits);
        Assert.Equal(7, calendar.ElapsedUnits);
        Assert.Equal(1, calendar.Remainder);
        Assert.Equal(5, game.LastAdvancedTick);
        Assert.Equal(5, calendar.LastAdvancedTick);
    }

    [Fact]
    public void AdvanceTo_ZeroRate_LeavesElapsedAndRemainderUnchanged()
    {
        TimeDomainService service = CreateService(State(numerator: 0, denominator: 5));

        Assert.True(service.AdvanceTo(new SimulationTick(10)).IsSuccess);

        TimeDomainState state = service.GetDomain(GameDomain).Value;
        Assert.Equal(0, state.ElapsedUnits);
        Assert.Equal(0, state.Remainder);
        Assert.Equal(10, state.LastAdvancedTick);
        Assert.Equal(0, state.Rate.Numerator);
        Assert.Equal(1, state.Rate.Denominator);
    }

    [Fact]
    public void AdvanceTo_ElapsedOverflow_ReturnsBudgetExceededAtomically()
    {
        TimeDomainState alphaState = State(domainId: "gsr.time.alpha");
        TimeDomainState betaState = State(domainId: "gsr.time.beta", elapsedUnits: long.MaxValue);
        TimeDomainService service = CreateService(alphaState, betaState);

        Result<Unit> result = service.AdvanceTo(new SimulationTick(1));

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.BudgetExceeded, result.Error.Code);
        Assert.Equal(new SimulationTick(0), service.CurrentTick);
        Assert.Equal(alphaState, service.GetDomain(new TimeDomainId("gsr.time.alpha")).Value);
        Assert.Equal(betaState, service.GetDomain(new TimeDomainId("gsr.time.beta")).Value);
    }

    [Fact]
    public void AdvanceTo_LargeRateOverflow_ReturnsBudgetExceeded()
    {
        TimeDomainService service = CreateService(
            State(numerator: long.MaxValue, denominator: long.MaxValue - 1));

        Result<Unit> result = service.AdvanceTo(new SimulationTick(long.MaxValue));

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.BudgetExceeded, result.Error.Code);
        Assert.Equal(new SimulationTick(0), service.CurrentTick);
        Assert.Equal(0, service.GetDomain(GameDomain).Value.ElapsedUnits);
    }

    [Fact]
    public void AdvanceTo_LargeNumeratorAndDenominator_PreservesRemainderAcrossMultiplication()
    {
        long numerator = long.MaxValue - 2;
        long denominator = long.MaxValue;
        TimeDomainService service = CreateService(State(numerator: numerator, denominator: denominator));

        Assert.True(service.AdvanceTo(new SimulationTick(1)).IsSuccess);
        TimeDomainState first = service.GetDomain(GameDomain).Value;
        Assert.Equal(0, first.ElapsedUnits);
        Assert.Equal(long.MaxValue - 2, first.Remainder);

        Assert.True(service.AdvanceTo(new SimulationTick(2)).IsSuccess);
        TimeDomainState second = service.GetDomain(GameDomain).Value;
        Assert.Equal(1, second.ElapsedUnits);
        Assert.Equal(long.MaxValue - 4, second.Remainder);
    }

    [Fact]
    public void AdvanceTo_LongMaxTickAtUnitRate_SucceedsAtInt64Boundary()
    {
        TimeDomainService service = CreateService();

        Result<Unit> result = service.AdvanceTo(new SimulationTick(long.MaxValue));

        Assert.True(result.IsSuccess);
        TimeDomainState state = service.GetDomain(GameDomain).Value;
        Assert.Equal(long.MaxValue, state.ElapsedUnits);
        Assert.Equal(0, state.Remainder);
        Assert.Equal(long.MaxValue, state.LastAdvancedTick);
        Assert.Equal(new SimulationTick(long.MaxValue), service.CurrentTick);
    }

    [Fact]
    public void AdvanceTo_ElapsedAtLongMax_ReturnsBudgetExceededAndLeavesStateUnchanged()
    {
        TimeDomainState initialState = State(elapsedUnits: long.MaxValue);
        TimeDomainService service = CreateService(initialState);

        Result<Unit> result = service.AdvanceTo(new SimulationTick(1));

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.BudgetExceeded, result.Error.Code);
        Assert.Equal(new SimulationTick(0), service.CurrentTick);
        Assert.Equal(initialState, service.GetDomain(GameDomain).Value);
    }

    [Fact]
    public void SetRate_AtIntegerBoundary_ChangesFutureAccumulation()
    {
        TimeDomainService service = CreateService(State(numerator: 3, denominator: 2));
        Assert.True(service.AdvanceTo(new SimulationTick(2)).IsSuccess);

        Assert.True(service.SetRate(GameDomain, new RationalRate(2, 3)).IsSuccess);
        TimeDomainState afterRate = service.GetDomain(GameDomain).Value;
        Assert.Equal(new RationalRate(2, 3), afterRate.Rate);
        Assert.Equal(3, afterRate.ElapsedUnits);
        Assert.Equal(0, afterRate.Remainder);
        Assert.Equal(2, afterRate.LastAdvancedTick);

        Assert.True(service.AdvanceTo(new SimulationTick(5)).IsSuccess);
        TimeDomainState afterAdvance = service.GetDomain(GameDomain).Value;
        Assert.Equal(5, afterAdvance.ElapsedUnits);
        Assert.Equal(0, afterAdvance.Remainder);
        Assert.Equal(5, afterAdvance.LastAdvancedTick);
    }

    [Fact]
    public void SetRate_FractionalRemainder_RebasesToNewDenominator()
    {
        TimeDomainService service = CreateService(State(numerator: 1, denominator: 3));
        Assert.True(service.AdvanceTo(new SimulationTick(2)).IsSuccess);

        Assert.True(service.SetRate(GameDomain, new RationalRate(1, 2)).IsSuccess);
        TimeDomainState afterRate = service.GetDomain(GameDomain).Value;
        Assert.Equal(new RationalRate(1, 2), afterRate.Rate);
        Assert.Equal(0, afterRate.ElapsedUnits);
        Assert.Equal(1, afterRate.Remainder);

        Assert.True(service.AdvanceTo(new SimulationTick(3)).IsSuccess);
        TimeDomainState afterAdvance = service.GetDomain(GameDomain).Value;
        Assert.Equal(1, afterAdvance.ElapsedUnits);
        Assert.Equal(0, afterAdvance.Remainder);
    }

    [Fact]
    public void SetRate_ZeroRate_FreezesElapsedAndNormalizesRate()
    {
        TimeDomainService service = CreateService();
        Assert.True(service.AdvanceTo(new SimulationTick(5)).IsSuccess);

        Assert.True(service.SetRate(GameDomain, new RationalRate(0, 5)).IsSuccess);
        TimeDomainState afterRate = service.GetDomain(GameDomain).Value;
        Assert.Equal(0, afterRate.Rate.Numerator);
        Assert.Equal(1, afterRate.Rate.Denominator);
        Assert.Equal(5, afterRate.ElapsedUnits);
        Assert.Equal(0, afterRate.Remainder);

        Assert.True(service.AdvanceTo(new SimulationTick(10)).IsSuccess);
        TimeDomainState afterAdvance = service.GetDomain(GameDomain).Value;
        Assert.Equal(5, afterAdvance.ElapsedUnits);
        Assert.Equal(0, afterAdvance.Remainder);
        Assert.Equal(10, afterAdvance.LastAdvancedTick);
    }

    [Fact]
    public void SetRate_SwitchToIntegerRate_DropsSubUnitRemainder()
    {
        TimeDomainService service = CreateService(State(numerator: 1, denominator: 3));
        Assert.True(service.AdvanceTo(new SimulationTick(2)).IsSuccess);

        Assert.True(service.SetRate(GameDomain, new RationalRate(1, 1)).IsSuccess);

        TimeDomainState state = service.GetDomain(GameDomain).Value;
        Assert.Equal(0, state.Remainder);
        Assert.Equal(new RationalRate(1, 1), state.Rate);
    }

    [Fact]
    public void SetRate_UnknownDomain_ReturnsNotFound()
    {
        TimeDomainService service = CreateService();

        Result<Unit> result = service.SetRate(new TimeDomainId("gsr.time.unknown"), new RationalRate(1, 2));

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.NotFound, result.Error.Code);
    }

    [Fact]
    public void SetRate_DefaultDomainId_ReturnsInvalidArgument()
    {
        TimeDomainService service = CreateService();

        Result<Unit> result = service.SetRate(default, new RationalRate(1, 2));

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.InvalidArgument, result.Error.Code);
    }

    [Fact]
    public void SetRate_NegativeNumerator_ReturnsValidationFailedAndLeavesStateUnchanged()
    {
        TimeDomainService service = CreateService();
        TimeDomainState before = service.GetDomain(GameDomain).Value;
        RationalRate invalidRate = new RationalRate(1, 1) with { Numerator = -1 };

        Result<Unit> result = service.SetRate(GameDomain, invalidRate);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
        Assert.Equal(before, service.GetDomain(GameDomain).Value);
    }

    [Fact]
    public void SetRate_ZeroDenominator_ReturnsValidationFailed()
    {
        TimeDomainService service = CreateService();

        Result<Unit> result = service.SetRate(GameDomain, default(RationalRate));

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Fact]
    public void SetRate_UnreducedValidRate_NormalizesToReducedFraction()
    {
        TimeDomainService service = CreateService();
        RationalRate unreducedRate = new RationalRate(1, 1) with { Numerator = 2, Denominator = 4 };

        Result<Unit> result = service.SetRate(GameDomain, unreducedRate);

        Assert.True(result.IsSuccess);
        Assert.Equal(new RationalRate(1, 2), service.GetDomain(GameDomain).Value.Rate);
    }

    [Fact]
    public void SetRate_SameRate_PreservesFractionalRemainder()
    {
        TimeDomainService service = CreateService(State(numerator: 2, denominator: 3));
        Assert.True(service.AdvanceTo(new SimulationTick(1)).IsSuccess);

        Result<Unit> result = service.SetRate(GameDomain, new RationalRate(4, 6));

        Assert.True(result.IsSuccess);
        TimeDomainState state = service.GetDomain(GameDomain).Value;
        Assert.Equal(new RationalRate(2, 3), state.Rate);
        Assert.Equal(2, state.Remainder);
    }

    [Fact]
    public void SetPaused_UnknownDomain_ReturnsNotFound()
    {
        TimeDomainService service = CreateService();

        Result<Unit> result = service.SetPaused(new TimeDomainId("gsr.time.unknown"), true);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.NotFound, result.Error.Code);
    }

    [Fact]
    public void SetPaused_DefaultDomainId_ReturnsInvalidArgument()
    {
        TimeDomainService service = CreateService();

        Result<Unit> result = service.SetPaused(default, true);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.InvalidArgument, result.Error.Code);
    }

    [Fact]
    public void SetPaused_SameValue_ReturnsSuccessAndPreservesState()
    {
        TimeDomainService service = CreateService();
        Assert.True(service.AdvanceTo(new SimulationTick(2)).IsSuccess);
        TimeDomainState before = service.GetDomain(GameDomain).Value;

        Result<Unit> result = service.SetPaused(GameDomain, false);

        Assert.True(result.IsSuccess);
        Assert.Equal(before, service.GetDomain(GameDomain).Value);
    }

    [Fact]
    public void ConvertDurationToDomainUnits_IntegerRate_ReturnsScaledUnits()
    {
        TimeDomainService service = CreateService(State(numerator: 2, denominator: 1));

        long converted = service.ConvertDurationToDomainUnits(GameDomain, 10);

        Assert.Equal(20, converted);
    }

    [Fact]
    public void ConvertDurationToDomainUnits_FractionalRate_TruncatesTowardZero()
    {
        TimeDomainService service = CreateService(State(numerator: 3, denominator: 2));

        long positive = service.ConvertDurationToDomainUnits(GameDomain, 5);
        long negative = service.ConvertDurationToDomainUnits(GameDomain, -5);

        Assert.Equal(7, positive);
        Assert.Equal(-7, negative);
    }

    [Fact]
    public void ConvertDurationToDomainUnits_SmallRate_TruncatesBelowSubUnit()
    {
        TimeDomainService service = CreateService(State(numerator: 1, denominator: 60));

        long below = service.ConvertDurationToDomainUnits(GameDomain, 59);
        long exact = service.ConvertDurationToDomainUnits(GameDomain, 60);

        Assert.Equal(0, below);
        Assert.Equal(1, exact);
    }

    [Fact]
    public void ConvertDurationToDomainUnits_ZeroRate_ReturnsZeroForLargeDuration()
    {
        TimeDomainService service = CreateService(State(numerator: 0, denominator: 5));

        long converted = service.ConvertDurationToDomainUnits(GameDomain, long.MaxValue);

        Assert.Equal(0, converted);
    }

    [Fact]
    public void ConvertDurationToDomainUnits_LargeInputOverflow_ThrowsOverflowException()
    {
        TimeDomainService service = CreateService(
            State(numerator: long.MaxValue, denominator: long.MaxValue - 1));

        Assert.Throws<OverflowException>(() =>
            service.ConvertDurationToDomainUnits(GameDomain, long.MaxValue));
    }

    [Fact]
    public void ConvertDurationToDomainUnits_MinimumDurationAtUnitRate_PreservesValue()
    {
        TimeDomainService service = CreateService();

        long converted = service.ConvertDurationToDomainUnits(GameDomain, long.MinValue);

        Assert.Equal(long.MinValue, converted);
    }

    [Fact]
    public void ConvertDurationToDomainUnits_PausedDomain_UsesConfiguredRate()
    {
        TimeDomainState state = State(
            numerator: 3,
            denominator: 2,
            isPaused: true,
            pausePolicy: TimeDomainPausePolicy.Freeze);
        TimeDomainService service = CreateService(state);

        long converted = service.ConvertDurationToDomainUnits(GameDomain, 10);

        Assert.Equal(15, converted);
    }

    [Fact]
    public void ConvertDurationToDomainUnits_UnknownDomain_ThrowsKeyNotFoundException()
    {
        TimeDomainService service = CreateService();

        Assert.Throws<KeyNotFoundException>(() =>
            service.ConvertDurationToDomainUnits(new TimeDomainId("gsr.time.unknown"), 10));
    }

    [Fact]
    public void ConvertDurationToDomainUnits_DefaultDomainId_ThrowsArgumentException()
    {
        TimeDomainService service = CreateService();

        Assert.Throws<ArgumentException>(() =>
            service.ConvertDurationToDomainUnits(default, 10));
    }

    private static TimeDomainService CreateService(params TimeDomainState[] states) =>
        new(new SimulationTick(0), states.Length == 0 ? new[] { State() } : states);

    private static TimeDomainState State(
        string domainId = "gsr.time.game",
        long numerator = 1,
        long denominator = 1,
        long elapsedUnits = 0,
        long remainder = 0,
        bool isPaused = false,
        TimeDomainPausePolicy pausePolicy = TimeDomainPausePolicy.Freeze,
        long lastAdvancedTick = 0)
    {
        return new TimeDomainState(
            new TimeDomainId(domainId),
            elapsedUnits,
            remainder,
            new RationalRate(numerator, denominator),
            isPaused,
            pausePolicy,
            lastAdvancedTick);
    }
}
