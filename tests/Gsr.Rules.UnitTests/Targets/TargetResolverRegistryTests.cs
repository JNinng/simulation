using System.Globalization;
using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Results;
using Gsr.Rules.Abstractions;
using Gsr.Rules.Runtime.Targets;
using Xunit;

namespace Gsr.Rules.UnitTests.Targets;

public sealed class TargetResolverRegistryTests
{
    [Fact]
    public void Register_ValidResolver_StoresResolverAndReturnsUnit()
    {
        TargetResolverRegistry registry = TargetTestData.Registry();
        StubTargetResolver resolver = StubTargetResolver.ForTargets(TargetTestData.ResolverId);

        Result<Unit> result = registry.Register(resolver);

        Assert.True(result.IsSuccess);
        Assert.Equal(Unit.Value, result.Value);
        Assert.True(registry.IsRegistered(new TargetResolverId(TargetTestData.ResolverId)));
        Assert.Same(resolver, registry.Get(new TargetResolverId(TargetTestData.ResolverId)).Value);
    }

    [Fact]
    public void Register_NullResolver_ReturnsInvalidArgument()
    {
        TargetResolverRegistry registry = TargetTestData.Registry();

        Result<Unit> result = registry.Register(null!);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.InvalidArgument, result.Error.Code);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("gsr test")]
    [InlineData("gsr\ttest")]
    public void Register_InvalidResolverKindIdentifier_ReturnsValidationFailed(string resolverId)
    {
        TargetResolverRegistry registry = TargetTestData.Registry();
        StubTargetResolver resolver = StubTargetResolver.ForTargets(resolverId);

        Result<Unit> result = registry.Register(resolver);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
        Assert.Empty(registry.ResolverIds);
    }

    [Fact]
    public void Register_NullResolverKindIdentifierValue_ReturnsValidationFailed()
    {
        TargetResolverRegistry registry = TargetTestData.Registry();
        StubTargetResolver resolver = StubTargetResolver.ForTargets(null!);

        Result<Unit> result = registry.Register(resolver);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Fact]
    public void Register_TooLongResolverKindIdentifier_ReturnsValidationFailed()
    {
        TargetResolverRegistry registry = TargetTestData.Registry();
        StubTargetResolver resolver = StubTargetResolver.ForTargets(new string('a', 257));

        Result<Unit> result = registry.Register(resolver);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Fact]
    public void Register_DuplicateKindIdentifier_ReturnsDuplicateIdentityAndKeepsFirst()
    {
        TargetResolverRegistry registry = TargetTestData.Registry();
        StubTargetResolver first = StubTargetResolver.ForTargets(TargetTestData.ResolverId);
        StubTargetResolver second = StubTargetResolver.ForTargets(TargetTestData.ResolverId);
        Assert.True(registry.Register(first).IsSuccess);

        Result<Unit> result = registry.Register(second);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.DuplicateIdentity, result.Error.Code);
        Assert.Same(first, registry.Get(new TargetResolverId(TargetTestData.ResolverId)).Value);
        Assert.Single(registry.ResolverIds);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("gsr test")]
    public void Get_InvalidResolverIdentifier_ReturnsInvalidArgument(string resolverId)
    {
        TargetResolverRegistry registry = TargetTestData.Registry();

        Result<ITargetResolver> result = registry.Get(new TargetResolverId(resolverId));

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.InvalidArgument, result.Error.Code);
        Assert.False(registry.IsRegistered(new TargetResolverId(resolverId)));
    }

    [Fact]
    public void Get_UnregisteredResolver_ReturnsNotFound()
    {
        TargetResolverRegistry registry = TargetTestData.Registry();

        Result<ITargetResolver> result = registry.Get(new TargetResolverId("gsr.test.missing"));

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.NotFound, result.Error.Code);
    }

    [Fact]
    public void Resolve_UnregisteredResolver_ReturnsNotFound()
    {
        TargetResolverRegistry registry = TargetTestData.Registry();
        FakeRuleQueryContext query = new();

        Result<TargetResolution> result = registry.Resolve(
            TargetTestData.Plan(),
            TargetTestData.Scope(),
            TargetTestData.Wakeup(),
            query);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.NotFound, result.Error.Code);
        Assert.Empty(query.IsAliveCalls);
    }

    [Fact]
    public void ResolverIds_RegisteredOutOfOrder_ReturnsOrdinalSortedSnapshot()
    {
        TargetResolverRegistry registry = TargetTestData.Registry();
        StubTargetResolver zulu = StubTargetResolver.ForTargets("gsr.z");
        StubTargetResolver upper = StubTargetResolver.ForTargets("gsr.M");
        StubTargetResolver alpha = StubTargetResolver.ForTargets("gsr.a");
        Assert.True(registry.Register(zulu).IsSuccess);
        Assert.True(registry.Register(upper).IsSuccess);
        Assert.True(registry.Register(alpha).IsSuccess);

        IReadOnlyList<TargetResolverId> ids = registry.ResolverIds;
        IReadOnlyList<ITargetResolver> resolvers = registry.Resolvers;

        Assert.Equal(
            new[] { "gsr.M", "gsr.a", "gsr.z" },
            ids.Select(static id => id.Value).ToArray());
        Assert.Equal(
            new ITargetResolver[] { upper, alpha, zulu },
            resolvers.ToArray());
    }

    [Fact]
    public void ResolverIds_SnapshotTakenBeforeRegistration_DoesNotChange()
    {
        TargetResolverRegistry registry = TargetTestData.Registry();
        Assert.True(registry.Register(StubTargetResolver.ForTargets("gsr.a")).IsSuccess);
        IReadOnlyList<TargetResolverId> snapshot = registry.ResolverIds;

        Assert.True(registry.Register(StubTargetResolver.ForTargets("gsr.b")).IsSuccess);

        Assert.Single(snapshot);
        Assert.Equal(2, registry.ResolverIds.Count);
    }

    [Fact]
    public void Constructor_NonPositiveMaximumTargetBudget_ThrowsArgumentOutOfRange()
    {
        TargetResolverOptions options = TargetTestData.Options(maximumTargetBudget: 0);

        Assert.Throws<ArgumentOutOfRangeException>(() => new TargetResolverRegistry(options));
    }

    [Fact]
    public void Constructor_NonPositiveMaximumParameterBytes_ThrowsArgumentOutOfRange()
    {
        TargetResolverOptions options = TargetTestData.Options(maximumParameterBytes: 0);

        Assert.Throws<ArgumentOutOfRangeException>(() => new TargetResolverRegistry(options));
    }

    [Fact]
    public void Constructor_UndefinedMissingPolicy_ThrowsArgumentException()
    {
        TargetResolverOptions options = TargetTestData.Options() with
        {
            MissingPolicy = (TargetMissingPolicy)99,
        };

        Assert.Throws<ArgumentException>(() => new TargetResolverRegistry(options));
    }

    [Fact]
    public void Constructor_EmptyRegisteredKind_ThrowsArgumentException()
    {
        TargetResolverOptions options = new()
        {
            RegisteredKinds = new HashSet<ObjectKindId> { default },
        };

        Assert.Throws<ArgumentException>(() => new TargetResolverRegistry(options));
    }

    [Fact]
    public void TargetResolverOptions_RegisteredKinds_IsDefensivelyCopied()
    {
        HashSet<ObjectKindId> kinds = new() { TargetTestData.EntityKind };
        TargetResolverOptions options = TargetTestData.Options() with
        {
            RegisteredKinds = kinds,
        };
        kinds.Clear();
        TargetResolverRegistry registry = new(options);
        ObjectRef target = TargetTestData.Ref(1);
        Assert.True(registry.Register(StubTargetResolver.ForTargets(TargetTestData.ResolverId, target)).IsSuccess);
        FakeRuleQueryContext query = new();
        query.SetAlive(target);

        Result<TargetResolution> result = registry.Resolve(
            TargetTestData.Plan(),
            TargetTestData.Scope(),
            TargetTestData.Wakeup(),
            query);

        Assert.True(result.IsSuccess);
        Assert.Equal(new[] { target }, result.Value.Snapshot.Targets.ToArray());
    }

    [Fact]
    public void ResolveAndRegister_ConcurrentWorkers_AreThreadSafeAndDeterministic()
    {
        const int WorkerCount = 48;
        TargetResolverRegistry registry = TargetTestData.Registry(maximumTargetBudget: 128);
        FakeRuleQueryContext query = new();
        ObjectRef[] targets = new ObjectRef[WorkerCount];
        for (int worker = 0; worker < WorkerCount; worker++)
        {
            targets[worker] = TargetTestData.Ref((ulong)(worker + 1));
            query.SetAlive(targets[worker]);
        }

        Parallel.For(0, WorkerCount, worker =>
        {
            string resolverId = "gsr.test.concurrent." +
                worker.ToString("D3", CultureInfo.InvariantCulture);
            Assert.True(registry.Register(StubTargetResolver.ForTargets(resolverId, targets[worker])).IsSuccess);

            Result<TargetResolution> result = registry.Resolve(
                TargetTestData.Plan(resolver: resolverId, maxTargets: 1),
                TargetTestData.Scope(),
                TargetTestData.Wakeup(subject: targets[worker]),
                query);
            Assert.True(result.IsSuccess);
            Assert.Equal(new[] { targets[worker] }, result.Value.Snapshot.Targets.ToArray());

            IReadOnlyList<TargetResolverId> ids = registry.ResolverIds;
            Assert.Equal(
                ids.OrderBy(static id => id.Value, StringComparer.Ordinal).ToArray(),
                ids.ToArray());
        });

        Assert.Equal(WorkerCount, registry.ResolverIds.Count);
        Assert.Equal(
            WorkerCount,
            registry.ResolverIds.Distinct().Count());
    }

    [Fact]
    public void Register_ConcurrentSameKindIdentifier_OnlyOneSucceeds()
    {
        const int WorkerCount = 32;
        TargetResolverRegistry registry = TargetTestData.Registry();
        int successCount = 0;
        int duplicateCount = 0;

        Parallel.For(0, WorkerCount, _ =>
        {
            Result<Unit> result = registry.Register(StubTargetResolver.ForTargets(TargetTestData.ResolverId));
            if (result.IsSuccess)
            {
                Interlocked.Increment(ref successCount);
            }
            else if (result.Error.Code == ErrorCode.DuplicateIdentity)
            {
                Interlocked.Increment(ref duplicateCount);
            }
        });

        Assert.Equal(1, successCount);
        Assert.Equal(WorkerCount - 1, duplicateCount);
        Assert.Single(registry.ResolverIds);
    }
}
