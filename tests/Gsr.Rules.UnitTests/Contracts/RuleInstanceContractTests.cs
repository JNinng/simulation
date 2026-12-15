using System.Reflection;
using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Lifecycle;
using Gsr.Abstractions.Messages;
using Gsr.Abstractions.Results;
using Gsr.Abstractions.Serialization;
using Gsr.Rules.Abstractions;
using Xunit;

namespace Gsr.Rules.UnitTests.Contracts;

public sealed class RuleInstanceContractTests
{
    private static readonly RuleInstanceState[] AllStates =
    [
        RuleInstanceState.Created,
        RuleInstanceState.Installed,
        RuleInstanceState.Active,
        RuleInstanceState.Suspended,
        RuleInstanceState.Completed,
        RuleInstanceState.Expired,
        RuleInstanceState.Faulted,
        RuleInstanceState.Retiring,
        RuleInstanceState.Removed,
    ];

    private static readonly (RuleInstanceState From, RuleInstanceState To)[] AllowedPairs =
    [
        (RuleInstanceState.Created, RuleInstanceState.Installed),
        (RuleInstanceState.Installed, RuleInstanceState.Active),
        (RuleInstanceState.Active, RuleInstanceState.Suspended),
        (RuleInstanceState.Suspended, RuleInstanceState.Active),
        (RuleInstanceState.Active, RuleInstanceState.Completed),
        (RuleInstanceState.Active, RuleInstanceState.Expired),
        (RuleInstanceState.Active, RuleInstanceState.Faulted),
        (RuleInstanceState.Suspended, RuleInstanceState.Completed),
        (RuleInstanceState.Suspended, RuleInstanceState.Expired),
        (RuleInstanceState.Suspended, RuleInstanceState.Faulted),
        (RuleInstanceState.Completed, RuleInstanceState.Retiring),
        (RuleInstanceState.Expired, RuleInstanceState.Retiring),
        (RuleInstanceState.Faulted, RuleInstanceState.Retiring),
        (RuleInstanceState.Retiring, RuleInstanceState.Removed),
    ];

    public static TheoryData<RuleInstanceState, RuleInstanceState> AllowedTransitionData()
    {
        TheoryData<RuleInstanceState, RuleInstanceState> data = new();
        foreach ((RuleInstanceState from, RuleInstanceState to) in AllowedPairs)
        {
            data.Add(from, to);
        }

        return data;
    }

    public static TheoryData<RuleInstanceState, RuleInstanceState> ForbiddenTransitionData()
    {
        TheoryData<RuleInstanceState, RuleInstanceState> data = new();
        foreach (RuleInstanceState from in AllStates)
        {
            foreach (RuleInstanceState to in AllStates)
            {
                if (!AllowedPairs.Contains((from, to)))
                {
                    data.Add(from, to);
                }
            }
        }

        return data;
    }

    public static TheoryData<RuleInstanceState, RuleInstanceState[]> AllowedListData()
    {
        return new TheoryData<RuleInstanceState, RuleInstanceState[]>
        {
            { RuleInstanceState.Created, new[] { RuleInstanceState.Installed } },
            { RuleInstanceState.Installed, new[] { RuleInstanceState.Active } },
            {
                RuleInstanceState.Active,
                new[]
                {
                    RuleInstanceState.Suspended,
                    RuleInstanceState.Completed,
                    RuleInstanceState.Expired,
                    RuleInstanceState.Faulted,
                }
            },
            {
                RuleInstanceState.Suspended,
                new[]
                {
                    RuleInstanceState.Active,
                    RuleInstanceState.Completed,
                    RuleInstanceState.Expired,
                    RuleInstanceState.Faulted,
                }
            },
            { RuleInstanceState.Completed, new[] { RuleInstanceState.Retiring } },
            { RuleInstanceState.Expired, new[] { RuleInstanceState.Retiring } },
            { RuleInstanceState.Faulted, new[] { RuleInstanceState.Retiring } },
            { RuleInstanceState.Retiring, new[] { RuleInstanceState.Removed } },
            { RuleInstanceState.Removed, Array.Empty<RuleInstanceState>() },
        };
    }

    [Theory]
    [InlineData(RuleInstanceState.Created, 0)]
    [InlineData(RuleInstanceState.Installed, 1)]
    [InlineData(RuleInstanceState.Active, 2)]
    [InlineData(RuleInstanceState.Suspended, 3)]
    [InlineData(RuleInstanceState.Completed, 4)]
    [InlineData(RuleInstanceState.Expired, 5)]
    [InlineData(RuleInstanceState.Faulted, 6)]
    [InlineData(RuleInstanceState.Retiring, 7)]
    [InlineData(RuleInstanceState.Removed, 8)]
    public void RuleInstanceState_DefinedValue_MatchesContractNumber(RuleInstanceState state, int expected)
    {
        Assert.Equal((byte)expected, (byte)state);
    }

    [Fact]
    public void RuleInstanceRecord_PublicConstructor_MatchesApiRule001ParameterOrder()
    {
        ParameterInfo[] parameters = Assert.Single(
            typeof(RuleInstanceRecord).GetConstructors(BindingFlags.Public | BindingFlags.Instance))
            .GetParameters();

        Assert.Equal(
            new[]
            {
                "InstanceId",
                "Definition",
                "Scope",
                "State",
                "InstalledTick",
                "ExpiresAt",
                "LastEvaluatedTick",
                "NextDueTime",
                "StackCount",
                "ActivationCount",
                "CooldownUntil",
                "StateSchema",
                "StateSchemaVersion",
                "StatePayload",
                "OwnedResources",
            },
            parameters.Select(parameter => parameter.Name).ToArray());
    }

    [Fact]
    public void RuleInstanceRecord_Construction_PreservesAllFields()
    {
        RuleInstanceRecord instance = RuleContractTestData.CreateInstance();

        Assert.Equal(RuleContractTestData.Stable(10), instance.InstanceId);
        Assert.Equal(RuleContractTestData.DefinitionRef(), instance.Definition);
        Assert.Equal(RuleContractTestData.Scope(), instance.Scope);
        Assert.Equal(RuleInstanceState.Active, instance.State);
        Assert.Equal(5, instance.InstalledTick);
        Assert.Equal(new TimePoint(RuleContractTestData.GameDomain, 500), instance.ExpiresAt);
        Assert.Equal(6, instance.LastEvaluatedTick);
        Assert.Equal(new TimePoint(RuleContractTestData.GameDomain, 600), instance.NextDueTime);
        Assert.Equal(2, instance.StackCount);
        Assert.Equal(3, instance.ActivationCount);
        Assert.Equal(new TimePoint(RuleContractTestData.GameDomain, 700), instance.CooldownUntil);
        Assert.Equal(new SchemaId(RuleContractTestData.StateSchemaId), instance.StateSchema);
        Assert.Equal(2, instance.StateSchemaVersion);
        Assert.Equal(new byte[] { 1, 2, 3 }, instance.StatePayload.ToArray());
        Assert.Single(instance.OwnedResources);
    }

    [Fact]
    public void RuleInstanceRecord_TimePoints_CarryTimeDomainAndUnits()
    {
        RuleInstanceRecord instance = RuleContractTestData.CreateInstance();

        Assert.Equal(RuleContractTestData.GameDomain, instance.ExpiresAt!.Value.Domain);
        Assert.Equal(500, instance.ExpiresAt.Value.Units);
        Assert.Equal(RuleContractTestData.GameDomain, instance.NextDueTime!.Value.Domain);
        Assert.Equal(600, instance.NextDueTime.Value.Units);
        Assert.Equal(RuleContractTestData.GameDomain, instance.CooldownUntil!.Value.Domain);
        Assert.Equal(700, instance.CooldownUntil.Value.Units);
    }

    [Fact]
    public void RuleInstanceRecord_OptionalTimePointsNull_PreservesNull()
    {
        RuleInstanceRecord instance = RuleContractTestData.CreateInstance() with
        {
            ExpiresAt = null,
            NextDueTime = null,
            CooldownUntil = null,
        };

        Assert.Null(instance.ExpiresAt);
        Assert.Null(instance.NextDueTime);
        Assert.Null(instance.CooldownUntil);
    }

    [Fact]
    public void RuleInstanceRecord_StatePayload_IsDefensivelyCopiedFromCallerBuffer()
    {
        byte[] source = new byte[] { 7, 8, 9 };
        RuleInstanceRecord instance = RuleContractTestData.CreateInstance() with { StatePayload = source };

        source[0] = 42;

        Assert.Equal(new byte[] { 7, 8, 9 }, instance.StatePayload.ToArray());
    }

    [Fact]
    public void RuleInstanceRecord_OwnedResources_IsReadOnlyCopyOfInputList()
    {
        List<OwnedResourceKey> resources = new()
        {
            new OwnedResourceKey(RuleContractTestData.Stable(10), "gsr.time.timer", RuleContractTestData.Stable(20)),
        };
        RuleInstanceRecord instance = RuleContractTestData.CreateInstance() with
        {
            OwnedResources = resources,
        };

        resources.Clear();

        Assert.Single(instance.OwnedResources);
        Assert.Throws<NotSupportedException>(() =>
            ((IList<OwnedResourceKey>)instance.OwnedResources).Add(
                new OwnedResourceKey(
                    RuleContractTestData.Stable(10),
                    "gsr.time.timer",
                    RuleContractTestData.Stable(21))));
    }

    [Fact]
    public void RuleInstanceRecord_EquivalentContent_IsValueEqualWithEqualHashCode()
    {
        RuleInstanceRecord first = RuleContractTestData.CreateInstance();
        RuleInstanceRecord second = RuleContractTestData.CreateInstance();

        Assert.Equal(first, second);
        Assert.Equal(first.GetHashCode(), second.GetHashCode());
    }

    [Fact]
    public void RuleInstanceRecord_DifferentPayload_IsNotEqual()
    {
        RuleInstanceRecord first = RuleContractTestData.CreateInstance();
        RuleInstanceRecord second = RuleContractTestData.CreateInstance() with
        {
            StatePayload = new byte[] { 9, 9, 9 },
        };

        Assert.NotEqual(first, second);
    }

    [Fact]
    public void RuleInstanceRecord_WithExpression_ReturnsModifiedCopyWithoutMutatingOriginal()
    {
        RuleInstanceRecord original = RuleContractTestData.CreateInstance();

        RuleInstanceRecord copy = original with { State = RuleInstanceState.Suspended };

        Assert.Equal(RuleInstanceState.Active, original.State);
        Assert.Equal(RuleInstanceState.Suspended, copy.State);
        Assert.NotEqual(original, copy);
    }

    [Theory]
    [InlineData(RuleInstanceState.Created)]
    [InlineData(RuleInstanceState.Installed)]
    [InlineData(RuleInstanceState.Active)]
    [InlineData(RuleInstanceState.Suspended)]
    [InlineData(RuleInstanceState.Completed)]
    [InlineData(RuleInstanceState.Expired)]
    [InlineData(RuleInstanceState.Faulted)]
    [InlineData(RuleInstanceState.Retiring)]
    [InlineData(RuleInstanceState.Removed)]
    public void IsDefined_DefinedState_ReturnsTrue(RuleInstanceState state)
    {
        Assert.True(RuleInstanceStateMachine.IsDefined(state));
    }

    [Theory]
    [InlineData((byte)9)]
    [InlineData((byte)99)]
    [InlineData((byte)255)]
    public void IsDefined_UndefinedState_ReturnsFalse(byte value)
    {
        Assert.False(RuleInstanceStateMachine.IsDefined((RuleInstanceState)value));
    }

    [Theory]
    [MemberData(nameof(AllowedListData))]
    public void GetAllowedTransitions_DefinedState_ReturnsExactContractOrder(
        RuleInstanceState state,
        RuleInstanceState[] expected)
    {
        IReadOnlyList<RuleInstanceState> actual = RuleInstanceStateMachine.GetAllowedTransitions(state);

        Assert.Equal(expected, actual);
    }

    [Fact]
    public void GetAllowedTransitions_UndefinedState_ReturnsEmptyReadOnlyList()
    {
        IReadOnlyList<RuleInstanceState> actual =
            RuleInstanceStateMachine.GetAllowedTransitions((RuleInstanceState)99);

        Assert.Empty(actual);
        Assert.Throws<NotSupportedException>(() =>
            ((IList<RuleInstanceState>)actual).Add(RuleInstanceState.Created));
    }

    [Theory]
    [MemberData(nameof(AllowedTransitionData))]
    public void Transition_AllowedPair_ReturnsDestinationState(RuleInstanceState current, RuleInstanceState next)
    {
        Result<RuleInstanceState> result = RuleInstanceStateMachine.Transition(current, next);

        Assert.True(result.IsSuccess);
        Assert.Equal(next, result.Value);
        Assert.True(RuleInstanceStateMachine.IsTransitionAllowed(current, next));
    }

    [Theory]
    [MemberData(nameof(ForbiddenTransitionData))]
    public void Transition_ForbiddenPair_ReturnsInvalidStateFailure(
        RuleInstanceState current,
        RuleInstanceState next)
    {
        Result<RuleInstanceState> result = RuleInstanceStateMachine.Transition(current, next);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.InvalidState, result.Error.Code);
        Assert.Equal($"From: {current}; To: {next}.", result.Error.Detail);
        Assert.False(RuleInstanceStateMachine.IsTransitionAllowed(current, next));
    }

    [Fact]
    public void Transition_UndefinedCurrentState_ReturnsInvalidStateFailure()
    {
        Result<RuleInstanceState> result =
            RuleInstanceStateMachine.Transition((RuleInstanceState)99, RuleInstanceState.Active);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.InvalidState, result.Error.Code);
        Assert.Equal("Current: 99.", result.Error.Detail);
    }

    [Fact]
    public void Transition_UndefinedNextState_ReturnsInvalidStateFailure()
    {
        Result<RuleInstanceState> result =
            RuleInstanceStateMachine.Transition(RuleInstanceState.Active, (RuleInstanceState)99);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.InvalidState, result.Error.Code);
        Assert.Equal("Current: Active; Next: 99.", result.Error.Detail);
    }

    [Fact]
    public void IsTransitionAllowed_UndefinedState_ReturnsFalse()
    {
        Assert.False(RuleInstanceStateMachine.IsTransitionAllowed((RuleInstanceState)99, RuleInstanceState.Active));
        Assert.False(RuleInstanceStateMachine.IsTransitionAllowed(RuleInstanceState.Active, (RuleInstanceState)99));
    }

    [Fact]
    public void Validate_ValidInstance_ReturnsSuccess()
    {
        Result<Unit> result = RuleInstanceContractValidator.Validate(RuleContractTestData.CreateInstance());

        Assert.True(result.IsSuccess);
        Assert.Equal(Unit.Value, result.Value);
    }

    [Fact]
    public void Validate_NullInstance_ReturnsInvalidArgument()
    {
        Result<Unit> result = RuleInstanceContractValidator.Validate(null);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.InvalidArgument, result.Error.Code);
    }

    [Fact]
    public void Validate_EmptyInstanceId_ReturnsValidationFailed()
    {
        RuleInstanceRecord instance = RuleContractTestData.CreateInstance() with { InstanceId = default };

        Result<Unit> result = RuleInstanceContractValidator.Validate(instance);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Fact]
    public void Validate_DefinitionVersionInvalid_ReturnsValidationFailed()
    {
        DefinitionRef definition = RuleContractTestData.DefinitionRef() with
        {
            Version = new DefinitionVersion(-1, 0, 0),
        };
        RuleInstanceRecord instance = RuleContractTestData.CreateInstance() with { Definition = definition };

        Result<Unit> result = RuleInstanceContractValidator.Validate(instance);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Fact]
    public void Validate_NullScope_ReturnsValidationFailed()
    {
        RuleInstanceRecord instance = RuleContractTestData.CreateInstance() with { Scope = null! };

        Result<Unit> result = RuleInstanceContractValidator.Validate(instance);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Fact]
    public void Validate_UndefinedScopeKind_ReturnsValidationFailed()
    {
        RuleInstanceRecord instance = RuleContractTestData.CreateInstance() with
        {
            Scope = new RuleScope((RuleScopeKind)99, null, "gsr.world"),
        };

        Result<Unit> result = RuleInstanceContractValidator.Validate(instance);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Fact]
    public void Validate_EmptyScopeKey_ReturnsValidationFailed()
    {
        RuleInstanceRecord instance = RuleContractTestData.CreateInstance() with
        {
            Scope = new RuleScope(RuleScopeKind.World, null, " "),
        };

        Result<Unit> result = RuleInstanceContractValidator.Validate(instance);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Fact]
    public void Validate_UndefinedInstanceState_ReturnsInvalidState()
    {
        RuleInstanceRecord instance = RuleContractTestData.CreateInstance() with
        {
            State = (RuleInstanceState)99,
        };

        Result<Unit> result = RuleInstanceContractValidator.Validate(instance);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.InvalidState, result.Error.Code);
    }

    [Theory]
    [InlineData(-1, 5, 0, 0)]
    [InlineData(0, -1, 0, 0)]
    [InlineData(0, 0, -1, 0)]
    [InlineData(0, 0, 0, -1)]
    public void Validate_NegativeTickOrCount_ReturnsValidationFailed(
        long installedTick,
        long lastEvaluatedTick,
        int stackCount,
        long activationCount)
    {
        RuleInstanceRecord instance = RuleContractTestData.CreateInstance() with
        {
            InstalledTick = installedTick,
            LastEvaluatedTick = lastEvaluatedTick,
            StackCount = stackCount,
            ActivationCount = activationCount,
        };

        Result<Unit> result = RuleInstanceContractValidator.Validate(instance);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Fact]
    public void Validate_ExpiresAtWithoutTimeDomain_ReturnsValidationFailed()
    {
        RuleInstanceRecord instance = RuleContractTestData.CreateInstance() with
        {
            ExpiresAt = new TimePoint(new TimeDomainId(" "), 10),
        };

        Result<Unit> result = RuleInstanceContractValidator.Validate(instance);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Fact]
    public void Validate_NextDueTimeWithoutTimeDomain_ReturnsValidationFailed()
    {
        RuleInstanceRecord instance = RuleContractTestData.CreateInstance() with
        {
            NextDueTime = new TimePoint(new TimeDomainId(""), 10),
        };

        Result<Unit> result = RuleInstanceContractValidator.Validate(instance);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Fact]
    public void Validate_CooldownUntilWithoutTimeDomain_ReturnsValidationFailed()
    {
        RuleInstanceRecord instance = RuleContractTestData.CreateInstance() with
        {
            CooldownUntil = new TimePoint(new TimeDomainId("\t"), 10),
        };

        Result<Unit> result = RuleInstanceContractValidator.Validate(instance);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Fact]
    public void Validate_EmptyStateSchema_ReturnsValidationFailed()
    {
        RuleInstanceRecord instance = RuleContractTestData.CreateInstance() with
        {
            StateSchema = new SchemaId(" "),
        };

        Result<Unit> result = RuleInstanceContractValidator.Validate(instance);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void Validate_StateSchemaVersionNonPositive_ReturnsValidationFailed(int version)
    {
        RuleInstanceRecord instance = RuleContractTestData.CreateInstance() with
        {
            StateSchemaVersion = version,
        };

        Result<Unit> result = RuleInstanceContractValidator.Validate(instance);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Fact]
    public void ValidateStatePayload_ValidSchemaAndVersion_ReturnsSuccess()
    {
        Result<Unit> result = RuleInstanceContractValidator.ValidateStatePayload(
            new SchemaId("gsr.rule.state"),
            1,
            ReadOnlyMemory<byte>.Empty);

        Assert.True(result.IsSuccess);
    }

    [Fact]
    public void ValidateStatePayload_EmptySchema_ReturnsValidationFailed()
    {
        Result<Unit> result = RuleInstanceContractValidator.ValidateStatePayload(
            new SchemaId(""),
            1,
            new byte[] { 1 });

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Fact]
    public void ValidateStatePayload_ZeroSchemaVersion_ReturnsValidationFailed()
    {
        Result<Unit> result = RuleInstanceContractValidator.ValidateStatePayload(
            new SchemaId("gsr.rule.state"),
            0,
            new byte[] { 1 });

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Fact]
    public void Validate_NullOwnedResources_ReturnsValidationFailed()
    {
        RuleInstanceRecord instance = RuleContractTestData.CreateInstance() with
        {
            OwnedResources = null!,
        };

        Result<Unit> result = RuleInstanceContractValidator.Validate(instance);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Fact]
    public void Validate_OwnedResourceWithEmptyOwner_ReturnsValidationFailed()
    {
        RuleInstanceRecord instance = RuleContractTestData.CreateInstance() with
        {
            OwnedResources = new[]
            {
                new OwnedResourceKey(default, "gsr.time.timer", RuleContractTestData.Stable(20)),
            },
        };

        Result<Unit> result = RuleInstanceContractValidator.Validate(instance);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Fact]
    public void Validate_OwnedResourceWithEmptyKind_ReturnsValidationFailed()
    {
        RuleInstanceRecord instance = RuleContractTestData.CreateInstance() with
        {
            OwnedResources = new[]
            {
                new OwnedResourceKey(RuleContractTestData.Stable(10), " ", RuleContractTestData.Stable(20)),
            },
        };

        Result<Unit> result = RuleInstanceContractValidator.Validate(instance);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Fact]
    public void Validate_OwnedResourceWithEmptyResourceId_ReturnsValidationFailed()
    {
        RuleInstanceRecord instance = RuleContractTestData.CreateInstance() with
        {
            OwnedResources = new[]
            {
                new OwnedResourceKey(RuleContractTestData.Stable(10), "gsr.time.timer", default),
            },
        };

        Result<Unit> result = RuleInstanceContractValidator.Validate(instance);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Fact]
    public void Validate_DuplicateOwnedResourceKey_ReturnsValidationFailed()
    {
        OwnedResourceKey key = new(
            RuleContractTestData.Stable(10),
            "gsr.time.timer",
            RuleContractTestData.Stable(20));
        RuleInstanceRecord instance = RuleContractTestData.CreateInstance() with
        {
            OwnedResources = new[] { key, key },
        };

        Result<Unit> result = RuleInstanceContractValidator.Validate(instance);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }
}
