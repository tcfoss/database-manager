using TcfOss.DatabaseManager.Core;
using TcfOss.DatabaseManager.Core.Common;
using TcfOss.DatabaseManager.Core.DatabaseObjects.Attributes;
using TcfOss.DatabaseManager.Core.DatabaseObjects.Components;
using TcfOss.DatabaseManager.Core.Expressions;

namespace TcfOss.DatabaseManager.Postgres.DatabaseObjects.Components;

public sealed record PgIndexDefinition(SqlValueList<PgKeyPart> Columns)
{
    public Identifier? Tablespace { get; init; }
    public bool Unique { get; init; }
    public bool NullsNotDistinct { get; init; }
    public IndexMethod Method { get; init; } = IndexMethod.Default;
    public Expression? Predicate { get; init; }
    public Expression? NormalizedPredicate { get; init; }
    public IncludedColumns? IncludedColumns { get; init; }
    public uint? FillFactor { get; init; }
    public PgIndexBufferingMode? Buffering { get; init; }
    public bool? DeduplicateItems { get; init; }

    public bool Equals(PgIndexDefinition? other)
    {
        return other is not null
            && Tablespace == other.Tablespace
            && Unique == other.Unique
            && NullsNotDistinct == other.NullsNotDistinct
            && Method == other.Method
            && (NormalizedPredicate ?? Predicate) == (other.NormalizedPredicate ?? other.Predicate)
            && IncludedColumns == other.IncludedColumns
            && Columns.Equals(other.Columns)
            && FillFactor == other.FillFactor
            && Buffering == other.Buffering
            && DeduplicateItems == other.DeduplicateItems;
    }

    public override int GetHashCode()
    {
        return HashCode.Combine(
            HashCode.Combine(Tablespace, Unique, Method, NormalizedPredicate ?? Predicate, IncludedColumns, Columns),
            FillFactor, Buffering, DeduplicateItems, NullsNotDistinct);
    }

    internal bool IsPartitionCompatibleWith(PgIndexDefinition other)
    {
        return Unique == other.Unique
            && NullsNotDistinct == other.NullsNotDistinct
            && Method == other.Method
            && (NormalizedPredicate ?? Predicate) == (other.NormalizedPredicate ?? other.Predicate)
            && IncludedColumns == other.IncludedColumns
            // PostgreSQL's partition attachment comparison ignores sort direction and null ordering.
            && Columns.Select(WithoutOrdering).SequenceEqual(other.Columns.Select(WithoutOrdering));
    }

    private static PgKeyPart WithoutOrdering(PgKeyPart key)
    {
        return key.Direction == null && key.NullsOrder == null ? key : key with { Direction = null, NullsOrder = null };
    }
}
