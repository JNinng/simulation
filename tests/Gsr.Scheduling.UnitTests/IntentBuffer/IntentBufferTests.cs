using Gsr.Abstractions.Commands;
using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Results;
using Gsr.Abstractions.Serialization;
using Gsr.Scheduling.Contracts;
using Xunit;

namespace Gsr.Scheduling.UnitTests.IntentBuffers;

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

        Result<Unit> result = buffer.Add(Command(1));

        Assert.True(result.IsSuccess);
        Assert.Equal(Unit.Value, result.Value);
        Assert.Equal(1, buffer.Count);
    }

    [Fact]
    public void Add_ThroughProposalSink_AcceptsTypedProposal()
    {
        IntentBuffer buffer = new("proc.a", 0);
        ICommandProposalSink sink = buffer;

        Result<Unit> result = sink.Add(Command(1));

        Assert.True(result.IsSuccess);
        Assert.Equal(1, buffer.Count);
    }

    [Fact]
    public void Add_NullCommand_ReturnsInvalidArgumentAndKeepsCount()
    {
        IntentBuffer buffer = new("proc.a", 0);

        Result<Unit> result = buffer.Add(null!);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.InvalidArgument, result.Error.Code);
        Assert.False(string.IsNullOrWhiteSpace(result.Error.Message));
        Assert.Equal(0, buffer.Count);
    }

    [Fact]
    public void Add_EmptyCommandId_ReturnsValidationFailedAndKeepsCount()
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
    public void Add_BlankSchema_ReturnsValidationFailedAndKeepsCount(string? schemaValue)
    {
        IntentBuffer buffer = new("proc.a", 0);

        Result<Unit> result = buffer.Add(Command(1, new SchemaId(schemaValue!)));

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
        Assert.Equal(0, buffer.Count);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void Add_NonPositiveSchemaVersion_ReturnsValidationFailedAndKeepsCount(int schemaVersion)
    {
        IntentBuffer buffer = new("proc.a", 0);

        Result<Unit> result = buffer.Add(Command(1, schemaVersion: schemaVersion));

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
        Assert.Equal(0, buffer.Count);
    }

    [Fact]
    public void Freeze_EmptyBuffer_ReturnsEmptyReadOnlySnapshot()
    {
        IntentBuffer buffer = new("proc.a", 0);

        IReadOnlyList<ICommand> frozen = buffer.Freeze();

        Assert.Empty(frozen);
        IList<ICommand> mutableView = Assert.IsAssignableFrom<IList<ICommand>>(frozen);
        Assert.True(mutableView.IsReadOnly);
    }

    [Fact]
    public void Freeze_MultipleCommands_PreservesAdditionOrderAsLocalSequence()
    {
        IntentBuffer buffer = new("proc.a", 0);
        TestCommand first = Command(1, tag: "first");
        TestCommand second = Command(2, tag: "second");
        TestCommand third = Command(3, tag: "third");
        Assert.True(buffer.Add(first).IsSuccess);
        Assert.True(buffer.Add(second).IsSuccess);
        Assert.True(buffer.Add(third).IsSuccess);

        IReadOnlyList<ICommand> frozen = buffer.Freeze();

        Assert.Equal(new ICommand[] { first, second, third }, frozen.ToArray());
    }

    [Fact]
    public void Freeze_AfterRejectedProposals_IndexesAcceptedCommandsContiguously()
    {
        IntentBuffer buffer = new("proc.a", 0);
        TestCommand first = Command(1, tag: "first");
        TestCommand second = Command(2, tag: "second");
        TestCommand third = Command(3, tag: "third");
        Assert.True(buffer.Add(first).IsSuccess);
        Assert.False(buffer.Add(null!).IsSuccess);
        Assert.False(buffer.Add(new TestCommand(default, CommandSchema, 1, "invalid")).IsSuccess);
        Assert.True(buffer.Add(second).IsSuccess);
        Assert.False(buffer.Add(Command(4, schemaVersion: 0)).IsSuccess);
        Assert.True(buffer.Add(third).IsSuccess);

        IReadOnlyList<ICommand> frozen = buffer.Freeze();

        Assert.Equal(new ICommand[] { first, second, third }, frozen.ToArray());
    }

    [Fact]
    public void Freeze_ReturnedList_IsReadOnly()
    {
        IntentBuffer buffer = new("proc.a", 0);
        ExpectSuccess(buffer.Add(Command(1)));

        IReadOnlyList<ICommand> frozen = buffer.Freeze();
        IList<ICommand> mutableView = Assert.IsAssignableFrom<IList<ICommand>>(frozen);

        Assert.Throws<NotSupportedException>(() => mutableView[0] = Command(2));
    }

    [Fact]
    public void Freeze_RepeatedCall_ThrowsInvalidOperationException()
    {
        IntentBuffer buffer = new("proc.a", 0);
        ExpectSuccess(buffer.Add(Command(1)));
        buffer.Freeze();

        Assert.Throws<InvalidOperationException>(() => buffer.Freeze());
    }

    [Fact]
    public void Add_AfterFreeze_ReturnsInvalidStateAndKeepsSnapshotImmutable()
    {
        IntentBuffer buffer = new("proc.a", 0);
        TestCommand original = Command(1);
        ExpectSuccess(buffer.Add(original));
        IReadOnlyList<ICommand> frozen = buffer.Freeze();

        Result<Unit> result = buffer.Add(Command(2));

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.InvalidState, result.Error.Code);
        Assert.Equal(1, buffer.Count);
        Assert.Single(frozen);
        Assert.Same(original, frozen[0]);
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

    [Fact]
    public void Add_ParallelWriters_AcceptsEveryCommandOnceAndFreezesSnapshot()
    {
        IntentBuffer buffer = new("proc.parallel", 0);
        const int commandCount = 64;
        Result<Unit>[] results = new Result<Unit>[commandCount];
        TestCommand[] commands = new TestCommand[commandCount];
        for (int index = 0; index < commandCount; index++)
        {
            commands[index] = Command((ulong)(index + 1), tag: "parallel");
        }

        Parallel.For(
            0,
            commandCount,
            index => results[index] = buffer.Add(commands[index]));

        Assert.All(results, result => Assert.True(result.IsSuccess));
        Assert.Equal(commandCount, buffer.Count);
        IReadOnlyList<ICommand> frozen = buffer.Freeze();
        Assert.Equal(commandCount, frozen.Count);
        Assert.Equal(
            commands.Select(command => command.Id).OrderBy(id => id).ToArray(),
            frozen.Select(command => command.Id).OrderBy(id => id).ToArray());
    }

    [Fact]
    public void Add_ParallelWritersAfterFreeze_AllReturnInvalidStateAndKeepCount()
    {
        IntentBuffer buffer = new("proc.parallel", 0);
        ExpectSuccess(buffer.Add(Command(1)));
        IReadOnlyList<ICommand> frozen = buffer.Freeze();
        const int commandCount = 32;
        Result<Unit>[] results = new Result<Unit>[commandCount];

        Parallel.For(
            0,
            commandCount,
            index => results[index] = buffer.Add(Command((ulong)(index + 2), tag: "late")));

        Assert.All(results, result =>
        {
            Assert.False(result.IsSuccess);
            Assert.Equal(ErrorCode.InvalidState, result.Error.Code);
        });
        Assert.Equal(1, buffer.Count);
        Assert.Single(frozen);
    }

    [Fact]
    public void Freeze_ParallelCalls_AllowsSingleSnapshotAndRejectsOthers()
    {
        IntentBuffer buffer = new("proc.parallel", 0);
        ExpectSuccess(buffer.Add(Command(1)));
        const int callerCount = 8;
        int successCount = 0;
        int failureCount = 0;

        Parallel.For(
            0,
            callerCount,
            _ =>
            {
                try
                {
                    IReadOnlyList<ICommand> snapshot = buffer.Freeze();
                    Assert.Single(snapshot);
                    Interlocked.Increment(ref successCount);
                }
                catch (InvalidOperationException)
                {
                    Interlocked.Increment(ref failureCount);
                }
            });

        Assert.Equal(1, successCount);
        Assert.Equal(callerCount - 1, failureCount);
    }

    [Fact]
    public async Task AddAndFreeze_ConcurrentCalls_PreserveConsistentSnapshotAccounting()
    {
        IntentBuffer buffer = new("proc.parallel", 0);
        const int commandCount = 64;
        int acceptedCount = 0;
        int rejectedCount = 0;
        IReadOnlyList<ICommand>? frozen = null;

        Task freezeTask = Task.Run(() => frozen = buffer.Freeze());
        Task[] addTasks = Enumerable.Range(0, commandCount)
            .Select(index => Task.Run(() =>
            {
                Result<Unit> result = buffer.Add(Command((ulong)(index + 1), tag: "mixed"));
                if (result.IsSuccess)
                {
                    Interlocked.Increment(ref acceptedCount);
                }
                else
                {
                    Assert.Equal(ErrorCode.InvalidState, result.Error.Code);
                    Interlocked.Increment(ref rejectedCount);
                }
            }))
            .ToArray();

        await Task.WhenAll(addTasks.Append(freezeTask).ToArray());

        IReadOnlyList<ICommand> snapshot = frozen!;
        Assert.Equal(acceptedCount, snapshot.Count);
        Assert.Equal(commandCount - acceptedCount, rejectedCount);
        Assert.Equal(snapshot.Count, buffer.Count);
    }

    [Fact]
    public void Freeze_MoreCommandsThanInitialCapacity_PreservesAdditionOrderAsLocalSequence()
    {
        IntentBuffer buffer = new("proc.a", 0);
        const int commandCount = 40;
        ICommand[] commands = new ICommand[commandCount];
        for (int index = 0; index < commandCount; index++)
        {
            commands[index] = Command((ulong)(index + 1), tag: "bulk");
            ExpectSuccess(buffer.Add(commands[index]));
        }

        IReadOnlyList<ICommand> frozen = buffer.Freeze();

        Assert.Equal(commands, frozen.ToArray());
    }

    [Fact]
    public void Freeze_NonEmptySnapshot_ReportsReadOnly()
    {
        IntentBuffer buffer = new("proc.a", 0);
        ExpectSuccess(buffer.Add(Command(1)));

        IList<ICommand> snapshot = Assert.IsAssignableFrom<IList<ICommand>>(buffer.Freeze());

        Assert.True(snapshot.IsReadOnly);
    }

    [Theory]
    [InlineData("add")]
    [InlineData("clear")]
    [InlineData("insert")]
    [InlineData("remove")]
    [InlineData("removeAt")]
    [InlineData("replace")]
    public void Freeze_SnapshotListMutation_ThrowsNotSupportedException(string mutation)
    {
        IntentBuffer buffer = new("proc.a", 0);
        ExpectSuccess(buffer.Add(Command(1)));
        IList<ICommand> snapshot = Assert.IsAssignableFrom<IList<ICommand>>(buffer.Freeze());

        Assert.Throws<NotSupportedException>(() => ApplyMutation(snapshot, mutation));
    }

    [Fact]
    public void Freeze_SnapshotIndexOf_ReturnsLocalSequenceOfAcceptedCommand()
    {
        IntentBuffer buffer = new("proc.a", 0);
        TestCommand first = Command(1);
        TestCommand second = Command(2);
        ExpectSuccess(buffer.Add(first));
        Assert.False(buffer.Add(null!).IsSuccess);
        ExpectSuccess(buffer.Add(second));
        IList<ICommand> snapshot = Assert.IsAssignableFrom<IList<ICommand>>(buffer.Freeze());

        Assert.Equal(1, snapshot.IndexOf(second));
    }

    [Fact]
    public void Freeze_SnapshotContains_RecognizesAcceptedCommand()
    {
        IntentBuffer buffer = new("proc.a", 0);
        TestCommand first = Command(1);
        ExpectSuccess(buffer.Add(first));
        IList<ICommand> snapshot = Assert.IsAssignableFrom<IList<ICommand>>(buffer.Freeze());

        Assert.True(snapshot.Contains(first));
    }

    [Fact]
    public void Freeze_SnapshotContains_RejectsCommandNeverAccepted()
    {
        IntentBuffer buffer = new("proc.a", 0);
        ExpectSuccess(buffer.Add(Command(1)));
        IList<ICommand> snapshot = Assert.IsAssignableFrom<IList<ICommand>>(buffer.Freeze());

        Assert.False(snapshot.Contains(Command(2)));
    }

    [Fact]
    public void Freeze_SnapshotCopyTo_CopiesAcceptedCommandsAtTargetIndex()
    {
        IntentBuffer buffer = new("proc.a", 0);
        TestCommand first = Command(1);
        TestCommand second = Command(2);
        ExpectSuccess(buffer.Add(first));
        ExpectSuccess(buffer.Add(second));
        IList<ICommand> snapshot = Assert.IsAssignableFrom<IList<ICommand>>(buffer.Freeze());
        ICommand[] copy = new ICommand[4];

        snapshot.CopyTo(copy, 1);

        Assert.Equal(new ICommand?[] { null, first, second, null }, copy);
    }

    private static void ApplyMutation(IList<ICommand> snapshot, string mutation)
    {
        switch (mutation)
        {
            case "add":
                snapshot.Add(Command(2));
                break;
            case "clear":
                snapshot.Clear();
                break;
            case "insert":
                snapshot.Insert(0, Command(2));
                break;
            case "remove":
                snapshot.Remove(Command(1));
                break;
            case "removeAt":
                snapshot.RemoveAt(0);
                break;
            default:
                snapshot[0] = Command(2);
                break;
        }
    }

    private static TestCommand Command(
        ulong low,
        SchemaId? schema = null,
        int schemaVersion = 1,
        string tag = "command")
    {
        return new TestCommand(
            new CommandId(new StableId(1, low)),
            schema ?? CommandSchema,
            schemaVersion,
            tag);
    }

    private static void ExpectSuccess(Result<Unit> result)
    {
        Assert.True(result.IsSuccess, result.Error.Message);
    }

    private sealed record TestCommand(
        CommandId Id,
        SchemaId Schema,
        int SchemaVersion,
        string Tag) : ICommand;
}
