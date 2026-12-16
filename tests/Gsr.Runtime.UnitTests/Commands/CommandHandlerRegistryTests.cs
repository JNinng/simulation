using Gsr.Abstractions.Commands;
using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Messages;
using Gsr.Abstractions.Results;
using Gsr.Abstractions.Serialization;
using Gsr.Events.Contracts;
using Gsr.Runtime.Commands;
using Xunit;

namespace Gsr.Runtime.UnitTests.Commands;

public sealed class CommandHandlerRegistryTests
{
    private static readonly WorldId World = new(1, 2);
    private static readonly SchemaId CommandSchema = new("gsr.test.command");
    private static readonly SchemaId OtherSchema = new("gsr.test.other-command");

    [Fact]
    public void Register_ValidHandler_ReturnsSuccess()
    {
        CommandHandlerRegistry registry = new();

        Result<Unit> result = registry.Register(CommandSchema, 1, new StubHandler<TestCommand>());

        Assert.True(result.IsSuccess);
        Assert.Equal(Unit.Value, result.Value);
    }

    [Fact]
    public void Register_NullHandler_ReturnsInvalidArgument()
    {
        CommandHandlerRegistry registry = new();

        Result<Unit> result = registry.Register<TestCommand>(CommandSchema, 1, null!);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.InvalidArgument, result.Error.Code);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Register_BlankSchema_ReturnsValidationFailed(string? schemaValue)
    {
        CommandHandlerRegistry registry = new();

        Result<Unit> result = registry.Register(new SchemaId(schemaValue!), 1, new StubHandler<TestCommand>());

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void Register_NonPositiveSchemaVersion_ReturnsValidationFailed(int schemaVersion)
    {
        CommandHandlerRegistry registry = new();

        Result<Unit> result = registry.Register(CommandSchema, schemaVersion, new StubHandler<TestCommand>());

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Fact]
    public void Register_InterfaceCommandType_ReturnsInvalidArgument()
    {
        CommandHandlerRegistry registry = new();

        Result<Unit> result = registry.Register(CommandSchema, 1, new StubHandler<ICommand>());

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.InvalidArgument, result.Error.Code);
    }

    [Fact]
    public void Register_DuplicateCommandType_ReturnsDuplicateIdentity()
    {
        CommandHandlerRegistry registry = new();
        registry.Register(CommandSchema, 1, new StubHandler<TestCommand>());

        Result<Unit> result = registry.Register(OtherSchema, 1, new StubHandler<TestCommand>());

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.DuplicateIdentity, result.Error.Code);
    }

    [Fact]
    public void Register_DuplicateSchemaVersionForAnotherCommandType_ReturnsDuplicateIdentity()
    {
        CommandHandlerRegistry registry = new();
        registry.Register(CommandSchema, 1, new StubHandler<TestCommand>());

        Result<Unit> result = registry.Register(CommandSchema, 1, new StubHandler<OtherCommand>());

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.DuplicateIdentity, result.Error.Code);
    }

    [Fact]
    public void Register_SameSchemaDifferentVersionForAnotherCommandType_ReturnsSuccess()
    {
        CommandHandlerRegistry registry = new();
        registry.Register(CommandSchema, 1, new StubHandler<TestCommand>());

        Result<Unit> result = registry.Register(CommandSchema, 2, new StubHandler<OtherCommand>());

        Assert.True(result.IsSuccess);
    }

    [Fact]
    public void Validate_RegisteredCommand_ReturnsSuccess()
    {
        CommandHandlerRegistry registry = new();
        registry.Register(CommandSchema, 1, new StubHandler<TestCommand>());
        TestCommand command = Command(1, CommandSchema, 1);

        Result<Unit> result = registry.Validate(command);

        Assert.True(result.IsSuccess);
        Assert.Equal(Unit.Value, result.Value);
    }

    [Fact]
    public void Validate_NullCommand_ReturnsInvalidArgument()
    {
        CommandHandlerRegistry registry = new();

        Result<Unit> result = registry.Validate(null!);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.InvalidArgument, result.Error.Code);
    }

    [Fact]
    public void Validate_EmptyCommandId_ReturnsValidationFailed()
    {
        CommandHandlerRegistry registry = new();
        registry.Register(CommandSchema, 1, new StubHandler<TestCommand>());
        TestCommand command = new(default, CommandSchema, 1);

        Result<Unit> result = registry.Validate(command);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Fact]
    public void Validate_UnknownSchema_ReturnsSchemaMismatch()
    {
        CommandHandlerRegistry registry = new();

        Result<Unit> result = registry.Validate(Command(1, CommandSchema, 1));

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.SchemaMismatch, result.Error.Code);
    }

    [Fact]
    public void Validate_UnregisteredCommandTypeWithRegisteredSchema_ReturnsNotFound()
    {
        CommandHandlerRegistry registry = new();
        registry.Register(CommandSchema, 1, new StubHandler<TestCommand>());
        OtherCommand command = new(CommandId(1), CommandSchema, 1);

        Result<Unit> result = registry.Validate(command);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.NotFound, result.Error.Code);
    }

    [Fact]
    public void Validate_RegisteredCommandTypeWithMismatchedSchema_ReturnsSchemaMismatch()
    {
        CommandHandlerRegistry registry = new();
        registry.Register(CommandSchema, 1, new StubHandler<TestCommand>());
        TestCommand command = Command(1, OtherSchema, 1);

        Result<Unit> result = registry.Validate(command);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.SchemaMismatch, result.Error.Code);
    }

    [Fact]
    public void Dispatch_RegisteredCommand_InvokesTypedHandlerAndReturnsResult()
    {
        CommandHandlerRegistry registry = new();
        TestCommand command = Command(1, CommandSchema, 1);
        CommandContext context = Context();
        CommandResult expected = Accepted(command.Id);
        StubHandler<TestCommand> handler = new() { ResultFactory = _ => expected };
        registry.Register(CommandSchema, 1, handler);

        Result<CommandResult> result = registry.Dispatch(command, in context);

        Assert.True(result.IsSuccess);
        Assert.Same(expected, result.Value);
        Assert.Equal(1, handler.CallCount);
        Assert.Same(command, handler.LastCommand);
        Assert.Equal(context, handler.LastContext);
    }

    [Fact]
    public void Dispatch_UnregisteredCommand_ReturnsSchemaMismatchWithoutInvoking()
    {
        CommandHandlerRegistry registry = new();
        CommandContext context = Context();

        Result<CommandResult> result = registry.Dispatch(Command(1, CommandSchema, 1), in context);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.SchemaMismatch, result.Error.Code);
    }

    [Fact]
    public void Dispatch_HandlerReturnsRejectedResult_WrapsResultUnchanged()
    {
        CommandHandlerRegistry registry = new();
        CommandResult rejected = new(
            CommandId(1),
            false,
            ErrorCode.DomainRejected,
            "not allowed",
            null,
            Array.Empty<EventEnvelope>());
        StubHandler<TestCommand> handler = new() { ResultFactory = _ => rejected };
        registry.Register(CommandSchema, 1, handler);
        CommandContext context = Context();

        Result<CommandResult> result = registry.Dispatch(Command(1, CommandSchema, 1), in context);

        Assert.True(result.IsSuccess);
        Assert.Same(rejected, result.Value);
    }

    [Fact]
    public void Register_NewCommandType_AfterLookupOfAnother_PublishesNewTypeToValidate()
    {
        CommandHandlerRegistry registry = new();
        registry.Register(CommandSchema, 1, new StubHandler<TestCommand>());
        TestCommand existing = Command(1, CommandSchema, 1);
        registry.Validate(existing);

        Result<Unit> registration = registry.Register(OtherSchema, 1, new StubHandler<OtherCommand>());
        Assert.True(registration.IsSuccess, registration.Error.Message);
        Result<Unit> result = registry.Validate(new OtherCommand(CommandId(1), OtherSchema, 1));

        Assert.True(result.IsSuccess, result.Error.Message);
    }

    [Fact]
    public void Register_NewCommandType_AfterLookupOfAnother_KeepsEarlierHandlerDispatchable()
    {
        CommandHandlerRegistry registry = new();
        StubHandler<TestCommand> firstHandler = new();
        registry.Register(CommandSchema, 1, firstHandler);
        CommandContext context = Context();
        TestCommand first = Command(1, CommandSchema, 1);
        registry.Validate(first);

        registry.Register(OtherSchema, 1, new StubHandler<OtherCommand>());
        Result<CommandResult> result = registry.Dispatch(first, in context);

        Assert.Equal(1, firstHandler.CallCount);
        Assert.True(result.IsSuccess);
    }

    [Fact]
    public void Register_RejectedDuplicate_LeavesExistingLookupUntouched()
    {
        CommandHandlerRegistry registry = new();
        StubHandler<TestCommand> firstHandler = new();
        registry.Register(CommandSchema, 1, firstHandler);
        CommandContext context = Context();

        Result<Unit> rejected = registry.Register(CommandSchema, 1, new StubHandler<TestCommand>());
        Result<CommandResult> result = registry.Dispatch(Command(1, CommandSchema, 1), in context);

        Assert.Equal(ErrorCode.DuplicateIdentity, rejected.Error.Code);
        Assert.Equal(1, firstHandler.CallCount);
    }

    private static TestCommand Command(ulong low, SchemaId schema, int schemaVersion)
    {
        return new TestCommand(CommandId(low), schema, schemaVersion);
    }

    private static CommandId CommandId(ulong low) => new(new StableId(1, low));

    private static CommandContext Context()
    {
        return new CommandContext(
            World,
            5,
            "issuer.test",
            new CausalityId(new StableId(2, 3)),
            true);
    }

    private static CommandResult Accepted(CommandId commandId)
    {
        return new CommandResult(
            commandId,
            true,
            ErrorCode.None,
            null,
            1,
            Array.Empty<EventEnvelope>());
    }

    private sealed record TestCommand(
        CommandId Id,
        SchemaId Schema,
        int SchemaVersion) : ICommand;

    private sealed record OtherCommand(
        CommandId Id,
        SchemaId Schema,
        int SchemaVersion) : ICommand;

    private sealed class StubHandler<TCommand> : ICommandHandler<TCommand> where TCommand : ICommand
    {
        public int CallCount { get; private set; }

        public TCommand? LastCommand { get; private set; }

        public CommandContext? LastContext { get; private set; }

        public Func<TCommand, CommandResult>? ResultFactory { get; init; }

        public CommandResult Handle(in TCommand command, in CommandContext context)
        {
            CallCount++;
            LastCommand = command;
            LastContext = context;
            return ResultFactory is null
                ? Accepted(command.Id)
                : ResultFactory(command);
        }
    }
}
