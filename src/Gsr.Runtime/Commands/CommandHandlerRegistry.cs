using System.Diagnostics.CodeAnalysis;
using Gsr.Abstractions.Commands;
using Gsr.Abstractions.Results;
using Gsr.Abstractions.Serialization;

namespace Gsr.Runtime.Commands;

/// <summary>
/// Typed command handler port. Handlers are called only by the commit coordinator with an authorized
/// <see cref="CommandContext"/>.
/// </summary>
public interface ICommandHandler<TCommand> where TCommand : ICommand
{
    CommandResult Handle(in TCommand command, in CommandContext context);
}

/// <summary>
/// Registry mapping one concrete command type and its schema/version to a unique typed handler. Registrations
/// are safe-point configuration; duplicate command types or duplicate schema/version pairs are rejected. Lookups
/// never take a lock: they read the immutable snapshot published by the latest registration.
/// </summary>
public sealed class CommandHandlerRegistry
{
    private readonly object _sync = new();
    private volatile RegistrySnapshot _snapshot = RegistrySnapshot.Empty;

    /// <summary>
    /// Registers the unique handler for <typeparamref name="TCommand"/> and its command schema/version.
    /// </summary>
    public Result<Unit> Register<TCommand>(
        SchemaId schema,
        int schemaVersion,
        ICommandHandler<TCommand> handler) where TCommand : ICommand
    {
        if (handler is null)
        {
            return Result<Unit>.Failure(new GsrError(
                ErrorCode.InvalidArgument,
                "Command handler is null."));
        }

        if (string.IsNullOrWhiteSpace(schema.Value))
        {
            return Result<Unit>.Failure(new GsrError(
                ErrorCode.ValidationFailed,
                "Command schema identifier is empty."));
        }

        if (schemaVersion <= 0)
        {
            return Result<Unit>.Failure(new GsrError(
                ErrorCode.ValidationFailed,
                "Command schema version must be positive."));
        }

        Type commandType = typeof(TCommand);
        if (commandType.IsInterface || commandType.IsAbstract)
        {
            return Result<Unit>.Failure(new GsrError(
                ErrorCode.InvalidArgument,
                "Command type must be concrete.",
                $"Type '{commandType.FullName}' cannot be registered as a command handler type."));
        }

        lock (_sync)
        {
            RegistrySnapshot current = _snapshot;
            if (current.ByCommandType.ContainsKey(commandType))
            {
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.DuplicateIdentity,
                    "A handler is already registered for this command type.",
                    $"Command type '{commandType.FullName}' is already registered."));
            }

            SchemaVersionKey key = new(schema, schemaVersion);
            if (current.BySchemaVersion.TryGetValue(key, out Registration? existing))
            {
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.DuplicateIdentity,
                    "Command schema/version is already registered.",
                    $"Schema '{schema.Value}' version {schemaVersion} is registered to '{existing.CommandType.FullName}'."));
            }

            Registration registration = new(
                commandType,
                schema,
                schemaVersion,
                new TypedHandlerAdapter<TCommand>(handler));

            // Copy-on-write: readers keep using the previous snapshot until the new one is fully built.
            Dictionary<Type, Registration> byCommandType = new(current.ByCommandType);
            byCommandType.Add(commandType, registration);
            Dictionary<SchemaVersionKey, Registration> bySchemaVersion = new(current.BySchemaVersion);
            bySchemaVersion.Add(key, registration);
            _snapshot = new RegistrySnapshot(byCommandType, bySchemaVersion);
            return Result<Unit>.Success(Unit.Value);
        }
    }

    /// <summary>
    /// Validates command identity metadata and that a handler is registered for the command type and
    /// schema/version pair.
    /// </summary>
    public Result<Unit> Validate(ICommand command)
    {
        if (!TryResolve(command, out _, out GsrError error))
        {
            return Result<Unit>.Failure(error);
        }

        return Result<Unit>.Success(Unit.Value);
    }

    /// <summary>
    /// Validates and invokes the typed handler for <paramref name="command"/>. Registry-level failures are
    /// returned as failed results rather than exceptions.
    /// </summary>
    public Result<CommandResult> Dispatch(ICommand command, in CommandContext context)
    {
        if (!TryResolve(command, out Registration? registration, out GsrError error))
        {
            return Result<CommandResult>.Failure(error);
        }

        return registration.Adapter.Handle(command, in context);
    }

    /// <summary>
    /// Resolves the unique registration for <paramref name="command"/> after the same validation as
    /// <see cref="Validate"/>. The commit coordinator uses the returned registration to dispatch the command
    /// without a second lookup.
    /// </summary>
    internal bool TryResolve(
        ICommand command,
        [NotNullWhen(true)] out Registration? registration,
        out GsrError error)
    {
        registration = null;
        if (command is null)
        {
            error = new GsrError(ErrorCode.InvalidArgument, "Command is null.");
            return false;
        }

        if (command.Id.IsEmpty)
        {
            error = new GsrError(ErrorCode.ValidationFailed, "Command identifier is empty.");
            return false;
        }

        if (string.IsNullOrWhiteSpace(command.Schema.Value))
        {
            error = new GsrError(ErrorCode.ValidationFailed, "Command schema identifier is empty.");
            return false;
        }

        if (command.SchemaVersion <= 0)
        {
            error = new GsrError(ErrorCode.ValidationFailed, "Command schema version must be positive.");
            return false;
        }

        RegistrySnapshot snapshot = _snapshot;
        Type commandType = command.GetType();
        if (!snapshot.ByCommandType.TryGetValue(commandType, out Registration? typeRegistration))
        {
            if (!snapshot.BySchemaVersion.ContainsKey(new SchemaVersionKey(command.Schema, command.SchemaVersion)))
            {
                error = new GsrError(
                    ErrorCode.SchemaMismatch,
                    "Command schema/version is not registered.",
                    $"Schema '{command.Schema.Value}' version {command.SchemaVersion} has no handler registration.");
                return false;
            }

            error = new GsrError(
                ErrorCode.NotFound,
                "No command handler is registered for the command type.",
                $"Command type '{commandType.FullName}' has no registered handler.");
            return false;
        }

        if (typeRegistration.Schema != command.Schema ||
            typeRegistration.SchemaVersion != command.SchemaVersion)
        {
            error = new GsrError(
                ErrorCode.SchemaMismatch,
                "Command schema/version does not match the registered handler schema.",
                $"Command type '{commandType.FullName}' is registered to schema " +
                $"'{typeRegistration.Schema.Value}' version {typeRegistration.SchemaVersion}.");
            return false;
        }

        registration = typeRegistration;
        error = default;
        return true;
    }

    internal sealed class Registration
    {
        public Registration(
            Type commandType,
            SchemaId schema,
            int schemaVersion,
            IHandlerAdapter adapter)
        {
            CommandType = commandType;
            Schema = schema;
            SchemaVersion = schemaVersion;
            Adapter = adapter;
        }

        public Type CommandType { get; }

        public SchemaId Schema { get; }

        public int SchemaVersion { get; }

        public IHandlerAdapter Adapter { get; }
    }

    internal interface IHandlerAdapter
    {
        Result<CommandResult> Handle(ICommand command, in CommandContext context);
    }

    private sealed class TypedHandlerAdapter<TCommand> : IHandlerAdapter where TCommand : ICommand
    {
        private readonly ICommandHandler<TCommand> _handler;

        public TypedHandlerAdapter(ICommandHandler<TCommand> handler)
        {
            _handler = handler;
        }

        public Result<CommandResult> Handle(ICommand command, in CommandContext context)
        {
            if (command is not TCommand typedCommand)
            {
                return Result<CommandResult>.Failure(new GsrError(
                    ErrorCode.SchemaMismatch,
                    "Command instance does not match the registered command type."));
            }

            return Result<CommandResult>.Success(_handler.Handle(in typedCommand, in context));
        }
    }

    /// <summary>Immutable pair of lookup tables published atomically by each registration.</summary>
    private sealed class RegistrySnapshot
    {
        public static readonly RegistrySnapshot Empty = new(
            new Dictionary<Type, Registration>(),
            new Dictionary<SchemaVersionKey, Registration>());

        public RegistrySnapshot(
            Dictionary<Type, Registration> byCommandType,
            Dictionary<SchemaVersionKey, Registration> bySchemaVersion)
        {
            ByCommandType = byCommandType;
            BySchemaVersion = bySchemaVersion;
        }

        public Dictionary<Type, Registration> ByCommandType { get; }

        public Dictionary<SchemaVersionKey, Registration> BySchemaVersion { get; }
    }

    private readonly record struct SchemaVersionKey(SchemaId Schema, int SchemaVersion);
}
