using System.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using TcfOss.DatabaseManager.Postgres.Configuration.Attributes;
using TcfOss.DatabaseManager.Postgres.DatabaseComms.EntityFramework;
using TcfOss.DatabaseManager.Postgres.DatabaseComms.EntityFramework.Entities;
using TcfOss.DatabaseManager.Postgres.DatabaseComms.ObjectMapping;

namespace TcfOss.DatabaseManager.Postgres.DatabaseComms;

/// <summary>
/// Reads the system-table rows for the configured schemas in one REPEATABLE READ, READ ONLY
/// transaction, so every row comes from the same snapshot.
/// </summary>
/// <remarks>
/// The scope of each read mirrors the dbman-dev generator that records the test data. Providers
/// without transactions (the in-memory test provider) read without one.
/// </remarks>
public sealed class PgObjectRepo(
    IDbContextFactory<PgContext> contextFactory,
    IRetrieveDeparsedText deparsedTextRetriever) : IRetrievePgObjects
{
    private const string BuiltInSchema = "pg_catalog";
    private const string ReadOnlyTransaction = "SET TRANSACTION READ ONLY";

    private readonly IDbContextFactory<PgContext> _contextFactory = contextFactory;
    private readonly IRetrieveDeparsedText _deparsedTextRetriever = deparsedTextRetriever;

    public async Task<PgDbSnapshot> GetSnapshotAsync(
        IReadOnlyCollection<string> schemas, CancellationToken cancellationToken = default)
    {
        string[] schemaNames = [.. schemas];
        await using PgContext context = await _contextFactory.CreateDbContextAsync(cancellationToken);
        context.ChangeTracker.QueryTrackingBehavior = QueryTrackingBehavior.NoTracking;
        await using IDbContextTransaction? transaction = await BeginSnapshotAsync(context, cancellationToken);

        List<SchemaEntity> schemaRows = await context.Schemas
            .Where(schema => schema.Name == BuiltInSchema || schemaNames.Contains(schema.Name))
            .ToListAsync(cancellationToken);
        uint[] lookupSchemaIds = [.. schemaRows.Select(schema => schema.SchemaId)];
        uint[] schemaIds = [.. schemaRows
            .Where(schema => schema.Name != BuiltInSchema)
            .Select(schema => schema.SchemaId)];

        List<RelationEntity> relations = await context.Relations
            .Where(relation => schemaIds.Contains(relation.SchemaId))
            .ToListAsync(cancellationToken);
        uint[] relationIds = [.. relations.Select(relation => relation.RelationId)];
        List<TriggerEntity> triggers = await context.Triggers
            .Where(trigger => relationIds.Contains(trigger.RelationId))
            .ToListAsync(cancellationToken);
        uint[] referencedRelationIds = [.. triggers
            .Select(trigger => trigger.ReferencedRelationId)
            .Where(id => id != 0 && !relationIds.Contains(id))
            .Distinct()];
        List<RelationEntity> referencedRelations = await context.Relations
            .Where(relation => referencedRelationIds.Contains(relation.RelationId))
            .ToListAsync(cancellationToken);
        relations.AddRange(referencedRelations);
        uint[] triggerFunctionIds = [.. triggers.Select(trigger => trigger.FunctionId).Distinct()];
        List<DataTypeEntity> dataTypes = await context.DataTypes
            .Where(type => lookupSchemaIds.Contains(type.SchemaId))
            .ToListAsync(cancellationToken);
        uint[] typeIds = [.. dataTypes
            .Where(type => schemaIds.Contains(type.SchemaId))
            .Select(type => type.DataTypeId)];
        uint[] typeSupportRoutineIds =
        [
            .. dataTypes
                .Where(type => schemaIds.Contains(type.SchemaId)
                    && type.TypeKind == TypeKind.Base && type.TypeCategory != TypeCategory.Array)
                .SelectMany(type => new[]
                {
                    type.InputFunctionId,
                    type.OutputFunctionId,
                    type.ReceiveFunctionId,
                    type.SendFunctionId,
                    type.TypeModifierInputFunctionId,
                    type.TypeModifierOutputFunctionId,
                    type.AnalyzeFunctionId,
                    type.SubscriptFunctionId
                })
                .Where(routineId => routineId != 0)
        ];
        List<ColumnEntity> columns = await context.Columns
            .Where(column => relationIds.Contains(column.RelationId))
            .ToListAsync(cancellationToken);
        List<RangeTypeEntity> rangeTypes = await context.RangeTypes
            .Where(range => typeIds.Contains(range.DataTypeId))
            .ToListAsync(cancellationToken);
        uint[] collationIds =
        [
            .. dataTypes.Select(type => type.CollationId),
            .. columns.Select(column => column.CollationId),
            .. rangeTypes.Select(range => range.CollationId)
        ];
        List<RoutineEntity> routines = await context.Routines
            .Where(routine => schemaIds.Contains(routine.SchemaId)
                || typeSupportRoutineIds.Contains(routine.RoutineId)
                || triggerFunctionIds.Contains(routine.RoutineId))
            .ToListAsync(cancellationToken);
        uint[] referencedSchemaIds = [.. referencedRelations.Select(relation => relation.SchemaId)
            .Concat(routines
                .Where(routine => triggerFunctionIds.Contains(routine.RoutineId))
                .Select(routine => routine.SchemaId))
            .Where(id => !lookupSchemaIds.Contains(id))
            .Distinct()];
        if (referencedSchemaIds.Length != 0)
        {
            schemaRows.AddRange(await context.Schemas
                .Where(schema => referencedSchemaIds.Contains(schema.SchemaId))
                .ToListAsync(cancellationToken));
        }
        List<ConstraintEntity> constraints = await context.Constraints
            .Where(constraint => schemaIds.Contains(constraint.SchemaId))
            .ToListAsync(cancellationToken);
        List<CollationEntity> collations = await context.Collations
            .Where(collation => schemaIds.Contains(collation.SchemaId)
                || collationIds.Contains(collation.CollationId))
            .ToListAsync(cancellationToken);
        List<ExtensionEntity> extensions = await context.Extensions.ToListAsync(cancellationToken);

        HashSet<(uint ClassId, uint ObjectId)> scopedObjects =
        [
            .. relationIds.Select(id => (PgSystemTableIds.Relation, id)),
            .. triggers.Select(trigger => (PgSystemTableIds.Trigger, trigger.TriggerId)),
            .. typeIds.Select(id => (PgSystemTableIds.DataType, id)),
            .. routines
                .Where(routine => schemaIds.Contains(routine.SchemaId))
                .Select(routine => (PgSystemTableIds.Routine, routine.RoutineId)),
            .. collations
                .Where(collation => schemaIds.Contains(collation.SchemaId))
                .Select(collation => (PgSystemTableIds.Collation, collation.CollationId)),
            .. constraints.Select(constraint => (PgSystemTableIds.Constraint, constraint.ConstraintId)),
            .. extensions
                .Where(extension => schemaIds.Contains(extension.SchemaId))
                .Select(extension => (PgSystemTableIds.Extension, extension.ExtensionId)),
        ];
        uint[] scopedObjectIds = [.. scopedObjects.Select(scoped => scoped.ObjectId).Distinct()];

        // OIDs are filtered on the server and (class, OID) pairs on the client, because OIDs
        // are unique only within a system table.
        List<DependencyEntity> dependencies = [.. (await context.Dependencies
                .Where(dependency => scopedObjectIds.Contains(dependency.ObjectId)
                    || scopedObjectIds.Contains(dependency.ReferencedObjectId))
                .ToListAsync(cancellationToken))
            .Where(dependency => scopedObjects.Contains((dependency.ObjectClassId, dependency.ObjectId))
                || scopedObjects.Contains((dependency.ReferencedObjectClassId, dependency.ReferencedObjectId)))];

        List<ObjectCommentEntity> comments = [.. (await context.ObjectComments
                .Where(comment => scopedObjectIds.Contains(comment.ObjectId))
                .ToListAsync(cancellationToken))
            .Where(comment => scopedObjects.Contains((comment.ObjectClassId, comment.ObjectId)))];

        var rows = new PgDbRows
        {
            Schemas = schemaRows,
            Relations = relations,
            Columns = columns,
            DataTypes = dataTypes,
            Constraints = constraints,
            Indexes = await context.Indexes
                .Where(index => relationIds.Contains(index.RelationId))
                .ToListAsync(cancellationToken),
            Routines = routines,
            Triggers = triggers,
            RewriteRules = await context.RewriteRules
                .Where(rule => relationIds.Contains(rule.RelationId))
                .ToListAsync(cancellationToken),
            Dependencies = dependencies,
            ObjectComments = comments,
            Collations = collations,
            EnumLabels = await context.EnumLabels
                .Where(label => typeIds.Contains(label.DataTypeId))
                .ToListAsync(cancellationToken),
            Sequences = await context.Sequences
                .Where(sequence => relationIds.Contains(sequence.SequenceId))
                .ToListAsync(cancellationToken),
            ColumnExpressions = await context.ColumnExpressions
                .Where(expression => relationIds.Contains(expression.RelationId))
                .ToListAsync(cancellationToken),
            AccessMethods = await context.AccessMethods.ToListAsync(cancellationToken),
            RangeTypes = rangeTypes,
            RelationInheritances = await context.RelationInheritances
                .Where(inheritance => relationIds.Contains(inheritance.RelationId))
                .ToListAsync(cancellationToken),
            PartitionedTables = await context.PartitionedTables
                .Where(table => relationIds.Contains(table.RelationId))
                .ToListAsync(cancellationToken),
            Extensions = extensions,
            RoutineLanguages = await context.RoutineLanguages.ToListAsync(cancellationToken),
            Tablespaces = await context.Tablespaces.ToListAsync(cancellationToken),
            OperatorClasses = await context.OperatorClasses
                .Where(operatorClass => lookupSchemaIds.Contains(operatorClass.SchemaId))
                .ToListAsync(cancellationToken),
            Roles = await context.Roles.ToListAsync(cancellationToken),
            Policies = await context.Policies
                .Where(policy => relationIds.Contains(policy.RelationId))
                .ToListAsync(cancellationToken),
            // The deparse setup changes search_path for the rest of the transaction, so it runs last.
            Deparsed = await _deparsedTextRetriever.GetDeparsedTextAsync(context, schemaNames, cancellationToken),
        };
        return new PgDbSnapshot(rows);
    }

    private static async Task<IDbContextTransaction?> BeginSnapshotAsync(
        PgContext context, CancellationToken cancellationToken)
    {
        if (!context.Database.IsRelational())
        {
            return null;
        }

        IDbContextTransaction transaction = await context.Database.BeginTransactionAsync(
            IsolationLevel.RepeatableRead, cancellationToken);
        try
        {
            await context.Database.ExecuteSqlRawAsync(ReadOnlyTransaction, cancellationToken);
        }
        catch
        {
            await transaction.DisposeAsync();
            throw;
        }
        return transaction;
    }
}
