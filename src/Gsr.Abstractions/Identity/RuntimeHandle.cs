using Gsr.Abstractions.Results;

namespace Gsr.Abstractions.Identity;

/// <summary>
/// Runtime-only object handle valid only for the current world epoch and object generation.
/// It is not persisted and does not convert implicitly to <see cref="ObjectRef"/>.
/// </summary>
public readonly record struct RuntimeHandle
{
    public int Index { get; }
    public uint Generation { get; }
    public ulong WorldEpoch { get; }

    private RuntimeHandle(int index, uint generation, ulong worldEpoch)
    {
        Index = index;
        Generation = generation;
        WorldEpoch = worldEpoch;
    }

    public static Result<RuntimeHandle> Create(int index, uint generation, ulong worldEpoch)
    {
        if (index < 0 || generation == 0 || worldEpoch == 0)
        {
            return Result<RuntimeHandle>.Failure(new GsrError(ErrorCode.InvalidArgument, "RuntimeHandle is invalid."));
        }

        return Result<RuntimeHandle>.Success(new RuntimeHandle(index, generation, worldEpoch));
    }
}
