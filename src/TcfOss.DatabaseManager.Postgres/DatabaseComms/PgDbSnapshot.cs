using TcfOss.DatabaseManager.Postgres.DatabaseComms.EntityFramework.Entities;
using TcfOss.DatabaseManager.Postgres.DatabaseComms.EntityFramework.PseudoEntities;

namespace TcfOss.DatabaseManager.Postgres.DatabaseComms;

/// <summary>The system-table rows read for a set of schemas.</summary>
public sealed record PgDbRows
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
    public required IReadOnlyList<RoleEntity> Roles { get; init; }
    public required IReadOnlyList<PolicyEntity> Policies { get; init; }
    public required PgDeparsedText Deparsed { get; init; }
}

/// <summary>
/// Indexed system-table rows and deparsed text for a set of schemas, read in one transaction.
/// </summary>
/// <remarks>
/// <see cref="SchemasById"/>, <see cref="DataTypesById"/>, and <see cref="OperatorClassesById"/>
/// also contain <c>pg_catalog</c> rows, so references to built-ins can be resolved.
/// <see cref="AccessMethodsById"/>, <see cref="ExtensionsById"/>, <see cref="RoutineLanguagesById"/>,
/// <see cref="TablespacesById"/>, and <see cref="RolesById"/> contain every row. <see cref="CollationsById"/> also contains
/// catalog-provided collations referenced by requested columns or types. Dependencies and comments
/// contain the rows involving an object in a requested schema. The remaining rows belong to the
/// requested schemas.
/// </remarks>
public sealed class PgDbSnapshot(PgDbRows rows)
{
    public IReadOnlyDictionary<uint, SchemaEntity> SchemasById { get; } = ById(rows.Schemas, schema => schema.SchemaId);
    public IReadOnlyDictionary<uint, RelationEntity> RelationsById { get; } = ById(rows.Relations, relation => relation.RelationId);
    public IReadOnlyDictionary<uint, IReadOnlyList<ColumnEntity>> ColumnsByRelationId { get; } = GroupById(
            rows.Columns,
            column => column.RelationId,
            columns => columns.OrderBy(column => column.ColumnNumber));
    public IReadOnlyDictionary<uint, DataTypeEntity> DataTypesById { get; } = ById(rows.DataTypes, type => type.DataTypeId);
    public IReadOnlyDictionary<uint, ConstraintEntity> ConstraintsById { get; } = ById(rows.Constraints, constraint => constraint.ConstraintId);
    public IReadOnlyDictionary<uint, IReadOnlyList<ConstraintEntity>> ConstraintsByRelationId { get; } = GroupById(
            rows.Constraints.Where(constraint => constraint.RelationId != 0),
            constraint => constraint.RelationId);
    public IReadOnlyDictionary<uint, IReadOnlyList<ConstraintEntity>> ConstraintsByDataTypeId { get; } = GroupById(
            rows.Constraints.Where(constraint => constraint.DataTypeId != 0),
            constraint => constraint.DataTypeId);
    public IReadOnlyDictionary<uint, IndexEntity> IndexesById { get; } = ById(rows.Indexes, index => index.IndexId);
    public IReadOnlyDictionary<uint, IReadOnlyList<IndexEntity>> IndexesByRelationId { get; } = GroupById(rows.Indexes, index => index.RelationId);
    public IReadOnlyDictionary<uint, RoutineEntity> RoutinesById { get; } = ById(rows.Routines, routine => routine.RoutineId);
    public IReadOnlyDictionary<uint, TriggerEntity> TriggersById { get; } = ById(rows.Triggers, trigger => trigger.TriggerId);
    public IReadOnlyDictionary<uint, IReadOnlyList<TriggerEntity>> TriggersByRelationId { get; } = GroupById(rows.Triggers, trigger => trigger.RelationId);
    public IReadOnlyDictionary<uint, RewriteRuleEntity> RewriteRulesById { get; } = ById(rows.RewriteRules, rule => rule.RuleId);
    public IReadOnlyDictionary<uint, IReadOnlyList<RewriteRuleEntity>> RewriteRulesByRelationId { get; } = GroupById(rows.RewriteRules, rule => rule.RelationId);
    public IReadOnlyDictionary<(uint ClassId, uint ObjectId, int SubObjectId), IReadOnlyList<DependencyEntity>>
        DependenciesByObject
    { get; } = GroupByObject(rows.Dependencies, dependency =>
            (dependency.ObjectClassId, dependency.ObjectId, dependency.ObjectSubId));
    public IReadOnlyDictionary<(uint ClassId, uint ObjectId, int SubObjectId), IReadOnlyList<DependencyEntity>>
        DependenciesByReferencedObject
    { get; } = GroupByObject(rows.Dependencies, dependency =>
            (dependency.ReferencedObjectClassId, dependency.ReferencedObjectId, dependency.ReferencedObjectSubId));
    public IReadOnlyDictionary<(uint ClassId, uint ObjectId, int SubObjectId), IReadOnlyList<ObjectCommentEntity>>
        ObjectCommentsByObject
    { get; } = GroupByObject(rows.ObjectComments, comment =>
            (comment.ObjectClassId, comment.ObjectId, comment.ObjectSubId));
    public IReadOnlyDictionary<uint, CollationEntity> CollationsById { get; } = ById(rows.Collations, collation => collation.CollationId);
    public IReadOnlyDictionary<uint, IReadOnlyList<EnumLabelEntity>> EnumLabelsByDataTypeId { get; } = GroupById(
            rows.EnumLabels,
            label => label.DataTypeId,
            labels => labels.OrderBy(label => label.SortOrder));
    public IReadOnlyDictionary<uint, SequenceEntity> SequencesById { get; } = ById(rows.Sequences, sequence => sequence.SequenceId);
    public IReadOnlyDictionary<uint, IReadOnlyList<ColumnExpressionEntity>> ColumnExpressionsByRelationId { get; } = GroupById(rows.ColumnExpressions, expression => expression.RelationId);
    public IReadOnlyDictionary<uint, AccessMethodEntity> AccessMethodsById { get; } = ById(rows.AccessMethods, method => method.AccessMethodId);
    public IReadOnlyDictionary<uint, RangeTypeEntity> RangeTypesByDataTypeId { get; } = ById(rows.RangeTypes, range => range.DataTypeId);
    public IReadOnlyDictionary<uint, IReadOnlyList<RelationInheritanceEntity>> RelationInheritancesByRelationId { get; } = GroupById(
            rows.RelationInheritances,
            inheritance => inheritance.RelationId,
            inheritances => inheritances.OrderBy(inheritance => inheritance.SequenceNumber));
    public IReadOnlyDictionary<uint, PartitionedTableEntity> PartitionedTablesByRelationId { get; } = ById(rows.PartitionedTables, table => table.RelationId);
    public IReadOnlyDictionary<uint, ExtensionEntity> ExtensionsById { get; } = ById(rows.Extensions, extension => extension.ExtensionId);
    public IReadOnlyDictionary<uint, RoutineLanguageEntity> RoutineLanguagesById { get; } = ById(rows.RoutineLanguages, language => language.LanguageId);
    public IReadOnlyDictionary<uint, TablespaceEntity> TablespacesById { get; } = ById(rows.Tablespaces, tablespace => tablespace.TablespaceId);
    public IReadOnlyDictionary<uint, OperatorClassEntity> OperatorClassesById { get; } = ById(rows.OperatorClasses, operatorClass => operatorClass.OperatorClassId);
    public IReadOnlyDictionary<uint, RoleEntity> RolesById { get; } = ById(rows.Roles, role => role.RoleId);
    public IReadOnlyDictionary<uint, IReadOnlyList<PolicyEntity>> PoliciesByRelationId { get; } = GroupById(
            rows.Policies,
            policy => policy.RelationId,
            policies => policies.OrderBy(policy => policy.Name, StringComparer.Ordinal));
    public IReadOnlyDictionary<uint, DeparsedDomainEntity> DeparsedDomainsByTypeId { get; } = ById(rows.Deparsed.Domains, domain => domain.TypeId);
    public IReadOnlyDictionary<(uint RelationId, short ColumnNumber), DeparsedColumnEntity> DeparsedColumnsByRelationIdAndColumnNumber { get; } = rows.Deparsed.Columns.ToDictionary(
            row => (row.RelationId, row.ColumnNumber));
    public IReadOnlyDictionary<uint, DeparsedRelationEntity> DeparsedRelationsByRelationId { get; } = ById(
        rows.Deparsed.Relations,
        relation => relation.RelationId);
    public IReadOnlyDictionary<uint, DeparsedPolicyEntity> DeparsedPoliciesByPolicyId { get; } = ById(
        rows.Deparsed.Policies,
        policy => policy.PolicyId);
    public IReadOnlyDictionary<(uint ClassId, uint ObjectId), DeparsedObjectEntity> DeparsedObjectsByObject { get; } = rows.Deparsed.Objects.ToDictionary(
            row => (row.ClassId, row.ObjectId));
    public PgDeparsedText Deparsed { get; } = rows.Deparsed;

    public PgDbRows ToRows()
    {
        return new PgDbRows
        {
            Schemas = [.. SchemasById.Values],
            Relations = [.. RelationsById.Values],
            Columns = [.. Flatten(ColumnsByRelationId)],
            DataTypes = [.. DataTypesById.Values],
            Constraints = [.. ConstraintsById.Values],
            Indexes = [.. IndexesById.Values],
            Routines = [.. RoutinesById.Values],
            Triggers = [.. TriggersById.Values],
            RewriteRules = [.. RewriteRulesById.Values],
            Dependencies = [.. Flatten(DependenciesByObject)],
            ObjectComments = [.. Flatten(ObjectCommentsByObject)],
            Collations = [.. CollationsById.Values],
            EnumLabels = [.. Flatten(EnumLabelsByDataTypeId)],
            Sequences = [.. SequencesById.Values],
            ColumnExpressions = [.. Flatten(ColumnExpressionsByRelationId)],
            AccessMethods = [.. AccessMethodsById.Values],
            RangeTypes = [.. RangeTypesByDataTypeId.Values],
            RelationInheritances = [.. Flatten(RelationInheritancesByRelationId)],
            PartitionedTables = [.. PartitionedTablesByRelationId.Values],
            Extensions = [.. ExtensionsById.Values],
            RoutineLanguages = [.. RoutineLanguagesById.Values],
            Tablespaces = [.. TablespacesById.Values],
            OperatorClasses = [.. OperatorClassesById.Values],
            Roles = [.. RolesById.Values],
            Policies = [.. Flatten(PoliciesByRelationId)],
            Deparsed = Deparsed
        };
    }

    private static Dictionary<uint, T> ById<T>(IEnumerable<T> rows, Func<T, uint> getId)
    {
        return rows.ToDictionary(getId);
    }

    private static Dictionary<uint, IReadOnlyList<T>> GroupById<T>(
        IEnumerable<T> rows,
        Func<T, uint> getId,
        Func<IEnumerable<T>, IEnumerable<T>>? order = null)
    {
        return rows
            .GroupBy(getId)
            .ToDictionary(
                group => group.Key,
                group => (IReadOnlyList<T>)(order is null ? [.. group] : order(group).ToArray()));
    }

    private static Dictionary<(uint ClassId, uint ObjectId, int SubObjectId), IReadOnlyList<T>> GroupByObject<T>(
        IEnumerable<T> rows,
        Func<T, (uint ClassId, uint ObjectId, int SubObjectId)> getObjectKey)
    {
        return rows
            .GroupBy(getObjectKey)
            .ToDictionary(group => group.Key, group => (IReadOnlyList<T>)[.. group]);
    }

    private static IEnumerable<T> Flatten<T>(
        IReadOnlyDictionary<uint, IReadOnlyList<T>> groups)
    {
        return groups.Values.SelectMany(rows => rows);
    }

    private static IEnumerable<T> Flatten<T>(
        IReadOnlyDictionary<(uint ClassId, uint ObjectId, int SubObjectId), IReadOnlyList<T>> groups)
    {
        return groups.Values.SelectMany(rows => rows);
    }
}
