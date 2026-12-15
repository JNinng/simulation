using Gsr.Abstractions.Commands;
using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Messages;
using Gsr.Abstractions.Serialization;
using Gsr.Diagnostics.Contracts;
using Gsr.Diagnostics.Runtime;
using Gsr.Events.Contracts;
using Gsr.Scheduling.Contracts;
using Xunit;

namespace Gsr.Diagnostics.UnitTests;

internal static class DiagnosticTestData
{
    public static readonly StableId StableA = new(0x0102030405060708UL, 0x1112131415161718UL);

    public static readonly StableId StableB = new(0x2122232425262728UL, 0x3132333435363738UL);

    public static CausalityId Causality => new(StableA);

    public static CommandId CommandId => new(StableA);

    public static EventId EventId => new(StableA);

    public static EventId ParentEventId => new(StableB);

    public static WorldId World => new(0x4142434445464748UL, 0x5152535455565758UL);

    public static ObjectRef Source =>
        ObjectRef.Create(World, ObjectKindId.Create("entity").Value, StableB).Value;

    public static TraceId Trace => TraceCorrelation.FromCausality(Causality);

    public static TraceRecord Record(
        long tick = 1,
        string operation = "operation",
        TraceId? traceId = null,
        CausalityId? causality = null,
        string? parentOperation = null,
        long durationTicks = 0,
        DiagnosticSeverity severity = DiagnosticSeverity.Info,
        IReadOnlyDictionary<string, string>? tags = null) =>
        new(
            traceId ?? Trace,
            tick,
            "test.category",
            operation,
            "test.owner",
            causality,
            parentOperation,
            durationTicks,
            severity,
            tags ?? new Dictionary<string, string>());

    public static EventEnvelope Envelope(CausalityId causality, long tick = 10) =>
        new(
            Id: EventId,
            Type: new EventTypeId("test.fire-damage-resolved"),
            World: World,
            SimulationTick: tick,
            TimeDomain: new TimeDomainId("game"),
            DomainTimestamp: tick * 2,
            Source: Source,
            Causality: causality,
            ParentEvent: ParentEventId,
            CausalDepth: 2,
            Sequence: 7,
            Schema: new SchemaId("gsr.event.test-fire-damage-resolved"),
            SchemaVersion: 1,
            Payload: ReadOnlyMemory<byte>.Empty);
}

public sealed class TraceCorrelationTests
{
    [Fact]
    public void TraceCorrelation_FromCausality_KnownIdentity_MatchesGoldenTraceId()
    {
        TraceId traceId = TraceCorrelation.FromCausality(DiagnosticTestData.Causality);

        Assert.Equal(new StableId(0x1BC106FDBCF1F1B0UL, 0x7C78B860AE1E0F4EUL), traceId.Value);
    }

    [Fact]
    public void TraceCorrelation_FromCausality_RepeatedCalls_ReturnsSameTraceId()
    {
        TraceId first = TraceCorrelation.FromCausality(DiagnosticTestData.Causality);
        TraceId second = TraceCorrelation.FromCausality(DiagnosticTestData.Causality);

        Assert.Equal(first, second);
    }

    [Fact]
    public void TraceCorrelation_FromCommand_KnownIdentity_MatchesGoldenTraceId()
    {
        TraceId traceId = TraceCorrelation.FromCommand(DiagnosticTestData.CommandId);

        Assert.Equal(new StableId(0x86C2B46146B561BEUL, 0xE90C4871EE7E7757UL), traceId.Value);
    }

    [Fact]
    public void TraceCorrelation_FromEvent_KnownIdentity_MatchesGoldenTraceId()
    {
        TraceId traceId = TraceCorrelation.FromEvent(DiagnosticTestData.EventId);

        Assert.Equal(new StableId(0x80462EB8913D2F4CUL, 0x484628EAE082A50CUL), traceId.Value);
    }

    [Fact]
    public void TraceCorrelation_FromProcessorString_KnownIdentity_MatchesGoldenTraceId()
    {
        TraceId traceId = TraceCorrelation.FromProcessor("movement.processor");

        Assert.Equal(new StableId(0xA9B779A7614A40B0UL, 0xBC6BF99204AD36A0UL), traceId.Value);
    }

    [Fact]
    public void TraceCorrelation_FromProcessorDescriptor_KnownIdentity_MatchesGoldenTraceId()
    {
        ProcessorDescriptor descriptor = CreateProcessorDescriptor();

        TraceId traceId = TraceCorrelation.FromProcessor(descriptor);

        Assert.Equal(new StableId(0x5934CE5C6488D0CFUL, 0x66BF0190684DD043UL), traceId.Value);
    }

    [Fact]
    public void TraceCorrelation_SameStableIdAcrossStages_ProducesDistinctTraceIds()
    {
        TraceId causality = TraceCorrelation.FromCausality(DiagnosticTestData.Causality);
        TraceId command = TraceCorrelation.FromCommand(DiagnosticTestData.CommandId);
        TraceId eventId = TraceCorrelation.FromEvent(DiagnosticTestData.EventId);

        Assert.NotEqual(causality, command);
        Assert.NotEqual(causality, eventId);
        Assert.NotEqual(command, eventId);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void TraceCorrelation_FromProcessor_InvalidIdentifier_ThrowsArgumentException(string? processorId)
    {
        Assert.Throws<ArgumentException>(() => TraceCorrelation.FromProcessor(processorId!));
    }

    [Fact]
    public void TraceCorrelation_FormatStableId_KnownIdentity_ReturnsFixedWidthLowercaseHex()
    {
        string formatted = TraceCorrelation.FormatStableId(DiagnosticTestData.StableA);

        Assert.Equal("01020304050607081112131415161718", formatted);
        Assert.Equal(32, formatted.Length);
    }

    [Fact]
    public void TraceId_CompareTo_DifferentHighOrLow_OrdersByHighThenLow()
    {
        TraceId first = new(new StableId(1, 2));
        TraceId sameHighGreaterLow = new(new StableId(1, 3));
        TraceId greaterHigh = new(new StableId(2, 0));

        Assert.True(first.CompareTo(sameHighGreaterLow) < 0);
        Assert.True(sameHighGreaterLow.CompareTo(greaterHigh) < 0);
        Assert.Equal(0, first.CompareTo(new TraceId(new StableId(1, 2))));
    }

    [Fact]
    public void TraceId_Default_IsEmpty_ReturnsTrue()
    {
        TraceId traceId = default;

        Assert.True(traceId.IsEmpty);
    }

    [Fact]
    public void TraceRecordBuilder_StageFactories_ShareCausalityTraceId()
    {
        CausalityId causality = DiagnosticTestData.Causality;
        TraceId expected = TraceCorrelation.FromCausality(causality);
        EventEnvelope envelope = DiagnosticTestData.Envelope(causality);
        TraceRecord[] records =
        [
            TraceRecordBuilder.ForProcessor(10, causality, "movement.processor", "execute", "system.movement").Build(),
            TraceRecordBuilder.ForCommand(
                expected,
                10,
                causality,
                DiagnosticTestData.CommandId,
                "commit",
                "system.commands").Build(),
            TraceRecordBuilder.ForEvent(envelope, "dispatch", "system.events").Build(),
            TraceRecordBuilder.ForRule(10, causality, "rule.fire", "evaluate", "system.rules").Build(),
            TraceRecordBuilder.ForTransaction(
                expected,
                10,
                causality,
                "transaction.1",
                "commit",
                "system.transactions").Build(),
        ];

        Assert.All(records, record => Assert.Equal(expected, record.TraceId));
        Assert.All(records, record => Assert.Equal(causality, record.Causality));
    }

    [Fact]
    public void TraceRecordBuilder_WithParentOperation_LinksOperationChain()
    {
        CausalityId causality = DiagnosticTestData.Causality;
        TraceId traceId = TraceCorrelation.FromCausality(causality);
        EventEnvelope envelope = DiagnosticTestData.Envelope(causality);

        TraceRecord processor = TraceRecordBuilder
            .ForProcessor(10, causality, "movement.processor", "execute", "system.movement")
            .WithParentOperation("tick.advance")
            .Build();
        TraceRecord command = TraceRecordBuilder
            .ForCommand(traceId, 10, causality, DiagnosticTestData.CommandId, "commit", "system.commands")
            .WithParentOperation("processor.execute")
            .Build();
        TraceRecord eventRecord = TraceRecordBuilder
            .ForEvent(envelope, "dispatch", "system.events")
            .WithParentOperation("command.commit")
            .Build();
        TraceRecord rule = TraceRecordBuilder
            .ForRule(10, causality, "rule.fire", "evaluate", "system.rules")
            .WithParentOperation("event.dispatch")
            .Build();
        TraceRecord transaction = TraceRecordBuilder
            .ForTransaction(traceId, 10, causality, "transaction.1", "commit", "system.transactions")
            .WithParentOperation("rule.evaluate")
            .Build();

        Assert.Equal("tick.advance", processor.ParentOperation);
        Assert.Equal("processor.execute", command.ParentOperation);
        Assert.Equal("command.commit", eventRecord.ParentOperation);
        Assert.Equal("event.dispatch", rule.ParentOperation);
        Assert.Equal("rule.evaluate", transaction.ParentOperation);
    }

    [Fact]
    public void TraceRecordBuilder_StageFactories_EmitStageCorrelationTags()
    {
        CausalityId causality = DiagnosticTestData.Causality;
        TraceId traceId = TraceCorrelation.FromCausality(causality);
        EventEnvelope envelope = DiagnosticTestData.Envelope(causality);

        TraceRecord processor = TraceRecordBuilder
            .ForProcessor(10, causality, "movement.processor", "execute", "system.movement")
            .Build();
        TraceRecord command = TraceRecordBuilder
            .ForCommand(traceId, 10, causality, DiagnosticTestData.CommandId, "commit", "system.commands")
            .Build();
        TraceRecord eventRecord = TraceRecordBuilder
            .ForEvent(envelope, "dispatch", "system.events")
            .Build();
        TraceRecord rule = TraceRecordBuilder
            .ForRule(10, causality, "rule.fire", "evaluate", "system.rules")
            .Build();
        TraceRecord transaction = TraceRecordBuilder
            .ForTransaction(traceId, 10, causality, "transaction.1", "commit", "system.transactions")
            .Build();

        string causalityText = "01020304050607081112131415161718";
        string stableBText = "21222324252627283132333435363738";
        Assert.Equal(causalityText, processor.Tags[TraceTagKeys.CausalityId]);
        Assert.Equal("movement.processor", processor.Tags[TraceTagKeys.ProcessorId]);
        Assert.Equal(causalityText, command.Tags[TraceTagKeys.CausalityId]);
        Assert.Equal(causalityText, command.Tags[TraceTagKeys.CommandId]);
        Assert.Equal(causalityText, eventRecord.Tags[TraceTagKeys.CausalityId]);
        Assert.Equal(causalityText, eventRecord.Tags[TraceTagKeys.EventId]);
        Assert.Equal("test.fire-damage-resolved", eventRecord.Tags[TraceTagKeys.EventTypeId]);
        Assert.Equal(stableBText, eventRecord.Tags[TraceTagKeys.ParentEventId]);
        Assert.Equal("2", eventRecord.Tags[TraceTagKeys.CausalDepth]);
        Assert.Equal("7", eventRecord.Tags[TraceTagKeys.EventSequence]);
        Assert.Equal(stableBText, eventRecord.Tags[TraceTagKeys.SourceStableId]);
        Assert.Equal(causalityText, rule.Tags[TraceTagKeys.CausalityId]);
        Assert.Equal("rule.fire", rule.Tags[TraceTagKeys.RuleId]);
        Assert.Equal(causalityText, transaction.Tags[TraceTagKeys.CausalityId]);
        Assert.Equal("transaction.1", transaction.Tags[TraceTagKeys.TransactionId]);
    }

    [Fact]
    public void TraceRecordBuilder_WithProcessorDescriptor_EmitsSystemAndProcessorIds()
    {
        TraceRecord record = new TraceRecordBuilder(
                DiagnosticTestData.Trace,
                1,
                "test",
                "operation",
                "owner")
            .WithProcessor(CreateProcessorDescriptor())
            .Build();

        Assert.Equal("core.movement", record.Tags[TraceTagKeys.SystemId]);
        Assert.Equal("movement.processor", record.Tags[TraceTagKeys.ProcessorId]);
    }

    [Fact]
    public void TraceRecordBuilder_TagsInsertedReverseOrder_EmitOrdinalSortedKeys()
    {
        TraceRecord record = new TraceRecordBuilder(
                DiagnosticTestData.Trace,
                1,
                "test",
                "operation",
                "owner")
            .WithTag("z", "1")
            .WithTag("a", "2")
            .WithTag("m", "3")
            .Build();

        Assert.Equal(new[] { "a", "m", "z" }, record.Tags.Keys.ToArray());
        Assert.Equal("2", record.Tags["a"]);
        Assert.Equal("3", record.Tags["m"]);
        Assert.Equal("1", record.Tags["z"]);
    }

    [Fact]
    public void TraceRecordBuilder_WithTagsDifferentDictionaryOrder_ProducesSameOrderedTags()
    {
        IReadOnlyDictionary<string, string> forward = new Dictionary<string, string>
        {
            ["b"] = "2",
            ["a"] = "1",
        };
        IReadOnlyDictionary<string, string> reverse = new Dictionary<string, string>
        {
            ["a"] = "1",
            ["b"] = "2",
        };

        TraceRecord first = new TraceRecordBuilder(DiagnosticTestData.Trace, 1, "test", "operation", "owner")
            .WithTags(forward)
            .Build();
        TraceRecord second = new TraceRecordBuilder(DiagnosticTestData.Trace, 1, "test", "operation", "owner")
            .WithTags(reverse)
            .Build();

        Assert.Equal(new[] { "a", "b" }, first.Tags.Keys.ToArray());
        Assert.Equal(new[] { "a", "b" }, second.Tags.Keys.ToArray());
        Assert.Equal("1", first.Tags["a"]);
        Assert.Equal("2", first.Tags["b"]);
        Assert.Equal("1", second.Tags["a"]);
        Assert.Equal("2", second.Tags["b"]);
    }

    [Fact]
    public void TraceRecordBuilder_Build_ReturnsImmutableTagsSnapshot()
    {
        TraceRecordBuilder builder = new TraceRecordBuilder(
                DiagnosticTestData.Trace,
                1,
                "test",
                "operation",
                "owner")
            .WithTag("a", "1");
        TraceRecord first = builder.Build();

        builder.WithTag("a", "2").WithTag("b", "3");
        TraceRecord second = builder.Build();

        Assert.Single(first.Tags);
        Assert.Equal("1", first.Tags["a"]);
        Assert.Equal(2, second.Tags.Count);
        Assert.Equal("2", second.Tags["a"]);
    }

    [Fact]
    public void TraceRecordBuilder_WithDurationTicks_Negative_ThrowsArgumentOutOfRangeException()
    {
        TraceRecordBuilder builder = new TraceRecordBuilder(
            DiagnosticTestData.Trace,
            1,
            "test",
            "operation",
            "owner");

        Assert.Throws<ArgumentOutOfRangeException>(() => builder.WithDurationTicks(-1));
    }

    [Fact]
    public void TraceRecordBuilder_WithSeverity_UndefinedValue_ThrowsArgumentOutOfRangeException()
    {
        TraceRecordBuilder builder = new TraceRecordBuilder(
            DiagnosticTestData.Trace,
            1,
            "test",
            "operation",
            "owner");

        Assert.Throws<ArgumentOutOfRangeException>(() => builder.WithSeverity((DiagnosticSeverity)99));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void TraceRecordBuilder_Constructor_WhitespaceCategory_ThrowsArgumentException(string? category)
    {
        Assert.Throws<ArgumentException>(
            () => new TraceRecordBuilder(
                DiagnosticTestData.Trace,
                1,
                category!,
                "operation",
                "owner"));
    }

    [Fact]
    public void TraceRecordBuilder_WithCommand_EmptyCommandId_ThrowsArgumentException()
    {
        TraceRecordBuilder builder = new TraceRecordBuilder(
            DiagnosticTestData.Trace,
            1,
            "test",
            "operation",
            "owner");

        Assert.Throws<ArgumentException>(() => builder.WithCommand(default));
    }

    [Fact]
    public void TraceRecordBuilder_WithEvent_EmptyEventId_ThrowsArgumentException()
    {
        TraceRecordBuilder builder = new TraceRecordBuilder(
            DiagnosticTestData.Trace,
            1,
            "test",
            "operation",
            "owner");

        Assert.Throws<ArgumentException>(() => builder.WithEvent(default(EventId)));
    }

    [Fact]
    public void TraceRecordBuilder_WithTag_NullValue_ThrowsArgumentNullException()
    {
        TraceRecordBuilder builder = new TraceRecordBuilder(
            DiagnosticTestData.Trace,
            1,
            "test",
            "operation",
            "owner");

        Assert.Throws<ArgumentNullException>(() => builder.WithTag("key", null!));
    }

    [Fact]
    public void TraceRecordBuilder_WithQueueDepth_NegativeDepth_ThrowsArgumentOutOfRangeException()
    {
        TraceRecordBuilder builder = new TraceRecordBuilder(
            DiagnosticTestData.Trace,
            1,
            "test",
            "operation",
            "owner");

        Assert.Throws<ArgumentOutOfRangeException>(() => builder.WithQueueDepth("commands", -1));
    }

    [Fact]
    public void TraceRecordBuilder_WithQueueDepth_NonPositiveCapacity_ThrowsArgumentOutOfRangeException()
    {
        TraceRecordBuilder builder = new TraceRecordBuilder(
            DiagnosticTestData.Trace,
            1,
            "test",
            "operation",
            "owner");

        Assert.Throws<ArgumentOutOfRangeException>(() => builder.WithQueueDepth("commands", 0, 0));
    }

    [Fact]
    public void SimulationDiagnostics_PhaseDuration_RecordsStageDurationAndParent()
    {
        TraceRecord record = SimulationDiagnostics.PhaseDuration(
            DiagnosticTestData.Trace,
            15,
            DiagnosticTestData.Causality,
            "system.phase",
            "commit",
            "phase.commit",
            12,
            parentOperation: "tick.advance");

        Assert.Equal(TraceCategories.Phase, record.Category);
        Assert.Equal("phase.commit", record.Operation);
        Assert.Equal(12, record.DurationTicks);
        Assert.Equal(DiagnosticSeverity.Info, record.Severity);
        Assert.Equal("tick.advance", record.ParentOperation);
        Assert.Equal("commit", record.Tags[TraceTagKeys.Stage]);
        Assert.Equal("01020304050607081112131415161718", record.Tags[TraceTagKeys.CausalityId]);
        Assert.Equal(new[] { "causality.id", "stage" }, record.Tags.Keys.ToArray());
    }

    [Fact]
    public void SimulationDiagnostics_QueueDepth_RecordsQueueTags()
    {
        TraceRecord record = SimulationDiagnostics.QueueDepth(
            DiagnosticTestData.Trace,
            15,
            causality: null,
            "system.events",
            "event.queue",
            5,
            64);

        Assert.Equal(TraceCategories.Queue, record.Category);
        Assert.Equal("queue.depth", record.Operation);
        Assert.Equal(DiagnosticSeverity.Info, record.Severity);
        Assert.Equal("event.queue", record.Tags[TraceTagKeys.QueueName]);
        Assert.Equal("5", record.Tags[TraceTagKeys.QueueDepth]);
        Assert.Equal("64", record.Tags[TraceTagKeys.QueueCapacity]);
        Assert.Equal(
            new[] { "queue.capacity", "queue.depth", "queue.name" },
            record.Tags.Keys.ToArray());
    }

    [Fact]
    public void SimulationDiagnostics_BudgetRejected_RecordsWarningAndReason()
    {
        TraceRecord record = SimulationDiagnostics.BudgetRejected(
            DiagnosticTestData.Trace,
            15,
            DiagnosticTestData.Causality,
            "system.rules",
            "commands-per-round",
            12,
            8,
            "budget-exhausted");

        Assert.Equal(TraceCategories.Budget, record.Category);
        Assert.Equal("budget.rejected", record.Operation);
        Assert.Equal(DiagnosticSeverity.Warning, record.Severity);
        Assert.Equal("commands-per-round", record.Tags[TraceTagKeys.BudgetName]);
        Assert.Equal("12", record.Tags[TraceTagKeys.BudgetRequested]);
        Assert.Equal("8", record.Tags[TraceTagKeys.BudgetLimit]);
        Assert.Equal("budget-exhausted", record.Tags[TraceTagKeys.RejectReason]);
    }

    [Fact]
    public void SimulationDiagnostics_ModifierExplain_RecordsExplainTagsAndDuration()
    {
        TraceRecord record = SimulationDiagnostics.ModifierExplain(
            DiagnosticTestData.Trace,
            15,
            DiagnosticTestData.Causality,
            "system.attributes",
            "attribute.health",
            "modifier.blessing",
            "additive-percent",
            "group order 2, value +25%",
            durationTicks: 3,
            parentOperation: "attribute.calculate");

        Assert.Equal(TraceCategories.AttributeExplain, record.Category);
        Assert.Equal("modifier.explain", record.Operation);
        Assert.Equal(3, record.DurationTicks);
        Assert.Equal("attribute.calculate", record.ParentOperation);
        Assert.Equal("attribute.health", record.Tags[TraceTagKeys.AttributeId]);
        Assert.Equal("modifier.blessing", record.Tags[TraceTagKeys.ModifierId]);
        Assert.Equal("additive-percent", record.Tags[TraceTagKeys.ExplainStage]);
        Assert.Equal("group order 2, value +25%", record.Tags[TraceTagKeys.ExplainDetail]);
    }

    private static ProcessorDescriptor CreateProcessorDescriptor() => new(
        "core.movement",
        "movement.processor",
        ProcessorPhase.DomainPreUpdate,
        [],
        [],
        [],
        new TimeDomainId("game"),
        1,
        true,
        DeterminismClass.Deterministic,
        ProcessorFailurePolicy.FaultWorld,
        16,
        16);
}
