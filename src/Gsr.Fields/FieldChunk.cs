using Gsr.Abstractions.Numerics;

namespace Gsr.Fields.Contracts;

/// <summary>
/// Internal chunk storage for one field chunk. Dense chunks own a lazily allocated cubic array defaulting to zero;
/// sparse chunks store only nonzero cells in a private dictionary. No internal array or dictionary is ever exposed.
/// Chunk instances are mutated only while the owning <see cref="FieldStore"/> lock is held.
/// </summary>
internal sealed class FieldChunk
{
    private readonly FieldChunkKey _key;
    private readonly int _edgeLength;
    private readonly int _cellCount;
    private readonly bool _isSparse;
    private Fixed64[]? _denseValues;
    private Dictionary<int, Fixed64>? _sparseValues;

    internal FieldChunk(FieldChunkKey key, bool isSparse, int edgeLength, long version)
    {
        _key = key;
        _isSparse = isSparse;
        _edgeLength = edgeLength;
        _cellCount = checked(edgeLength * edgeLength * edgeLength);
        Version = version;
    }

    internal FieldChunkKey Key => _key;

    internal long Version { get; set; }

    internal bool IsSparse => _isSparse;

    internal int CellCount => _cellCount;

    internal static int ComputeCellIndex(int localX, int localY, int localZ, int edgeLength)
        => ((localX * edgeLength) + localY) * edgeLength + localZ;

    internal Fixed64 GetValue(int cellIndex)
    {
        if (_isSparse)
        {
            return _sparseValues is not null && _sparseValues.TryGetValue(cellIndex, out Fixed64 value)
                ? value
                : Fixed64.Zero;
        }

        return _denseValues is not null ? _denseValues[cellIndex] : Fixed64.Zero;
    }

    internal void ApplyFinalValue(int cellIndex, Fixed64 value)
    {
        if (_isSparse)
        {
            if (value.Raw == 0)
            {
                _sparseValues?.Remove(cellIndex);
                return;
            }

            _sparseValues ??= new Dictionary<int, Fixed64>();
            _sparseValues[cellIndex] = value;
            return;
        }

        if (value.Raw == 0)
        {
            if (_denseValues is not null)
            {
                _denseValues[cellIndex] = value;
            }

            return;
        }

        _denseValues ??= new Fixed64[_cellCount];
        _denseValues[cellIndex] = value;
    }

    internal FieldCellSnapshot[] ExportCells()
    {
        List<FieldCellSnapshot> cells = new();
        if (_isSparse)
        {
            if (_sparseValues is { Count: > 0 })
            {
                int[] indices = new int[_sparseValues.Count];
                _sparseValues.Keys.CopyTo(indices, 0);
                Array.Sort(indices);
                foreach (int index in indices)
                {
                    if (!_sparseValues.TryGetValue(index, out Fixed64 value))
                    {
                        throw new InvalidOperationException(
                            "CoreInvariantViolation: sparse chunk cell disappeared during snapshot export.");
                    }

                    cells.Add(CreateCellSnapshot(index, value));
                }
            }
        }
        else if (_denseValues is not null)
        {
            for (int index = 0; index < _denseValues.Length; index++)
            {
                Fixed64 value = _denseValues[index];
                if (value.Raw != 0)
                {
                    cells.Add(CreateCellSnapshot(index, value));
                }
            }
        }

        return cells.ToArray();
    }

    internal bool ValidateStorage(FieldDefinition definition, out string? detail)
    {
        if (_isSparse != definition.IsSparse)
        {
            detail = $"Chunk '{_key}' storage kind does not match field definition.";
            return false;
        }

        if (_cellCount != definition.ChunkEdgeLength * definition.ChunkEdgeLength * definition.ChunkEdgeLength ||
            _edgeLength != definition.ChunkEdgeLength)
        {
            detail = $"Chunk '{_key}' edge length does not match field definition.";
            return false;
        }

        if (Version < 1)
        {
            detail = $"Chunk '{_key}' has invalid version {Version}.";
            return false;
        }

        if (_isSparse)
        {
            if (_sparseValues is null)
            {
                detail = null;
                return true;
            }

            foreach (KeyValuePair<int, Fixed64> entry in _sparseValues)
            {
                if (entry.Key < 0 || entry.Key >= _cellCount)
                {
                    detail = $"Sparse chunk '{_key}' contains out-of-range cell index {entry.Key}.";
                    return false;
                }

                if (entry.Value.Raw == 0)
                {
                    detail = $"Sparse chunk '{_key}' contains a stored zero cell at index {entry.Key}.";
                    return false;
                }

                if (!FieldNumericPolicy.IsStorageValueValid(definition, entry.Value))
                {
                    detail = $"Sparse chunk '{_key}' contains invalid value at index {entry.Key}.";
                    return false;
                }
            }

            detail = null;
            return true;
        }

        if (_denseValues is not null)
        {
            if (_denseValues.Length != _cellCount)
            {
                detail = $"Dense chunk '{_key}' array length does not match chunk volume.";
                return false;
            }

            for (int index = 0; index < _denseValues.Length; index++)
            {
                Fixed64 value = _denseValues[index];
                if (value.Raw != 0 && !FieldNumericPolicy.IsStorageValueValid(definition, value))
                {
                    detail = $"Dense chunk '{_key}' contains invalid value at index {index}.";
                    return false;
                }
            }
        }

        detail = null;
        return true;
    }

    private FieldCellSnapshot CreateCellSnapshot(int index, Fixed64 value)
    {
        int z = index % _edgeLength;
        int remainder = index / _edgeLength;
        int y = remainder % _edgeLength;
        int x = remainder / _edgeLength;
        return new FieldCellSnapshot(x, y, z, value);
    }
}
