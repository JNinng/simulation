using System.Buffers.Binary;
using System.Globalization;
using Gsr.Abstractions.Commands;
using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Messages;
using Gsr.Abstractions.Numerics;
using Gsr.Abstractions.Results;
using Gsr.Abstractions.Serialization;
using Gsr.Benchmarks.Harness;
using Gsr.Events.Contracts;
using Gsr.Rules.Abstractions;
using Gsr.Rules.Runtime.Execution;
using Gsr.Runtime.Commands;

namespace Gsr.Benchmarks.Rules;

internal sealed record BenchRuleCommand(
    CommandId Id,
    SchemaId Schema,
    int SchemaVersion,
    long TargetTick,
    string IssuerId,
    IdempotencyKey IdempotencyKey,
    CausalityId Causality,
    ObjectRef Target,
    Fixed64 Amount) : ICommand;

internal sealed class BenchRuleEnvelopeProvider : ICommandEnvelopeProvider
{
    private readonly WorldId _world;

    public BenchRuleEnvelopeProvider(WorldId world)
    {
        _world = world;
    }

    public Result<CommandEnvelope> Resolve(ICommand command)
    {
        if (command is not BenchRuleCommand typed)
        {
            return Result<CommandEnvelope>.Failure(new GsrError(
                ErrorCode.SchemaMismatch,
                "Benchmark envelope provider received an unexpected command type."));
        }

        return Result<CommandEnvelope>.Success(new CommandEnvelope(
            typed.Id,
            _world,
            typed.TargetTick,
            typed.IssuerId,
            typed.IdempotencyKey,
            ExpectedVersion: null,
            typed.Causality,
            typed.Schema,
            typed.SchemaVersion,
            ReadOnlyMemory<byte>.Empty));
    }
}

internal sealed class BenchRuleCommandHandler : ICommandHandler<BenchRuleCommand>
{
    private long _accepted;

    public long AcceptedCount => Interlocked.Read(ref _accepted);

    public CommandResult Handle(in BenchRuleCommand command, in CommandContext context)
    {
        if (!context.IsCommitAuthorized)
        {
            return new CommandResult(
                command.Id,
                Accepted: false,
                ErrorCode.PermissionDenied,
                "Benchmark command context is not authorized.",
                NewVersion: null,
                Array.Empty<EventEnvelope>());
        }

        Interlocked.Increment(ref _accepted);
        return new CommandResult(
            command.Id,
            Accepted: true,
            ErrorCode.None,
            Reason: null,
            NewVersion: 1,
            Array.Empty<EventEnvelope>());
    }
}

internal sealed class BenchRuleActionProvider : IRuleActionProvider
{
    public const string ParameterAmountId = "gsr.bench.param.amount";
    public const string ParameterTargetId = "gsr.bench.param.target";

    private readonly SchemaId _commandSchema;
    private long _sequence;

    public BenchRuleActionProvider(SchemaId commandSchema)
    {
        _commandSchema = commandSchema;
    }

    public ActionKindId KindId { get; } = new("gsr.bench.action");

    public SchemaId Schema { get; } = new("gsr.bench.action.schema");

    public int SchemaVersion => 1;

    public Result<IReadOnlyList<ICommand>> BuildCommands(
        ReadOnlyMemory<byte> parameters,
        IReadOnlyList<ResolvedActionParameter> inputs,
        in RuleActionExecutionContext context)
    {
        if (parameters.IsEmpty && inputs.Count == 0)
        {
            return Result<IReadOnlyList<ICommand>>.Failure(new GsrError(
                ErrorCode.ValidationFailed,
                "Benchmark action provider received empty inputs."));
        }

        Fixed64 amount = Fixed64.Zero;
        ObjectRef target = default;
        bool hasAmount = false;
        bool hasTarget = false;
        for (int index = 0; index < inputs.Count; index++)
        {
            ResolvedActionParameter input = inputs[index];
            if (string.Equals(input.NamespacedParameterId, ParameterAmountId, StringComparison.Ordinal) &&
                input.Value is Fixed64RuleValue fixedValue)
            {
                amount = fixedValue.Value;
                hasAmount = true;
            }
            else if (string.Equals(input.NamespacedParameterId, ParameterTargetId, StringComparison.Ordinal) &&
                input.Value is ObjectRefRuleValue objectValue)
            {
                target = objectValue.Value;
                hasTarget = true;
            }
        }

        if (!hasAmount || !hasTarget)
        {
            return Result<IReadOnlyList<ICommand>>.Failure(new GsrError(
                ErrorCode.SchemaMismatch,
                "Benchmark action provider requires amount and target inputs."));
        }

        long sequence = Interlocked.Increment(ref _sequence);
        BenchRuleCommand command = new(
            new CommandId(new StableId(0xD000UL, unchecked((ulong)sequence))),
            _commandSchema,
            1,
            context.SimulationTick,
            "bench.rules",
            new IdempotencyKey("bench-rule-command-" + sequence.ToString(CultureInfo.InvariantCulture)),
            context.Causality,
            target,
            amount);
        return Result<IReadOnlyList<ICommand>>.Success(new ICommand[] { command });
    }
}

internal sealed class BenchRuleQueryContext : IRuleQueryContext
{
    public const string AmountFieldId = "gsr.bench.trigger.amount";

    private readonly HashSet<ObjectRef> _alive;

    public BenchRuleQueryContext(IEnumerable<ObjectRef> aliveTargets)
    {
        _alive = new HashSet<ObjectRef>(aliveTargets);
    }

    public Result<bool> IsAlive(ObjectRef target)
    {
        return Result<bool>.Success(_alive.Contains(target));
    }

    public Result<Fixed64> ReadAttribute(ObjectRef target, string namespacedAttributeId)
    {
        return NotFound<Fixed64>("attribute", target, namespacedAttributeId);
    }

    public Result<Fixed64> ReadField(ObjectRef target, string namespacedFieldId)
    {
        return NotFound<Fixed64>("field", target, namespacedFieldId);
    }

    public Result<long> ReadRelationCount(ObjectRef source, string namespacedRelationTypeId)
    {
        return NotFound<long>("relation", source, namespacedRelationTypeId);
    }

    public Result<bool> HasTag(ObjectRef target, string namespacedTagId)
    {
        return NotFound<bool>("tag", target, namespacedTagId);
    }

    public Result<RuleValue> ReadTriggerField(
        in TriggerSignal signal,
        SchemaId expectedSchema,
        int expectedSchemaVersion,
        string namespacedFieldId,
        RuleValueType expectedType)
    {
        if (!string.Equals(namespacedFieldId, AmountFieldId, StringComparison.Ordinal) ||
            expectedType != RuleValueType.Fixed64 ||
            signal.PayloadSchema != expectedSchema ||
            signal.PayloadSchemaVersion != expectedSchemaVersion)
        {
            return Result<RuleValue>.Failure(new GsrError(
                ErrorCode.SchemaMismatch,
                "Benchmark trigger field query does not match the registered schema/field."));
        }

        if (signal.Payload.Length != sizeof(long))
        {
            return Result<RuleValue>.Failure(new GsrError(
                ErrorCode.CorruptData,
                "Benchmark trigger payload has an unexpected length."));
        }

        long raw = BinaryPrimitives.ReadInt64LittleEndian(signal.Payload.Span);
        return Result<RuleValue>.Success(new Fixed64RuleValue(new Fixed64(raw)));
    }

    private static Result<T> NotFound<T>(string kind, ObjectRef target, string key)
    {
        return Result<T>.Failure(new GsrError(
            ErrorCode.NotFound,
            "Benchmark query context has no configured " + kind + " value.",
            string.Create(
                CultureInfo.InvariantCulture,
                $"Target={target.Id.High}:{target.Id.Low}; Key={key}.")));
    }
}
