using System.Runtime.InteropServices;
using Gsr.Abstractions.Commands;
using Gsr.Abstractions.Results;
using Gsr.Events.Contracts;

namespace Gsr.Runtime.Commands;

/// <summary>
/// In-memory idempotency cache that keeps command results matchable for a bounded number of commit ticks
/// (ADR-024). A result stored at tick T stays matchable while the commit tick is in [T - retentionTicks + 1, T];
/// once a reported tick falls outside that window the record is dropped and the same <see cref="CommandId"/> or
/// <see cref="IdempotencyKey"/> is executed as a new command. Lookups check the command identifier first and the
/// idempotency key second, and both match exactly. Ticks are reported in non-decreasing order, as the coordinator
/// does; an earlier tick starts the window over empty, and results stored before any tick is reported belong to
/// tick <see cref="long.MinValue"/>.
/// </summary>
/// <remarks>
/// A tick's records hold no object references: results live in slots by value and idempotency keys as content in a
/// character arena, so neither is kept alive by the cache while later GC collections run. A result that carries a
/// reason or events keeps its original instance and is returned as is; any other result is returned as an instance
/// equal to the original. Index, arena and slot capacity is kept at the high-water mark so a steady command volume
/// does not reallocate.
/// </remarks>
public sealed class TickWindowCommandIdempotencyCache : ITickBoundedCommandIdempotencyCache
{
    private readonly object _sync = new();
    private readonly List<Generation> _generations = [];
    private readonly int _retentionTicks;
    private int _current;
    private long _currentTick = long.MinValue;

    public TickWindowCommandIdempotencyCache(int retentionTicks = 1)
    {
        if (retentionTicks <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(retentionTicks), "Retention ticks must be positive.");
        }

        _retentionTicks = retentionTicks;
    }

    public bool TryGet(CommandId commandId, IdempotencyKey idempotencyKey, out CommandResult? result)
    {
        lock (_sync)
        {
            for (int index = 0; index < _generations.Count; index++)
            {
                Generation generation = _generations[index];
                if (generation.IsLive && generation.ByCommandId.TryGetValue(commandId, out int byCommandId))
                {
                    result = generation.Get(byCommandId);
                    return true;
                }
            }

            ReadOnlySpan<char> key = idempotencyKey.Value.AsSpan();
            ulong keyHash = HashKey(key);
            for (int index = 0; index < _generations.Count; index++)
            {
                Generation generation = _generations[index];
                if (generation.IsLive && generation.Keys.TryFind(key, keyHash, generation.Arena, out int byKey))
                {
                    result = generation.Get(byKey);
                    return true;
                }
            }
        }

        result = null;
        return false;
    }

    public void Store(CommandId commandId, IdempotencyKey idempotencyKey, CommandResult result)
    {
        if (result is null)
        {
            throw new ArgumentNullException(nameof(result));
        }

        lock (_sync)
        {
            Generation current = ResolveCurrentGeneration();
            int slot = current.Add(result);
            current.ByCommandId[commandId] = slot;
            current.AddKey(idempotencyKey.Value.AsSpan(), slot);
        }
    }

    public void EvictExpired(long tick)
    {
        lock (_sync)
        {
            if (tick == _currentTick)
            {
                return;
            }

            long oldestRetainedTick = tick < _currentTick ? long.MaxValue : tick - (_retentionTicks - 1);
            for (int index = 0; index < _generations.Count; index++)
            {
                Generation generation = _generations[index];
                if (generation.IsLive && generation.Tick < oldestRetainedTick)
                {
                    generation.Release();
                }
            }

            _current = SelectGeneration(tick);
            _currentTick = tick;
        }
    }

    // Deterministic and only used to pick a probe position; a match is always confirmed by comparing content.
    private static ulong HashKey(ReadOnlySpan<char> key)
    {
        ulong hash = 0x9E3779B97F4A7C15UL ^ (ulong)(uint)key.Length;
        ReadOnlySpan<ulong> chunks = MemoryMarshal.Cast<char, ulong>(key);
        for (int index = 0; index < chunks.Length; index++)
        {
            hash = (hash ^ chunks[index]) * 0xFF51AFD7ED558CCDUL;
        }

        int tail = key.Length & 3;
        if (tail != 0)
        {
            ulong rest = 0;
            for (int index = key.Length - tail; index < key.Length; index++)
            {
                rest = (rest << 16) | (ushort)key[index];
            }

            hash = (hash ^ rest) * 0xFF51AFD7ED558CCDUL;
        }

        hash ^= hash >> 30;
        hash *= 0xBF58476D1CE4E5B9UL;
        hash ^= hash >> 27;
        hash *= 0x94D049BB133111EBUL;
        return hash ^ (hash >> 31);
    }

    private Generation ResolveCurrentGeneration()
    {
        if (_generations.Count == 0)
        {
            Generation generation = new() { Tick = _currentTick, IsLive = true };
            _generations.Add(generation);
            return generation;
        }

        return _generations[_current];
    }

    // A released slot keeps its capacity and is preferred over a generation that never stored a result; a new slot
    // is appended only while fewer than retentionTicks ticks hold results.
    private int SelectGeneration(long tick)
    {
        for (int index = 0; index < _generations.Count; index++)
        {
            Generation generation = _generations[index];
            if (!generation.IsLive)
            {
                generation.Activate(tick);
                return index;
            }
        }

        for (int index = 0; index < _generations.Count; index++)
        {
            Generation generation = _generations[index];
            if (generation.IsEmpty)
            {
                generation.Tick = tick;
                return index;
            }
        }

        Generation appended = new() { Tick = tick, IsLive = true };
        _generations.Add(appended);
        return _generations.Count - 1;
    }

    // Records of one commit tick.
    private sealed class Generation
    {
        private const int InitialCapacity = 16;

        private ResultSlot[] _slots = [];

        private CommandResult?[] _originals = [];

        private int _count;

        private char[] _arena = [];

        private int _arenaLength;

        public long Tick;

        public bool IsLive;

        public Dictionary<CommandId, int> ByCommandId = [];

        public KeyIndex Keys = new();

        public char[] Arena => _arena;

        public bool IsEmpty => _count == 0;

        public int Add(CommandResult result)
        {
            if (_count == _slots.Length)
            {
                Array.Resize(ref _slots, _slots.Length == 0 ? InitialCapacity : _slots.Length * 2);
                Array.Resize(ref _originals, _slots.Length);
            }

            // Only a result with a reason or events needs its instance; the slot reproduces every other result.
            _slots[_count] = new ResultSlot(result);
            _originals[_count] = result.Reason is not null ||
                !ReferenceEquals(result.Events, Array.Empty<EventEnvelope>())
                ? result
                : null;
            return _count++;
        }

        public CommandResult Get(int slot)
        {
            return _originals[slot] ?? _slots[slot].ToResult();
        }

        public void AddKey(ReadOnlySpan<char> key, int slot)
        {
            if (_arenaLength + key.Length > _arena.Length)
            {
                Array.Resize(ref _arena, Math.Max(InitialCapacity, (_arenaLength + key.Length) * 2));
            }

            key.CopyTo(_arena.AsSpan(_arenaLength));
            Keys.Add(HashKey(key), _arenaLength, key.Length, slot);
            _arenaLength += key.Length;
        }

        public void Activate(long tick)
        {
            Tick = tick;
            IsLive = true;
        }

        public void Release()
        {
            Tick = 0;
            IsLive = false;
            ByCommandId.Clear();
            Keys.Clear();
            Array.Clear(_originals, 0, _count);
            _count = 0;
            _arenaLength = 0;
        }
    }

    // Value form of a result without its reason and event list; holds no references.
    private readonly struct ResultSlot
    {
        public ResultSlot(CommandResult result)
        {
            CommandId = result.CommandId;
            Accepted = result.Accepted;
            ErrorCode = result.ErrorCode;
            NewVersion = result.NewVersion;
        }

        public CommandId CommandId { get; }

        public bool Accepted { get; }

        public ErrorCode ErrorCode { get; }

        public long? NewVersion { get; }

        public CommandResult ToResult()
        {
            return new CommandResult(CommandId, Accepted, ErrorCode, null, NewVersion, Array.Empty<EventEnvelope>());
        }
    }

    // Open-addressed index from idempotency key content, held in the owning generation's arena, to a result slot.
    // It stores no references, so key strings are not kept alive by the cache.
    private sealed class KeyIndex
    {
        private const int InitialCapacity = 16;

        // A default Entry reads as occupied, so free positions are written explicitly.
        private static readonly Entry Free = new(0, 0, 0, -1);

        private Entry[] _entries = [];

        private int _count;

        public bool TryFind(ReadOnlySpan<char> key, ulong hash, char[] arena, out int slot)
        {
            if (_entries.Length == 0)
            {
                slot = -1;
                return false;
            }

            uint mask = (uint)(_entries.Length - 1);
            uint position = (uint)hash & mask;
            while (true)
            {
                Entry entry = _entries[position];
                if (entry.Slot < 0)
                {
                    slot = -1;
                    return false;
                }

                if (entry.Hash == hash && entry.Length == key.Length &&
                    arena.AsSpan(entry.Offset, entry.Length).SequenceEqual(key))
                {
                    slot = entry.Slot;
                    return true;
                }

                position = (position + 1) & mask;
            }
        }

        public void Add(ulong hash, int offset, int length, int slot)
        {
            if ((_count + 1) * 4 > _entries.Length * 3)
            {
                Grow();
            }

            Place(new Entry(hash, offset, length, slot));
            _count++;
        }

        public void Clear()
        {
            Array.Fill(_entries, Free);
            _count = 0;
        }

        private void Place(Entry entry)
        {
            uint mask = (uint)(_entries.Length - 1);
            uint position = (uint)entry.Hash & mask;
            while (_entries[position].Slot >= 0)
            {
                position = (position + 1) & mask;
            }

            _entries[position] = entry;
        }

        private void Grow()
        {
            Entry[] previous = _entries;
            _entries = new Entry[previous.Length == 0 ? InitialCapacity : previous.Length * 2];
            Array.Fill(_entries, Free);
            for (int index = 0; index < previous.Length; index++)
            {
                if (previous[index].Slot >= 0)
                {
                    Place(previous[index]);
                }
            }
        }

        private readonly record struct Entry(ulong Hash, int Offset, int Length, int Slot);
    }
}
