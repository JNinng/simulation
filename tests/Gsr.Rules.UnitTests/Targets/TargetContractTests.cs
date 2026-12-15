using System.Reflection;
using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Results;
using Gsr.Rules.Abstractions;
using Gsr.Rules.Runtime.Instances;
using Gsr.Rules.Runtime.Targets;
using Gsr.Rules.Runtime.Triggers;
using Xunit;

namespace Gsr.Rules.UnitTests.Targets;

public sealed class TargetContractTests
{
    [Fact]
    public void ITargetResolver_PublicShape_MatchesApiRule004()
    {
        Type type = typeof(ITargetResolver);

        PropertyInfo resolverKindProperty = type.GetProperty("ResolverKindId")!;
        Assert.Equal(typeof(TargetResolverId), resolverKindProperty.PropertyType);
        Assert.True(resolverKindProperty.GetMethod!.IsPublic);

        MethodInfo resolve = type.GetMethod("Resolve")!;
        Assert.Equal(typeof(Result<TargetSnapshot>), resolve.ReturnType);
        ParameterInfo[] parameters = resolve.GetParameters();
        Assert.Equal(4, parameters.Length);
        Assert.True(parameters[0].ParameterType.IsByRef);
        Assert.True(parameters[0].IsIn);
        Assert.Equal(typeof(TargetQueryPlan), parameters[0].ParameterType.GetElementType());
        Assert.True(parameters[1].ParameterType.IsByRef);
        Assert.True(parameters[1].IsIn);
        Assert.Equal(typeof(RuleScope), parameters[1].ParameterType.GetElementType());
        Assert.True(parameters[2].ParameterType.IsByRef);
        Assert.True(parameters[2].IsIn);
        Assert.Equal(typeof(RuleWakeup), parameters[2].ParameterType.GetElementType());
        Assert.Equal(typeof(IRuleQueryContext), parameters[3].ParameterType);
    }

    [Fact]
    public void TargetSnapshot_Construction_PreservesFieldsAndDefensivelyCopiesTargets()
    {
        ObjectRef first = TargetTestData.Ref(1);
        ObjectRef second = TargetTestData.Ref(2);
        List<ObjectRef> targets = new() { first, second };

        TargetSnapshot snapshot = new(9, targets, "sha256:abc");
        targets.Clear();

        Assert.Equal(9, snapshot.CapturedTick);
        Assert.Equal(new[] { first, second }, snapshot.Targets.ToArray());
        Assert.Equal("sha256:abc", snapshot.QueryPlanHash);
    }

    [Fact]
    public void TargetSnapshot_EquivalentContent_IsValueEqualWithEqualHashCode()
    {
        ObjectRef target = TargetTestData.Ref(1);
        TargetSnapshot first = new(9, new[] { target }, "sha256:abc");
        TargetSnapshot second = new(9, new[] { target }, "sha256:abc");

        Assert.Equal(first, second);
        Assert.Equal(first.GetHashCode(), second.GetHashCode());
    }

    [Fact]
    public void TargetSnapshot_DifferentTargets_IsNotEqual()
    {
        TargetSnapshot first = new(9, new[] { TargetTestData.Ref(1) }, "sha256:abc");
        TargetSnapshot second = new(9, new[] { TargetTestData.Ref(2) }, "sha256:abc");

        Assert.NotEqual(first, second);
    }

    [Fact]
    public void TargetResolution_Construction_PreservesSnapshotAndDefensivelyCopiesDiagnostics()
    {
        TargetSnapshot snapshot = new(7, new[] { TargetTestData.Ref(1) }, "sha256:abc");
        List<RuleDiagnostic> diagnostics = new()
        {
            new RuleDiagnostic("TARGET_TEST", "message", "/targets", false),
        };

        TargetResolution resolution = new(snapshot, diagnostics);
        diagnostics.Clear();

        Assert.Same(snapshot, resolution.Snapshot);
        Assert.Single(resolution.Diagnostics);
    }

    [Fact]
    public void TargetResolution_TruncatedDiagnostic_ReportsWasTruncated()
    {
        TargetSnapshot snapshot = new(7, Array.Empty<ObjectRef>(), "sha256:abc");
        TargetResolution truncated = new(
            snapshot,
            new[]
            {
                new RuleDiagnostic(
                    TargetResolution.TruncatedDiagnosticCode,
                    "truncated",
                    "/targets",
                    false),
            });
        TargetResolution plain = new(snapshot, Array.Empty<RuleDiagnostic>());

        Assert.True(truncated.WasTruncated);
        Assert.False(plain.WasTruncated);
    }

    [Fact]
    public void ITargetResolver_Assembly_IsRulesAbstractions()
    {
        Assembly assembly = typeof(ITargetResolver).Assembly;

        Assert.Equal("Gsr.Rules.Abstractions", assembly.GetName().Name);
        Assert.Equal("Gsr.Rules.Abstractions", typeof(TargetSnapshot).Namespace);
        Assert.Equal("Gsr.Rules.Abstractions", typeof(TargetQueryPlan).Namespace);
    }

    [Fact]
    public void ITriggerIndex_AfterMigration_LivesInRulesAbstractionsAndIsImplementedByRuntime()
    {
        Assembly assembly = typeof(ITriggerIndex).Assembly;

        Assert.Equal("Gsr.Rules.Abstractions", assembly.GetName().Name);
        Assert.Equal("Gsr.Rules.Abstractions", typeof(ITriggerIndex).Namespace);
        Assert.True(typeof(ITriggerIndex).IsAssignableFrom(typeof(TriggerIndex)));
        Assert.Equal("Gsr.Rules.Runtime", typeof(TriggerIndex).Assembly.GetName().Name);
    }

    [Fact]
    public void IRuleInstanceStore_AfterMigration_LivesInRulesAbstractionsAndIsImplementedByRuntime()
    {
        Assembly assembly = typeof(IRuleInstanceStore).Assembly;

        Assert.Equal("Gsr.Rules.Abstractions", assembly.GetName().Name);
        Assert.Equal("Gsr.Rules.Abstractions", typeof(IRuleInstanceStore).Namespace);
        Assert.True(typeof(IRuleInstanceStore).IsAssignableFrom(typeof(RuleInstanceStore)));
    }

    [Fact]
    public void ITriggerIndex_MigratedMethods_PreserveExactApiRule003Signatures()
    {
        Type type = typeof(ITriggerIndex);

        MethodInfo subscribe = type.GetMethod("Subscribe")!;
        Assert.Equal(typeof(Result<Unit>), subscribe.ReturnType);
        Assert.Equal(
            new[] { typeof(StableId), typeof(TriggerSubscription) },
            subscribe.GetParameters().Select(parameter => parameter.ParameterType).ToArray());

        MethodInfo unsubscribe = type.GetMethod("Unsubscribe")!;
        Assert.Equal(typeof(Result<Unit>), unsubscribe.ReturnType);
        Assert.Equal(
            new[] { typeof(StableId), typeof(string) },
            unsubscribe.GetParameters().Select(parameter => parameter.ParameterType).ToArray());

        MethodInfo findCandidates = type.GetMethod("FindCandidates")!;
        Assert.Equal(typeof(IReadOnlyList<StableId>), findCandidates.ReturnType);
        ParameterInfo signal = Assert.Single(findCandidates.GetParameters());
        Assert.True(signal.ParameterType.IsByRef);
        Assert.Equal(typeof(TriggerSignal), signal.ParameterType.GetElementType());
    }

    [Fact]
    public void IRuleInstanceStore_MigratedMethods_PreserveExactApiRule003Signatures()
    {
        Type type = typeof(IRuleInstanceStore);

        MethodInfo get = type.GetMethod("Get")!;
        Assert.Equal(typeof(Result<RuleInstanceRecord>), get.ReturnType);
        Assert.Equal(
            new[] { typeof(StableId) },
            get.GetParameters().Select(parameter => parameter.ParameterType).ToArray());

        MethodInfo add = type.GetMethod("Add")!;
        Assert.Equal(typeof(Result<Unit>), add.ReturnType);
        Assert.Equal(
            new[] { typeof(RuleInstanceRecord) },
            add.GetParameters().Select(parameter => parameter.ParameterType).ToArray());

        MethodInfo update = type.GetMethod("Update")!;
        Assert.Equal(typeof(Result<Unit>), update.ReturnType);
        Assert.Equal(
            new[] { typeof(RuleInstanceRecord), typeof(RuleInstanceRecord) },
            update.GetParameters().Select(parameter => parameter.ParameterType).ToArray());

        MethodInfo remove = type.GetMethod("Remove")!;
        Assert.Equal(typeof(Result<Unit>), remove.ReturnType);
        Assert.Equal(
            new[] { typeof(StableId) },
            remove.GetParameters().Select(parameter => parameter.ParameterType).ToArray());
    }
}
