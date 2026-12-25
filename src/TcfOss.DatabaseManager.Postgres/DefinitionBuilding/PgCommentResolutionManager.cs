using TcfOss.DatabaseManager.Core;
using TcfOss.DatabaseManager.Core.Common;
using TcfOss.DatabaseManager.Core.Configuration.Attributes;
using TcfOss.DatabaseManager.Core.DatabaseObjects.Attributes;
using TcfOss.DatabaseManager.Core.DefinitionBuilding;
using TcfOss.DatabaseManager.Core.Errors;
using TcfOss.DatabaseManager.Core.IO;
using TcfOss.DatabaseManager.Core.Statements.Components;
using TcfOss.DatabaseManager.Core.Statements.LabelAttributes;
using TcfOss.DatabaseManager.Postgres.Configuration;
using TcfOss.DatabaseManager.Postgres.DatabaseObjects;
using TcfOss.DatabaseManager.Postgres.DatabaseObjects.Components;

using ObjectTypeKind = TcfOss.DatabaseManager.Core.DatabaseObjects.Attributes.PgCommentObjectType.ValueKind;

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
    private Dictionary<ObjectHandle, ObjectIdentifier>? _indexNames;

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
            if (column.Name.Values.Count is < 2 or > 4)
            {
                throw new SqlSyntaxException.SelectIdentifierNotFound(column.Name.ToSql(), source);
            }
            var relationName = new ObjectName([.. column.Name.Values[..^1]]);
            Handle columnHandle = Handle.Create(column.Name.Values[^1], _config.NameHandling);
            foreach (ObjectHandle candidate in _config.GetCandidateHandles(relationName, schema))
            {
                if (_definition.Tables.TryGetValue(candidate, out PgTable? table))
                {
                    return ResolveField(table.Name, table.Columns.Select(item => item.Name));
                }
                if (_definition.Views.TryGetValue(candidate, out PgView? view))
                {
                    return ResolveField(view.Name, view.OutputColumns);
                }
                if (_definition.MaterializedViews.TryGetValue(candidate, out PgMaterializedView? materializedView))
                {
                    return ResolveField(materializedView.Name, materializedView.OutputColumns);
                }
                if (_sourceManager.GetSourceRef(candidate) != null)
                {
                    break;
                }
                if (_definition.CustomTypes.GetValueOrDefault(candidate with { NameScope = PgNameScopes.Type }) is PgCustomType.Composite composite)
                {
                    return ResolveField(composite.Name, composite.Attributes.Select(attribute => attribute.Name));
                }
            }
            throw new SqlSyntaxException.SelectIdentifierNotFound(column.Name.ToSql(), source);

            PgCommentTarget.Column ResolveField(ObjectIdentifier relation, IEnumerable<Identifier> fields)
            {
                Identifier resolved = fields.FirstOrDefault(item => Handle.Create(item, _config.NameHandling) == columnHandle)
                    ?? throw new SqlSyntaxException.SelectIdentifierNotFound(column.Name.ToSql(), source);
                return new PgCommentTarget.Column(relation, resolved);
            }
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
                if (IsDeclaredRelation(candidate))
                {
                    break;
                }
            }
            throw new SqlSyntaxException.SelectIdentifierNotFound(trigger.ToSql(), source);
        }
    }

    private PgCommentTarget.DatabaseObject ResolveObject(PgStatementCommentTarget.DatabaseObject target, SchemaIdentifier schema, SourceRef source)
    {
        bool isType = target.ObjectType.Kind is ObjectTypeKind.Type or ObjectTypeKind.Domain;

        if (!isType && target.ObjectType.Kind is not (ObjectTypeKind.Table or ObjectTypeKind.View or ObjectTypeKind.MaterializedView or ObjectTypeKind.Index or ObjectTypeKind.Sequence))
        {
            throw new SqlSyntaxException.UnsupportedDialectClause(SqlDialect.Postgres, "definition construction for COMMENT ON " + target.ObjectType.ToString(), source);
        }

        foreach (ObjectHandle candidate in _config.GetCandidateHandles(target.Name, schema))
        {
            ObjectHandle typeCandidate = candidate with { NameScope = PgNameScopes.Type };
            if (target.ObjectType == PgCommentObjectType.Sequence && _definition.Sequences.TryGetValue(candidate, out PgSequence? sequence))
            {
                return new PgCommentTarget.DatabaseObject(PgCommentObjectType.Sequence, sequence.Name);
            }
            if (target.ObjectType == PgCommentObjectType.Table && _definition.Tables.TryGetValue(candidate, out PgTable? table))
            {
                return new PgCommentTarget.DatabaseObject(PgCommentObjectType.Table, table.Name);
            }
            if (target.ObjectType == PgCommentObjectType.View && _definition.Views.TryGetValue(candidate, out PgView? view))
            {
                return new PgCommentTarget.DatabaseObject(PgCommentObjectType.View, view.Name);
            }
            if (target.ObjectType == PgCommentObjectType.MaterializedView
                && _definition.MaterializedViews.TryGetValue(candidate, out PgMaterializedView? materializedView))
            {
                return new PgCommentTarget.DatabaseObject(PgCommentObjectType.MaterializedView, materializedView.Name);
            }
            if (target.ObjectType == PgCommentObjectType.Type
                && _definition.CustomTypes.TryGetValue(typeCandidate, out PgCustomType? customType))
            {
                return new PgCommentTarget.DatabaseObject(PgCommentObjectType.Type, customType.Name);
            }
            if (target.ObjectType == PgCommentObjectType.Domain
                && _definition.CustomTypes.GetValueOrDefault(typeCandidate) is PgCustomType.Domain domain)
            {
                return new PgCommentTarget.DatabaseObject(PgCommentObjectType.Type, domain.Name);
            }
            if (target.ObjectType == PgCommentObjectType.Type && _definition.Tables.TryGetValue(candidate, out PgTable? rowTable))
            {
                return new PgCommentTarget.DatabaseObject(PgCommentObjectType.Type, rowTable.Name);
            }
            if (target.ObjectType == PgCommentObjectType.Type
                && _definition.TypeIdentities.TryGetValue(typeCandidate, out PgTypeIdentity? identity))
            {
                return new PgCommentTarget.DatabaseObject(PgCommentObjectType.Type, identity.Name);
            }
            if (target.ObjectType == PgCommentObjectType.Index
                && (_indexNames ??= BuildIndexLookup()).TryGetValue(candidate, out ObjectIdentifier? indexName))
            {
                return new PgCommentTarget.DatabaseObject(PgCommentObjectType.Index, indexName);
            }
            if (isType
                ? _sourceManager.GetSourceRef(typeCandidate) != null || _definition.TypeIdentities.ContainsKey(typeCandidate)
                : IsDeclaredRelation(candidate))
            {
                break;
            }
        }
        throw new SqlSyntaxException.SelectIdentifierNotFound(target.ToSql(), source);
    }

    private Dictionary<ObjectHandle, ObjectIdentifier> BuildIndexLookup()
    {
        var result = new Dictionary<ObjectHandle, ObjectIdentifier>();
        IEnumerable<(SchemaIdentifier Schema, DatabaseComponentDict<PgIndex> Indexes)> relations =
            _definition.Tables.Values.Select(table => (table.Name.Schema, table.Indexes))
                .Concat(_definition.MaterializedViews.Values.Select(view => (view.Name.Schema, view.Indexes)));
        foreach ((SchemaIdentifier schema, DatabaseComponentDict<PgIndex> indexes) in relations)
        {
            foreach (PgIndex index in indexes.Values)
            {
                var name = new ObjectIdentifier(index.Name.Name, schema, index.Name.QuoteStyle);
                result.Add(ObjectHandle.Create(name, _config.NameHandling), name);
            }
        }
        return result;
    }

    private PgCommentTarget.Routine ResolveRoutine(PgStatementCommentTarget.Routine target, SchemaIdentifier schema, SourceRef source)
    {
        DroppableObject kind = target.ObjectType.Kind switch
        {
            PgCommentObjectType.ValueKind.Function => DroppableObject.Function,
            PgCommentObjectType.ValueKind.Procedure => DroppableObject.Procedure,
            _ => throw new SqlSyntaxException.UnsupportedDialectClause(SqlDialect.Postgres, $"COMMENT ON routine kind {target.ObjectType}", source)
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

    private bool IsDeclaredRelation(ObjectHandle handle)
    {
        return _sourceManager.GetSourceRef(handle) != null
            || _definition.CustomTypes.GetValueOrDefault(handle with { NameScope = PgNameScopes.Type }) is PgCustomType.Composite;
    }
}
