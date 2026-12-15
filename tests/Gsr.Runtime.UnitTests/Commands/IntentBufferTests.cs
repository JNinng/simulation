using Gsr.Abstractions.Commands;
using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Results;
using Gsr.Abstractions.Serialization;
using Gsr.Scheduling.Contracts;
using Xunit;

namespace Gsr.Runtime.UnitTests.Commands;

public sealed class IntentBufferTests
{
    private static readonly SchemaId CommandSchema = new("gsr.test.command");

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void IntentBuffer_Construction_BlankProcessorId_ThrowsArgumentException(string? processorId)
    {
        Assert.Throws<ArgumentException>(() => new IntentBuffer(processorId!, 0));
    }

    [Fact]
    public void IntentBuffer_Construction_NegativePartitionId_ThrowsArgumentOutOfRangeException()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new IntentBuffer("proc.a", -1));
    }

    [Fact]
    public void IntentBuffer_Construction_ValidArguments_PreservesIdentityAndEmptyCount()
    {
        IntentBuffer buffer = new("proc.a", 3);

        Assert.Equal("proc.a", buffer.ProcessorId);
        Assert.Equal(3, buffer.PartitionId);
        Assert.Equal(0, buffer.Count);
    }

    [Fact]
    public void Add_ValidCommand_ReturnsSuccessAndIncrementsCount()
    {
        IntentBuffer buffer = new("proc.a", 0);

        Result<Unit> result = buffer.Add(Command(1, "first"));

        Assert.True(result.IsSuccess);
        Assert.Equal(Unit.Value, result.Value);
        Assert.Equal(1, buffer.Count);
    }

    [Fact]
    public void Add_NullCommand_ReturnsInvalidArgument()
    {
        IntentBuffer buffer = new("proc.a", 0);

        Result<Unit> result = buffer.Add(null!);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.InvalidArgument, result.Error.Code);
        Assert.Equal(0, buffer.Count);
    }

    [Fact]
    public void Add_EmptyCommandId_ReturnsValidationFailed()
    {
        IntentBuffer buffer = new("proc.a", 0);

        TestCommand command = new(default, CommandSchema, 1, "empty-id");

        Result<Unit> result = buffer.Add(command);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
        Assert.Equal(0, buffer.Count);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Add_BlankSchema_ReturnsValidationFailed(string? schemaValue)
    {
        IntentBuffer buffer = new("proc.a", 0);

        Result<Unit> result = buffer.Add(Command(1, "blank-schema", new SchemaId(schemaValue!)));

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void Add_NonPositiveSchemaVersion_ReturnsValidationFailed(int schemaVersion)
    {
        IntentBuffer buffer = new("proc.a", 0);

        Result<Unit> result = buffer.Add(Command(1, "bad-version", schemaVersion: schemaVersion));

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Fact]
    public void Freeze_EmptyBuffer_ReturnsEmptyList()
    {
        IntentBuffer buffer = new("proc.a", 0);

        IReadOnlyList<ICommand> frozen = buffer.Freeze();

        Assert.Empty(frozen);
    }

    [Fact]
    public void Freeze_MultipleCommands_PreservesAdditionOrder()
    {
        IntentBuffer buffer = new("proc.a", 0);
        TestCommand first = Command(1, "first");
        TestCommand second = Command(2, "second");
        TestCommand third = Command(3, "third");
        buffer.Add(first);
        buffer.Add(second);
        buffer.Add(third);

        IReadOnlyList<ICommand> frozen = buffer.Freeze();

        Assert.Equal(new ICommand[] { first, second, third }, frozen.ToArray());
    }

    [Fact]
    public void Freeze_ReturnedList_IsReadOnly()
    {
        IntentBuffer buffer = new("proc.a", 0);
        buffer.Add(Command(1, "first"));

        IReadOnlyList<ICommand> frozen = buffer.Freeze();
        IList<ICommand> mutableView = Assert.IsAssignableFrom<IList<ICommand>>(frozen);

        Assert.Throws<NotSupportedException>(() => mutableView[0] = Command(2, "replacement"));
    }

    [Fact]
    public void Freeze_RepeatedCall_ThrowsInvalidOperationException()
    {
        IntentBuffer buffer = new("proc.a", 0);
        buffer.Add(Command(1, "first"));
        buffer.Freeze();

        Assert.Throws<InvalidOperationException>(() => buffer.Freeze());
    }

    [Fact]
    public void Add_AfterFreeze_ReturnsInvalidStateAndKeepsFrozenCount()
    {
        IntentBuffer buffer = new("proc.a", 0);
        buffer.Add(Command(1, "first"));
        buffer.Freeze();

        Result<Unit> result = buffer.Add(Command(2, "second"));

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.InvalidState, result.Error.Code);
        Assert.Equal(1, buffer.Count);
    }

    [Fact]
    public void Add_AfterFreezeWithInvalidCommand_ReturnsInvalidState()
    {
        IntentBuffer buffer = new("proc.a", 0);
        buffer.Freeze();

        Result<Unit> result = buffer.Add(null!);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.InvalidState, result.Error.Code);
    }

    private static TestCommand Command(
        ulong low,
        string tag,
        SchemaId? schema = null,
        int schemaVersion = 1)
    {
        return new TestCommand(new CommandId(new StableId(1, low)), schema ?? CommandSchema, schemaVersion, tag);
    }

    private sealed record TestCommand(
        CommandId Id,
        SchemaId Schema,
        int SchemaVersion,
        string Tag) : ICommand;
}
