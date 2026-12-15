using Gsr.Abstractions.Commands;
using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Messages;
using Gsr.Abstractions.Results;
using Gsr.Abstractions.Serialization;
using Gsr.Events.Contracts;

namespace Gsr.Events.Runtime;

/// <summary>
/// Registry of event type metadata keyed by <see cref="EventTypeId"/> and schema version. Registration is a
/// safe-point configuration write; duplicate keys are rejected and enumeration is deterministic by type ordinal
/// and schema version. <see cref="UnknownEventRequirement"/> classifies envelopes whose type/version is absent.
/// </summary>
public sealed class EventSchemaRegistry
{
    private readonly object _sync = new();
    private readonly Dictionary<EventTypeKey, EventTypeDescriptor> _descriptors = new();
    private readonly EventRequirement _unknownEventRequirement;

    public EventSchemaRegistry(EventRequirement unknownEventRequirement = EventRequirement.Optional)
    {
        if (!IsDefined(unknownEventRequirement))
        {
            throw new ArgumentOutOfRangeException(
                nameof(unknownEventRequirement),
                "Unknown event requirement is not a defined requirement value.");
        }

        _unknownEventRequirement = unknownEventRequirement;
    }

    /// <summary>Requirement applied to envelopes whose event type/version has no registered descriptor.</summary>
    public EventRequirement UnknownEventRequirement => _unknownEventRequirement;

    /// <summary>Registers one event type/version descriptor, rejecting duplicates and invalid metadata.</summary>
    public Result<Unit> Register(EventTypeDescriptor descriptor)
    {
        if (descriptor is null)
        {
            return Result<Unit>.Failure(new GsrError(
                ErrorCode.InvalidArgument,
                "Event type descriptor is null."));
        }

        if (string.IsNullOrWhiteSpace(descriptor.TypeId.Value))
        {
            return Result<Unit>.Failure(new GsrError(
                ErrorCode.ValidationFailed,
                "Event type identifier is empty."));
        }

        if (descriptor.SchemaVersion <= 0)
        {
            return Result<Unit>.Failure(new GsrError(
                ErrorCode.ValidationFailed,
                "Event schema version must be positive."));
        }

        if (string.IsNullOrWhiteSpace(descriptor.PayloadSchema.Value))
        {
            return Result<Unit>.Failure(new GsrError(
                ErrorCode.ValidationFailed,
                "Event payload schema identifier is empty."));
        }

        if (descriptor.EventClassOrder < 0)
        {
            return Result<Unit>.Failure(new GsrError(
                ErrorCode.ValidationFailed,
                "Event class order must be non-negative."));
        }

        if (!IsDefined(descriptor.Requirement))
        {
            return Result<Unit>.Failure(new GsrError(
                ErrorCode.ValidationFailed,
                "Event requirement is not a defined requirement value."));
        }

        EventTypeKey key = new(descriptor.TypeId, descriptor.SchemaVersion);
        lock (_sync)
        {
            if (_descriptors.ContainsKey(key))
            {
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.DuplicateIdentity,
                    "Event type/version is already registered.",
                    $"Event type '{descriptor.TypeId.Value}' version {descriptor.SchemaVersion} is already registered."));
            }

            _descriptors.Add(key, descriptor);
        }

        return Result<Unit>.Success(Unit.Value);
    }

    /// <summary>
    /// Resolves exact event type/version metadata. Unknown event types return <see cref="ErrorCode.NotFound"/>;
    /// known types with an unregistered schema version return <see cref="ErrorCode.SchemaMismatch"/>.
    /// </summary>
    public Result<EventTypeDescriptor> Resolve(EventTypeId typeId, int schemaVersion)
    {
        if (string.IsNullOrWhiteSpace(typeId.Value))
        {
            return Result<EventTypeDescriptor>.Failure(new GsrError(
                ErrorCode.InvalidArgument,
                "Event type identifier is empty."));
        }

        if (schemaVersion <= 0)
        {
            return Result<EventTypeDescriptor>.Failure(new GsrError(
                ErrorCode.InvalidArgument,
                "Event schema version must be positive."));
        }

        lock (_sync)
        {
            if (_descriptors.TryGetValue(new EventTypeKey(typeId, schemaVersion), out EventTypeDescriptor? descriptor))
            {
                return Result<EventTypeDescriptor>.Success(descriptor);
            }

            foreach (EventTypeKey key in _descriptors.Keys)
            {
                if (string.Equals(key.TypeId.Value, typeId.Value, StringComparison.Ordinal))
                {
                    return Result<EventTypeDescriptor>.Failure(new GsrError(
                        ErrorCode.SchemaMismatch,
                        "Event type schema version is not registered.",
                        $"Event type '{typeId.Value}' version {schemaVersion} has no registration."));
                }
            }
        }

        return Result<EventTypeDescriptor>.Failure(new GsrError(
            ErrorCode.NotFound,
            "Event type is not registered.",
            $"Event type '{typeId.Value}' has no registration."));
    }

    /// <summary>
    /// Returns a deterministic snapshot of all registered descriptors ordered by event type ordinal and then
    /// schema version ascending.
    /// </summary>
    public IReadOnlyList<EventTypeDescriptor> Enumerate()
    {
        lock (_sync)
        {
            EventTypeDescriptor[] ordered = _descriptors.Values.ToArray();
            Array.Sort(ordered, CompareDescriptors);
            return Array.AsReadOnly(ordered);
        }
    }

    /// <summary>
    /// Determines the fallback requirement for an envelope whose schema version is missing while its event
    /// type is known. Any registered Critical/Required version makes the fallback correspondingly strict; when
    /// the type itself is unknown, <see cref="UnknownEventRequirement"/> applies.
    /// </summary>
    internal EventRequirement ResolveUnknownEventRequirement(EventTypeId typeId)
    {
        lock (_sync)
        {
            bool found = false;
            bool hasCritical = false;
            bool hasRequired = false;
            bool hasOptional = false;
            bool hasTelemetry = false;
            foreach (KeyValuePair<EventTypeKey, EventTypeDescriptor> entry in _descriptors)
            {
                if (!string.Equals(entry.Key.TypeId.Value, typeId.Value, StringComparison.Ordinal))
                {
                    continue;
                }

                found = true;
                switch (entry.Value.Requirement)
                {
                    case EventRequirement.Critical:
                        hasCritical = true;
                        break;
                    case EventRequirement.Required:
                        hasRequired = true;
                        break;
                    case EventRequirement.Optional:
                        hasOptional = true;
                        break;
                    case EventRequirement.Telemetry:
                        hasTelemetry = true;
                        break;
                    default:
                        break;
                }
            }

            if (!found)
            {
                return _unknownEventRequirement;
            }

            if (hasCritical)
            {
                return EventRequirement.Critical;
            }

            if (hasRequired)
            {
                return EventRequirement.Required;
            }

            if (hasOptional)
            {
                return EventRequirement.Optional;
            }

            return hasTelemetry ? EventRequirement.Telemetry : EventRequirement.Optional;
        }
    }

    private static int CompareDescriptors(EventTypeDescriptor left, EventTypeDescriptor right)
    {
        int comparison = string.CompareOrdinal(left.TypeId.Value, right.TypeId.Value);
        if (comparison != 0)
        {
            return comparison;
        }

        comparison = left.SchemaVersion.CompareTo(right.SchemaVersion);
        if (comparison != 0)
        {
            return comparison;
        }

        comparison = left.EventClassOrder.CompareTo(right.EventClassOrder);
        if (comparison != 0)
        {
            return comparison;
        }

        comparison = right.Priority.CompareTo(left.Priority);
        if (comparison != 0)
        {
            return comparison;
        }

        comparison = string.CompareOrdinal(left.PayloadSchema.Value, right.PayloadSchema.Value);
        return comparison != 0 ? comparison : left.Requirement.CompareTo(right.Requirement);
    }

    private static bool IsDefined(EventRequirement requirement)
    {
        return requirement is EventRequirement.Optional
            or EventRequirement.Required
            or EventRequirement.Critical
            or EventRequirement.Telemetry;
    }

    private readonly record struct EventTypeKey(EventTypeId TypeId, int SchemaVersion);
}

/// <summary>
/// Index routing typed subscriptions by <see cref="EventTypeId"/>. Within one event type and schema version,
/// subscribers are stably ordered by <see cref="EventSubscriptionDescriptor.SubscriberId"/>; registration order
/// never influences dispatch order.
/// </summary>
public sealed class EventSubscriptionIndex
{
    private readonly object _sync = new();
    private readonly Dictionary<EventTypeId, List<IEventSubscription>> _subscriptions = new();

    /// <summary>
    /// Registers a typed handler with its payload reader. The same type/version/subscriber identity cannot be
    /// registered twice.
    /// </summary>
    public Result<Unit> Register<TEvent>(
        EventTypeId typeId,
        int schemaVersion,
        StableId subscriberId,
        IEventPayloadReader<TEvent> reader,
        IEventHandler<TEvent> handler) where TEvent : IGameEvent
    {
        if (string.IsNullOrWhiteSpace(typeId.Value))
        {
            return Result<Unit>.Failure(new GsrError(
                ErrorCode.ValidationFailed,
                "Event type identifier is empty."));
        }

        if (schemaVersion <= 0)
        {
            return Result<Unit>.Failure(new GsrError(
                ErrorCode.ValidationFailed,
                "Event schema version must be positive."));
        }

        if (subscriberId.IsEmpty)
        {
            return Result<Unit>.Failure(new GsrError(
                ErrorCode.ValidationFailed,
                "Event subscriber identifier is empty."));
        }

        if (reader is null)
        {
            return Result<Unit>.Failure(new GsrError(
                ErrorCode.InvalidArgument,
                "Event payload reader is null."));
        }

        if (handler is null)
        {
            return Result<Unit>.Failure(new GsrError(
                ErrorCode.InvalidArgument,
                "Event handler is null."));
        }

        EventSubscriptionDescriptor descriptor = new(typeId, schemaVersion, subscriberId);
        lock (_sync)
        {
            if (!_subscriptions.TryGetValue(typeId, out List<IEventSubscription>? entries))
            {
                entries = new List<IEventSubscription>();
                _subscriptions.Add(typeId, entries);
            }

            foreach (IEventSubscription entry in entries)
            {
                if (entry.Descriptor.SchemaVersion == schemaVersion &&
                    entry.Descriptor.SubscriberId == subscriberId)
                {
                    return Result<Unit>.Failure(new GsrError(
                        ErrorCode.DuplicateIdentity,
                        "Subscriber is already registered for this event type/version.",
                        $"Subscriber '{subscriberId.High}:{subscriberId.Low}' is already registered for event " +
                        $"type '{typeId.Value}' version {schemaVersion}."));
                }
            }

            entries.Add(new TypedSubscription<TEvent>(descriptor, reader, handler));
        }

        return Result<Unit>.Success(Unit.Value);
    }

    /// <summary>
    /// Returns registered subscribers for an event type in deterministic ascending subscriber order, without
    /// exposing handler instances.
    /// </summary>
    public IReadOnlyList<EventSubscriptionDescriptor> GetSubscribers(EventTypeId typeId)
    {
        if (string.IsNullOrWhiteSpace(typeId.Value))
        {
            return Array.Empty<EventSubscriptionDescriptor>();
        }

        lock (_sync)
        {
            if (!_subscriptions.TryGetValue(typeId, out List<IEventSubscription>? entries))
            {
                return Array.Empty<EventSubscriptionDescriptor>();
            }

            EventSubscriptionDescriptor[] descriptors = new EventSubscriptionDescriptor[entries.Count];
            for (int index = 0; index < entries.Count; index++)
            {
                descriptors[index] = entries[index].Descriptor;
            }

            Array.Sort(descriptors, CompareDescriptors);
            return Array.AsReadOnly(descriptors);
        }
    }

    /// <summary>
    /// Returns all subscriptions ordered by event type ordinal, subscriber identity, and schema version.
    /// </summary>
    public IReadOnlyList<EventSubscriptionDescriptor> Enumerate()
    {
        lock (_sync)
        {
            List<EventSubscriptionDescriptor> descriptors = new();
            foreach (List<IEventSubscription> entries in _subscriptions.Values)
            {
                foreach (IEventSubscription entry in entries)
                {
                    descriptors.Add(entry.Descriptor);
                }
            }

            EventSubscriptionDescriptor[] ordered = descriptors.ToArray();
            Array.Sort(ordered, CompareAll);
            return Array.AsReadOnly(ordered);
        }
    }

    internal IReadOnlyList<IEventSubscription> GetMatching(EventTypeId typeId, int schemaVersion)
    {
        if (string.IsNullOrWhiteSpace(typeId.Value))
        {
            return Array.Empty<IEventSubscription>();
        }

        lock (_sync)
        {
            if (!_subscriptions.TryGetValue(typeId, out List<IEventSubscription>? entries))
            {
                return Array.Empty<IEventSubscription>();
            }

            List<IEventSubscription> matches = new();
            foreach (IEventSubscription entry in entries)
            {
                if (entry.Descriptor.SchemaVersion == schemaVersion)
                {
                    matches.Add(entry);
                }
            }

            if (matches.Count == 0)
            {
                return Array.Empty<IEventSubscription>();
            }

            matches.Sort(static (left, right) => CompareDescriptors(left.Descriptor, right.Descriptor));
            return matches.ToArray();
        }
    }

    private static int CompareDescriptors(EventSubscriptionDescriptor left, EventSubscriptionDescriptor right)
    {
        int comparison = left.SubscriberId.CompareTo(right.SubscriberId);
        return comparison != 0 ? comparison : left.SchemaVersion.CompareTo(right.SchemaVersion);
    }

    private static int CompareAll(EventSubscriptionDescriptor left, EventSubscriptionDescriptor right)
    {
        int comparison = string.CompareOrdinal(left.TypeId.Value, right.TypeId.Value);
        if (comparison != 0)
        {
            return comparison;
        }

        comparison = left.SubscriberId.CompareTo(right.SubscriberId);
        return comparison != 0 ? comparison : left.SchemaVersion.CompareTo(right.SchemaVersion);
    }

    private sealed class TypedSubscription<TEvent> : IEventSubscription where TEvent : IGameEvent
    {
        private readonly IEventPayloadReader<TEvent> _reader;
        private readonly IEventHandler<TEvent> _handler;

        public TypedSubscription(
            EventSubscriptionDescriptor descriptor,
            IEventPayloadReader<TEvent> reader,
            IEventHandler<TEvent> handler)
        {
            Descriptor = descriptor;
            _reader = reader;
            _handler = handler;
        }

        public EventSubscriptionDescriptor Descriptor { get; }

        public SubscriptionInvocationResult Invoke(
            EventEnvelope envelope,
            in EventHandlingContext context,
            ICommandProposalSink output)
        {
            TEvent decoded;
            try
            {
                Result<TEvent> read = _reader.Read(envelope.Payload);
                if (!read.IsSuccess)
                {
                    return new SubscriptionInvocationResult(false, read.Error, false, false, default);
                }

                decoded = read.Value;
            }
            catch (Exception exception)
            {
                return new SubscriptionInvocationResult(
                    false,
                    new GsrError(
                        ErrorCode.InternalError,
                        "Event payload reader threw an exception.",
                        $"{exception.GetType().Name}: {exception.Message}"),
                    false,
                    false,
                    default);
            }

            try
            {
                Result<Unit> result = _handler.Handle(in decoded, in context, output);
                return new SubscriptionInvocationResult(true, default, true, false, result);
            }
            catch (Exception exception)
            {
                return new SubscriptionInvocationResult(
                    true,
                    default,
                    true,
                    true,
                    Result<Unit>.Failure(new GsrError(
                        ErrorCode.InternalError,
                        "Event handler threw an exception.",
                        $"{exception.GetType().Name}: {exception.Message}")));
            }
        }
    }
}

internal readonly record struct SubscriptionInvocationResult(
    bool PayloadDecoded,
    GsrError DecodeError,
    bool HandlerInvoked,
    bool HandlerThrew,
    Result<Unit> HandlerResult);

internal interface IEventSubscription
{
    EventSubscriptionDescriptor Descriptor { get; }

    SubscriptionInvocationResult Invoke(
        EventEnvelope envelope,
        in EventHandlingContext context,
        ICommandProposalSink output);
}
