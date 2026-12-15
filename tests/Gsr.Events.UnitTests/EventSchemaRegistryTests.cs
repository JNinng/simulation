using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Messages;
using Gsr.Abstractions.Results;
using Gsr.Abstractions.Serialization;
using Gsr.Events.Contracts;
using Gsr.Events.Runtime;
using Xunit;

namespace Gsr.Events.UnitTests;

public sealed class EventSchemaRegistryTests
{
    [Fact]
    public void EventSchemaRegistry_Register_ValidDescriptor_ResolvesAllMetadata()
    {
        EventSchemaRegistry registry = new();
        EventTypeDescriptor descriptor = new(
            EventTestData.DefaultType,
            2,
            new SchemaId("gsr.test.payload"),
            5,
            10,
            EventRequirement.Critical);

        Result<Unit> registration = registry.Register(descriptor);
        Result<EventTypeDescriptor> resolved = registry.Resolve(EventTestData.DefaultType, 2);

        Assert.True(registration.IsSuccess);
        Assert.True(resolved.IsSuccess);
        Assert.Equal(descriptor, resolved.Value);
        Assert.Equal((ushort)EventRequirement.Critical, (ushort)resolved.Value.Requirement);
        Assert.Equal(5, resolved.Value.EventClassOrder);
        Assert.Equal(10, resolved.Value.Priority);
    }

    [Fact]
    public void EventSchemaRegistry_Register_DuplicateTypeAndVersion_ReturnsDuplicateIdentity()
    {
        EventSchemaRegistry registry = new();
        EventTypeDescriptor descriptor = EventTestData.Descriptor();
        Assert.True(registry.Register(descriptor).IsSuccess);

        Result<Unit> duplicate = registry.Register(descriptor);

        Assert.False(duplicate.IsSuccess);
        Assert.Equal(ErrorCode.DuplicateIdentity, duplicate.Error.Code);
    }

    [Fact]
    public void EventSchemaRegistry_Register_SameTypeDifferentVersion_BothResolveSeparately()
    {
        EventSchemaRegistry registry = new();
        EventTypeDescriptor versionOne = EventTestData.Descriptor(schemaVersion: 1, priority: 1);
        EventTypeDescriptor versionTwo = EventTestData.Descriptor(schemaVersion: 2, priority: 2);

        Assert.True(registry.Register(versionOne).IsSuccess);
        Assert.True(registry.Register(versionTwo).IsSuccess);

        Assert.Equal(versionOne, registry.Resolve(EventTestData.DefaultType, 1).Value);
        Assert.Equal(versionTwo, registry.Resolve(EventTestData.DefaultType, 2).Value);
        Assert.Equal(2, registry.Enumerate().Count);
    }

    [Fact]
    public void EventSchemaRegistry_Register_NullDescriptor_ReturnsInvalidArgument()
    {
        EventSchemaRegistry registry = new();

        Result<Unit> result = registry.Register(null!);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.InvalidArgument, result.Error.Code);
    }

    [Theory]
    [InlineData("empty-type")]
    [InlineData("zero-version")]
    [InlineData("negative-version")]
    [InlineData("empty-schema")]
    [InlineData("negative-class-order")]
    [InlineData("invalid-requirement")]
    public void EventSchemaRegistry_Register_InvalidMetadata_ReturnsValidationFailed(string scenario)
    {
        EventSchemaRegistry registry = new();
        EventTypeDescriptor descriptor = scenario switch
        {
            "empty-type" => new EventTypeDescriptor(
                new EventTypeId(" "),
                1,
                new SchemaId("gsr.test.schema"),
                0,
                0,
                EventRequirement.Optional),
            "zero-version" => EventTestData.Descriptor(schemaVersion: 0),
            "negative-version" => EventTestData.Descriptor(schemaVersion: -1),
            "empty-schema" => new EventTypeDescriptor(
                EventTestData.DefaultType,
                1,
                new SchemaId(string.Empty),
                0,
                0,
                EventRequirement.Optional),
            "negative-class-order" => EventTestData.Descriptor(eventClassOrder: -1),
            "invalid-requirement" => new EventTypeDescriptor(
                EventTestData.DefaultType,
                1,
                new SchemaId("gsr.test.schema"),
                0,
                0,
                (EventRequirement)99),
            _ => throw new ArgumentOutOfRangeException(nameof(scenario)),
        };

        Result<Unit> result = registry.Register(descriptor);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Fact]
    public void EventSchemaRegistry_Resolve_UnknownType_ReturnsNotFound()
    {
        EventSchemaRegistry registry = new();

        Result<EventTypeDescriptor> result = registry.Resolve(new EventTypeId("gsr.test.unknown"), 1);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.NotFound, result.Error.Code);
    }

    [Fact]
    public void EventSchemaRegistry_Resolve_KnownTypeUnknownVersion_ReturnsSchemaMismatch()
    {
        EventSchemaRegistry registry = new();
        EventTestData.Register(registry, EventTestData.Descriptor(schemaVersion: 1));

        Result<EventTypeDescriptor> result = registry.Resolve(EventTestData.DefaultType, 2);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.SchemaMismatch, result.Error.Code);
    }

    [Theory]
    [InlineData("empty-type")]
    [InlineData("zero-version")]
    [InlineData("negative-version")]
    public void EventSchemaRegistry_Resolve_InvalidArguments_ReturnsInvalidArgument(string scenario)
    {
        EventSchemaRegistry registry = new();

        Result<EventTypeDescriptor> result = scenario switch
        {
            "empty-type" => registry.Resolve(new EventTypeId(string.Empty), 1),
            "zero-version" => registry.Resolve(EventTestData.DefaultType, 0),
            "negative-version" => registry.Resolve(EventTestData.DefaultType, -1),
            _ => throw new ArgumentOutOfRangeException(nameof(scenario)),
        };

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.InvalidArgument, result.Error.Code);
    }

    [Fact]
    public void EventSchemaRegistry_Enumerate_UnsortedRegistrations_ReturnsDeterministicOrdinalOrder()
    {
        EventSchemaRegistry registry = new();
        EventTypeDescriptor typeBVersionTwo = EventTestData.Descriptor(new EventTypeId("gsr.b"), 2, priority: 2);
        EventTypeDescriptor typeAVersionTwo = EventTestData.Descriptor(new EventTypeId("gsr.a"), 2, priority: 5);
        EventTypeDescriptor typeAVersionOne = EventTestData.Descriptor(new EventTypeId("gsr.a"), 1, priority: 9);
        EventTypeDescriptor typeCVersionOne = EventTestData.Descriptor(new EventTypeId("gsr.c"), 1);
        EventTestData.Register(registry, typeBVersionTwo);
        EventTestData.Register(registry, typeAVersionTwo);
        EventTestData.Register(registry, typeCVersionOne);
        EventTestData.Register(registry, typeAVersionOne);

        IReadOnlyList<EventTypeDescriptor> descriptors = registry.Enumerate();

        Assert.Equal(
            new[]
            {
                ("gsr.a", 1),
                ("gsr.a", 2),
                ("gsr.b", 2),
                ("gsr.c", 1),
            },
            descriptors.Select(descriptor => (descriptor.TypeId.Value, descriptor.SchemaVersion)).ToArray());
    }

    [Fact]
    public void EventSchemaRegistry_Constructor_DefaultUnknownRequirement_IsOptional()
    {
        EventSchemaRegistry registry = new();

        Assert.Equal(EventRequirement.Optional, registry.UnknownEventRequirement);
    }

    [Fact]
    public void EventSchemaRegistry_Constructor_InvalidUnknownRequirement_ThrowsArgumentOutOfRangeException()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new EventSchemaRegistry((EventRequirement)99));
    }

    [Fact]
    public void EventSubscriptionIndex_Register_ValidSubscription_IsRoutableByTypeId()
    {
        EventSubscriptionIndex index = new();
        StableId subscriber = new(40, 1);
        TestPayloadReader<TestEvent> reader = EventTestData.Reader(EventTestData.DefaultType);
        TestEventHandler<TestEvent> handler = EventTestData.Handler();

        Result<Unit> result = index.Register(
            EventTestData.DefaultType,
            1,
            subscriber,
            reader,
            handler);

        Assert.True(result.IsSuccess);
        EventSubscriptionDescriptor descriptor = Assert.Single(
            index.GetSubscribers(EventTestData.DefaultType));
        Assert.Equal(EventTestData.DefaultType, descriptor.TypeId);
        Assert.Equal(1, descriptor.SchemaVersion);
        Assert.Equal(subscriber, descriptor.SubscriberId);
        Assert.Empty(index.GetSubscribers(new EventTypeId("gsr.test.other")));
    }

    [Fact]
    public void EventSubscriptionIndex_Register_DuplicateSubscriber_ReturnsDuplicateIdentity()
    {
        EventSubscriptionIndex index = new();
        StableId subscriber = new(40, 1);
        EventTestData.Subscribe(
            index,
            EventTestData.DefaultType,
            subscriber,
            EventTestData.Reader(EventTestData.DefaultType),
            EventTestData.Handler());

        Result<Unit> duplicate = index.Register(
            EventTestData.DefaultType,
            1,
            subscriber,
            EventTestData.Reader(EventTestData.DefaultType),
            EventTestData.Handler());

        Assert.False(duplicate.IsSuccess);
        Assert.Equal(ErrorCode.DuplicateIdentity, duplicate.Error.Code);
    }

    [Fact]
    public void EventSubscriptionIndex_Register_SameSubscriberDifferentVersionOrType_IsAllowed()
    {
        EventSubscriptionIndex index = new();
        StableId subscriber = new(40, 1);
        EventTestData.Subscribe(
            index,
            EventTestData.DefaultType,
            subscriber,
            EventTestData.Reader(EventTestData.DefaultType),
            EventTestData.Handler(),
            schemaVersion: 1);
        EventTestData.Subscribe(
            index,
            EventTestData.DefaultType,
            subscriber,
            EventTestData.Reader(EventTestData.DefaultType),
            EventTestData.Handler(),
            schemaVersion: 2);
        EventTestData.Subscribe(
            index,
            new EventTypeId("gsr.test.other"),
            subscriber,
            EventTestData.Reader(new EventTypeId("gsr.test.other")),
            EventTestData.Handler());

        Assert.Equal(2, index.GetSubscribers(EventTestData.DefaultType).Count);
        Assert.Single(index.GetSubscribers(new EventTypeId("gsr.test.other")));
    }

    [Theory]
    [InlineData("empty-type")]
    [InlineData("zero-version")]
    [InlineData("negative-version")]
    [InlineData("empty-subscriber")]
    public void EventSubscriptionIndex_Register_InvalidIdentity_ReturnsValidationFailed(string scenario)
    {
        EventSubscriptionIndex index = new();
        TestPayloadReader<TestEvent> reader = EventTestData.Reader(EventTestData.DefaultType);
        TestEventHandler<TestEvent> handler = EventTestData.Handler();

        Result<Unit> result = scenario switch
        {
            "empty-type" => index.Register(new EventTypeId(string.Empty), 1, new StableId(1, 1), reader, handler),
            "zero-version" => index.Register(EventTestData.DefaultType, 0, new StableId(1, 1), reader, handler),
            "negative-version" => index.Register(EventTestData.DefaultType, -1, new StableId(1, 1), reader, handler),
            "empty-subscriber" => index.Register(EventTestData.DefaultType, 1, default, reader, handler),
            _ => throw new ArgumentOutOfRangeException(nameof(scenario)),
        };

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Fact]
    public void EventSubscriptionIndex_Register_NullReader_ReturnsInvalidArgument()
    {
        EventSubscriptionIndex index = new();

        Result<Unit> result = index.Register(
            EventTestData.DefaultType,
            1,
            new StableId(1, 1),
            null!,
            EventTestData.Handler());

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.InvalidArgument, result.Error.Code);
    }

    [Fact]
    public void EventSubscriptionIndex_Register_NullHandler_ReturnsInvalidArgument()
    {
        EventSubscriptionIndex index = new();

        Result<Unit> result = index.Register(
            EventTestData.DefaultType,
            1,
            new StableId(1, 1),
            EventTestData.Reader(EventTestData.DefaultType),
            null!);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.InvalidArgument, result.Error.Code);
    }

    [Fact]
    public void EventSubscriptionIndex_GetSubscribers_RegisteredOutOfOrder_ReturnsStableSubscriberOrder()
    {
        EventSubscriptionIndex index = new();
        StableId subscriberC = new(40, 3);
        StableId subscriberA = new(40, 1);
        StableId subscriberB = new(40, 2);
        EventTestData.Subscribe(index, EventTestData.DefaultType, subscriberC, EventTestData.Reader(EventTestData.DefaultType), EventTestData.Handler());
        EventTestData.Subscribe(index, EventTestData.DefaultType, subscriberA, EventTestData.Reader(EventTestData.DefaultType), EventTestData.Handler());
        EventTestData.Subscribe(index, EventTestData.DefaultType, subscriberB, EventTestData.Reader(EventTestData.DefaultType), EventTestData.Handler());

        IReadOnlyList<EventSubscriptionDescriptor> subscribers =
            index.GetSubscribers(EventTestData.DefaultType);

        Assert.Equal(
            new[] { subscriberA, subscriberB, subscriberC },
            subscribers.Select(descriptor => descriptor.SubscriberId).ToArray());
    }

    [Fact]
    public void EventSubscriptionIndex_Enumerate_MultipleTypes_ReturnsDeterministicOrdinalOrder()
    {
        EventSubscriptionIndex index = new();
        EventTypeId typeB = new("gsr.b");
        EventTypeId typeA = new("gsr.a");
        StableId subscriberTwo = new(40, 2);
        StableId subscriberOne = new(40, 1);
        EventTestData.Subscribe(index, typeB, subscriberOne, EventTestData.Reader(typeB), EventTestData.Handler());
        EventTestData.Subscribe(index, typeA, subscriberTwo, EventTestData.Reader(typeA), EventTestData.Handler());
        EventTestData.Subscribe(index, typeA, subscriberOne, EventTestData.Reader(typeA), EventTestData.Handler());

        IReadOnlyList<EventSubscriptionDescriptor> all = index.Enumerate();

        Assert.Equal(
            new[]
            {
                ("gsr.a", subscriberOne),
                ("gsr.a", subscriberTwo),
                ("gsr.b", subscriberOne),
            },
            all.Select(descriptor => (descriptor.TypeId.Value, descriptor.SubscriberId)).ToArray());
    }
}
