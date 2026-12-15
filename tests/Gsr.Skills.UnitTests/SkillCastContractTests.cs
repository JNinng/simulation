using System.Globalization;
using Gsr.Abstractions.Commands;
using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Messages;
using Gsr.Abstractions.Numerics;
using Gsr.Abstractions.Results;
using Gsr.Abstractions.Serialization;
using Gsr.Abstractions.Transactions;
using Gsr.Domains.Skills.Contracts;
using Gsr.Events.Contracts;
using Gsr.Time.Contracts;
using Xunit;

namespace Gsr.Skills.UnitTests;

public sealed class SkillCastContractTests
{
    [Fact]
    public void CastState_EnumValues_AreFixed()
    {
        Assert.Equal(0, (byte)CastState.Requested);
        Assert.Equal(1, (byte)CastState.Validating);
        Assert.Equal(2, (byte)CastState.Windup);
        Assert.Equal(3, (byte)CastState.Channeling);
        Assert.Equal(4, (byte)CastState.Released);
        Assert.Equal(5, (byte)CastState.Recovery);
        Assert.Equal(6, (byte)CastState.Completed);
        Assert.Equal(7, (byte)CastState.Interrupted);
        Assert.Equal(8, (byte)CastState.Cancelled);
        Assert.Equal(9, (byte)CastState.Failed);
    }

    [Fact]
    public void Schemas_ConstantsAndIdentities_AreStable()
    {
        Assert.Equal(new SchemaId("gsr.skills.cast-state"), SkillCastSchemas.StateSchema);
        Assert.Equal(1, SkillCastSchemas.StateSchemaVersion);
        Assert.Equal(new SchemaId("gsr.skills.cast-phase-timer"), SkillCastSchemas.TimerPayloadSchema);
        Assert.Equal(1, SkillCastSchemas.TimerPayloadSchemaVersion);
        Assert.Equal(new TimerKindId("gsr.skills.cast-phase"), SkillCastSchemas.TimerKind);
        Assert.Equal(new SchemaId("gsr.skills.service.snapshot"), SkillCastSnapshotSchema.ServiceSchema);
        Assert.Equal(1, SkillCastSnapshotSchema.ServiceSchemaVersion);
    }

    [Fact]
    public void SkillCastEventSchemas_Constants_AreStable()
    {
        Assert.Equal("gsr.skills.cast-requested", SkillCastEventSchemas.CastRequestedTypeId);
        Assert.Equal("gsr.skills.cast-validating", SkillCastEventSchemas.CastValidatingTypeId);
        Assert.Equal("gsr.skills.cast-windup-started", SkillCastEventSchemas.CastWindupStartedTypeId);
        Assert.Equal("gsr.skills.cast-channeling-started", SkillCastEventSchemas.CastChannelingStartedTypeId);
        Assert.Equal("gsr.skills.cast-released", SkillCastEventSchemas.CastReleasedTypeId);
        Assert.Equal("gsr.skills.cast-recovery-started", SkillCastEventSchemas.CastRecoveryStartedTypeId);
        Assert.Equal("gsr.skills.cast-completed", SkillCastEventSchemas.CastCompletedTypeId);
        Assert.Equal("gsr.skills.cast-interrupted", SkillCastEventSchemas.CastInterruptedTypeId);
        Assert.Equal("gsr.skills.cast-cancelled", SkillCastEventSchemas.CastCancelledTypeId);
        Assert.Equal("gsr.skills.cast-failed", SkillCastEventSchemas.CastFailedTypeId);
        Assert.Equal("gsr.skills.resource-committed", SkillCastEventSchemas.CastResourceCommittedTypeId);
        Assert.Equal("gsr.skills.resource-released", SkillCastEventSchemas.CastResourceReleasedTypeId);
        Assert.Equal(new SchemaId("gsr.skills.cast-requested"), SkillCastEventSchemas.CastRequestedSchema);
        Assert.Equal(new SchemaId("gsr.skills.resource-released"), SkillCastEventSchemas.CastResourceReleasedSchema);
        Assert.Equal(1, SkillCastEventSchemas.CastRequestedVersion);
        Assert.Equal(1, SkillCastEventSchemas.CastResourceReleasedVersion);
    }

    [Fact]
    public void SkillCastEvents_TypeId_MatchesStableEventType()
    {
        StableId castId = SkillCastTestIds.Id(1);
        ObjectRef caster = SkillCastTestIds.Object(2);
        DefinitionRef skill = SkillCastTestIds.DefinitionRef();
        CausalityId causality = SkillCastTestIds.Causality(3);
        TimePoint due = new(SkillCastTestIds.GameDomain, 10);
        ObjectRef target = SkillCastTestIds.Object(4);
        ReservationToken token = new(SkillCastTestIds.Id(5));
        SkillReleaseConsequence consequence = SkillCastTestIds.Consequence();

        ISkillCastEvent[] events =
        {
            new CastRequested(castId, caster, skill, CastState.Requested, 1, null, 1, 1, causality, new[] { target }),
            new CastValidating(castId, caster, skill, CastState.Validating, 1, null, 2, 2, causality),
            new CastWindupStarted(castId, caster, skill, CastState.Windup, 1, due, 3, 3, causality),
            new CastChannelingStarted(castId, caster, skill, CastState.Channeling, 2, due, 4, 4, causality),
            new CastReleased(
                castId,
                caster,
                skill,
                CastState.Released,
                3,
                null,
                5,
                5,
                causality,
                new[] { target },
                consequence,
                new[] { token }),
            new CastRecoveryStarted(castId, caster, skill, CastState.Recovery, 3, due, 6, 6, causality),
            new CastCompleted(castId, caster, skill, CastState.Completed, 4, null, 7, 7, causality),
            new CastInterrupted(castId, caster, skill, CastState.Interrupted, 4, null, 8, 8, causality, "stop"),
            new CastCancelled(castId, caster, skill, CastState.Cancelled, 4, null, 9, 9, causality, "stop"),
            new CastFailed(castId, caster, skill, CastState.Failed, 4, null, 10, 10, causality, "stop"),
            new CastResourceCommitted(
                castId,
                caster,
                skill,
                CastState.Released,
                3,
                null,
                11,
                5,
                causality,
                new SkillResourceKindId("mana"),
                Fixed64.FromInt64(2),
                token),
            new CastResourceReleased(
                castId,
                caster,
                skill,
                CastState.Cancelled,
                4,
                null,
                12,
                6,
                causality,
                new SkillResourceKindId("mana"),
                Fixed64.FromInt64(2),
                token,
                "stop"),
        };

        Assert.Equal(new EventTypeId("gsr.skills.cast-requested"), events[0].TypeId);
        Assert.Equal(new EventTypeId("gsr.skills.cast-validating"), events[1].TypeId);
        Assert.Equal(new EventTypeId("gsr.skills.cast-windup-started"), events[2].TypeId);
        Assert.Equal(new EventTypeId("gsr.skills.cast-channeling-started"), events[3].TypeId);
        Assert.Equal(new EventTypeId("gsr.skills.cast-released"), events[4].TypeId);
        Assert.Equal(new EventTypeId("gsr.skills.cast-recovery-started"), events[5].TypeId);
        Assert.Equal(new EventTypeId("gsr.skills.cast-completed"), events[6].TypeId);
        Assert.Equal(new EventTypeId("gsr.skills.cast-interrupted"), events[7].TypeId);
        Assert.Equal(new EventTypeId("gsr.skills.cast-cancelled"), events[8].TypeId);
        Assert.Equal(new EventTypeId("gsr.skills.cast-failed"), events[9].TypeId);
        Assert.Equal(new EventTypeId("gsr.skills.resource-committed"), events[10].TypeId);
        Assert.Equal(new EventTypeId("gsr.skills.resource-released"), events[11].TypeId);
    }

    [Fact]
    public void CastRequest_ConstructorAndWith_DefensivelyCopyTargets()
    {
        ObjectRef first = SkillCastTestIds.Object(10);
        ObjectRef second = SkillCastTestIds.Object(11);
        ObjectRef replacement = SkillCastTestIds.Object(12);
        ObjectRef[] sourceTargets = { first, second };
        CastRequest request = new(
            SkillCastTestIds.Object(1),
            SkillCastTestIds.DefinitionRef(),
            sourceTargets,
            SkillCastTestIds.Causality(2));

        sourceTargets[0] = replacement;
        ObjectRef[] withTargets = { second };
        CastRequest updated = request with { Targets = withTargets };
        withTargets[0] = replacement;

        Assert.Equal(new[] { first, second }, request.Targets.ToArray());
        Assert.Equal(new[] { second }, updated.Targets.ToArray());
        Assert.Equal(new[] { first, second }, request.Targets.ToArray());
    }

    [Fact]
    public void CastRequest_Equality_ComparesTargetContent()
    {
        ObjectRef caster = SkillCastTestIds.Object(1);
        DefinitionRef skill = SkillCastTestIds.DefinitionRef();
        CausalityId causality = SkillCastTestIds.Causality(2);
        CastRequest left = new(caster, skill, new[] { SkillCastTestIds.Object(10) }, causality);
        CastRequest right = new(caster, skill, new[] { SkillCastTestIds.Object(10) }, causality);

        Assert.Equal(left, right);
        Assert.Equal(left.GetHashCode(), right.GetHashCode());
    }

    [Fact]
    public void CastInstance_ConstructorAndWith_DefensivelyCopyCollectionsAndPayload()
    {
        ObjectRef target = SkillCastTestIds.Object(10);
        ReservationToken token = new(SkillCastTestIds.Id(11));
        byte[] payload = { 1, 2, 3 };
        ObjectRef[] targets = { target };
        ReservationToken[] tokens = { token };
        CastInstance instance = new(
            SkillCastTestIds.Id(1),
            SkillCastTestIds.Object(2),
            SkillCastTestIds.DefinitionRef(),
            targets,
            CastState.Windup,
            1,
            1,
            new TimePoint(SkillCastTestIds.GameDomain, 10),
            tokens,
            1,
            payload);

        targets[0] = SkillCastTestIds.Object(99);
        tokens[0] = new ReservationToken(SkillCastTestIds.Id(99));
        payload[0] = 42;

        Assert.Equal(new[] { target }, instance.TargetSnapshot.ToArray());
        Assert.Equal(new[] { token }, instance.ResourceReservations.ToArray());
        Assert.Equal(new byte[] { 1, 2, 3 }, instance.StatePayload.ToArray());

        ObjectRef replacementTarget = SkillCastTestIds.Object(50);
        ReservationToken replacementToken = new(SkillCastTestIds.Id(51));
        byte[] replacementPayload = { 9, 8 };
        ObjectRef[] withTargets = { replacementTarget };
        ReservationToken[] withTokens = { replacementToken };
        CastInstance updated = instance with
        {
            TargetSnapshot = withTargets,
            ResourceReservations = withTokens,
            StatePayload = replacementPayload,
        };
        withTargets[0] = target;
        withTokens[0] = token;
        replacementPayload[0] = 77;

        Assert.Equal(new[] { replacementTarget }, updated.TargetSnapshot.ToArray());
        Assert.Equal(new[] { replacementToken }, updated.ResourceReservations.ToArray());
        Assert.Equal(new byte[] { 9, 8 }, updated.StatePayload.ToArray());
        Assert.Equal(new[] { target }, instance.TargetSnapshot.ToArray());
    }

    [Fact]
    public void CastInstance_Equality_ComparesPayloadAndCollectionsByContent()
    {
        CastInstance left = new(
            SkillCastTestIds.Id(1),
            SkillCastTestIds.Object(2),
            SkillCastTestIds.DefinitionRef(),
            new[] { SkillCastTestIds.Object(10) },
            CastState.Windup,
            1,
            1,
            new TimePoint(SkillCastTestIds.GameDomain, 10),
            new[] { new ReservationToken(SkillCastTestIds.Id(11)) },
            1,
            new byte[] { 1, 2, 3 });
        CastInstance right = left with
        {
            TargetSnapshot = new[] { SkillCastTestIds.Object(10) },
            ResourceReservations = new[] { new ReservationToken(SkillCastTestIds.Id(11)) },
            StatePayload = new byte[] { 1, 2, 3 },
        };

        Assert.Equal(left, right);
        Assert.Equal(left.GetHashCode(), right.GetHashCode());
    }

    [Fact]
    public void SkillReleaseConsequence_ConstructorAndWith_DefensivelyCopyPayload()
    {
        byte[] payload = { 4, 5, 6 };
        SkillReleaseConsequence consequence = new("test.release", new SchemaId("gsr.test.release"), 1, payload);
        payload[0] = 99;
        Assert.Equal(new byte[] { 4, 5, 6 }, consequence.Payload.ToArray());

        byte[] replacement = { 7 };
        SkillReleaseConsequence updated = consequence with { Payload = replacement };
        replacement[0] = 88;
        Assert.Equal(new byte[] { 7 }, updated.Payload.ToArray());
        Assert.Equal(new byte[] { 4, 5, 6 }, consequence.Payload.ToArray());
    }

    [Fact]
    public void SkillCastStatePayloadCodec_Encode_ProducesDeterministicFixedLayout()
    {
        SkillCastStatePayload payload = new(
            new StableId(0x0102030405060708UL, 0x1112131415161718UL),
            CastState.Channeling,
            7,
            ResourcesCommitted: true,
            ResourcesReleased: false,
            ReservationCount: 2);

        ReadOnlyMemory<byte> encoded = SkillCastStatePayloadCodec.Encode(payload);

        byte[] expected =
        {
            0x08, 0x07, 0x06, 0x05, 0x04, 0x03, 0x02, 0x01,
            0x18, 0x17, 0x16, 0x15, 0x14, 0x13, 0x12, 0x11,
            0x03,
            0x01,
            0x00, 0x00,
            0x02, 0x00, 0x00, 0x00,
            0x07, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00,
        };
        Assert.Equal(expected, encoded.ToArray());
    }

    [Fact]
    public void SkillCastStatePayloadCodec_DecodeRoundTrip_PreservesAllFields()
    {
        SkillCastStatePayload payload = new(
            SkillCastTestIds.Id(3),
            CastState.Recovery,
            12,
            ResourcesCommitted: true,
            ResourcesReleased: false,
            ReservationCount: 3);
        ReadOnlyMemory<byte> encoded = SkillCastStatePayloadCodec.Encode(payload);

        Result<SkillCastStatePayload> decoded = SkillCastStatePayloadCodec.Decode(
            encoded,
            SkillCastSchemas.StateSchemaVersion);

        Assert.True(decoded.IsSuccess, decoded.Error.Message);
        Assert.Equal(payload, decoded.Value);
    }

    [Fact]
    public void SkillCastStatePayloadCodec_DecodeUnsupportedVersion_ReturnsSchemaMismatch()
    {
        ReadOnlyMemory<byte> encoded = SkillCastStatePayloadCodec.Encode(new SkillCastStatePayload(
            SkillCastTestIds.Id(3),
            CastState.Windup,
            1,
            false,
            false,
            0));

        Result<SkillCastStatePayload> decoded = SkillCastStatePayloadCodec.Decode(encoded, 2);

        Assert.False(decoded.IsSuccess);
        Assert.Equal(ErrorCode.SchemaMismatch, decoded.Error.Code);
    }

    [Fact]
    public void SkillCastStatePayloadCodec_DecodeWrongLength_ReturnsCorruptData()
    {
        Result<SkillCastStatePayload> decoded = SkillCastStatePayloadCodec.Decode(
            new byte[31],
            SkillCastSchemas.StateSchemaVersion);

        Assert.False(decoded.IsSuccess);
        Assert.Equal(ErrorCode.CorruptData, decoded.Error.Code);
    }

    [Fact]
    public void SkillCastStatePayloadCodec_DecodeNonZeroReservedOrUnknownFlags_ReturnsCorruptData()
    {
        byte[] reserved = new byte[SkillCastStatePayloadCodec.EncodedLength];
        reserved[18] = 1;
        Result<SkillCastStatePayload> reservedResult = SkillCastStatePayloadCodec.Decode(
            reserved,
            SkillCastSchemas.StateSchemaVersion);

        byte[] flags = new byte[SkillCastStatePayloadCodec.EncodedLength];
        flags[17] = 0x80;
        Result<SkillCastStatePayload> flagsResult = SkillCastStatePayloadCodec.Decode(
            flags,
            SkillCastSchemas.StateSchemaVersion);

        Assert.Equal(ErrorCode.CorruptData, reservedResult.Error.Code);
        Assert.Equal(ErrorCode.CorruptData, flagsResult.Error.Code);
    }

    [Fact]
    public void SkillCastTimerPayloadCodec_Encode_ProducesDeterministicFixedLayout()
    {
        SkillCastTimerPayload payload = new(
            new StableId(0x0102030405060708UL, 0x1112131415161718UL),
            5,
            CastState.Windup);

        ReadOnlyMemory<byte> encoded = SkillCastTimerPayloadCodec.Encode(payload);

        byte[] expected =
        {
            0x08, 0x07, 0x06, 0x05, 0x04, 0x03, 0x02, 0x01,
            0x18, 0x17, 0x16, 0x15, 0x14, 0x13, 0x12, 0x11,
            0x05, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00,
            0x02,
            0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00,
        };
        Assert.Equal(expected, encoded.ToArray());
    }

    [Fact]
    public void SkillCastTimerPayloadCodec_DecodeRoundTrip_PreservesAllFields()
    {
        SkillCastTimerPayload payload = new(SkillCastTestIds.Id(4), 9, CastState.Recovery);
        ReadOnlyMemory<byte> encoded = SkillCastTimerPayloadCodec.Encode(payload);

        Result<SkillCastTimerPayload> decoded = SkillCastTimerPayloadCodec.Decode(
            encoded,
            SkillCastSchemas.TimerPayloadSchemaVersion);

        Assert.True(decoded.IsSuccess, decoded.Error.Message);
        Assert.Equal(payload, decoded.Value);
    }

    [Fact]
    public void SkillCastTimerPayloadCodec_DecodeInvalidVersionOrReservedBytes_ReturnsExpectedError()
    {
        SkillCastTimerPayload payload = new(SkillCastTestIds.Id(4), 9, CastState.Windup);
        ReadOnlyMemory<byte> encoded = SkillCastTimerPayloadCodec.Encode(payload);
        byte[] corrupt = encoded.ToArray();
        corrupt[25] = 1;

        Result<SkillCastTimerPayload> versionResult = SkillCastTimerPayloadCodec.Decode(encoded, 9);
        Result<SkillCastTimerPayload> reservedResult = SkillCastTimerPayloadCodec.Decode(
            corrupt,
            SkillCastSchemas.TimerPayloadSchemaVersion);

        Assert.Equal(ErrorCode.SchemaMismatch, versionResult.Error.Code);
        Assert.Equal(ErrorCode.CorruptData, reservedResult.Error.Code);
    }

    [Fact]
    public void SkillCastTransitionRules_AllStatePairs_MatchFixedTransitionMatrix()
    {
        HashSet<(CastState From, CastState To)> allowed = new()
        {
            (CastState.Requested, CastState.Validating),
            (CastState.Requested, CastState.Interrupted),
            (CastState.Requested, CastState.Cancelled),
            (CastState.Requested, CastState.Failed),
            (CastState.Validating, CastState.Windup),
            (CastState.Validating, CastState.Channeling),
            (CastState.Validating, CastState.Released),
            (CastState.Validating, CastState.Interrupted),
            (CastState.Validating, CastState.Cancelled),
            (CastState.Validating, CastState.Failed),
            (CastState.Windup, CastState.Channeling),
            (CastState.Windup, CastState.Released),
            (CastState.Windup, CastState.Interrupted),
            (CastState.Windup, CastState.Cancelled),
            (CastState.Windup, CastState.Failed),
            (CastState.Channeling, CastState.Released),
            (CastState.Channeling, CastState.Interrupted),
            (CastState.Channeling, CastState.Cancelled),
            (CastState.Channeling, CastState.Failed),
            (CastState.Released, CastState.Recovery),
            (CastState.Released, CastState.Completed),
            (CastState.Recovery, CastState.Completed),
            (CastState.Recovery, CastState.Interrupted),
            (CastState.Recovery, CastState.Failed),
        };

        for (int from = 0; from <= 9; from++)
        {
            for (int to = 0; to <= 9; to++)
            {
                CastState fromState = (CastState)from;
                CastState toState = (CastState)to;
                bool expected = allowed.Contains((fromState, toState));
                Assert.Equal(expected, SkillCastTransitionRules.IsAllowedTransition(fromState, toState));
                Result<Unit> validation = SkillCastTransitionRules.ValidateTransition(fromState, toState);
                Assert.Equal(expected, validation.IsSuccess);
                if (!expected)
                {
                    Assert.Equal(ErrorCode.InvalidState, validation.Error.Code);
                }
            }
        }
    }

    [Fact]
    public void SkillCastTransitionRules_UndefinedState_ReturnsInvalidState()
    {
        Result<Unit> result = SkillCastTransitionRules.ValidateTransition(CastState.Windup, (CastState)42);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.InvalidState, result.Error.Code);
        Assert.False(SkillCastTransitionRules.IsDefined((CastState)42));
        Assert.False(SkillCastTransitionRules.IsAllowedTransition(CastState.Windup, (CastState)42));
    }

    [Fact]
    public void SkillCastTransitionRules_TerminalStates_RejectEveryOutgoingTransition()
    {
        CastState[] terminalStates =
        {
            CastState.Completed,
            CastState.Interrupted,
            CastState.Cancelled,
            CastState.Failed,
        };
        for (int terminalIndex = 0; terminalIndex < terminalStates.Length; terminalIndex++)
        {
            CastState terminal = terminalStates[terminalIndex];
            Assert.True(SkillCastTransitionRules.IsTerminal(terminal));
            for (int to = 0; to <= 9; to++)
            {
                Result<Unit> result = SkillCastTransitionRules.ValidateTransition(terminal, (CastState)to);
                Assert.False(result.IsSuccess);
                Assert.Equal(ErrorCode.InvalidState, result.Error.Code);
            }
        }
    }

    [Fact]
    public void SkillCastTransitionRules_CommandPolicies_MatchFixedStateMatrix()
    {
        CastState[] cancellable =
        {
            CastState.Requested,
            CastState.Validating,
            CastState.Windup,
            CastState.Channeling,
        };
        CastState[] interruptible =
        {
            CastState.Requested,
            CastState.Validating,
            CastState.Windup,
            CastState.Channeling,
            CastState.Recovery,
        };
        CastState[] failable =
        {
            CastState.Requested,
            CastState.Validating,
            CastState.Windup,
            CastState.Channeling,
            CastState.Recovery,
        };

        for (int from = 0; from <= 9; from++)
        {
            CastState state = (CastState)from;
            Assert.Equal(cancellable.Contains(state), SkillCastTransitionRules.CanCancel(state));
            Assert.Equal(interruptible.Contains(state), SkillCastTransitionRules.CanInterrupt(state));
            Assert.Equal(failable.Contains(state), SkillCastTransitionRules.CanFail(state));
        }
    }

    [Fact]
    public void CastEventList_TypeId_IsStableWhenCreatedThroughInterface()
    {
        IGameEvent eventValue = new CastValidating(
            SkillCastTestIds.Id(1),
            SkillCastTestIds.Object(2),
            SkillCastTestIds.DefinitionRef(),
            CastState.Validating,
            1,
            null,
            2,
            2,
            SkillCastTestIds.Causality(3));

        Assert.Equal(new EventTypeId("gsr.skills.cast-validating"), eventValue.TypeId);
    }
}
