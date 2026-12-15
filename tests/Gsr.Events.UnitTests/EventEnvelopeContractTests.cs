using Gsr.Abstractions.Commands;
using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Messages;
using Gsr.Abstractions.Serialization;
using Gsr.Events.Contracts;
using Xunit;

namespace Gsr.Events.UnitTests;

public sealed class EventEnvelopeContractTests
{
    [Fact]
    public void EventEnvelope_Construction_PreservesAllFields()
    {
        EventId id = new(new StableId(1, 2));
        EventTypeId type = new("gsr.test.event");
        WorldId world = new(3, 4);
        TimeDomainId timeDomain = new("gsr.time.game");
        ObjectRef source = EventTestData.Source(5);
        CausalityId causality = new(new StableId(6, 7));
        EventId parent = new(new StableId(8, 9));
        SchemaId schema = new("gsr.test.schema");
        byte[] payload = new byte[] { 1, 2, 3 };

        EventEnvelope envelope = new(
            id,
            type,
            world,
            10,
            timeDomain,
            11,
            source,
            causality,
            parent,
            2,
            12,
            schema,
            3,
            payload);

        Assert.Equal(id, envelope.Id);
        Assert.Equal(type, envelope.Type);
        Assert.Equal(world, envelope.World);
        Assert.Equal(10, envelope.SimulationTick);
        Assert.Equal(timeDomain, envelope.TimeDomain);
        Assert.Equal(11, envelope.DomainTimestamp);
        Assert.Equal(source, envelope.Source);
        Assert.Equal(causality, envelope.Causality);
        Assert.Equal(parent, envelope.ParentEvent);
        Assert.Equal((ushort)2, envelope.CausalDepth);
        Assert.Equal((uint)12, envelope.Sequence);
        Assert.Equal(schema, envelope.Schema);
        Assert.Equal(3, envelope.SchemaVersion);
        Assert.Equal(payload, envelope.Payload.ToArray());
    }

    [Fact]
    public void EventEnvelope_Construction_NullSource_PreservesNull()
    {
        EventEnvelope envelope = EventTestData.Envelope(1, source: null);

        Assert.Null(envelope.Source);
    }

    [Fact]
    public void EventHandlingContext_Construction_PreservesAllFields()
    {
        WorldId world = new(1, 2);
        EventId eventId = new(new StableId(3, 4));
        TimeDomainId timeDomain = new("gsr.time.game");
        CausalityId causality = new(new StableId(5, 6));
        EventId parent = new(new StableId(7, 8));

        EventHandlingContext context = new(
            world,
            9,
            eventId,
            timeDomain,
            causality,
            parent,
            10,
            11,
            12);

        Assert.Equal(world, context.WorldId);
        Assert.Equal(9, context.Tick);
        Assert.Equal(eventId, context.EventId);
        Assert.Equal(timeDomain, context.TimeDomain);
        Assert.Equal(causality, context.Causality);
        Assert.Equal(parent, context.ParentEvent);
        Assert.Equal((ushort)10, context.CausalDepth);
        Assert.Equal((ushort)11, context.CausalRound);
        Assert.Equal(12, context.RemainingCommandBudget);
    }

    [Fact]
    public void TestEvent_ImplementsGameEventExposesStableTypeId()
    {
        TestEvent gameEvent = new(new EventTypeId("gsr.test.typed"), "payload");

        Assert.Equal("gsr.test.typed", gameEvent.TypeId.Value);
    }

    [Fact]
    public void TestCommand_ImplementsCommandContract()
    {
        TestCommand command = EventTestData.Command(5, "tag");

        Assert.Equal(new CommandId(new StableId(30, 5)), command.Id);
        Assert.Equal("gsr.test.command", command.Schema.Value);
        Assert.Equal(1, command.SchemaVersion);
    }
}
