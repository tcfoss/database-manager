using TcfOss.DatabaseManager.Core.Common;
using TcfOss.DatabaseManager.Core.DatabaseObjects.Attributes;
using TcfOss.DatabaseManager.Postgres.Configuration;
using TcfOss.DatabaseManager.Postgres.DatabaseComms.EntityFramework.Entities;
using TcfOss.DatabaseManager.Postgres.DatabaseObjects.Components;
using TcfOss.DataStructures.ValueCollections;

namespace TcfOss.DatabaseManager.Postgres.DatabaseComms.ObjectMapping;

/// <summary>Maps PostgreSQL catalog comments to canonical comment targets.</summary>
public sealed class PgCommentMapper(PgConfig config, PgDbSnapshot snapshot, PgObjectScope scope)
{
    private readonly PgConfig _config = config;
    private readonly PgDbSnapshot _snapshot = snapshot;
    private readonly PgObjectScope _scope = scope;
    private readonly ConstructionHelper _helper = new(config, snapshot.SchemasById);
    private readonly PgSnapshotTypeResolver _typeResolver = new(config, snapshot);

    public ValueDict<PgCommentTarget, string> Map()
    {
        ValueDict<PgCommentTarget, string> comments = [];
        IEnumerable<ObjectCommentEntity> rows = _snapshot.ObjectCommentsByObject.Values
            .SelectMany(group => group)
            .OrderBy(comment => comment.ObjectClassId)
            .ThenBy(comment => comment.ObjectId)
            .ThenBy(comment => comment.ObjectSubId);

        foreach (ObjectCommentEntity row in rows)
        {
            PgCommentTarget? target = row.ObjectClassId switch
            {
                PgSystemTableIds.Relation => MapRelationComment(row),
                PgSystemTableIds.DataType when row.ObjectSubId == 0 => MapTypeComment(row.ObjectId),
                PgSystemTableIds.Routine when row.ObjectSubId == 0 => MapRoutineComment(row.ObjectId),
                PgSystemTableIds.Trigger when row.ObjectSubId == 0 => MapTriggerComment(row.ObjectId),
                _ => null
            };
            if (target != null)
            {
                comments.Add(target, row.Comment);
            }
        }

        return comments;
    }

    private PgCommentTarget? MapRelationComment(ObjectCommentEntity comment)
    {
        RelationEntity relation = ConstructionHelper.GetRequired(
            _snapshot.RelationsById, comment.ObjectId, "comment relation");
        if (comment.ObjectSubId < 0)
        {
            throw new InvalidOperationException(
                $"Comment on relation {relation.Name} has invalid attribute number {comment.ObjectSubId}.");
        }
        if (comment.ObjectSubId == 0)
        {
            if (!IsManagedRelation(relation))
            {
                return null;
            }

            ObjectIdentifier name = _helper.CreateObjectIdentifier(relation.Name, relation.SchemaId);
            return relation.RelationKind switch
            {
                RelationKind.Table or RelationKind.PartitionedTable =>
                    new PgCommentTarget.DatabaseObject(PgCommentObjectType.Table, name),
                RelationKind.View =>
                    new PgCommentTarget.DatabaseObject(PgCommentObjectType.View, name),
                RelationKind.Sequence =>
                    new PgCommentTarget.DatabaseObject(PgCommentObjectType.Sequence, name),
                RelationKind.Index or RelationKind.PartitionedIndex =>
                    new PgCommentTarget.DatabaseObject(PgCommentObjectType.Index, name),
                _ => null
            };
        }

        if (!IsCommentableRelation(relation))
        {
            return null;
        }
        if (!_snapshot.ColumnsByRelationId.TryGetValue(relation.RelationId, out IReadOnlyList<ColumnEntity>? columns))
        {
            throw new InvalidOperationException($"Commented relation {relation.Name} has no column rows.");
        }

        ColumnEntity column = columns.SingleOrDefault(item => item.ColumnNumber == comment.ObjectSubId)
            ?? throw new InvalidOperationException(
                $"Comment on relation {relation.Name} refers to missing attribute number {comment.ObjectSubId}.");
        return new PgCommentTarget.Column(
            _helper.CreateObjectIdentifier(relation.Name, relation.SchemaId),
            _helper.CreateIdentifier(column.Name));
    }

    private PgCommentTarget.DatabaseObject? MapTypeComment(uint typeId)
    {
        DataTypeEntity type = ConstructionHelper.GetRequired(_snapshot.DataTypesById, typeId, "commented type");
        if (_scope.IsManaged(PgSystemTableIds.DataType, type.DataTypeId, type.SchemaId, type.Name))
        {
            return new PgCommentTarget.DatabaseObject(
                PgCommentObjectType.Type,
                _helper.CreateObjectIdentifier(type.Name, type.SchemaId));
        }

        if (type.CompositeRelationId != 0
            && _snapshot.RelationsById.TryGetValue(type.CompositeRelationId, out RelationEntity? relation)
            && relation.RelationKind is RelationKind.Table or RelationKind.PartitionedTable
            && IsManagedRelation(relation))
        {
            return new PgCommentTarget.DatabaseObject(
                PgCommentObjectType.Type,
                _helper.CreateObjectIdentifier(type.Name, type.SchemaId));
        }

        return null;
    }

    private PgCommentTarget.Routine? MapRoutineComment(uint routineId)
    {
        RoutineEntity routine = ConstructionHelper.GetRequired(_snapshot.RoutinesById, routineId, "commented routine");
        if (!_scope.IsManaged(PgSystemTableIds.Routine, routine.RoutineId, routine.SchemaId, routine.Name))
        {
            return null;
        }

        PgCommentObjectType? objectType = routine.RoutineKind switch
        {
            RoutineKind.Function => PgCommentObjectType.Function,
            RoutineKind.Procedure => PgCommentObjectType.Procedure,
            _ => null
        };
        if (objectType == null)
        {
            return null;
        }

        return new PgCommentTarget.Routine(
            objectType,
            _helper.CreateObjectIdentifier(routine.Name, routine.SchemaId),
            [.. routine.InputParameterTypeIds.Select(typeId => _typeResolver.Resolve(typeId))]);
    }

    private PgCommentTarget.Trigger? MapTriggerComment(uint triggerId)
    {
        TriggerEntity trigger = ConstructionHelper.GetRequired(_snapshot.TriggersById, triggerId, "commented trigger");
        RelationEntity relation = ConstructionHelper.GetRequired(
            _snapshot.RelationsById, trigger.RelationId, "trigger relation");
        if (trigger.ParentTriggerId != 0
            || !IsManagedRelation(relation)
            || !_scope.IsManaged(PgSystemTableIds.Trigger, trigger.TriggerId, relation.SchemaId, trigger.Name))
        {
            return null;
        }

        return new PgCommentTarget.Trigger(
            _helper.CreateObjectIdentifier(relation.Name, relation.SchemaId),
            _helper.CreateIdentifier(trigger.Name));
    }

    private bool IsManagedRelation(RelationEntity relation)
    {
        return _scope.IsManaged(
            PgSystemTableIds.Relation, relation.RelationId, relation.SchemaId, relation.Name);
    }

    private bool IsCommentableRelation(RelationEntity relation)
    {
        if (relation.RelationKind == RelationKind.CompositeType)
        {
            return _snapshot.DataTypesById.TryGetValue(relation.RowTypeId, out DataTypeEntity? type)
                && _scope.IsManaged(PgSystemTableIds.DataType, type.DataTypeId, type.SchemaId, type.Name);
        }

        return relation.RelationKind is RelationKind.Table or RelationKind.PartitionedTable
                or RelationKind.View or RelationKind.MaterializedView
            && IsManagedRelation(relation);
    }
}
