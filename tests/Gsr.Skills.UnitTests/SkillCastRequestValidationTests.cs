using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Messages;
using Gsr.Abstractions.Results;
using Gsr.Domains.Skills.Contracts;
using Gsr.Domains.Skills.Runtime;
using Xunit;

namespace Gsr.Skills.UnitTests;

public sealed class SkillCastRequestValidationTests
{
    private static SkillCastTestHarness HarnessWithDefinition(out SkillDefinition definition, long windup = 10)
    {
        SkillCastTestHarness harness = new();
        definition = harness.AddDefinition(SkillCastTestIds.Definition(
            SkillCastTestIds.DefinitionRef(),
            windup: windup,
            costs: new[] { ("mana", 1L) }));
        harness.Reservations.SetAvailable("mana", 5);
        harness.FakeClock.SetTime(1, 0);
        return harness;
    }

    [Fact]
    public void RequestCast_NullRequest_ReturnsInvalidArgumentWithoutSideEffects()
    {
        SkillCastTestHarness harness = new();

        Result<StableId> result = harness.Machine.RequestCast(null!);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.InvalidArgument, result.Error.Code);
        Assert.Empty(harness.Reservations.ReserveCalls);
        Assert.Empty(harness.DrainEvents());
        Assert.Empty(harness.Machine.ExportSnapshot().Casts);
    }

    [Fact]
    public void RequestCast_InvalidCaster_ReturnsValidationFailed()
    {
        SkillCastTestHarness harness = HarnessWithDefinition(out SkillDefinition definition);
        CastRequest request = new(
            default,
            definition.Definition,
            new[] { SkillCastTestIds.Object(2) },
            SkillCastTestIds.Causality(3));

        Result<StableId> result = harness.Machine.RequestCast(request);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
        Assert.Empty(harness.Reservations.ReserveCalls);
    }

    [Fact]
    public void RequestCast_EmptyCausality_ReturnsInvalidArgument()
    {
        SkillCastTestHarness harness = HarnessWithDefinition(out SkillDefinition definition);
        CastRequest request = new(
            SkillCastTestIds.Object(1),
            definition.Definition,
            new[] { SkillCastTestIds.Object(2) },
            default);

        Result<StableId> result = harness.Machine.RequestCast(request);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.InvalidArgument, result.Error.Code);
        Assert.Empty(harness.Reservations.ReserveCalls);
    }

    [Fact]
    public void RequestCast_MalformedSkillReference_ReturnsValidationFailed()
    {
        SkillCastTestHarness harness = HarnessWithDefinition(out _);
        CastRequest request = new(
            SkillCastTestIds.Object(1),
            default,
            new[] { SkillCastTestIds.Object(2) },
            SkillCastTestIds.Causality(3));

        Result<StableId> result = harness.Machine.RequestCast(request);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
        Assert.Empty(harness.Reservations.ReserveCalls);
    }

    [Fact]
    public void RequestCast_UnknownDefinition_ReturnsNotFound()
    {
        SkillCastTestHarness harness = new();
        CastRequest request = SkillCastTestIds.Request(
            SkillCastTestIds.DefinitionRef("missing"),
            SkillCastTestIds.Object(1),
            SkillCastTestIds.Causality(2),
            SkillCastTestIds.Object(3));

        Result<StableId> result = harness.Machine.RequestCast(request);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.NotFound, result.Error.Code);
        Assert.Empty(harness.Reservations.ReserveCalls);
    }

    [Fact]
    public void RequestCast_MismatchedDefinitionVersion_ReturnsValidationFailed()
    {
        SkillCastTestHarness harness = HarnessWithDefinition(out SkillDefinition definition);
        CastRequest request = SkillCastTestIds.Request(
            SkillCastTestIds.DefinitionRef(major: 2),
            SkillCastTestIds.Object(1),
            SkillCastTestIds.Causality(2),
            SkillCastTestIds.Object(3));

        Result<StableId> result = harness.Machine.RequestCast(request);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
        Assert.Empty(harness.Reservations.ReserveCalls);
    }

    [Fact]
    public void RequestCast_CrossWorldTarget_ReturnsWrongWorldWithoutReserving()
    {
        SkillCastTestHarness harness = HarnessWithDefinition(out SkillDefinition definition);
        CastRequest request = SkillCastTestIds.Request(
            definition.Definition,
            SkillCastTestIds.Object(1),
            SkillCastTestIds.Causality(2),
            SkillCastTestIds.Object(3, SkillCastTestIds.WorldB));

        Result<StableId> result = harness.Machine.RequestCast(request);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.WrongWorld, result.Error.Code);
        Assert.Empty(harness.Reservations.ReserveCalls);
        Assert.Empty(harness.DrainEvents());
    }

    [Fact]
    public void RequestCast_EmptyTargetsWhenNotAllowed_ReturnsValidationFailed()
    {
        SkillCastTestHarness harness = HarnessWithDefinition(out SkillDefinition definition);
        CastRequest request = SkillCastTestIds.Request(
            definition.Definition,
            SkillCastTestIds.Object(1),
            SkillCastTestIds.Causality(2));

        Result<StableId> result = harness.Machine.RequestCast(request);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
        Assert.Empty(harness.Reservations.ReserveCalls);
    }

    [Fact]
    public void RequestCast_EmptyTargetsWhenAllowed_SucceedsWithEmptySnapshot()
    {
        SkillCastTestHarness harness = new();
        SkillDefinition definition = harness.AddDefinition(SkillCastTestIds.Definition(
            SkillCastTestIds.DefinitionRef(),
            windup: 10,
            allowEmptyTargets: true));
        harness.FakeClock.SetTime(1, 0);

        Result<StableId> result = harness.Machine.RequestCast(SkillCastTestIds.Request(
            definition.Definition,
            SkillCastTestIds.Object(1),
            SkillCastTestIds.Causality(2)));

        Assert.True(result.IsSuccess, result.Error.Message);
        CastInstance cast = harness.Machine.GetCast(result.Value).Value;
        Assert.Empty(cast.TargetSnapshot);
        CastRequested requested = Assert.IsType<CastRequested>(harness.DrainEvents()[0]);
        Assert.Empty(requested.TargetSnapshot);
    }

    [Fact]
    public void RequestCast_DuplicateTargets_ReturnsValidationFailed()
    {
        SkillCastTestHarness harness = HarnessWithDefinition(out SkillDefinition definition);
        ObjectRef target = SkillCastTestIds.Object(3);
        CastRequest request = SkillCastTestIds.Request(
            definition.Definition,
            SkillCastTestIds.Object(1),
            SkillCastTestIds.Causality(2),
            target,
            target);

        Result<StableId> result = harness.Machine.RequestCast(request);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
        Assert.Empty(harness.Reservations.ReserveCalls);
    }

    [Fact]
    public void RequestCast_InvalidTargetReference_ReturnsValidationFailed()
    {
        SkillCastTestHarness harness = HarnessWithDefinition(out SkillDefinition definition);
        CastRequest request = SkillCastTestIds.Request(
            definition.Definition,
            SkillCastTestIds.Object(1),
            SkillCastTestIds.Causality(2),
            default(ObjectRef));

        Result<StableId> result = harness.Machine.RequestCast(request);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
        Assert.Empty(harness.Reservations.ReserveCalls);
    }

    [Fact]
    public void RequestCast_DeadCaster_PropagatesValidatorErrorWithoutReserving()
    {
        SkillCastTestHarness harness = HarnessWithDefinition(out SkillDefinition definition);
        ObjectRef caster = SkillCastTestIds.Object(1);
        harness.OwnerValidator.Dead.Add(caster);
        CastRequest request = SkillCastTestIds.Request(
            definition.Definition,
            caster,
            SkillCastTestIds.Causality(2),
            SkillCastTestIds.Object(3));

        Result<StableId> result = harness.Machine.RequestCast(request);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.NotFound, result.Error.Code);
        Assert.Empty(harness.Reservations.ReserveCalls);
        Assert.Empty(harness.DrainEvents());
    }

    [Fact]
    public void RequestCast_DeadTarget_PropagatesValidatorErrorWithoutReserving()
    {
        SkillCastTestHarness harness = HarnessWithDefinition(out SkillDefinition definition);
        ObjectRef target = SkillCastTestIds.Object(3);
        harness.OwnerValidator.Dead.Add(target);
        CastRequest request = SkillCastTestIds.Request(
            definition.Definition,
            SkillCastTestIds.Object(1),
            SkillCastTestIds.Causality(2),
            target);

        Result<StableId> result = harness.Machine.RequestCast(request);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.NotFound, result.Error.Code);
        Assert.Empty(harness.Reservations.ReserveCalls);
    }

    [Fact]
    public void RequestCast_OwnerValidatorNonOwnerError_PropagatesErrorWithoutReserving()
    {
        SkillCastTestHarness harness = HarnessWithDefinition(out SkillDefinition definition);
        harness.OwnerValidator.Failure = new GsrError(ErrorCode.IoFailure, "validator infrastructure failure");
        CastRequest request = SkillCastTestIds.Request(
            definition.Definition,
            SkillCastTestIds.Object(1),
            SkillCastTestIds.Causality(2),
            SkillCastTestIds.Object(3));

        Result<StableId> result = harness.Machine.RequestCast(request);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.IoFailure, result.Error.Code);
        Assert.Empty(harness.Reservations.ReserveCalls);
    }

    [Fact]
    public void RequestCast_OwnerValidatorThrows_ReturnsInternalError()
    {
        SkillCastTestHarness harness = HarnessWithDefinition(out SkillDefinition definition);
        harness.OwnerValidator.Throw = true;

        Result<StableId> result = harness.Machine.RequestCast(SkillCastTestIds.Request(
            definition.Definition,
            SkillCastTestIds.Object(1),
            SkillCastTestIds.Causality(2),
            SkillCastTestIds.Object(3)));

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.InternalError, result.Error.Code);
        Assert.Empty(harness.Reservations.ReserveCalls);
    }

    [Fact]
    public void RequestCast_ReservationContextFailure_PropagatesWithoutReserving()
    {
        SkillCastTestHarness harness = HarnessWithDefinition(out SkillDefinition definition);
        harness.ReservationContext.Failure = new GsrError(ErrorCode.ConcurrencyConflict, "stale owner version");

        Result<StableId> result = harness.Machine.RequestCast(SkillCastTestIds.Request(
            definition.Definition,
            SkillCastTestIds.Object(1),
            SkillCastTestIds.Causality(2),
            SkillCastTestIds.Object(3)));

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ConcurrencyConflict, result.Error.Code);
        Assert.Empty(harness.Reservations.ReserveCalls);
    }

    [Fact]
    public void RequestCast_ReservationTicketExpired_ReturnsValidationFailedWithoutReserving()
    {
        SkillCastTestHarness harness = HarnessWithDefinition(out SkillDefinition definition);
        harness.ReservationContext.LeaseTicks = -1;

        Result<StableId> result = harness.Machine.RequestCast(SkillCastTestIds.Request(
            definition.Definition,
            SkillCastTestIds.Object(1),
            SkillCastTestIds.Causality(2),
            SkillCastTestIds.Object(3)));

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
        Assert.Empty(harness.Reservations.ReserveCalls);
    }

    [Fact]
    public void RequestCast_ReservationContextThrows_ReturnsInternalError()
    {
        SkillCastTestHarness harness = HarnessWithDefinition(out SkillDefinition definition);
        harness.ReservationContext.Failure = null;
        harness.ReservationContext.LeaseTicks = 1_000;
        ThrowingReservationContext throwing = new();
        SkillCastStateMachine machine = new(
            harness.Definitions,
            harness.Reservations,
            harness.Timers,
            harness.FakeClock,
            harness.OwnerValidator,
            throwing);

        Result<StableId> result = machine.RequestCast(SkillCastTestIds.Request(
            definition.Definition,
            SkillCastTestIds.Object(1),
            SkillCastTestIds.Causality(2),
            SkillCastTestIds.Object(3)));

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.InternalError, result.Error.Code);
        Assert.Empty(harness.Reservations.ReserveCalls);
    }

    [Fact]
    public void RequestCast_ClockFailure_PropagatesWithoutReserving()
    {
        SkillCastTestHarness harness = HarnessWithDefinition(out SkillDefinition definition);
        harness.FakeClock.Failure = new GsrError(ErrorCode.IoFailure, "clock failure");

        Result<StableId> result = harness.Machine.RequestCast(SkillCastTestIds.Request(
            definition.Definition,
            SkillCastTestIds.Object(1),
            SkillCastTestIds.Causality(2),
            SkillCastTestIds.Object(3)));

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.IoFailure, result.Error.Code);
        Assert.Empty(harness.Reservations.ReserveCalls);
    }

    [Fact]
    public void RequestCast_ClockDomainMismatch_ReturnsValidationFailedWithoutReserving()
    {
        SkillCastTestHarness harness = HarnessWithDefinition(out SkillDefinition definition);
        harness.FakeClock.SetTime(1, 0, SkillCastTestIds.OtherDomain);

        Result<StableId> result = harness.Machine.RequestCast(SkillCastTestIds.Request(
            definition.Definition,
            SkillCastTestIds.Object(1),
            SkillCastTestIds.Causality(2),
            SkillCastTestIds.Object(3)));

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
        Assert.Empty(harness.Reservations.ReserveCalls);
    }

    [Fact]
    public void RequestCast_NegativeClockTick_ReturnsValidationFailedWithoutReserving()
    {
        SkillCastTestHarness harness = HarnessWithDefinition(out SkillDefinition definition);
        harness.FakeClock.SetTime(-1, 0);

        Result<StableId> result = harness.Machine.RequestCast(SkillCastTestIds.Request(
            definition.Definition,
            SkillCastTestIds.Object(1),
            SkillCastTestIds.Causality(2),
            SkillCastTestIds.Object(3)));

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
        Assert.Empty(harness.Reservations.ReserveCalls);
    }

    [Fact]
    public void RequestCast_TimeDomainUnitsMovedBackwards_ReturnsDomainRejected()
    {
        SkillCastTestHarness harness = HarnessWithDefinition(out SkillDefinition definition);
        Result<StableId> first = harness.Machine.RequestCast(SkillCastTestIds.Request(
            definition.Definition,
            SkillCastTestIds.Object(1),
            SkillCastTestIds.Causality(2),
            SkillCastTestIds.Object(3)));
        Assert.True(first.IsSuccess);
        harness.FakeClock.SetTime(2, 10);
        Result<StableId> second = harness.Machine.RequestCast(SkillCastTestIds.Request(
            definition.Definition,
            SkillCastTestIds.Object(4),
            SkillCastTestIds.Causality(5),
            SkillCastTestIds.Object(6)));
        Assert.True(second.IsSuccess);
        harness.FakeClock.SetTime(3, 9);

        Result<StableId> third = harness.Machine.RequestCast(SkillCastTestIds.Request(
            definition.Definition,
            SkillCastTestIds.Object(7),
            SkillCastTestIds.Causality(8),
            SkillCastTestIds.Object(9)));

        Assert.False(third.IsSuccess);
        Assert.Equal(ErrorCode.DomainRejected, third.Error.Code);
        Assert.Equal(2, harness.Reservations.ReserveCalls.Count);
    }

    private sealed class ThrowingReservationContext : ISkillCastReservationContext
    {
        public Result<SkillReservationTicket> GetTicket(
            ObjectRef owner,
            SkillResourceKindId resourceKind,
            long requestTick)
        {
            throw new InvalidOperationException("Fake context failure.");
        }
    }
}
