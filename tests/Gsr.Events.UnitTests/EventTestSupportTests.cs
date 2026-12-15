using System.Text;
using Gsr.Abstractions.Commands;
using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Messages;
using Gsr.Abstractions.Results;
using Gsr.Abstractions.Serialization;
using Gsr.Events.Contracts;
using Gsr.Events.Runtime;
using Xunit;

namespace Gsr.Events.UnitTests;

internal static class EventTestData
{
    public const long DefaultTick = 10;
    public const int DefaultSchemaVersion = 1;

    public static readonly WorldId World = new(1, 2);
    public static readonly TimeDomainId TimeDomain = new("gsr.time.game");
    public static readonly CausalityId Causality = new(new StableId(5, 6));
    public static readonly StableId SystemSource = new(100, 1);
    public static readonly SchemaId DefaultSchema = new("gsr.test.event.schema");
    public static readonly EventTypeId DefaultType = new("gsr.test.event.happened");
    public static readonly ObjectKindId EntityKind = ObjectKindId.Create("gsr.test.entity").Value;

    public static StableId Id(ulong low) => new(7, low);

    public static EventId EventId(ulong low) => new(Id(low));

    public static ObjectRef Source(ulong low)
    {
        return ObjectRef.Create(World, EntityKind, new StableId(20, low)).Value;
    }

    public static EventTypeId Type(string value) => new(value);

    public static EventEnvelope Envelope(
        ulong idLow,
        EventTypeId? type = null,
        int schemaVersion = DefaultSchemaVersion,
        long simulationTick = DefaultTick,
        ushort causalDepth = 0,
        ObjectRef? source = null,
        uint sequence = 0,
        string? schema = null,
        byte[]? payload = null,
        EventId? parentEvent = null,
        long domainTimestamp = 0,
        WorldId? world = null,
        TimeDomainId? timeDomain = null,
        CausalityId? causality = null)
    {
        return new EventEnvelope(
            EventId(idLow),
            type ?? DefaultType,
            world ?? World,
            simulationTick,
            timeDomain ?? TimeDomain,
            domainTimestamp,
            source,
            causality ?? Causality,
            parentEvent,
            causalDepth,
            sequence,
            new SchemaId(schema ?? DefaultSchema.Value),
            schemaVersion,
            payload ?? Array.Empty<byte>());
    }

    public static EventTypeDescriptor Descriptor(
        EventTypeId? type = null,
        int schemaVersion = DefaultSchemaVersion,
        string? payloadSchema = null,
        int eventClassOrder = 0,
        int priority = 0,
        EventRequirement requirement = EventRequirement.Optional)
    {
        return new EventTypeDescriptor(
            type ?? DefaultType,
            schemaVersion,
            new SchemaId(payloadSchema ?? DefaultSchema.Value),
            eventClassOrder,
            priority,
            requirement);
    }

    public static void Register(EventSchemaRegistry registry, EventTypeDescriptor descriptor)
    {
        Result<Unit> result = registry.Register(descriptor);
        Assert.True(result.IsSuccess, result.Error.Message);
    }

    public static void Subscribe<TEvent>(
        EventSubscriptionIndex index,
        EventTypeId type,
        StableId subscriberId,
        IEventPayloadReader<TEvent> reader,
        IEventHandler<TEvent> handler,
        int schemaVersion = DefaultSchemaVersion) where TEvent : IGameEvent
    {
        Result<Unit> result = index.Register(type, schemaVersion, subscriberId, reader, handler);
        Assert.True(result.IsSuccess, result.Error.Message);
    }

    public static TestPayloadReader<TestEvent> Reader(
        EventTypeId type,
        string? name = null)
    {
        return new TestPayloadReader<TestEvent>(payload =>
        {
            string decoded = name ?? Encoding.UTF8.GetString(payload.Span);
            return Result<TestEvent>.Success(new TestEvent(type, decoded));
        });
    }

    public static TestEventHandler<TestEvent> Handler(
        Func<TestEvent, EventHandlingContext, ICommandProposalSink, Result<Unit>>? handle = null)
    {
        return new TestEventHandler<TestEvent>(
            handle ?? ((_, _, _) => Result<Unit>.Success(Unit.Value)));
    }

    public static TestCommand Command(ulong idLow = 1, string tag = "command")
    {
        return new TestCommand(
            new CommandId(new StableId(30, idLow)),
            new SchemaId("gsr.test.command"),
            1,
            tag);
    }

    public static IEventCapacityReservation Reserve(
        IEventPublicationPort port,
        int eventCount,
        ushort causalRound = 0)
    {
        Result<IEventCapacityReservation> result = port.ReserveCapacity(eventCount, causalRound);
        Assert.True(result.IsSuccess, result.Error.Message);
        Assert.Equal(eventCount, result.Value.ReservedSequences.Count);
        return result.Value;
    }

    public static void Publish(
        IEventPublicationPort port,
        ushort causalRound,
        params EventEnvelope[] events)
    {
        using IEventCapacityReservation lease = Reserve(port, events.Length, causalRound);
        Result<Unit> result = lease.Publish(events);
        Assert.True(result.IsSuccess, result.Error.Message);
    }

    public static ulong[] EventIdLows(IReadOnlyList<EventEnvelope> events)
    {
        ulong[] lows = new ulong[events.Count];
        for (int index = 0; index < events.Count; index++)
        {
            lows[index] = events[index].Id.Value.Low;
        }

        return lows;
    }
}

internal sealed record TestEvent(EventTypeId TypeId, string Name) : IGameEvent;

internal sealed record TestCommand(
    CommandId Id,
    SchemaId Schema,
    int SchemaVersion,
    string Tag) : ICommand;

internal sealed class TestPayloadReader<TEvent> : IEventPayloadReader<TEvent> where TEvent : IGameEvent
{
    private readonly Func<ReadOnlyMemory<byte>, Result<TEvent>> _read;

    public TestPayloadReader(Func<ReadOnlyMemory<byte>, Result<TEvent>> read)
    {
        _read = read;
    }

    public int ReadCount { get; private set; }

    public Result<TEvent> Read(ReadOnlyMemory<byte> payload)
    {
        ReadCount++;
        return _read(payload);
    }
}

internal sealed class TestEventHandler<TEvent> : IEventHandler<TEvent> where TEvent : IGameEvent
{
    private readonly Func<TEvent, EventHandlingContext, ICommandProposalSink, Result<Unit>> _handle;

    public TestEventHandler(Func<TEvent, EventHandlingContext, ICommandProposalSink, Result<Unit>> handle)
    {
        _handle = handle;
    }

    public int CallCount { get; private set; }

    public List<TEvent> ObservedEvents { get; } = new();

    public List<EventHandlingContext> ObservedContexts { get; } = new();

    public Result<Unit> Handle(in TEvent gameEvent, in EventHandlingContext context, ICommandProposalSink output)
    {
        CallCount++;
        TEvent eventCopy = gameEvent;
        EventHandlingContext contextCopy = context;
        ObservedEvents.Add(eventCopy);
        ObservedContexts.Add(contextCopy);
        return _handle(eventCopy, contextCopy, output);
    }
}
