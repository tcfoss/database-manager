using TcfOss.DatabaseManager.Core.Common;

namespace TcfOss.DatabaseManager.Postgres.DatabaseObjects.Components;

public closed record PgInheritedIndex(PgIndexDefinition Definition, ObjectIdentifier ParentTable, Identifier? ParentIndexName)
{
    public PgInheritedConstraint? Constraint { get; init; }

    public sealed record Generated(PgIndexDefinition Definition, ObjectIdentifier ParentTable, Identifier? ParentIndexName)
        : PgInheritedIndex(Definition, ParentTable, ParentIndexName);

    public sealed record Existing(PgIndexDefinition Definition, ObjectIdentifier ParentTable, Identifier? ParentIndexName,
        Identifier ChildIndexName) : PgInheritedIndex(Definition, ParentTable, ParentIndexName)
    {
        public bool ExplicitlyAttached { get; init; }
    }
}
