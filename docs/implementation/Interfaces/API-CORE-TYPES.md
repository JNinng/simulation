# API 契约 · Shared Numeric / Command / Schema Types

API IDs：`API-CORE-005`、`API-CORE-006`、`API-CORE-007` 及共享基础类型。此类全部位于 `Gsr.Abstractions`，不得依赖 Runtime/Domain。

## Fixed64

```csharp
namespace Gsr.Abstractions.Numerics;

public enum FixedRoundingMode : byte { TowardZero = 1, Floor = 2, Ceiling = 3, ToEven = 4 }

public readonly record struct Fixed64(long Raw)
{
    public const int FractionalBits = 32;
    public static Fixed64 Zero => new(0);
    public static Fixed64 One => new(1L << FractionalBits);
    public static Fixed64 FromInt64(long value)
    {
        Int128 raw = (Int128)value << FractionalBits;
        return new Fixed64(FixedMath.CheckedLong(raw));
    }
    public static Fixed64 FromRaw(long raw) => new(raw);
    public static long ToInt64(Fixed64 value, FixedRoundingMode mode)
        => FixedMath.RoundShift(value.Raw, FractionalBits, mode);
}

public static class FixedMath
{
    public static Fixed64 Add(Fixed64 left, Fixed64 right)
        => new(checked(left.Raw + right.Raw));
    public static Fixed64 Subtract(Fixed64 left, Fixed64 right)
        => new(checked(left.Raw - right.Raw));
    public static Fixed64 Multiply(Fixed64 left, Fixed64 right, FixedRoundingMode mode)
    {
        Int128 product = (Int128)left.Raw * right.Raw;
        Int128 divisor = (Int128)1 << Fixed64.FractionalBits;
        Int128 quotient = product / divisor;
        Int128 remainder = product % divisor;
        return new Fixed64(CheckedLong(ApplyRounding(quotient, remainder, divisor, mode)));
    }
    public static Fixed64 Divide(Fixed64 numerator, Fixed64 denominator, FixedRoundingMode mode)
    {
        if (denominator.Raw == 0) throw new DivideByZeroException();
        Int128 scaled = (Int128)numerator.Raw << Fixed64.FractionalBits;
        Int128 quotient = scaled / denominator.Raw;
        Int128 remainder = scaled % denominator.Raw;
        return new Fixed64(CheckedLong(ApplyRounding(quotient, remainder, denominator.Raw, mode)));
    }
    public static Fixed64 Clamp(Fixed64 value, Fixed64 min, Fixed64 max)
    {
        if (min.Raw > max.Raw) throw new ArgumentException("Minimum exceeds maximum.");
        return new Fixed64(Math.Clamp(value.Raw, min.Raw, max.Raw));
    }
    internal static long RoundShift(long value, int bits, FixedRoundingMode mode)
    {
        Int128 divisor = (Int128)1 << bits;
        Int128 quotient = (Int128)value / divisor; // C# Int128 division truncates toward zero.
        Int128 remainder = (Int128)value % divisor;
        return CheckedLong(ApplyRounding(quotient, remainder, divisor, mode));
    }
    internal static long CheckedLong(Int128 value)
        => value < long.MinValue || value > long.MaxValue
            ? throw new OverflowException("Fixed64 overflow.") : (long)value;
    private static Int128 ApplyRounding(Int128 quotient, Int128 remainder, Int128 divisor, FixedRoundingMode mode)
    {
        if (remainder == 0 || mode == FixedRoundingMode.TowardZero) return quotient;
        bool negative = (remainder > 0) != (divisor > 0);
        Int128 twiceRemainder = Int128.Abs(remainder) * 2;
        Int128 absoluteDivisor = Int128.Abs(divisor);
        return mode switch
        {
            FixedRoundingMode.Floor => negative ? quotient - 1 : quotient,
            FixedRoundingMode.Ceiling => negative ? quotient : quotient + 1,
            FixedRoundingMode.ToEven => twiceRemainder > absoluteDivisor ||
                (twiceRemainder == absoluteDivisor && (quotient & 1) != 0)
                    ? quotient + (negative ? -1 : 1) : quotient,
            _ => throw new ArgumentOutOfRangeException(nameof(mode))
        };
    }
}
```

## Shared schema and message identifiers

```csharp
namespace Gsr.Abstractions.Serialization;
public readonly record struct SchemaId(string Value);
```

```csharp
using Gsr.Abstractions.Identity;
namespace Gsr.Abstractions.Messages;
public readonly record struct EventId(StableId Value);
public readonly record struct EventTypeId(string Value);
public readonly record struct TimeDomainId(string Value);
public readonly record struct TimePoint(TimeDomainId Domain, long Units);
public readonly record struct TimeDuration(TimeDomainId Domain, long Units);
public readonly record struct CausalityId(StableId Value);
```

## Commands

```csharp
using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Serialization;
using Gsr.Abstractions.Results;
namespace Gsr.Abstractions.Commands;
public readonly record struct CommandId(StableId Value);
public readonly record struct IdempotencyKey(string Value);
public readonly record struct CommandOrderKey(long TargetTick, int CommitPhaseOrdinal,
    string ProcessorId, int PartitionId, long LocalSequence, CommandId CommandId);

public interface ICommand
{
    CommandId Id { get; }
    SchemaId Schema { get; }
    int SchemaVersion { get; }
}

// Event handlers and other infrastructure propose typed commands through this port.
// The Scheduling assembly implements it with its private, single-writer IntentBuffer.
public interface ICommandProposalSink
{
    Result<Unit> Add(ICommand command);
}
```

类型归属刻意拆分：Events/Time 依赖 `Abstractions.Messages`；命令排序和 `ICommand` 位于 `Abstractions.Commands`；`SchemaId` 是跨持久化与 Mod 使用的共享标识。Scheduling 只依赖 Abstractions.Commands，不依赖 Runtime；CommitCoordinator 位于 Runtime 并消费 Scheduling.IntentBuffer，避免循环依赖。

固定点算法的舍入、极值、溢出必须有 golden tests（正负值、半值 tie、最小/最大 raw）；任何溢出不得 wrap。业务层将 OverflowException 映射为 Validation/DomainRejected 或 CoreFault，按数据语义决定。


## API-CORE-007 · Owned Resource Key

```csharp
using Gsr.Abstractions.Identity;

namespace Gsr.Abstractions.Lifecycle;

public readonly record struct OwnedResourceKey(
    StableId OwnerInstanceId,
    string ResourceKindId,
    StableId ResourceId);
```

`OwnerInstanceId` 是持有该资源的 Rule/Effect/Workflow 实例 StableId；`ResourceKindId` 必须使用已注册、命名空间限定的稳定标识（例如 `gsr.attribute.modifier`、`gsr.time.timer`）；`ResourceId` 是被拥有资源自己的 StableId。此类型只表达所有权索引，不承担资源创建/销毁；各资源 owner 通过本领域服务执行幂等清理。

## API-CORE-005 · Deterministic Random Stream

```csharp
using Gsr.Abstractions.Identity;
using Gsr.Abstractions.Numerics;
using Gsr.Abstractions.Results;

namespace Gsr.Abstractions.Random;

public sealed record RngStateDto(string AlgorithmId, int AlgorithmVersion,
    string SeedDerivationId, int SeedDerivationVersion,
    ulong S0, ulong S1, ulong S2, ulong S3, ulong DrawCount);
public readonly record struct RngStreamKey(WorldId WorldId, StableId OwnerId,
    string StreamName, int StreamVersion);

public interface IRandomStream
{
    RngStreamKey Key { get; }
    ulong DrawCount { get; }
    ulong NextUInt64();
    int NextInt32(int exclusiveUpperBound);
    Fixed64 NextUnitFixed64(); // [0,1)，不包含 1
    RngStateDto Capture();
}

public interface IRandomService
{
    Result<IRandomStream> Open(RngStreamKey key); // 同一 key 在 World 内只返回唯一 owner lane stream
    Result<IRandomStream> Restore(RngStreamKey key, RngStateDto state);
}
```

`IRandomStream` 是 mutable runtime object，不线程安全、不可跨 Worker 共享；只有其 Owner Lane 可调用。`Open`/`Restore` 必须验证 World/Owner/StreamName/Version 和算法版本。`NextInt32` 使用 rejection sampling 消除 modulo bias；被拒绝的 draw 也增加 DrawCount。`NextUnitFixed64` 从高 32 位构造 Q32.32 raw，范围为 `[0,1)`。首版算法建议为 xoshiro256** v1，种子派生使用 SplitMix64；正式选择仍受 ADR-009 原型 gate 约束。
