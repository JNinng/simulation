namespace Gsr.Abstractions.Serialization;

/// <summary>
/// Stable identifier for a persisted schema; class names are never used as schema identity.
/// </summary>
public readonly record struct SchemaId(string Value) : IComparable<SchemaId>
{
    public int CompareTo(SchemaId other) => string.CompareOrdinal(Value, other.Value);
}
