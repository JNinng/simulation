using Gsr.Abstractions.Definitions;
using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Results;
using Gsr.Abstractions.Serialization;
using Gsr.Runtime.Definitions;
using Xunit;

namespace Gsr.Runtime.UnitTests.Definitions;

public sealed class DefinitionRegistryRetirementTests
{
    [Fact]
    public void Retire_WithoutReferenceChecker_ReturnsSuccess()
    {
        using DefinitionRegistry registry = new();
        DefinitionRef reference = RegisterDefinition(registry);

        Result<Unit> result = registry.Retire(reference);

        Assert.True(result.IsSuccess);
        Assert.Equal(Unit.Value, result.Value);
    }

    [Fact]
    public void Retire_NoLiveReferences_ReturnsSuccess()
    {
        StubReferenceChecker checker = StubReferenceChecker.Empty();
        using DefinitionRegistry registry = new(checker);
        DefinitionRef reference = RegisterDefinition(registry);

        Result<Unit> result = registry.Retire(reference);

        Assert.True(result.IsSuccess);
        Assert.Equal(Unit.Value, result.Value);
    }

    [Fact]
    public void Retire_NoLiveReferences_RemovesDefinitionFromGet()
    {
        using DefinitionRegistry registry = new(StubReferenceChecker.Empty());
        DefinitionRef reference = RegisterDefinition(registry);

        registry.Retire(reference);
        Result<DefinitionRecord> result = registry.Get(reference);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.NotFound, result.Error.Code);
    }

    [Fact]
    public void Retire_LiveReferences_ReturnsConcurrencyConflict()
    {
        DefinitionReferenceDiagnostic liveReference = Diagnostic(
            "gsr.rule-instance",
            new StableId(1, 2));
        StubReferenceChecker checker = StubReferenceChecker.With([liveReference]);
        using DefinitionRegistry registry = new(checker);
        DefinitionRef reference = RegisterDefinition(registry);

        Result<Unit> result = registry.Retire(reference);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ConcurrencyConflict, result.Error.Code);
    }

    [Fact]
    public void Retire_LiveReferences_ReportsSortedReferenceIdentifiersInDetail()
    {
        DefinitionReferenceDiagnostic skillReference = Diagnostic("gsr.skill-instance", new StableId(3, 4));
        DefinitionReferenceDiagnostic ruleReference = Diagnostic("gsr.rule-instance", new StableId(1, 2));
        StubReferenceChecker checker = StubReferenceChecker.With([skillReference, ruleReference]);
        using DefinitionRegistry registry = new(checker);
        DefinitionRef reference = RegisterDefinition(registry);

        Result<Unit> result = registry.Retire(reference);

        Assert.Equal(
            "Live references for gsr.combat.weapon@1.2.3#sha256:aaa: " +
            "gsr.rule-instance@0000000000000001:0000000000000002, " +
            "gsr.skill-instance@0000000000000003:0000000000000004.",
            result.Error.Detail);
    }

    [Fact]
    public void Retire_LiveReferences_KeepsDefinitionAvailable()
    {
        StubReferenceChecker checker = StubReferenceChecker.With(
            [Diagnostic("gsr.rule-instance", new StableId(1, 2))]);
        using DefinitionRegistry registry = new(checker);
        DefinitionRef reference = RegisterDefinition(registry);

        registry.Retire(reference);
        Result<DefinitionRecord> getResult = registry.Get(reference);
        Result<DefinitionRef> resolveResult = registry.Resolve(reference.Id);

        Assert.True(getResult.IsSuccess);
        Assert.Equal(reference, resolveResult.Value);
    }

    [Fact]
    public void Retire_LiveReferences_SecondAttemptStillReturnsConcurrencyConflict()
    {
        StubReferenceChecker checker = StubReferenceChecker.With(
            [Diagnostic("gsr.rule-instance", new StableId(1, 2))]);
        using DefinitionRegistry registry = new(checker);
        DefinitionRef reference = RegisterDefinition(registry);
        registry.Retire(reference);

        Result<Unit> result = registry.Retire(reference);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ConcurrencyConflict, result.Error.Code);
    }

    [Fact]
    public void Retire_CheckerInvocation_ReceivesExactDefinitionReference()
    {
        StubReferenceChecker checker = StubReferenceChecker.Empty();
        using DefinitionRegistry registry = new(checker);
        DefinitionRef reference = RegisterDefinition(registry);

        registry.Retire(reference);

        Assert.Equal(new[] { reference }, checker.Requests.ToArray());
    }

    [Fact]
    public void Retire_CheckerFailure_PropagatesError()
    {
        GsrError failure = new(ErrorCode.PermissionDenied, "Reference inspection denied.");
        StubReferenceChecker checker = StubReferenceChecker.Failing(failure);
        using DefinitionRegistry registry = new(checker);
        DefinitionRef reference = RegisterDefinition(registry);

        Result<Unit> result = registry.Retire(reference);

        Assert.False(result.IsSuccess);
        Assert.Equal(failure, result.Error);
    }

    [Fact]
    public void Retire_CheckerReturnsNullList_ReturnsInternalError()
    {
        StubReferenceChecker checker = StubReferenceChecker.SuccessWithNull();
        using DefinitionRegistry registry = new(checker);
        DefinitionRef reference = RegisterDefinition(registry);

        Result<Unit> result = registry.Retire(reference);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.InternalError, result.Error.Code);
    }

    [Fact]
    public void Retire_CheckerReturnsInvalidDiagnostic_ReturnsInternalError()
    {
        StubReferenceChecker checker = StubReferenceChecker.With(
            [new DefinitionReferenceDiagnostic(default, new StableId(1, 2))]);
        using DefinitionRegistry registry = new(checker);
        DefinitionRef reference = RegisterDefinition(registry);

        Result<Unit> result = registry.Retire(reference);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.InternalError, result.Error.Code);
    }

    [Fact]
    public void Retire_CheckerReturnsEmptyDiagnosticId_ReturnsInternalError()
    {
        ObjectKindId kind = ObjectKindId.Create("gsr.rule-instance").Value;
        StubReferenceChecker checker = StubReferenceChecker.With(
            [new DefinitionReferenceDiagnostic(kind, default)]);
        using DefinitionRegistry registry = new(checker);
        DefinitionRef reference = RegisterDefinition(registry);

        Result<Unit> result = registry.Retire(reference);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.InternalError, result.Error.Code);
    }

    [Fact]
    public void Retire_UnknownDefinition_ReturnsNotFound()
    {
        using DefinitionRegistry registry = new(StubReferenceChecker.Empty());
        DefinitionRef reference = Reference("gsr.combat", "weapon", 1, 2, 3, "sha256:aaa");

        Result<Unit> result = registry.Retire(reference);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.NotFound, result.Error.Code);
    }

    [Fact]
    public void Retire_WrongContentHash_ReturnsNotFound()
    {
        using DefinitionRegistry registry = new(StubReferenceChecker.Empty());
        DefinitionRef registered = RegisterDefinition(registry);
        DefinitionRef wrongHash = registered with { ContentHash = "sha256:other" };

        Result<Unit> result = registry.Retire(wrongHash);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.NotFound, result.Error.Code);
    }

    [Fact]
    public void Retire_DefaultReference_ReturnsValidationFailed()
    {
        using DefinitionRegistry registry = new(StubReferenceChecker.Empty());

        Result<Unit> result = registry.Retire(default);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Fact]
    public void Retire_AlreadyRetiredDefinition_ReturnsInvalidState()
    {
        using DefinitionRegistry registry = new(StubReferenceChecker.Empty());
        DefinitionRef reference = RegisterDefinition(registry);
        registry.Retire(reference);

        Result<Unit> result = registry.Retire(reference);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.InvalidState, result.Error.Code);
    }

    [Fact]
    public void Retire_VersionSpecificLiveReference_BlocksOnlyMatchingVersion()
    {
        StubReferenceChecker checker = StubReferenceChecker.ForReference(
            Reference("gsr.combat", "weapon", 2, 0, 0, "sha256:v2"),
            [Diagnostic("gsr.rule-instance", new StableId(1, 2))]);
        using DefinitionRegistry registry = new(checker);
        DefinitionRef versionOne = RegisterDefinition(
            registry,
            major: 1,
            minor: 0,
            patch: 0,
            contentHash: "sha256:v1");
        DefinitionRef versionTwo = RegisterDefinition(
            registry,
            major: 2,
            minor: 0,
            patch: 0,
            contentHash: "sha256:v2");

        Result<Unit> retireOne = registry.Retire(versionOne);
        Result<Unit> retireTwo = registry.Retire(versionTwo);

        Assert.True(retireOne.IsSuccess);
        Assert.False(retireTwo.IsSuccess);
        Assert.Equal(ErrorCode.ConcurrencyConflict, retireTwo.Error.Code);
    }

    private static DefinitionRef RegisterDefinition(
        DefinitionRegistry registry,
        string ns = "gsr.combat",
        string name = "weapon",
        int major = 1,
        int minor = 2,
        int patch = 3,
        string contentHash = "sha256:aaa")
    {
        DefinitionRef reference = Reference(ns, name, major, minor, patch, contentHash);
        DefinitionRecord definition = new(
            reference,
            new SchemaId("gsr.schema.weapon"),
            1,
            "gsr.test.module",
            false,
            new ReadOnlyMemory<byte>([1, 2, 3]));
        Result<Unit> result = registry.Register(definition);
        Assert.True(result.IsSuccess);
        return reference;
    }

    private static DefinitionRef Reference(
        string ns,
        string name,
        int major,
        int minor,
        int patch,
        string contentHash)
    {
        DefinitionId id = DefinitionId.Create(ns, name).Value;
        return new DefinitionRef(id, new DefinitionVersion(major, minor, patch), contentHash);
    }

    private static DefinitionReferenceDiagnostic Diagnostic(string kind, StableId id)
    {
        return new DefinitionReferenceDiagnostic(ObjectKindId.Create(kind).Value, id);
    }

    private sealed class StubReferenceChecker : IDefinitionReferenceChecker
    {
        private readonly Func<DefinitionRef, Result<IReadOnlyList<DefinitionReferenceDiagnostic>>> _handler;
        private readonly List<DefinitionRef> _requests = new();

        private StubReferenceChecker(
            Func<DefinitionRef, Result<IReadOnlyList<DefinitionReferenceDiagnostic>>> handler)
        {
            _handler = handler;
        }

        public IReadOnlyList<DefinitionRef> Requests => _requests;

        public Result<IReadOnlyList<DefinitionReferenceDiagnostic>> FindLiveReferences(DefinitionRef definition)
        {
            _requests.Add(definition);
            return _handler(definition);
        }

        public static StubReferenceChecker Empty()
        {
            return new StubReferenceChecker(
                static _ => Result<IReadOnlyList<DefinitionReferenceDiagnostic>>.Success(Array.Empty<DefinitionReferenceDiagnostic>()));
        }

        public static StubReferenceChecker With(IReadOnlyList<DefinitionReferenceDiagnostic> diagnostics)
        {
            return new StubReferenceChecker(
                _ => Result<IReadOnlyList<DefinitionReferenceDiagnostic>>.Success(diagnostics));
        }

        public static StubReferenceChecker Failing(GsrError error)
        {
            return new StubReferenceChecker(
                _ => Result<IReadOnlyList<DefinitionReferenceDiagnostic>>.Failure(error));
        }

        public static StubReferenceChecker SuccessWithNull()
        {
            return new StubReferenceChecker(
                static _ => Result<IReadOnlyList<DefinitionReferenceDiagnostic>>.Success(null!));
        }

        public static StubReferenceChecker ForReference(
            DefinitionRef target,
            IReadOnlyList<DefinitionReferenceDiagnostic> diagnostics)
        {
            return new StubReferenceChecker(
                definition => Result<IReadOnlyList<DefinitionReferenceDiagnostic>>.Success(
                    definition.Equals(target) ? diagnostics : Array.Empty<DefinitionReferenceDiagnostic>()));
        }
    }
}
