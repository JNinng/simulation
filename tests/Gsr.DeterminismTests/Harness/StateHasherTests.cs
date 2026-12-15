using System.Text;
using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Serialization;
using Xunit;

namespace Gsr.DeterminismTests.Harness;

public sealed class StateHasherTests
{
    private static readonly WorldId World = new(0x0102, 0x0304);
    private static readonly SchemaId EntitySchema = new("gsr.test.entity");
    private static readonly ObjectKindId EntityKind = ObjectKindId.Create("gsr.test.entity-kind").Value;
    private static readonly StableId EntityOne = new(1, 10);
    private static readonly StableId EntityTwo = new(1, 20);

    [Fact]
    public void HashState_FieldsInDifferentInsertionOrder_ProducesEqualHashAndCanonicalOrder()
    {
        CanonicalStateField first = Field(EntitySchema, EntityOne, 3, 7);
        CanonicalStateField second = Field(EntitySchema, EntityTwo, 5, 11);
        CanonicalStateField global = new(
            new SchemaId("gsr.test.global"),
            1,
            new StableId(0, 1),
            Encoding.UTF8.GetBytes("global"));
        StateDescriptor forward = new(World, 4, new[] { global, first, second });
        StateDescriptor reverse = new(World, 4, new[] { second, global, first });

        StateHashResult firstResult = StateHasher.HashState(forward);
        StateHashResult secondResult = StateHasher.HashState(reverse);

        Assert.Equal(firstResult.Hash, secondResult.Hash);
        Assert.Equal(firstResult.Hash.CanonicalText, secondResult.Hash.CanonicalText);
        Assert.StartsWith("sha256:", firstResult.Hash.CanonicalText, StringComparison.Ordinal);
        Assert.Equal(64, firstResult.Hash.Hex.Length);
        Assert.Equal(
            new[]
            {
                "gsr.test.entity",
                "gsr.test.entity",
                "gsr.test.global",
            },
            forward.Fields.Select(field => field.Schema.Value).ToArray());
        Assert.Equal(EntityOne, forward.Fields[0].StableId);
        Assert.Equal(EntityTwo, forward.Fields[1].StableId);
    }

    [Fact]
    public void HashState_RepeatedCallsAndCanonicalPayloadCopy_ProduceIdenticalHash()
    {
        byte[] payload = [1, 2, 3, 4];
        CanonicalStateField field = new(EntitySchema, 1, EntityOne, new ReadOnlyMemory<byte>(payload));
        StateDescriptor descriptor = new(World, 9, new[] { field });
        StateHash first = StateHasher.Compute(descriptor);
        byte[] mutated = payload.ToArray();
        Array.Fill(mutated, (byte)0xFF);

        StateHash second = StateHasher.Compute(new StateDescriptor(
            World,
            9,
            new[] { new CanonicalStateField(EntitySchema, 1, EntityOne, new ReadOnlyMemory<byte>(mutated)) }));

        Assert.Equal(first, StateHasher.Compute(descriptor));
        Assert.NotEqual(first, second);
        Assert.Equal(new byte[] { 1, 2, 3, 4 }, field.Payload.ToArray());
        Assert.Equal("sha256:" + first.Hex, first.CanonicalText);
        Assert.Equal(first, StateHash.Parse(first.CanonicalText));
    }

    [Fact]
    public void ComputeCanonicalBytes_SchemaAndVersion_ArePartOfHashDomain()
    {
        byte[] payload = Encoding.UTF8.GetBytes("canonical-state");
        StateHash sameFirst = StateHasher.ComputeCanonicalBytes(EntitySchema, 1, new ReadOnlyMemory<byte>(payload));
        StateHash sameSecond = StateHasher.ComputeCanonicalBytes(EntitySchema, 1, new ReadOnlyMemory<byte>(payload));
        StateHash differentVersion = StateHasher.ComputeCanonicalBytes(
            EntitySchema,
            2,
            new ReadOnlyMemory<byte>(payload));
        StateHash differentSchema = StateHasher.ComputeCanonicalBytes(
            new SchemaId("gsr.test.other"),
            1,
            new ReadOnlyMemory<byte>(payload));

        Assert.Equal(sameFirst, sameSecond);
        Assert.NotEqual(sameFirst, differentVersion);
        Assert.NotEqual(sameFirst, differentSchema);
        Assert.StartsWith("sha256:", sameFirst.CanonicalText, StringComparison.Ordinal);
    }

    [Fact]
    public void HashState_DifferentWorldTickOrEntityPayload_ChangesHash()
    {
        StateDescriptor baseline = new(World, 1, new[] { Field(EntitySchema, EntityOne, 1, 1) });
        StateHash baselineHash = StateHasher.Compute(baseline);

        Assert.NotEqual(baselineHash, StateHasher.Compute(new StateDescriptor(World, 2, baseline.Fields)));
        Assert.NotEqual(
            baselineHash,
            StateHasher.Compute(new StateDescriptor(new WorldId(9, 9), 1, baseline.Fields)));
        Assert.NotEqual(
            baselineHash,
            StateHasher.Compute(new StateDescriptor(World, 1, new[] { Field(EntitySchema, EntityOne, 1, 2) })));
    }

    [Fact]
    public void Compare_ChangedEntityField_ReportsEarliestTickSchemaAndObjectRef()
    {
        TickStateRecord tickOneExpected = Record(1, Field(EntitySchema, EntityOne, 1, 1));
        TickStateRecord tickOneActual = Record(1, Field(EntitySchema, EntityOne, 1, 1));
        TickStateRecord tickTwoExpected = Record(
            2,
            Field(EntitySchema, EntityOne, 2, 20),
            Field(EntitySchema, EntityTwo, 1, 30));
        TickStateRecord tickTwoActual = Record(
            2,
            Field(EntitySchema, EntityOne, 2, 21),
            Field(EntitySchema, EntityTwo, 1, 30));
        StateTrajectory expected = new(World, new[] { tickOneExpected, tickTwoExpected });
        StateTrajectory actual = new(World, new[] { tickOneActual, tickTwoActual });

        TrajectoryDiff diff = StateHasher.Compare(expected, actual);

        Assert.False(diff.IsEquivalent);
        Assert.Equal(2, diff.EarliestDivergenceTick);
        Assert.Equal(tickTwoExpected.Hash, diff.ExpectedHash);
        Assert.Equal(tickTwoActual.Hash, diff.ActualHash);
        StateFieldDifference difference = Assert.Single(diff.FieldDifferences);
        Assert.Equal(EntitySchema, difference.Schema);
        Assert.Equal(StateFieldDifferenceKind.Changed, difference.Kind);
        Assert.Equal(EntityOne, difference.StableId);
        Assert.NotNull(difference.ObjectRef);
        Assert.Equal(EntityOne, difference.ObjectRef!.Value.Id);
        Assert.Equal(EntityKind, difference.ObjectRef!.Value.Kind);
        Assert.Contains(EntitySchema.Value, diff.Summary, StringComparison.Ordinal);
        Assert.Contains("gsr.test.entity-kind", diff.Summary, StringComparison.Ordinal);
    }

    [Fact]
    public void Compare_EarliestDifferingTick_SelectsFirstDivergence()
    {
        TickStateRecord expectedFirst = Record(1, Field(EntitySchema, EntityOne, 1, 1));
        TickStateRecord actualFirst = Record(1, Field(EntitySchema, EntityOne, 1, 5));
        TickStateRecord expectedSecond = Record(2, Field(EntitySchema, EntityOne, 2, 2));
        TickStateRecord actualSecond = Record(2, Field(EntitySchema, EntityOne, 2, 9));
        TrajectoryDiff diff = StateHasher.Compare(
            new StateTrajectory(World, new[] { expectedFirst, expectedSecond }),
            new StateTrajectory(World, new[] { actualFirst, actualSecond }));

        Assert.False(diff.IsEquivalent);
        Assert.Equal(1, diff.EarliestDivergenceTick);
        Assert.Equal(expectedFirst.Hash, diff.ExpectedHash);
        Assert.Single(diff.FieldDifferences);
        Assert.Equal(EntityOne, diff.FieldDifferences[0].StableId);
    }

    [Fact]
    public void Compare_MissingOrExtraTick_ReportsEarliestTickAndNullActualOrExpectedHash()
    {
        TickStateRecord tickOne = Record(1, Field(EntitySchema, EntityOne, 1, 1));
        TickStateRecord tickTwo = Record(2, Field(EntitySchema, EntityOne, 2, 2));
        TrajectoryDiff missing = StateHasher.Compare(
            new StateTrajectory(World, new[] { tickOne, tickTwo }),
            new StateTrajectory(World, new[] { tickOne }));
        TrajectoryDiff extra = StateHasher.Compare(
            new StateTrajectory(World, new[] { tickOne }),
            new StateTrajectory(World, new[] { tickOne, tickTwo }));

        Assert.False(missing.IsEquivalent);
        Assert.Equal(2, missing.EarliestDivergenceTick);
        Assert.Equal(tickTwo.Hash, missing.ExpectedHash);
        Assert.Null(missing.ActualHash);
        Assert.Contains(
            missing.FieldDifferences,
            difference => difference.Kind == StateFieldDifferenceKind.MissingInActual);

        Assert.False(extra.IsEquivalent);
        Assert.Equal(2, extra.EarliestDivergenceTick);
        Assert.Null(extra.ExpectedHash);
        Assert.Equal(tickTwo.Hash, extra.ActualHash);
        Assert.Contains(
            extra.FieldDifferences,
            difference => difference.Kind == StateFieldDifferenceKind.MissingInExpected);
    }

    [Fact]
    public void Compare_EquivalentTrajectories_ReturnsEquivalentDiffAndSameOverallHash()
    {
        StateTrajectory first = new(
            World,
            new[] { Record(1, Field(EntitySchema, EntityOne, 1, 1)), Record(2, Field(EntitySchema, EntityOne, 2, 3)) });
        StateTrajectory second = new(
            World,
            new[] { Record(1, Field(EntitySchema, EntityOne, 1, 1)), Record(2, Field(EntitySchema, EntityOne, 2, 3)) });

        TrajectoryDiff diff = StateHasher.Compare(first, second);

        Assert.True(diff.IsEquivalent);
        Assert.Null(diff.EarliestDivergenceTick);
        Assert.Null(diff.ExpectedHash);
        Assert.Null(diff.ActualHash);
        Assert.Empty(diff.FieldDifferences);
        Assert.Equal(first.ComputeOverallHash(), second.ComputeOverallHash());
        Assert.Equal(first.ComputeOverallHash(), StateHasher.Chain(new[] { first.Ticks[0].Hash, first.Ticks[1].Hash }));
    }

    [Fact]
    public void StateDescriptor_DuplicateFieldIdentity_ThrowsArgumentException()
    {
        Assert.Throws<ArgumentException>(() => new StateDescriptor(
            World,
            1,
            new[] { Field(EntitySchema, EntityOne, 1, 1), Field(EntitySchema, EntityOne, 1, 2) }));
    }

    private static CanonicalStateField Field(
        SchemaId schema,
        StableId stableId,
        long counter,
        long digest)
    {
        byte[] payload = Encoding.UTF8.GetBytes(
            counter.ToString(System.Globalization.CultureInfo.InvariantCulture) + ":" +
            digest.ToString(System.Globalization.CultureInfo.InvariantCulture));
        ObjectRef reference = ObjectRef.Create(World, EntityKind, stableId).Value;
        return new CanonicalStateField(schema, 1, stableId, reference, new ReadOnlyMemory<byte>(payload));
    }

    private static TickStateRecord Record(long tick, params CanonicalStateField[] fields)
    {
        StateDescriptor descriptor = new(World, tick, fields);
        StateHashResult result = StateHasher.HashState(descriptor);
        return new TickStateRecord(tick, World, result.Hash, result.Fields);
    }
}
