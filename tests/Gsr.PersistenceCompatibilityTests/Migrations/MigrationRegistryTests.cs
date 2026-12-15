using Gsr.Abstractions.Results;
using Gsr.Abstractions.Serialization;
using Gsr.Persistence.Contracts;
using Gsr.Persistence.Json;
using Gsr.Persistence.Runtime;
using Xunit;
using static Gsr.PersistenceCompatibilityTests.Migrations.CompatibilityTestSupport;

namespace Gsr.PersistenceCompatibilityTests.Migrations;

public sealed class MigrationRegistryTests
{
    [Fact]
    public void Migrate_WeatherV1Fixture_MatchesGoldenV3PayloadAndChecksums()
    {
        MigrationRegistry registry = CreateWeatherRegistry();

        Result<MigratedPayload> result = registry.Migrate(
            WeatherSchema,
            1,
            new ReadOnlyMemory<byte>(Bytes(WeatherV1Hex)));

        Assert.True(result.IsSuccess);
        MigratedPayload migrated = result.Value;
        Assert.Equal(WeatherSchema, migrated.Schema);
        Assert.Equal(1, migrated.OriginalVersion);
        Assert.Equal(3, migrated.TargetVersion);
        Assert.Equal(WeatherV3Hex, HexOf(migrated.Payload.Span));
        Assert.Equal(WeatherV1Checksum, migrated.OriginalChecksum);
        Assert.Equal(WeatherV3Checksum, migrated.TargetChecksum);
        Assert.Equal(2, migrated.AppliedStepCount);
    }

    [Fact]
    public void Migrate_WeatherV2Fixture_MatchesGoldenV3PayloadAndChecksum()
    {
        MigrationRegistry registry = CreateWeatherRegistry();

        Result<MigratedPayload> result = registry.Migrate(
            WeatherSchema,
            2,
            new ReadOnlyMemory<byte>(Bytes(WeatherV2Hex)));

        Assert.True(result.IsSuccess);
        Assert.Equal(2, result.Value.OriginalVersion);
        Assert.Equal(3, result.Value.TargetVersion);
        Assert.Equal(WeatherV3Hex, HexOf(result.Value.Payload.Span));
        Assert.Equal(WeatherV2Checksum, result.Value.OriginalChecksum);
        Assert.Equal(WeatherV3Checksum, result.Value.TargetChecksum);
        Assert.Equal(1, result.Value.AppliedStepCount);
    }

    [Fact]
    public void Migrate_EconomyV1Fixture_MatchesGoldenV3PayloadAndChecksums()
    {
        MigrationRegistry registry = CreateEconomyRegistry();

        Result<MigratedPayload> result = registry.Migrate(
            EconomySchema,
            1,
            new ReadOnlyMemory<byte>(Bytes(EconomyV1Hex)));

        Assert.True(result.IsSuccess);
        Assert.Equal(EconomyV3Hex, HexOf(result.Value.Payload.Span));
        Assert.Equal(EconomyV1Checksum, result.Value.OriginalChecksum);
        Assert.Equal(EconomyV3Checksum, result.Value.TargetChecksum);
        Assert.Equal(3, result.Value.TargetVersion);
        Assert.Equal(2, result.Value.AppliedStepCount);
    }

    [Fact]
    public void Migrate_MultiStepChain_InvokesStepsInAscendingOrderWithPreviousOutput()
    {
        DelegateMigrationStep first = new(
            WeatherSchema,
            1,
            2,
            input => Result<ReadOnlyMemory<byte>>.Success(new ReadOnlyMemory<byte>(Append(input, 0xA1))));
        DelegateMigrationStep second = new(
            WeatherSchema,
            2,
            3,
            input => Result<ReadOnlyMemory<byte>>.Success(new ReadOnlyMemory<byte>(Append(input, 0xB2))));
        MigrationRegistry registry = new();
        Assert.True(registry.Register(second).IsSuccess);
        Assert.True(registry.Register(first).IsSuccess);

        Result<MigratedPayload> result = registry.Migrate(
            WeatherSchema,
            1,
            new ReadOnlyMemory<byte>(Bytes(WeatherV1Hex)));

        Assert.True(result.IsSuccess);
        Assert.Equal(1, first.Calls);
        Assert.Equal(HexOf(Bytes(WeatherV1Hex)), HexOf(Assert.Single(first.Inputs)));
        Assert.Equal(1, second.Calls);
        Assert.Equal(HexOf(Bytes(WeatherV2Hex)), HexOf(Assert.Single(second.Inputs)));
        Assert.Equal(WeatherV3Hex, HexOf(result.Value.Payload.Span));
    }

    [Fact]
    public void Migrate_MultiStepChain_RecordsDiagnosticForEachStep()
    {
        MigrationRegistry registry = CreateWeatherRegistry();

        Result<MigratedPayload> result = registry.Migrate(
            WeatherSchema,
            1,
            new ReadOnlyMemory<byte>(Bytes(WeatherV1Hex)));

        Assert.True(result.IsSuccess);
        Assert.Equal(2, result.Value.Diagnostics.Count);
        MigrationStepDiagnostic first = result.Value.Diagnostics[0];
        Assert.Equal(0, first.StepIndex);
        Assert.Equal(WeatherSchema, first.Schema);
        Assert.Equal(1, first.FromVersion);
        Assert.Equal(2, first.ToVersion);
        Assert.Equal(WeatherV1Checksum, first.InputChecksum);
        Assert.Equal(WeatherV2Checksum, first.OutputChecksum);
        Assert.Equal(4, first.InputLength);
        Assert.Equal(5, first.OutputLength);
        MigrationStepDiagnostic second = result.Value.Diagnostics[1];
        Assert.Equal(1, second.StepIndex);
        Assert.Equal(WeatherSchema, second.Schema);
        Assert.Equal(2, second.FromVersion);
        Assert.Equal(3, second.ToVersion);
        Assert.Equal(WeatherV2Checksum, second.InputChecksum);
        Assert.Equal(WeatherV3Checksum, second.OutputChecksum);
        Assert.Equal(5, second.InputLength);
        Assert.Equal(6, second.OutputLength);
    }

    [Fact]
    public void Migrate_AtTargetVersion_ReturnsClonedPayloadWithoutInvokingSteps()
    {
        AppendMarkerStep step = new(WeatherSchema, 1, 2, 0xA1);
        MigrationRegistry registry = new();
        Assert.True(registry.Register(step).IsSuccess);
        byte[] input = Bytes(WeatherV2Hex);

        Result<MigratedPayload> result = registry.Migrate(
            WeatherSchema,
            2,
            new ReadOnlyMemory<byte>(input));

        Assert.True(result.IsSuccess);
        Assert.Equal(0, step.Calls);
        Assert.Equal(WeatherV2Hex, HexOf(result.Value.Payload.Span));
        Assert.Equal(WeatherV2Checksum, result.Value.OriginalChecksum);
        Assert.Equal(WeatherV2Checksum, result.Value.TargetChecksum);
        Assert.Equal(2, result.Value.OriginalVersion);
        Assert.Equal(2, result.Value.TargetVersion);
        Assert.Equal(0, result.Value.AppliedStepCount);
        Assert.Empty(result.Value.Diagnostics);
        Assert.Equal(WeatherV2Hex, HexOf(input));
        Array.Fill(input, (byte)0);
        Assert.Equal(WeatherV2Hex, HexOf(result.Value.Payload.Span));
    }

    [Fact]
    public void Migrate_DoesNotMutateInputBuffer()
    {
        MigrationRegistry registry = CreateWeatherRegistry();
        byte[] input = Bytes(WeatherV1Hex);
        byte[] snapshot = input.ToArray();

        _ = registry.Migrate(WeatherSchema, 1, new ReadOnlyMemory<byte>(input));

        Assert.Equal(HexOf(snapshot), HexOf(input));
    }

    [Fact]
    public void Migrate_RepeatedCalls_ReturnIdenticalPayloadChecksumsAndDiagnostics()
    {
        MigrationRegistry registry = CreateWeatherRegistry();

        Result<MigratedPayload> first = registry.Migrate(
            WeatherSchema,
            1,
            new ReadOnlyMemory<byte>(Bytes(WeatherV1Hex)));
        Result<MigratedPayload> second = registry.Migrate(
            WeatherSchema,
            1,
            new ReadOnlyMemory<byte>(Bytes(WeatherV1Hex)));

        Assert.True(first.IsSuccess);
        Assert.True(second.IsSuccess);
        Assert.Equal(first.Value.Payload.ToArray(), second.Value.Payload.ToArray());
        Assert.Equal(first.Value.OriginalChecksum, second.Value.OriginalChecksum);
        Assert.Equal(first.Value.TargetChecksum, second.Value.TargetChecksum);
        Assert.Equal(first.Value.AppliedStepCount, second.Value.AppliedStepCount);
        Assert.Equal(first.Value.Diagnostics, second.Value.Diagnostics);
    }

    [Fact]
    public void Migrate_SchemaIsolation_UsesOnlyStepsForRequestedSchema()
    {
        AppendMarkerStep weatherStep = new(WeatherSchema, 1, 2, 0xA1);
        AppendMarkerStep economyStep = new(EconomySchema, 1, 2, 0x10);
        MigrationRegistry registry = new();
        Assert.True(registry.Register(weatherStep).IsSuccess);
        Assert.True(registry.Register(economyStep).IsSuccess);

        Result<MigratedPayload> weather = registry.Migrate(
            WeatherSchema,
            1,
            new ReadOnlyMemory<byte>(Bytes(WeatherV1Hex)));

        Assert.True(weather.IsSuccess);
        Assert.Equal(1, weatherStep.Calls);
        Assert.Equal(0, economyStep.Calls);
        Assert.Equal("01020304A1", HexOf(weather.Value.Payload.Span));
        Result<MigratedPayload> economy = registry.Migrate(
            EconomySchema,
            1,
            new ReadOnlyMemory<byte>(Bytes(EconomyV1Hex)));
        Assert.True(economy.IsSuccess);
        Assert.Equal(1, economyStep.Calls);
        Assert.Equal("C0FFEE10", HexOf(economy.Value.Payload.Span));
    }

    [Theory]
    [InlineData(WeatherV1Checksum)]
    [InlineData("9f64a747e1b97f131fabb6b447296c9b6f0201e79fb3c5356e6c77e89b6a806a")]
    public void Migrate_WithCompatibleExpectedChecksum_Succeeds(string expectedChecksum)
    {
        MigrationRegistry registry = CreateWeatherRegistry();

        Result<MigratedPayload> result = registry.Migrate(
            WeatherSchema,
            1,
            new ReadOnlyMemory<byte>(Bytes(WeatherV1Hex)),
            expectedChecksum);

        Assert.True(result.IsSuccess);
        Assert.Equal(WeatherV3Hex, HexOf(result.Value.Payload.Span));
        Assert.Equal(WeatherV3Checksum, result.Value.TargetChecksum);
    }

    [Fact]
    public async Task Migrate_ConcurrentCalls_ReturnIdenticalResults()
    {
        MigrationRegistry registry = CreateWeatherRegistry();
        Task<Result<MigratedPayload>>[] tasks = Enumerable.Range(0, 16)
            .Select(_ => Task.Run(() => registry.Migrate(
                WeatherSchema,
                1,
                new ReadOnlyMemory<byte>(Bytes(WeatherV1Hex)))))
            .ToArray();

        Result<MigratedPayload>[] results = await Task.WhenAll(tasks);

        Assert.All(results, result =>
        {
            Assert.True(result.IsSuccess);
            Assert.Equal(WeatherV3Hex, HexOf(result.Value.Payload.Span));
            Assert.Equal(WeatherV3Checksum, result.Value.TargetChecksum);
            Assert.Equal(2, result.Value.AppliedStepCount);
        });
    }

    [Fact]
    public async Task Register_ConcurrentSameKey_RegistersExactlyOneStep()
    {
        MigrationRegistry registry = new();
        AppendMarkerStep[] steps = Enumerable.Range(0, 16)
            .Select(index => new AppendMarkerStep(WeatherSchema, 1, 2, (byte)(0xA0 + index)))
            .ToArray();

        Result<Unit>[] results = await Task.WhenAll(
            steps.Select(step => Task.Run(() => registry.Register(step))));

        int winnerIndex = -1;
        for (int index = 0; index < results.Length; index++)
        {
            if (results[index].IsSuccess)
            {
                Assert.Equal(-1, winnerIndex);
                winnerIndex = index;
            }
            else
            {
                Assert.Equal(ErrorCode.DuplicateIdentity, results[index].Error.Code);
            }
        }

        Assert.NotEqual(-1, winnerIndex);
        Assert.Equal(1, results.Count(result => result.IsSuccess));
        Assert.Equal(2, registry.ResolveTargetVersion(WeatherSchema).Value);
        Result<MigratedPayload> migrated = registry.Migrate(
            WeatherSchema,
            1,
            new ReadOnlyMemory<byte>(Bytes(WeatherV1Hex)));
        Assert.True(migrated.IsSuccess);
        string expectedMarker = Convert.ToHexString(new[] { (byte)(0xA0 + winnerIndex) });
        Assert.Equal("01020304" + expectedMarker, HexOf(migrated.Value.Payload.Span));
    }

    [Fact]
    public void ResolveTargetVersion_SchemaWithStepChain_ReturnsHighestToVersion()
    {
        MigrationRegistry registry = CreateWeatherRegistry();

        Result<int> result = registry.ResolveTargetVersion(WeatherSchema);

        Assert.True(result.IsSuccess);
        Assert.Equal(3, result.Value);
    }

    [Fact]
    public void ResolveTargetVersion_SchemaWithDeclaredTargetOnly_ReturnsDeclaredVersion()
    {
        MigrationRegistry registry = new();
        Assert.True(registry.RegisterTargetVersion(WeatherSchema, 4).IsSuccess);

        Result<int> result = registry.ResolveTargetVersion(WeatherSchema);

        Assert.True(result.IsSuccess);
        Assert.Equal(4, result.Value);
    }

    [Fact]
    public void ResolveStep_RegisteredTransition_ReturnsSameStepInstance()
    {
        AppendMarkerStep step = new(WeatherSchema, 1, 2, 0xA1);
        MigrationRegistry registry = new();
        Assert.True(registry.Register(step).IsSuccess);

        Result<IMigrationStep> result = registry.ResolveStep(WeatherSchema, 1);

        Assert.True(result.IsSuccess);
        Assert.Same(step, result.Value);
    }

    [Fact]
    public void GetSchemas_RegisteredInReverseOrder_ReturnsOrdinalSortedSchemas()
    {
        MigrationRegistry registry = new();
        Assert.True(registry.Register(new AppendMarkerStep(EconomySchema, 1, 2, 0x10)).IsSuccess);
        Assert.True(registry.Register(new AppendMarkerStep(WeatherSchema, 1, 2, 0xA1)).IsSuccess);

        IReadOnlyList<SchemaId> schemas = registry.GetSchemas();

        Assert.Equal(
            new[] { EconomySchema, WeatherSchema },
            schemas.ToArray());
    }

    [Fact]
    public void GetTargets_RegisteredInReverseOrder_ReturnsOrdinalSortedTargets()
    {
        MigrationRegistry registry = new();
        Assert.True(registry.Register(new AppendMarkerStep(EconomySchema, 1, 2, 0x10)).IsSuccess);
        Assert.True(registry.Register(new AppendMarkerStep(WeatherSchema, 1, 2, 0xA1)).IsSuccess);
        Assert.True(registry.Register(new AppendMarkerStep(WeatherSchema, 2, 3, 0xB2)).IsSuccess);

        IReadOnlyList<RestoreSchemaTarget> targets = registry.GetTargets();

        Assert.Equal(2, targets.Count);
        Assert.Equal(new RestoreSchemaTarget(EconomySchema, 2), targets[0]);
        Assert.Equal(new RestoreSchemaTarget(WeatherSchema, 3), targets[1]);
    }

    private static MigrationRegistry CreateWeatherRegistry()
    {
        MigrationRegistry registry = new();
        Assert.True(registry.Register(new AppendMarkerStep(WeatherSchema, 1, 2, 0xA1)).IsSuccess);
        Assert.True(registry.Register(new AppendMarkerStep(WeatherSchema, 2, 3, 0xB2)).IsSuccess);
        return registry;
    }

    private static MigrationRegistry CreateEconomyRegistry()
    {
        MigrationRegistry registry = new();
        Assert.True(registry.Register(new AppendMarkerStep(EconomySchema, 1, 2, 0x10)).IsSuccess);
        Assert.True(registry.Register(new AppendMarkerStep(EconomySchema, 2, 3, 0x20)).IsSuccess);
        return registry;
    }

    private static byte[] Append(ReadOnlyMemory<byte> input, byte marker)
    {
        byte[] output = new byte[input.Length + 1];
        input.Span.CopyTo(output);
        output[^1] = marker;
        return output;
    }
}
