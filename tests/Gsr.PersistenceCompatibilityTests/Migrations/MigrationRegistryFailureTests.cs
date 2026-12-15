using Gsr.Abstractions.Results;
using Gsr.Abstractions.Serialization;
using Gsr.Persistence.Contracts;
using Gsr.Persistence.Json;
using Xunit;
using static Gsr.PersistenceCompatibilityTests.Migrations.CompatibilityTestSupport;

namespace Gsr.PersistenceCompatibilityTests.Migrations;

public sealed class MigrationRegistryFailureTests
{
    [Fact]
    public void Register_NullStep_ReturnsInvalidArgumentWithoutRegistration()
    {
        MigrationRegistry registry = new();

        Result<Unit> result = registry.Register(null!);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.InvalidArgument, result.Error.Code);
        Assert.Empty(registry.GetSchemas());
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void Register_EmptySchemaIdentifier_ReturnsValidationFailed(string schemaValue)
    {
        MigrationRegistry registry = new();
        AppendMarkerStep step = new(new SchemaId(schemaValue), 1, 2, 0xA1);

        Result<Unit> result = registry.Register(step);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
        Assert.Empty(registry.GetSchemas());
    }

    [Theory]
    [InlineData(0, 1)]
    [InlineData(-1, 0)]
    public void Register_NonPositiveFromVersion_ReturnsValidationFailed(int fromVersion, int toVersion)
    {
        MigrationRegistry registry = new();
        AppendMarkerStep step = new(WeatherSchema, fromVersion, toVersion, 0xA1);

        Result<Unit> result = registry.Register(step);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
        Assert.Empty(registry.GetSchemas());
    }

    [Fact]
    public void Register_FromVersionIntMax_ReturnsValidationFailed()
    {
        MigrationRegistry registry = new();
        AppendMarkerStep step = new(WeatherSchema, int.MaxValue, int.MinValue, 0xA1);

        Result<Unit> result = registry.Register(step);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
        Assert.Empty(registry.GetSchemas());
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(3)]
    [InlineData(5)]
    public void Register_ToVersionNotExactlyNext_ReturnsValidationFailedWithoutRegistration(int toVersion)
    {
        MigrationRegistry registry = new();
        AppendMarkerStep step = new(WeatherSchema, 1, toVersion, 0xA1);

        Result<Unit> result = registry.Register(step);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
        Assert.Empty(registry.GetSchemas());
    }

    [Fact]
    public void Register_BackwardTransition_ReturnsValidationFailedWithoutRegistration()
    {
        MigrationRegistry registry = new();
        AppendMarkerStep cycleStep = new(WeatherSchema, 2, 1, 0xA1);

        Result<Unit> result = registry.Register(cycleStep);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
        Assert.Empty(registry.GetSchemas());
    }

    [Fact]
    public void Register_DuplicateKeyWithSameStepInstance_ReturnsDuplicateIdentity()
    {
        AppendMarkerStep step = new(WeatherSchema, 1, 2, 0xA1);
        MigrationRegistry registry = new();
        Assert.True(registry.Register(step).IsSuccess);

        Result<Unit> result = registry.Register(step);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.DuplicateIdentity, result.Error.Code);
        Assert.Equal(2, registry.ResolveTargetVersion(WeatherSchema).Value);
    }

    [Fact]
    public void Register_DuplicateKeyWithDifferentStep_ReturnsDuplicateIdentityAndKeepsOriginalStep()
    {
        AppendMarkerStep original = new(WeatherSchema, 1, 2, 0xA1);
        AppendMarkerStep replacement = new(WeatherSchema, 1, 2, 0xCC);
        MigrationRegistry registry = new();
        Assert.True(registry.Register(original).IsSuccess);

        Result<Unit> result = registry.Register(replacement);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.DuplicateIdentity, result.Error.Code);
        Assert.Same(original, registry.ResolveStep(WeatherSchema, 1).Value);
        Assert.Equal(0, replacement.Calls);
        Result<MigratedPayload> migrated = registry.Migrate(
            WeatherSchema,
            1,
            new ReadOnlyMemory<byte>(Bytes(WeatherV1Hex)));
        Assert.True(migrated.IsSuccess);
        Assert.Equal("01020304A1", HexOf(migrated.Value.Payload.Span));
    }

    [Fact]
    public void Register_SkippedVersionAfterExistingChain_ReturnsValidationFailedAndKeepsRegistryAtomic()
    {
        MigrationRegistry registry = new();
        Assert.True(registry.Register(new AppendMarkerStep(WeatherSchema, 1, 2, 0xA1)).IsSuccess);
        AppendMarkerStep skipped = new(WeatherSchema, 3, 4, 0xCC);

        Result<Unit> result = registry.Register(skipped);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
        Assert.Equal(2, registry.ResolveTargetVersion(WeatherSchema).Value);
        Assert.Equal(ErrorCode.MigrationMissing, registry.ResolveStep(WeatherSchema, 3).Error.Code);
        Assert.Equal(0, skipped.Calls);
        Result<MigratedPayload> migrated = registry.Migrate(
            WeatherSchema,
            1,
            new ReadOnlyMemory<byte>(Bytes(WeatherV1Hex)));
        Assert.True(migrated.IsSuccess);
        Assert.Equal("01020304A1", HexOf(migrated.Value.Payload.Span));
    }

    [Fact]
    public void Register_GapBeforeExistingChain_ReturnsValidationFailedThenAllowsPrepend()
    {
        MigrationRegistry registry = new();
        Assert.True(registry.Register(new AppendMarkerStep(WeatherSchema, 2, 3, 0x22)).IsSuccess);
        Result<Unit> gap = registry.Register(new AppendMarkerStep(WeatherSchema, 4, 5, 0x44));

        Assert.False(gap.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, gap.Error.Code);
        Assert.Equal(3, registry.ResolveTargetVersion(WeatherSchema).Value);
        Result<Unit> prepended = registry.Register(new AppendMarkerStep(WeatherSchema, 1, 2, 0x11));
        Assert.True(prepended.IsSuccess);
        Result<MigratedPayload> migrated = registry.Migrate(
            WeatherSchema,
            1,
            new ReadOnlyMemory<byte>(Bytes(WeatherV1Hex)));
        Assert.True(migrated.IsSuccess);
        Assert.Equal("010203041122", HexOf(migrated.Value.Payload.Span));
    }

    [Fact]
    public void Register_StepAdvancingBeyondDeclaredTarget_ReturnsValidationFailedAndKeepsTarget()
    {
        MigrationRegistry registry = new();
        Assert.True(registry.RegisterTargetVersion(WeatherSchema, 2).IsSuccess);
        AppendMarkerStep beyond = new(WeatherSchema, 2, 3, 0x33);

        Result<Unit> result = registry.Register(beyond);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
        Assert.Equal(2, registry.ResolveTargetVersion(WeatherSchema).Value);
        Assert.Equal(0, beyond.Calls);
        Result<MigratedPayload> identity = registry.Migrate(
            WeatherSchema,
            2,
            new ReadOnlyMemory<byte>(Bytes(WeatherV2Hex)));
        Assert.True(identity.IsSuccess);
        Assert.Equal(WeatherV2Hex, HexOf(identity.Value.Payload.Span));
    }

    [Fact]
    public void RegisterTargetVersion_BelowExistingChain_ReturnsValidationFailedAndKeepsTarget()
    {
        MigrationRegistry registry = new();
        Assert.True(registry.Register(new AppendMarkerStep(WeatherSchema, 1, 2, 0xA1)).IsSuccess);
        Assert.True(registry.Register(new AppendMarkerStep(WeatherSchema, 2, 3, 0xB2)).IsSuccess);

        Result<Unit> result = registry.RegisterTargetVersion(WeatherSchema, 2);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
        Assert.Equal(3, registry.ResolveTargetVersion(WeatherSchema).Value);
    }

    [Fact]
    public void RegisterTargetVersion_AboveExistingChain_ReturnsValidationFailedAndKeepsTarget()
    {
        MigrationRegistry registry = new();
        Assert.True(registry.Register(new AppendMarkerStep(WeatherSchema, 1, 2, 0xA1)).IsSuccess);

        Result<Unit> result = registry.RegisterTargetVersion(WeatherSchema, 4);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
        Assert.Equal(2, registry.ResolveTargetVersion(WeatherSchema).Value);
    }

    [Fact]
    public void RegisterTargetVersion_DuplicateDifferentValue_ReturnsValidationFailedAndKeepsTarget()
    {
        MigrationRegistry registry = new();
        Assert.True(registry.RegisterTargetVersion(WeatherSchema, 2).IsSuccess);

        Result<Unit> result = registry.RegisterTargetVersion(WeatherSchema, 3);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
        Assert.Equal(2, registry.ResolveTargetVersion(WeatherSchema).Value);
    }

    [Fact]
    public void RegisterTargetVersion_SameValueTwice_ReturnsSuccess()
    {
        MigrationRegistry registry = new();
        Assert.True(registry.RegisterTargetVersion(WeatherSchema, 2).IsSuccess);

        Result<Unit> result = registry.RegisterTargetVersion(WeatherSchema, 2);

        Assert.True(result.IsSuccess);
        Assert.Equal(2, registry.ResolveTargetVersion(WeatherSchema).Value);
        Assert.Single(registry.GetTargets());
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void RegisterTargetVersion_EmptySchemaIdentifier_ReturnsValidationFailed(string schemaValue)
    {
        MigrationRegistry registry = new();

        Result<Unit> result = registry.RegisterTargetVersion(new SchemaId(schemaValue), 2);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
        Assert.Empty(registry.GetSchemas());
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void RegisterTargetVersion_NonPositiveVersion_ReturnsValidationFailed(int targetVersion)
    {
        MigrationRegistry registry = new();

        Result<Unit> result = registry.RegisterTargetVersion(WeatherSchema, targetVersion);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
        Assert.Empty(registry.GetSchemas());
    }

    [Fact]
    public void Register_MetadataAccessThrows_ReturnsInternalErrorWithoutRegistration()
    {
        MutableMetadataStep step = new(WeatherSchema, 1, 2) { ThrowMetadata = true };
        MigrationRegistry registry = new();

        Result<Unit> result = registry.Register(step);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.InternalError, result.Error.Code);
        Assert.Empty(registry.GetSchemas());
        Assert.Equal(0, step.Calls);
    }

    [Fact]
    public void ResolveTargetVersion_EmptySchemaIdentifier_ReturnsInvalidArgument()
    {
        MigrationRegistry registry = new();

        Result<int> result = registry.ResolveTargetVersion(new SchemaId(string.Empty));

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.InvalidArgument, result.Error.Code);
    }

    [Fact]
    public void ResolveTargetVersion_UnknownSchema_ReturnsNotFound()
    {
        MigrationRegistry registry = new();

        Result<int> result = registry.ResolveTargetVersion(WeatherSchema);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.NotFound, result.Error.Code);
        Assert.Contains(WeatherSchema.Value, result.Error.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public void ResolveStep_EmptySchemaIdentifier_ReturnsInvalidArgument()
    {
        MigrationRegistry registry = new();

        Result<IMigrationStep> result = registry.ResolveStep(new SchemaId(string.Empty), 1);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.InvalidArgument, result.Error.Code);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void ResolveStep_NonPositiveFromVersion_ReturnsInvalidArgument(int fromVersion)
    {
        MigrationRegistry registry = new();
        Assert.True(registry.Register(new AppendMarkerStep(WeatherSchema, 1, 2, 0xA1)).IsSuccess);

        Result<IMigrationStep> result = registry.ResolveStep(WeatherSchema, fromVersion);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.InvalidArgument, result.Error.Code);
    }

    [Fact]
    public void ResolveStep_MissingTransition_ReturnsMigrationMissing()
    {
        MigrationRegistry registry = new();
        Assert.True(registry.Register(new AppendMarkerStep(WeatherSchema, 1, 2, 0xA1)).IsSuccess);

        Result<IMigrationStep> result = registry.ResolveStep(WeatherSchema, 2);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.MigrationMissing, result.Error.Code);
        Assert.Contains("FromVersion=2", result.Error.Detail, StringComparison.Ordinal);
        Assert.Contains("ToVersion=3", result.Error.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public void ResolveStep_UnknownSchema_ReturnsMigrationMissing()
    {
        MigrationRegistry registry = new();

        Result<IMigrationStep> result = registry.ResolveStep(WeatherSchema, 1);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.MigrationMissing, result.Error.Code);
    }

    [Fact]
    public void Migrate_EmptySchemaIdentifier_ReturnsValidationFailed()
    {
        MigrationRegistry registry = new();

        Result<MigratedPayload> result = registry.Migrate(
            new SchemaId(string.Empty),
            1,
            new ReadOnlyMemory<byte>(Bytes(WeatherV1Hex)));

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void Migrate_NonPositiveFromVersion_ReturnsValidationFailed(int fromVersion)
    {
        MigrationRegistry registry = new();
        Assert.True(registry.Register(new AppendMarkerStep(WeatherSchema, 1, 2, 0xA1)).IsSuccess);

        Result<MigratedPayload> result = registry.Migrate(
            WeatherSchema,
            fromVersion,
            new ReadOnlyMemory<byte>(Bytes(WeatherV1Hex)));

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Fact]
    public void Migrate_EmptyPayload_ReturnsValidationFailedWithoutInvokingStep()
    {
        AppendMarkerStep step = new(WeatherSchema, 1, 2, 0xA1);
        MigrationRegistry registry = new();
        Assert.True(registry.Register(step).IsSuccess);

        Result<MigratedPayload> result = registry.Migrate(
            WeatherSchema,
            1,
            ReadOnlyMemory<byte>.Empty);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
        Assert.Equal(0, step.Calls);
    }

    [Fact]
    public void Migrate_UnknownSchema_ReturnsNotFoundWithOriginalChecksum()
    {
        MigrationRegistry registry = new();
        Assert.True(registry.Register(new AppendMarkerStep(WeatherSchema, 1, 2, 0xA1)).IsSuccess);
        byte[] input = Bytes(WeatherV1Hex);
        byte[] snapshot = input.ToArray();

        Result<MigratedPayload> result = registry.Migrate(
            EconomySchema,
            1,
            new ReadOnlyMemory<byte>(input));

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.NotFound, result.Error.Code);
        Assert.Contains(WeatherV1Checksum, result.Error.Detail, StringComparison.Ordinal);
        Assert.Equal(HexOf(snapshot), HexOf(input));
    }

    [Fact]
    public void Migrate_FromVersionNewerThanTarget_ReturnsValidationFailedWithOriginalChecksum()
    {
        MigrationRegistry registry = new();
        Assert.True(registry.Register(new AppendMarkerStep(WeatherSchema, 1, 2, 0xA1)).IsSuccess);
        Assert.True(registry.Register(new AppendMarkerStep(WeatherSchema, 2, 3, 0xB2)).IsSuccess);
        byte[] input = Bytes(WeatherV3Hex);
        byte[] snapshot = input.ToArray();

        Result<MigratedPayload> result = registry.Migrate(
            WeatherSchema,
            4,
            new ReadOnlyMemory<byte>(input));

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
        Assert.Contains(WeatherV3Checksum, result.Error.Detail, StringComparison.Ordinal);
        Assert.Contains("TargetVersion=3", result.Error.Detail, StringComparison.Ordinal);
        Assert.Equal(HexOf(snapshot), HexOf(input));
    }

    [Fact]
    public void Migrate_MissingStepAtChainStart_ReturnsMigrationMissingWithOriginalChecksum()
    {
        AppendMarkerStep step = new(WeatherSchema, 2, 3, 0xB2);
        MigrationRegistry registry = new();
        Assert.True(registry.Register(step).IsSuccess);
        byte[] input = Bytes(WeatherV1Hex);

        Result<MigratedPayload> result = registry.Migrate(
            WeatherSchema,
            1,
            new ReadOnlyMemory<byte>(input));

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.MigrationMissing, result.Error.Code);
        Assert.Contains("FromVersion=1", result.Error.Detail, StringComparison.Ordinal);
        Assert.Contains("TargetVersion=3", result.Error.Detail, StringComparison.Ordinal);
        Assert.Contains(WeatherV1Checksum, result.Error.Detail, StringComparison.Ordinal);
        Assert.Equal(0, step.Calls);
        Assert.Equal(WeatherV1Hex, HexOf(input));
    }

    [Fact]
    public void Migrate_MissingMiddleStep_ReturnsMigrationMissingWithoutPartialResult()
    {
        AppendMarkerStep first = new(WeatherSchema, 1, 2, 0xA1);
        MigrationRegistry registry = new();
        Assert.True(registry.RegisterTargetVersion(WeatherSchema, 3).IsSuccess);
        Assert.True(registry.Register(first).IsSuccess);
        byte[] input = Bytes(WeatherV1Hex);
        byte[] snapshot = input.ToArray();

        Result<MigratedPayload> result = registry.Migrate(
            WeatherSchema,
            1,
            new ReadOnlyMemory<byte>(input));

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.MigrationMissing, result.Error.Code);
        Assert.Equal(1, first.Calls);
        Assert.Contains("FromVersion=2", result.Error.Detail, StringComparison.Ordinal);
        Assert.Contains(WeatherV1Checksum, result.Error.Detail, StringComparison.Ordinal);
        Assert.Equal(HexOf(snapshot), HexOf(input));
    }

    [Fact]
    public void Migrate_StepReturnsFailure_PropagatesErrorCodeAndOriginalChecksum()
    {
        AppendMarkerStep first = new(WeatherSchema, 1, 2, 0xA1);
        DelegateMigrationStep failing = new(
            WeatherSchema,
            2,
            3,
            _ => Result<ReadOnlyMemory<byte>>.Failure(new GsrError(
                ErrorCode.DomainRejected,
                "rule rejected payload",
                "step-detail")));
        MigrationRegistry registry = new();
        Assert.True(registry.Register(first).IsSuccess);
        Assert.True(registry.Register(failing).IsSuccess);
        byte[] input = Bytes(WeatherV1Hex);
        byte[] snapshot = input.ToArray();

        Result<MigratedPayload> result = registry.Migrate(
            WeatherSchema,
            1,
            new ReadOnlyMemory<byte>(input));

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.DomainRejected, result.Error.Code);
        Assert.Equal("rule rejected payload", result.Error.Message);
        Assert.Contains("step-detail", result.Error.Detail, StringComparison.Ordinal);
        Assert.Contains(WeatherV1Checksum, result.Error.Detail, StringComparison.Ordinal);
        Assert.Contains("FromVersion=2", result.Error.Detail, StringComparison.Ordinal);
        Assert.Equal(1, first.Calls);
        Assert.Equal(1, failing.Calls);
        Assert.Equal(HexOf(snapshot), HexOf(input));
    }

    [Fact]
    public void Migrate_StepReturnsFailureWithoutCode_ReturnsInternalError()
    {
        DelegateMigrationStep failing = new(
            WeatherSchema,
            1,
            2,
            _ => Result<ReadOnlyMemory<byte>>.Failure(new GsrError(ErrorCode.None, string.Empty)));
        MigrationRegistry registry = new();
        Assert.True(registry.Register(failing).IsSuccess);

        Result<MigratedPayload> result = registry.Migrate(
            WeatherSchema,
            1,
            new ReadOnlyMemory<byte>(Bytes(WeatherV1Hex)));

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.InternalError, result.Error.Code);
        Assert.Equal("Snapshot migration step failed.", result.Error.Message);
        Assert.Contains(WeatherV1Checksum, result.Error.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public void Migrate_StepThrows_ReturnsInternalErrorWithExceptionDiagnosticAndInputUnchanged()
    {
        AppendMarkerStep first = new(WeatherSchema, 1, 2, 0xA1);
        DelegateMigrationStep throwing = new(
            WeatherSchema,
            2,
            3,
            _ => throw new InvalidOperationException("step boom"));
        MigrationRegistry registry = new();
        Assert.True(registry.Register(first).IsSuccess);
        Assert.True(registry.Register(throwing).IsSuccess);
        byte[] input = Bytes(WeatherV1Hex);
        byte[] snapshot = input.ToArray();

        Result<MigratedPayload> result = registry.Migrate(
            WeatherSchema,
            1,
            new ReadOnlyMemory<byte>(input));

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.InternalError, result.Error.Code);
        Assert.Contains("InvalidOperationException: step boom", result.Error.Detail, StringComparison.Ordinal);
        Assert.Contains(WeatherV1Checksum, result.Error.Detail, StringComparison.Ordinal);
        Assert.Contains("FromVersion=2", result.Error.Detail, StringComparison.Ordinal);
        Assert.Equal(1, first.Calls);
        Assert.Equal(1, throwing.Calls);
        Assert.Equal(HexOf(snapshot), HexOf(input));
    }

    [Fact]
    public void Migrate_StepReturnsEmptyOutput_ReturnsValidationFailedWithoutPartialResult()
    {
        AppendMarkerStep first = new(WeatherSchema, 1, 2, 0xA1);
        DelegateMigrationStep emptyOutput = new(
            WeatherSchema,
            2,
            3,
            _ => Result<ReadOnlyMemory<byte>>.Success(ReadOnlyMemory<byte>.Empty));
        MigrationRegistry registry = new();
        Assert.True(registry.Register(first).IsSuccess);
        Assert.True(registry.Register(emptyOutput).IsSuccess);
        byte[] input = Bytes(WeatherV1Hex);
        byte[] snapshot = input.ToArray();

        Result<MigratedPayload> result = registry.Migrate(
            WeatherSchema,
            1,
            new ReadOnlyMemory<byte>(input));

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
        Assert.Equal("Snapshot migration step produced an empty payload.", result.Error.Message);
        Assert.Contains(WeatherV1Checksum, result.Error.Detail, StringComparison.Ordinal);
        Assert.Equal(HexOf(snapshot), HexOf(input));
    }

    [Fact]
    public void Migrate_StepMetadataChangesAfterRegistration_ReturnsSchemaMismatch()
    {
        MutableMetadataStep step = new(
            WeatherSchema,
            1,
            2,
            input => Result<ReadOnlyMemory<byte>>.Success(new ReadOnlyMemory<byte>(Append(input, 0xA1))));
        MigrationRegistry registry = new();
        Assert.True(registry.Register(step).IsSuccess);
        step.ToVersion = 5;

        Result<MigratedPayload> result = registry.Migrate(
            WeatherSchema,
            1,
            new ReadOnlyMemory<byte>(Bytes(WeatherV1Hex)));

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.SchemaMismatch, result.Error.Code);
        Assert.Contains("StepTo=5", result.Error.Detail, StringComparison.Ordinal);
        Assert.Contains(WeatherV1Checksum, result.Error.Detail, StringComparison.Ordinal);
        Assert.Equal(0, step.Calls);
    }

    [Fact]
    public void Migrate_StepMetadataAccessThrowsAtExecution_ReturnsInternalError()
    {
        MutableMetadataStep step = new(
            WeatherSchema,
            1,
            2,
            input => Result<ReadOnlyMemory<byte>>.Success(new ReadOnlyMemory<byte>(Append(input, 0xA1))));
        MigrationRegistry registry = new();
        Assert.True(registry.Register(step).IsSuccess);
        step.ThrowMetadata = true;

        Result<MigratedPayload> result = registry.Migrate(
            WeatherSchema,
            1,
            new ReadOnlyMemory<byte>(Bytes(WeatherV1Hex)));

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.InternalError, result.Error.Code);
        Assert.Contains("metadata unavailable", result.Error.Detail, StringComparison.Ordinal);
        Assert.Contains(WeatherV1Checksum, result.Error.Detail, StringComparison.Ordinal);
        Assert.Equal(0, step.Calls);
    }

    [Fact]
    public void Migrate_StepOutputBackingBufferMutatedAfterReturn_ResultRemainsIsolated()
    {
        byte[] backing = [9, 8, 7];
        DelegateMigrationStep step = new(
            WeatherSchema,
            1,
            2,
            _ => Result<ReadOnlyMemory<byte>>.Success(new ReadOnlyMemory<byte>(backing)));
        MigrationRegistry registry = new();
        Assert.True(registry.Register(step).IsSuccess);

        Result<MigratedPayload> result = registry.Migrate(
            WeatherSchema,
            1,
            new ReadOnlyMemory<byte>(Bytes(WeatherV1Hex)));
        string resultChecksum = result.Value.TargetChecksum;
        Array.Fill(backing, (byte)0);

        Assert.True(result.IsSuccess);
        Assert.Equal(new byte[] { 9, 8, 7 }, result.Value.Payload.ToArray());
        Assert.Equal(resultChecksum, Checksum(result.Value.Payload.Span));
    }

    [Fact]
    public void Migrate_ExpectedChecksumMismatch_ReturnsCorruptDataWithoutInvokingSteps()
    {
        AppendMarkerStep step = new(WeatherSchema, 1, 2, 0xA1);
        MigrationRegistry registry = new();
        Assert.True(registry.Register(step).IsSuccess);
        byte[] input = Bytes(WeatherV1Hex);
        byte[] snapshot = input.ToArray();

        Result<MigratedPayload> result = registry.Migrate(
            WeatherSchema,
            1,
            new ReadOnlyMemory<byte>(input),
            WeatherV2Checksum);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.CorruptData, result.Error.Code);
        Assert.Contains(WeatherV1Checksum, result.Error.Detail, StringComparison.Ordinal);
        Assert.Contains(WeatherV2Checksum, result.Error.Detail, StringComparison.Ordinal);
        Assert.Equal(0, step.Calls);
        Assert.Equal(HexOf(snapshot), HexOf(input));
    }

    [Fact]
    public void Migrate_ExpectedChecksumNull_ReturnsInvalidArgument()
    {
        AppendMarkerStep step = new(WeatherSchema, 1, 2, 0xA1);
        MigrationRegistry registry = new();
        Assert.True(registry.Register(step).IsSuccess);

        Result<MigratedPayload> result = registry.Migrate(
            WeatherSchema,
            1,
            new ReadOnlyMemory<byte>(Bytes(WeatherV1Hex)),
            null!);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.InvalidArgument, result.Error.Code);
        Assert.Equal(0, step.Calls);
    }

    [Fact]
    public void Migrate_MissingStepFailure_LeavesRegistryUsableForLaterMigration()
    {
        MigrationRegistry registry = new();
        Assert.True(registry.RegisterTargetVersion(WeatherSchema, 3).IsSuccess);
        Assert.True(registry.Register(new AppendMarkerStep(WeatherSchema, 2, 3, 0x22)).IsSuccess);
        byte[] input = Bytes(WeatherV1Hex);

        Result<MigratedPayload> failed = registry.Migrate(WeatherSchema, 1, new ReadOnlyMemory<byte>(input));

        Assert.False(failed.IsSuccess);
        Assert.Equal(ErrorCode.MigrationMissing, failed.Error.Code);
        Assert.True(registry.Register(new AppendMarkerStep(WeatherSchema, 1, 2, 0x11)).IsSuccess);
        Result<MigratedPayload> migrated = registry.Migrate(WeatherSchema, 1, new ReadOnlyMemory<byte>(input));
        Assert.True(migrated.IsSuccess);
        Assert.Equal("010203041122", HexOf(migrated.Value.Payload.Span));
        Assert.Equal(WeatherV1Hex, HexOf(input));
    }
}
