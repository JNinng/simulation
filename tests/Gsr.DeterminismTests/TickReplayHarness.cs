using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using Gsr.Abstractions.Commands;
using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Messages;
using Gsr.Abstractions.Random;
using Gsr.Abstractions.Results;
using Gsr.Abstractions.Serialization;
using Gsr.Events.Contracts;
using Gsr.Events.Runtime;
using Gsr.Persistence.Contracts;
using Gsr.Persistence.Json;
using Gsr.Persistence.Runtime;
using Gsr.Runtime.Commands;
using Gsr.Runtime.Execution;
using Gsr.Runtime.Random;
using Gsr.Runtime.Worlds;
using Gsr.Scheduling.Contracts;
using Gsr.Scheduling.Runtime;
using Gsr.Time.Contracts;
using Gsr.Time.Runtime;

namespace Gsr.DeterminismTests.Harness;

/// <summary>Stable schema, type, and participant identities used by the replay harness.</summary>
public static class ReplayHarnessConstants
{
    public const string ParticipantId = "gsr.test.replay";
    public const string SnapshotSchemaValue = "gsr.test.replay.snapshot";
    public const int SnapshotSchemaVersion = 1;
    public const int CommandSchemaVersion = 1;
    public const string AppliedEventTypeId = "gsr.test.replay.applied";
    public const string TimerEventTypeId = "gsr.test.replay.timer-fired";
    public const string ReplaySystemSource = "gsr.test.replay.system";

    public static SchemaId CommandSchema { get; } = new("gsr.test.replay.command");

    public static SchemaId AppliedEventPayloadSchema { get; } = new("gsr.test.replay.applied-payload");

    public static EventTypeId AppliedEventType { get; } = new(AppliedEventTypeId);

    public static SchemaId TimerPayloadSchema { get; } = new("gsr.test.replay.timer-payload");

    public static EventTypeId TimerEventType { get; } = new(TimerEventTypeId);

    public static SchemaId SnapshotSchema { get; } = new(SnapshotSchemaValue);

    public static SchemaId EnvironmentStateSchema { get; } = new("gsr.test.replay.environment");

    public static SchemaId WorldStateSchema { get; } = new("gsr.test.replay.world");

    public static SchemaId EntityStateSchema { get; } = new("gsr.test.replay.entity");

    public static SchemaId GlobalStateSchema { get; } = new("gsr.test.replay.global");

    public static SchemaId TimeStateSchema { get; } = new("gsr.test.replay.time");

    public static SchemaId RngStreamSchema { get; } = new("gsr.test.replay.rng");

    public static SchemaId TimerStateSchema { get; } = new("gsr.test.replay.timers");

    public static SchemaId EventQueueStateSchema { get; } = new("gsr.test.replay.event-queue");

    public static SchemaId CommandOrderSchema { get; } = new("gsr.test.replay.command-order");

    public static SchemaId EventOrderSchema { get; } = new("gsr.test.replay.event-order");

    public static SchemaId ExternalPrefixSchema { get; } = new("gsr.test.replay.external-prefix");

    public static SchemaId TimerRecordSchema { get; } = new("gsr.test.replay.timer-record");

    public static TimeDomainId GameDomain { get; } = new("gsr.replay.game");

    public static ObjectKindId EntityKind { get; } = ObjectKindId.Create("gsr.replay.entity").Value;

    public static TimerKindId TimerKind { get; } = new("gsr.replay.timer");

    internal static StableId WorldFieldStableId { get; } = new(0xF001, 1);

    internal static StableId GlobalFieldStableId { get; } = new(0xF002, 1);

    internal static StableId TimeFieldStableId { get; } = new(0xF003, 1);

    internal static StableId TimerFieldStableId { get; } = new(0xF004, 1);

    internal static StableId EventQueueFieldStableId { get; } = new(0xF005, 1);

    internal static StableId CommandOrderStableId { get; } = new(0xF006, 1);

    internal static StableId EventOrderStableId { get; } = new(0xF007, 1);

    internal static StableId EnvironmentFieldStableId { get; } = new(0xF008, 1);

    internal static StableId SubscriberAppliedEventId { get; } = new(0x700, 1);

    internal static StableId SubscriberTimerEventId { get; } = new(0x700, 2);

    internal static StableId SystemSourceId { get; } = new(0x900, 1);

    internal static StableId HostInputProcessorStableId { get; } = new(0xA001, 1);

    internal static string FormatStableId(StableId id)
    {
        return string.Create(CultureInfo.InvariantCulture, $"{id.High:x16}:{id.Low:x16}");
    }
}

/// <summary>Fixed Mod identity/version/content hash entry for the replay input record.</summary>
public sealed record ModVersion(string ModId, string Version, string ContentHash);

/// <summary>Fixed deterministic processor and runtime configuration for a replay run.</summary>
public sealed record ReplayProcessorConfig(
    int ParallelReadProcessors,
    int RngDrawsPerTick,
    int ResolveProcessors,
    bool EnableCausalFollowUp,
    int EventQueueCapacity,
    int MaxEventsPerTick,
    int MaxCommandsPerTick,
    int MaxCausalRounds,
    int TimerCount,
    long TimerDueTick,
    long TimerPeriodTicks)
{
    internal Result<Unit> Validate()
    {
        if (ParallelReadProcessors is < 1 or > 16)
        {
            return Failure("ParallelReadProcessors must be between 1 and 16.");
        }

        if (RngDrawsPerTick is < 0 or > 64)
        {
            return Failure("RngDrawsPerTick must be between 0 and 64.");
        }

        if (ResolveProcessors is < 1 or > 8)
        {
            return Failure("ResolveProcessors must be between 1 and 8.");
        }

        if (EventQueueCapacity <= 0)
        {
            return Failure("EventQueueCapacity must be positive.");
        }

        if (MaxEventsPerTick <= 0)
        {
            return Failure("MaxEventsPerTick must be positive.");
        }

        if (MaxCommandsPerTick <= 0)
        {
            return Failure("MaxCommandsPerTick must be positive.");
        }

        if (MaxCausalRounds is < 1 or > 8)
        {
            return Failure("MaxCausalRounds must be between 1 and 8.");
        }

        if (TimerCount is < 0 or > 16)
        {
            return Failure("TimerCount must be between 0 and 16.");
        }

        if (TimerCount > 0 && TimerDueTick < 1)
        {
            return Failure("TimerDueTick must be at least 1 when timers are configured.");
        }

        if (TimerPeriodTicks < 0)
        {
            return Failure("TimerPeriodTicks must be non-negative.");
        }

        return Result<Unit>.Success(Unit.Value);
    }

    private static Result<Unit> Failure(string message)
    {
        return Result<Unit>.Failure(new GsrError(ErrorCode.ValidationFailed, message));
    }
}

/// <summary>Initial persisted entity component values for the replay world.</summary>
public sealed record ReplayEntitySeed(
    StableId StableId,
    long Counter,
    long Energy,
    long Digest,
    long Version);

/// <summary>Initial authoritative domain state DTO supplied as the fixed initial snapshot.</summary>
public sealed record ReplayInitialState(
    IReadOnlyList<ReplayEntitySeed> Entities,
    long GlobalCounter);

/// <summary>
/// Strongly typed external/processor command consumed by the replay pipeline. Domain fields are explicit;
/// schema-versioned payload bytes are not used in place of typed command values.
/// </summary>
public sealed record ReplayCommand(
    CommandId Id,
    SchemaId Schema,
    int SchemaVersion,
    long TargetTick,
    StableId TargetEntity,
    long Delta,
    long Tag,
    IdempotencyKey IdempotencyKey,
    CausalityId Causality,
    EventId? ParentEvent,
    ushort CausalDepth) : ICommand;

/// <summary>
/// Complete fixed input record for deterministic replay: runtime/content/mod identity, world seed, initial
/// state DTO, external command stream, determinism profile, processor configuration, and worker count.
/// </summary>
public sealed record ReplayInput(
    string RuntimeVersion,
    string ContentSetHash,
    IReadOnlyList<ModVersion> ModVersions,
    WorldId WorldId,
    ulong WorldEpoch,
    ulong WorldSeed,
    ReplayInitialState InitialState,
    IReadOnlyList<ReplayCommand> ExternalCommands,
    string DeterminismProfile,
    ReplayProcessorConfig ProcessorConfig,
    int WorkerCount);

/// <summary>One committed command order entry observed from the real commit coordinator.</summary>
public sealed record ReplayCommandOrderEntry(
    CommandOrderKey OrderKey,
    CommandId CommandId,
    ushort? CausalRound,
    bool Accepted,
    ErrorCode ErrorCode);

/// <summary>One dispatched event order entry observed when the real event queue dequeues the event.</summary>
public sealed record ReplayEventOrderEntry(
    EventId EventId,
    EventTypeId Type,
    long SimulationTick,
    ushort CausalRound,
    uint Sequence,
    SchemaId Schema,
    int SchemaVersion,
    ushort CausalDepth);

/// <summary>RNG stream state/draw count captured at a tick checkpoint.</summary>
public sealed record ReplayRngTrace(RngStreamKey StreamKey, RngStateDto State);

/// <summary>Per-tick transaction/domain and snapshot checkpoint metadata.</summary>
public sealed record ReplayCheckpoint(
    long Tick,
    StateHash CheckpointHash,
    long DomainVersion,
    int EntityCount,
    int CommandCount,
    int EventCount,
    long SnapshotGeneration);

/// <summary>Complete per-tick observation trace produced by a replay run.</summary>
public sealed record ReplayTickTrace(
    long Tick,
    StateHash StateHash,
    ReplayCheckpoint Checkpoint,
    IReadOnlyList<ReplayCommandOrderEntry> CommandOrder,
    IReadOnlyList<ReplayEventOrderEntry> EventOrder,
    IReadOnlyList<ReplayRngTrace> RngStates);

/// <summary>Result of saving one deterministic snapshot checkpoint at the completed tick.</summary>
public sealed record SnapshotCaptureCheckpoint(
    long Tick,
    StateHash StateHash,
    SnapshotManifest Manifest)
{
    public string AggregateChecksum => Manifest.AggregateChecksum;
}

/// <summary>Strongly typed outcome of a snapshot restore attempt, including phase diagnostics on failure.</summary>
public sealed record ReplayRestoreResult(
    bool Succeeded,
    TickReplayHarness? Harness,
    WorldRestoreReport? RestoreReport,
    SnapshotManifest? Manifest,
    GsrError Error);

/// <summary>One order-sequence difference between two runs at a tick.</summary>
public sealed record ReplayOrderDifference(
    long Tick,
    string SequenceKind,
    int ExpectedIndex,
    int ActualIndex,
    string Description);

/// <summary>Strongly typed run/trajectory comparison with earliest divergence and field/order diagnostics.</summary>
public sealed class ReplayRunDiff
{
    public ReplayRunDiff(
        bool isEquivalent,
        long? earliestDivergenceTick,
        StateHash? expectedHash,
        StateHash? actualHash,
        IEnumerable<StateFieldDifference> fieldDifferences,
        IEnumerable<ReplayOrderDifference> orderDifferences,
        string summary)
    {
        ArgumentNullException.ThrowIfNull(fieldDifferences);
        ArgumentNullException.ThrowIfNull(orderDifferences);
        ArgumentNullException.ThrowIfNull(summary);
        List<StateFieldDifference> copiedFields = new();
        foreach (StateFieldDifference? difference in fieldDifferences)
        {
            if (difference is null)
            {
                throw new ArgumentException("Field difference list contains a null entry.", nameof(fieldDifferences));
            }

            copiedFields.Add(difference);
        }

        List<ReplayOrderDifference> copiedOrder = new();
        foreach (ReplayOrderDifference? difference in orderDifferences)
        {
            if (difference is null)
            {
                throw new ArgumentException("Order difference list contains a null entry.", nameof(orderDifferences));
            }

            copiedOrder.Add(difference);
        }

        IsEquivalent = isEquivalent;
        EarliestDivergenceTick = earliestDivergenceTick;
        ExpectedHash = expectedHash;
        ActualHash = actualHash;
        FieldDifferences = Array.AsReadOnly(copiedFields.ToArray());
        OrderDifferences = Array.AsReadOnly(copiedOrder.ToArray());
        Summary = summary;
    }

    public bool IsEquivalent { get; }

    public long? EarliestDivergenceTick { get; }

    public StateHash? ExpectedHash { get; }

    public StateHash? ActualHash { get; }

    public IReadOnlyList<StateFieldDifference> FieldDifferences { get; }

    public IReadOnlyList<ReplayOrderDifference> OrderDifferences { get; }

    public string Summary { get; }
}

/// <summary>Strongly typed outcome and trajectory of one replay run segment.</summary>
public sealed class ReplayRunResult
{
    public ReplayRunResult(
        WorldId worldId,
        long startTick,
        long completedTick,
        bool succeeded,
        TickStatus finalStatus,
        GsrError? failure,
        StateTrajectory trajectory,
        IEnumerable<ReplayTickTrace> ticks,
        StateHash overallStateHash,
        IEnumerable<GsrError> diagnostics)
    {
        ArgumentNullException.ThrowIfNull(trajectory);
        ArgumentNullException.ThrowIfNull(ticks);
        ArgumentNullException.ThrowIfNull(overallStateHash);
        ArgumentNullException.ThrowIfNull(diagnostics);
        List<ReplayTickTrace> copiedTicks = new();
        foreach (ReplayTickTrace? tick in ticks)
        {
            if (tick is null)
            {
                throw new ArgumentException("Tick trace list contains a null entry.", nameof(ticks));
            }

            copiedTicks.Add(tick);
        }

        List<GsrError> copiedDiagnostics = new();
        foreach (GsrError diagnostic in diagnostics)
        {
            copiedDiagnostics.Add(diagnostic);
        }

        WorldId = worldId;
        StartTick = startTick;
        CompletedTick = completedTick;
        Succeeded = succeeded;
        FinalStatus = finalStatus;
        Failure = failure;
        Trajectory = trajectory;
        Ticks = Array.AsReadOnly(copiedTicks.ToArray());
        OverallStateHash = overallStateHash;
        Diagnostics = Array.AsReadOnly(copiedDiagnostics.ToArray());
    }

    public WorldId WorldId { get; }

    public long StartTick { get; }

    public long CompletedTick { get; }

    public bool Succeeded { get; }

    public TickStatus FinalStatus { get; }

    public GsrError? Failure { get; }

    public StateTrajectory Trajectory { get; }

    public IReadOnlyList<ReplayTickTrace> Ticks { get; }

    public StateHash OverallStateHash { get; }

    public IReadOnlyList<GsrError> Diagnostics { get; }

    public ReplayRunResult Slice(long fromTick, long? toTick = null)
    {
        List<ReplayTickTrace> selectedTicks = new();
        for (int index = 0; index < Ticks.Count; index++)
        {
            ReplayTickTrace tick = Ticks[index];
            if (tick.Tick < fromTick)
            {
                continue;
            }

            if (toTick.HasValue && tick.Tick > toTick.Value)
            {
                break;
            }

            selectedTicks.Add(tick);
        }

        StateTrajectory slicedTrajectory = Trajectory.Slice(fromTick, toTick);
        return new ReplayRunResult(
            WorldId,
            selectedTicks.Count > 0 ? selectedTicks[0].Tick : fromTick,
            selectedTicks.Count > 0 ? selectedTicks[^1].Tick : fromTick,
            Succeeded,
            FinalStatus,
            Failure,
            slicedTrajectory,
            selectedTicks,
            slicedTrajectory.ComputeOverallHash(),
            Diagnostics);
    }
}

internal sealed record ReplayEntitySnapshot(
    StableId StableId,
    long Counter,
    long Energy,
    long Digest,
    long Version);

internal sealed record ReplayRngStreamSnapshot(
    StableId OwnerId,
    string StreamName,
    int StreamVersion,
    RngStateDto State);

internal sealed record ReplaySnapshotDto(
    int FormatVersion,
    WorldId WorldId,
    ulong WorldSeed,
    long CompletedTick,
    string RuntimeVersion,
    string ContentSetHash,
    string DeterminismProfile,
    IReadOnlyList<ModVersion> ModVersions,
    ReplayProcessorConfig ProcessorConfig,
    string ExternalInputPrefixHash,
    long GlobalCounter,
    IReadOnlyList<ReplayEntitySnapshot> Entities,
    IReadOnlyList<ReplayRngStreamSnapshot> RngStreams,
    IReadOnlyList<TimeDomainState> TimeDomains,
    TimerSnapshot TimerSnapshot,
    EventQueueSnapshot EventQueueSnapshot);

internal sealed class ReplayBinaryWriter
{
    private readonly MemoryStream _stream = new();

    public void WriteBool(bool value)
    {
        _stream.WriteByte(value ? (byte)1 : (byte)0);
    }

    public void WriteInt32(int value)
    {
        Span<byte> buffer = stackalloc byte[sizeof(int)];
        BinaryPrimitives.WriteInt32LittleEndian(buffer, value);
        _stream.Write(buffer);
    }

    public void WriteInt64(long value)
    {
        Span<byte> buffer = stackalloc byte[sizeof(long)];
        BinaryPrimitives.WriteInt64LittleEndian(buffer, value);
        _stream.Write(buffer);
    }

    public void WriteUInt64(ulong value)
    {
        Span<byte> buffer = stackalloc byte[sizeof(ulong)];
        BinaryPrimitives.WriteUInt64LittleEndian(buffer, value);
        _stream.Write(buffer);
    }

    public void WriteString(string value)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(value);
        WriteInt32(bytes.Length);
        _stream.Write(bytes, 0, bytes.Length);
    }

    public void WriteBytes(ReadOnlySpan<byte> value)
    {
        WriteInt32(value.Length);
        _stream.Write(value);
    }

    public void WriteWorldId(WorldId value)
    {
        WriteUInt64(value.High);
        WriteUInt64(value.Low);
    }

    public void WriteStableId(StableId value)
    {
        WriteUInt64(value.High);
        WriteUInt64(value.Low);
    }

    public void WriteObjectRef(ObjectRef? value)
    {
        if (!value.HasValue)
        {
            WriteBool(false);
            return;
        }

        WriteBool(true);
        WriteWorldId(value.Value.World);
        WriteString(value.Value.Kind.Value);
        WriteStableId(value.Value.Id);
    }

    public void WriteEventId(EventId? value)
    {
        if (!value.HasValue)
        {
            WriteBool(false);
            return;
        }

        WriteBool(true);
        WriteStableId(value.Value.Value);
    }

    public void WriteTimeDomainId(TimeDomainId value) => WriteString(value.Value);

    public void WriteSchemaId(SchemaId value) => WriteString(value.Value);

    public void WriteEventTypeId(EventTypeId value) => WriteString(value.Value);

    public byte[] ToArray() => _stream.ToArray();
}

internal sealed class ReplayBinaryReader
{
    private readonly ReadOnlyMemory<byte> _data;
    private int _position;

    public ReplayBinaryReader(ReadOnlyMemory<byte> data)
    {
        _data = data;
    }

    public int Remaining => _data.Length - _position;

    public bool ReadBool()
    {
        byte value = ReadByte();
        return value switch
        {
            0 => false,
            1 => true,
            _ => throw new InvalidDataException("Boolean value must be 0 or 1."),
        };
    }

    public byte ReadByte()
    {
        EnsureAvailable(1);
        byte value = _data.Span[_position];
        _position++;
        return value;
    }

    public int ReadInt32()
    {
        EnsureAvailable(sizeof(int));
        int value = BinaryPrimitives.ReadInt32LittleEndian(_data.Span.Slice(_position, sizeof(int)));
        _position += sizeof(int);
        return value;
    }

    public long ReadInt64()
    {
        EnsureAvailable(sizeof(long));
        long value = BinaryPrimitives.ReadInt64LittleEndian(_data.Span.Slice(_position, sizeof(long)));
        _position += sizeof(long);
        return value;
    }

    public ulong ReadUInt64()
    {
        EnsureAvailable(sizeof(ulong));
        ulong value = BinaryPrimitives.ReadUInt64LittleEndian(_data.Span.Slice(_position, sizeof(ulong)));
        _position += sizeof(ulong);
        return value;
    }

    public string ReadString()
    {
        int length = ReadInt32();
        if (length < 0)
        {
            throw new InvalidDataException("String length is negative.");
        }

        EnsureAvailable(length);
        byte[] bytes = _data.Span.Slice(_position, length).ToArray();
        _position += length;
        try
        {
            return new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true).GetString(bytes);
        }
        catch (DecoderFallbackException exception)
        {
            throw new InvalidDataException("String payload is not valid UTF-8.", exception);
        }
    }

    public byte[] ReadBytes()
    {
        int length = ReadInt32();
        if (length < 0)
        {
            throw new InvalidDataException("Byte array length is negative.");
        }

        EnsureAvailable(length);
        byte[] bytes = _data.Span.Slice(_position, length).ToArray();
        _position += length;
        return bytes;
    }

    public WorldId ReadWorldId()
    {
        return new WorldId(ReadUInt64(), ReadUInt64());
    }

    public StableId ReadStableId()
    {
        return new StableId(ReadUInt64(), ReadUInt64());
    }

    public ObjectRef? ReadObjectRef()
    {
        if (!ReadBool())
        {
            return null;
        }

        WorldId world = ReadWorldId();
        Result<ObjectKindId> kindResult = ObjectKindId.Create(ReadString());
        if (!kindResult.IsSuccess)
        {
            throw new InvalidDataException("ObjectRef kind identifier is invalid.");
        }

        StableId id = ReadStableId();
        Result<ObjectRef> referenceResult = ObjectRef.Create(world, kindResult.Value, id);
        if (!referenceResult.IsSuccess)
        {
            throw new InvalidDataException("ObjectRef identity is invalid.");
        }

        return referenceResult.Value;
    }

    public EventId? ReadEventId()
    {
        if (!ReadBool())
        {
            return null;
        }

        return new EventId(ReadStableId());
    }

    public TimeDomainId ReadTimeDomainId() => new(ReadString());

    public SchemaId ReadSchemaId() => new(ReadString());

    public EventTypeId ReadEventTypeId() => new(ReadString());

    public int ReadCount(string label, int maximum)
    {
        int count = ReadInt32();
        if (count < 0 || count > maximum)
        {
            throw new InvalidDataException(
                string.Create(CultureInfo.InvariantCulture, $"{label} count {count} is outside [0, {maximum}]."));
        }

        return count;
    }

    private void EnsureAvailable(int count)
    {
        if (count < 0 || _position > _data.Length - count)
        {
            throw new InvalidDataException("Unexpected end of binary payload.");
        }
    }
}

internal static class ReplayCanonicalCodec
{
    private const string SnapshotDtoHeader = "GSR-REPLAY-SNAPSHOT-DTO";

    public const int SnapshotDtoFormatVersion = 1;

    public static byte[] EncodeRngState(RngStateDto state)
    {
        ReplayBinaryWriter writer = new();
        WriteRngState(writer, state);
        return writer.ToArray();
    }

    public static void WriteRngState(ReplayBinaryWriter writer, RngStateDto state)
    {
        writer.WriteString(state.AlgorithmId);
        writer.WriteInt32(state.AlgorithmVersion);
        writer.WriteString(state.SeedDerivationId);
        writer.WriteInt32(state.SeedDerivationVersion);
        writer.WriteUInt64(state.S0);
        writer.WriteUInt64(state.S1);
        writer.WriteUInt64(state.S2);
        writer.WriteUInt64(state.S3);
        writer.WriteUInt64(state.DrawCount);
    }

    public static RngStateDto ReadRngState(ReplayBinaryReader reader)
    {
        return new RngStateDto(
            reader.ReadString(),
            reader.ReadInt32(),
            reader.ReadString(),
            reader.ReadInt32(),
            reader.ReadUInt64(),
            reader.ReadUInt64(),
            reader.ReadUInt64(),
            reader.ReadUInt64(),
            reader.ReadUInt64());
    }

    public static void WriteTimeDomainState(ReplayBinaryWriter writer, TimeDomainState state)
    {
        writer.WriteTimeDomainId(state.Id);
        writer.WriteInt64(state.ElapsedUnits);
        writer.WriteInt64(state.Remainder);
        writer.WriteInt64(state.Rate.Numerator);
        writer.WriteInt64(state.Rate.Denominator);
        writer.WriteBool(state.IsPaused);
        writer.WriteInt32((int)state.PausePolicy);
        writer.WriteInt64(state.LastAdvancedTick);
    }

    public static TimeDomainState ReadTimeDomainState(ReplayBinaryReader reader)
    {
        TimeDomainId id = reader.ReadTimeDomainId();
        long elapsed = reader.ReadInt64();
        long remainder = reader.ReadInt64();
        long numerator = reader.ReadInt64();
        long denominator = reader.ReadInt64();
        bool paused = reader.ReadBool();
        int pausePolicy = reader.ReadInt32();
        long lastAdvancedTick = reader.ReadInt64();
        if (pausePolicy is not (byte)TimeDomainPausePolicy.Freeze and not (byte)TimeDomainPausePolicy.Continue)
        {
            throw new InvalidDataException("Time domain pause policy is not defined.");
        }

        return new TimeDomainState(
            id,
            elapsed,
            remainder,
            new RationalRate(numerator, denominator),
            paused,
            (TimeDomainPausePolicy)pausePolicy,
            lastAdvancedTick);
    }

    public static void WriteTimerRecord(ReplayBinaryWriter writer, TimerRecord record)
    {
        writer.WriteStableId(record.Id.Value);
        writer.WriteObjectRef(record.Owner);
        writer.WriteString(record.TimerKind.Value);
        writer.WriteTimeDomainId(record.Domain);
        writer.WriteInt64(record.DueUnits);
        writer.WriteBool(record.PeriodUnits.HasValue);
        if (record.PeriodUnits.HasValue)
        {
            writer.WriteInt64(record.PeriodUnits.Value);
        }

        writer.WriteInt32((int)record.RepeatPolicy);
        writer.WriteInt32((int)record.CatchUpPolicy);
        writer.WriteSchemaId(record.Schema);
        writer.WriteInt32(record.SchemaVersion);
        writer.WriteBytes(record.Payload.Span);
        writer.WriteBool(record.PauseWithOwner);
        writer.WriteInt32(record.Sequence);
    }

    public static TimerRecord ReadTimerRecord(ReplayBinaryReader reader)
    {
        TimerId id = new(reader.ReadStableId());
        ObjectRef? owner = reader.ReadObjectRef();
        TimerKindId kind = new(reader.ReadString());
        TimeDomainId domain = reader.ReadTimeDomainId();
        long dueUnits = reader.ReadInt64();
        long? period = reader.ReadBool() ? reader.ReadInt64() : null;
        int repeatPolicy = reader.ReadInt32();
        int catchUpPolicy = reader.ReadInt32();
        SchemaId schema = reader.ReadSchemaId();
        int schemaVersion = reader.ReadInt32();
        ReadOnlyMemory<byte> payload = new(reader.ReadBytes());
        bool pauseWithOwner = reader.ReadBool();
        int sequence = reader.ReadInt32();
        if (repeatPolicy is not ((int)TimerRepeatPolicy.OneShot)
            and not ((int)TimerRepeatPolicy.FixedRate)
            and not ((int)TimerRepeatPolicy.FixedDelay))
        {
            throw new InvalidDataException("Timer repeat policy is not defined.");
        }

        if (catchUpPolicy is not ((int)TimerCatchUpPolicy.CatchUp)
            and not ((int)TimerCatchUpPolicy.Skip)
            and not ((int)TimerCatchUpPolicy.Coalesce))
        {
            throw new InvalidDataException("Timer catch-up policy is not defined.");
        }

        return new TimerRecord(
            id,
            owner,
            kind,
            domain,
            dueUnits,
            period,
            (TimerRepeatPolicy)repeatPolicy,
            (TimerCatchUpPolicy)catchUpPolicy,
            schema,
            schemaVersion,
            payload,
            pauseWithOwner,
            sequence);
    }

    public static void WriteTimerSnapshot(ReplayBinaryWriter writer, TimerSnapshot snapshot)
    {
        writer.WriteInt32(snapshot.Timers.Count);
        for (int index = 0; index < snapshot.Timers.Count; index++)
        {
            WriteTimerRecord(writer, snapshot.Timers[index]);
        }

        writer.WriteInt32(snapshot.SeenTimerIds.Count);
        for (int index = 0; index < snapshot.SeenTimerIds.Count; index++)
        {
            writer.WriteStableId(snapshot.SeenTimerIds[index].Value);
        }

        writer.WriteInt32(snapshot.TimerKinds.Count);
        for (int index = 0; index < snapshot.TimerKinds.Count; index++)
        {
            TimerKindDescriptor descriptor = snapshot.TimerKinds[index];
            writer.WriteString(descriptor.Kind.Value);
            writer.WriteInt32((int)descriptor.OwnerMissingPolicy);
        }

        writer.WriteInt32(snapshot.PausedOwners.Count);
        for (int index = 0; index < snapshot.PausedOwners.Count; index++)
        {
            writer.WriteObjectRef(snapshot.PausedOwners[index]);
        }

        writer.WriteInt32(snapshot.PausedDomains.Count);
        for (int index = 0; index < snapshot.PausedDomains.Count; index++)
        {
            writer.WriteTimeDomainId(snapshot.PausedDomains[index]);
        }
    }

    public static TimerSnapshot ReadTimerSnapshot(ReplayBinaryReader reader)
    {
        int timerCount = reader.ReadCount("Timer", 100_000);
        List<TimerRecord> timers = new(timerCount);
        for (int index = 0; index < timerCount; index++)
        {
            timers.Add(ReadTimerRecord(reader));
        }

        int seenCount = reader.ReadCount("SeenTimerId", 200_000);
        List<TimerId> seen = new(seenCount);
        for (int index = 0; index < seenCount; index++)
        {
            seen.Add(new TimerId(reader.ReadStableId()));
        }

        int kindCount = reader.ReadCount("TimerKind", 1_024);
        List<TimerKindDescriptor> kinds = new(kindCount);
        for (int index = 0; index < kindCount; index++)
        {
            TimerKindId kind = new(reader.ReadString());
            int policy = reader.ReadInt32();
            if (policy is not ((int)OwnerMissingPolicy.Remove)
                and not ((int)OwnerMissingPolicy.TransferToWorld)
                and not ((int)OwnerMissingPolicy.Keep))
            {
                throw new InvalidDataException("Owner missing policy is not defined.");
            }

            kinds.Add(new TimerKindDescriptor(kind, (OwnerMissingPolicy)policy));
        }

        int pausedOwnerCount = reader.ReadCount("PausedOwner", 100_000);
        List<ObjectRef> pausedOwners = new(pausedOwnerCount);
        for (int index = 0; index < pausedOwnerCount; index++)
        {
            ObjectRef? owner = reader.ReadObjectRef();
            if (!owner.HasValue)
            {
                throw new InvalidDataException("Paused owner entry is null.");
            }

            pausedOwners.Add(owner.Value);
        }

        int pausedDomainCount = reader.ReadCount("PausedDomain", 1_024);
        List<TimeDomainId> pausedDomains = new(pausedDomainCount);
        for (int index = 0; index < pausedDomainCount; index++)
        {
            pausedDomains.Add(reader.ReadTimeDomainId());
        }

        return new TimerSnapshot(
            Array.AsReadOnly(timers.ToArray()),
            Array.AsReadOnly(seen.ToArray()),
            Array.AsReadOnly(kinds.ToArray()),
            Array.AsReadOnly(pausedOwners.ToArray()),
            Array.AsReadOnly(pausedDomains.ToArray()));
    }

    public static void WriteEventEnvelope(ReplayBinaryWriter writer, EventEnvelope envelope)
    {
        writer.WriteStableId(envelope.Id.Value);
        writer.WriteEventTypeId(envelope.Type);
        writer.WriteWorldId(envelope.World);
        writer.WriteInt64(envelope.SimulationTick);
        writer.WriteTimeDomainId(envelope.TimeDomain);
        writer.WriteInt64(envelope.DomainTimestamp);
        writer.WriteObjectRef(envelope.Source);
        writer.WriteStableId(envelope.Causality.Value);
        writer.WriteEventId(envelope.ParentEvent);
        writer.WriteInt32(envelope.CausalDepth);
        writer.WriteUInt64(envelope.Sequence);
        writer.WriteSchemaId(envelope.Schema);
        writer.WriteInt32(envelope.SchemaVersion);
        writer.WriteBytes(envelope.Payload.Span);
    }

    public static EventEnvelope ReadEventEnvelope(ReplayBinaryReader reader)
    {
        EventId id = new(reader.ReadStableId());
        EventTypeId type = reader.ReadEventTypeId();
        WorldId world = reader.ReadWorldId();
        long tick = reader.ReadInt64();
        TimeDomainId domain = reader.ReadTimeDomainId();
        long domainTimestamp = reader.ReadInt64();
        ObjectRef? source = reader.ReadObjectRef();
        CausalityId causality = new(reader.ReadStableId());
        EventId? parent = reader.ReadEventId();
        int depth = reader.ReadInt32();
        if (depth is < 0 or > ushort.MaxValue)
        {
            throw new InvalidDataException("Event causal depth is outside the UInt16 range.");
        }

        uint sequence = checked((uint)reader.ReadUInt64());
        SchemaId schema = reader.ReadSchemaId();
        int schemaVersion = reader.ReadInt32();
        ReadOnlyMemory<byte> payload = new(reader.ReadBytes());
        return new EventEnvelope(
            id,
            type,
            world,
            tick,
            domain,
            domainTimestamp,
            source,
            causality,
            parent,
            (ushort)depth,
            sequence,
            schema,
            schemaVersion,
            payload);
    }

    public static void WriteEventQueueSnapshot(ReplayBinaryWriter writer, EventQueueSnapshot snapshot)
    {
        writer.WriteInt32(snapshot.Capacity);
        writer.WriteStableId(snapshot.SystemSourceId);
        writer.WriteUInt64(snapshot.NextSequence);
        writer.WriteInt32(snapshot.CurrentCausalRound);
        writer.WriteInt32(snapshot.PendingEvents.Count);
        for (int index = 0; index < snapshot.PendingEvents.Count; index++)
        {
            QueuedEventSnapshot pending = snapshot.PendingEvents[index];
            WriteEventEnvelope(
                writer,
                new EventEnvelope(
                    pending.Id,
                    pending.Type,
                    pending.World,
                    pending.SimulationTick,
                    pending.TimeDomain,
                    pending.DomainTimestamp,
                    pending.Source,
                    pending.Causality,
                    pending.ParentEvent,
                    pending.CausalDepth,
                    pending.Sequence,
                    pending.Schema,
                    pending.SchemaVersion,
                    pending.Payload));
            writer.WriteInt32(pending.CausalRound);
            writer.WriteInt32(pending.EventClassOrder);
            writer.WriteInt32(pending.Priority);
        }
    }

    public static EventQueueSnapshot ReadEventQueueSnapshot(ReplayBinaryReader reader)
    {
        int capacity = reader.ReadInt32();
        if (capacity <= 0)
        {
            throw new InvalidDataException("Event queue snapshot capacity must be positive.");
        }

        StableId systemSource = reader.ReadStableId();
        ulong nextSequence = reader.ReadUInt64();
        int currentRound = reader.ReadInt32();
        if (currentRound is < 0 or > ushort.MaxValue)
        {
            throw new InvalidDataException("Event queue snapshot causal round is outside the UInt16 range.");
        }

        int count = reader.ReadCount("PendingEvent", 100_000);
        List<QueuedEventSnapshot> pending = new(count);
        for (int index = 0; index < count; index++)
        {
            EventEnvelope envelope = ReadEventEnvelope(reader);
            int causalRound = reader.ReadInt32();
            if (causalRound is < 0 or > ushort.MaxValue)
            {
                throw new InvalidDataException("Queued event causal round is outside the UInt16 range.");
            }

            int eventClassOrder = reader.ReadInt32();
            int priority = reader.ReadInt32();
            pending.Add(new QueuedEventSnapshot(
                envelope.Id,
                envelope.Type,
                envelope.World,
                envelope.SimulationTick,
                envelope.TimeDomain,
                envelope.DomainTimestamp,
                envelope.Source,
                envelope.Causality,
                envelope.ParentEvent,
                envelope.CausalDepth,
                envelope.Sequence,
                envelope.Schema,
                envelope.SchemaVersion,
                envelope.Payload,
                (ushort)causalRound,
                eventClassOrder,
                priority));
        }

        return new EventQueueSnapshot(
            capacity,
            systemSource,
            nextSequence,
            (ushort)currentRound,
            Array.AsReadOnly(pending.ToArray()));
    }

    public static byte[] EncodeAppliedEvent(ReplayAppliedEvent gameEvent)
    {
        ReplayBinaryWriter writer = new();
        writer.WriteStableId(gameEvent.TargetEntityId);
        writer.WriteInt64(gameEvent.Delta);
        writer.WriteInt64(gameEvent.Tag);
        writer.WriteInt64(gameEvent.NewCounter);
        writer.WriteInt64(gameEvent.NewDigest);
        writer.WriteInt64(gameEvent.NewVersion);
        writer.WriteInt64(gameEvent.Tick);
        writer.WriteStableId(gameEvent.CommandId.Value);
        return writer.ToArray();
    }

    public static Result<ReplayAppliedEvent> DecodeAppliedEvent(ReadOnlyMemory<byte> payload)
    {
        try
        {
            ReplayBinaryReader reader = new(payload);
            ReplayAppliedEvent gameEvent = new(
                ReplayHarnessConstants.AppliedEventType,
                reader.ReadStableId(),
                reader.ReadInt64(),
                reader.ReadInt64(),
                reader.ReadInt64(),
                reader.ReadInt64(),
                reader.ReadInt64(),
                reader.ReadInt64(),
                new CommandId(reader.ReadStableId()));
            if (reader.Remaining != 0)
            {
                return Result<ReplayAppliedEvent>.Failure(new GsrError(
                    ErrorCode.CorruptData,
                    "Applied event payload contains trailing bytes."));
            }

            return Result<ReplayAppliedEvent>.Success(gameEvent);
        }
        catch (Exception exception) when (exception is InvalidDataException or ArgumentException or OverflowException)
        {
            return Result<ReplayAppliedEvent>.Failure(new GsrError(
                ErrorCode.CorruptData,
                "Applied event payload is malformed.",
                exception.Message));
        }
    }

    public static byte[] EncodeTimerPayload(StableId targetEntityId, long delta)
    {
        ReplayBinaryWriter writer = new();
        writer.WriteStableId(targetEntityId);
        writer.WriteInt64(delta);
        return writer.ToArray();
    }

    public static Result<ReplayTimerPayload> DecodeTimerPayload(ReadOnlyMemory<byte> payload)
    {
        try
        {
            ReplayBinaryReader reader = new(payload);
            ReplayTimerPayload value = new(reader.ReadStableId(), reader.ReadInt64());
            if (reader.Remaining != 0)
            {
                return Result<ReplayTimerPayload>.Failure(new GsrError(
                    ErrorCode.CorruptData,
                    "Timer payload contains trailing bytes."));
            }

            return Result<ReplayTimerPayload>.Success(value);
        }
        catch (Exception exception) when (exception is InvalidDataException or ArgumentException or OverflowException)
        {
            return Result<ReplayTimerPayload>.Failure(new GsrError(
                ErrorCode.CorruptData,
                "Timer payload is malformed.",
                exception.Message));
        }
    }

    public static byte[] EncodeSnapshotDto(ReplaySnapshotDto dto)
    {
        ReplayBinaryWriter writer = new();
        writer.WriteString(SnapshotDtoHeader);
        writer.WriteInt32(dto.FormatVersion);
        writer.WriteWorldId(dto.WorldId);
        writer.WriteUInt64(dto.WorldSeed);
        writer.WriteInt64(dto.CompletedTick);
        writer.WriteString(dto.RuntimeVersion);
        writer.WriteString(dto.ContentSetHash);
        writer.WriteString(dto.DeterminismProfile);

        writer.WriteInt32(dto.ModVersions.Count);
        for (int index = 0; index < dto.ModVersions.Count; index++)
        {
            ModVersion mod = dto.ModVersions[index];
            writer.WriteString(mod.ModId);
            writer.WriteString(mod.Version);
            writer.WriteString(mod.ContentHash);
        }

        WriteProcessorConfig(writer, dto.ProcessorConfig);
        writer.WriteString(dto.ExternalInputPrefixHash);
        writer.WriteInt64(dto.GlobalCounter);

        writer.WriteInt32(dto.Entities.Count);
        for (int index = 0; index < dto.Entities.Count; index++)
        {
            ReplayEntitySnapshot entity = dto.Entities[index];
            writer.WriteStableId(entity.StableId);
            writer.WriteInt64(entity.Counter);
            writer.WriteInt64(entity.Energy);
            writer.WriteInt64(entity.Digest);
            writer.WriteInt64(entity.Version);
        }

        writer.WriteInt32(dto.RngStreams.Count);
        for (int index = 0; index < dto.RngStreams.Count; index++)
        {
            ReplayRngStreamSnapshot stream = dto.RngStreams[index];
            writer.WriteStableId(stream.OwnerId);
            writer.WriteString(stream.StreamName);
            writer.WriteInt32(stream.StreamVersion);
            WriteRngState(writer, stream.State);
        }

        writer.WriteInt32(dto.TimeDomains.Count);
        for (int index = 0; index < dto.TimeDomains.Count; index++)
        {
            WriteTimeDomainState(writer, dto.TimeDomains[index]);
        }

        WriteTimerSnapshot(writer, dto.TimerSnapshot);
        WriteEventQueueSnapshot(writer, dto.EventQueueSnapshot);
        return writer.ToArray();
    }

    public static Result<ReplaySnapshotDto> DecodeSnapshotDto(ReadOnlyMemory<byte> payload)
    {
        try
        {
            ReplayBinaryReader reader = new(payload);
            if (!string.Equals(reader.ReadString(), SnapshotDtoHeader, StringComparison.Ordinal))
            {
                return Result<ReplaySnapshotDto>.Failure(new GsrError(
                    ErrorCode.CorruptData,
                    "Replay snapshot DTO header is invalid."));
            }

            int formatVersion = reader.ReadInt32();
            if (formatVersion != SnapshotDtoFormatVersion)
            {
                return Result<ReplaySnapshotDto>.Failure(new GsrError(
                    ErrorCode.SchemaMismatch,
                    "Replay snapshot DTO format version is not supported.",
                    string.Create(CultureInfo.InvariantCulture, $"FormatVersion={formatVersion}.")));
            }

            WorldId worldId = reader.ReadWorldId();
            ulong worldSeed = reader.ReadUInt64();
            long completedTick = reader.ReadInt64();
            string runtimeVersion = reader.ReadString();
            string contentSetHash = reader.ReadString();
            string determinismProfile = reader.ReadString();

            int modCount = reader.ReadCount("Mod", 1_024);
            List<ModVersion> mods = new(modCount);
            for (int index = 0; index < modCount; index++)
            {
                mods.Add(new ModVersion(reader.ReadString(), reader.ReadString(), reader.ReadString()));
            }

            ReplayProcessorConfig processorConfig = ReadProcessorConfig(reader);
            string externalPrefixHash = reader.ReadString();
            long globalCounter = reader.ReadInt64();

            int entityCount = reader.ReadCount("Entity", 100_000);
            List<ReplayEntitySnapshot> entities = new(entityCount);
            for (int index = 0; index < entityCount; index++)
            {
                entities.Add(new ReplayEntitySnapshot(
                    reader.ReadStableId(),
                    reader.ReadInt64(),
                    reader.ReadInt64(),
                    reader.ReadInt64(),
                    reader.ReadInt64()));
            }

            int rngCount = reader.ReadCount("RngStream", 64);
            List<ReplayRngStreamSnapshot> rngStreams = new(rngCount);
            for (int index = 0; index < rngCount; index++)
            {
                rngStreams.Add(new ReplayRngStreamSnapshot(
                    reader.ReadStableId(),
                    reader.ReadString(),
                    reader.ReadInt32(),
                    ReadRngState(reader)));
            }

            int timeDomainCount = reader.ReadCount("TimeDomain", 64);
            List<TimeDomainState> timeDomains = new(timeDomainCount);
            for (int index = 0; index < timeDomainCount; index++)
            {
                timeDomains.Add(ReadTimeDomainState(reader));
            }

            TimerSnapshot timerSnapshot = ReadTimerSnapshot(reader);
            EventQueueSnapshot queueSnapshot = ReadEventQueueSnapshot(reader);
            if (reader.Remaining != 0)
            {
                return Result<ReplaySnapshotDto>.Failure(new GsrError(
                    ErrorCode.CorruptData,
                    "Replay snapshot DTO contains trailing bytes."));
            }

            return Result<ReplaySnapshotDto>.Success(new ReplaySnapshotDto(
                formatVersion,
                worldId,
                worldSeed,
                completedTick,
                runtimeVersion,
                contentSetHash,
                determinismProfile,
                Array.AsReadOnly(mods.ToArray()),
                processorConfig,
                externalPrefixHash,
                globalCounter,
                Array.AsReadOnly(entities.ToArray()),
                Array.AsReadOnly(rngStreams.ToArray()),
                Array.AsReadOnly(timeDomains.ToArray()),
                timerSnapshot,
                queueSnapshot));
        }
        catch (Exception exception) when (exception is InvalidDataException or ArgumentException or OverflowException)
        {
            return Result<ReplaySnapshotDto>.Failure(new GsrError(
                ErrorCode.CorruptData,
                "Replay snapshot payload is malformed.",
                exception.Message));
        }
    }

    public static void WriteProcessorConfig(ReplayBinaryWriter writer, ReplayProcessorConfig config)
    {
        writer.WriteInt32(config.ParallelReadProcessors);
        writer.WriteInt32(config.RngDrawsPerTick);
        writer.WriteInt32(config.ResolveProcessors);
        writer.WriteBool(config.EnableCausalFollowUp);
        writer.WriteInt32(config.EventQueueCapacity);
        writer.WriteInt32(config.MaxEventsPerTick);
        writer.WriteInt32(config.MaxCommandsPerTick);
        writer.WriteInt32(config.MaxCausalRounds);
        writer.WriteInt32(config.TimerCount);
        writer.WriteInt64(config.TimerDueTick);
        writer.WriteInt64(config.TimerPeriodTicks);
    }

    public static ReplayProcessorConfig ReadProcessorConfig(ReplayBinaryReader reader)
    {
        return new ReplayProcessorConfig(
            reader.ReadInt32(),
            reader.ReadInt32(),
            reader.ReadInt32(),
            reader.ReadBool(),
            reader.ReadInt32(),
            reader.ReadInt32(),
            reader.ReadInt32(),
            reader.ReadInt32(),
            reader.ReadInt32(),
            reader.ReadInt64(),
            reader.ReadInt64());
    }
}

internal sealed record ReplayTimerPayload(StableId TargetEntityId, long Delta);

internal sealed record ReplayAppliedEvent(
    EventTypeId TypeId,
    StableId TargetEntityId,
    long Delta,
    long Tag,
    long NewCounter,
    long NewDigest,
    long NewVersion,
    long Tick,
    CommandId CommandId) : IGameEvent;

internal sealed record ReplayTimerFiredEvent(
    EventTypeId TypeId,
    StableId TargetEntityId,
    long Delta,
    long DueUnits) : IGameEvent;

internal sealed class ReplayAppliedPayloadReader : IEventPayloadReader<ReplayAppliedEvent>
{
    public Result<ReplayAppliedEvent> Read(ReadOnlyMemory<byte> payload)
    {
        return ReplayCanonicalCodec.DecodeAppliedEvent(payload);
    }
}

internal sealed class ReplayTimerPayloadReader : IEventPayloadReader<ReplayTimerFiredEvent>
{
    public Result<ReplayTimerFiredEvent> Read(ReadOnlyMemory<byte> payload)
    {
        Result<ReplayTimerPayload> decoded = ReplayCanonicalCodec.DecodeTimerPayload(payload);
        if (!decoded.IsSuccess)
        {
            return Result<ReplayTimerFiredEvent>.Failure(decoded.Error);
        }

        return Result<ReplayTimerFiredEvent>.Success(new ReplayTimerFiredEvent(
            ReplayHarnessConstants.TimerEventType,
            decoded.Value.TargetEntityId,
            decoded.Value.Delta,
            0));
    }
}

internal static class ReplayInputRules
{
    public static Result<Unit> Validate(ReplayInput input)
    {
        if (input is null)
        {
            return Failure(ErrorCode.InvalidArgument, "Replay input is null.");
        }

        if (string.IsNullOrWhiteSpace(input.RuntimeVersion))
        {
            return Failure(ErrorCode.ValidationFailed, "RuntimeVersion must not be empty.");
        }

        if (string.IsNullOrWhiteSpace(input.ContentSetHash))
        {
            return Failure(ErrorCode.ValidationFailed, "ContentSetHash must not be empty.");
        }

        if (string.IsNullOrWhiteSpace(input.DeterminismProfile))
        {
            return Failure(ErrorCode.ValidationFailed, "DeterminismProfile must not be empty.");
        }

        if (input.WorldId.IsEmpty)
        {
            return Failure(ErrorCode.ValidationFailed, "WorldId must not be empty.");
        }

        if (input.WorldEpoch == 0)
        {
            return Failure(ErrorCode.ValidationFailed, "WorldEpoch must be non-zero.");
        }

        if (input.ModVersions is null)
        {
            return Failure(ErrorCode.ValidationFailed, "ModVersions must not be null.");
        }

        HashSet<string> modIds = new(StringComparer.Ordinal);
        for (int index = 0; index < input.ModVersions.Count; index++)
        {
            ModVersion? mod = input.ModVersions[index];
            if (mod is null)
            {
                return Failure(ErrorCode.ValidationFailed, "ModVersions contains a null entry.");
            }

            if (string.IsNullOrWhiteSpace(mod.ModId) ||
                string.IsNullOrWhiteSpace(mod.Version) ||
                string.IsNullOrWhiteSpace(mod.ContentHash))
            {
                return Failure(ErrorCode.ValidationFailed, "Mod version identity fields must not be empty.");
            }

            if (!modIds.Add(mod.ModId))
            {
                return Failure(
                    ErrorCode.DuplicateIdentity,
                    "ModVersions contains a duplicate ModId.",
                    $"ModId='{mod.ModId}'.");
            }
        }

        if (input.InitialState is null)
        {
            return Failure(ErrorCode.ValidationFailed, "InitialState must not be null.");
        }

        if (input.InitialState.Entities is null)
        {
            return Failure(ErrorCode.ValidationFailed, "InitialState.Entities must not be null.");
        }

        HashSet<StableId> entityIds = new();
        for (int index = 0; index < input.InitialState.Entities.Count; index++)
        {
            ReplayEntitySeed? seed = input.InitialState.Entities[index];
            if (seed is null)
            {
                return Failure(ErrorCode.ValidationFailed, "InitialState.Entities contains a null entry.");
            }

            if (seed.StableId.IsEmpty)
            {
                return Failure(ErrorCode.ValidationFailed, "Initial entity StableId must not be empty.");
            }

            if (seed.Version < 0)
            {
                return Failure(ErrorCode.ValidationFailed, "Initial entity version must be non-negative.");
            }

            if (!entityIds.Add(seed.StableId))
            {
                return Failure(
                    ErrorCode.DuplicateIdentity,
                    "InitialState.Entities contains a duplicate StableId.",
                    $"StableId={ReplayHarnessConstants.FormatStableId(seed.StableId)}.");
            }
        }

        if (input.ExternalCommands is null)
        {
            return Failure(ErrorCode.ValidationFailed, "ExternalCommands must not be null.");
        }

        HashSet<CommandId> commandIds = new();
        HashSet<IdempotencyKey> idempotencyKeys = new();
        for (int index = 0; index < input.ExternalCommands.Count; index++)
        {
            ReplayCommand? command = input.ExternalCommands[index];
            if (command is null)
            {
                return Failure(ErrorCode.ValidationFailed, "ExternalCommands contains a null entry.");
            }

            if (command.Id.IsEmpty)
            {
                return Failure(ErrorCode.ValidationFailed, "External command identifier must not be empty.");
            }

            if (command.Schema != ReplayHarnessConstants.CommandSchema ||
                command.SchemaVersion != ReplayHarnessConstants.CommandSchemaVersion)
            {
                return Failure(
                    ErrorCode.SchemaMismatch,
                    "External command schema/version does not match the replay command contract.");
            }

            if (command.TargetTick < 1)
            {
                return Failure(ErrorCode.ValidationFailed, "External command TargetTick must be at least 1.");
            }

            if (command.TargetEntity.IsEmpty)
            {
                return Failure(ErrorCode.ValidationFailed, "External command target entity must not be empty.");
            }

            if (string.IsNullOrWhiteSpace(command.IdempotencyKey.Value))
            {
                return Failure(ErrorCode.ValidationFailed, "External command idempotency key must not be empty.");
            }

            if (command.Causality.Value.IsEmpty)
            {
                return Failure(ErrorCode.ValidationFailed, "External command causality identifier must not be empty.");
            }

            if (command.CausalDepth > 7)
            {
                return Failure(ErrorCode.ValidationFailed, "External command causal depth must be between 0 and 7.");
            }

            if (!commandIds.Add(command.Id))
            {
                return Failure(
                    ErrorCode.DuplicateIdentity,
                    "ExternalCommands contains a duplicate CommandId.",
                    $"CommandId={ReplayHarnessConstants.FormatStableId(command.Id.Value)}.");
            }

            if (!idempotencyKeys.Add(command.IdempotencyKey))
            {
                return Failure(
                    ErrorCode.DuplicateIdentity,
                    "ExternalCommands contains a duplicate IdempotencyKey.",
                    $"IdempotencyKey='{command.IdempotencyKey.Value}'.");
            }
        }

        if (input.ProcessorConfig is null)
        {
            return Failure(ErrorCode.ValidationFailed, "ProcessorConfig must not be null.");
        }

        Result<Unit> configValidation = input.ProcessorConfig.Validate();
        if (!configValidation.IsSuccess)
        {
            return configValidation;
        }

        if (input.ProcessorConfig.TimerCount > 0 && input.InitialState.Entities.Count == 0)
        {
            return Failure(
                ErrorCode.ValidationFailed,
                "Timers require at least one initial entity target.");
        }

        if (input.WorkerCount is not (1 or 2 or 4 or 8))
        {
            return Failure(
                ErrorCode.ValidationFailed,
                "WorkerCount must be one of 1, 2, 4, or 8.",
                string.Create(CultureInfo.InvariantCulture, $"WorkerCount={input.WorkerCount}."));
        }

        return Result<Unit>.Success(Unit.Value);
    }

    public static IReadOnlyList<ModVersion> CanonicalMods(ReplayInput input)
    {
        ModVersion[] mods = new ModVersion[input.ModVersions.Count];
        for (int index = 0; index < input.ModVersions.Count; index++)
        {
            ModVersion mod = input.ModVersions[index];
            mods[index] = new ModVersion(mod.ModId, mod.Version, mod.ContentHash);
        }

        Array.Sort(mods, static (left, right) => string.CompareOrdinal(left.ModId, right.ModId));
        return Array.AsReadOnly(mods);
    }

    public static IReadOnlyList<ReplayCommand> CanonicalExternalCommands(ReplayInput input)
    {
        ReplayCommand[] commands = new ReplayCommand[input.ExternalCommands.Count];
        for (int index = 0; index < input.ExternalCommands.Count; index++)
        {
            commands[index] = input.ExternalCommands[index];
        }

        Array.Sort(commands, CompareExternalCommands);
        return Array.AsReadOnly(commands);
    }

    public static int CompareExternalCommands(ReplayCommand left, ReplayCommand right)
    {
        int comparison = left.TargetTick.CompareTo(right.TargetTick);
        return comparison != 0 ? comparison : left.Id.CompareTo(right.Id);
    }

    public static string ComputeExternalPrefixHash(IReadOnlyList<ReplayCommand> sortedCommands, long maxTick)
    {
        ReplayBinaryWriter writer = new();
        List<ReplayCommand> included = new();
        for (int index = 0; index < sortedCommands.Count; index++)
        {
            ReplayCommand command = sortedCommands[index];
            if (command.TargetTick <= maxTick)
            {
                included.Add(command);
            }
        }

        writer.WriteInt32(included.Count);
        for (int index = 0; index < included.Count; index++)
        {
            ReplayCommand command = included[index];
            writer.WriteStableId(command.Id.Value);
            writer.WriteSchemaId(command.Schema);
            writer.WriteInt32(command.SchemaVersion);
            writer.WriteInt64(command.TargetTick);
            writer.WriteStableId(command.TargetEntity);
            writer.WriteInt64(command.Delta);
            writer.WriteInt64(command.Tag);
            writer.WriteString(command.IdempotencyKey.Value);
            writer.WriteStableId(command.Causality.Value);
            writer.WriteEventId(command.ParentEvent);
            writer.WriteInt32(command.CausalDepth);
        }

        return StateHasher.ComputeCanonicalBytes(
            ReplayHarnessConstants.ExternalPrefixSchema,
            1,
            new ReadOnlyMemory<byte>(writer.ToArray())).CanonicalText;
    }

    public static IReadOnlyList<RngStreamKey> ExpectedStreamKeys(WorldId worldId, ReplayProcessorConfig config)
    {
        RngStreamKey[] keys = new RngStreamKey[config.ParallelReadProcessors];
        for (int index = 0; index < keys.Length; index++)
        {
            keys[index] = new RngStreamKey(
                worldId,
                new StableId(0x500, checked((ulong)(index + 1))),
                "replay.rng." + index.ToString("D2", CultureInfo.InvariantCulture),
                1);
        }

        return Array.AsReadOnly(keys);
    }

    private static Result<Unit> Failure(ErrorCode code, string message, string? detail = null)
    {
        return Result<Unit>.Failure(new GsrError(code, message, detail));
    }
}

internal sealed record CommandProvenance(
    string ProcessorId,
    int PartitionId,
    long LocalSequence,
    ushort? CausalRound);

internal sealed class ReplayTraceCollector
{
    private readonly object _gate = new();
    private readonly Dictionary<CommandId, CommandProvenance> _provenance = new();
    private readonly Dictionary<long, List<ReplayCommandOrderEntry>> _commandOrders = new();
    private readonly Dictionary<long, List<ReplayEventOrderEntry>> _eventOrders = new();
    private readonly Dictionary<(long Tick, ushort Round), int> _causalSequence = new();

    public void RecordProvenance(
        CommandId commandId,
        string processorId,
        int partitionId,
        long localSequence,
        long tick,
        ushort? causalRound)
    {
        lock (_gate)
        {
            if (_provenance.ContainsKey(commandId))
            {
                throw new InvalidOperationException(
                    string.Create(
                        CultureInfo.InvariantCulture,
                        $"Command provenance for '{ReplayHarnessConstants.FormatStableId(commandId.Value)}' at tick {tick} was recorded more than once."));
            }

            _provenance.Add(commandId, new CommandProvenance(processorId, partitionId, localSequence, causalRound));
        }
    }

    public void RecordCommitBatch(long tick, CommitBatchResult batch)
    {
        ArgumentNullException.ThrowIfNull(batch);
        lock (_gate)
        {
            List<ReplayCommandOrderEntry> entries = GetOrCreateCommandOrder(tick);
            CommandOrderKey? previousKey = null;
            for (int index = 0; index < batch.Results.Count; index++)
            {
                CommandResult result = batch.Results[index];
                if (!_provenance.TryGetValue(result.CommandId, out CommandProvenance? provenance))
                {
                    throw new InvalidOperationException(
                        string.Create(
                            CultureInfo.InvariantCulture,
                            $"Commit result for command '{ReplayHarnessConstants.FormatStableId(result.CommandId.Value)}' at tick {tick} has no recorded provenance."));
                }

                CommandOrderKey key = new(
                    tick,
                    50,
                    provenance.ProcessorId,
                    provenance.PartitionId,
                    provenance.LocalSequence,
                    result.CommandId);
                if (previousKey.HasValue && CommandOrderKeyComparer.Instance.Compare(previousKey.Value, key) > 0)
                {
                    throw new InvalidOperationException(
                        string.Create(
                            CultureInfo.InvariantCulture,
                            $"Commit results at tick {tick} are not ordered by CommandOrderKey: previous={FormatOrderKey(previousKey.Value)}; current={FormatOrderKey(key)}."));
                }

                previousKey = key;
                entries.Add(new ReplayCommandOrderEntry(
                    key,
                    result.CommandId,
                    provenance.CausalRound,
                    result.Accepted,
                    result.ErrorCode));
            }
        }
    }

    public void RecordCausalProposal(long tick, ushort causalRound, CommandId commandId)
    {
        lock (_gate)
        {
            (long Tick, ushort Round) key = (tick, causalRound);
            int sequence = _causalSequence.TryGetValue(key, out int existing) ? existing : 0;
            _causalSequence[key] = sequence + 1;
            if (_provenance.ContainsKey(commandId))
            {
                throw new InvalidOperationException(
                    string.Create(
                        CultureInfo.InvariantCulture,
                        $"Causal command provenance for '{ReplayHarnessConstants.FormatStableId(commandId.Value)}' was recorded more than once."));
            }

            _provenance.Add(
                commandId,
                new CommandProvenance(CausalEventLoop.CausalProcessorId, 0, sequence, causalRound));
        }
    }

    public void RecordDequeuedEvent(long tick, ushort causalRound, EventEnvelope envelope)
    {
        ArgumentNullException.ThrowIfNull(envelope);
        lock (_gate)
        {
            List<ReplayEventOrderEntry> entries = GetOrCreateEventOrder(tick);
            entries.Add(new ReplayEventOrderEntry(
                envelope.Id,
                envelope.Type,
                envelope.SimulationTick,
                causalRound,
                envelope.Sequence,
                envelope.Schema,
                envelope.SchemaVersion,
                envelope.CausalDepth));
        }
    }

    public IReadOnlyList<ReplayCommandOrderEntry> GetCommandOrder(long tick)
    {
        lock (_gate)
        {
            if (!_commandOrders.TryGetValue(tick, out List<ReplayCommandOrderEntry>? entries))
            {
                return Array.Empty<ReplayCommandOrderEntry>();
            }

            return Array.AsReadOnly(entries.ToArray());
        }
    }

    public IReadOnlyList<ReplayEventOrderEntry> GetEventOrder(long tick)
    {
        lock (_gate)
        {
            if (!_eventOrders.TryGetValue(tick, out List<ReplayEventOrderEntry>? entries))
            {
                return Array.Empty<ReplayEventOrderEntry>();
            }

            return Array.AsReadOnly(entries.ToArray());
        }
    }

    private List<ReplayCommandOrderEntry> GetOrCreateCommandOrder(long tick)
    {
        if (!_commandOrders.TryGetValue(tick, out List<ReplayCommandOrderEntry>? entries))
        {
            entries = new List<ReplayCommandOrderEntry>();
            _commandOrders.Add(tick, entries);
        }

        return entries;
    }

    private List<ReplayEventOrderEntry> GetOrCreateEventOrder(long tick)
    {
        if (!_eventOrders.TryGetValue(tick, out List<ReplayEventOrderEntry>? entries))
        {
            entries = new List<ReplayEventOrderEntry>();
            _eventOrders.Add(tick, entries);
        }

        return entries;
    }

    private static string FormatOrderKey(CommandOrderKey key)
    {
        return string.Create(
            CultureInfo.InvariantCulture,
            $"({key.TargetTick},{key.CommitPhaseOrdinal},{key.ProcessorId},{key.PartitionId},{key.LocalSequence},{ReplayHarnessConstants.FormatStableId(key.CommandId.Value)})");
    }
}

internal sealed class ReplayDomainEntityState
{
    public ReplayDomainEntityState(ReplayEntitySeed seed)
    {
        StableId = seed.StableId;
        Counter = seed.Counter;
        Energy = seed.Energy;
        Digest = seed.Digest;
        Version = seed.Version;
    }

    public StableId StableId { get; }

    public long Counter { get; set; }

    public long Energy { get; set; }

    public long Digest { get; set; }

    public long Version { get; set; }
}

internal sealed record ReplayEntityView(
    StableId StableId,
    long Counter,
    long Energy,
    long Digest,
    long Version);

internal sealed record ReplayDomainReadView(long Tick, long GlobalCounter, IReadOnlyList<ReplayEntityView> Entities);

internal sealed record ReplayApplyOutcome(
    ObjectRef EntityRef,
    long NewCounter,
    long NewEnergy,
    long NewDigest,
    long NewVersion);

internal sealed class ReplayDomainStore
{
    private readonly object _gate = new();
    private readonly WorldId _worldId;
    private readonly SortedDictionary<StableId, ReplayDomainEntityState> _entities;
    private long _globalCounter;

    public ReplayDomainStore(WorldId worldId, IEnumerable<ReplayEntitySeed> seeds, long globalCounter)
    {
        _worldId = worldId;
        _globalCounter = globalCounter;
        _entities = new SortedDictionary<StableId, ReplayDomainEntityState>();
        foreach (ReplayEntitySeed seed in seeds)
        {
            if (_entities.ContainsKey(seed.StableId))
            {
                throw new ArgumentException("Initial entity state contains a duplicate StableId.", nameof(seeds));
            }

            _entities.Add(seed.StableId, new ReplayDomainEntityState(seed));
        }
    }

    public int EntityCount
    {
        get
        {
            lock (_gate)
            {
                return _entities.Count;
            }
        }
    }

    public ObjectRef CreateRef(StableId stableId)
    {
        return ObjectRef.Create(_worldId, ReplayHarnessConstants.EntityKind, stableId).Value;
    }

    public ReplayDomainReadView CreateView(long tick)
    {
        lock (_gate)
        {
            ReplayEntityView[] entities = new ReplayEntityView[_entities.Count];
            int index = 0;
            foreach (KeyValuePair<StableId, ReplayDomainEntityState> pair in _entities)
            {
                ReplayDomainEntityState entity = pair.Value;
                entities[index] = new ReplayEntityView(
                    entity.StableId,
                    entity.Counter,
                    entity.Energy,
                    entity.Digest,
                    entity.Version);
                index++;
            }

            return new ReplayDomainReadView(tick, _globalCounter, Array.AsReadOnly(entities));
        }
    }

    public IReadOnlyList<ReplayEntitySnapshot> ExportEntities()
    {
        lock (_gate)
        {
            ReplayEntitySnapshot[] entities = new ReplayEntitySnapshot[_entities.Count];
            int index = 0;
            foreach (KeyValuePair<StableId, ReplayDomainEntityState> pair in _entities)
            {
                ReplayDomainEntityState entity = pair.Value;
                entities[index] = new ReplayEntitySnapshot(
                    entity.StableId,
                    entity.Counter,
                    entity.Energy,
                    entity.Digest,
                    entity.Version);
                index++;
            }

            return Array.AsReadOnly(entities);
        }
    }

    public long GlobalCounter
    {
        get
        {
            lock (_gate)
            {
                return _globalCounter;
            }
        }
    }

    public long ComputeVersionSum()
    {
        lock (_gate)
        {
            long sum = 0;
            foreach (ReplayDomainEntityState entity in _entities.Values)
            {
                sum = unchecked(sum + entity.Version);
            }

            return sum;
        }
    }

    public Result<ReplayApplyOutcome> Apply(ReplayCommand command, long tick)
    {
        ArgumentNullException.ThrowIfNull(command);
        lock (_gate)
        {
            if (!_entities.TryGetValue(command.TargetEntity, out ReplayDomainEntityState? entity))
            {
                return Result<ReplayApplyOutcome>.Failure(new GsrError(
                    ErrorCode.DomainRejected,
                    "Replay command target entity does not exist.",
                    string.Create(
                        CultureInfo.InvariantCulture,
                        $"Target={ReplayHarnessConstants.FormatStableId(command.TargetEntity)}; Tick={tick}.")));
            }

            long commandLow = unchecked((long)command.Id.Value.Low);
            long commandHigh = unchecked((long)command.Id.Value.High);
            entity.Counter = unchecked((entity.Counter * 31L) + command.Delta + commandLow);
            entity.Energy = unchecked(entity.Energy + (command.Delta * 3L));
            entity.Digest = unchecked((entity.Digest * 1099511628211L) ^ command.Delta ^ commandHigh ^ commandLow ^ tick);
            entity.Version = checked(entity.Version + 1);
            _globalCounter = checked(_globalCounter + 1);
            return Result<ReplayApplyOutcome>.Success(new ReplayApplyOutcome(
                CreateRef(entity.StableId),
                entity.Counter,
                entity.Energy,
                entity.Digest,
                entity.Version));
        }
    }

    public Result<Unit> Validate()
    {
        lock (_gate)
        {
            foreach (ReplayDomainEntityState entity in _entities.Values)
            {
                if (entity.StableId.IsEmpty || entity.Version < 0)
                {
                    return Result<Unit>.Failure(new GsrError(
                        ErrorCode.CoreInvariantViolation,
                        "Replay domain entity invariant is violated.",
                        $"StableId={ReplayHarnessConstants.FormatStableId(entity.StableId)}; Version={entity.Version}."));
                }
            }

            return Result<Unit>.Success(Unit.Value);
        }
    }
}

internal sealed class ReplayTickReadSlot
{
    private ReplayDomainReadView? _view;

    public void Publish(ReplayDomainReadView view)
    {
        _view = view;
    }

    public ReplayDomainReadView Require(long tick)
    {
        ReplayDomainReadView? view = _view;
        if (view is null || view.Tick != tick)
        {
            throw new InvalidOperationException(
                string.Create(CultureInfo.InvariantCulture, $"Frozen replay read view is unavailable for tick {tick}."));
        }

        return view;
    }
}

internal sealed class ReplayInputIngress : IInputIngress
{
    private readonly IReadOnlyList<ReplayCommand> _sortedCommands;
    private readonly ReplayTraceCollector _collector;

    public ReplayInputIngress(IReadOnlyList<ReplayCommand> sortedCommands, ReplayTraceCollector collector)
    {
        _sortedCommands = sortedCommands;
        _collector = collector;
    }

    public TickInput Freeze(long targetTick)
    {
        List<ICommand> frozen = new();
        for (int index = 0; index < _sortedCommands.Count; index++)
        {
            ReplayCommand command = _sortedCommands[index];
            if (command.TargetTick == targetTick)
            {
                long localSequence = frozen.Count;
                frozen.Add(command);
                _collector.RecordProvenance(command.Id, "host.input", 0, localSequence, targetTick, null);
            }
        }

        long watermark = 0;
        for (int index = 0; index < _sortedCommands.Count; index++)
        {
            if (_sortedCommands[index].TargetTick <= targetTick)
            {
                watermark++;
            }
        }

        return new TickInput(
            targetTick,
            Array.AsReadOnly(frozen.ToArray()),
            Array.Empty<CommandResult>(),
            watermark);
    }
}

internal sealed class ReplayRngProcessor : ISimulationProcessor
{
    private readonly int _processorIndex;
    private readonly int _drawsPerTick;
    private readonly IRandomStream _stream;
    private readonly ReplayTickReadSlot _readSlot;
    private readonly ReplayTraceCollector _collector;

    public ReplayRngProcessor(
        int processorIndex,
        int drawsPerTick,
        IRandomStream stream,
        ReplayTickReadSlot readSlot,
        ReplayTraceCollector collector)
    {
        _processorIndex = processorIndex;
        _drawsPerTick = drawsPerTick;
        _stream = stream;
        _readSlot = readSlot;
        _collector = collector;
        int maxCommands = Math.Max(1, drawsPerTick);
        Descriptor = new ProcessorDescriptor(
            "sys.replay.rng",
            "proc.replay.rng." + processorIndex.ToString("D2", CultureInfo.InvariantCulture),
            ProcessorPhase.DomainPreUpdate,
            new[]
            {
                new ResourceAccess(
                    new ResourceAccessKey("replay.entity", "world", "all"),
                    AccessMode.Read),
            },
            Array.Empty<string>(),
            Array.Empty<string>(),
            ReplayHarnessConstants.GameDomain,
            1,
            true,
            DeterminismClass.Deterministic,
            ProcessorFailurePolicy.FaultWorld,
            maxCommands,
            maxCommands);
    }

    public ProcessorDescriptor Descriptor { get; }

    public void Execute(in ProcessorContext context, IntentBuffer output)
    {
        long tick = context.Tick.Value;
        ReplayDomainReadView view = _readSlot.Require(tick);
        for (int drawIndex = 0; drawIndex < _drawsPerTick; drawIndex++)
        {
            ulong draw = _stream.NextUInt64();
            if (view.Entities.Count == 0)
            {
                continue;
            }

            int entityIndex = (int)(draw % (ulong)view.Entities.Count);
            ReplayEntityView entity = view.Entities[entityIndex];
            long delta = (long)((draw >> 16) % 17UL) + 1;
            long tag = (long)((draw >> 33) % 3UL);
            long localSequence = output.Count;
            CommandId commandId = new(new StableId(
                0x1000UL + (ulong)_processorIndex,
                PackTickAndSequence(tick, localSequence)));
            ReplayCommand command = new(
                commandId,
                ReplayHarnessConstants.CommandSchema,
                ReplayHarnessConstants.CommandSchemaVersion,
                tick,
                entity.StableId,
                delta,
                tag,
                new IdempotencyKey(
                    "idem.rng." +
                    _processorIndex.ToString(CultureInfo.InvariantCulture) + "." +
                    tick.ToString(CultureInfo.InvariantCulture) + "." +
                    localSequence.ToString(CultureInfo.InvariantCulture)),
                new CausalityId(new StableId(0x2000UL + (ulong)_processorIndex, unchecked((ulong)tick))),
                null,
                0);
            Result<Unit> addResult = output.Add(command);
            if (!addResult.IsSuccess)
            {
                throw new InvalidOperationException(
                    "Replay RNG processor command admission failed: " + addResult.Error.Message);
            }

            _collector.RecordProvenance(
                commandId,
                Descriptor.ProcessorId,
                0,
                localSequence,
                tick,
                null);
        }
    }

    private static ulong PackTickAndSequence(long tick, long sequence)
    {
        if (tick < 0 || tick > int.MaxValue || sequence is < 0 or > ushort.MaxValue)
        {
            throw new InvalidOperationException("Tick or local command sequence is outside the replay packing range.");
        }

        return (checked((ulong)tick) << 32) | (ulong)sequence;
    }
}

internal sealed class ReplayResolveProcessor : ISimulationProcessor
{
    private readonly int _processorIndex;
    private readonly ReplayTickReadSlot _readSlot;
    private readonly ReplayTraceCollector _collector;

    public ReplayResolveProcessor(
        int processorIndex,
        ReplayTickReadSlot readSlot,
        ReplayTraceCollector collector)
    {
        _processorIndex = processorIndex;
        _readSlot = readSlot;
        _collector = collector;
        Descriptor = new ProcessorDescriptor(
            "sys.replay.resolve",
            "proc.replay.resolve." + processorIndex.ToString("D2", CultureInfo.InvariantCulture),
            ProcessorPhase.DomainResolve,
            new[]
            {
                new ResourceAccess(
                    new ResourceAccessKey("replay.entity", "world", "all"),
                    AccessMode.Read),
            },
            Array.Empty<string>(),
            Array.Empty<string>(),
            ReplayHarnessConstants.GameDomain,
            1,
            true,
            DeterminismClass.Deterministic,
            ProcessorFailurePolicy.FaultWorld,
            1,
            1);
    }

    public ProcessorDescriptor Descriptor { get; }

    public void Execute(in ProcessorContext context, IntentBuffer output)
    {
        long tick = context.Tick.Value;
        ReplayDomainReadView view = _readSlot.Require(tick);
        if (view.Entities.Count == 0)
        {
            return;
        }

        ulong selector = unchecked((ulong)view.GlobalCounter + (ulong)tick + (ulong)_processorIndex);
        int entityIndex = (int)(selector % (ulong)view.Entities.Count);
        ReplayEntityView entity = view.Entities[entityIndex];
        long localSequence = output.Count;
        CommandId commandId = new(new StableId(
            0x1800UL + (ulong)_processorIndex,
            PackTickAndSequence(tick, localSequence)));
        long tag = (tick + _processorIndex) % 4 == 0 ? 1 : 0;
        ReplayCommand command = new(
            commandId,
            ReplayHarnessConstants.CommandSchema,
            ReplayHarnessConstants.CommandSchemaVersion,
            tick,
            entity.StableId,
            1 + _processorIndex,
            tag,
            new IdempotencyKey(
                "idem.resolve." +
                _processorIndex.ToString(CultureInfo.InvariantCulture) + "." +
                tick.ToString(CultureInfo.InvariantCulture) + "." +
                localSequence.ToString(CultureInfo.InvariantCulture)),
            new CausalityId(new StableId(0x2800UL + (ulong)_processorIndex, unchecked((ulong)tick))),
            null,
            0);
        Result<Unit> addResult = output.Add(command);
        if (!addResult.IsSuccess)
        {
            throw new InvalidOperationException(
                "Replay resolve processor command admission failed: " + addResult.Error.Message);
        }

        _collector.RecordProvenance(
            commandId,
            Descriptor.ProcessorId,
            0,
            localSequence,
            tick,
            null);
    }

    private static ulong PackTickAndSequence(long tick, long sequence)
    {
        if (tick < 0 || tick > int.MaxValue || sequence is < 0 or > ushort.MaxValue)
        {
            throw new InvalidOperationException("Tick or local command sequence is outside the replay packing range.");
        }

        return (checked((ulong)tick) << 32) | (ulong)sequence;
    }
}

internal sealed class ParallelReplayProcessorScheduler : IProcessorScheduler
{
    private readonly SchedulePlan _plan;
    private readonly int _workerCount;

    public ParallelReplayProcessorScheduler(SchedulePlan plan, int workerCount)
    {
        _plan = plan ?? throw new ArgumentNullException(nameof(plan));
        if (workerCount < 2)
        {
            throw new ArgumentOutOfRangeException(nameof(workerCount), "Parallel scheduler requires at least two workers.");
        }

        if (plan.Levels is null)
        {
            throw new ArgumentException("SchedulePlan levels must not be null.", nameof(plan));
        }

        for (int levelIndex = 0; levelIndex < plan.Levels.Count; levelIndex++)
        {
            if (plan.Levels[levelIndex] is null)
            {
                throw new ArgumentException(
                    string.Create(CultureInfo.InvariantCulture, $"SchedulePlan level at index {levelIndex} is null."),
                    nameof(plan));
            }
        }

        _workerCount = workerCount;
    }

    public SchedulePlan ActivePlan => _plan;

    public Result<Unit> ExecutePhase(
        ProcessorPhase phase,
        in ProcessorContext context,
        IList<IntentBuffer> outputs)
    {
        if (outputs is null)
        {
            return Result<Unit>.Failure(new GsrError(
                ErrorCode.InvalidArgument,
                "Output intent buffer list is null."));
        }

        ProcessorContext contextCopy = context;
        for (int levelIndex = 0; levelIndex < _plan.Levels.Count; levelIndex++)
        {
            IReadOnlyList<ISimulationProcessor> level = _plan.Levels[levelIndex];
            List<ISimulationProcessor> eligible = new();
            for (int processorIndex = 0; processorIndex < level.Count; processorIndex++)
            {
                ISimulationProcessor? processor = level[processorIndex];
                if (processor is null)
                {
                    return Result<Unit>.Failure(new GsrError(
                        ErrorCode.CoreInvariantViolation,
                        "Schedule plan contains a null processor.",
                        string.Create(
                            CultureInfo.InvariantCulture,
                            $"LevelIndex={levelIndex}; ProcessorIndex={processorIndex}.")));
                }

                ProcessorDescriptor? descriptor = processor.Descriptor;
                if (descriptor is null)
                {
                    return Result<Unit>.Failure(new GsrError(
                        ErrorCode.CoreInvariantViolation,
                        "Schedule processor returned a null descriptor.",
                        string.Create(
                            CultureInfo.InvariantCulture,
                            $"LevelIndex={levelIndex}; ProcessorIndex={processorIndex}.")));
                }

                if (descriptor.Phase == phase)
                {
                    eligible.Add(processor);
                }
            }

            if (eligible.Count == 0)
            {
                continue;
            }

            IntentBuffer[] buffers = new IntentBuffer[eligible.Count];
            GsrError?[] errors = new GsrError?[eligible.Count];
            for (int index = 0; index < eligible.Count; index++)
            {
                buffers[index] = new IntentBuffer(eligible[index].Descriptor.ProcessorId, 0);
            }

            if (eligible.Count == 1 || _workerCount == 1)
            {
                for (int index = 0; index < eligible.Count; index++)
                {
                    try
                    {
                        eligible[index].Execute(in contextCopy, buffers[index]);
                    }
                    catch (Exception exception)
                    {
                        errors[index] = ProcessorException(eligible[index].Descriptor.ProcessorId, exception);
                    }
                }
            }
            else
            {
                ParallelOptions options = new() { MaxDegreeOfParallelism = _workerCount };
                Parallel.For(0, eligible.Count, options, index =>
                {
                    try
                    {
                        eligible[index].Execute(in contextCopy, buffers[index]);
                    }
                    catch (Exception exception)
                    {
                        errors[index] = ProcessorException(eligible[index].Descriptor.ProcessorId, exception);
                    }
                });
            }

            for (int index = 0; index < eligible.Count; index++)
            {
                if (errors[index] is GsrError error)
                {
                    return Result<Unit>.Failure(error);
                }

                IntentBuffer buffer = buffers[index];
                ProcessorDescriptor descriptor = eligible[index].Descriptor;
                if (buffer.Count > descriptor.MaxCommands)
                {
                    return Result<Unit>.Failure(new GsrError(
                        ErrorCode.BudgetExceeded,
                        "Processor exceeded its command budget.",
                        string.Create(
                            CultureInfo.InvariantCulture,
                            $"ProcessorId={descriptor.ProcessorId}; Commands={buffer.Count}; MaxCommands={descriptor.MaxCommands}.")));
                }

                outputs.Add(buffer);
            }
        }

        return Result<Unit>.Success(Unit.Value);
    }

    private static GsrError ProcessorException(string processorId, Exception exception)
    {
        return new GsrError(
            ErrorCode.CoreInvariantViolation,
            "Simulation processor threw an unexpected exception.",
            $"ProcessorId={processorId}; {exception}");
    }
}

internal sealed class ReplayEnvelopeProvider : ICommandEnvelopeProvider
{
    private readonly WorldId _worldId;

    public ReplayEnvelopeProvider(WorldId worldId)
    {
        _worldId = worldId;
    }

    public Result<CommandEnvelope> Resolve(ICommand command)
    {
        if (command is not ReplayCommand replayCommand)
        {
            return Result<CommandEnvelope>.Failure(new GsrError(
                ErrorCode.ValidationFailed,
                "Unexpected command type in replay envelope provider."));
        }

        if (string.IsNullOrWhiteSpace(replayCommand.IdempotencyKey.Value))
        {
            return Result<CommandEnvelope>.Failure(new GsrError(
                ErrorCode.ValidationFailed,
                "Replay command idempotency key must not be empty."));
        }

        return Result<CommandEnvelope>.Success(new CommandEnvelope(
            replayCommand.Id,
            _worldId,
            replayCommand.TargetTick,
            "gsr.replay.issuer",
            replayCommand.IdempotencyKey,
            null,
            replayCommand.Causality,
            replayCommand.Schema,
            replayCommand.SchemaVersion,
            ReadOnlyMemory<byte>.Empty));
    }
}

internal sealed class ReplayCommandHandler : ICommandHandler<ReplayCommand>
{
    private readonly ReplayDomainStore _domain;
    private readonly WorldId _worldId;

    public ReplayCommandHandler(ReplayDomainStore domain, WorldId worldId)
    {
        _domain = domain;
        _worldId = worldId;
    }

    public CommandResult Handle(in ReplayCommand command, in CommandContext context)
    {
        Result<ReplayApplyOutcome> applyResult = _domain.Apply(command, context.Tick);
        if (!applyResult.IsSuccess)
        {
            return new CommandResult(
                command.Id,
                false,
                applyResult.Error.Code == ErrorCode.None ? ErrorCode.DomainRejected : applyResult.Error.Code,
                applyResult.Error.Message,
                null,
                Array.Empty<EventEnvelope>());
        }

        ReplayApplyOutcome outcome = applyResult.Value;
        Result<StableId> eventIdResult = StableIdDerivation.Derive(
            command.Id.Value,
            "gsr.replay.applied-event",
            0);
        if (!eventIdResult.IsSuccess)
        {
            return new CommandResult(
                command.Id,
                false,
                ErrorCode.CoreInvariantViolation,
                "Replay event identifier derivation failed: " + eventIdResult.Error.Message,
                null,
                Array.Empty<EventEnvelope>());
        }

        ReplayAppliedEvent gameEvent = new(
            ReplayHarnessConstants.AppliedEventType,
            command.TargetEntity,
            command.Delta,
            command.Tag,
            outcome.NewCounter,
            outcome.NewDigest,
            outcome.NewVersion,
            context.Tick,
            command.Id);
        byte[] payload = ReplayCanonicalCodec.EncodeAppliedEvent(gameEvent);
        EventEnvelope envelope = new(
            new EventId(eventIdResult.Value),
            ReplayHarnessConstants.AppliedEventType,
            _worldId,
            context.Tick,
            ReplayHarnessConstants.GameDomain,
            context.Tick,
            outcome.EntityRef,
            context.Causality,
            command.ParentEvent,
            command.CausalDepth,
            0,
            ReplayHarnessConstants.AppliedEventPayloadSchema,
            1,
            new ReadOnlyMemory<byte>(payload));
        return new CommandResult(
            command.Id,
            true,
            ErrorCode.None,
            null,
            outcome.NewVersion,
            Array.AsReadOnly(new[] { envelope }));
    }
}

internal sealed class ReplayAppliedEventHandler : IEventHandler<ReplayAppliedEvent>
{
    private readonly bool _enableFollowUp;
    private readonly ReplayTraceCollector _collector;

    public ReplayAppliedEventHandler(bool enableFollowUp, ReplayTraceCollector collector)
    {
        _enableFollowUp = enableFollowUp;
        _collector = collector;
    }

    public Result<Unit> Handle(
        in ReplayAppliedEvent gameEvent,
        in EventHandlingContext context,
        ICommandProposalSink output)
    {
        if (!_enableFollowUp || gameEvent.Tag <= 0 || context.CausalDepth >= 2)
        {
            return Result<Unit>.Success(Unit.Value);
        }

        if (context.CausalRound >= 7)
        {
            return Result<Unit>.Success(Unit.Value);
        }

        Result<StableId> followUpId = StableIdDerivation.Derive(
            context.EventId.Value,
            "gsr.replay.followup",
            context.CausalRound);
        if (!followUpId.IsSuccess)
        {
            return Result<Unit>.Failure(followUpId.Error);
        }

        CommandId commandId = new(followUpId.Value);
        ReplayCommand followUp = new(
            commandId,
            ReplayHarnessConstants.CommandSchema,
            ReplayHarnessConstants.CommandSchemaVersion,
            context.Tick,
            gameEvent.TargetEntityId,
            1,
            gameEvent.Tag - 1,
            new IdempotencyKey(
                "idem.followup." +
                ReplayHarnessConstants.FormatStableId(context.EventId.Value) + "." +
                context.CausalRound.ToString(CultureInfo.InvariantCulture)),
            context.Causality,
            context.EventId,
            checked((ushort)(context.CausalDepth + 1)));
        Result<Unit> addResult = output.Add(followUp);
        if (!addResult.IsSuccess)
        {
            return addResult;
        }

        _collector.RecordCausalProposal(context.Tick, context.CausalRound, commandId);
        return Result<Unit>.Success(Unit.Value);
    }
}

internal sealed class ReplayTimerEventHandler : IEventHandler<ReplayTimerFiredEvent>
{
    private readonly ReplayTraceCollector _collector;

    public ReplayTimerEventHandler(ReplayTraceCollector collector)
    {
        _collector = collector;
    }

    public Result<Unit> Handle(
        in ReplayTimerFiredEvent gameEvent,
        in EventHandlingContext context,
        ICommandProposalSink output)
    {
        Result<StableId> commandIdResult = StableIdDerivation.Derive(
            context.EventId.Value,
            "gsr.replay.timer-command",
            0);
        if (!commandIdResult.IsSuccess)
        {
            return Result<Unit>.Failure(commandIdResult.Error);
        }

        CommandId commandId = new(commandIdResult.Value);
        ReplayCommand command = new(
            commandId,
            ReplayHarnessConstants.CommandSchema,
            ReplayHarnessConstants.CommandSchemaVersion,
            context.Tick,
            gameEvent.TargetEntityId,
            gameEvent.Delta,
            0,
            new IdempotencyKey(
                "idem.timer." +
                ReplayHarnessConstants.FormatStableId(context.EventId.Value)),
            context.Causality,
            context.EventId,
            checked((ushort)(context.CausalDepth + 1)));
        Result<Unit> addResult = output.Add(command);
        if (!addResult.IsSuccess)
        {
            return addResult;
        }

        _collector.RecordCausalProposal(context.Tick, context.CausalRound, commandId);
        return Result<Unit>.Success(Unit.Value);
    }
}

internal sealed class RecordingCommitCoordinator : ICommitCoordinator
{
    private readonly CommitCoordinator _inner;
    private readonly ReplayTraceCollector _collector;

    public RecordingCommitCoordinator(CommitCoordinator inner, ReplayTraceCollector collector)
    {
        _inner = inner;
        _collector = collector;
    }

    public CommitBatchResult Commit(long tick, IReadOnlyList<IntentBuffer> buffers)
    {
        CommitBatchResult batch = _inner.Commit(tick, buffers);
        _collector.RecordCommitBatch(tick, batch);
        return batch;
    }
}

internal sealed class RecordingEventQueue : IEventQueue, IEventPublicationPort
{
    private readonly BoundedEventQueue _inner;
    private readonly ReplayTraceCollector _collector;

    public RecordingEventQueue(BoundedEventQueue inner, ReplayTraceCollector collector)
    {
        _inner = inner;
        _collector = collector;
    }

    public int Count => _inner.Count;

    public IReadOnlyList<EventEnvelope> DequeueBatch(int maxCount, ushort causalRound)
    {
        IReadOnlyList<EventEnvelope> batch = _inner.DequeueBatch(maxCount, causalRound);
        for (int index = 0; index < batch.Count; index++)
        {
            EventEnvelope envelope = batch[index];
            _collector.RecordDequeuedEvent(envelope.SimulationTick, causalRound, envelope);
        }

        return batch;
    }

    public Result<IEventCapacityReservation> ReserveCapacity(int eventCount, ushort causalRound)
    {
        Result<IEventCapacityReservation> result = _inner.ReserveCapacity(eventCount, causalRound);
        if (!result.IsSuccess)
        {
            return result;
        }

        return Result<IEventCapacityReservation>.Success(
            new RecordingReservation(result.Value, causalRound));
    }

    private sealed class RecordingReservation : IEventCapacityReservation
    {
        private readonly IEventCapacityReservation _inner;

        public RecordingReservation(IEventCapacityReservation inner, ushort causalRound)
        {
            _inner = inner;
            CausalRound = causalRound;
        }

        public ushort CausalRound { get; }

        public IReadOnlyList<uint> ReservedSequences => _inner.ReservedSequences;

        public Result<Unit> Publish(IReadOnlyList<EventEnvelope> events) => _inner.Publish(events);

        public Result<Unit> Release() => _inner.Release();

        public void Dispose()
        {
            _inner.Dispose();
        }
    }
}

internal sealed class ReplayTimerDelivery : ITimerDelivery
{
    private readonly TimeDomainService _time;
    private readonly TimerService _timers;
    private readonly IEventPublicationPort _publication;
    private readonly WorldId _worldId;

    public ReplayTimerDelivery(
        TimeDomainService time,
        TimerService timers,
        IEventPublicationPort publication,
        WorldId worldId)
    {
        _time = time;
        _timers = timers;
        _publication = publication;
        _worldId = worldId;
    }

    public Result<int> DeliverDue(long tick, int maxTimers)
    {
        Result<TimeDomainState> domainResult = _time.GetDomain(ReplayHarnessConstants.GameDomain);
        if (!domainResult.IsSuccess)
        {
            return Result<int>.Failure(domainResult.Error);
        }

        long nowUnits = domainResult.Value.ElapsedUnits;
        IReadOnlyList<TimerRecord> due = _timers.PopDue(ReplayHarnessConstants.GameDomain, nowUnits, maxTimers);
        if (due.Count == 0)
        {
            return Result<int>.Success(0);
        }

        List<EventEnvelope> envelopes = new(due.Count);
        for (int index = 0; index < due.Count; index++)
        {
            TimerRecord record = due[index];
            Result<ReplayTimerPayload> payloadResult = ReplayCanonicalCodec.DecodeTimerPayload(record.Payload);
            if (!payloadResult.IsSuccess)
            {
                return Result<int>.Failure(new GsrError(
                    ErrorCode.CorruptData,
                    "Timer record payload could not be decoded during delivery.",
                    string.Create(
                        CultureInfo.InvariantCulture,
                        $"TimerId={ReplayHarnessConstants.FormatStableId(record.Id.Value)}; {payloadResult.Error.Message}")));
            }

            if (record.DueUnits < 0)
            {
                return Result<int>.Failure(new GsrError(
                    ErrorCode.CorruptData,
                    "Timer record due units must be non-negative."));
            }

            Result<StableId> eventIdResult = StableIdDerivation.Derive(
                record.Id.Value,
                "gsr.replay.timer-event",
                checked((ulong)record.DueUnits));
            if (!eventIdResult.IsSuccess)
            {
                return Result<int>.Failure(eventIdResult.Error);
            }

            envelopes.Add(new EventEnvelope(
                new EventId(eventIdResult.Value),
                ReplayHarnessConstants.TimerEventType,
                _worldId,
                tick,
                ReplayHarnessConstants.GameDomain,
                nowUnits,
                record.Owner,
                new CausalityId(record.Id.Value),
                null,
                0,
                0,
                ReplayHarnessConstants.TimerPayloadSchema,
                1,
                new ReadOnlyMemory<byte>(record.Payload.ToArray())));
        }

        Result<IEventCapacityReservation> reservationResult = _publication.ReserveCapacity(envelopes.Count, 0);
        if (!reservationResult.IsSuccess)
        {
            return Result<int>.Failure(reservationResult.Error);
        }

        IEventCapacityReservation reservation = reservationResult.Value;
        Result<Unit> publishResult = reservation.Publish(Array.AsReadOnly(envelopes.ToArray()));
        if (publishResult.IsSuccess)
        {
            return Result<int>.Success(due.Count);
        }

        Result<Unit> releaseResult = reservation.Release();
        GsrError publishError = publishResult.Error;
        if (!releaseResult.IsSuccess)
        {
            string detail = (publishError.Detail is null ? string.Empty : publishError.Detail + " ") +
                "Release failed: " + releaseResult.Error.Message;
            publishError = publishError with { Detail = detail };
        }

        return Result<int>.Failure(publishError);
    }
}

internal sealed class ReplayTickSnapshotFactory : ITickSnapshotFactory
{
    private readonly WorldId _worldId;
    private readonly ulong _worldEpoch;
    private readonly ReplayDomainStore _domain;
    private readonly ReplayTickReadSlot _readSlot;

    public ReplayTickSnapshotFactory(
        WorldId worldId,
        ulong worldEpoch,
        ReplayDomainStore domain,
        ReplayTickReadSlot readSlot)
    {
        _worldId = worldId;
        _worldEpoch = worldEpoch;
        _domain = domain;
        _readSlot = readSlot;
    }

    public TickReadSnapshot Create(long tick)
    {
        _readSlot.Publish(_domain.CreateView(tick));
        return new TickReadSnapshot(_worldId, _worldEpoch, tick, tick);
    }
}

internal sealed class ReplayLifecycleMaintenance : ILifecycleMaintenance
{
    public Result<Unit> Run(long tick)
    {
        _ = tick;
        return Result<Unit>.Success(Unit.Value);
    }
}

internal sealed class ReplayInvariantValidator : IWorldInvariantValidator
{
    private readonly ReplayDomainStore _domain;

    public ReplayInvariantValidator(ReplayDomainStore domain)
    {
        _domain = domain;
    }

    public Result<Unit> Validate(long tick)
    {
        _ = tick;
        return _domain.Validate();
    }
}

internal sealed class ReplayTickCompletion : ITickCompletion
{
    private readonly TickReplayHarness _harness;

    public ReplayTickCompletion(TickReplayHarness harness)
    {
        _harness = harness;
    }

    public Result<Unit> MarkCompleted(long tick)
    {
        return _harness.MarkTickCompleted(tick);
    }
}

internal sealed class ReplaySnapshotBarrier : ISnapshotBarrier
{
    private readonly TickReplayHarness _harness;

    public ReplaySnapshotBarrier(TickReplayHarness harness)
    {
        _harness = harness;
    }

    public Result<long> Publish(long completedTick)
    {
        return _harness.PublishSnapshotBarrier(completedTick);
    }
}

internal sealed class ReplayRestoreSlot
{
    public ReplaySnapshotDto? Dto { get; private set; }

    public void Set(ReplaySnapshotDto dto)
    {
        Dto = dto;
    }
}

internal sealed class ReplaySaveParticipant : ISnapshotParticipant
{
    private readonly ReplaySnapshotDto _dto;

    public ReplaySaveParticipant(ReplaySnapshotDto dto)
    {
        _dto = dto;
    }

    public string ParticipantId => ReplayHarnessConstants.ParticipantId;

    public int CaptureOrder => 0;

    public IReadOnlyList<SnapshotChunk> Capture(in SnapshotContext context)
    {
        _ = context;
        byte[] payload = ReplayCanonicalCodec.EncodeSnapshotDto(_dto);
        SnapshotChunk chunk = new(
            new SnapshotChunkId("chunk.replay.snapshot"),
            ReplayHarnessConstants.SnapshotSchema,
            ReplayHarnessConstants.SnapshotSchemaVersion,
            ReplayHarnessConstants.ParticipantId,
            true,
            new ReadOnlyMemory<byte>(payload),
            SnapshotChecksum.ComputeChunkChecksum(payload));
        return Array.AsReadOnly(new[] { chunk });
    }

    public Result<Unit> RestorePrimary(
        in SnapshotContext context,
        IReadOnlyList<SnapshotChunk> chunks,
        IRestoreIdentityDirectory identities)
    {
        _ = context;
        _ = chunks;
        _ = identities;
        return Result<Unit>.Failure(new GsrError(
            ErrorCode.InvalidState,
            "Save participant cannot perform restore."));
    }

    public Result<Unit> RestoreReferences(in SnapshotContext context, IRestoreIdentityDirectory identities)
    {
        _ = context;
        _ = identities;
        return Result<Unit>.Failure(new GsrError(
            ErrorCode.InvalidState,
            "Save participant cannot perform restore."));
    }

    public Result<Unit> ValidateRestored(in SnapshotContext context)
    {
        _ = context;
        return Result<Unit>.Failure(new GsrError(
            ErrorCode.InvalidState,
            "Save participant cannot perform restore."));
    }
}

internal sealed class ReplayRestoreParticipant : ISnapshotParticipant
{
    private readonly ReplayRestoreSlot _slot;
    private readonly ReplayInput _input;
    private readonly IReadOnlyList<ModVersion> _canonicalMods;
    private readonly IReadOnlyList<ReplayCommand> _canonicalCommands;

    public ReplayRestoreParticipant(
        ReplayRestoreSlot slot,
        ReplayInput input,
        IReadOnlyList<ModVersion> canonicalMods,
        IReadOnlyList<ReplayCommand> canonicalCommands)
    {
        _slot = slot;
        _input = input;
        _canonicalMods = canonicalMods;
        _canonicalCommands = canonicalCommands;
    }

    public string ParticipantId => ReplayHarnessConstants.ParticipantId;

    public int CaptureOrder => 0;

    public IReadOnlyList<SnapshotChunk> Capture(in SnapshotContext context)
    {
        _ = context;
        throw new InvalidOperationException("Restore participant is not used for capture.");
    }

    public Result<Unit> RestorePrimary(
        in SnapshotContext context,
        IReadOnlyList<SnapshotChunk> chunks,
        IRestoreIdentityDirectory identities)
    {
        _ = identities;
        if (chunks.Count != 1)
        {
            return Result<Unit>.Failure(new GsrError(
                ErrorCode.ValidationFailed,
                "Replay snapshot must contain exactly one participant chunk.",
                string.Create(CultureInfo.InvariantCulture, $"ChunkCount={chunks.Count}.")));
        }

        SnapshotChunk chunk = chunks[0];
        if (chunk.Schema != ReplayHarnessConstants.SnapshotSchema ||
            chunk.SchemaVersion != ReplayHarnessConstants.SnapshotSchemaVersion)
        {
            return Result<Unit>.Failure(new GsrError(
                ErrorCode.SchemaMismatch,
                "Replay snapshot chunk schema/version is unsupported.",
                $"Schema='{chunk.Schema.Value}'; Version={chunk.SchemaVersion}."));
        }

        if (!string.Equals(chunk.OwnerModuleId, ReplayHarnessConstants.ParticipantId, StringComparison.Ordinal))
        {
            return Result<Unit>.Failure(new GsrError(
                ErrorCode.ValidationFailed,
                "Replay snapshot chunk owner module does not match the replay participant."));
        }

        if (!chunk.Required)
        {
            return Result<Unit>.Failure(new GsrError(
                ErrorCode.ValidationFailed,
                "Replay snapshot chunk must be marked required."));
        }

        Result<ReplaySnapshotDto> decoded = ReplayCanonicalCodec.DecodeSnapshotDto(chunk.Payload);
        if (!decoded.IsSuccess)
        {
            return Result<Unit>.Failure(decoded.Error);
        }

        ReplaySnapshotDto dto = decoded.Value;
        if (dto.WorldId != context.WorldId || dto.CompletedTick != context.CompletedTick)
        {
            return Result<Unit>.Failure(new GsrError(
                ErrorCode.ValidationFailed,
                "Replay snapshot payload identity does not match the snapshot context.",
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"PayloadTick={dto.CompletedTick}; ContextTick={context.CompletedTick}.")));
        }

        _slot.Set(dto);
        return Result<Unit>.Success(Unit.Value);
    }

    public Result<Unit> RestoreReferences(in SnapshotContext context, IRestoreIdentityDirectory identities)
    {
        _ = context;
        _ = identities;
        if (_slot.Dto is null)
        {
            return Result<Unit>.Failure(new GsrError(
                ErrorCode.InvalidState,
                "Replay snapshot payload has not been restored."));
        }

        return Result<Unit>.Success(Unit.Value);
    }

    public Result<Unit> ValidateRestored(in SnapshotContext context)
    {
        _ = context;
        ReplaySnapshotDto? dto = _slot.Dto;
        if (dto is null)
        {
            return Result<Unit>.Failure(new GsrError(
                ErrorCode.InvalidState,
                "Replay snapshot payload has not been restored."));
        }

        return ReplaySnapshotValidation.Validate(dto, _input, _canonicalMods, _canonicalCommands);
    }
}

internal static class ReplaySnapshotValidation
{
    public static Result<Unit> Validate(
        ReplaySnapshotDto dto,
        ReplayInput input,
        IReadOnlyList<ModVersion> canonicalInputMods,
        IReadOnlyList<ReplayCommand> canonicalCommands)
    {
        if (dto.FormatVersion != ReplayCanonicalCodec.SnapshotDtoFormatVersion)
        {
            return Failure(ErrorCode.SchemaMismatch, "Replay snapshot DTO format version is unsupported.");
        }

        if (dto.WorldId != input.WorldId ||
            dto.WorldSeed != input.WorldSeed ||
            !string.Equals(dto.RuntimeVersion, input.RuntimeVersion, StringComparison.Ordinal) ||
            !string.Equals(dto.ContentSetHash, input.ContentSetHash, StringComparison.Ordinal) ||
            !string.Equals(dto.DeterminismProfile, input.DeterminismProfile, StringComparison.Ordinal))
        {
            return Failure(
                ErrorCode.SchemaMismatch,
                "Replay snapshot metadata does not match the fixed replay input.");
        }

        if (dto.CompletedTick < 0)
        {
            return Failure(ErrorCode.CorruptData, "Replay snapshot completed tick is negative.");
        }

        if (dto.ModVersions.Count != canonicalInputMods.Count)
        {
            return Failure(ErrorCode.SchemaMismatch, "Replay snapshot Mod set does not match the fixed input.");
        }

        for (int index = 0; index < canonicalInputMods.Count; index++)
        {
            ModVersion expected = canonicalInputMods[index];
            ModVersion actual = dto.ModVersions[index];
            if (!string.Equals(expected.ModId, actual.ModId, StringComparison.Ordinal) ||
                !string.Equals(expected.Version, actual.Version, StringComparison.Ordinal) ||
                !string.Equals(expected.ContentHash, actual.ContentHash, StringComparison.Ordinal))
            {
                return Failure(
                    ErrorCode.SchemaMismatch,
                    "Replay snapshot Mod version/hash does not match the fixed input.",
                    $"ModId='{expected.ModId}'.");
            }
        }

        if (!Equals(dto.ProcessorConfig, input.ProcessorConfig))
        {
            return Failure(
                ErrorCode.SchemaMismatch,
                "Replay snapshot processor configuration does not match the fixed input.");
        }

        string expectedPrefix = ReplayInputRules.ComputeExternalPrefixHash(canonicalCommands, dto.CompletedTick);
        if (!string.Equals(dto.ExternalInputPrefixHash, expectedPrefix, StringComparison.Ordinal))
        {
            return Failure(
                ErrorCode.SchemaMismatch,
                "Replay snapshot external input prefix hash does not match the fixed command stream.");
        }

        HashSet<StableId> entityIds = new();
        for (int index = 0; index < dto.Entities.Count; index++)
        {
            ReplayEntitySnapshot entity = dto.Entities[index];
            if (entity.StableId.IsEmpty || entity.Version < 0)
            {
                return Failure(ErrorCode.CorruptData, "Replay snapshot contains an invalid entity state.");
            }

            if (!entityIds.Add(entity.StableId))
            {
                return Failure(
                    ErrorCode.CorruptData,
                    "Replay snapshot contains duplicate entity identities.",
                    $"StableId={ReplayHarnessConstants.FormatStableId(entity.StableId)}.");
            }
        }

        IReadOnlyList<RngStreamKey> expectedStreams = ReplayInputRules.ExpectedStreamKeys(
            input.WorldId,
            input.ProcessorConfig);
        if (dto.RngStreams.Count != expectedStreams.Count)
        {
            return Failure(
                ErrorCode.SchemaMismatch,
                "Replay snapshot RNG stream count does not match the fixed processor configuration.");
        }

        for (int index = 0; index < expectedStreams.Count; index++)
        {
            ReplayRngStreamSnapshot actual = dto.RngStreams[index];
            RngStreamKey expected = expectedStreams[index];
            if (actual.OwnerId != expected.OwnerId ||
                !string.Equals(actual.StreamName, expected.StreamName, StringComparison.Ordinal) ||
                actual.StreamVersion != expected.StreamVersion)
            {
                return Failure(
                    ErrorCode.SchemaMismatch,
                    "Replay snapshot RNG stream identity does not match the fixed processor configuration.",
                    $"StreamIndex={index}.");
            }
        }

        if (dto.TimeDomains.Count != 1 || dto.TimeDomains[0].Id != ReplayHarnessConstants.GameDomain)
        {
            return Failure(
                ErrorCode.CorruptData,
                "Replay snapshot time domains do not match the replay world domain configuration.");
        }

        if (dto.TimerSnapshot.Timers.Count > 100_000 ||
            dto.EventQueueSnapshot.Capacity != input.ProcessorConfig.EventQueueCapacity ||
            dto.EventQueueSnapshot.SystemSourceId != ReplayHarnessConstants.SystemSourceId ||
            dto.EventQueueSnapshot.PendingEvents.Count > dto.EventQueueSnapshot.Capacity)
        {
            return Failure(
                ErrorCode.CorruptData,
                "Replay snapshot timer or event queue state is inconsistent with the fixed configuration.");
        }

        return Result<Unit>.Success(Unit.Value);
    }

    private static Result<Unit> Failure(ErrorCode code, string message, string? detail = null)
    {
        return Result<Unit>.Failure(new GsrError(code, message, detail));
    }
}

internal sealed class ReplayStagingWorld : ISimulationWorld
{
    private bool _disposed;

    public ReplayStagingWorld(WorldId id, ulong epoch, long completedTick)
    {
        Id = id;
        Epoch = epoch;
        CompletedTick = completedTick;
        State = WorldState.Created;
    }

    public WorldId Id { get; }

    public ulong Epoch { get; }

    public WorldState State { get; private set; }

    public long CompletedTick { get; private set; }

    public Result<Unit> Configure()
    {
        if (State != WorldState.Created)
        {
            return Result<Unit>.Failure(new GsrError(
                ErrorCode.InvalidState,
                "Staging world can only be configured from Created."));
        }

        State = WorldState.Configured;
        return Result<Unit>.Success(Unit.Value);
    }

    public Result<Unit> Initialize()
    {
        if (State != WorldState.Configured)
        {
            return Result<Unit>.Failure(new GsrError(
                ErrorCode.InvalidState,
                "Staging world can only be initialized from Configured."));
        }

        State = WorldState.Active;
        return Result<Unit>.Success(Unit.Value);
    }

    public Result<Unit> Pause()
    {
        if (State != WorldState.Active)
        {
            return Result<Unit>.Failure(new GsrError(
                ErrorCode.InvalidState,
                "Staging world can only be paused from Active."));
        }

        State = WorldState.Paused;
        return Result<Unit>.Success(Unit.Value);
    }

    public Result<Unit> Resume()
    {
        if (State != WorldState.Paused)
        {
            return Result<Unit>.Failure(new GsrError(
                ErrorCode.InvalidState,
                "Staging world can only be resumed from Paused."));
        }

        State = WorldState.Active;
        return Result<Unit>.Success(Unit.Value);
    }

    public TickResult AdvanceOneTick()
    {
        long attemptedTick = CompletedTick == long.MaxValue ? long.MaxValue : CompletedTick + 1;
        return new TickResult(
            Id,
            attemptedTick,
            CompletedTick,
            TickStatus.Rejected,
            TickPhase.Idle,
            Array.Empty<CommandResult>(),
            new[]
            {
                new GsrError(
                    ErrorCode.InvalidState,
                    "Restored staging world is an activation shell and does not execute ticks."),
            });
    }

    public Result<Unit> BeginStop()
    {
        if (_disposed)
        {
            return Result<Unit>.Success(Unit.Value);
        }

        State = WorldState.Stopping;
        return Result<Unit>.Success(Unit.Value);
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        State = WorldState.Disposed;
    }
}

internal sealed class ReplayStagingWorldFactory : IStagingWorldFactory
{
    public List<ReplayStagingWorld> CreatedWorlds { get; } = new();

    public Result<ISimulationWorld> CreateStaging(in StagingWorldRequest request)
    {
        ReplayStagingWorld world = new(request.WorldId, request.WorldEpoch, request.Header.CompletedTick);
        CreatedWorlds.Add(world);
        return Result<ISimulationWorld>.Success(world);
    }
}

internal sealed class ReplayHostSlot : IRestoreHostSlot
{
    public ReplayHostSlot(ISimulationWorld? currentWorld = null)
    {
        CurrentWorld = currentWorld;
    }

    public ISimulationWorld? CurrentWorld { get; private set; }

    public int SwapCalls { get; private set; }

    public Result<WorldSwapResult> ActivateAndSwap(WorldSwapRequest request)
    {
        SwapCalls++;
        if (request.StagingWorld is null)
        {
            return Result<WorldSwapResult>.Failure(new GsrError(
                ErrorCode.InvalidArgument,
                "Staging world is null."));
        }

        if (!ReferenceEquals(CurrentWorld, request.ExpectedCurrentWorld))
        {
            return Result<WorldSwapResult>.Failure(new GsrError(
                ErrorCode.ConcurrencyConflict,
                "Active world slot changed before swap."));
        }

        ISimulationWorld? previous = CurrentWorld;
        CurrentWorld = request.StagingWorld;
        return Result<WorldSwapResult>.Success(new WorldSwapResult(previous, request.StagingWorld));
    }
}

internal sealed class ReplayRuntimeComponents
{
    public required ReplayInput Input { get; init; }
    public required IReadOnlyList<ModVersion> Mods { get; init; }
    public required IReadOnlyList<ReplayCommand> ExternalCommands { get; init; }
    public required ReplayProcessorConfig Config { get; init; }
    public required WorldId WorldId { get; init; }
    public required ulong WorldEpoch { get; init; }
    public required ulong WorldSeed { get; init; }
    public required ReplayDomainStore Domain { get; init; }
    public required RngService Rng { get; init; }
    public required IReadOnlyList<IRandomStream> Streams { get; init; }
    public required TimeDomainService Time { get; init; }
    public required TimerService Timers { get; init; }
    public required EventSchemaRegistry EventSchemas { get; init; }
    public required EventSubscriptionIndex Subscriptions { get; init; }
    public required BoundedEventQueue EventQueue { get; init; }
    public required RecordingEventQueue RecordingQueue { get; init; }
    public required RecordingCommitCoordinator Commits { get; init; }
    public required ReplayTraceCollector Collector { get; init; }
    public required ReplayTickReadSlot ReadSlot { get; init; }
    public required IInputIngress Ingress { get; init; }
    public required IProcessorScheduler Scheduler { get; init; }
    public required ICausalEventLoop CausalLoop { get; init; }
    public required ITimerDelivery TimerDelivery { get; init; }
    public required ITickSnapshotFactory SnapshotFactory { get; init; }
    public required ILifecycleMaintenance Lifecycle { get; init; }
    public required IWorldInvariantValidator Invariants { get; init; }
}

/// <summary>
/// Deterministic replay harness built from real runtime components (SimulationRunner, TimeDomainService,
/// RngService, TimerService, CommitCoordinator with IntentBuffers, ScheduleGraphBuilder, BoundedEventQueue,
/// EventDispatcher/CausalEventLoop) plus strongly typed test domain handlers/processors. Supports fixed-input
/// repeated runs, worker counts 1/2/4/8 with deterministic CommandOrderKey merging, per-tick hashing,
/// trajectory comparison, snapshot save, and staging-world restore continuation.
/// </summary>
public sealed class TickReplayHarness : IDisposable
{
    private readonly object _stateGate = new();
    private readonly ReplayRuntimeComponents _runtime;
    private readonly SimulationRunner _runner;
    private readonly List<ReplayTickTrace> _traces = new();
    private readonly List<TickStateRecord> _trajectoryRecords = new();
    private ulong _worldEpoch;
    private long _completedTick;
    private bool _faulted;
    private bool _disposed;

    private TickReplayHarness(
        ReplayRuntimeComponents runtime,
        ulong worldEpoch,
        long completedTick)
    {
        _runtime = runtime;
        _worldEpoch = worldEpoch;
        _completedTick = completedTick;
        _runner = new SimulationRunner(
            runtime.WorldId,
            runtime.Ingress,
            runtime.Time,
            runtime.TimerDelivery,
            runtime.SnapshotFactory,
            runtime.Scheduler,
            runtime.Commits,
            runtime.CausalLoop,
            runtime.Lifecycle,
            new ReplayTickCompletion(this),
            runtime.Invariants,
            new ReplaySnapshotBarrier(this),
            runtime.Config.MaxEventsPerTick,
            runtime.Config.MaxCommandsPerTick,
            checked((ushort)runtime.Config.MaxCausalRounds));
    }

    public ReplayInput Input => _runtime.Input;

    public WorldId WorldId => _runtime.WorldId;

    public ulong WorldEpoch
    {
        get
        {
            lock (_stateGate)
            {
                return _worldEpoch;
            }
        }
    }

    public long CompletedTick
    {
        get
        {
            lock (_stateGate)
            {
                return _completedTick;
            }
        }
    }

    public bool IsFaulted
    {
        get
        {
            lock (_stateGate)
            {
                return _faulted;
            }
        }
    }

    /// <summary>Builds a harness from the fixed initial-state DTO and runs no ticks yet.</summary>
    public static Result<TickReplayHarness> Create(ReplayInput input)
    {
        Result<Unit> validation = ReplayInputRules.Validate(input);
        if (!validation.IsSuccess)
        {
            return Result<TickReplayHarness>.Failure(validation.Error);
        }

        IReadOnlyList<ModVersion> mods = ReplayInputRules.CanonicalMods(input);
        IReadOnlyList<ReplayCommand> commands = ReplayInputRules.CanonicalExternalCommands(input);
        Result<ReplayRuntimeComponents> built = BuildInitialComponents(input, mods, commands);
        if (!built.IsSuccess)
        {
            return Result<TickReplayHarness>.Failure(built.Error);
        }

        return Result<TickReplayHarness>.Success(
            new TickReplayHarness(built.Value, input.WorldEpoch, completedTick: 0));
    }

    /// <summary>
    /// Saves a deterministic snapshot at the current completed tick through SnapshotCaptureCoordinator and
    /// AtomicSnapshotStore. Capture is read-only; a failed write returns the failure without changing run state.
    /// </summary>
    public Result<SnapshotCaptureCheckpoint> SaveSnapshot(
        string storeRoot,
        ISnapshotIoFaultInjector? faultInjector = null)
    {
        if (_disposed)
        {
            throw new ObjectDisposedException(nameof(TickReplayHarness));
        }

        if (string.IsNullOrWhiteSpace(storeRoot))
        {
            return Result<SnapshotCaptureCheckpoint>.Failure(new GsrError(
                ErrorCode.InvalidArgument,
                "Snapshot store root directory must not be empty."));
        }

        long tick = CompletedTick;
        Result<ReplaySnapshotDto> dtoResult = CaptureSnapshotDto(tick);
        if (!dtoResult.IsSuccess)
        {
            return Result<SnapshotCaptureCheckpoint>.Failure(dtoResult.Error);
        }

        Result<StateDescriptor> descriptorResult = BuildStateDescriptor(tick);
        if (!descriptorResult.IsSuccess)
        {
            return Result<SnapshotCaptureCheckpoint>.Failure(descriptorResult.Error);
        }

        StateHash stateHash = StateHasher.Compute(descriptorResult.Value);
        ReplaySaveParticipant participant = new(dtoResult.Value);
        AtomicSnapshotStore store = new(storeRoot, faultInjector);
        SnapshotCaptureCoordinator coordinator = new(store);
        SnapshotContext context = new(
            _runtime.WorldId,
            tick,
            tick,
            _runtime.Input.RuntimeVersion,
            _runtime.Input.ContentSetHash);
        Result<SnapshotManifest> capture = coordinator.CaptureAndWrite(
            new ISnapshotParticipant[] { participant },
            context,
            _runtime.Input.DeterminismProfile,
            new[] { ReplayHarnessConstants.SnapshotSchema });
        if (!capture.IsSuccess)
        {
            return Result<SnapshotCaptureCheckpoint>.Failure(capture.Error);
        }

        return Result<SnapshotCaptureCheckpoint>.Success(
            new SnapshotCaptureCheckpoint(tick, stateHash, capture.Value));
    }

    /// <summary>
    /// Reads the latest stored snapshot, restores it via StagingWorldRestoreCoordinator into a fresh staging world,
    /// validates fixed-input compatibility, and returns a continuation harness starting at the saved completed tick.
    /// Any failure returns a typed diagnostic and never mutates an existing harness.
    /// </summary>
    public static ReplayRestoreResult RestoreFromSnapshot(ReplayInput input, string storeRoot)
    {
        if (input is null)
        {
            return new ReplayRestoreResult(
                false,
                null,
                null,
                null,
                new GsrError(ErrorCode.InvalidArgument, "Replay input is null."));
        }

        Result<Unit> validation = ReplayInputRules.Validate(input);
        if (!validation.IsSuccess)
        {
            return new ReplayRestoreResult(false, null, null, null, validation.Error);
        }

        if (string.IsNullOrWhiteSpace(storeRoot))
        {
            return new ReplayRestoreResult(
                false,
                null,
                null,
                null,
                new GsrError(ErrorCode.InvalidArgument, "Snapshot store root directory must not be empty."));
        }

        IReadOnlyList<ModVersion> mods = ReplayInputRules.CanonicalMods(input);
        IReadOnlyList<ReplayCommand> commands = ReplayInputRules.CanonicalExternalCommands(input);
        AtomicSnapshotStore store = new(storeRoot);
        Result<SnapshotManifest> latest = store.ReadLatest(input.WorldId);
        if (!latest.IsSuccess)
        {
            return new ReplayRestoreResult(false, null, null, null, latest.Error);
        }

        ReplayRestoreSlot slot = new();
        ReplayRestoreParticipant participant = new(slot, input, mods, commands);
        ReplayStagingWorldFactory factory = new();
        ReplayHostSlot host = new(currentWorld: null);
        RestoreSchemaMigrationCatalog catalog = new(
            new[] { new RestoreSchemaTarget(ReplayHarnessConstants.SnapshotSchema, ReplayHarnessConstants.SnapshotSchemaVersion) });
        StagingRestoreConfiguration configuration = new(
            DeterminismProfile: input.DeterminismProfile,
            RequiredSchemas: new[] { ReplayHarnessConstants.SnapshotSchema });
        StagingWorldRestoreCoordinator coordinator = new(
            new ISnapshotParticipant[] { participant },
            factory,
            catalog,
            host,
            configuration);
        RestoreOptions options = new(
            PreserveUnknownOptionalChunks: true,
            ExpectedRuntimeVersion: input.RuntimeVersion,
            ExpectedContentSetHash: input.ContentSetHash,
            RequireDeterminismProfileMatch: true);
        WorldRestoreReport report = coordinator.RestoreWithReport(latest.Value, options);
        if (!report.Succeeded)
        {
            return new ReplayRestoreResult(false, null, report, latest.Value, FormatRestoreError(report));
        }

        ReplaySnapshotDto? dto = slot.Dto;
        if (dto is null)
        {
            return new ReplayRestoreResult(
                false,
                null,
                report,
                latest.Value,
                new GsrError(
                    ErrorCode.CoreInvariantViolation,
                    "Restore coordinator activated a staging world without restoring replay DTO state."));
        }

        ISimulationWorld? activatedWorld = report.World;
        if (activatedWorld is null)
        {
            return new ReplayRestoreResult(
                false,
                null,
                report,
                latest.Value,
                new GsrError(
                    ErrorCode.CoreInvariantViolation,
                    "Restore report succeeded without an activated staging world."));
        }

        ulong restoredEpoch = activatedWorld.Epoch;
        if (restoredEpoch == 0)
        {
            return new ReplayRestoreResult(
                false,
                null,
                report,
                latest.Value,
                new GsrError(
                    ErrorCode.CoreInvariantViolation,
                    "Activated staging world has an invalid zero epoch."));
        }

        Result<ReplayRuntimeComponents> built = BuildRestoredComponents(
            input,
            mods,
            commands,
            dto,
            restoredEpoch);
        if (!built.IsSuccess)
        {
            return new ReplayRestoreResult(false, null, report, latest.Value, built.Error);
        }

        TickReplayHarness harness = new(built.Value, restoredEpoch, dto.CompletedTick);
        return new ReplayRestoreResult(true, harness, report, latest.Value, default);
    }

    /// <summary>
    /// Runs ticks from <see cref="CompletedTick"/> + 1 through <paramref name="targetCompletedTick"/> inclusive and
    /// returns strongly typed per-tick traces, RNG states/draw counts, order sequences, checkpoints, and hashes.
    /// </summary>
    public ReplayRunResult Run(long targetCompletedTick)
    {
        if (_disposed)
        {
            throw new ObjectDisposedException(nameof(TickReplayHarness));
        }

        long startTick = CompletedTick;
        if (targetCompletedTick < startTick)
        {
            throw new ArgumentOutOfRangeException(
                nameof(targetCompletedTick),
                targetCompletedTick,
                "Target completed tick cannot precede the current completed tick.");
        }

        List<GsrError> diagnostics = new();
        TickStatus finalStatus = TickStatus.Completed;
        GsrError? failure = null;
        bool allCompleted = true;

        while (CompletedTick < targetCompletedTick)
        {
            if (IsFaulted)
            {
                allCompleted = false;
                finalStatus = TickStatus.Faulted;
                failure = new GsrError(
                    ErrorCode.InvalidState,
                    "Replay harness world is faulted and cannot advance further ticks.");
                diagnostics.Add(failure.Value);
                break;
            }

            long completed = CompletedTick;
            TickResult tickResult = _runner.AdvanceOneTick(completed);
            for (int index = 0; index < tickResult.Errors.Count; index++)
            {
                diagnostics.Add(tickResult.Errors[index]);
            }

            if (tickResult.Status != TickStatus.Completed)
            {
                allCompleted = false;
                finalStatus = tickResult.Status;
                failure = tickResult.Errors.Count > 0
                    ? tickResult.Errors[0]
                    : new GsrError(
                        ErrorCode.CoreInvariantViolation,
                        "Tick execution did not complete and returned no diagnostic.",
                        $"AttemptedTick={tickResult.AttemptedTick}; Status={tickResult.Status}.");
                if (tickResult.Status == TickStatus.Faulted)
                {
                    lock (_stateGate)
                    {
                        _faulted = true;
                    }
                }

                break;
            }

            if (tickResult.CompletedTick != completed + 1)
            {
                allCompleted = false;
                finalStatus = TickStatus.Faulted;
                failure = new GsrError(
                    ErrorCode.CoreInvariantViolation,
                    "Completed tick did not advance by exactly one after a completed tick.",
                    $"Previous={completed}; Completed={tickResult.CompletedTick}.");
                lock (_stateGate)
                {
                    _faulted = true;
                }

                diagnostics.Add(failure.Value);
                break;
            }
        }

        long endTick = CompletedTick;
        List<ReplayTickTrace> selectedTraces = new();
        for (int index = 0; index < _traces.Count; index++)
        {
            ReplayTickTrace trace = _traces[index];
            if (trace.Tick > startTick && trace.Tick <= endTick)
            {
                selectedTraces.Add(trace);
            }
        }

        List<TickStateRecord> selectedRecords = new();
        for (int index = 0; index < _trajectoryRecords.Count; index++)
        {
            TickStateRecord record = _trajectoryRecords[index];
            if (record.Tick > startTick && record.Tick <= endTick)
            {
                selectedRecords.Add(record);
            }
        }

        StateTrajectory trajectory = new(_runtime.WorldId, selectedRecords);
        return new ReplayRunResult(
            _runtime.WorldId,
            startTick,
            endTick,
            allCompleted && failure is null,
            finalStatus,
            failure,
            trajectory,
            selectedTraces,
            trajectory.ComputeOverallHash(),
            diagnostics);
    }

    /// <summary>
    /// Compares two run results (or slices) and returns earliest divergence tick, differing schema/ObjectRef
    /// fields, and command/event order differences. Equivalent runs return IsEquivalent=true with no differences.
    /// </summary>
    public static ReplayRunDiff CompareRuns(ReplayRunResult expected, ReplayRunResult actual)
    {
        ArgumentNullException.ThrowIfNull(expected);
        ArgumentNullException.ThrowIfNull(actual);
        TrajectoryDiff trajectoryDiff = StateHasher.Compare(expected.Trajectory, actual.Trajectory);
        List<ReplayOrderDifference> orderDifferences = CompareOrderTraces(expected, actual);
        long? earliest = trajectoryDiff.EarliestDivergenceTick;
        for (int index = 0; index < orderDifferences.Count; index++)
        {
            long tick = orderDifferences[index].Tick;
            if (!earliest.HasValue || tick < earliest.Value)
            {
                earliest = tick;
            }
        }

        StateHash? expectedHash = trajectoryDiff.ExpectedHash;
        StateHash? actualHash = trajectoryDiff.ActualHash;
        if (earliest.HasValue &&
            (!trajectoryDiff.EarliestDivergenceTick.HasValue || earliest.Value != trajectoryDiff.EarliestDivergenceTick.Value))
        {
            expectedHash = FindTrajectoryHash(expected, earliest.Value);
            actualHash = FindTrajectoryHash(actual, earliest.Value);
        }

        bool equivalent = trajectoryDiff.IsEquivalent && orderDifferences.Count == 0;
        string summary = BuildRunDiffSummary(equivalent, trajectoryDiff, orderDifferences, earliest);
        return new ReplayRunDiff(
            equivalent,
            earliest,
            expectedHash,
            actualHash,
            trajectoryDiff.FieldDifferences,
            orderDifferences,
            summary);
    }

    public void Dispose()
    {
        lock (_stateGate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
        }
    }

    internal Result<Unit> MarkTickCompleted(long tick)
    {
        lock (_stateGate)
        {
            if (_faulted)
            {
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.InvalidState,
                    "Replay harness world is faulted and cannot complete a tick."));
            }

            if (_completedTick == long.MaxValue || tick != _completedTick + 1)
            {
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.CoreInvariantViolation,
                    "Replay tick completion is out of sequence.",
                    string.Create(
                        CultureInfo.InvariantCulture,
                        $"CompletedTick={_completedTick}; RequestedTick={tick}.")));
            }

            _completedTick = tick;
            return Result<Unit>.Success(Unit.Value);
        }
    }

    internal Result<long> PublishSnapshotBarrier(long completedTick)
    {
        lock (_stateGate)
        {
            long observedTick = _completedTick;
            if (completedTick != observedTick)
            {
                return Result<long>.Failure(new GsrError(
                    ErrorCode.CoreInvariantViolation,
                    "Snapshot barrier tick does not match the completed tick.",
                    string.Create(
                        CultureInfo.InvariantCulture,
                        $"CompletedTick={observedTick}; BarrierTick={completedTick}.")));
            }

            Result<StateDescriptor> descriptorResult = BuildStateDescriptor(completedTick);
            if (!descriptorResult.IsSuccess)
            {
                return Result<long>.Failure(descriptorResult.Error);
            }

            StateHashResult hashResult = StateHasher.HashState(descriptorResult.Value);
            IReadOnlyList<ReplayCommandOrderEntry> commandOrders =
                _runtime.Collector.GetCommandOrder(completedTick);
            IReadOnlyList<ReplayEventOrderEntry> eventOrders =
                _runtime.Collector.GetEventOrder(completedTick);
            IReadOnlyList<ReplayRngTrace> rngTraces = CaptureRngTraces();
            ReplayCheckpoint checkpoint = new(
                completedTick,
                hashResult.Hash,
                _runtime.Domain.ComputeVersionSum(),
                _runtime.Domain.EntityCount,
                commandOrders.Count,
                eventOrders.Count,
                completedTick);
            ReplayTickTrace trace = new(
                completedTick,
                hashResult.Hash,
                checkpoint,
                commandOrders,
                eventOrders,
                rngTraces);
            _traces.Add(trace);
            _trajectoryRecords.Add(new TickStateRecord(
                completedTick,
                _runtime.WorldId,
                hashResult.Hash,
                hashResult.Fields));
            return Result<long>.Success(completedTick);
        }
    }

    private static Result<ReplayRuntimeComponents> BuildInitialComponents(
        ReplayInput input,
        IReadOnlyList<ModVersion> mods,
        IReadOnlyList<ReplayCommand> commands)
    {
        ReplayTraceCollector collector = new();
        ReplayDomainStore domain = new(
            input.WorldId,
            input.InitialState.Entities,
            input.InitialState.GlobalCounter);
        Result<EventSchemaRegistry> schemasResult = CreateEventSchemas();
        if (!schemasResult.IsSuccess)
        {
            return Result<ReplayRuntimeComponents>.Failure(schemasResult.Error);
        }

        RngService rng = new(input.WorldId, input.WorldSeed);
        IReadOnlyList<RngStreamKey> streamKeys = ReplayInputRules.ExpectedStreamKeys(
            input.WorldId,
            input.ProcessorConfig);
        List<IRandomStream> streams = new(streamKeys.Count);
        for (int index = 0; index < streamKeys.Count; index++)
        {
            Result<IRandomStream> opened = rng.Open(streamKeys[index]);
            if (!opened.IsSuccess)
            {
                return Result<ReplayRuntimeComponents>.Failure(opened.Error);
            }

            streams.Add(opened.Value);
        }

        TimeDomainService time = new(
            new SimulationTick(0),
            new[]
            {
                new TimeDomainState(
                    ReplayHarnessConstants.GameDomain,
                    0,
                    0,
                    new RationalRate(1, 1),
                    false,
                    TimeDomainPausePolicy.Freeze,
                    0),
            });
        Result<TimerService> timersResult = CreateInitialTimerService(input, domain);
        if (!timersResult.IsSuccess)
        {
            return Result<ReplayRuntimeComponents>.Failure(timersResult.Error);
        }

        BoundedEventQueue eventQueue = new(
            input.ProcessorConfig.EventQueueCapacity,
            ReplayHarnessConstants.SystemSourceId,
            schemasResult.Value);
        return BuildPipelineComponents(
            input,
            mods,
            commands,
            domain,
            rng,
            streams,
            time,
            timersResult.Value,
            schemasResult.Value,
            eventQueue,
            collector,
            input.WorldEpoch);
    }

    private static Result<ReplayRuntimeComponents> BuildRestoredComponents(
        ReplayInput input,
        IReadOnlyList<ModVersion> mods,
        IReadOnlyList<ReplayCommand> commands,
        ReplaySnapshotDto dto,
        ulong worldEpoch)
    {
        ReplayTraceCollector collector = new();
        List<ReplayEntitySeed> seeds = new(dto.Entities.Count);
        for (int index = 0; index < dto.Entities.Count; index++)
        {
            ReplayEntitySnapshot entity = dto.Entities[index];
            seeds.Add(new ReplayEntitySeed(
                entity.StableId,
                entity.Counter,
                entity.Energy,
                entity.Digest,
                entity.Version));
        }

        ReplayDomainStore domain = new(input.WorldId, seeds, dto.GlobalCounter);
        RngService rng = new(input.WorldId, dto.WorldSeed);
        IReadOnlyList<RngStreamKey> streamKeys = ReplayInputRules.ExpectedStreamKeys(
            input.WorldId,
            input.ProcessorConfig);
        List<IRandomStream> streams = new(streamKeys.Count);
        for (int index = 0; index < streamKeys.Count; index++)
        {
            ReplayRngStreamSnapshot snapshot = dto.RngStreams[index];
            Result<IRandomStream> restored = rng.Restore(streamKeys[index], snapshot.State);
            if (!restored.IsSuccess)
            {
                return Result<ReplayRuntimeComponents>.Failure(restored.Error);
            }

            streams.Add(restored.Value);
        }

        TimeDomainService time;
        try
        {
            time = new TimeDomainService(new SimulationTick(dto.CompletedTick), dto.TimeDomains);
        }
        catch (Exception exception) when (exception is ArgumentException or OverflowException)
        {
            return Result<ReplayRuntimeComponents>.Failure(new GsrError(
                ErrorCode.CorruptData,
                "Replay snapshot time domain state is invalid.",
                exception.Message));
        }

        Result<TimeDomainState> gameDomain = time.GetDomain(ReplayHarnessConstants.GameDomain);
        if (!gameDomain.IsSuccess)
        {
            return Result<ReplayRuntimeComponents>.Failure(new GsrError(
                ErrorCode.CorruptData,
                "Replay snapshot is missing the game time domain.",
                gameDomain.Error.Message));
        }

        Result<TimerService> timersResult = TimerService.RestoreSnapshot(dto.TimerSnapshot);
        if (!timersResult.IsSuccess)
        {
            return Result<ReplayRuntimeComponents>.Failure(timersResult.Error);
        }

        Result<EventSchemaRegistry> schemasResult = CreateEventSchemas();
        if (!schemasResult.IsSuccess)
        {
            return Result<ReplayRuntimeComponents>.Failure(schemasResult.Error);
        }

        Result<BoundedEventQueue> queueResult = BoundedEventQueue.Restore(
            dto.EventQueueSnapshot,
            schemasResult.Value);
        if (!queueResult.IsSuccess)
        {
            return Result<ReplayRuntimeComponents>.Failure(queueResult.Error);
        }

        return BuildPipelineComponents(
            input,
            mods,
            commands,
            domain,
            rng,
            streams,
            time,
            timersResult.Value,
            schemasResult.Value,
            queueResult.Value,
            collector,
            worldEpoch);
    }

    private static Result<TimerService> CreateInitialTimerService(ReplayInput input, ReplayDomainStore domain)
    {
        TimerService timers = new();
        Result<Unit> kindRegistration = timers.RegisterTimerKind(
            new TimerKindDescriptor(ReplayHarnessConstants.TimerKind, OwnerMissingPolicy.Remove));
        if (!kindRegistration.IsSuccess)
        {
            return Result<TimerService>.Failure(kindRegistration.Error);
        }

        ReplayProcessorConfig config = input.ProcessorConfig;
        IReadOnlyList<ReplayEntitySnapshot> entities = domain.ExportEntities();
        for (int index = 0; index < config.TimerCount; index++)
        {
            if (entities.Count == 0)
            {
                return Result<TimerService>.Failure(new GsrError(
                    ErrorCode.ValidationFailed,
                    "Timers require at least one entity target."));
            }

            ReplayEntitySnapshot target = entities[index % entities.Count];
            byte[] payload = ReplayCanonicalCodec.EncodeTimerPayload(
                target.StableId,
                checked((long)(index + 1) * 2L));
            long due = checked(config.TimerDueTick + index);
            long? period = config.TimerPeriodTicks > 0 ? config.TimerPeriodTicks : null;
            TimerRepeatPolicy repeatPolicy = config.TimerPeriodTicks > 0
                ? TimerRepeatPolicy.FixedRate
                : TimerRepeatPolicy.OneShot;
            TimerRecord record = new(
                new TimerId(new StableId(0x600, checked((ulong)(index + 1)))),
                null,
                ReplayHarnessConstants.TimerKind,
                ReplayHarnessConstants.GameDomain,
                due,
                period,
                repeatPolicy,
                TimerCatchUpPolicy.CatchUp,
                ReplayHarnessConstants.TimerPayloadSchema,
                1,
                new ReadOnlyMemory<byte>(payload),
                false,
                index);
            Result<TimerId> scheduled = timers.Schedule(record);
            if (!scheduled.IsSuccess)
            {
                return Result<TimerService>.Failure(scheduled.Error);
            }
        }

        return Result<TimerService>.Success(timers);
    }

    private static Result<EventSchemaRegistry> CreateEventSchemas()
    {
        EventSchemaRegistry registry = new(EventRequirement.Optional);
        Result<Unit> applied = registry.Register(new EventTypeDescriptor(
            ReplayHarnessConstants.AppliedEventType,
            1,
            ReplayHarnessConstants.AppliedEventPayloadSchema,
            10,
            0,
            EventRequirement.Required));
        if (!applied.IsSuccess)
        {
            return Result<EventSchemaRegistry>.Failure(applied.Error);
        }

        Result<Unit> timer = registry.Register(new EventTypeDescriptor(
            ReplayHarnessConstants.TimerEventType,
            1,
            ReplayHarnessConstants.TimerPayloadSchema,
            20,
            0,
            EventRequirement.Required));
        if (!timer.IsSuccess)
        {
            return Result<EventSchemaRegistry>.Failure(timer.Error);
        }

        return Result<EventSchemaRegistry>.Success(registry);
    }

    private static Result<ReplayRuntimeComponents> BuildPipelineComponents(
        ReplayInput input,
        IReadOnlyList<ModVersion> mods,
        IReadOnlyList<ReplayCommand> commands,
        ReplayDomainStore domain,
        RngService rng,
        IReadOnlyList<IRandomStream> streams,
        TimeDomainService time,
        TimerService timers,
        EventSchemaRegistry eventSchemas,
        BoundedEventQueue eventQueue,
        ReplayTraceCollector collector,
        ulong worldEpoch)
    {
        WorldId worldId = input.WorldId;
        ReplayProcessorConfig config = input.ProcessorConfig;
        RecordingEventQueue recordingQueue = new(eventQueue, collector);
        EventSubscriptionIndex subscriptions = new();
        Result<Unit> appliedSubscription = subscriptions.Register<ReplayAppliedEvent>(
            ReplayHarnessConstants.AppliedEventType,
            1,
            ReplayHarnessConstants.SubscriberAppliedEventId,
            new ReplayAppliedPayloadReader(),
            new ReplayAppliedEventHandler(config.EnableCausalFollowUp, collector));
        if (!appliedSubscription.IsSuccess)
        {
            return Result<ReplayRuntimeComponents>.Failure(appliedSubscription.Error);
        }

        Result<Unit> timerSubscription = subscriptions.Register<ReplayTimerFiredEvent>(
            ReplayHarnessConstants.TimerEventType,
            1,
            ReplayHarnessConstants.SubscriberTimerEventId,
            new ReplayTimerPayloadReader(),
            new ReplayTimerEventHandler(collector));
        if (!timerSubscription.IsSuccess)
        {
            return Result<ReplayRuntimeComponents>.Failure(timerSubscription.Error);
        }

        CommandHandlerRegistry handlers = new();
        Result<Unit> handlerRegistration = handlers.Register<ReplayCommand>(
            ReplayHarnessConstants.CommandSchema,
            ReplayHarnessConstants.CommandSchemaVersion,
            new ReplayCommandHandler(domain, worldId));
        if (!handlerRegistration.IsSuccess)
        {
            return Result<ReplayRuntimeComponents>.Failure(handlerRegistration.Error);
        }

        CommitCoordinator commitCoordinator = new(
            worldId,
            handlers,
            new ReplayEnvelopeProvider(worldId));
        RecordingCommitCoordinator commits = new(commitCoordinator, collector);
        EventDispatcher dispatcher = new(eventSchemas, subscriptions, recordingQueue);
        CausalEventLoop causalLoop = new(worldId, dispatcher, commits, recordingQueue, recordingQueue);

        ReplayTickReadSlot readSlot = new();
        List<ISimulationProcessor> processors = new();
        for (int index = 0; index < config.ParallelReadProcessors; index++)
        {
            processors.Add(new ReplayRngProcessor(
                index,
                config.RngDrawsPerTick,
                streams[index],
                readSlot,
                collector));
        }

        for (int index = 0; index < config.ResolveProcessors; index++)
        {
            processors.Add(new ReplayResolveProcessor(index, readSlot, collector));
        }

        Result<SchedulePlan> planResult = new ScheduleGraphBuilder().Build(
            0,
            Array.AsReadOnly(processors.ToArray()));
        if (!planResult.IsSuccess)
        {
            return Result<ReplayRuntimeComponents>.Failure(planResult.Error);
        }

        IProcessorScheduler scheduler = input.WorkerCount == 1
            ? new SchedulePlanProcessorScheduler(planResult.Value)
            : new ParallelReplayProcessorScheduler(planResult.Value, input.WorkerCount);
        IInputIngress ingress = new ReplayInputIngress(commands, collector);
        ITimerDelivery timerDelivery = new ReplayTimerDelivery(time, timers, recordingQueue, worldId);
        ITickSnapshotFactory snapshotFactory = new ReplayTickSnapshotFactory(
            worldId,
            worldEpoch,
            domain,
            readSlot);
        return Result<ReplayRuntimeComponents>.Success(new ReplayRuntimeComponents
        {
            Input = input,
            Mods = mods,
            ExternalCommands = commands,
            Config = config,
            WorldId = worldId,
            WorldEpoch = worldEpoch,
            WorldSeed = input.WorldSeed,
            Domain = domain,
            Rng = rng,
            Streams = Array.AsReadOnly(streams.ToArray()),
            Time = time,
            Timers = timers,
            EventSchemas = eventSchemas,
            Subscriptions = subscriptions,
            EventQueue = eventQueue,
            RecordingQueue = recordingQueue,
            Commits = commits,
            Collector = collector,
            ReadSlot = readSlot,
            Ingress = ingress,
            Scheduler = scheduler,
            CausalLoop = causalLoop,
            TimerDelivery = timerDelivery,
            SnapshotFactory = snapshotFactory,
            Lifecycle = new ReplayLifecycleMaintenance(),
            Invariants = new ReplayInvariantValidator(domain),
        });
    }

    private Result<ReplaySnapshotDto> CaptureSnapshotDto(long tick)
    {
        IReadOnlyList<ReplayEntitySnapshot> entities = _runtime.Domain.ExportEntities();
        List<ReplayEntitySnapshot> entityCopies = new(entities.Count);
        for (int index = 0; index < entities.Count; index++)
        {
            ReplayEntitySnapshot entity = entities[index];
            entityCopies.Add(new ReplayEntitySnapshot(
                entity.StableId,
                entity.Counter,
                entity.Energy,
                entity.Digest,
                entity.Version));
        }

        List<ReplayRngStreamSnapshot> streams = new(_runtime.Streams.Count);
        for (int index = 0; index < _runtime.Streams.Count; index++)
        {
            IRandomStream stream = _runtime.Streams[index];
            streams.Add(new ReplayRngStreamSnapshot(
                stream.Key.OwnerId,
                stream.Key.StreamName,
                stream.Key.StreamVersion,
                stream.Capture()));
        }

        Result<TimeDomainState> timeDomain = _runtime.Time.GetDomain(ReplayHarnessConstants.GameDomain);
        if (!timeDomain.IsSuccess)
        {
            return Result<ReplaySnapshotDto>.Failure(timeDomain.Error);
        }

        Result<TimerSnapshot> timerSnapshot = _runtime.Timers.ExportSnapshot();
        if (!timerSnapshot.IsSuccess)
        {
            return Result<ReplaySnapshotDto>.Failure(timerSnapshot.Error);
        }

        Result<EventQueueSnapshot> queueSnapshot = _runtime.EventQueue.ExportSnapshot(
            _runtime.EventQueue.CurrentCausalRound);
        if (!queueSnapshot.IsSuccess)
        {
            return Result<ReplaySnapshotDto>.Failure(queueSnapshot.Error);
        }

        string prefixHash = ReplayInputRules.ComputeExternalPrefixHash(
            _runtime.ExternalCommands,
            tick);
        return Result<ReplaySnapshotDto>.Success(new ReplaySnapshotDto(
            ReplayCanonicalCodec.SnapshotDtoFormatVersion,
            _runtime.WorldId,
            _runtime.WorldSeed,
            tick,
            _runtime.Input.RuntimeVersion,
            _runtime.Input.ContentSetHash,
            _runtime.Input.DeterminismProfile,
            _runtime.Mods,
            _runtime.Config,
            prefixHash,
            _runtime.Domain.GlobalCounter,
            Array.AsReadOnly(entityCopies.ToArray()),
            Array.AsReadOnly(streams.ToArray()),
            Array.AsReadOnly(new[] { timeDomain.Value }),
            timerSnapshot.Value,
            queueSnapshot.Value));
    }

    private Result<StateDescriptor> BuildStateDescriptor(long tick)
    {
        List<CanonicalStateField> fields = new();
        fields.Add(new CanonicalStateField(
            ReplayHarnessConstants.EnvironmentStateSchema,
            1,
            ReplayHarnessConstants.EnvironmentFieldStableId,
            EncodeEnvironmentField()));

        ReplayBinaryWriter worldWriter = new();
        worldWriter.WriteWorldId(_runtime.WorldId);
        worldWriter.WriteInt64(tick);
        worldWriter.WriteUInt64(_runtime.WorldSeed);
        fields.Add(new CanonicalStateField(
            ReplayHarnessConstants.WorldStateSchema,
            1,
            ReplayHarnessConstants.WorldFieldStableId,
            new ReadOnlyMemory<byte>(worldWriter.ToArray())));

        ReplayBinaryWriter globalWriter = new();
        globalWriter.WriteInt64(_runtime.Domain.GlobalCounter);
        fields.Add(new CanonicalStateField(
            ReplayHarnessConstants.GlobalStateSchema,
            1,
            ReplayHarnessConstants.GlobalFieldStableId,
            new ReadOnlyMemory<byte>(globalWriter.ToArray())));

        IReadOnlyList<ReplayEntitySnapshot> entities = _runtime.Domain.ExportEntities();
        for (int index = 0; index < entities.Count; index++)
        {
            ReplayEntitySnapshot entity = entities[index];
            ReplayBinaryWriter writer = new();
            writer.WriteStableId(entity.StableId);
            writer.WriteInt64(entity.Counter);
            writer.WriteInt64(entity.Energy);
            writer.WriteInt64(entity.Digest);
            writer.WriteInt64(entity.Version);
            ObjectRef reference = _runtime.Domain.CreateRef(entity.StableId);
            fields.Add(new CanonicalStateField(
                ReplayHarnessConstants.EntityStateSchema,
                1,
                entity.StableId,
                reference,
                new ReadOnlyMemory<byte>(writer.ToArray())));
        }

        Result<TimeDomainState> timeDomain = _runtime.Time.GetDomain(ReplayHarnessConstants.GameDomain);
        if (!timeDomain.IsSuccess)
        {
            return Result<StateDescriptor>.Failure(timeDomain.Error);
        }

        ReplayBinaryWriter timeWriter = new();
        timeWriter.WriteInt64(_runtime.Time.CurrentTick.Value);
        ReplayCanonicalCodec.WriteTimeDomainState(timeWriter, timeDomain.Value);
        fields.Add(new CanonicalStateField(
            ReplayHarnessConstants.TimeStateSchema,
            1,
            ReplayHarnessConstants.TimeFieldStableId,
            new ReadOnlyMemory<byte>(timeWriter.ToArray())));

        for (int index = 0; index < _runtime.Streams.Count; index++)
        {
            IRandomStream stream = _runtime.Streams[index];
            ReplayBinaryWriter rngWriter = new();
            rngWriter.WriteWorldId(stream.Key.WorldId);
            rngWriter.WriteStableId(stream.Key.OwnerId);
            rngWriter.WriteString(stream.Key.StreamName);
            rngWriter.WriteInt32(stream.Key.StreamVersion);
            ReplayCanonicalCodec.WriteRngState(rngWriter, stream.Capture());
            fields.Add(new CanonicalStateField(
                ReplayHarnessConstants.RngStreamSchema,
                1,
                stream.Key.OwnerId,
                new ReadOnlyMemory<byte>(rngWriter.ToArray())));
        }

        Result<TimerSnapshot> timerSnapshot = _runtime.Timers.ExportSnapshot();
        if (!timerSnapshot.IsSuccess)
        {
            return Result<StateDescriptor>.Failure(timerSnapshot.Error);
        }

        ReplayBinaryWriter timerWriter = new();
        ReplayCanonicalCodec.WriteTimerSnapshot(timerWriter, timerSnapshot.Value);
        fields.Add(new CanonicalStateField(
            ReplayHarnessConstants.TimerStateSchema,
            1,
            ReplayHarnessConstants.TimerFieldStableId,
            new ReadOnlyMemory<byte>(timerWriter.ToArray())));

        Result<EventQueueSnapshot> queueSnapshot = _runtime.EventQueue.ExportSnapshot(
            _runtime.EventQueue.CurrentCausalRound);
        if (!queueSnapshot.IsSuccess)
        {
            return Result<StateDescriptor>.Failure(queueSnapshot.Error);
        }

        ReplayBinaryWriter queueWriter = new();
        ReplayCanonicalCodec.WriteEventQueueSnapshot(queueWriter, queueSnapshot.Value);
        fields.Add(new CanonicalStateField(
            ReplayHarnessConstants.EventQueueStateSchema,
            1,
            ReplayHarnessConstants.EventQueueFieldStableId,
            new ReadOnlyMemory<byte>(queueWriter.ToArray())));

        IReadOnlyList<ReplayCommandOrderEntry> commandOrders = _runtime.Collector.GetCommandOrder(tick);
        ReplayBinaryWriter commandWriter = new();
        commandWriter.WriteInt32(commandOrders.Count);
        for (int index = 0; index < commandOrders.Count; index++)
        {
            ReplayCommandOrderEntry entry = commandOrders[index];
            commandWriter.WriteInt64(entry.OrderKey.TargetTick);
            commandWriter.WriteInt32(entry.OrderKey.CommitPhaseOrdinal);
            commandWriter.WriteString(entry.OrderKey.ProcessorId);
            commandWriter.WriteInt32(entry.OrderKey.PartitionId);
            commandWriter.WriteInt64(entry.OrderKey.LocalSequence);
            commandWriter.WriteStableId(entry.OrderKey.CommandId.Value);
            commandWriter.WriteBool(entry.CausalRound.HasValue);
            if (entry.CausalRound.HasValue)
            {
                commandWriter.WriteInt32(entry.CausalRound.Value);
            }

            commandWriter.WriteBool(entry.Accepted);
            commandWriter.WriteInt32((int)entry.ErrorCode);
        }

        fields.Add(new CanonicalStateField(
            ReplayHarnessConstants.CommandOrderSchema,
            1,
            ReplayHarnessConstants.CommandOrderStableId,
            new ReadOnlyMemory<byte>(commandWriter.ToArray())));

        IReadOnlyList<ReplayEventOrderEntry> eventOrders = _runtime.Collector.GetEventOrder(tick);
        ReplayBinaryWriter eventWriter = new();
        eventWriter.WriteInt32(eventOrders.Count);
        for (int index = 0; index < eventOrders.Count; index++)
        {
            ReplayEventOrderEntry entry = eventOrders[index];
            eventWriter.WriteStableId(entry.EventId.Value);
            eventWriter.WriteString(entry.Type.Value);
            eventWriter.WriteInt64(entry.SimulationTick);
            eventWriter.WriteInt32(entry.CausalRound);
            eventWriter.WriteUInt64(entry.Sequence);
            eventWriter.WriteString(entry.Schema.Value);
            eventWriter.WriteInt32(entry.SchemaVersion);
            eventWriter.WriteInt32(entry.CausalDepth);
        }

        fields.Add(new CanonicalStateField(
            ReplayHarnessConstants.EventOrderSchema,
            1,
            ReplayHarnessConstants.EventOrderStableId,
            new ReadOnlyMemory<byte>(eventWriter.ToArray())));

        return Result<StateDescriptor>.Success(new StateDescriptor(
            _runtime.WorldId,
            tick,
            fields));
    }

    private byte[] EncodeEnvironmentField()
    {
        ReplayBinaryWriter writer = new();
        writer.WriteString(_runtime.Input.RuntimeVersion);
        writer.WriteString(_runtime.Input.ContentSetHash);
        writer.WriteString(_runtime.Input.DeterminismProfile);
        writer.WriteInt32(_runtime.Mods.Count);
        for (int index = 0; index < _runtime.Mods.Count; index++)
        {
            ModVersion mod = _runtime.Mods[index];
            writer.WriteString(mod.ModId);
            writer.WriteString(mod.Version);
            writer.WriteString(mod.ContentHash);
        }

        ReplayCanonicalCodec.WriteProcessorConfig(writer, _runtime.Config);
        writer.WriteUInt64(_runtime.WorldSeed);
        return writer.ToArray();
    }

    private IReadOnlyList<ReplayRngTrace> CaptureRngTraces()
    {
        List<ReplayRngTrace> traces = new(_runtime.Streams.Count);
        for (int index = 0; index < _runtime.Streams.Count; index++)
        {
            IRandomStream stream = _runtime.Streams[index];
            traces.Add(new ReplayRngTrace(stream.Key, stream.Capture()));
        }

        traces.Sort(static (left, right) =>
        {
            int comparison = left.StreamKey.OwnerId.CompareTo(right.StreamKey.OwnerId);
            if (comparison != 0)
            {
                return comparison;
            }

            comparison = string.CompareOrdinal(left.StreamKey.StreamName, right.StreamKey.StreamName);
            return comparison != 0
                ? comparison
                : left.StreamKey.StreamVersion.CompareTo(right.StreamKey.StreamVersion);
        });
        return Array.AsReadOnly(traces.ToArray());
    }

    private static List<ReplayOrderDifference> CompareOrderTraces(
        ReplayRunResult expected,
        ReplayRunResult actual)
    {
        List<ReplayOrderDifference> differences = new();
        int expectedIndex = 0;
        int actualIndex = 0;
        while (expectedIndex < expected.Ticks.Count || actualIndex < actual.Ticks.Count)
        {
            if (expectedIndex >= expected.Ticks.Count)
            {
                ReplayTickTrace extra = actual.Ticks[actualIndex];
                differences.Add(new ReplayOrderDifference(
                    extra.Tick,
                    "tick",
                    -1,
                    actualIndex,
                    "Actual run contains an extra tick trace."));
                actualIndex++;
                continue;
            }

            if (actualIndex >= actual.Ticks.Count)
            {
                ReplayTickTrace missing = expected.Ticks[expectedIndex];
                differences.Add(new ReplayOrderDifference(
                    missing.Tick,
                    "tick",
                    expectedIndex,
                    -1,
                    "Actual run is missing an expected tick trace."));
                expectedIndex++;
                continue;
            }

            ReplayTickTrace expectedTick = expected.Ticks[expectedIndex];
            ReplayTickTrace actualTick = actual.Ticks[actualIndex];
            if (expectedTick.Tick < actualTick.Tick)
            {
                differences.Add(new ReplayOrderDifference(
                    expectedTick.Tick,
                    "tick",
                    expectedIndex,
                    -1,
                    "Actual run is missing an expected tick trace."));
                expectedIndex++;
                continue;
            }

            if (actualTick.Tick < expectedTick.Tick)
            {
                differences.Add(new ReplayOrderDifference(
                    actualTick.Tick,
                    "tick",
                    -1,
                    actualIndex,
                    "Actual run contains an extra tick trace."));
                actualIndex++;
                continue;
            }

            CompareCommandOrders(expectedTick, actualTick, differences);
            CompareEventOrders(expectedTick, actualTick, differences);
            expectedIndex++;
            actualIndex++;
        }

        return differences;
    }

    private static void CompareCommandOrders(
        ReplayTickTrace expected,
        ReplayTickTrace actual,
        List<ReplayOrderDifference> differences)
    {
        int count = Math.Max(expected.CommandOrder.Count, actual.CommandOrder.Count);
        for (int index = 0; index < count; index++)
        {
            if (index >= expected.CommandOrder.Count)
            {
                differences.Add(new ReplayOrderDifference(
                    actual.Tick,
                    "command",
                    -1,
                    index,
                    "Unexpected actual command order entry " + FormatCommandOrder(actual.CommandOrder[index]) + "."));
                continue;
            }

            if (index >= actual.CommandOrder.Count)
            {
                differences.Add(new ReplayOrderDifference(
                    expected.Tick,
                    "command",
                    index,
                    -1,
                    "Missing actual command order entry " + FormatCommandOrder(expected.CommandOrder[index]) + "."));
                continue;
            }

            ReplayCommandOrderEntry expectedEntry = expected.CommandOrder[index];
            ReplayCommandOrderEntry actualEntry = actual.CommandOrder[index];
            if (!expectedEntry.Equals(actualEntry))
            {
                differences.Add(new ReplayOrderDifference(
                    expected.Tick,
                    "command",
                    index,
                    index,
                    "Expected " + FormatCommandOrder(expectedEntry) + "; Actual " + FormatCommandOrder(actualEntry) + "."));
            }
        }
    }

    private static void CompareEventOrders(
        ReplayTickTrace expected,
        ReplayTickTrace actual,
        List<ReplayOrderDifference> differences)
    {
        int count = Math.Max(expected.EventOrder.Count, actual.EventOrder.Count);
        for (int index = 0; index < count; index++)
        {
            if (index >= expected.EventOrder.Count)
            {
                differences.Add(new ReplayOrderDifference(
                    actual.Tick,
                    "event",
                    -1,
                    index,
                    "Unexpected actual event order entry " + FormatEventOrder(actual.EventOrder[index]) + "."));
                continue;
            }

            if (index >= actual.EventOrder.Count)
            {
                differences.Add(new ReplayOrderDifference(
                    expected.Tick,
                    "event",
                    index,
                    -1,
                    "Missing actual event order entry " + FormatEventOrder(expected.EventOrder[index]) + "."));
                continue;
            }

            ReplayEventOrderEntry expectedEntry = expected.EventOrder[index];
            ReplayEventOrderEntry actualEntry = actual.EventOrder[index];
            if (!expectedEntry.Equals(actualEntry))
            {
                differences.Add(new ReplayOrderDifference(
                    expected.Tick,
                    "event",
                    index,
                    index,
                    "Expected " + FormatEventOrder(expectedEntry) + "; Actual " + FormatEventOrder(actualEntry) + "."));
            }
        }
    }

    private static string FormatCommandOrder(ReplayCommandOrderEntry entry)
    {
        return string.Create(
            CultureInfo.InvariantCulture,
            $"key=({entry.OrderKey.TargetTick},{entry.OrderKey.CommitPhaseOrdinal},{entry.OrderKey.ProcessorId},{entry.OrderKey.PartitionId},{entry.OrderKey.LocalSequence},{ReplayHarnessConstants.FormatStableId(entry.OrderKey.CommandId.Value)}) round={entry.CausalRound?.ToString(CultureInfo.InvariantCulture) ?? "primary"} accepted={entry.Accepted} code={entry.ErrorCode}.");
    }

    private static string FormatEventOrder(ReplayEventOrderEntry entry)
    {
        return string.Create(
            CultureInfo.InvariantCulture,
            $"event={ReplayHarnessConstants.FormatStableId(entry.EventId.Value)} type={entry.Type.Value} round={entry.CausalRound} sequence={entry.Sequence} schema={entry.Schema.Value}@v{entry.SchemaVersion} depth={entry.CausalDepth}.");
    }

    private static StateHash? FindTrajectoryHash(ReplayRunResult result, long tick)
    {
        for (int index = 0; index < result.Trajectory.Ticks.Count; index++)
        {
            TickStateRecord record = result.Trajectory.Ticks[index];
            if (record.Tick == tick)
            {
                return record.Hash;
            }
        }

        return null;
    }

    private static string BuildRunDiffSummary(
        bool equivalent,
        TrajectoryDiff trajectoryDiff,
        IReadOnlyList<ReplayOrderDifference> orderDifferences,
        long? earliest)
    {
        if (equivalent)
        {
            return "Runs are equivalent for every tick state hash, RNG state, command order, and event order.";
        }

        StringBuilder builder = new();
        builder.Append(trajectoryDiff.Summary);
        builder.Append(" OrderDifferences=");
        builder.Append(orderDifferences.Count.ToString(CultureInfo.InvariantCulture));
        builder.Append(" EarliestTick=");
        builder.Append(earliest.HasValue ? earliest.Value.ToString(CultureInfo.InvariantCulture) : "<none>");
        int limit = Math.Min(orderDifferences.Count, 4);
        for (int index = 0; index < limit; index++)
        {
            ReplayOrderDifference difference = orderDifferences[index];
            builder.Append(" [tick=");
            builder.Append(difference.Tick.ToString(CultureInfo.InvariantCulture));
            builder.Append(" kind=");
            builder.Append(difference.SequenceKind);
            builder.Append(" expectedIndex=");
            builder.Append(difference.ExpectedIndex.ToString(CultureInfo.InvariantCulture));
            builder.Append(" actualIndex=");
            builder.Append(difference.ActualIndex.ToString(CultureInfo.InvariantCulture));
            builder.Append(": ");
            builder.Append(difference.Description);
            builder.Append(']');
        }

        return builder.ToString();
    }

    private static GsrError FormatRestoreError(WorldRestoreReport report)
    {
        if (report.Failure is not RestoreFailure failure)
        {
            return new GsrError(
                ErrorCode.InternalError,
                "Replay snapshot restore failed without a structured failure diagnostic.");
        }

        string detail = (failure.Error.Detail is null ? string.Empty : failure.Error.Detail + " ") +
            string.Create(
                CultureInfo.InvariantCulture,
                $"Phase={failure.Phase}; ParticipantId={failure.ParticipantId ?? "<none>"}; " +
                $"ChunkId={failure.ChunkId?.Value ?? "<none>"}; Schema={failure.Schema?.Value ?? "<none>"}.");
        return new GsrError(failure.Error.Code, failure.Error.Message, detail);
    }
}
