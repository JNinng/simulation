using Gsr.Abstractions.Results;
using Gsr.Persistence.Contracts;
using Xunit;

namespace Gsr.Persistence.UnitTests.Contracts;

public sealed class SnapshotParticipantRegistryTests
{
    [Fact]
    public void Register_ValidParticipant_ReturnsSuccess()
    {
        SnapshotParticipantRegistry registry = new();

        Result<Unit> result = registry.Register(new StubParticipant("gsr.test.participant", 0));

        Assert.True(result.IsSuccess);
        Assert.Equal(Unit.Value, result.Value);
    }

    [Fact]
    public void Register_ZeroCaptureOrder_ReturnsSuccess()
    {
        SnapshotParticipantRegistry registry = new();

        Result<Unit> result = registry.Register(new StubParticipant("gsr.test.participant", 0));

        Assert.True(result.IsSuccess);
    }

    [Fact]
    public void Register_NullParticipant_ReturnsInvalidArgument()
    {
        SnapshotParticipantRegistry registry = new();

        Result<Unit> result = registry.Register(null!);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.InvalidArgument, result.Error.Code);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Register_BlankParticipantId_ReturnsValidationFailed(string? participantId)
    {
        SnapshotParticipantRegistry registry = new();
        StubParticipant participant = new(participantId!, 0);

        Result<Unit> result = registry.Register(participant);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(-42)]
    public void Register_NegativeCaptureOrder_ReturnsValidationFailed(int captureOrder)
    {
        SnapshotParticipantRegistry registry = new();
        StubParticipant participant = new("gsr.test.participant", captureOrder);

        Result<Unit> result = registry.Register(participant);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Fact]
    public void Register_DuplicateParticipantId_ReturnsDuplicateIdentity()
    {
        SnapshotParticipantRegistry registry = new();
        registry.Register(new StubParticipant("gsr.test.participant", 0));

        Result<Unit> result = registry.Register(new StubParticipant("gsr.test.participant", 1));

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.DuplicateIdentity, result.Error.Code);
    }

    [Fact]
    public void Register_SameParticipantTwice_ReturnsDuplicateIdentity()
    {
        SnapshotParticipantRegistry registry = new();
        StubParticipant participant = new("gsr.test.participant", 0);
        registry.Register(participant);

        Result<Unit> result = registry.Register(participant);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.DuplicateIdentity, result.Error.Code);
    }

    [Fact]
    public void EnumerateOrdered_EmptyRegistry_ReturnsEmptyList()
    {
        SnapshotParticipantRegistry registry = new();

        IReadOnlyList<ISnapshotParticipant> ordered = registry.EnumerateOrdered();

        Assert.Empty(ordered);
    }

    [Fact]
    public void EnumerateOrdered_RegisteredOutOfOrder_ReturnsSortedByCaptureOrder()
    {
        SnapshotParticipantRegistry registry = new();
        StubParticipant last = new("gsr.test.last", 20);
        StubParticipant first = new("gsr.test.first", 10);
        StubParticipant middle = new("gsr.test.middle", 15);
        registry.Register(last);
        registry.Register(first);
        registry.Register(middle);

        IReadOnlyList<ISnapshotParticipant> ordered = registry.EnumerateOrdered();

        Assert.Equal(
            new[] { "gsr.test.first", "gsr.test.middle", "gsr.test.last" },
            ordered.Select(participant => participant.ParticipantId).ToArray());
    }

    [Fact]
    public void EnumerateOrdered_SameCaptureOrder_ReturnsSortedByParticipantIdOrdinal()
    {
        SnapshotParticipantRegistry registry = new();
        registry.Register(new StubParticipant("b", 5));
        registry.Register(new StubParticipant("a", 5));
        registry.Register(new StubParticipant("A", 5));

        IReadOnlyList<ISnapshotParticipant> ordered = registry.EnumerateOrdered();

        Assert.Equal(
            new[] { "A", "a", "b" },
            ordered.Select(participant => participant.ParticipantId).ToArray());
    }

    [Fact]
    public void EnumerateOrdered_DifferentRegistrationOrders_ReturnsSameOrder()
    {
        SnapshotParticipantRegistry firstRegistry = new();
        firstRegistry.Register(new StubParticipant("gsr.test.b", 2));
        firstRegistry.Register(new StubParticipant("gsr.test.a", 1));
        firstRegistry.Register(new StubParticipant("gsr.test.c", 2));

        SnapshotParticipantRegistry secondRegistry = new();
        secondRegistry.Register(new StubParticipant("gsr.test.c", 2));
        secondRegistry.Register(new StubParticipant("gsr.test.a", 1));
        secondRegistry.Register(new StubParticipant("gsr.test.b", 2));

        string[] firstOrder = firstRegistry
            .EnumerateOrdered()
            .Select(participant => participant.ParticipantId)
            .ToArray();
        string[] secondOrder = secondRegistry
            .EnumerateOrdered()
            .Select(participant => participant.ParticipantId)
            .ToArray();

        Assert.Equal(firstOrder, secondOrder);
    }

    [Fact]
    public void EnumerateOrdered_AfterFailedDuplicateRegistration_KeepsOriginalRegistration()
    {
        SnapshotParticipantRegistry registry = new();
        StubParticipant original = new("gsr.test.participant", 5);
        registry.Register(original);
        registry.Register(new StubParticipant("gsr.test.participant", 1));

        IReadOnlyList<ISnapshotParticipant> ordered = registry.EnumerateOrdered();

        ISnapshotParticipant registered = Assert.Single(ordered);
        Assert.Same(original, registered);
        Assert.Equal(5, registered.CaptureOrder);
    }

    [Fact]
    public void EnumerateOrdered_LaterRegistration_DoesNotMutatePreviousSnapshot()
    {
        SnapshotParticipantRegistry registry = new();
        registry.Register(new StubParticipant("gsr.test.first", 0));
        IReadOnlyList<ISnapshotParticipant> snapshot = registry.EnumerateOrdered();

        registry.Register(new StubParticipant("gsr.test.second", 1));

        Assert.Single(snapshot);
    }

    [Fact]
    public void EnumerateOrdered_ReturnedList_IsReadOnly()
    {
        SnapshotParticipantRegistry registry = new();
        registry.Register(new StubParticipant("gsr.test.participant", 0));

        IReadOnlyList<ISnapshotParticipant> ordered = registry.EnumerateOrdered();

        Assert.IsNotType<List<ISnapshotParticipant>>(ordered);
    }

    private sealed class StubParticipant : ISnapshotParticipant
    {
        public StubParticipant(string participantId, int captureOrder)
        {
            ParticipantId = participantId;
            CaptureOrder = captureOrder;
        }

        public string ParticipantId { get; }

        public int CaptureOrder { get; }

        public IReadOnlyList<SnapshotChunk> Capture(in SnapshotContext context)
        {
            return Array.Empty<SnapshotChunk>();
        }

        public Result<Unit> RestorePrimary(
            in SnapshotContext context,
            IReadOnlyList<SnapshotChunk> chunks,
            IRestoreIdentityDirectory identities)
        {
            return Result<Unit>.Success(Unit.Value);
        }

        public Result<Unit> RestoreReferences(in SnapshotContext context, IRestoreIdentityDirectory identities)
        {
            return Result<Unit>.Success(Unit.Value);
        }

        public Result<Unit> ValidateRestored(in SnapshotContext context)
        {
            return Result<Unit>.Success(Unit.Value);
        }
    }
}
