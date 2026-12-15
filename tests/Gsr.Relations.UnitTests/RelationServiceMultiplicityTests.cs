using Gsr.Abstractions.Results;
using Gsr.Abstractions.Identity;
using Gsr.Relations.Contracts;
using Xunit;

namespace Gsr.Relations.UnitTests;

public sealed class RelationServiceMultiplicityTests
{
    private static readonly RelationTypeId DefaultType = new(RelationTestSupport.DefaultType);

    [Fact]
    public void Add_ManyToMany_AllowsMultipleTargetsAndMultipleSources()
    {
        RelationService service = RelationTestSupport.Service(RelationTestSupport.Descriptor());
        ObjectRef source = RelationTestSupport.Ref(1);
        ObjectRef secondSource = RelationTestSupport.Ref(2);
        ObjectRef target = RelationTestSupport.Ref(10);
        ObjectRef secondTarget = RelationTestSupport.Ref(11);

        Assert.True(service.Add(
            RelationTestSupport.Edge(source, target, edgeId: 1),
            RelationTestSupport.Key("k1")).IsSuccess);
        Assert.True(service.Add(
            RelationTestSupport.Edge(source, secondTarget, edgeId: 2),
            RelationTestSupport.Key("k2")).IsSuccess);
        Result<RelationEdgeId> third = service.Add(
            RelationTestSupport.Edge(secondSource, target, edgeId: 3),
            RelationTestSupport.Key("k3"));

        Assert.True(third.IsSuccess);
        Assert.Equal(2, service.QueryOutgoing(source, DefaultType).Count);
        Assert.Equal(2, service.QueryIncoming(target, DefaultType).Count);
        Assert.True(service.ValidateIndexConsistency().IsSuccess);
    }

    [Fact]
    public void Add_ManyToManyUniqueSource_SecondOutgoingFromSameSource_ReturnsDomainRejected()
    {
        RelationService service = RelationTestSupport.Service(
            RelationTestSupport.Descriptor(uniqueKey: RelationUniqueKeyKind.Source));
        ObjectRef source = RelationTestSupport.Ref(1);
        Assert.True(service.Add(
            RelationTestSupport.Edge(source, RelationTestSupport.Ref(10), edgeId: 1),
            RelationTestSupport.Key("k1")).IsSuccess);

        Result<RelationEdgeId> result = service.Add(
            RelationTestSupport.Edge(source, RelationTestSupport.Ref(11), edgeId: 2),
            RelationTestSupport.Key("k2"));

        RelationTestSupport.AssertFailure(result, ErrorCode.DomainRejected, RelationErrorReasons.UniqueKeyConflict);
        Assert.Single(service.QueryOutgoing(source, DefaultType));
    }

    [Fact]
    public void Add_ManyToManyUniqueSource_DifferentSourcesSameTarget_Succeeds()
    {
        RelationService service = RelationTestSupport.Service(
            RelationTestSupport.Descriptor(uniqueKey: RelationUniqueKeyKind.Source));
        ObjectRef target = RelationTestSupport.Ref(10);

        Result<RelationEdgeId> first = service.Add(
            RelationTestSupport.Edge(RelationTestSupport.Ref(1), target, edgeId: 1),
            RelationTestSupport.Key("k1"));
        Result<RelationEdgeId> second = service.Add(
            RelationTestSupport.Edge(RelationTestSupport.Ref(2), target, edgeId: 2),
            RelationTestSupport.Key("k2"));

        Assert.True(first.IsSuccess);
        Assert.True(second.IsSuccess);
        Assert.Equal(2, service.QueryIncoming(target, DefaultType).Count);
    }

    [Fact]
    public void Add_ManyToManyUniqueTarget_SecondIncomingToSameTarget_ReturnsDomainRejected()
    {
        RelationService service = RelationTestSupport.Service(
            RelationTestSupport.Descriptor(uniqueKey: RelationUniqueKeyKind.Target));
        ObjectRef target = RelationTestSupport.Ref(10);
        Assert.True(service.Add(
            RelationTestSupport.Edge(RelationTestSupport.Ref(1), target, edgeId: 1),
            RelationTestSupport.Key("k1")).IsSuccess);

        Result<RelationEdgeId> result = service.Add(
            RelationTestSupport.Edge(RelationTestSupport.Ref(2), target, edgeId: 2),
            RelationTestSupport.Key("k2"));

        RelationTestSupport.AssertFailure(result, ErrorCode.DomainRejected, RelationErrorReasons.UniqueKeyConflict);
        Assert.Single(service.QueryIncoming(target, DefaultType));
    }

    [Fact]
    public void Add_ManyToManyUniqueTarget_SameSourceDifferentTargets_Succeeds()
    {
        RelationService service = RelationTestSupport.Service(
            RelationTestSupport.Descriptor(uniqueKey: RelationUniqueKeyKind.Target));
        ObjectRef source = RelationTestSupport.Ref(1);

        Result<RelationEdgeId> first = service.Add(
            RelationTestSupport.Edge(source, RelationTestSupport.Ref(10), edgeId: 1),
            RelationTestSupport.Key("k1"));
        Result<RelationEdgeId> second = service.Add(
            RelationTestSupport.Edge(source, RelationTestSupport.Ref(11), edgeId: 2),
            RelationTestSupport.Key("k2"));

        Assert.True(first.IsSuccess);
        Assert.True(second.IsSuccess);
        Assert.Equal(2, service.QueryOutgoing(source, DefaultType).Count);
    }

    [Fact]
    public void Add_OneToOne_SecondOutgoingFromSameSource_ReturnsMultiplicityConflict()
    {
        RelationService service = RelationTestSupport.Service(
            RelationTestSupport.Descriptor(
                multiplicity: RelationMultiplicity.OneToOne,
                uniqueKey: RelationUniqueKeyKind.None));
        ObjectRef source = RelationTestSupport.Ref(1);
        Assert.True(service.Add(
            RelationTestSupport.Edge(source, RelationTestSupport.Ref(10), edgeId: 1),
            RelationTestSupport.Key("k1")).IsSuccess);

        Result<RelationEdgeId> result = service.Add(
            RelationTestSupport.Edge(source, RelationTestSupport.Ref(11), edgeId: 2),
            RelationTestSupport.Key("k2"));

        RelationTestSupport.AssertFailure(result, ErrorCode.DomainRejected, RelationErrorReasons.MultiplicityConflict);
        Assert.Single(service.QueryOutgoing(source, DefaultType));
    }

    [Fact]
    public void Add_OneToOne_SecondIncomingToSameTarget_ReturnsMultiplicityConflict()
    {
        RelationService service = RelationTestSupport.Service(
            RelationTestSupport.Descriptor(
                multiplicity: RelationMultiplicity.OneToOne,
                uniqueKey: RelationUniqueKeyKind.None));
        ObjectRef target = RelationTestSupport.Ref(10);
        Assert.True(service.Add(
            RelationTestSupport.Edge(RelationTestSupport.Ref(1), target, edgeId: 1),
            RelationTestSupport.Key("k1")).IsSuccess);

        Result<RelationEdgeId> result = service.Add(
            RelationTestSupport.Edge(RelationTestSupport.Ref(2), target, edgeId: 2),
            RelationTestSupport.Key("k2"));

        RelationTestSupport.AssertFailure(result, ErrorCode.DomainRejected, RelationErrorReasons.MultiplicityConflict);
        Assert.Single(service.QueryIncoming(target, DefaultType));
    }

    [Fact]
    public void Add_OneToOne_SelfEdgeAllowed_BlocksSecondSelfEdgeForSameEndpoint()
    {
        RelationService service = RelationTestSupport.Service(
            RelationTestSupport.Descriptor(
                multiplicity: RelationMultiplicity.OneToOne,
                uniqueKey: RelationUniqueKeyKind.None,
                allowSelfEdge: true));
        ObjectRef endpoint = RelationTestSupport.Ref(1);
        Assert.True(service.Add(
            RelationTestSupport.Edge(endpoint, endpoint, edgeId: 1),
            RelationTestSupport.Key("k1")).IsSuccess);

        Result<RelationEdgeId> result = service.Add(
            RelationTestSupport.Edge(endpoint, endpoint, edgeId: 2),
            RelationTestSupport.Key("k2"));

        RelationTestSupport.AssertFailure(result, ErrorCode.DomainRejected, RelationErrorReasons.MultiplicityConflict);
    }

    [Fact]
    public void Add_OneToMany_MultipleTargetsFromSameSource_Succeeds()
    {
        RelationService service = RelationTestSupport.Service(
            RelationTestSupport.Descriptor(
                multiplicity: RelationMultiplicity.OneToMany,
                uniqueKey: RelationUniqueKeyKind.SourceTarget));
        ObjectRef source = RelationTestSupport.Ref(1);

        Result<RelationEdgeId> first = service.Add(
            RelationTestSupport.Edge(source, RelationTestSupport.Ref(10), edgeId: 1),
            RelationTestSupport.Key("k1"));
        Result<RelationEdgeId> second = service.Add(
            RelationTestSupport.Edge(source, RelationTestSupport.Ref(11), edgeId: 2),
            RelationTestSupport.Key("k2"));

        Assert.True(first.IsSuccess);
        Assert.True(second.IsSuccess);
        Assert.Equal(2, service.QueryOutgoing(source, DefaultType).Count);
        Assert.True(service.ValidateIndexConsistency().IsSuccess);
    }

    [Fact]
    public void Add_OneToMany_SecondIncomingToSameTarget_ReturnsMultiplicityConflict()
    {
        RelationService service = RelationTestSupport.Service(
            RelationTestSupport.Descriptor(
                multiplicity: RelationMultiplicity.OneToMany,
                uniqueKey: RelationUniqueKeyKind.SourceTarget));
        ObjectRef target = RelationTestSupport.Ref(10);
        Assert.True(service.Add(
            RelationTestSupport.Edge(RelationTestSupport.Ref(1), target, edgeId: 1),
            RelationTestSupport.Key("k1")).IsSuccess);

        Result<RelationEdgeId> result = service.Add(
            RelationTestSupport.Edge(RelationTestSupport.Ref(2), target, edgeId: 2),
            RelationTestSupport.Key("k2"));

        RelationTestSupport.AssertFailure(result, ErrorCode.DomainRejected, RelationErrorReasons.MultiplicityConflict);
        Assert.Single(service.QueryIncoming(target, DefaultType));
        Assert.Empty(service.QueryOutgoing(RelationTestSupport.Ref(2), DefaultType));
    }

    [Fact]
    public void Add_OneToMany_DuplicateSourceTargetPair_ReturnsMultiplicityConflict()
    {
        RelationService service = RelationTestSupport.Service(
            RelationTestSupport.Descriptor(
                multiplicity: RelationMultiplicity.OneToMany,
                uniqueKey: RelationUniqueKeyKind.None));
        ObjectRef source = RelationTestSupport.Ref(1);
        ObjectRef target = RelationTestSupport.Ref(10);
        Assert.True(service.Add(
            RelationTestSupport.Edge(source, target, edgeId: 1),
            RelationTestSupport.Key("k1")).IsSuccess);

        Result<RelationEdgeId> result = service.Add(
            RelationTestSupport.Edge(source, target, edgeId: 2),
            RelationTestSupport.Key("k2"));

        RelationTestSupport.AssertFailure(result, ErrorCode.DomainRejected, RelationErrorReasons.MultiplicityConflict);
        Assert.Single(service.QueryOutgoing(source, DefaultType));
    }

    [Fact]
    public void Add_OneToMany_ManySourcesDifferentTargets_Succeeds()
    {
        RelationService service = RelationTestSupport.Service(
            RelationTestSupport.Descriptor(
                multiplicity: RelationMultiplicity.OneToMany,
                uniqueKey: RelationUniqueKeyKind.Target));

        Result<RelationEdgeId> first = service.Add(
            RelationTestSupport.Edge(RelationTestSupport.Ref(1), RelationTestSupport.Ref(10), edgeId: 1),
            RelationTestSupport.Key("k1"));
        Result<RelationEdgeId> second = service.Add(
            RelationTestSupport.Edge(RelationTestSupport.Ref(2), RelationTestSupport.Ref(11), edgeId: 2),
            RelationTestSupport.Key("k2"));

        Assert.True(first.IsSuccess);
        Assert.True(second.IsSuccess);
        Assert.True(service.GetEdge(new RelationEdgeId(new StableId(9, 1))).IsSuccess);
        Assert.True(service.GetEdge(new RelationEdgeId(new StableId(9, 2))).IsSuccess);
    }

    [Fact]
    public void Add_MultiplicityConflict_LeavesStoreIndexesAndUniqueKeysUnchanged()
    {
        RelationService service = RelationTestSupport.Service(
            RelationTestSupport.Descriptor(
                multiplicity: RelationMultiplicity.OneToOne,
                uniqueKey: RelationUniqueKeyKind.SourceTarget));
        ObjectRef source = RelationTestSupport.Ref(1);
        ObjectRef target = RelationTestSupport.Ref(10);
        Assert.True(service.Add(
            RelationTestSupport.Edge(source, target, edgeId: 1),
            RelationTestSupport.Key("k1")).IsSuccess);

        Assert.False(service.Add(
            RelationTestSupport.Edge(source, RelationTestSupport.Ref(11), edgeId: 2),
            RelationTestSupport.Key("k2")).IsSuccess);
        Assert.False(service.Add(
            RelationTestSupport.Edge(RelationTestSupport.Ref(2), target, edgeId: 3),
            RelationTestSupport.Key("k3")).IsSuccess);

        Assert.Single(service.QueryOutgoing(source, DefaultType));
        Assert.Single(service.QueryIncoming(target, DefaultType));
        Assert.Empty(service.QueryOutgoing(RelationTestSupport.Ref(2), DefaultType));
        Assert.True(service.ValidateIndexConsistency().IsSuccess);
    }
}
