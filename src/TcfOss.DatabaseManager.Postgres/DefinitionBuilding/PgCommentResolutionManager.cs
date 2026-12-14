using TcfOss.DatabaseManager.Core;
using TcfOss.DatabaseManager.Core.Common;
using TcfOss.DatabaseManager.Core.DatabaseObjects.Attributes;
using TcfOss.DatabaseManager.Core.DefinitionBuilding;
using TcfOss.DatabaseManager.Core.Errors;
using TcfOss.DatabaseManager.Core.IO;
using TcfOss.DatabaseManager.Core.Statements.Components;
using TcfOss.DatabaseManager.Core.Statements.LabelAttributes;
using TcfOss.DatabaseManager.Postgres.Configuration;
using TcfOss.DatabaseManager.Postgres.DatabaseObjects;
using TcfOss.DatabaseManager.Postgres.DatabaseObjects.Components;

namespace TcfOss.DatabaseManager.Postgres.DefinitionBuilding;

public class PgCommentResolutionManager(
    PgConfig config,
    PgDefinition definition,
    PgRoutineReferenceResolver routineReferenceResolver,
    SourceManager sourceManager)
{
    private readonly PgConfig _config = config;
    private readonly PgDefinition _definition = definition;
    private readonly PgRoutineReferenceResolver _routineReferenceResolver = routineReferenceResolver;
    private readonly SourceManager _sourceManager = sourceManager;

    public PgCommentTarget Resolve(PgStatementCommentTarget target, SchemaIdentifier schema, SourceRef source)
    {
        return target switch
        {
            PgStatementCommentTarget.DatabaseObject databaseObject => ResolveObject(databaseObject, schema, source),
            PgStatementCommentTarget.Column column => ResolveColumn(column),
            PgStatementCommentTarget.Routine routine => ResolveRoutine(routine, schema, source),
            PgStatementCommentTarget.Trigger trigger => ResolveTrigger(trigger)
        };

        PgCommentTarget.Column ResolveColumn(PgStatementCommentTarget.Column column)
        {
            if (column.Name.Values.Count < 2)
            {
                throw new SqlSyntaxException.SelectIdentifierNotFound(column.Name.ToSql(), source);
            }
            var tableName = new ObjectName([.. column.Name.Values[..^1]]);
            PgTable table = ResolveTable(tableName, schema, source);
            Identifier columnName = column.Name.Values[^1];
            Handle columnHandle = Handle.Create(columnName, _config.NameHandling);
            PgColumn resolved = table.Columns.FirstOrDefault(item => Handle.Create(item.Name, _config.NameHandling) == columnHandle)
                ?? throw new SqlSyntaxException.SelectIdentifierNotFound(column.Name.ToSql(), source);
            return new PgCommentTarget.Column(table.Name, resolved.Name);
        }

        PgCommentTarget.Trigger ResolveTrigger(PgStatementCommentTarget.Trigger trigger)
        {
            Handle triggerName = Handle.Create(trigger.Name, _config.NameHandling);
            foreach (ObjectHandle candidate in _config.GetCandidateHandles(trigger.OnTable, schema))
            {
                if (_definition.Triggers.TryGetValue(candidate, out DatabaseComponentDict<PgTrigger>? triggers)
                    && triggers.TryGetValue(triggerName, out PgTrigger? resolvedTrigger))
                {
                    return new PgCommentTarget.Trigger(resolvedTrigger.OnTable, resolvedTrigger.Name.ToSimpleIdentifier());
                }
                if (_sourceManager.GetSourceRef(candidate) != null)
                {
                    break;
                }
            }
            throw new SqlSyntaxException.SelectIdentifierNotFound(trigger.ToSql(), source);
        }
    }

    private PgCommentTarget.DatabaseObject ResolveObject(PgStatementCommentTarget.DatabaseObject target, SchemaIdentifier schema, SourceRef source)
    {
        if (target.ObjectType == PgCommentObjectType.View)
        {
            throw new SqlSyntaxException.UnsupportedDialectClause("PostgreSQL", "definition construction for COMMENT ON " + target.ObjectType.ToString(), source);
        }
        foreach (ObjectHandle candidate in _config.GetCandidateHandles(target.Name, schema))
        {
            if (target.ObjectType == PgCommentObjectType.Sequence && _definition.Sequences.TryGetValue(candidate, out PgSequence? sequence))
            {
                return new PgCommentTarget.DatabaseObject(PgCommentObjectType.Sequence, sequence.Name);
            }
            if (target.ObjectType == PgCommentObjectType.Table && _definition.Tables.TryGetValue(candidate, out PgTable? table))
            {
                return new PgCommentTarget.DatabaseObject(PgCommentObjectType.Table, table.Name);
            }
            if ((target.ObjectType == PgCommentObjectType.Type || target.ObjectType == PgCommentObjectType.Domain)
                && _definition.CustomTypes.TryGetValue(candidate with { NameScope = PgNameScopes.Type }, out PgCustomType? customType)
                && (target.ObjectType != PgCommentObjectType.Domain || customType is PgCustomType.Domain))
            {
                return new PgCommentTarget.DatabaseObject(PgCommentObjectType.Type, customType.Name);
            }
            if (target.ObjectType == PgCommentObjectType.Type && _definition.Tables.TryGetValue(candidate, out PgTable? rowTable))
            {
                return new PgCommentTarget.DatabaseObject(PgCommentObjectType.Type, rowTable.Name);
            }
            if (target.ObjectType == PgCommentObjectType.Type
                && _definition.TypeIdentities.TryGetValue(candidate with { NameScope = PgNameScopes.Type }, out PgTypeIdentity? identity))
            {
                return new PgCommentTarget.DatabaseObject(PgCommentObjectType.Type, identity.Name);
            }
            if (target.ObjectType == PgCommentObjectType.Index)
            {
                foreach (PgTable indexedTable in _definition.Tables.Values)
                {
                    foreach (PgIndex index in indexedTable.Indexes.Values)
                    {
                        var indexName = new ObjectIdentifier(index.Name.Name, indexedTable.Name.Schema, index.Name.QuoteStyle);
                        if (ObjectHandle.Create(indexName, _config.NameHandling) == candidate)
                        {
                            return new PgCommentTarget.DatabaseObject(PgCommentObjectType.Index, indexName);
                        }
                    }
                }
            }
        }
        throw new SqlSyntaxException.SelectIdentifierNotFound(target.ToSql(), source);
    }

    private PgCommentTarget.Routine ResolveRoutine(PgStatementCommentTarget.Routine target, SchemaIdentifier schema, SourceRef source)
    {
        DroppableObject kind = target.ObjectType.Kind switch
        {
            PgCommentObjectType.ValueKind.Function => DroppableObject.Function,
            PgCommentObjectType.ValueKind.Procedure => DroppableObject.Procedure,
            _ => throw new InvalidOperationException($"Expected function or procedure. Got {target.ObjectType.Kind}")
        };
        ObjectHandle key = _routineReferenceResolver.Resolve(new PgRoutineReference(target.Name, target.Parameters), kind, schema, source);
        if (kind == DroppableObject.Function)
        {
            PgStoredFunction function = _definition.Functions[key];
            return new PgCommentTarget.Routine(target.ObjectType, function.Name,
                PgRoutineIdentityBuilder.GetInputTypes(function.Parameters));
        }
        PgStoredProcedure procedure = _definition.Procedures[key];
        return new PgCommentTarget.Routine(target.ObjectType, procedure.Name,
            PgRoutineIdentityBuilder.GetInputTypes(procedure.Parameters));
    }

    private PgTable ResolveTable(ObjectName name, SchemaIdentifier schema, SourceRef source)
    {
        foreach (ObjectHandle candidate in _config.GetCandidateHandles(name, schema))
        {
            if (_definition.Tables.TryGetValue(candidate, out PgTable? table))
            {
                return table;
            }
        }
        throw new SqlSyntaxException.SelectIdentifierNotFound(name.ToSql(), source);
    }
}
