using TcfOss.DatabaseManager.Postgres.DatabaseComms.EntityFramework.Entities;

namespace TcfOss.DatabaseManager.Postgres.DatabaseComms;

/// <summary>
/// The system-table rows and deparsed text for a set of schemas, read in one transaction.
/// </summary>
/// <remarks>
/// <see cref="Schemas"/>, <see cref="DataTypes"/>, and <see cref="OperatorClasses"/> also contain
/// <c>pg_catalog</c> rows, so references to built-ins can be resolved.
/// <see cref="AccessMethods"/>, <see cref="Extensions"/>, <see cref="RoutineLanguages"/>, and
/// <see cref="Tablespaces"/> contain every row. <see cref="Dependencies"/> and
/// <see cref="ObjectComments"/> contain the rows involving an object in a requested schema. The
/// remaining lists contain only rows belonging to the requested schemas.
/// </remarks>
public sealed record PgDbSnapshot
{
    public required IReadOnlyList<SchemaEntity> Schemas { get; init; }
    public required IReadOnlyList<RelationEntity> Relations { get; init; }
    public required IReadOnlyList<ColumnEntity> Columns { get; init; }
    public required IReadOnlyList<DataTypeEntity> DataTypes { get; init; }
    public required IReadOnlyList<ConstraintEntity> Constraints { get; init; }
    public required IReadOnlyList<IndexEntity> Indexes { get; init; }
    public required IReadOnlyList<RoutineEntity> Routines { get; init; }
    public required IReadOnlyList<TriggerEntity> Triggers { get; init; }
    public required IReadOnlyList<RewriteRuleEntity> RewriteRules { get; init; }
    public required IReadOnlyList<DependencyEntity> Dependencies { get; init; }
    public required IReadOnlyList<ObjectCommentEntity> ObjectComments { get; init; }
    public required IReadOnlyList<CollationEntity> Collations { get; init; }
    public required IReadOnlyList<EnumLabelEntity> EnumLabels { get; init; }
    public required IReadOnlyList<SequenceEntity> Sequences { get; init; }
    public required IReadOnlyList<ColumnExpressionEntity> ColumnExpressions { get; init; }
    public required IReadOnlyList<AccessMethodEntity> AccessMethods { get; init; }
    public required IReadOnlyList<RangeTypeEntity> RangeTypes { get; init; }
    public required IReadOnlyList<RelationInheritanceEntity> RelationInheritances { get; init; }
    public required IReadOnlyList<PartitionedTableEntity> PartitionedTables { get; init; }
    public required IReadOnlyList<ExtensionEntity> Extensions { get; init; }
    public required IReadOnlyList<RoutineLanguageEntity> RoutineLanguages { get; init; }
    public required IReadOnlyList<TablespaceEntity> Tablespaces { get; init; }
    public required IReadOnlyList<OperatorClassEntity> OperatorClasses { get; init; }
    public required PgDeparsedText Deparsed { get; init; }
}
