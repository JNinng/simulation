using Gsr.Abstractions.Commands;
using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Messages;
using Gsr.Abstractions.Results;
using Gsr.Abstractions.Serialization;
using Gsr.Events.Contracts;
using Gsr.Runtime.Commands;
using Xunit;

namespace Gsr.Runtime.UnitTests.Commands;

public sealed class CommandContractTests
{
    [Fact]
    public void CommandEnvelope_Construction_PreservesAllFields()
    {
        CommandId commandId = new(new StableId(1, 2));
        WorldId world = new(3, 4);
        IdempotencyKey idempotencyKey = new("idem-1");
        CausalityId causality = new(new StableId(5, 6));
        SchemaId schema = new("gsr.test.command");
        byte[] payload = new byte[] { 1, 2, 3 };

        CommandEnvelope envelope = new(
            commandId,
            world,
            7,
            "issuer.test",
            idempotencyKey,
            8,
            causality,
            schema,
            9,
            payload);

        Assert.Equal(commandId, envelope.CommandId);
        Assert.Equal(world, envelope.WorldId);
        Assert.Equal(7, envelope.TargetTick);
        Assert.Equal("issuer.test", envelope.IssuerId);
        Assert.Equal(idempotencyKey, envelope.IdempotencyKey);
        Assert.Equal(8, envelope.ExpectedVersion);
        Assert.Equal(causality, envelope.Causality);
        Assert.Equal(schema, envelope.Schema);
        Assert.Equal(9, envelope.SchemaVersion);
        Assert.Equal(payload, envelope.Payload.ToArray());
    }

    [Fact]
    public void CommandContext_Construction_PreservesAllFields()
    {
        WorldId world = new(1, 2);
        CausalityId causality = new(new StableId(3, 4));

        CommandContext context = new(world, 5, "issuer.test", causality, true);

        Assert.Equal(world, context.WorldId);
        Assert.Equal(5, context.Tick);
        Assert.Equal("issuer.test", context.IssuerId);
        Assert.Equal(causality, context.Causality);
        Assert.True(context.IsCommitAuthorized);
    }

    [Fact]
    public void CommandResult_Construction_PreservesAllFields()
    {
        CommandId commandId = new(new StableId(1, 2));
        EventEnvelope eventEnvelope = CreateEvent(10);
        EventEnvelope[] events = new[] { eventEnvelope };

        CommandResult result = new(
            commandId,
            true,
            ErrorCode.None,
            null,
            4,
            events);

        Assert.Equal(commandId, result.CommandId);
        Assert.True(result.Accepted);
        Assert.Equal(ErrorCode.None, result.ErrorCode);
        Assert.Null(result.Reason);
        Assert.Equal(4, result.NewVersion);
        Assert.Same(events, result.Events);
    }

    [Fact]
    public void CommitBatchResult_Construction_PreservesAllFields()
    {
        CommandId commandId = new(new StableId(1, 2));
        CommandResult commandResult = new(
            commandId,
            true,
            ErrorCode.None,
            null,
            1,
            Array.Empty<EventEnvelope>());
        CommandResult[] results = new[] { commandResult };
        EventId[] published = new[] { new EventId(new StableId(5, 6)) };

        CommitBatchResult batch = new(5, 1, 0, results, published);

        Assert.Equal(5, batch.Tick);
        Assert.Equal(1, batch.AcceptedCount);
        Assert.Equal(0, batch.RejectedCount);
        Assert.Same(results, batch.Results);
        Assert.Same(published, batch.PublishedEvents);
    }

    [Fact]
    public void EventEnvelope_Construction_PreservesAllFields()
    {
        EventId eventId = new(new StableId(1, 2));
        EventTypeId type = new("gsr.test.event");
        WorldId world = new(3, 4);
        TimeDomainId domain = new("gsr.time.game");
        ObjectRef source = ObjectRef.Create(
            world,
            ObjectKindId.Create("gsr.entity").Value,
            new StableId(5, 6)).Value;
        CausalityId causality = new(new StableId(7, 8));
        EventId parent = new(new StableId(9, 10));
        SchemaId schema = new("gsr.test.event-schema");
        byte[] payload = new byte[] { 4, 5, 6 };

        EventEnvelope envelope = new(
            eventId,
            type,
            world,
            11,
            domain,
            12,
            source,
            causality,
            parent,
            2,
            13,
            schema,
            14,
            payload);

        Assert.Equal(eventId, envelope.Id);
        Assert.Equal(type, envelope.Type);
        Assert.Equal(world, envelope.World);
        Assert.Equal(11, envelope.SimulationTick);
        Assert.Equal(domain, envelope.TimeDomain);
        Assert.Equal(12, envelope.DomainTimestamp);
        Assert.Equal(source, envelope.Source);
        Assert.Equal(causality, envelope.Causality);
        Assert.Equal(parent, envelope.ParentEvent);
        Assert.Equal((ushort)2, envelope.CausalDepth);
        Assert.Equal((uint)13, envelope.Sequence);
        Assert.Equal(schema, envelope.Schema);
        Assert.Equal(14, envelope.SchemaVersion);
        Assert.Equal(payload, envelope.Payload.ToArray());
    }

    [Fact]
    public void EventEnvelope_WorldSystemSourceNull_PreservesNullSource()
    {
        EventEnvelope envelope = CreateEvent(1);

        Assert.Null(envelope.Source);
    }

    private static EventEnvelope CreateEvent(ulong low)
    {
        return new EventEnvelope(
            new EventId(new StableId(2, low)),
            new EventTypeId("gsr.test.event"),
            new WorldId(3, 4),
            5,
            new TimeDomainId("gsr.time.game"),
            6,
            null,
            new CausalityId(new StableId(7, 8)),
            null,
            0,
            1,
            new SchemaId("gsr.test.event-schema"),
            1,
            Array.Empty<byte>());
    }
}
