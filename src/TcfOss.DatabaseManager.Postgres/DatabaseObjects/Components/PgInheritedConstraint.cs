using TcfOss.DatabaseManager.Core;
using TcfOss.DatabaseManager.Core.Common;
using TcfOss.DatabaseManager.Core.DatabaseObjects.Components;

namespace TcfOss.DatabaseManager.Postgres.DatabaseObjects.Components;

public sealed record PgInheritedConstraint(
    ObjectIdentifier ParentTable,
    Identifier? ParentName,
    bool IsPrimary,
    SqlValueList<Identifier> Columns,
    IncludedColumns? IncludedColumns,
    PgConstraintOptions Options)
{
    public bool NullsNotDistinct { get; init; }
}
