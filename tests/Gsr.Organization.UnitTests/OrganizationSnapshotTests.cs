using System.Reflection;
using Gsr.Abstractions.Commands;
using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Messages;
using Gsr.Abstractions.Numerics;
using Gsr.Abstractions.Results;
using Gsr.Abstractions.Serialization;
using Gsr.Attributes.Contracts;
using Gsr.Domains.Organization.Contracts;
using Gsr.Events.Contracts;
using Gsr.Persistence.Contracts;
using Gsr.Relations.Contracts;
using Gsr.Runtime.Commands;
using Xunit;

namespace Gsr.Organization.UnitTests;

public sealed class OrganizationSnapshotTests
{
    [Fact]
    public void Capture_ValidState_ProducesDeterministicRequiredChunkWithOrganizationState()
    {
        OrganizationFixture fixture = new(withModifiers: true);
        fixture.TimeProvider.Now = new TimePoint(OrganizationTestSupport.ClockDomain, 250);
        ObjectRef organization = OrganizationTestSupport.Organization();
        ObjectRef founder = OrganizationTestSupport.Member(2);
        ObjectRef member = OrganizationTestSupport.Member(3);
        AssertAcceptedCreate(fixture, organization, founder);
        EnsureAccepted(fixture.Handler.Handle(
            OrganizationTestSupport.JoinCommand(organization, member, 1, 10),
            OrganizationTestSupport.Context()));
        SnapshotContext context = OrganizationTestSupport.SnapshotContext(tick: 12, generation: 3);

        IReadOnlyList<SnapshotChunk> chunks = fixture.Participant.Capture(in context);
        IReadOnlyList<SnapshotChunk> secondChunks = fixture.Participant.Capture(in context);

        Assert.Equal("gsr.organization", fixture.Participant.ParticipantId);
        Assert.Equal(500, fixture.Participant.CaptureOrder);
        SnapshotChunk chunk = Assert.Single(chunks);
        SnapshotChunk second = Assert.Single(secondChunks);
        Assert.Equal(OrganizationSnapshotSchema.ChunkId, chunk.ChunkId);
        Assert.Equal(OrganizationSnapshotSchema.Schema, chunk.Schema);
        Assert.Equal(OrganizationSnapshotSchema.SchemaVersion, chunk.SchemaVersion);
        Assert.Equal(OrganizationSnapshotSchema.OwnerModuleIdValue, chunk.OwnerModuleId);
        Assert.True(chunk.Required);
        Assert.NotEmpty(chunk.Payload.ToArray());
        Assert.True(OrganizationSnapshotSchema.MatchesChecksum(chunk.Payload.Span, chunk.Checksum));
        Assert.Equal(chunk.Payload.ToArray(), second.Payload.ToArray());
        Assert.Equal(chunk.Checksum, second.Checksum);

        Result<OrganizationStoreSnapshot> decoded = OrganizationStoreSnapshotCodec.Decode(chunk.Payload);
        Assert.True(decoded.IsSuccess, decoded.Error.Message);
        OrganizationStoreSnapshot snapshot = decoded.Value;
        Assert.Equal(OrganizationTestSupport.World, snapshot.World);
        Assert.Equal(OrganizationSnapshotSchema.Schema, snapshot.Schema);
        Assert.Equal(OrganizationSnapshotSchema.SchemaVersion, snapshot.SchemaVersion);
        OrganizationRecordSnapshot record = Assert.Single(snapshot.Organizations);
        Assert.Equal(organization, record.Organization);
        Assert.Equal(fixture.Policy, record.Policy);
        Assert.Equal(OrganizationState.Active, record.State);
        Assert.Equal(2, record.Version);
        Assert.Equal(fixture.Policy.StateSchema, record.StateSchema);
        Assert.Equal(fixture.Policy.StateSchemaVersion, record.StateSchemaVersion);
        Assert.True(record.StatePayload.IsEmpty);
        Assert.Null(record.PlannedTerminalState);
        Assert.False(record.ScopeCleaned);
        ModifierRecord modifier = Assert.Single(record.OwnedModifiers);
        AttributeKey key = new(organization, new AttributeId(OrganizationTestSupport.AttributeValue));
        Assert.Equal(Assert.Single(fixture.ModifierStore.GetFor(key)).Id, modifier.Id);
        Assert.Null(record.Diagnostic);
        Assert.Equal(2, snapshot.IdempotencyRecords.Count);
        Assert.Equal(
            [OrganizationCommandKind.Create, OrganizationCommandKind.JoinMember],
            snapshot.IdempotencyRecords.Select(entry => entry.Kind).ToArray());
        Assert.Equal(2, snapshot.PendingEvents.Count);
        Assert.Equal(new uint[] { 0U, 1U }, snapshot.PendingEvents.Select(envelope => envelope.Sequence).ToArray());
        Assert.Equal(2U, snapshot.NextEventSequence);
    }

    [Fact]
    public void SnapshotTypes_DoNotExposeRelationAdjacencyTables()
    {
        Type[] snapshotTypes = [typeof(OrganizationStoreSnapshot), typeof(OrganizationRecordSnapshot)];

        foreach (Type snapshotType in snapshotTypes)
        {
            foreach (PropertyInfo property in snapshotType.GetProperties(BindingFlags.Public | BindingFlags.Instance))
            {
                string typeName = property.PropertyType.FullName ?? property.PropertyType.Name;
                Assert.DoesNotContain("RelationEdge", typeName, StringComparison.Ordinal);
                Assert.DoesNotContain("RelationGraph", typeName, StringComparison.Ordinal);
            }
        }

        OrganizationFixture source = new();
        ObjectRef organization = OrganizationTestSupport.Organization();
        AssertAcceptedCreate(source, organization, OrganizationTestSupport.Member(2));
        EnsureAccepted(source.Handler.Handle(
            OrganizationTestSupport.JoinCommand(organization, OrganizationTestSupport.Member(3), 1, 10),
            OrganizationTestSupport.Context()));
        SnapshotContext context = OrganizationTestSupport.SnapshotContext();
        SnapshotChunk chunk = Assert.Single(source.Participant.Capture(in context));

        RelationService freshRelations = new(source.Registry);
        OrganizationFixture target = CreateRestoreTarget(source, freshRelations, withScopePort: false);
        RestoreIdentityDirectory identities = new(source.World);
        Result<Unit> primary = target.Participant.RestorePrimary(in context, new[] { chunk }, identities);
        Assert.True(primary.IsSuccess, primary.Error.Message);
        Result<Unit> references = target.Participant.RestoreReferences(in context, identities);
        Assert.True(references.IsSuccess, references.Error.Message);
        Result<Unit> validated = target.Participant.ValidateRestored(in context);
        Assert.True(validated.IsSuccess, validated.Error.Message);
        Assert.Empty(target.InnerRelations.QueryOutgoing(organization, OrganizationTestSupport.MembershipRelation));
        Assert.Equal(2, source.InnerRelations.QueryOutgoing(organization, OrganizationTestSupport.MembershipRelation).Count);
    }

    [Fact]
    public void Restore_ValidSnapshotWithRestoredRelations_ContinuesIdentically()
    {
        OrganizationFixture source = new(withModifiers: true, withScopePort: false);
        source.TimeProvider.Now = new TimePoint(OrganizationTestSupport.ClockDomain, 300);
        ObjectRef organization = OrganizationTestSupport.Organization();
        ObjectRef founder = OrganizationTestSupport.Member(2);
        ObjectRef memberA = OrganizationTestSupport.Member(3);
        ObjectRef memberB = OrganizationTestSupport.Member(4);
        CreateOrganizationCommand create = OrganizationTestSupport.CreateCommand(
            organization,
            source.Definition,
            founder,
            1);
        EnsureAccepted(source.Handler.Handle(in create, OrganizationTestSupport.Context()));
        JoinOrganizationMemberCommand joinA = OrganizationTestSupport.JoinCommand(organization, memberA, 1, 10);
        EnsureAccepted(source.Handler.Handle(in joinA, OrganizationTestSupport.Context()));
        _ = source.Handler.DrainCommittedEvents();
        SnapshotContext context = OrganizationTestSupport.SnapshotContext(tick: 20, generation: 4);
        SnapshotChunk chunk = Assert.Single(source.Participant.Capture(in context));
        RelationService restoredRelations = RestoreRelations(source);
        OrganizationFixture target = CreateRestoreTarget(source, restoredRelations, withScopePort: false);
        target.TimeProvider.Now = source.TimeProvider.Now;
        RestoreIdentityDirectory identities = new(source.World);

        Result<Unit> primary = target.Participant.RestorePrimary(in context, new[] { chunk }, identities);
        Assert.True(primary.IsSuccess, primary.Error.Message);
        Result<Unit> references = target.Participant.RestoreReferences(in context, identities);
        Assert.True(references.IsSuccess, references.Error.Message);
        Result<Unit> validated = target.Participant.ValidateRestored(in context);
        Assert.True(validated.IsSuccess, validated.Error.Message);
        Assert.Equal(source.Handler.Get(organization).Value, target.Handler.Get(organization).Value);
        Assert.Equal(source.Handler.GetPolicy(organization).Value, target.Handler.GetPolicy(organization).Value);
        AttributeKey key = new(organization, new AttributeId(OrganizationTestSupport.AttributeValue));
        Assert.Equal(source.ModifierStore.GetFor(key), target.ModifierStore.GetFor(key));
        Assert.Equal(
            source.InnerRelations.QueryOutgoing(organization, OrganizationTestSupport.MembershipRelation),
            target.InnerRelations.QueryOutgoing(organization, OrganizationTestSupport.MembershipRelation));
        Assert.Equal(
            Assert.Single(source.Participant.Capture(in context)).Payload.ToArray(),
            Assert.Single(target.Participant.Capture(in context)).Payload.ToArray());

        CommandResult replayJoin = target.Handler.Handle(in joinA, OrganizationTestSupport.Context());
        OrganizationTestSupport.AssertAccepted(replayJoin);
        Assert.Equal(2, replayJoin.NewVersion);
        Assert.Single(replayJoin.Events);
        Assert.Equal(
            2,
            target.InnerRelations.QueryOutgoing(organization, OrganizationTestSupport.MembershipRelation).Count);

        DefinitionRef policyDefB = OrganizationTestSupport.Definition("snapshot-policy-b", "hash-snapshot-b");
        OrganizationPolicy policyB = OrganizationTestSupport.Policy(policyDefB, maximumMembers: 10);
        Assert.True(source.Handler.RegisterPolicy(policyB).IsSuccess);
        Assert.True(source.DefinitionProvider.Add(policyDefB).IsSuccess);
        Assert.True(target.Handler.RegisterPolicy(policyB).IsSuccess);
        Assert.True(target.DefinitionProvider.Add(policyDefB).IsSuccess);
        source.TimeProvider.Now = new TimePoint(OrganizationTestSupport.ClockDomain, 400);
        target.TimeProvider.Now = source.TimeProvider.Now;

        SetOrganizationPolicyCommand setPolicy = OrganizationTestSupport.SetPolicyCommand(
            organization,
            policyDefB,
            2,
            30);
        AssertCommandsMatch(
            source.Handler.Handle(in setPolicy, OrganizationTestSupport.Context(tick: 21)),
            target.Handler.Handle(in setPolicy, OrganizationTestSupport.Context(tick: 21)));
        JoinOrganizationMemberCommand joinB = OrganizationTestSupport.JoinCommand(organization, memberB, 3, 31);
        AssertCommandsMatch(
            source.Handler.Handle(in joinB, OrganizationTestSupport.Context(tick: 22)),
            target.Handler.Handle(in joinB, OrganizationTestSupport.Context(tick: 22)));
        RemoveOrganizationMemberCommand removeA = OrganizationTestSupport.RemoveCommand(organization, memberA, 4, 32);
        AssertCommandsMatch(
            source.Handler.Handle(in removeA, OrganizationTestSupport.Context(tick: 23)),
            target.Handler.Handle(in removeA, OrganizationTestSupport.Context(tick: 23)));
        DissolveOrganizationCommand dissolve = OrganizationTestSupport.DissolveCommand(organization, 5, 33);
        AssertCommandsMatch(
            source.Handler.Handle(in dissolve, OrganizationTestSupport.Context(tick: 24)),
            target.Handler.Handle(in dissolve, OrganizationTestSupport.Context(tick: 24)));

        Assert.Equal(source.Handler.Get(organization).Value, target.Handler.Get(organization).Value);
        Assert.Equal(OrganizationState.Dissolved, source.Handler.Get(organization).Value.State);
        Assert.Equal(source.Handler.GetPolicy(organization).Value, target.Handler.GetPolicy(organization).Value);
        Assert.Empty(source.ModifierStore.GetFor(key));
        Assert.Empty(target.ModifierStore.GetFor(key));
        Assert.Empty(target.InnerRelations.QueryOutgoing(organization, OrganizationTestSupport.MembershipRelation));
    }

    [Fact]
    public void Restore_WithNonEmptyStatePayload_PreservesPayloadAndEnforcesSchemaChangePolicy()
    {
        OrganizationFixture source = new();
        ObjectRef organization = OrganizationTestSupport.Organization();
        byte[] payload = [1, 2, 3];
        OrganizationRecordSnapshot record = new(
            organization,
            source.Policy,
            OrganizationState.Active,
            1,
            source.Policy.StateSchema,
            source.Policy.StateSchemaVersion,
            new ReadOnlyMemory<byte>(payload),
            null,
            false,
            Array.AsReadOnly(Array.Empty<ModifierRecord>()),
            null);
        OrganizationStoreSnapshot snapshot = new(
            source.World,
            OrganizationSnapshotSchema.Schema,
            OrganizationSnapshotSchema.SchemaVersion,
            Array.AsReadOnly(new[] { record }),
            Array.AsReadOnly(Array.Empty<OrganizationIdempotencyRecord>()),
            Array.AsReadOnly(Array.Empty<EventEnvelope>()),
            0);
        SnapshotChunk chunk = BuildChunk(snapshot);
        OrganizationFixture target = new();
        SnapshotContext context = OrganizationTestSupport.SnapshotContext();
        RestoreIdentityDirectory identities = new(target.World);
        Assert.True(target.Participant.RestorePrimary(in context, new[] { chunk }, identities).IsSuccess);
        Assert.True(target.Participant.RestoreReferences(in context, identities).IsSuccess);
        Assert.True(target.Participant.ValidateRestored(in context).IsSuccess);

        Result<OrganizationSnapshot> restored = target.Handler.Get(organization);
        Assert.True(restored.IsSuccess);
        Assert.Equal(payload, restored.Value.StatePayload.ToArray());

        DefinitionRef sameSchemaDefinition = OrganizationTestSupport.Definition(
            "payload-same-schema",
            "hash-same-schema");
        OrganizationPolicy sameSchemaPolicy = OrganizationTestSupport.Policy(
            sameSchemaDefinition,
            maximumMembers: 5,
            stateSchema: source.Policy.StateSchema.Value,
            stateSchemaVersion: source.Policy.StateSchemaVersion);
        Assert.True(target.Handler.RegisterPolicy(sameSchemaPolicy).IsSuccess);
        Assert.True(target.DefinitionProvider.Add(sameSchemaDefinition).IsSuccess);
        SetOrganizationPolicyCommand validChange = OrganizationTestSupport.SetPolicyCommand(
            organization,
            sameSchemaDefinition,
            1,
            30);
        CommandResult changed = target.Handler.Handle(in validChange, OrganizationTestSupport.Context());
        OrganizationTestSupport.AssertAccepted(changed);
        Result<OrganizationSnapshot> afterPolicy = target.Handler.Get(organization);
        Assert.Equal(2, afterPolicy.Value.Version);
        Assert.Equal(payload, afterPolicy.Value.StatePayload.ToArray());

        DefinitionRef newSchemaDefinition = OrganizationTestSupport.Definition(
            "payload-new-schema",
            "hash-new-schema");
        OrganizationPolicy newSchemaPolicy = OrganizationTestSupport.Policy(
            newSchemaDefinition,
            stateSchema: "gsr.organization.state.v2",
            stateSchemaVersion: 2);
        Assert.True(target.Handler.RegisterPolicy(newSchemaPolicy).IsSuccess);
        Assert.True(target.DefinitionProvider.Add(newSchemaDefinition).IsSuccess);
        SetOrganizationPolicyCommand blocked = OrganizationTestSupport.SetPolicyCommand(
            organization,
            newSchemaDefinition,
            2,
            31);
        CommandResult result = target.Handler.Handle(in blocked, OrganizationTestSupport.Context());

        OrganizationTestSupport.AssertRejected(
            result,
            ErrorCode.DomainRejected,
            OrganizationErrorReasons.StateSchemaChangeWithPayloadNotAllowed);
        Assert.Equal(2, target.Handler.Get(organization).Value.Version);
        Assert.Equal(sameSchemaPolicy, target.Handler.GetPolicy(organization).Value);
    }

    [Fact]
    public void Restore_CorruptChecksum_RejectedAndTargetStateUnchanged()
    {
        OrganizationFixture source = new();
        SnapshotChunk valid = CaptureAfterCreate(source, out ObjectRef sourceOrganization);
        OrganizationFixture target = new();
        ObjectRef targetOrganization = OrganizationTestSupport.Organization(50);
        AssertAcceptedCreate(target, targetOrganization, OrganizationTestSupport.Member(51));
        SnapshotChunk corrupted = valid with { Checksum = "sha256:" + new string('0', 64) };
        SnapshotContext context = OrganizationTestSupport.SnapshotContext();
        RestoreIdentityDirectory identities = new(target.World);
        OrganizationSnapshot baseline = target.Handler.Get(targetOrganization).Value;

        Result<Unit> result = target.Participant.RestorePrimary(in context, new[] { corrupted }, identities);

        OrganizationTestSupport.AssertFailure(
            result,
            ErrorCode.CorruptData,
            OrganizationErrorReasons.SnapshotChecksumMismatch);
        Assert.Equal(baseline, target.Handler.Get(targetOrganization).Value);
        Assert.Single(target.InnerRelations.QueryOutgoing(targetOrganization, OrganizationTestSupport.MembershipRelation));
        Assert.Single(source.InnerRelations.QueryOutgoing(sourceOrganization, OrganizationTestSupport.MembershipRelation));
    }

    [Fact]
    public void Restore_TamperedPayloadWithValidChecksum_RejectedAndTargetStateUnchanged()
    {
        OrganizationFixture source = new();
        SnapshotChunk valid = CaptureAfterCreate(source, out _);
        OrganizationFixture target = new();
        ObjectRef targetOrganization = OrganizationTestSupport.Organization(50);
        AssertAcceptedCreate(target, targetOrganization, OrganizationTestSupport.Member(51));
        OrganizationSnapshot baseline = target.Handler.Get(targetOrganization).Value;
        byte[] tampered = valid.Payload.ToArray().Concat(new byte[] { 0 }).ToArray();
        SnapshotChunk chunk = valid with
        {
            Payload = new ReadOnlyMemory<byte>(tampered),
            Checksum = OrganizationSnapshotSchema.ComputeChecksum(tampered),
        };
        SnapshotContext context = OrganizationTestSupport.SnapshotContext();
        RestoreIdentityDirectory identities = new(target.World);

        Result<Unit> result = target.Participant.RestorePrimary(in context, new[] { chunk }, identities);

        OrganizationTestSupport.AssertFailure(result, ErrorCode.CorruptData, OrganizationErrorReasons.InvalidSnapshot);
        Assert.Equal(baseline, target.Handler.Get(targetOrganization).Value);
    }

    [Fact]
    public void Restore_UnknownSchema_ReturnsSchemaMismatchAndTargetStateUnchanged()
    {
        OrganizationFixture source = new();
        SnapshotChunk valid = CaptureAfterCreate(source, out _);
        OrganizationFixture target = new();
        ObjectRef targetOrganization = OrganizationTestSupport.Organization(50);
        AssertAcceptedCreate(target, targetOrganization, OrganizationTestSupport.Member(51));
        OrganizationSnapshot baseline = target.Handler.Get(targetOrganization).Value;
        SnapshotChunk chunk = valid with { Schema = new SchemaId("gsr.organization.unknown") };
        SnapshotContext context = OrganizationTestSupport.SnapshotContext();
        RestoreIdentityDirectory identities = new(target.World);

        Result<Unit> result = target.Participant.RestorePrimary(in context, new[] { chunk }, identities);

        OrganizationTestSupport.AssertFailure(
            result,
            ErrorCode.SchemaMismatch,
            OrganizationErrorReasons.SnapshotSchemaMismatch);
        Assert.Equal(baseline, target.Handler.Get(targetOrganization).Value);
    }

    [Fact]
    public void Restore_UnsupportedSchemaVersion_ReturnsSchemaMismatch()
    {
        OrganizationFixture source = new();
        SnapshotChunk valid = CaptureAfterCreate(source, out _);
        OrganizationFixture target = new();
        SnapshotChunk chunk = valid with { SchemaVersion = 2 };
        SnapshotContext context = OrganizationTestSupport.SnapshotContext();
        RestoreIdentityDirectory identities = new(target.World);

        Result<Unit> result = target.Participant.RestorePrimary(in context, new[] { chunk }, identities);

        OrganizationTestSupport.AssertFailure(
            result,
            ErrorCode.SchemaMismatch,
            OrganizationErrorReasons.SnapshotSchemaMismatch);
    }

    [Fact]
    public void Restore_MissingChunk_ReturnsValidationFailed()
    {
        OrganizationFixture fixture = new();
        SnapshotContext context = OrganizationTestSupport.SnapshotContext();
        RestoreIdentityDirectory identities = new(fixture.World);

        Result<Unit> result = fixture.Participant.RestorePrimary(
            in context,
            Array.Empty<SnapshotChunk>(),
            identities);

        OrganizationTestSupport.AssertFailure(
            result,
            ErrorCode.ValidationFailed,
            OrganizationErrorReasons.SnapshotChunkMissing);
    }

    [Fact]
    public void Restore_DuplicateChunks_ReturnsFailure()
    {
        OrganizationFixture source = new();
        SnapshotChunk valid = CaptureAfterCreate(source, out _);
        OrganizationFixture target = new();
        SnapshotContext context = OrganizationTestSupport.SnapshotContext();
        RestoreIdentityDirectory identities = new(target.World);

        Result<Unit> result = target.Participant.RestorePrimary(
            in context,
            new[] { valid, valid },
            identities);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.DuplicateIdentity, result.Error.Code);
    }

    [Fact]
    public void Restore_InvalidChunkMetadata_ReturnsValidationFailed()
    {
        OrganizationFixture source = new();
        SnapshotChunk valid = CaptureAfterCreate(source, out _);
        OrganizationFixture target = new();
        SnapshotChunk invalid = valid with { Required = false };
        SnapshotContext context = OrganizationTestSupport.SnapshotContext();
        RestoreIdentityDirectory identities = new(target.World);

        Result<Unit> result = target.Participant.RestorePrimary(in context, new[] { invalid }, identities);

        OrganizationTestSupport.AssertFailure(
            result,
            ErrorCode.ValidationFailed,
            OrganizationErrorReasons.SnapshotChunkInvalid);
    }

    [Fact]
    public void Restore_UnregisteredPolicyRelation_RejectedAndTargetStateUnchanged()
    {
        OrganizationFixture source = new();
        SnapshotChunk valid = CaptureAfterCreate(source, out ObjectRef sourceOrganization);
        Result<OrganizationStoreSnapshot> decoded = OrganizationStoreSnapshotCodec.Decode(valid.Payload);
        Assert.True(decoded.IsSuccess);
        OrganizationRecordSnapshot sourceRecord = Assert.Single(decoded.Value.Organizations);
        OrganizationPolicy invalidPolicy = sourceRecord.Policy with
        {
            MembershipRelation = new RelationTypeId("gsr.organization.unregistered"),
        };
        OrganizationRecordSnapshot invalidRecord = sourceRecord with { Policy = invalidPolicy };
        OrganizationStoreSnapshot invalidSnapshot = decoded.Value with
        {
            Organizations = Array.AsReadOnly(new[] { invalidRecord }),
        };
        SnapshotChunk invalidChunk = BuildChunk(invalidSnapshot);
        OrganizationFixture target = new();
        ObjectRef targetOrganization = OrganizationTestSupport.Organization(50);
        AssertAcceptedCreate(target, targetOrganization, OrganizationTestSupport.Member(51));
        OrganizationSnapshot baseline = target.Handler.Get(targetOrganization).Value;
        SnapshotContext context = OrganizationTestSupport.SnapshotContext();
        RestoreIdentityDirectory identities = new(target.World);

        Result<Unit> result = target.Participant.RestorePrimary(in context, new[] { invalidChunk }, identities);

        OrganizationTestSupport.AssertFailure(
            result,
            ErrorCode.ValidationFailed,
            OrganizationErrorReasons.MembershipRelationNotRegistered);
        Assert.Equal(baseline, target.Handler.Get(targetOrganization).Value);
        Assert.Single(target.InnerRelations.QueryOutgoing(targetOrganization, OrganizationTestSupport.MembershipRelation));
        Assert.True(target.InnerRelations.QueryOutgoing(sourceOrganization, OrganizationTestSupport.MembershipRelation).Count == 0);
    }

    [Fact]
    public void Codec_EncodeDuplicateOrganizations_ReturnsValidationFailed()
    {
        OrganizationFixture fixture = new();
        ObjectRef organization = OrganizationTestSupport.Organization();
        OrganizationRecordSnapshot record = new(
            organization,
            fixture.Policy,
            OrganizationState.Active,
            1,
            fixture.Policy.StateSchema,
            fixture.Policy.StateSchemaVersion,
            ReadOnlyMemory<byte>.Empty,
            null,
            false,
            Array.AsReadOnly(Array.Empty<ModifierRecord>()),
            null);
        OrganizationStoreSnapshot snapshot = new(
            fixture.World,
            OrganizationSnapshotSchema.Schema,
            OrganizationSnapshotSchema.SchemaVersion,
            Array.AsReadOnly(new[] { record, record }),
            Array.AsReadOnly(Array.Empty<OrganizationIdempotencyRecord>()),
            Array.AsReadOnly(Array.Empty<EventEnvelope>()),
            0);

        Result<byte[]> encoded = OrganizationStoreSnapshotCodec.Encode(snapshot);

        Assert.False(encoded.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, encoded.Error.Code);
    }

    [Fact]
    public void Codec_RoundTrip_ProducesIdenticalBytesAndRejectsUnknownSchemaAndCorruptMagic()
    {
        OrganizationFixture source = new();
        SnapshotChunk valid = CaptureAfterCreate(source, out _);
        Result<OrganizationStoreSnapshot> decoded = OrganizationStoreSnapshotCodec.Decode(valid.Payload);
        Assert.True(decoded.IsSuccess);

        Result<byte[]> reencoded = OrganizationStoreSnapshotCodec.Encode(decoded.Value);
        Assert.True(reencoded.IsSuccess);
        Assert.Equal(valid.Payload.ToArray(), reencoded.Value);

        OrganizationStoreSnapshot unknown = decoded.Value with
        {
            Schema = new SchemaId("gsr.organization.unknown"),
        };
        OrganizationTestSupport.AssertFailure(
            OrganizationStoreSnapshotCodec.Encode(unknown),
            ErrorCode.SchemaMismatch,
            OrganizationErrorReasons.SnapshotSchemaMismatch);
        byte[] corrupt = valid.Payload.ToArray();
        corrupt[0] ^= 0xFF;
        OrganizationTestSupport.AssertFailure(
            OrganizationStoreSnapshotCodec.Decode(corrupt),
            ErrorCode.CorruptData,
            OrganizationErrorReasons.InvalidSnapshot);
    }

    [Fact]
    public void Restore_MissingIdentityReference_ValidateRestoredReferencesFails()
    {
        OrganizationFixture source = new();
        SnapshotChunk chunk = CaptureAfterCreate(source, out _);
        OrganizationFixture target = new();
        SnapshotContext context = OrganizationTestSupport.SnapshotContext();
        RestoreIdentityDirectory identities = new(target.World);
        Assert.True(target.Participant.RestorePrimary(in context, new[] { chunk }, identities).IsSuccess);

        Result<Unit> result = target.Participant.RestoreReferences(
            in context,
            new RestoreIdentityDirectory(target.World));

        OrganizationTestSupport.AssertFailure(
            result,
            ErrorCode.NotFound,
            OrganizationErrorReasons.MissingRestoreIdentity);
    }

    [Fact]
    public void Restore_TerminalOrganizationWithExtraMembershipEdge_RestoreReferencesFails()
    {
        OrganizationFixture source = new(withScopePort: false);
        ObjectRef organization = OrganizationTestSupport.Organization();
        AssertAcceptedCreate(source, organization, OrganizationTestSupport.Member(2));
        EnsureAccepted(source.Handler.Handle(
            OrganizationTestSupport.DissolveCommand(organization, 1, 99),
            OrganizationTestSupport.Context()));
        _ = source.Handler.DrainCommittedEvents();
        SnapshotContext context = OrganizationTestSupport.SnapshotContext();
        SnapshotChunk chunk = Assert.Single(source.Participant.Capture(in context));
        RelationService targetRelations = RestoreRelations(source);
        Result<RelationTypeDescriptor> descriptorResult =
            targetRelations.Registry.Get(OrganizationTestSupport.MembershipRelation);
        Assert.True(descriptorResult.IsSuccess);
        RelationEdge extraEdge = new(
            default,
            OrganizationTestSupport.MembershipRelation,
            organization,
            OrganizationTestSupport.Member(3),
            1,
            descriptorResult.Value.AttributesSchema,
            descriptorResult.Value.AttributesSchemaVersion,
            ReadOnlyMemory<byte>.Empty);
        Result<RelationEdgeId> added = targetRelations.Add(extraEdge, new IdempotencyKey("extra-edge"));
        Assert.True(added.IsSuccess, added.Error.Message);
        OrganizationFixture target = CreateRestoreTarget(source, targetRelations, withScopePort: false);
        RestoreIdentityDirectory identities = new(target.World);
        Assert.True(target.Participant.RestorePrimary(in context, new[] { chunk }, identities).IsSuccess);

        Result<Unit> result = target.Participant.RestoreReferences(in context, identities);

        OrganizationTestSupport.AssertFailure(
            result,
            ErrorCode.ValidationFailed,
            OrganizationErrorReasons.RestoreRelationInconsistent);
    }

    [Fact]
    public void Restore_ModifierOwnedConsistencyOrphan_ValidateRestoredFails()
    {
        OrganizationFixture source = new(withModifiers: true);
        ObjectRef organization = OrganizationTestSupport.Organization();
        AssertAcceptedCreate(source, organization, OrganizationTestSupport.Member(2));
        _ = source.Handler.DrainCommittedEvents();
        SnapshotContext context = OrganizationTestSupport.SnapshotContext();
        SnapshotChunk chunk = Assert.Single(source.Participant.Capture(in context));
        RelationService targetRelations = RestoreRelations(source);
        OrganizationFixture target = CreateRestoreTarget(source, targetRelations, withScopePort: false);
        RestoreIdentityDirectory identities = new(target.World);
        Assert.True(target.Participant.RestorePrimary(in context, new[] { chunk }, identities).IsSuccess);
        Assert.True(target.Participant.RestoreReferences(in context, identities).IsSuccess);
        Assert.True(target.Participant.ValidateRestored(in context).IsSuccess);
        AttributeKey key = new(organization, new AttributeId(OrganizationTestSupport.AttributeValue));
        ModifierRecord orphan = new(
            new ModifierId(OrganizationTestSupport.Id(777)),
            key,
            ModifierOperation.FlatAdd,
            Fixed64.FromInt64(11),
            OrganizationTestSupport.StackingGroupValue,
            2,
            organization,
            source.Definition,
            source.TimeProvider.Now,
            null,
            true,
            1);
        Assert.True(target.ModifierStore.Inner.Add(orphan).IsSuccess);

        Result<Unit> validation = target.Participant.ValidateRestored(in context);

        OrganizationTestSupport.AssertFailure(
            validation,
            ErrorCode.CoreInvariantViolation,
            OrganizationErrorReasons.ModifierOrphanDetected);
    }

    [Fact]
    public void Restore_MissingOwnedModifier_ValidateRestoredFails()
    {
        OrganizationFixture source = new(withModifiers: true);
        ObjectRef organization = OrganizationTestSupport.Organization();
        AssertAcceptedCreate(source, organization, OrganizationTestSupport.Member(2));
        _ = source.Handler.DrainCommittedEvents();
        SnapshotContext context = OrganizationTestSupport.SnapshotContext();
        SnapshotChunk chunk = Assert.Single(source.Participant.Capture(in context));
        RelationService targetRelations = RestoreRelations(source);
        OrganizationFixture target = CreateRestoreTarget(source, targetRelations, withScopePort: false);
        RestoreIdentityDirectory identities = new(target.World);
        Assert.True(target.Participant.RestorePrimary(in context, new[] { chunk }, identities).IsSuccess);
        AttributeKey key = new(organization, new AttributeId(OrganizationTestSupport.AttributeValue));
        ModifierRecord stored = Assert.Single(target.ModifierStore.GetFor(key));
        Assert.True(target.ModifierStore.Inner.Remove(stored.Id).IsSuccess);

        Result<Unit> validation = target.Participant.ValidateRestored(in context);

        OrganizationTestSupport.AssertFailure(
            validation,
            ErrorCode.CoreInvariantViolation,
            OrganizationErrorReasons.RestoreModifierInconsistent);
    }

    [Fact]
    public void Restore_ClosingOrganizationWithDiagnostic_RetryCompletesDissolution()
    {
        OrganizationFixture source = new(wrapRelations: true, withScopePort: false);
        ObjectRef organization = OrganizationTestSupport.Organization();
        AssertAcceptedCreate(source, organization, OrganizationTestSupport.Member(2));
        _ = source.Handler.DrainCommittedEvents();
        source.RelationWrapper!.RemoveFailure = new GsrError(ErrorCode.DomainRejected, "RelationRemoveFailed");
        source.RelationWrapper.RemoveFailuresRemaining = 1;
        EnsureRejected(source.Handler.Handle(
            OrganizationTestSupport.DissolveCommand(organization, 1, 99),
            OrganizationTestSupport.Context()));
        Assert.Equal(OrganizationState.Closing, source.Handler.Get(organization).Value.State);
        SnapshotContext context = OrganizationTestSupport.SnapshotContext(tick: 30, generation: 5);
        SnapshotChunk chunk = Assert.Single(source.Participant.Capture(in context));
        RelationService targetRelations = RestoreRelations(source);
        OrganizationFixture target = CreateRestoreTarget(source, targetRelations, withScopePort: false);
        RestoreIdentityDirectory identities = new(target.World);
        Assert.True(target.Participant.RestorePrimary(in context, new[] { chunk }, identities).IsSuccess);
        Assert.True(target.Participant.RestoreReferences(in context, identities).IsSuccess);
        Assert.True(target.Participant.ValidateRestored(in context).IsSuccess);
        Result<OrganizationSnapshot> restored = target.Handler.Get(organization);
        Assert.Equal(OrganizationState.Closing, restored.Value.State);
        Assert.Equal(2, restored.Value.Version);
        OrganizationDiagnostic? diagnostic = target.Handler.GetDiagnostic(organization).Value;
        Assert.NotNull(diagnostic);
        Assert.Equal("Dissolve.CleanupMembership", diagnostic!.Operation);
        DissolveOrganizationCommand retry = OrganizationTestSupport.DissolveCommand(organization, 2, 100);

        CommandResult completed = target.Handler.Handle(in retry, OrganizationTestSupport.Context());

        OrganizationTestSupport.AssertAccepted(completed);
        Assert.Equal(3, completed.NewVersion);
        Assert.Equal(OrganizationState.Dissolved, target.Handler.Get(organization).Value.State);
        Assert.Equal(3, target.Handler.Get(organization).Value.Version);
        Assert.Empty(target.InnerRelations.QueryOutgoing(organization, OrganizationTestSupport.MembershipRelation));
        Assert.Null(target.Handler.GetDiagnostic(organization).Value);
    }

    [Fact]
    public void Restore_ExistingIdenticalModifier_IsIdempotentAndValid()
    {
        OrganizationFixture source = new(withModifiers: true);
        ObjectRef organization = OrganizationTestSupport.Organization();
        AssertAcceptedCreate(source, organization, OrganizationTestSupport.Member(2));
        _ = source.Handler.DrainCommittedEvents();
        SnapshotContext context = OrganizationTestSupport.SnapshotContext();
        SnapshotChunk chunk = Assert.Single(source.Participant.Capture(in context));
        Result<OrganizationStoreSnapshot> decoded = OrganizationStoreSnapshotCodec.Decode(chunk.Payload);
        Assert.True(decoded.IsSuccess);
        ModifierRecord owned = Assert.Single(Assert.Single(decoded.Value.Organizations).OwnedModifiers);
        RelationService targetRelations = RestoreRelations(source);
        OrganizationFixture target = CreateRestoreTarget(source, targetRelations, withScopePort: false);
        Assert.True(target.ModifierStore.Inner.Add(owned).IsSuccess);
        RestoreIdentityDirectory identities = new(target.World);

        Result<Unit> primary = target.Participant.RestorePrimary(in context, new[] { chunk }, identities);

        Assert.True(primary.IsSuccess, primary.Error.Message);
        Assert.True(target.Participant.RestoreReferences(in context, identities).IsSuccess);
        Assert.True(target.Participant.ValidateRestored(in context).IsSuccess);
        AttributeKey key = new(organization, new AttributeId(OrganizationTestSupport.AttributeValue));
        Assert.Single(target.ModifierStore.GetFor(key));
    }

    [Fact]
    public void Restore_PendingEvents_RestoredAndDrainedWithIdenticalEnvelopes()
    {
        OrganizationFixture source = new();
        ObjectRef organization = OrganizationTestSupport.Organization();
        AssertAcceptedCreate(source, organization, OrganizationTestSupport.Member(2));
        EnsureAccepted(source.Handler.Handle(
            OrganizationTestSupport.JoinCommand(organization, OrganizationTestSupport.Member(3), 1, 10),
            OrganizationTestSupport.Context()));
        SnapshotContext context = OrganizationTestSupport.SnapshotContext();
        SnapshotChunk chunk = Assert.Single(source.Participant.Capture(in context));
        RelationService restoredRelations = RestoreRelations(source);
        OrganizationFixture target = CreateRestoreTarget(source, restoredRelations, withScopePort: false);
        RestoreIdentityDirectory identities = new(target.World);
        Assert.True(target.Participant.RestorePrimary(in context, new[] { chunk }, identities).IsSuccess);
        Assert.True(target.Participant.RestoreReferences(in context, identities).IsSuccess);
        Assert.True(target.Participant.ValidateRestored(in context).IsSuccess);

        OrganizationCommittedEvents sourceEvents = source.Handler.DrainCommittedEvents();
        OrganizationCommittedEvents targetEvents = target.Handler.DrainCommittedEvents();

        Assert.Equal(2, sourceEvents.Envelopes.Count);
        Assert.Equal(sourceEvents.Envelopes.Count, targetEvents.Envelopes.Count);
        for (int index = 0; index < sourceEvents.Envelopes.Count; index++)
        {
            EventEnvelope left = sourceEvents.Envelopes[index];
            EventEnvelope right = targetEvents.Envelopes[index];
            Assert.Equal(left.Id, right.Id);
            Assert.Equal(left.Sequence, right.Sequence);
            Assert.Equal(left.Payload.ToArray(), right.Payload.ToArray());
        }

        Assert.Empty(target.Handler.DrainCommittedEvents().Envelopes);
    }

    [Fact]
    public void Restore_ContextWorldMismatch_ReturnsWrongWorld()
    {
        OrganizationFixture source = new();
        SnapshotChunk chunk = CaptureAfterCreate(source, out _);
        OrganizationFixture target = new();
        SnapshotContext context = OrganizationTestSupport.SnapshotContext(
            world: OrganizationTestSupport.OtherWorld);
        RestoreIdentityDirectory identities = new(context.WorldId);

        Result<Unit> result = target.Participant.RestorePrimary(in context, new[] { chunk }, identities);

        OrganizationTestSupport.AssertFailure(
            result,
            ErrorCode.WrongWorld,
            OrganizationErrorReasons.SnapshotWorldMismatch);
        Assert.Empty(target.ModifierStore.Calls);
    }

    [Fact]
    public void Capture_ContextWithDifferentWorld_ThrowsInvalidOperationException()
    {
        OrganizationFixture fixture = new();
        AssertAcceptedCreate(fixture, OrganizationTestSupport.Organization(), OrganizationTestSupport.Member(2));
        SnapshotContext context = OrganizationTestSupport.SnapshotContext(
            world: OrganizationTestSupport.OtherWorld);

        Assert.Throws<InvalidOperationException>(() => fixture.Participant.Capture(in context));
    }

    private static SnapshotChunk CaptureAfterCreate(OrganizationFixture fixture, out ObjectRef organization)
    {
        organization = OrganizationTestSupport.Organization();
        AssertAcceptedCreate(fixture, organization, OrganizationTestSupport.Member(2));
        SnapshotContext context = OrganizationTestSupport.SnapshotContext();
        return Assert.Single(fixture.Participant.Capture(in context));
    }

    private static RelationService RestoreRelations(OrganizationFixture source)
    {
        RelationGraphSnapshot relationSnapshot = source.InnerRelations.ExportSnapshot();
        Result<RelationService> restored = RelationService.Restore(relationSnapshot);
        Assert.True(restored.IsSuccess, restored.Error.Message);
        return restored.Value;
    }

    private static OrganizationFixture CreateRestoreTarget(
        OrganizationFixture source,
        RelationService relations,
        bool withScopePort)
    {
        return new OrganizationFixture(
            world: source.World,
            policyOverride: source.Policy,
            contributionsOverride: source.Contributions,
            withScopePort: withScopePort,
            registryOverride: relations.Registry,
            relationServiceOverride: relations);
    }

    private static SnapshotChunk BuildChunk(OrganizationStoreSnapshot snapshot)
    {
        Result<byte[]> encoded = OrganizationStoreSnapshotCodec.Encode(snapshot);
        Assert.True(encoded.IsSuccess, encoded.Error.Message);
        byte[] payload = encoded.Value;
        return new SnapshotChunk(
            OrganizationSnapshotSchema.ChunkId,
            OrganizationSnapshotSchema.Schema,
            OrganizationSnapshotSchema.SchemaVersion,
            OrganizationSnapshotSchema.OwnerModuleIdValue,
            true,
            payload,
            OrganizationSnapshotSchema.ComputeChecksum(payload));
    }

    private static void AssertAcceptedCreate(OrganizationFixture fixture, ObjectRef organization, ObjectRef founder)
    {
        CommandResult result = fixture.Handler.Handle(
            OrganizationTestSupport.CreateCommand(organization, fixture.Definition, founder),
            OrganizationTestSupport.Context());
        OrganizationTestSupport.AssertAccepted(result);
    }

    private static void EnsureAccepted(CommandResult result) => OrganizationTestSupport.AssertAccepted(result);

    private static void EnsureRejected(CommandResult result)
    {
        Assert.False(result.Accepted);
        Assert.Empty(result.Events);
    }

    private static void AssertCommandsMatch(CommandResult source, CommandResult target)
    {
        OrganizationTestSupport.AssertAccepted(source);
        OrganizationTestSupport.AssertAccepted(target);
        Assert.Equal(source.NewVersion, target.NewVersion);
        Assert.Equal(source.Events.Count, target.Events.Count);
        for (int index = 0; index < source.Events.Count; index++)
        {
            EventEnvelope left = source.Events[index];
            EventEnvelope right = target.Events[index];
            Assert.Equal(left.Id, right.Id);
            Assert.Equal(left.Type, right.Type);
            Assert.Equal(left.World, right.World);
            Assert.Equal(left.SimulationTick, right.SimulationTick);
            Assert.Equal(left.TimeDomain, right.TimeDomain);
            Assert.Equal(left.Sequence, right.Sequence);
            Assert.Equal(left.Causality, right.Causality);
            Assert.Equal(left.Payload.ToArray(), right.Payload.ToArray());
        }
    }
}
