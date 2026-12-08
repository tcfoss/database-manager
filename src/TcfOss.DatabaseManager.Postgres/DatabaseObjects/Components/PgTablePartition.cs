using TcfOss.DatabaseManager.Core;
using TcfOss.DatabaseManager.Core.Common;
using TcfOss.DatabaseManager.Core.Statements.Components;

namespace TcfOss.DatabaseManager.Postgres.DatabaseObjects.Components;

public record PgTablePartition(ObjectIdentifier Parent, PgPartitionBounds Bound)
{
    // Emission hints do not participate in equality of effective definitions.
    public SqlValueList<Identifier> NullDefaultOverrides { get; init; } = [];
    public SqlValueList<Identifier> InheritedForeignKeys { get; init; } = [];

    public virtual bool Equals(PgTablePartition? other)
    {
        return other != null
            && EqualityContract == other.EqualityContract
            && Parent == other.Parent
            && Bound == other.Bound;
    }

    public override int GetHashCode()
    {
        return HashCode.Combine(Parent, Bound);
    }

    public PgPartitionOf ToStatementPartitionOf(bool includeSchema)
    {
        return new PgPartitionOf(Parent.ToObjectName(includeSchema ? 2 : 1), Bound.ToStatementBound());
    }
}
