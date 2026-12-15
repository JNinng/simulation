using Gsr.Abstractions.Definitions;
using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Results;
using Gsr.Abstractions.Serialization;
using Gsr.Runtime.Definitions;
using Xunit;

namespace Gsr.Runtime.UnitTests.Definitions;

public sealed class DefinitionRegistryContentSetTests
{
    [Fact]
    public void RebuildFromContentSet_ValidSet_ResolvesSameActiveReferences()
    {
        DefinitionRecord[] records =
        [
            Definition("gsr.combat", "weapon", 1, 0, 0, "sha256:v1", [1, 1, 1]),
            Definition("gsr.combat", "weapon", 2, 0, 0, "sha256:v2", [2, 2, 2]),
            Definition("gsr.skill", "fire", 1, 0, 0, "sha256:fire", [3, 3, 3]),
        ];
        DefinitionId[] ids = records.Select(static record => record.Reference.Id).Distinct().ToArray();
        using DefinitionRegistry original = Build(records);
        DefinitionRef[] expected = ids.Select(id => original.Resolve(id).Value).ToArray();

        Result<DefinitionRegistry> rebuild = DefinitionRegistry.RebuildFromContentSet(records);
        using DefinitionRegistry rebuilt = rebuild.Value;
        DefinitionRef[] actual = ids.Select(id => rebuilt.Resolve(id).Value).ToArray();

        Assert.Equal(expected, actual);
    }

    [Fact]
    public void RebuildFromContentSet_ValidSet_GetReturnsEquivalentRecords()
    {
        DefinitionRecord record = Definition(
            "gsr.combat",
            "weapon",
            1,
            0,
            0,
            "sha256:v1",
            [1, 2, 3],
            payloadSchemaVersion: 5,
            requiredForActivation: true);
        Result<DefinitionRegistry> rebuild = DefinitionRegistry.RebuildFromContentSet([record]);
        using DefinitionRegistry rebuilt = rebuild.Value;

        Result<DefinitionRecord> actual = rebuilt.Get(record.Reference);

        Assert.True(actual.IsSuccess);
        Assert.Equal(record.Reference, actual.Value.Reference);
        Assert.Equal(record.PayloadSchema, actual.Value.PayloadSchema);
        Assert.Equal(record.PayloadSchemaVersion, actual.Value.PayloadSchemaVersion);
        Assert.Equal(record.OwnerModuleId, actual.Value.OwnerModuleId);
        Assert.Equal(record.RequiredForActivation, actual.Value.RequiredForActivation);
        Assert.Equal(record.Payload.Span.ToArray(), actual.Value.Payload.Span.ToArray());
    }

    [Fact]
    public void RebuildFromContentSet_OutOfOrderInput_ProducesSameEnumeration()
    {
        DefinitionRecord first = Definition("gsr.combat", "weapon", 1, 0, 0, "sha256:v1", [1]);
        DefinitionRecord second = Definition("gsr.combat", "weapon", 2, 0, 0, "sha256:v2", [2]);
        DefinitionRecord third = Definition("gsr.alpha", "zeta", 1, 0, 0, "sha256:zeta", [3]);
        Result<DefinitionRegistry> forward = DefinitionRegistry.RebuildFromContentSet([first, second, third]);
        Result<DefinitionRegistry> reverse = DefinitionRegistry.RebuildFromContentSet([third, second, first]);
        using DefinitionRegistry forwardRegistry = forward.Value;
        using DefinitionRegistry reverseRegistry = reverse.Value;

        IReadOnlyList<DefinitionRef> forwardEntries = forwardRegistry.Enumerate("gsr");
        IReadOnlyList<DefinitionRef> reverseEntries = reverseRegistry.Enumerate("gsr");

        Assert.Equal(forwardEntries.ToArray(), reverseEntries.ToArray());
    }

    [Fact]
    public void RebuildFromContentSet_FromOriginalCatalog_ProducesEquivalentCatalog()
    {
        DefinitionRecord[] records =
        [
            Definition("gsr.combat", "weapon", 1, 0, 0, "sha256:v1", [1]),
            Definition("gsr.combat", "weapon", 2, 0, 0, "sha256:v2", [2]),
            Definition("gsr.skill", "fire", 1, 0, 0, "sha256:fire", [3]),
        ];
        using DefinitionRegistry original = Build(records);
        List<DefinitionRecord> contentSet = new();
        foreach (DefinitionRef reference in original.Enumerate("gsr"))
        {
            contentSet.Add(original.Get(reference).Value);
        }

        Result<DefinitionRegistry> rebuild = DefinitionRegistry.RebuildFromContentSet(contentSet);
        using DefinitionRegistry rebuilt = rebuild.Value;

        Assert.Equal(original.Enumerate("gsr").ToArray(), rebuilt.Enumerate("gsr").ToArray());
    }

    [Fact]
    public void RebuildFromContentSet_DuplicateIdenticalRecords_RegistersOnce()
    {
        DefinitionRecord definition = Definition("gsr.combat", "weapon", 1, 0, 0, "sha256:v1", [1, 2, 3]);

        Result<DefinitionRegistry> rebuild = DefinitionRegistry.RebuildFromContentSet([definition, definition]);

        Assert.True(rebuild.IsSuccess);
        using DefinitionRegistry registry = rebuild.Value;
        Assert.Single(registry.Enumerate("gsr"));
    }

    [Fact]
    public void RebuildFromContentSet_ConflictingDuplicateKey_ReturnsDuplicateIdentity()
    {
        DefinitionRecord first = Definition("gsr.combat", "weapon", 1, 0, 0, "sha256:first", [1]);
        DefinitionRecord second = Definition("gsr.combat", "weapon", 1, 0, 0, "sha256:second", [2]);

        Result<DefinitionRegistry> rebuild = DefinitionRegistry.RebuildFromContentSet([first, second]);

        Assert.False(rebuild.IsSuccess);
        Assert.Equal(ErrorCode.DuplicateIdentity, rebuild.Error.Code);
    }

    [Fact]
    public void RebuildFromContentSet_InvalidRecord_ReturnsValidationFailed()
    {
        DefinitionRecord invalid = Definition("gsr.combat", "weapon", 1, 0, 0, "sha256:v1", []);

        Result<DefinitionRegistry> rebuild = DefinitionRegistry.RebuildFromContentSet([invalid]);

        Assert.False(rebuild.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, rebuild.Error.Code);
    }

    [Fact]
    public void RebuildFromContentSet_NullDefinitions_ReturnsInvalidArgument()
    {
        Result<DefinitionRegistry> rebuild = DefinitionRegistry.RebuildFromContentSet(null!);

        Assert.False(rebuild.IsSuccess);
        Assert.Equal(ErrorCode.InvalidArgument, rebuild.Error.Code);
    }

    [Fact]
    public void RebuildFromContentSet_NullElement_ReturnsInvalidArgument()
    {
        DefinitionRecord?[] records = [null];

        Result<DefinitionRegistry> rebuild = DefinitionRegistry.RebuildFromContentSet(records!);

        Assert.False(rebuild.IsSuccess);
        Assert.Equal(ErrorCode.InvalidArgument, rebuild.Error.Code);
    }

    [Fact]
    public void RebuildFromContentSet_WithReferenceChecker_InjectsCheckerForRetire()
    {
        DefinitionRecord definition = Definition("gsr.combat", "weapon", 1, 0, 0, "sha256:v1", [1]);
        AlwaysLiveReferenceChecker checker = new();
        Result<DefinitionRegistry> rebuild = DefinitionRegistry.RebuildFromContentSet([definition], checker);
        using DefinitionRegistry rebuilt = rebuild.Value;

        Result<Unit> retire = rebuilt.Retire(definition.Reference);

        Assert.False(retire.IsSuccess);
        Assert.Equal(ErrorCode.ConcurrencyConflict, retire.Error.Code);
    }

    private static DefinitionRegistry Build(IReadOnlyList<DefinitionRecord> records)
    {
        DefinitionRegistry registry = new();
        foreach (DefinitionRecord record in records)
        {
            Result<Unit> result = registry.Register(record);
            Assert.True(result.IsSuccess);
        }

        return registry;
    }

    private static DefinitionRecord Definition(
        string ns,
        string name,
        int major,
        int minor,
        int patch,
        string contentHash,
        byte[] payload,
        int payloadSchemaVersion = 1,
        bool requiredForActivation = false)
    {
        DefinitionId id = DefinitionId.Create(ns, name).Value;
        DefinitionRef reference = new(id, new DefinitionVersion(major, minor, patch), contentHash);
        return new DefinitionRecord(
            reference,
            new SchemaId("gsr.schema.test"),
            payloadSchemaVersion,
            "gsr.test.module",
            requiredForActivation,
            new ReadOnlyMemory<byte>(payload));
    }

    private sealed class AlwaysLiveReferenceChecker : IDefinitionReferenceChecker
    {
        public Result<IReadOnlyList<DefinitionReferenceDiagnostic>> FindLiveReferences(DefinitionRef definition)
        {
            DefinitionReferenceDiagnostic[] diagnostics =
            [
                new DefinitionReferenceDiagnostic(
                    ObjectKindId.Create("gsr.rule-instance").Value,
                    new StableId(1, 2)),
            ];
            return Result<IReadOnlyList<DefinitionReferenceDiagnostic>>.Success(diagnostics);
        }
    }
}
