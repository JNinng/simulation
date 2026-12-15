using Gsr.Abstractions.Results;

namespace Gsr.Domains.StatusEffects.Contracts;

/// <summary>Runtime registry of status effect handlers keyed by unique effect kind identifier.</summary>
public interface IStatusEffectHandlerRegistry
{
    Result<Unit> Register(IStatusEffectHandler handler);

    Result<IStatusEffectHandler> Get(string effectKindId);

    IReadOnlyList<IStatusEffectHandler> Enumerate();
}

/// <summary>
/// Thread-safe runtime registry of stateless status effect handlers. Effect kind identifiers must be valid tokens and
/// unique; enumeration is deterministic by ordinal effect kind identifier. Handler instances are runtime-only and
/// are rebuilt by registration after snapshot restore rather than being persisted.
/// </summary>
public sealed class StatusEffectHandlerRegistry : IStatusEffectHandlerRegistry
{
    private readonly object _sync = new();
    private readonly Dictionary<string, IStatusEffectHandler> _handlers = new(StringComparer.Ordinal);

    public Result<Unit> Register(IStatusEffectHandler handler)
    {
        if (handler is null)
        {
            return Result<Unit>.Failure(new GsrError(
                ErrorCode.InvalidArgument,
                "Status effect handler is null."));
        }

        string? effectKindId = handler.EffectKindId;
        if (!StatusEffectValidation.IsValidIdentifier(effectKindId))
        {
            return Result<Unit>.Failure(new GsrError(
                ErrorCode.ValidationFailed,
                "Status effect handler effect kind identifier is invalid.",
                $"EffectKindId='{effectKindId}'."));
        }

        lock (_sync)
        {
            if (_handlers.ContainsKey(effectKindId!))
            {
                return Result<Unit>.Failure(new GsrError(
                    ErrorCode.DuplicateIdentity,
                    "Status effect handler effect kind is already registered.",
                    $"EffectKindId='{effectKindId}'."));
            }

            _handlers.Add(effectKindId!, handler);
        }

        return Result<Unit>.Success(Unit.Value);
    }

    public Result<IStatusEffectHandler> Get(string effectKindId)
    {
        if (string.IsNullOrWhiteSpace(effectKindId))
        {
            return Result<IStatusEffectHandler>.Failure(new GsrError(
                ErrorCode.InvalidArgument,
                "Status effect handler effect kind identifier is empty."));
        }

        lock (_sync)
        {
            if (_handlers.TryGetValue(effectKindId, out IStatusEffectHandler? handler))
            {
                return Result<IStatusEffectHandler>.Success(handler);
            }
        }

        return Result<IStatusEffectHandler>.Failure(new GsrError(
            ErrorCode.NotFound,
            "Status effect handler is not registered.",
            $"EffectKindId='{effectKindId}'."));
    }

    public IReadOnlyList<IStatusEffectHandler> Enumerate()
    {
        lock (_sync)
        {
            List<KeyValuePair<string, IStatusEffectHandler>> entries = new(_handlers.Count);
            foreach (KeyValuePair<string, IStatusEffectHandler> pair in _handlers)
            {
                entries.Add(pair);
            }

            entries.Sort(static (left, right) => string.CompareOrdinal(left.Key, right.Key));
            IStatusEffectHandler[] handlers = new IStatusEffectHandler[entries.Count];
            for (int index = 0; index < entries.Count; index++)
            {
                handlers[index] = entries[index].Value;
            }

            return Array.AsReadOnly(handlers);
        }
    }
}
