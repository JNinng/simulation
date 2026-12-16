using Gsr.Abstractions.Commands;
using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Messages;
using Gsr.Abstractions.Numerics;
using Gsr.Abstractions.Results;
using Gsr.Abstractions.Serialization;
using Gsr.Domains.Agriculture.Contracts;
using Gsr.Domains.Agriculture.Runtime;
using Gsr.Domains.CalendarWeather.Contracts;
using Gsr.Domains.Combat.Contracts;
using Gsr.Events.Contracts;
using Gsr.Fields.Contracts;
using Gsr.Integrations.CombatAgriculture;
using Gsr.Rules.Abstractions;
using Gsr.Rules.Runtime.Targets;
using Gsr.Runtime.Commands;
using Gsr.Spatial.Contracts;
using Gsr.Time.Contracts;
using Xunit;

namespace Gsr.IntegrationTests.FireToFertility;

public sealed class FireToFertilityActionProviderTests
{
    private static readonly WorldId World = new(0x4401, 0x4402);
    private static readonly ObjectKindId ActorKind = ObjectKindId.Create("gsr.test.actor").Value;
    private static readonly ObjectKindId PlotKind = ObjectKindId.Create(AgricultureObjectKinds.Plot).Value;
    private static readonly StableId RuleInstance = new(0x5001, 1);
    private static readonly StableId EventStableId = new(0x5002, 1);
    private static readonly CausalityId Causality = new(new StableId(0x5003, 1));
    private static readonly ObjectRef Source = ObjectRef.Create(
        World,
        ActorKind,
        new StableId(0x5101, 1)).Value;
    private static readonly ObjectRef TargetPlot = ObjectRef.Create(
        World,
        PlotKind,
        new StableId(0x5102, 1)).Value;
    private static readonly byte[] DefaultParameters =
        "{\"amountPerAppliedDamage\":0.025,\"maximumPerPlot\":2.0}"u8.ToArray();

    [Fact]
    public void BuildCommands_ValidFireDamageInputs_ReturnsDeterministicBoundedSoilAmendmentCommand()
    {
        StubAgricultureService agriculture = new();
        FireToFertilityActionProvider provider = CreateProvider(agriculture);
        RuleActionExecutionContext context = CreateContext();
        IReadOnlyList<ResolvedActionParameter> inputs = CreateInputs(Fixed64.FromInt64(10));

        Result<IReadOnlyList<ICommand>> first = provider.BuildCommands(DefaultParameters, inputs, in context);
        Result<IReadOnlyList<ICommand>> second = provider.BuildCommands(DefaultParameters, inputs, in context);

        Assert.True(first.IsSuccess, first.Error.Message);
        Assert.True(second.IsSuccess, second.Error.Message);
        AddSoilAmendmentCommand command = Assert.IsType<AddSoilAmendmentCommand>(Assert.Single(first.Value));
        AddSoilAmendmentCommand replay = Assert.IsType<AddSoilAmendmentCommand>(Assert.Single(second.Value));
        Assert.Equal(AgricultureCommandSchemas.AddSoilAmendment, command.Schema);
        Assert.Equal(AgricultureCommandSchemas.AddSoilAmendmentVersion, command.SchemaVersion);
        Assert.Equal(TargetPlot, command.Plot);
        Assert.Equal(Source, command.Source);
        Assert.Equal(new Fixed64(1_073_741_820L), command.Amount);
        Assert.Equal(1, command.ExpectedVersion);
        Assert.Equal(Causality, command.Causality);
        Assert.Equal(command.Id, replay.Id);
        Assert.Equal(command.IdempotencyKey, replay.IdempotencyKey);
        Assert.False(command.IdempotencyKey.Value.Length == 0);
        Assert.Equal(2, agriculture.ReadPlotVersionCalls);
    }

    [Fact]
    public void BuildCommands_AmountAboveMaximumPerPlot_ClampsToConfiguredMaximum()
    {
        StubAgricultureService agriculture = new();
        FireToFertilityActionProvider provider = CreateProvider(agriculture);
        RuleActionExecutionContext context = CreateContext();
        IReadOnlyList<ResolvedActionParameter> inputs = CreateInputs(Fixed64.FromInt64(100));

        Result<IReadOnlyList<ICommand>> result = provider.BuildCommands(DefaultParameters, inputs, in context);

        Assert.True(result.IsSuccess, result.Error.Message);
        AddSoilAmendmentCommand command = Assert.IsType<AddSoilAmendmentCommand>(Assert.Single(result.Value));
        Assert.Equal(Fixed64.FromInt64(2), command.Amount);
    }

    [Fact]
    public void BuildCommands_DifferentActionOrdinalOrEventId_DerivesDifferentStableIdentity()
    {
        StubAgricultureService agriculture = new();
        FireToFertilityActionProvider provider = CreateProvider(agriculture);
        IReadOnlyList<ResolvedActionParameter> inputs = CreateInputs(Fixed64.FromInt64(10));
        RuleActionExecutionContext firstContext = CreateContext(actionOrdinal: 0);
        RuleActionExecutionContext secondContext = CreateContext(actionOrdinal: 1);
        RuleActionExecutionContext thirdContext = CreateContext(
            actionOrdinal: 0,
            eventId: new EventId(new StableId(0x5002, 2)));

        AddSoilAmendmentCommand first = Extract(provider.BuildCommands(DefaultParameters, inputs, in firstContext));
        AddSoilAmendmentCommand second = Extract(provider.BuildCommands(DefaultParameters, inputs, in secondContext));
        AddSoilAmendmentCommand third = Extract(provider.BuildCommands(DefaultParameters, inputs, in thirdContext));

        Assert.NotEqual(first.Id, second.Id);
        Assert.NotEqual(first.IdempotencyKey, second.IdempotencyKey);
        Assert.NotEqual(first.Id, third.Id);
        Assert.NotEqual(first.IdempotencyKey, third.IdempotencyKey);
    }

    [Fact]
    public void BuildCommands_MissingDamageSource_ReturnsSchemaMismatchFailure()
    {
        FireToFertilityActionProvider provider = CreateProvider(new StubAgricultureService());
        RuleActionExecutionContext context = CreateContext();
        IReadOnlyList<ResolvedActionParameter> inputs =
        [
            new ResolvedActionParameter(
                FireToFertilityActionProvider.DamageAmountInputId,
                new Fixed64RuleValue(Fixed64.FromInt64(10))),
            new ResolvedActionParameter(
                FireToFertilityActionProvider.PlotInputId,
                new ObjectRefRuleValue(TargetPlot)),
        ];

        Result<IReadOnlyList<ICommand>> result = provider.BuildCommands(DefaultParameters, inputs, in context);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.SchemaMismatch, result.Error.Code);
    }

    [Fact]
    public void BuildCommands_WrongDamageAmountType_ReturnsSchemaMismatchFailure()
    {
        FireToFertilityActionProvider provider = CreateProvider(new StubAgricultureService());
        RuleActionExecutionContext context = CreateContext();
        IReadOnlyList<ResolvedActionParameter> inputs =
        [
            new ResolvedActionParameter(
                FireToFertilityActionProvider.DamageAmountInputId,
                new Int64RuleValue(10)),
            new ResolvedActionParameter(
                FireToFertilityActionProvider.DamageSourceInputId,
                new ObjectRefRuleValue(Source)),
            new ResolvedActionParameter(
                FireToFertilityActionProvider.PlotInputId,
                new ObjectRefRuleValue(TargetPlot)),
        ];

        Result<IReadOnlyList<ICommand>> result = provider.BuildCommands(DefaultParameters, inputs, in context);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.SchemaMismatch, result.Error.Code);
    }

    [Fact]
    public void BuildCommands_UnknownInputParameter_ReturnsValidationFailure()
    {
        FireToFertilityActionProvider provider = CreateProvider(new StubAgricultureService());
        RuleActionExecutionContext context = CreateContext();
        IReadOnlyList<ResolvedActionParameter> inputs =
        [
            .. CreateInputs(Fixed64.FromInt64(10)),
            new ResolvedActionParameter("gsr.agriculture.input.unexpected", new Fixed64RuleValue(Fixed64.One)),
        ];

        Result<IReadOnlyList<ICommand>> result = provider.BuildCommands(DefaultParameters, inputs, in context);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Fact]
    public void BuildCommands_PlotInputMismatchTarget_ReturnsSchemaMismatchFailure()
    {
        FireToFertilityActionProvider provider = CreateProvider(new StubAgricultureService());
        RuleActionExecutionContext context = CreateContext();
        ObjectRef otherPlot = ObjectRef.Create(World, PlotKind, new StableId(0x5102, 2)).Value;
        IReadOnlyList<ResolvedActionParameter> inputs =
        [
            new ResolvedActionParameter(
                FireToFertilityActionProvider.DamageAmountInputId,
                new Fixed64RuleValue(Fixed64.FromInt64(10))),
            new ResolvedActionParameter(
                FireToFertilityActionProvider.DamageSourceInputId,
                new ObjectRefRuleValue(Source)),
            new ResolvedActionParameter(
                FireToFertilityActionProvider.PlotInputId,
                new ObjectRefRuleValue(otherPlot)),
        ];

        Result<IReadOnlyList<ICommand>> result = provider.BuildCommands(DefaultParameters, inputs, in context);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.SchemaMismatch, result.Error.Code);
    }

    [Fact]
    public void BuildCommands_MissingSignalEventId_ReturnsSchemaMismatchFailure()
    {
        FireToFertilityActionProvider provider = CreateProvider(new StubAgricultureService());
        RuleActionExecutionContext context = CreateContext(omitEventId: true);
        IReadOnlyList<ResolvedActionParameter> inputs = CreateInputs(Fixed64.FromInt64(10));

        Result<IReadOnlyList<ICommand>> result = provider.BuildCommands(DefaultParameters, inputs, in context);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.SchemaMismatch, result.Error.Code);
    }

    [Fact]
    public void BuildCommands_PlotVersionQueryFailure_PropagatesError()
    {
        StubAgricultureService agriculture = new()
        {
            PlotVersionResult = Result<long>.Failure(new GsrError(ErrorCode.NotFound, "PlotNotFound")),
        };
        FireToFertilityActionProvider provider = CreateProvider(agriculture);
        RuleActionExecutionContext context = CreateContext();
        IReadOnlyList<ResolvedActionParameter> inputs = CreateInputs(Fixed64.FromInt64(10));

        Result<IReadOnlyList<ICommand>> result = provider.BuildCommands(DefaultParameters, inputs, in context);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.NotFound, result.Error.Code);
    }

    [Fact]
    public void BuildCommands_ZeroComputedAmendment_ReturnsDomainRejectedFailure()
    {
        FireToFertilityActionProvider provider = CreateProvider(new StubAgricultureService());
        RuleActionExecutionContext context = CreateContext();
        IReadOnlyList<ResolvedActionParameter> inputs = CreateInputs(Fixed64.FromInt64(10));
        byte[] zeroParameters = "{\"amountPerAppliedDamage\":0,\"maximumPerPlot\":2.0}"u8.ToArray();

        Result<IReadOnlyList<ICommand>> result = provider.BuildCommands(zeroParameters, inputs, in context);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.DomainRejected, result.Error.Code);
    }

    [Fact]
    public void BuildCommands_AmountOverflow_ReturnsValidationFailure()
    {
        FireToFertilityActionProvider provider = CreateProvider(new StubAgricultureService());
        RuleActionExecutionContext context = CreateContext();
        IReadOnlyList<ResolvedActionParameter> inputs = CreateInputs(new Fixed64(long.MaxValue));
        byte[] largeParameters = "{\"amountPerAppliedDamage\":2.0,\"maximumPerPlot\":2.0}"u8.ToArray();

        Result<IReadOnlyList<ICommand>> result = provider.BuildCommands(largeParameters, inputs, in context);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    [Fact]
    public void BuildCommands_MalformedParameters_ReturnsValidationFailure()
    {
        FireToFertilityActionProvider provider = CreateProvider(new StubAgricultureService());
        RuleActionExecutionContext context = CreateContext();
        IReadOnlyList<ResolvedActionParameter> inputs = CreateInputs(Fixed64.FromInt64(10));

        Result<IReadOnlyList<ICommand>> result = provider.BuildCommands("{\"bad\":"u8.ToArray(), inputs, in context);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
    }

    private static FireToFertilityActionProvider CreateProvider(StubAgricultureService agriculture)
        => new(
            new AddSoilAmendmentParametersCodec(),
            agriculture,
            new StableIntegrationCommandIdentityFactory());

    private static AddSoilAmendmentCommand Extract(Result<IReadOnlyList<ICommand>> result)
    {
        Assert.True(result.IsSuccess, result.Error.Message);
        return Assert.IsType<AddSoilAmendmentCommand>(Assert.Single(result.Value));
    }

    private static IReadOnlyList<ResolvedActionParameter> CreateInputs(Fixed64 damage)
    {
        return
        [
            new ResolvedActionParameter(
                FireToFertilityActionProvider.DamageAmountInputId,
                new Fixed64RuleValue(damage)),
            new ResolvedActionParameter(
                FireToFertilityActionProvider.DamageSourceInputId,
                new ObjectRefRuleValue(Source)),
            new ResolvedActionParameter(
                FireToFertilityActionProvider.PlotInputId,
                new ObjectRefRuleValue(TargetPlot)),
        ];
    }

    private static RuleActionExecutionContext CreateContext(
        int actionOrdinal = 0,
        EventId? eventId = null,
        long simulationTick = 10,
        bool omitEventId = false)
    {
        TriggerSignal signal = new(
            new TriggerKindId(FireToFertilityTestFixture.TriggerKindValue),
            simulationTick,
            new TimePoint(new TimeDomainId("gsr.tick"), simulationTick),
            omitEventId ? null : eventId ?? new EventId(EventStableId),
            CombatEventSchemas.DamageResolved,
            CombatEventSchemas.DamageResolvedVersion,
            ReadOnlyMemory<byte>.Empty,
            TargetPlot,
            Causality);
        return new RuleActionExecutionContext(
            World,
            simulationTick,
            RuleInstance,
            actionOrdinal,
            new RuleScope(RuleScopeKind.World, null, "world"),
            TargetPlot,
            signal,
            new MinimalQueryContext(),
            Causality);
    }
}

public sealed class AddSoilAmendmentParametersCodecTests
{
    [Fact]
    public void Decode_CanonicalDecimalParameters_ReturnsExactFixed64Values()
    {
        AddSoilAmendmentParametersCodec codec = new();

        Result<AddSoilAmendmentParameters> decoded = codec.Decode(
            "{\"amountPerAppliedDamage\":0.025,\"maximumPerPlot\":2.0}"u8.ToArray(),
            1);

        Assert.True(decoded.IsSuccess, decoded.Error.Message);
        Assert.Equal(new Fixed64(107_374_182L), decoded.Value.AmountPerAppliedDamage);
        Assert.Equal(Fixed64.FromInt64(2), decoded.Value.MaximumPerPlot);
    }

    [Fact]
    public void Decode_UnsupportedSchemaVersion_ReturnsSchemaMismatch()
    {
        AddSoilAmendmentParametersCodec codec = new();

        Result<AddSoilAmendmentParameters> decoded = codec.Decode(
            "{\"amountPerAppliedDamage\":0.025,\"maximumPerPlot\":2.0}"u8.ToArray(),
            2);

        Assert.False(decoded.IsSuccess);
        Assert.Equal(ErrorCode.SchemaMismatch, decoded.Error.Code);
    }

    [Fact]
    public void Decode_MissingField_ReturnsValidationFailure()
    {
        AddSoilAmendmentParametersCodec codec = new();

        Result<AddSoilAmendmentParameters> decoded = codec.Decode(
            "{\"amountPerAppliedDamage\":0.025}"u8.ToArray(),
            1);

        Assert.False(decoded.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, decoded.Error.Code);
    }

    [Fact]
    public void Decode_UnknownField_ReturnsValidationFailure()
    {
        AddSoilAmendmentParametersCodec codec = new();

        Result<AddSoilAmendmentParameters> decoded = codec.Decode(
            "{\"amountPerAppliedDamage\":0.025,\"maximumPerPlot\":2.0,\"extra\":1}"u8.ToArray(),
            1);

        Assert.False(decoded.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, decoded.Error.Code);
    }

    [Fact]
    public void Decode_NegativeValue_ReturnsValidationFailure()
    {
        AddSoilAmendmentParametersCodec codec = new();

        Result<AddSoilAmendmentParameters> decoded = codec.Decode(
            "{\"amountPerAppliedDamage\":-0.025,\"maximumPerPlot\":2.0}"u8.ToArray(),
            1);

        Assert.False(decoded.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, decoded.Error.Code);
    }

    [Fact]
    public void Decode_ExponentNotation_ReturnsValidationFailure()
    {
        AddSoilAmendmentParametersCodec codec = new();

        Result<AddSoilAmendmentParameters> decoded = codec.Decode(
            "{\"amountPerAppliedDamage\":2.5e-2,\"maximumPerPlot\":2.0}"u8.ToArray(),
            1);

        Assert.False(decoded.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, decoded.Error.Code);
    }
}

public sealed class SeasonStartedAgricultureHandlerTests
{
    private static readonly WorldId World = new(0x6601, 0x6602);
    private static readonly EventId Event = new(new StableId(0x6701, 1));
    private static readonly CausalityId Causality = new(new StableId(0x6702, 1));

    [Fact]
    public void Handle_ValidSeasonStarted_ProposesExactDeterministicProcessCropSeasonCommand()
    {
        StableSeasonCommandIdentityFactory factory = new();
        SeasonStartedAgricultureHandler handler = new(factory);
        SeasonStarted gameEvent = new(
            new CalendarId("gsr.sample.calendar"),
            new SeasonId("summer"),
            2,
            20);
        EventHandlingContext context = CreateContext();
        RecordingSink sink = new();

        Result<Unit> first = handler.Handle(in gameEvent, in context, sink);
        Result<Unit> second = handler.Handle(in gameEvent, in context, sink);

        Assert.True(first.IsSuccess, first.Error.Message);
        Assert.True(second.IsSuccess, second.Error.Message);
        Assert.Equal(2, sink.Commands.Count);
        ProcessCropSeasonCommand command = Assert.IsType<ProcessCropSeasonCommand>(sink.Commands[0]);
        ProcessCropSeasonCommand replay = Assert.IsType<ProcessCropSeasonCommand>(sink.Commands[1]);
        Assert.Equal(AgricultureCommandSchemas.ProcessCropSeason, command.Schema);
        Assert.Equal(AgricultureCommandSchemas.ProcessCropSeasonVersion, command.SchemaVersion);
        Assert.Equal("gsr.sample.calendar", command.CalendarKey);
        Assert.Equal("summer", command.SeasonKey);
        Assert.Equal(2, command.SeasonOrdinal);
        Assert.Equal(Causality, command.Causality);
        Assert.False(command.IdempotencyKey.Value.Length == 0);
        Assert.Equal(command.Id, replay.Id);
        Assert.Equal(command.IdempotencyKey, replay.IdempotencyKey);
        var identity = factory.Create(World, Event, "gsr.sample.calendar", 2);
        Assert.Equal(identity.CommandId, command.Id);
        Assert.Equal(identity.IdempotencyKey, command.IdempotencyKey);
    }

    [Fact]
    public void Handle_ZeroSeasonOrdinal_ReturnsValidationFailureWithoutProposal()
    {
        SeasonStartedAgricultureHandler handler = new(new StableSeasonCommandIdentityFactory());
        SeasonStarted gameEvent = new(
            new CalendarId("gsr.sample.calendar"),
            new SeasonId("spring"),
            0,
            0);
        EventHandlingContext context = CreateContext();
        RecordingSink sink = new();

        Result<Unit> result = handler.Handle(in gameEvent, in context, sink);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, result.Error.Code);
        Assert.Empty(sink.Commands);
    }

    [Fact]
    public void Handle_InvalidCalendarOrSeasonKey_ReturnsValidationFailureWithoutProposal()
    {
        SeasonStartedAgricultureHandler handler = new(new StableSeasonCommandIdentityFactory());
        SeasonStarted trailingCalendar = new(
            new CalendarId(" gsr.sample.calendar"),
            new SeasonId("summer"),
            1,
            10);
        SeasonStarted blankSeason = new(
            new CalendarId("gsr.sample.calendar"),
            new SeasonId(" "),
            1,
            10);
        EventHandlingContext context = CreateContext();
        RecordingSink sink = new();

        Result<Unit> calendarResult = handler.Handle(in trailingCalendar, in context, sink);
        Result<Unit> seasonResult = handler.Handle(in blankSeason, in context, sink);

        Assert.False(calendarResult.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, calendarResult.Error.Code);
        Assert.False(seasonResult.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, seasonResult.Error.Code);
        Assert.Empty(sink.Commands);
    }

    [Fact]
    public void Handle_NullOutputSink_ReturnsInvalidArgument()
    {
        SeasonStartedAgricultureHandler handler = new(new StableSeasonCommandIdentityFactory());
        SeasonStarted gameEvent = new(
            new CalendarId("gsr.sample.calendar"),
            new SeasonId("summer"),
            1,
            10);
        EventHandlingContext context = CreateContext();

        Result<Unit> result = handler.Handle(in gameEvent, in context, null!);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.InvalidArgument, result.Error.Code);
    }

    [Fact]
    public void Handle_NullContext_ReturnsInvalidArgument()
    {
        SeasonStartedAgricultureHandler handler = new(new StableSeasonCommandIdentityFactory());
        SeasonStarted gameEvent = new(
            new CalendarId("gsr.sample.calendar"),
            new SeasonId("summer"),
            1,
            10);
        EventHandlingContext context = null!;
        RecordingSink sink = new();

        Result<Unit> result = handler.Handle(in gameEvent, in context, sink);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.InvalidArgument, result.Error.Code);
    }

    [Fact]
    public void Handle_EmptyContextIdentifiers_ReturnsValidationFailure()
    {
        SeasonStartedAgricultureHandler handler = new(new StableSeasonCommandIdentityFactory());
        SeasonStarted gameEvent = new(
            new CalendarId("gsr.sample.calendar"),
            new SeasonId("summer"),
            1,
            10);
        EventHandlingContext emptyEventContext = new(
            World,
            10,
            default,
            new TimeDomainId("gsr.tick"),
            Causality,
            null,
            0,
            0,
            16);
        EventHandlingContext emptyCausalityContext = new(
            World,
            10,
            Event,
            new TimeDomainId("gsr.tick"),
            default,
            null,
            0,
            0,
            16);
        RecordingSink sink = new();

        Result<Unit> eventResult = handler.Handle(in gameEvent, in emptyEventContext, sink);
        Result<Unit> causalityResult = handler.Handle(in gameEvent, in emptyCausalityContext, sink);

        Assert.False(eventResult.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, eventResult.Error.Code);
        Assert.False(causalityResult.IsSuccess);
        Assert.Equal(ErrorCode.ValidationFailed, causalityResult.Error.Code);
        Assert.Empty(sink.Commands);
    }

    [Fact]
    public void Handle_SinkFailure_PropagatesFailure()
    {
        SeasonStartedAgricultureHandler handler = new(new StableSeasonCommandIdentityFactory());
        SeasonStarted gameEvent = new(
            new CalendarId("gsr.sample.calendar"),
            new SeasonId("summer"),
            1,
            10);
        EventHandlingContext context = CreateContext();
        RecordingSink sink = new()
        {
            Failure = new GsrError(ErrorCode.BudgetExceeded, "SinkBudgetExceeded"),
        };

        Result<Unit> result = handler.Handle(in gameEvent, in context, sink);

        Assert.False(result.IsSuccess);
        Assert.Equal(ErrorCode.BudgetExceeded, result.Error.Code);
        Assert.Empty(sink.Commands);
    }

    private static EventHandlingContext CreateContext()
        => new(
            World,
            10,
            Event,
            new TimeDomainId("gsr.tick"),
            Causality,
            null,
            0,
            0,
            64);
}

public sealed class SoilFertilityTransactionTests
{
    private static readonly WorldId World = new(0x7701, 0x7702);
    private static readonly ObjectRef Plot = ObjectRef.Create(
        World,
        ObjectKindId.Create(AgricultureObjectKinds.Plot).Value,
        new StableId(0x7801, 1)).Value;
    private static readonly CausalityId Causality = new(new StableId(0x7802, 1));

    [Fact]
    public void AddSoilAmendment_StaleExpectedVersion_RejectsWithoutFieldPlotOrEventMutation()
    {
        SoilTestBed bed = SoilTestBed.Create();
        AddSoilAmendmentCommand command = bed.CreateCommand(
            expectedVersion: 0,
            idempotencyKey: "stale-version-key",
            amount: new Fixed64(2_147_483_648L));
        CommandContext context = CreateContext();

        CommandResult result = bed.Handler.AddSoilAmendment(in command, in context);

        Assert.False(result.Accepted);
        Assert.Equal(ErrorCode.ConcurrencyConflict, result.ErrorCode);
        Assert.Empty(result.Events);
        Assert.Equal(Fixed64.One, bed.ReadFertility());
        Assert.Equal(1, bed.PlotVersion());
    }

    [Fact]
    public void AddSoilAmendment_FieldCommitCapacityFailure_LeavesNoPartialStateAndRetrySucceeds()
    {
        FieldStore realStore = new();
        SoilTestBed bed = SoilTestBed.Create(realStore);
        FaultInjectingFieldStore faulting = new(realStore)
        {
            InjectedFailure = new GsrError(ErrorCode.QueueCapacityExceeded, "EventQueueFull"),
        };
        SoilFertilityCommandHandler handler = new(faulting, bed.Plots, bed.Definition);
        AddSoilAmendmentCommand command = bed.CreateCommand(
            expectedVersion: 1,
            idempotencyKey: "capacity-key",
            amount: new Fixed64(2_147_483_648L));
        CommandContext context = CreateContext();

        CommandResult failed = handler.AddSoilAmendment(in command, in context);

        Assert.False(failed.Accepted);
        Assert.Equal(ErrorCode.QueueCapacityExceeded, failed.ErrorCode);
        Assert.Empty(failed.Events);
        Assert.Equal(Fixed64.One, bed.ReadFertility());
        Assert.Equal(1, bed.PlotVersion());

        faulting.InjectedFailure = null;
        CommandResult retried = handler.AddSoilAmendment(in command, in context);

        Assert.True(retried.Accepted, retried.Reason);
        Assert.Equal(
            new Fixed64(Fixed64.One.Raw + 2_147_483_648L),
            bed.ReadFertility());
        Assert.Equal(2, bed.PlotVersion());
        Assert.Equal(2, retried.Events.Count);
    }

    [Fact]
    public void AddSoilAmendment_FieldChunkVersionConflict_RejectsWithoutPartialState()
    {
        FieldStore realStore = new();
        SoilTestBed bed = SoilTestBed.Create(realStore);
        FaultInjectingFieldStore faulting = new(realStore)
        {
            InjectedFailure = new GsrError(ErrorCode.ConcurrencyConflict, "FieldChunkVersionConflict"),
        };
        SoilFertilityCommandHandler handler = new(faulting, bed.Plots, bed.Definition);
        AddSoilAmendmentCommand command = bed.CreateCommand(
            expectedVersion: 1,
            idempotencyKey: "chunk-conflict-key",
            amount: new Fixed64(2_147_483_648L));

        CommandContext context = CreateContext();
        CommandResult result = handler.AddSoilAmendment(in command, in context);

        Assert.False(result.Accepted);
        Assert.Equal(ErrorCode.ConcurrencyConflict, result.ErrorCode);
        Assert.Empty(result.Events);
        Assert.Equal(Fixed64.One, bed.ReadFertility());
        Assert.Equal(1, bed.PlotVersion());
    }

    private static CommandContext CreateContext()
        => new(World, 1, FireToFertilityTestFixture.Issuer, Causality, IsCommitAuthorized: true);

    private sealed class SoilTestBed
    {
        private readonly FieldStore _store;

        private SoilTestBed(
            FieldStore store,
            PlotRegistry plots,
            SoilFertilityFieldDefinition definition,
            SoilFertilityCommandHandler handler)
        {
            _store = store;
            Plots = plots;
            Definition = definition;
            Handler = handler;
        }

        public PlotRegistry Plots { get; }

        public SoilFertilityFieldDefinition Definition { get; }

        public SoilFertilityCommandHandler Handler { get; }

        public static SoilTestBed Create(FieldStore? storeOverride = null)
        {
            FieldStore store = storeOverride ?? new FieldStore();
            PlotRegistry plots = new();
            Result<FieldId> fieldId = FieldId.Create(SoilFertilityFields.DefaultFieldIdValue);
            Assert.True(fieldId.IsSuccess);
            Result<SoilFertilityFieldDefinition> definition = SoilFertilityFields.CreateDefinition(
                fieldId.Value,
                SoilFertilityFields.DefaultUnitId,
                1000,
                16,
                true,
                Fixed64.Zero,
                Fixed64.FromInt64(10),
                [new SoilFertilityThreshold(FireToFertilityTestFixture.ThresholdId, FireToFertilityTestFixture.ThresholdFertility)]);
            Assert.True(definition.IsSuccess, definition.Error.Message);
            Assert.True(SoilFertilityFields.Register(store, definition.Value).IsSuccess);
            FieldChunkKey chunk = new(fieldId.Value, 0, 0, 0);
            Result<FieldWriteBatch> batchResult = store.BeginWrite(
                chunk,
                0,
                SoilFertilityFields.WriterId);
            Assert.True(batchResult.IsSuccess);
            using (FieldWriteBatch batch = batchResult.Value)
            {
                Assert.True(batch.SetValue(0, 0, 0, Fixed64.One).IsSuccess);
                Assert.True(store.Commit(batch).IsSuccess);
            }

            Result<PlotSnapshot> registered = plots.Register(new PlotDefinition(
                Plot,
                Owner: null,
                PlotLandState.Owned,
                new PlotSoilCell(fieldId.Value, 0, 0, 0),
                SoilFertilityFields.DefaultUnitId,
                Anchor: null));
            Assert.True(registered.IsSuccess, registered.Error.Message);
            SoilFertilityCommandHandler handler = new(store, plots, definition.Value);
            return new SoilTestBed(store, plots, definition.Value, handler);
        }

        public Fixed64 ReadFertility()
        {
            Result<Fixed64> result = _store.Read(Definition.Field.Id, 0, 0, 0);
            Assert.True(result.IsSuccess, result.Error.Message);
            return result.Value;
        }

        public long PlotVersion()
        {
            Result<PlotSnapshot> plot = Plots.Get(Plot);
            Assert.True(plot.IsSuccess, plot.Error.Message);
            return plot.Value.Version;
        }

        public AddSoilAmendmentCommand CreateCommand(
            long expectedVersion,
            string idempotencyKey,
            Fixed64 amount)
        {
            return new AddSoilAmendmentCommand(
                new CommandId(new StableId(0x7901, 1)),
                AgricultureCommandSchemas.AddSoilAmendment,
                AgricultureCommandSchemas.AddSoilAmendmentVersion,
                Plot,
                amount,
                null,
                expectedVersion,
                new IdempotencyKey(idempotencyKey),
                Causality);
        }
    }

    private sealed class FaultInjectingFieldStore : IFieldStore
    {
        private readonly IFieldStore _inner;

        public FaultInjectingFieldStore(IFieldStore inner)
        {
            _inner = inner;
        }

        public GsrError? InjectedFailure { get; set; }

        public Result<Fixed64> Read(FieldId field, int x, int y, int z)
            => _inner.Read(field, x, y, z);

        public Result<FieldWriteBatch> BeginWrite(FieldChunkKey chunk, long expectedVersion, string writerId)
            => _inner.BeginWrite(chunk, expectedVersion, writerId);

        public Result<Unit> Commit(FieldWriteBatch batch)
            => InjectedFailure is { } failure
                ? Result<Unit>.Failure(failure)
                : _inner.Commit(batch);

        public Result<Unit> CommitAtomically(IReadOnlyList<FieldWriteBatch> batches)
            => InjectedFailure is { } failure
                ? Result<Unit>.Failure(failure)
                : _inner.CommitAtomically(batches);

        public long GetChunkVersion(FieldChunkKey chunk) => _inner.GetChunkVersion(chunk);
    }
}

public sealed class FireToFertilityTargetResolutionTests
{
    private static CausalityId Causality(ulong ordinal)
        => new(new StableId(0x8101, ordinal));

    [Fact]
    public void DeliverDamage_EqualDistancePlots_OrdersTargetsByStableId()
    {
        TestWorld world = TestWorld.Create();
        DamagePacket packet = new(
            world.Source,
            world.Target,
            [new DamageComponent(new DamageTypeId("fire"), Fixed64.FromInt64(10), Fixed64.Zero)],
            Causality(1),
            null,
            0);

        Result<TestDamageStep> result = world.DeliverDamage(packet, tick: 1);

        Assert.True(result.IsSuccess, result.Error.Message);
        ObjectRef[] expectedOrder = world.PlotRefs.OrderBy(static plot => plot.Id).ToArray();
        ObjectRef[] actualOrder = world.EventsOfType("gsr.agriculture.soil-fertility-changed")
            .Select(envelope =>
            {
                Result<SoilFertilityChanged> decoded =
                    SoilFertilityEventPayloadCodec.DecodeChanged(envelope.Payload);
                Assert.True(decoded.IsSuccess, decoded.Error.Message);
                return decoded.Value.Plot;
            })
            .ToArray();
        Assert.Equal(expectedOrder, actualOrder);
    }

    [Fact]
    public void DeliverDamage_MorePlotsThanMaxTargets_TruncatesWithDiagnosticAndAmendsBoundedSubset()
    {
        string modifiedText = FireToFertilityTestFixture.ReplaceActionParameter(
            FireToFertilityTestFixture.LoadRuleText(),
            "\"maxTargets\": 12",
            "\"maxTargets\": 2");
        TestWorld world = TestWorld.Create(
            System.Text.Encoding.UTF8.GetBytes(modifiedText),
            plotSpecs:
            [
                new TestPlotSpec(new StableId(0x3001, 1), 100, 0, 0, 0, Fixed64.One),
                new TestPlotSpec(new StableId(0x3001, 2), 200, 0, 1, 0, Fixed64.One),
                new TestPlotSpec(new StableId(0x3001, 3), 300, 0, 2, 0, Fixed64.One),
            ]);
        DamagePacket packet = new(
            world.Source,
            world.Target,
            [new DamageComponent(new DamageTypeId("fire"), Fixed64.FromInt64(10), Fixed64.Zero)],
            Causality(2),
            null,
            0);

        Result<TestDamageStep> result = world.DeliverDamage(packet, tick: 1);

        Assert.True(result.IsSuccess, result.Error.Message);
        Assert.Contains(
            result.Value.Diagnostics,
            diagnostic => !diagnostic.IsError &&
                string.Equals(diagnostic.Code, "TARGET_TRUNCATED", StringComparison.Ordinal));
        IReadOnlyList<ObjectRef> plots = world.PlotRefs;
        Assert.Equal(new Fixed64(Fixed64.One.Raw + 1_073_741_820L), world.ReadFertility(plots[0]));
        Assert.Equal(new Fixed64(Fixed64.One.Raw + 1_073_741_820L), world.ReadFertility(plots[1]));
        Assert.Equal(Fixed64.One, world.ReadFertility(plots[2]));
        Assert.Equal(2, world.CountEvents("gsr.agriculture.soil-fertility-changed"));
    }
}

internal sealed class MinimalQueryContext : IRuleQueryContext
{
    public Result<bool> IsAlive(ObjectRef target) => Result<bool>.Success(true);

    public Result<Fixed64> ReadAttribute(ObjectRef target, string namespacedAttributeId)
        => Result<Fixed64>.Failure(new GsrError(ErrorCode.NotFound, "Unsupported."));

    public Result<Fixed64> ReadField(ObjectRef target, string namespacedFieldId)
        => Result<Fixed64>.Failure(new GsrError(ErrorCode.NotFound, "Unsupported."));

    public Result<long> ReadRelationCount(ObjectRef source, string namespacedRelationTypeId)
        => Result<long>.Failure(new GsrError(ErrorCode.NotFound, "Unsupported."));

    public Result<bool> HasTag(ObjectRef target, string namespacedTagId)
        => Result<bool>.Failure(new GsrError(ErrorCode.NotFound, "Unsupported."));

    public Result<RuleValue> ReadTriggerField(
        in TriggerSignal signal,
        SchemaId expectedSchema,
        int expectedSchemaVersion,
        string namespacedFieldId,
        RuleValueType expectedType)
        => Result<RuleValue>.Failure(new GsrError(ErrorCode.NotFound, "Unsupported."));
}

internal sealed class StubAgricultureService : IAgricultureCommandService
{
    public Result<long> PlotVersionResult { get; set; } = Result<long>.Success(1);

    public int ReadPlotVersionCalls { get; private set; }

    public CommandResult AddSoilAmendment(in AddSoilAmendmentCommand command, in CommandContext context)
        => Rejected(command.Id);

    public Result<CropInstance> GetCrop(StableId cropId)
        => Result<CropInstance>.Failure(new GsrError(ErrorCode.NotFound, "CropNotFound"));

    public Result<Fixed64> ReadSoilFertility(ObjectRef plot)
        => Result<Fixed64>.Failure(new GsrError(ErrorCode.NotFound, "PlotNotFound"));

    public Result<long> ReadPlotVersion(ObjectRef plot)
    {
        ReadPlotVersionCalls++;
        return PlotVersionResult;
    }

    public CommandResult ProcessCropSeason(in ProcessCropSeasonCommand command, in CommandContext context)
        => Rejected(command.Id);

    public Result<Unit> CommitCropQuality(
        StableId cropId,
        long expectedCropVersion,
        CropQualityResult result,
        string calendarKey,
        string processedSeasonKey,
        long seasonOrdinal,
        IdempotencyKey key)
        => Result<Unit>.Failure(new GsrError(ErrorCode.NotFound, "CropNotFound"));

    private static CommandResult Rejected(CommandId commandId)
        => new(
            commandId,
            false,
            ErrorCode.DomainRejected,
            "Not supported by stub.",
            null,
            Array.Empty<EventEnvelope>());
}

internal sealed class RecordingSink : ICommandProposalSink
{
    public List<ICommand> Commands { get; } = new();

    public GsrError? Failure { get; set; }

    public Result<Unit> Add(ICommand command)
    {
        if (Failure is { } failure)
        {
            return Result<Unit>.Failure(failure);
        }

        Commands.Add(command);
        return Result<Unit>.Success(Unit.Value);
    }
}
