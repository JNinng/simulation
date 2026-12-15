using System.Globalization;
using System.Security.Cryptography;
using Gsr.Abstractions.Commands;
using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Messages;
using Gsr.Abstractions.Results;
using Gsr.Abstractions.Serialization;
using Gsr.Attributes.Contracts;
using Gsr.Domains.Organization.Contracts;
using Gsr.Events.Contracts;
using Gsr.Persistence.Contracts;
using Gsr.Relations.Contracts;

namespace Gsr.Domains.Organization.Contracts
{
    /// <summary>Stable schema, participant, chunk and restore-store identities for the organization snapshot chunk.</summary>
    public static class OrganizationSnapshotSchema
    {
        public const string ParticipantIdValue = "gsr.organization";
        public const int CaptureOrderValue = 500;
        public const string ChunkIdValue = "gsr.organization.state";
        public const string OwnerModuleIdValue = "gsr.organization";
        public const string SchemaIdValue = "gsr.organization.snapshot";
        public const int SchemaVersion = 1;
        public const string StoreIdValue = "gsr.organization.organizations";

        public static SchemaId Schema { get; } = new(SchemaIdValue);

        public static SnapshotChunkId ChunkId { get; } = new(ChunkIdValue);

        /// <summary>Computes the canonical <c>sha256:&lt;lowercase hex&gt;</c> chunk checksum.</summary>
        public static string ComputeChecksum(ReadOnlySpan<byte> payload)
            => "sha256:" + Convert.ToHexString(SHA256.HashData(payload)).ToLowerInvariant();

        /// <summary>Verifies a canonical prefixed checksum or bare lowercase hex checksum.</summary>
        public static bool MatchesChecksum(ReadOnlySpan<byte> payload, string? checksum)
        {
            if (string.IsNullOrWhiteSpace(checksum))
            {
                return false;
            }

            string hex = Convert.ToHexString(SHA256.HashData(payload)).ToLowerInvariant();
            return string.Equals(checksum, "sha256:" + hex, StringComparison.Ordinal) ||
                string.Equals(checksum, hex, StringComparison.Ordinal);
        }
    }

    /// <summary>
    /// Explicit persisted snapshot record of one organization aggregate. Includes full policy, lifecycle state,
    /// version, state schema/payload, dissolve progress, owned modifier records and cleanup diagnostic. It never
    /// contains membership adjacency tables or runtime handles; membership edges are owned by Relation persistence.
    /// </summary>
    public sealed record OrganizationRecordSnapshot(
        ObjectRef Organization,
        OrganizationPolicy Policy,
        OrganizationState State,
        long Version,
        SchemaId StateSchema,
        int StateSchemaVersion,
        ReadOnlyMemory<byte> StatePayload,
        OrganizationState? PlannedTerminalState,
        bool ScopeCleaned,
        IReadOnlyList<ModifierRecord> OwnedModifiers,
        OrganizationDiagnostic? Diagnostic);

    /// <summary>
    /// Explicit persisted snapshot of the organization domain: organizations, idempotency ledger records, pending
    /// committed event envelopes and the next deterministic event sequence.
    /// </summary>
    public sealed record OrganizationStoreSnapshot(
        WorldId World,
        SchemaId Schema,
        int SchemaVersion,
        IReadOnlyList<OrganizationRecordSnapshot> Organizations,
        IReadOnlyList<OrganizationIdempotencyRecord> IdempotencyRecords,
        IReadOnlyList<EventEnvelope> PendingEvents,
        uint NextEventSequence);

    /// <summary>
    /// Deterministic hand-written little-endian binary codec for <see cref="OrganizationStoreSnapshot"/> schema
    /// v1. Decoding rejects truncation, trailing bytes, malformed UTF-8/identities and invalid snapshot invariants
    /// with explicit Results. It does not reference Persistence.Json.
    /// </summary>
    public static class OrganizationStoreSnapshotCodec
    {
        private const uint Magic = 0x47534F31U;
        private const int MaxCollectionCount = 1_000_000;

        /// <summary>Encodes and validates an organization store snapshot into deterministic payload bytes.</summary>
        public static Result<byte[]> Encode(OrganizationStoreSnapshot? snapshot)
        {
            Result<Unit> validation = OrganizationStoreSnapshotValidator.Validate(snapshot, null);
            if (!validation.IsSuccess)
            {
                return Result<byte[]>.Failure(validation.Error);
            }

            try
            {
                OrganizationStoreSnapshot valid = snapshot!;
                OrganizationBinaryWriter writer = new();
                writer.WriteUInt32(Magic);
                writer.WriteString(valid.Schema.Value);
                writer.WriteInt32(valid.SchemaVersion);
                writer.WriteWorldId(valid.World);
                writer.WriteInt32(valid.Organizations.Count);
                foreach (OrganizationRecordSnapshot organization in valid.Organizations)
                {
                    WriteOrganizationRecord(writer, organization);
                }

                writer.WriteInt32(valid.IdempotencyRecords.Count);
                foreach (OrganizationIdempotencyRecord record in valid.IdempotencyRecords)
                {
                    WriteIdempotencyRecord(writer, record);
                }

                writer.WriteInt32(valid.PendingEvents.Count);
                foreach (EventEnvelope envelope in valid.PendingEvents)
                {
                    WriteEventEnvelope(writer, envelope);
                }

                writer.WriteUInt32(valid.NextEventSequence);
                return Result<byte[]>.Success(writer.ToArray());
            }
            catch (OrganizationBinaryFormatException exception)
            {
                return Result<byte[]>.Failure(new GsrError(
                    ErrorCode.ValidationFailed,
                    OrganizationErrorReasons.InvalidSnapshot,
                    exception.Message));
            }
        }

        /// <summary>Decodes and validates organization store snapshot payload bytes.</summary>
        public static Result<OrganizationStoreSnapshot> Decode(ReadOnlyMemory<byte> payload)
        {
            try
            {
                OrganizationBinaryReader reader = new(payload);
                uint magic = reader.ReadUInt32();
                if (magic != Magic)
                {
                    throw new OrganizationBinaryFormatException("Snapshot payload magic does not match.");
                }

                string schemaValue = reader.ReadString();
                int schemaVersion = reader.ReadInt32();
                WorldId world = reader.ReadWorldId();
                int organizationCount = ReadCount(reader, "organizations");
                OrganizationRecordSnapshot[] organizations = new OrganizationRecordSnapshot[organizationCount];
                for (int index = 0; index < organizationCount; index++)
                {
                    organizations[index] = ReadOrganizationRecord(reader);
                }

                int recordCount = ReadCount(reader, "idempotency records");
                OrganizationIdempotencyRecord[] records = new OrganizationIdempotencyRecord[recordCount];
                for (int index = 0; index < recordCount; index++)
                {
                    records[index] = ReadIdempotencyRecord(reader);
                }

                int pendingCount = ReadCount(reader, "pending events");
                EventEnvelope[] pending = new EventEnvelope[pendingCount];
                for (int index = 0; index < pendingCount; index++)
                {
                    pending[index] = ReadEventEnvelope(reader);
                }

                uint nextEventSequence = reader.ReadUInt32();
                reader.EnsureEnd();
                OrganizationStoreSnapshot snapshot = new(
                    world,
                    new SchemaId(schemaValue),
                    schemaVersion,
                    Array.AsReadOnly(organizations),
                    Array.AsReadOnly(records),
                    Array.AsReadOnly(pending),
                    nextEventSequence);
                Result<Unit> validation = OrganizationStoreSnapshotValidator.Validate(snapshot, null);
                if (!validation.IsSuccess)
                {
                    return Result<OrganizationStoreSnapshot>.Failure(validation.Error);
                }

                return Result<OrganizationStoreSnapshot>.Success(snapshot);
            }
            catch (OrganizationBinaryFormatException exception)
            {
                return Result<OrganizationStoreSnapshot>.Failure(new GsrError(
                    ErrorCode.CorruptData,
                    OrganizationErrorReasons.InvalidSnapshot,
                    exception.Message));
            }
        }

        private static void WriteOrganizationRecord(
            OrganizationBinaryWriter writer,
            OrganizationRecordSnapshot record)
        {
            writer.WriteObjectRef(record.Organization);
            WritePolicy(writer, record.Policy);
            writer.WriteByte((byte)record.State);
            writer.WriteInt64(record.Version);
            writer.WriteString(record.StateSchema.Value);
            writer.WriteInt32(record.StateSchemaVersion);
            writer.WriteBytes(record.StatePayload);
            writer.WriteBool(record.PlannedTerminalState.HasValue);
            if (record.PlannedTerminalState is { } planned)
            {
                writer.WriteByte((byte)planned);
            }

            writer.WriteBool(record.ScopeCleaned);
            writer.WriteInt32(record.OwnedModifiers.Count);
            foreach (ModifierRecord modifier in record.OwnedModifiers)
            {
                WriteModifier(writer, modifier);
            }

            writer.WriteBool(record.Diagnostic is not null);
            if (record.Diagnostic is { } diagnostic)
            {
                WriteDiagnostic(writer, diagnostic);
            }
        }

        private static OrganizationRecordSnapshot ReadOrganizationRecord(OrganizationBinaryReader reader)
        {
            ObjectRef organization = reader.ReadObjectRef();
            OrganizationPolicy policy = ReadPolicy(reader);
            OrganizationState state = (OrganizationState)reader.ReadByte();
            long version = reader.ReadInt64();
            SchemaId stateSchema = new(reader.ReadString());
            int stateSchemaVersion = reader.ReadInt32();
            byte[] statePayload = reader.ReadBytes();
            OrganizationState? plannedTerminal = null;
            if (reader.ReadBool())
            {
                plannedTerminal = (OrganizationState)reader.ReadByte();
            }

            bool scopeCleaned = reader.ReadBool();
            int modifierCount = ReadCount(reader, "owned modifiers");
            ModifierRecord[] modifiers = new ModifierRecord[modifierCount];
            for (int index = 0; index < modifierCount; index++)
            {
                modifiers[index] = ReadModifier(reader);
            }

            OrganizationDiagnostic? diagnostic = reader.ReadBool() ? ReadDiagnostic(reader) : null;
            return new OrganizationRecordSnapshot(
                organization,
                policy,
                state,
                version,
                stateSchema,
                stateSchemaVersion,
                new ReadOnlyMemory<byte>(statePayload),
                plannedTerminal,
                scopeCleaned,
                Array.AsReadOnly(modifiers),
                diagnostic);
        }

        private static void WritePolicy(OrganizationBinaryWriter writer, OrganizationPolicy policy)
        {
            writer.WriteDefinitionRef(policy.Definition);
            writer.WriteString(policy.MembershipRelation.Value);
            writer.WriteBool(policy.AllowSelfJoin);
            writer.WriteInt32(policy.MaximumMembers);
            writer.WriteString(policy.StateSchema.Value);
            writer.WriteInt32(policy.StateSchemaVersion);
        }

        private static OrganizationPolicy ReadPolicy(OrganizationBinaryReader reader)
        {
            DefinitionRef definition = reader.ReadDefinitionRef();
            RelationTypeId membershipRelation = new(reader.ReadString());
            bool allowSelfJoin = reader.ReadBool();
            int maximumMembers = reader.ReadInt32();
            SchemaId stateSchema = new(reader.ReadString());
            int stateSchemaVersion = reader.ReadInt32();
            return new OrganizationPolicy(
                definition,
                membershipRelation,
                allowSelfJoin,
                maximumMembers,
                stateSchema,
                stateSchemaVersion);
        }

        private static void WriteModifier(OrganizationBinaryWriter writer, ModifierRecord modifier)
        {
            writer.WriteStableId(modifier.Id.Value);
            writer.WriteObjectRef(modifier.Target.Target);
            writer.WriteString(modifier.Target.Attribute.Value);
            writer.WriteByte((byte)modifier.Operation);
            writer.WriteInt64(modifier.Amount.Raw);
            writer.WriteString(modifier.StackingGroupId);
            writer.WriteInt32(modifier.Priority);
            writer.WriteNullableObjectRef(modifier.Source);
            writer.WriteNullableDefinitionRef(modifier.SourceDefinition);
            writer.WriteTimePoint(modifier.CreatedAt);
            writer.WriteBool(modifier.ExpiresAt.HasValue);
            if (modifier.ExpiresAt is { } expiresAt)
            {
                writer.WriteTimePoint(expiresAt);
            }

            writer.WriteBool(modifier.IsActive);
            writer.WriteInt64(modifier.Version);
        }

        private static ModifierRecord ReadModifier(OrganizationBinaryReader reader)
        {
            ModifierId id = new(reader.ReadStableId());
            ObjectRef target = reader.ReadObjectRef();
            AttributeId attribute = new(reader.ReadString());
            ModifierOperation operation = (ModifierOperation)reader.ReadByte();
            long amountRaw = reader.ReadInt64();
            string stackingGroup = reader.ReadString();
            int priority = reader.ReadInt32();
            ObjectRef? source = reader.ReadNullableObjectRef();
            DefinitionRef? sourceDefinition = reader.ReadNullableDefinitionRef();
            TimePoint createdAt = reader.ReadTimePoint();
            TimePoint? expiresAt = reader.ReadBool() ? reader.ReadTimePoint() : null;
            bool isActive = reader.ReadBool();
            long version = reader.ReadInt64();
            return new ModifierRecord(
                id,
                new AttributeKey(target, attribute),
                operation,
                new Gsr.Abstractions.Numerics.Fixed64(amountRaw),
                stackingGroup,
                priority,
                source,
                sourceDefinition,
                createdAt,
                expiresAt,
                isActive,
                version);
        }

        private static void WriteDiagnostic(OrganizationBinaryWriter writer, OrganizationDiagnostic diagnostic)
        {
            writer.WriteObjectRef(diagnostic.Organization);
            writer.WriteString(diagnostic.Operation);
            writer.WriteUInt16((ushort)diagnostic.ErrorCode);
            writer.WriteString(diagnostic.Reason);
            writer.WriteBool(diagnostic.Detail is not null);
            if (diagnostic.Detail is not null)
            {
                writer.WriteString(diagnostic.Detail);
            }

            writer.WriteByte((byte)diagnostic.State);
            writer.WriteInt64(diagnostic.Version);
        }

        private static OrganizationDiagnostic ReadDiagnostic(OrganizationBinaryReader reader)
        {
            ObjectRef organization = reader.ReadObjectRef();
            string operation = reader.ReadString();
            ErrorCode errorCode = (ErrorCode)reader.ReadUInt16();
            string reason = reader.ReadString();
            string? detail = reader.ReadBool() ? reader.ReadString() : null;
            OrganizationState state = (OrganizationState)reader.ReadByte();
            long version = reader.ReadInt64();
            return new OrganizationDiagnostic(organization, operation, errorCode, reason, detail, state, version);
        }

        private static void WriteIdempotencyRecord(
            OrganizationBinaryWriter writer,
            OrganizationIdempotencyRecord record)
        {
            writer.WriteByte((byte)record.Kind);
            writer.WriteStableId(record.CommandId.Value);
            writer.WriteString(record.Schema.Value);
            writer.WriteInt32(record.SchemaVersion);
            writer.WriteString(record.IdempotencyKey.Value);
            writer.WriteObjectRef(record.Organization);
            writer.WriteNullableDefinitionRef(record.Policy);
            writer.WriteNullableObjectRef(record.Member);
            writer.WriteInt64(record.ExpectedVersion);
            writer.WriteStableId(record.Causality.Value);
            writer.WriteInt64(record.ResultVersion);
            writer.WriteInt32(record.Events.Count);
            foreach (EventEnvelope envelope in record.Events)
            {
                WriteEventEnvelope(writer, envelope);
            }
        }

        private static OrganizationIdempotencyRecord ReadIdempotencyRecord(OrganizationBinaryReader reader)
        {
            OrganizationCommandKind kind = (OrganizationCommandKind)reader.ReadByte();
            CommandId commandId = new(reader.ReadStableId());
            SchemaId schema = new(reader.ReadString());
            int schemaVersion = reader.ReadInt32();
            IdempotencyKey idempotencyKey = new(reader.ReadString());
            ObjectRef organization = reader.ReadObjectRef();
            DefinitionRef? policy = reader.ReadNullableDefinitionRef();
            ObjectRef? member = reader.ReadNullableObjectRef();
            long expectedVersion = reader.ReadInt64();
            CausalityId causality = new(reader.ReadStableId());
            long resultVersion = reader.ReadInt64();
            int eventCount = ReadCount(reader, "idempotency events");
            EventEnvelope[] events = new EventEnvelope[eventCount];
            for (int index = 0; index < eventCount; index++)
            {
                events[index] = ReadEventEnvelope(reader);
            }

            return new OrganizationIdempotencyRecord(
                kind,
                commandId,
                schema,
                schemaVersion,
                idempotencyKey,
                organization,
                policy,
                member,
                expectedVersion,
                causality,
                resultVersion,
                Array.AsReadOnly(events));
        }

        private static void WriteEventEnvelope(OrganizationBinaryWriter writer, EventEnvelope envelope)
        {
            writer.WriteStableId(envelope.Id.Value);
            writer.WriteString(envelope.Type.Value);
            writer.WriteWorldId(envelope.World);
            writer.WriteInt64(envelope.SimulationTick);
            writer.WriteString(envelope.TimeDomain.Value);
            writer.WriteInt64(envelope.DomainTimestamp);
            writer.WriteNullableObjectRef(envelope.Source);
            writer.WriteStableId(envelope.Causality.Value);
            writer.WriteBool(envelope.ParentEvent.HasValue);
            if (envelope.ParentEvent is { } parent)
            {
                writer.WriteStableId(parent.Value);
            }

            writer.WriteUInt16(envelope.CausalDepth);
            writer.WriteUInt32(envelope.Sequence);
            writer.WriteString(envelope.Schema.Value);
            writer.WriteInt32(envelope.SchemaVersion);
            writer.WriteBytes(envelope.Payload);
        }

        private static EventEnvelope ReadEventEnvelope(OrganizationBinaryReader reader)
        {
            EventId id = new(reader.ReadStableId());
            EventTypeId type = new(reader.ReadString());
            WorldId world = reader.ReadWorldId();
            long simulationTick = reader.ReadInt64();
            TimeDomainId timeDomain = new(reader.ReadString());
            long domainTimestamp = reader.ReadInt64();
            ObjectRef? source = reader.ReadNullableObjectRef();
            CausalityId causality = new(reader.ReadStableId());
            EventId? parentEvent = reader.ReadBool() ? new EventId(reader.ReadStableId()) : null;
            ushort causalDepth = reader.ReadUInt16();
            uint sequence = reader.ReadUInt32();
            SchemaId schema = new(reader.ReadString());
            int schemaVersion = reader.ReadInt32();
            byte[] payload = reader.ReadBytes();
            return new EventEnvelope(
                id,
                type,
                world,
                simulationTick,
                timeDomain,
                domainTimestamp,
                source,
                causality,
                parentEvent,
                causalDepth,
                sequence,
                schema,
                schemaVersion,
                new ReadOnlyMemory<byte>(payload));
        }

        private static int ReadCount(OrganizationBinaryReader reader, string description)
        {
            int count = reader.ReadInt32();
            if (count < 0 || count > MaxCollectionCount)
            {
                throw new OrganizationBinaryFormatException(
                    string.Create(
                        CultureInfo.InvariantCulture,
                        $"Snapshot {description} count {count} is invalid."));
            }

            return count;
        }
    }

    internal static class OrganizationStoreSnapshotValidator
    {
        internal static Result<Unit> Validate(OrganizationStoreSnapshot? snapshot, WorldId? expectedWorld)
        {
            if (snapshot is null)
            {
                return Failure(
                    ErrorCode.InvalidArgument,
                    OrganizationErrorReasons.InvalidSnapshot,
                    "Organization snapshot is null.");
            }

            if (snapshot.Schema != OrganizationSnapshotSchema.Schema ||
                snapshot.SchemaVersion != OrganizationSnapshotSchema.SchemaVersion)
            {
                return Failure(
                    ErrorCode.SchemaMismatch,
                    OrganizationErrorReasons.SnapshotSchemaMismatch,
                    $"Snapshot schema '{snapshot.Schema.Value}' version {snapshot.SchemaVersion} is not supported.");
            }

            if (snapshot.World.IsEmpty)
            {
                return Failure(
                    ErrorCode.ValidationFailed,
                    OrganizationErrorReasons.InvalidSnapshot,
                    "Snapshot world identifier is empty.");
            }

            if (expectedWorld is { } expected)
            {
                if (expected.IsEmpty)
                {
                    return Failure(
                        ErrorCode.InvalidArgument,
                        OrganizationErrorReasons.EmptyWorld,
                        "Expected restore world identifier is empty.");
                }

                if (snapshot.World != expected)
                {
                    return Failure(
                        ErrorCode.WrongWorld,
                        OrganizationErrorReasons.SnapshotWorldMismatch,
                        "Snapshot world does not match the restore context world.");
                }
            }

            if (snapshot.Organizations is null ||
                snapshot.IdempotencyRecords is null ||
                snapshot.PendingEvents is null)
            {
                return Failure(
                    ErrorCode.ValidationFailed,
                    OrganizationErrorReasons.InvalidSnapshot,
                    "Snapshot contains a null collection.");
            }

            Dictionary<ObjectRef, OrganizationRecordSnapshot> organizations = new();
            ObjectRef? previousOrganization = null;
            foreach (OrganizationRecordSnapshot? organization in snapshot.Organizations)
            {
                if (organization is null)
                {
                    return Failure(
                        ErrorCode.ValidationFailed,
                        OrganizationErrorReasons.InvalidSnapshot,
                        "Snapshot contains a null organization record.");
                }

                Result<Unit> organizationValidation = ValidateOrganizationRecord(organization, snapshot.World);
                if (!organizationValidation.IsSuccess)
                {
                    return organizationValidation;
                }

                if (previousOrganization.HasValue &&
                    OrganizationContractValidation.CompareRefs(previousOrganization.Value, organization.Organization) >= 0)
                {
                    return Failure(
                        ErrorCode.ValidationFailed,
                        OrganizationErrorReasons.SnapshotOrderInvalid,
                        "Snapshot organizations are not in canonical identity order.");
                }

                if (!organizations.TryAdd(organization.Organization, organization))
                {
                    return Failure(
                        ErrorCode.DuplicateIdentity,
                        OrganizationErrorReasons.SnapshotDuplicateIdentity,
                        "Snapshot contains duplicate organization identities.");
                }

                previousOrganization = organization.Organization;
            }

            Result<Unit> idempotencyValidation = ValidateIdempotencyRecords(snapshot, organizations);
            if (!idempotencyValidation.IsSuccess)
            {
                return idempotencyValidation;
            }

            return ValidatePendingEvents(snapshot, organizations);
        }

        private static Result<Unit> ValidateOrganizationRecord(
            OrganizationRecordSnapshot record,
            WorldId snapshotWorld)
        {
            if (!OrganizationContractValidation.IsValidObjectRef(record.Organization))
            {
                return Failure(
                    ErrorCode.ValidationFailed,
                    OrganizationErrorReasons.InvalidSnapshot,
                    "Snapshot organization reference is incomplete or invalid.");
            }

            if (record.Organization.World != snapshotWorld)
            {
                return Failure(
                    ErrorCode.WrongWorld,
                    OrganizationErrorReasons.SnapshotWorldMismatch,
                    "Snapshot organization belongs to a different world.");
            }

            Result<Unit> policyValidation = OrganizationContractValidation.ValidatePolicySyntax(record.Policy);
            if (!policyValidation.IsSuccess)
            {
                return policyValidation;
            }

            if (record.StateSchema != record.Policy.StateSchema ||
                record.StateSchemaVersion != record.Policy.StateSchemaVersion)
            {
                return Failure(
                    ErrorCode.ValidationFailed,
                    OrganizationErrorReasons.InvalidSnapshot,
                    "Snapshot state schema/version does not match the organization policy.");
            }

            if (!OrganizationContractValidation.IsDefinedState(record.State))
            {
                return Failure(
                    ErrorCode.ValidationFailed,
                    OrganizationErrorReasons.InvalidState,
                    $"Snapshot organization state {(byte)record.State} is not defined.");
            }

            if (record.Version < 1)
            {
                return Failure(
                    ErrorCode.ValidationFailed,
                    OrganizationErrorReasons.InvalidSnapshot,
                    $"Snapshot organization version {record.Version} must be positive.");
            }

            Result<Unit> progressValidation = ValidateStateProgress(record);
            if (!progressValidation.IsSuccess)
            {
                return progressValidation;
            }

            if (record.OwnedModifiers is null)
            {
                return Failure(
                    ErrorCode.ValidationFailed,
                    OrganizationErrorReasons.InvalidSnapshot,
                    "Snapshot organization owned modifier list is null.");
            }

            ModifierId? previousModifier = null;
            foreach (ModifierRecord? modifier in record.OwnedModifiers)
            {
                Result<Unit> modifierValidation =
                    OrganizationContractValidation.ValidateMemberModifier(modifier, record.Organization);
                if (!modifierValidation.IsSuccess)
                {
                    return modifierValidation;
                }

                if (previousModifier.HasValue &&
                    previousModifier.Value.Value.CompareTo(modifier!.Id.Value) >= 0)
                {
                    return Failure(
                        ErrorCode.ValidationFailed,
                        OrganizationErrorReasons.SnapshotOrderInvalid,
                        "Snapshot owned modifiers are not in canonical ModifierId order.");
                }

                previousModifier = modifier!.Id;
            }

            if (record.State is OrganizationState.Dissolved or OrganizationState.Archived &&
                record.OwnedModifiers.Count != 0)
            {
                return Failure(
                    ErrorCode.ValidationFailed,
                    OrganizationErrorReasons.RestoreModifierInconsistent,
                    "Terminal snapshot organization still owns modifiers.");
            }

            if (record.Diagnostic is { } diagnostic)
            {
                Result<Unit> diagnosticValidation =
                    OrganizationAggregate.ValidateDiagnostic(diagnostic, record.Organization);
                if (!diagnosticValidation.IsSuccess)
                {
                    return diagnosticValidation;
                }

                if (diagnostic.ErrorCode == ErrorCode.None)
                {
                    return Failure(
                        ErrorCode.ValidationFailed,
                        OrganizationErrorReasons.InvalidSnapshot,
                        "Snapshot diagnostic error code is None.");
                }

                if (diagnostic.State != record.State || diagnostic.Version != record.Version)
                {
                    return Failure(
                        ErrorCode.ValidationFailed,
                        OrganizationErrorReasons.InvalidSnapshot,
                        "Snapshot diagnostic state/version does not match its organization record.");
                }
            }

            return Result<Unit>.Success(Unit.Value);
        }

        private static Result<Unit> ValidateStateProgress(OrganizationRecordSnapshot record)
        {
            switch (record.State)
            {
                case OrganizationState.Active:
                    if (record.PlannedTerminalState.HasValue || record.ScopeCleaned)
                    {
                        return Failure(
                            ErrorCode.ValidationFailed,
                            OrganizationErrorReasons.InvalidSnapshot,
                            "Active snapshot organization cannot have dissolve progress.");
                    }

                    return Result<Unit>.Success(Unit.Value);
                case OrganizationState.Closing:
                    if (record.PlannedTerminalState is not (OrganizationState.Dissolved or OrganizationState.Archived))
                    {
                        return Failure(
                            ErrorCode.ValidationFailed,
                            OrganizationErrorReasons.InvalidSnapshot,
                            "Closing snapshot organization must have a Dissolved or Archived planned terminal state.");
                    }

                    return Result<Unit>.Success(Unit.Value);
                case OrganizationState.Dissolved:
                case OrganizationState.Archived:
                    if (record.PlannedTerminalState != record.State)
                    {
                        return Failure(
                            ErrorCode.ValidationFailed,
                            OrganizationErrorReasons.InvalidSnapshot,
                            "Terminal snapshot organization planned terminal state must match its state.");
                    }

                    if (!record.ScopeCleaned)
                    {
                        return Failure(
                            ErrorCode.ValidationFailed,
                            OrganizationErrorReasons.InvalidSnapshot,
                            "Terminal snapshot organization must have completed scope cleanup.");
                    }

                    return Result<Unit>.Success(Unit.Value);
                default:
                    return Failure(
                        ErrorCode.ValidationFailed,
                        OrganizationErrorReasons.InvalidState,
                        "Snapshot organization state is not defined.");
            }
        }

        private static Result<Unit> ValidateIdempotencyRecords(
            OrganizationStoreSnapshot snapshot,
            IReadOnlyDictionary<ObjectRef, OrganizationRecordSnapshot> organizations)
        {
            HashSet<CommandId> commandIds = new();
            HashSet<IdempotencyKey> idempotencyKeys = new();
            HashSet<EventId> eventIds = new();
            HashSet<uint> eventSequences = new();
            OrganizationIdempotencyRecord? previousRecord = null;
            foreach (OrganizationIdempotencyRecord? record in snapshot.IdempotencyRecords)
            {
                if (record is null)
                {
                    return Failure(
                        ErrorCode.ValidationFailed,
                        OrganizationErrorReasons.InvalidSnapshot,
                        "Snapshot contains a null idempotency record.");
                }

                if (previousRecord is not null && CompareIdempotencyRecords(previousRecord, record) >= 0)
                {
                    return Failure(
                        ErrorCode.ValidationFailed,
                        OrganizationErrorReasons.SnapshotOrderInvalid,
                        "Snapshot idempotency records are not in canonical order.");
                }

                if (!OrganizationContractValidation.IsDefinedCommandKind(record.Kind))
                {
                    return Failure(
                        ErrorCode.ValidationFailed,
                        OrganizationErrorReasons.InvalidSnapshot,
                        $"Snapshot idempotency command kind {(byte)record.Kind} is not defined.");
                }

                if (record.CommandId.IsEmpty)
                {
                    return Failure(
                        ErrorCode.ValidationFailed,
                        OrganizationErrorReasons.EmptyCommandId,
                        "Snapshot idempotency command identifier is empty.");
                }

                if (!OrganizationContractValidation.IsValidKeyText(record.IdempotencyKey.Value))
                {
                    return Failure(
                        ErrorCode.ValidationFailed,
                        OrganizationErrorReasons.EmptyIdempotencyKey,
                        "Snapshot idempotency key is invalid.");
                }

                if (record.Causality.Value.IsEmpty)
                {
                    return Failure(
                        ErrorCode.ValidationFailed,
                        OrganizationErrorReasons.EmptyCausality,
                        "Snapshot idempotency causality identifier is empty.");
                }

                if (!commandIds.Add(record.CommandId))
                {
                    return Failure(
                        ErrorCode.DuplicateIdentity,
                        OrganizationErrorReasons.SnapshotDuplicateIdentity,
                        "Snapshot contains duplicate idempotency command identifiers.");
                }

                if (!idempotencyKeys.Add(record.IdempotencyKey))
                {
                    return Failure(
                        ErrorCode.DuplicateIdentity,
                        OrganizationErrorReasons.SnapshotDuplicateIdentity,
                        "Snapshot contains duplicate idempotency keys.");
                }

                if (!organizations.TryGetValue(record.Organization, out OrganizationRecordSnapshot? organization))
                {
                    return Failure(
                        ErrorCode.ValidationFailed,
                        OrganizationErrorReasons.InvalidSnapshot,
                        "Snapshot idempotency record references an organization missing from the snapshot.");
                }

                if (record.ExpectedVersion < 0)
                {
                    return Failure(
                        ErrorCode.ValidationFailed,
                        OrganizationErrorReasons.InvalidExpectedVersion,
                        "Snapshot idempotency record has a negative expected version.");
                }

                if (record.ResultVersion < 1 || record.ResultVersion > organization.Version)
                {
                    return Failure(
                        ErrorCode.ValidationFailed,
                        OrganizationErrorReasons.InvalidSnapshot,
                        "Snapshot idempotency result version is outside the organization version range.");
                }

                Result<Unit> kindValidation = ValidateIdempotencyRecordFields(record, organization);
                if (!kindValidation.IsSuccess)
                {
                    return kindValidation;
                }

                if (record.Events is null)
                {
                    return Failure(
                        ErrorCode.ValidationFailed,
                        OrganizationErrorReasons.InvalidSnapshot,
                        "Snapshot idempotency event list is null.");
                }

                uint? previousSequence = null;
                foreach (EventEnvelope? envelope in record.Events)
                {
                    Result<Unit> eventValidation = ValidateStoredEvent(
                        envelope,
                        record,
                        organization,
                        snapshot.World,
                        snapshot.NextEventSequence,
                        eventIds,
                        eventSequences,
                        ref previousSequence);
                    if (!eventValidation.IsSuccess)
                    {
                        return eventValidation;
                    }
                }

                Result<Unit> countValidation = ValidateEventCount(record);
                if (!countValidation.IsSuccess)
                {
                    return countValidation;
                }

                previousRecord = record;
            }

            return Result<Unit>.Success(Unit.Value);
        }

        private static Result<Unit> ValidateIdempotencyRecordFields(
            OrganizationIdempotencyRecord record,
            OrganizationRecordSnapshot organization)
        {
            switch (record.Kind)
            {
                case OrganizationCommandKind.Create:
                    if (record.Schema != OrganizationCommandSchemas.CreateOrganization ||
                        record.SchemaVersion != OrganizationCommandSchemas.SchemaVersion)
                    {
                        return SchemaMismatchError(record.Schema, record.SchemaVersion, OrganizationCommandSchemas.CreateOrganization);
                    }

                    if (record.ExpectedVersion != 0 || record.ResultVersion != 1)
                    {
                        return InvalidLedger("Create idempotency record must have expected version 0 and result version 1.");
                    }

                    if (record.Policy is not { } createPolicy || !OrganizationContractValidation.IsValidDefinitionRef(createPolicy))
                    {
                        return InvalidLedger("Create idempotency record policy definition reference is invalid.");
                    }

                    return ValidateMemberField(record, organization, required: true);
                case OrganizationCommandKind.SetPolicy:
                    if (record.Schema != OrganizationCommandSchemas.SetOrganizationPolicy ||
                        record.SchemaVersion != OrganizationCommandSchemas.SchemaVersion)
                    {
                        return SchemaMismatchError(record.Schema, record.SchemaVersion, OrganizationCommandSchemas.SetOrganizationPolicy);
                    }

                    if (record.ExpectedVersion < 1 || record.ResultVersion != record.ExpectedVersion + 1)
                    {
                        return InvalidLedger("SetPolicy idempotency record version transition is invalid.");
                    }

                    if (record.Policy is not { } setPolicy || !OrganizationContractValidation.IsValidDefinitionRef(setPolicy))
                    {
                        return InvalidLedger("SetPolicy idempotency record policy definition reference is invalid.");
                    }

                    if (record.Member.HasValue)
                    {
                        return InvalidLedger("SetPolicy idempotency record must not carry a member reference.");
                    }

                    return Result<Unit>.Success(Unit.Value);
                case OrganizationCommandKind.Dissolve:
                    if (record.Schema != OrganizationCommandSchemas.DissolveOrganization ||
                        record.SchemaVersion != OrganizationCommandSchemas.SchemaVersion)
                    {
                        return SchemaMismatchError(record.Schema, record.SchemaVersion, OrganizationCommandSchemas.DissolveOrganization);
                    }

                    if (record.Policy.HasValue || record.Member.HasValue)
                    {
                        return InvalidLedger("Dissolve idempotency record must not carry policy or member references.");
                    }

                    if (record.ExpectedVersion < 1 ||
                        record.ResultVersion < record.ExpectedVersion ||
                        record.ResultVersion > record.ExpectedVersion + 2)
                    {
                        return InvalidLedger("Dissolve idempotency record version transition is invalid.");
                    }

                    return Result<Unit>.Success(Unit.Value);
                case OrganizationCommandKind.JoinMember:
                    if (record.Schema != OrganizationCommandSchemas.JoinOrganizationMember ||
                        record.SchemaVersion != OrganizationCommandSchemas.SchemaVersion)
                    {
                        return SchemaMismatchError(record.Schema, record.SchemaVersion, OrganizationCommandSchemas.JoinOrganizationMember);
                    }

                    if (record.Policy.HasValue)
                    {
                        return InvalidLedger("JoinMember idempotency record must not carry a policy reference.");
                    }

                    if (record.ExpectedVersion < 1 ||
                        (record.ResultVersion != record.ExpectedVersion &&
                         record.ResultVersion != record.ExpectedVersion + 1))
                    {
                        return InvalidLedger("JoinMember idempotency record version transition is invalid.");
                    }

                    return ValidateMemberField(record, organization, required: true);
                case OrganizationCommandKind.RemoveMember:
                    if (record.Schema != OrganizationCommandSchemas.RemoveOrganizationMember ||
                        record.SchemaVersion != OrganizationCommandSchemas.SchemaVersion)
                    {
                        return SchemaMismatchError(record.Schema, record.SchemaVersion, OrganizationCommandSchemas.RemoveOrganizationMember);
                    }

                    if (record.Policy.HasValue)
                    {
                        return InvalidLedger("RemoveMember idempotency record must not carry a policy reference.");
                    }

                    if (record.ExpectedVersion < 1 || record.ResultVersion != record.ExpectedVersion + 1)
                    {
                        return InvalidLedger("RemoveMember idempotency record version transition is invalid.");
                    }

                    return ValidateMemberField(record, organization, required: true);
                default:
                    return InvalidLedger("Idempotency command kind is not defined.");
            }
        }

        private static Result<Unit> ValidateMemberField(
            OrganizationIdempotencyRecord record,
            OrganizationRecordSnapshot organization,
            bool required)
        {
            if (!required && !record.Member.HasValue)
            {
                return Result<Unit>.Success(Unit.Value);
            }

            if (record.Member is not { } member || !OrganizationContractValidation.IsValidObjectRef(member))
            {
                return InvalidLedger("Idempotency record member reference is incomplete or invalid.");
            }

            if (member.World != organization.Organization.World)
            {
                return InvalidLedger("Idempotency record member belongs to a different world.");
            }

            return Result<Unit>.Success(Unit.Value);
        }

        private static Result<Unit> ValidateEventCount(OrganizationIdempotencyRecord record)
        {
            int count = record.Events.Count;
            switch (record.Kind)
            {
                case OrganizationCommandKind.Create:
                    if (count != 1)
                    {
                        return InvalidLedger("Create idempotency record must contain exactly one member-added event.");
                    }

                    return Result<Unit>.Success(Unit.Value);
                case OrganizationCommandKind.SetPolicy:
                    if (count != 0)
                    {
                        return InvalidLedger("SetPolicy idempotency record must not contain events.");
                    }

                    return Result<Unit>.Success(Unit.Value);
                case OrganizationCommandKind.Dissolve:
                    if (record.ResultVersion == record.ExpectedVersion && count != 0)
                    {
                        return InvalidLedger("Terminal no-op dissolve idempotency record must not contain events.");
                    }

                    return Result<Unit>.Success(Unit.Value);
                case OrganizationCommandKind.JoinMember:
                    if (count == 0 && record.ResultVersion != record.ExpectedVersion)
                    {
                        return InvalidLedger("JoinMember no-op idempotency record must keep the organization version.");
                    }

                    if (count == 1 && record.ResultVersion != record.ExpectedVersion + 1)
                    {
                        return InvalidLedger("JoinMember event idempotency record must advance the organization version.");
                    }

                    if (count > 1)
                    {
                        return InvalidLedger("JoinMember idempotency record has too many events.");
                    }

                    return Result<Unit>.Success(Unit.Value);
                case OrganizationCommandKind.RemoveMember:
                    if (count != 1)
                    {
                        return InvalidLedger("RemoveMember idempotency record must contain exactly one member-removed event.");
                    }

                    return Result<Unit>.Success(Unit.Value);
                default:
                    return InvalidLedger("Idempotency command kind is not defined.");
            }
        }

        private static Result<Unit> ValidateStoredEvent(
            EventEnvelope? envelope,
            OrganizationIdempotencyRecord record,
            OrganizationRecordSnapshot organization,
            WorldId snapshotWorld,
            uint nextEventSequence,
            HashSet<EventId> eventIds,
            HashSet<uint> eventSequences,
            ref uint? previousSequence)
        {
            if (envelope is null)
            {
                return Failure(
                    ErrorCode.ValidationFailed,
                    OrganizationErrorReasons.SnapshotEventInvalid,
                    "Snapshot idempotency record contains a null event envelope.");
            }

            Result<Unit> common = ValidateEnvelopeCommon(
                envelope,
                snapshotWorld,
                record.Organization,
                requireKnownOrganization: false,
                nextEventSequence);
            if (!common.IsSuccess)
            {
                return common;
            }

            if (envelope.Causality != record.Causality)
            {
                return Failure(
                    ErrorCode.ValidationFailed,
                    OrganizationErrorReasons.SnapshotEventInvalid,
                    "Snapshot stored event causality does not match its idempotency record.");
            }

            if (!eventIds.Add(envelope.Id))
            {
                return Failure(
                    ErrorCode.DuplicateIdentity,
                    OrganizationErrorReasons.SnapshotDuplicateIdentity,
                    "Snapshot contains duplicate stored event identifiers.");
            }

            if (!eventSequences.Add(envelope.Sequence))
            {
                return Failure(
                    ErrorCode.DuplicateIdentity,
                    OrganizationErrorReasons.SnapshotEventSequenceInvalid,
                    "Snapshot contains duplicate stored event sequences.");
            }

            if (previousSequence.HasValue && envelope.Sequence <= previousSequence.Value)
            {
                return Failure(
                    ErrorCode.ValidationFailed,
                    OrganizationErrorReasons.SnapshotEventSequenceInvalid,
                    "Stored events of one idempotency record are not in strictly increasing sequence order.");
            }

            previousSequence = envelope.Sequence;

            bool expectedAdded;
            switch (record.Kind)
            {
                case OrganizationCommandKind.Create:
                case OrganizationCommandKind.JoinMember:
                    expectedAdded = true;
                    break;
                case OrganizationCommandKind.RemoveMember:
                case OrganizationCommandKind.Dissolve:
                    expectedAdded = false;
                    break;
                default:
                    return Failure(
                        ErrorCode.ValidationFailed,
                        OrganizationErrorReasons.SnapshotEventInvalid,
                        "SetPolicy idempotency record must not contain events.");
            }

            Result<Unit> eventValidation = ValidateTypedMemberEvent(
                envelope,
                expectedAdded,
                organization.Organization,
                record.Kind is OrganizationCommandKind.Create or OrganizationCommandKind.JoinMember
                    ? record.Member
                    : record.Kind == OrganizationCommandKind.RemoveMember
                        ? record.Member
                        : null);
            if (!eventValidation.IsSuccess)
            {
                return eventValidation;
            }

            return Result<Unit>.Success(Unit.Value);
        }

        private static Result<Unit> ValidateTypedMemberEvent(
            EventEnvelope envelope,
            bool expectAdded,
            ObjectRef organization,
            ObjectRef? expectedMember)
        {
            if (expectAdded)
            {
                if (envelope.Type != new EventTypeId(OrganizationEventSchemas.MemberAddedTypeIdValue) ||
                    envelope.Schema != OrganizationEventSchemas.MemberAdded ||
                    envelope.SchemaVersion != OrganizationEventSchemas.MemberEventSchemaVersion)
                {
                    return Failure(
                        ErrorCode.SchemaMismatch,
                        OrganizationErrorReasons.SnapshotEventInvalid,
                        "Stored member-added event schema or type is invalid.");
                }

                Result<OrganizationMemberAdded> decoded =
                    OrganizationEventPayloadCodec.DecodeMemberAdded(envelope.Payload);
                if (!decoded.IsSuccess)
                {
                    return Failure(
                        ErrorCode.CorruptData,
                        OrganizationErrorReasons.SnapshotEventInvalid,
                        decoded.Error.Detail ?? decoded.Error.Message);
                }

                if (!OrganizationContractValidation.IsSameRef(decoded.Value.Organization, organization))
                {
                    return Failure(
                        ErrorCode.ValidationFailed,
                        OrganizationErrorReasons.SnapshotEventInvalid,
                        "Stored member-added event organization does not match its record.");
                }

                if (expectedMember is { } expected &&
                    !OrganizationContractValidation.IsSameRef(decoded.Value.Member, expected))
                {
                    return Failure(
                        ErrorCode.ValidationFailed,
                        OrganizationErrorReasons.SnapshotEventInvalid,
                        "Stored member-added event member does not match its idempotency record.");
                }

                if (decoded.Value.RelationVersion != 1)
                {
                    return Failure(
                        ErrorCode.ValidationFailed,
                        OrganizationErrorReasons.SnapshotEventInvalid,
                        "Stored member-added event relation version must be one.");
                }

                return Result<Unit>.Success(Unit.Value);
            }

            if (envelope.Type != new EventTypeId(OrganizationEventSchemas.MemberRemovedTypeIdValue) ||
                envelope.Schema != OrganizationEventSchemas.MemberRemoved ||
                envelope.SchemaVersion != OrganizationEventSchemas.MemberEventSchemaVersion)
            {
                return Failure(
                    ErrorCode.SchemaMismatch,
                    OrganizationErrorReasons.SnapshotEventInvalid,
                    "Stored member-removed event schema or type is invalid.");
            }

            Result<OrganizationMemberRemoved> removed =
                OrganizationEventPayloadCodec.DecodeMemberRemoved(envelope.Payload);
            if (!removed.IsSuccess)
            {
                return Failure(
                    ErrorCode.CorruptData,
                    OrganizationErrorReasons.SnapshotEventInvalid,
                    removed.Error.Detail ?? removed.Error.Message);
            }

            if (!OrganizationContractValidation.IsSameRef(removed.Value.Organization, organization))
            {
                return Failure(
                    ErrorCode.ValidationFailed,
                    OrganizationErrorReasons.SnapshotEventInvalid,
                    "Stored member-removed event organization does not match its record.");
            }

            if (expectedMember is { } removedMember &&
                !OrganizationContractValidation.IsSameRef(removed.Value.Member, removedMember))
            {
                return Failure(
                    ErrorCode.ValidationFailed,
                    OrganizationErrorReasons.SnapshotEventInvalid,
                    "Stored member-removed event member does not match its idempotency record.");
            }

            return Result<Unit>.Success(Unit.Value);
        }

        private static Result<Unit> ValidatePendingEvents(
            OrganizationStoreSnapshot snapshot,
            IReadOnlyDictionary<ObjectRef, OrganizationRecordSnapshot> organizations)
        {
            HashSet<EventId> eventIds = new();
            uint? previousSequence = null;
            foreach (EventEnvelope? envelope in snapshot.PendingEvents)
            {
                if (envelope is null)
                {
                    return Failure(
                        ErrorCode.ValidationFailed,
                        OrganizationErrorReasons.SnapshotEventInvalid,
                        "Snapshot contains a null pending event.");
                }

                if (envelope.Source is not { } source ||
                    !organizations.ContainsKey(source))
                {
                    return Failure(
                        ErrorCode.ValidationFailed,
                        OrganizationErrorReasons.SnapshotEventInvalid,
                        "Pending event source organization is missing from the snapshot.");
                }

                Result<Unit> common = ValidateEnvelopeCommon(
                    envelope,
                    snapshot.World,
                    source,
                    requireKnownOrganization: true,
                    snapshot.NextEventSequence);
                if (!common.IsSuccess)
                {
                    return common;
                }

                if (envelope.Causality.Value.IsEmpty)
                {
                    return Failure(
                        ErrorCode.ValidationFailed,
                        OrganizationErrorReasons.SnapshotEventInvalid,
                        "Pending event causality identifier is empty.");
                }

                if (!eventIds.Add(envelope.Id))
                {
                    return Failure(
                        ErrorCode.DuplicateIdentity,
                        OrganizationErrorReasons.SnapshotDuplicateIdentity,
                        "Snapshot contains duplicate pending event identifiers.");
                }

                if (previousSequence.HasValue && envelope.Sequence <= previousSequence.Value)
                {
                    return Failure(
                        ErrorCode.ValidationFailed,
                        OrganizationErrorReasons.SnapshotEventSequenceInvalid,
                        "Snapshot pending events are not in strictly increasing sequence order.");
                }

                previousSequence = envelope.Sequence;
                bool added = envelope.Type == new EventTypeId(OrganizationEventSchemas.MemberAddedTypeIdValue);
                Result<Unit> typed = ValidateTypedMemberEvent(envelope, added, source, null);
                if (!typed.IsSuccess)
                {
                    return typed;
                }
            }

            return Result<Unit>.Success(Unit.Value);
        }

        private static Result<Unit> ValidateEnvelopeCommon(
            EventEnvelope envelope,
            WorldId snapshotWorld,
            ObjectRef organization,
            bool requireKnownOrganization,
            uint nextEventSequence)
        {
            _ = requireKnownOrganization;
            if (envelope.Id.Value.IsEmpty)
            {
                return Failure(
                    ErrorCode.ValidationFailed,
                    OrganizationErrorReasons.SnapshotEventInvalid,
                    "Snapshot event identifier is empty.");
            }

            if (envelope.World != snapshotWorld)
            {
                return Failure(
                    ErrorCode.WrongWorld,
                    OrganizationErrorReasons.SnapshotWorldMismatch,
                    "Snapshot event belongs to a different world.");
            }

            if (envelope.SimulationTick < 0 ||
                envelope.TimeDomain != OrganizationEventSchemas.SimulationTickTimeDomain ||
                envelope.DomainTimestamp != envelope.SimulationTick ||
                envelope.CausalDepth != 0 ||
                envelope.ParentEvent.HasValue ||
                envelope.Source is not { } source ||
                !OrganizationContractValidation.IsSameRef(source, organization))
            {
                return Failure(
                    ErrorCode.ValidationFailed,
                    OrganizationErrorReasons.SnapshotEventInvalid,
                    "Snapshot event envelope metadata is invalid.");
            }

            if (envelope.Sequence >= nextEventSequence)
            {
                return Failure(
                    ErrorCode.ValidationFailed,
                    OrganizationErrorReasons.SnapshotEventSequenceInvalid,
                    "Snapshot event sequence is not below the next event sequence.");
            }

            return Result<Unit>.Success(Unit.Value);
        }

        private static int CompareIdempotencyRecords(
            OrganizationIdempotencyRecord left,
            OrganizationIdempotencyRecord right)
        {
            int comparison = left.IdempotencyKey.CompareTo(right.IdempotencyKey);
            return comparison != 0 ? comparison : left.CommandId.CompareTo(right.CommandId);
        }

        private static Result<Unit> InvalidLedger(string message)
            => Failure(
                ErrorCode.ValidationFailed,
                OrganizationErrorReasons.InvalidSnapshot,
                message);

        private static Result<Unit> SchemaMismatchError(
            SchemaId actual,
            int actualVersion,
            SchemaId expected)
            => Failure(
                ErrorCode.SchemaMismatch,
                OrganizationErrorReasons.SnapshotEventInvalid,
                $"Stored command schema '{actual.Value}' version {actualVersion} is not expected '{expected.Value}'.");

        private static Result<Unit> Failure(ErrorCode code, string message, string? detail = null)
            => Result<Unit>.Failure(new GsrError(code, message, detail));
    }
}

namespace Gsr.Domains.Organization.Runtime
{
    using Gsr.Domains.Organization.Contracts;

    /// <summary>
    /// Snapshot participant for organization aggregate state. Captures one required schema-versioned chunk with
    /// deterministic binary payload bytes and SHA-256 checksum. The payload contains organization policies/states/
    /// versions/state payloads, idempotency records, owned modifiers, diagnostics and pending committed events, but
    /// never copies the Relation adjacency graph: relations are persisted exclusively by Relation persistence.
    /// Restore phases validate schema, checksum, payload invariants, identity directory bindings, relation
    /// consistency and modifier ownership before accepting a restored state.
    /// </summary>
    public sealed class OrganizationSnapshotParticipant : ISnapshotParticipant
    {
        private readonly OrganizationCommandHandler _handler;

        public OrganizationSnapshotParticipant(OrganizationCommandHandler handler)
        {
            ArgumentNullException.ThrowIfNull(handler);
            _handler = handler;
        }

        /// <inheritdoc />
        public string ParticipantId => OrganizationSnapshotSchema.ParticipantIdValue;

        /// <inheritdoc />
        public int CaptureOrder => OrganizationSnapshotSchema.CaptureOrderValue;

        /// <inheritdoc />
        public IReadOnlyList<SnapshotChunk> Capture(in SnapshotContext context)
        {
            Result<Unit> contextValidation = SnapshotContractValidator.ValidateContext(context);
            if (!contextValidation.IsSuccess)
            {
                throw new InvalidOperationException(
                    $"Cannot capture organization snapshot: {contextValidation.Error.Message} " +
                    $"{contextValidation.Error.Detail}".Trim());
            }

            Result<OrganizationStoreSnapshot> snapshotResult = _handler.ExportSnapshot(context.WorldId);
            if (!snapshotResult.IsSuccess)
            {
                throw new InvalidOperationException(
                    $"Cannot capture organization snapshot: {snapshotResult.Error.Message} " +
                    $"{snapshotResult.Error.Detail}".Trim());
            }

            Result<byte[]> encoded = OrganizationStoreSnapshotCodec.Encode(snapshotResult.Value);
            if (!encoded.IsSuccess)
            {
                throw new InvalidOperationException(
                    $"Cannot encode organization snapshot: {encoded.Error.Message} " +
                    $"{encoded.Error.Detail}".Trim());
            }

            byte[] payload = encoded.Value;
            SnapshotChunk chunk = new(
                OrganizationSnapshotSchema.ChunkId,
                OrganizationSnapshotSchema.Schema,
                OrganizationSnapshotSchema.SchemaVersion,
                OrganizationSnapshotSchema.OwnerModuleIdValue,
                true,
                payload,
                OrganizationSnapshotSchema.ComputeChecksum(payload));
            Result<Unit> chunkValidation = SnapshotContractValidator.ValidateChunk(chunk);
            if (!chunkValidation.IsSuccess)
            {
                throw new InvalidOperationException(
                    $"Cannot capture organization snapshot: {chunkValidation.Error.Message}");
            }

            return Array.AsReadOnly(new[] { chunk });
        }

        /// <inheritdoc />
        public Result<Unit> RestorePrimary(
            in SnapshotContext context,
            IReadOnlyList<SnapshotChunk> chunks,
            IRestoreIdentityDirectory identities)
        {
            Result<Unit> contextValidation = SnapshotContractValidator.ValidateContext(context);
            if (!contextValidation.IsSuccess)
            {
                return contextValidation;
            }

            if (identities is null)
            {
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.InvalidArgument,
                    OrganizationErrorReasons.MissingRestoreIdentity,
                    "Restore identity directory is null."));
            }

            Result<Unit> chunksValidation = SnapshotContractValidator.ValidateChunks(chunks);
            if (!chunksValidation.IsSuccess)
            {
                return chunksValidation;
            }

            SnapshotChunk? selected = null;
            foreach (SnapshotChunk? chunk in chunks)
            {
                if (chunk is null)
                {
                    return Result<Unit>.Failure(new GsrError(
                        ErrorCode.InvalidArgument,
                        OrganizationErrorReasons.SnapshotChunkInvalid,
                        "Snapshot chunk list contains a null chunk."));
                }

                if (chunk.Schema != OrganizationSnapshotSchema.Schema)
                {
                    return Result<Unit>.Failure(new GsrError(
                        ErrorCode.SchemaMismatch,
                        OrganizationErrorReasons.SnapshotSchemaMismatch,
                        $"Unknown organization snapshot schema '{chunk.Schema.Value}'."));
                }

                if (chunk.SchemaVersion != OrganizationSnapshotSchema.SchemaVersion)
                {
                    return Result<Unit>.Failure(new GsrError(
                        ErrorCode.SchemaMismatch,
                        OrganizationErrorReasons.SnapshotSchemaMismatch,
                        $"Unsupported organization snapshot schema version {chunk.SchemaVersion}."));
                }

                if (!string.Equals(
                        chunk.OwnerModuleId,
                        OrganizationSnapshotSchema.OwnerModuleIdValue,
                        StringComparison.Ordinal) ||
                    !chunk.Required ||
                    chunk.ChunkId != OrganizationSnapshotSchema.ChunkId)
                {
                    return Result<Unit>.Failure(new GsrError(
                        ErrorCode.ValidationFailed,
                        OrganizationErrorReasons.SnapshotChunkInvalid,
                        "Organization snapshot chunk metadata is invalid."));
                }

                if (!OrganizationSnapshotSchema.MatchesChecksum(chunk.Payload.Span, chunk.Checksum))
                {
                    return Result<Unit>.Failure(new GsrError(
                        ErrorCode.CorruptData,
                        OrganizationErrorReasons.SnapshotChecksumMismatch,
                        "Organization snapshot chunk checksum does not match its payload."));
                }

                selected = chunk;
            }

            if (selected is null)
            {
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.ValidationFailed,
                    OrganizationErrorReasons.SnapshotChunkMissing,
                    "Required organization snapshot chunk is missing."));
            }

            Result<OrganizationStoreSnapshot> decoded = OrganizationStoreSnapshotCodec.Decode(selected.Payload);
            if (!decoded.IsSuccess)
            {
                return Result<Unit>.Failure(decoded.Error);
            }

            Result<Unit> snapshotValidation =
                OrganizationStoreSnapshotValidator.Validate(decoded.Value, context.WorldId);
            if (!snapshotValidation.IsSuccess)
            {
                return snapshotValidation;
            }

            foreach (OrganizationRecordSnapshot organization in decoded.Value.Organizations)
            {
                RestoreLocator locator = new(
                    organization.Organization.Kind,
                    new RestoreStoreId(OrganizationSnapshotSchema.StoreIdValue),
                    organization.Organization.Id);
                Result<Unit> added = identities.Add(organization.Organization, locator);
                if (!added.IsSuccess)
                {
                    return added;
                }
            }

            return _handler.RestoreSnapshot(decoded.Value, context.WorldId);
        }

        /// <inheritdoc />
        public Result<Unit> RestoreReferences(in SnapshotContext context, IRestoreIdentityDirectory identities)
        {
            Result<Unit> contextValidation = SnapshotContractValidator.ValidateContext(context);
            if (!contextValidation.IsSuccess)
            {
                return contextValidation;
            }

            return _handler.ValidateRestoredReferences(identities);
        }

        /// <inheritdoc />
        public Result<Unit> ValidateRestored(in SnapshotContext context)
        {
            Result<Unit> contextValidation = SnapshotContractValidator.ValidateContext(context);
            if (!contextValidation.IsSuccess)
            {
                return contextValidation;
            }

            return _handler.ValidateRestoredState(context.WorldId);
        }
    }
}
