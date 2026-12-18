using System.Text;
using TcfOss.DatabaseManager.Core;
using TcfOss.DatabaseManager.Core.Common;
using TcfOss.DatabaseManager.Core.DatabaseObjects;
using TcfOss.DatabaseManager.Core.DatabaseObjects.Attributes;
using TcfOss.DatabaseManager.Core.Expressions;
using TcfOss.DatabaseManager.Core.Statements;
using TcfOss.DatabaseManager.Core.Statements.Attributes;
using TcfOss.DatabaseManager.Core.Statements.LabelAttributes;
using TcfOss.DatabaseManager.Postgres.Configuration;
using TcfOss.DatabaseManager.Postgres.DatabaseComms.EntityFramework.Entities;
using TcfOss.DatabaseManager.Postgres.DatabaseComms.EntityFramework.PseudoEntities;
using TcfOss.DatabaseManager.Postgres.DatabaseObjects;
using TcfOss.DatabaseManager.Postgres.DatabaseObjects.Components;
using TcfOss.DatabaseManager.Postgres.DefinitionBuilding;

namespace TcfOss.DatabaseManager.Postgres.DatabaseComms.ObjectMapping;

/// <summary>Maps trigger definitions to canonical triggers grouped by their owning relation.</summary>
public sealed class PgTriggerMapper(
    PgConfig config,
    PgDbSnapshot snapshot,
    PgObjectScope scope,
    DatabaseObjectDict<PgTable> tables,
    DatabaseObjectDict<PgView> views)
{
    private const short RowFlag = 1;
    private const short BeforeFlag = 2;
    private const short InsertFlag = 4;
    private const short DeleteFlag = 8;
    private const short UpdateFlag = 16;
    private const short TruncateFlag = 32;
    private const short InsteadOfFlag = 64;

    private readonly PgConfig _config = config;
    private readonly PgDbSnapshot _snapshot = snapshot;
    private readonly PgObjectScope _scope = scope;
    private readonly DatabaseObjectDict<PgTable> _tables = tables;
    private readonly DatabaseObjectDict<PgView> _views = views;
    private readonly ConstructionHelper _helper = new(config, snapshot.SchemasById);
    private readonly PgComponentNormalizer _normalizer = new(config);

    public PgTriggerMappingResult Map()
    {
        var triggers = new DatabaseObjectDict<DatabaseComponentDict<PgTrigger>>(_config.NameHandling);
        IEnumerable<TriggerEntity> triggerRows = _snapshot.TriggersByRelationId.Values
            .SelectMany(rows => rows)
            .Where(trigger => trigger.ParentTriggerId == 0)
            .Where(IsManaged);

        foreach (TriggerEntity trigger in triggerRows
            .OrderBy(item => _snapshot.SchemasById[_snapshot.RelationsById[item.RelationId].SchemaId].Name, StringComparer.Ordinal)
            .ThenBy(item => item.Name, StringComparer.Ordinal)
            .ThenBy(item => item.TriggerId))
        {
            RelationEntity relation = ConstructionHelper.GetRequired(
                _snapshot.RelationsById, trigger.RelationId, "trigger relation");
            PgTrigger mapped = MapTrigger(trigger, relation);
            ObjectHandle relationHandle = ObjectHandle.Create(mapped.OnTable, _config.NameHandling);
            if (!triggers.TryGetValue(relationHandle, out DatabaseComponentDict<PgTrigger>? relationTriggers))
            {
                relationTriggers = [with(_config.NameHandling)];
                triggers.Add(relationHandle, relationTriggers);
            }
            relationTriggers.Add(Handle.Create(_helper.CreateIdentifier(mapped.Name.Name), _config.NameHandling), mapped);
        }

        return new PgTriggerMappingResult(triggers);
    }

    private PgTrigger MapTrigger(TriggerEntity trigger, RelationEntity relation)
    {
        ObjectIdentifier triggerName = _helper.CreateObjectIdentifier(trigger.Name, relation.SchemaId);
        ObjectIdentifier relationName = _helper.CreateObjectIdentifier(relation.Name, relation.SchemaId);
        ObjectHandle relationHandle = ObjectHandle.Create(relationName, _config.NameHandling);
        IHaveObjectIdentifierName target = _tables.TryGetValue(relationHandle, out PgTable? table)
            ? table
            : _views.TryGetValue(relationHandle, out PgView? view)
                ? view
                : throw new InvalidOperationException(
                    $"Trigger {trigger.Name} refers to an unmapped relation {relationName}.");

        if (!_snapshot.RoutinesById.TryGetValue(trigger.FunctionId, out RoutineEntity? routine))
        {
            throw new InvalidOperationException(
                $"Trigger {trigger.Name} refers to missing function OID {trigger.FunctionId}.");
        }
        ObjectIdentifier functionName = _helper.CreateObjectIdentifier(routine.Name, routine.SchemaId);

        TriggerTime time = GetTriggerTime(trigger, triggerName);
        TriggerForEachType forEach = (trigger.TriggerTypeFlags & RowFlag) != 0
            ? TriggerForEachType.Row
            : TriggerForEachType.Statement;
        SqlValueList<TriggerEvent> events = MapEvents(trigger, triggerName);
        PgTriggerConstraintOptions? constraintOptions = trigger.ConstraintId == 0
            ? null
            : new PgTriggerConstraintOptions(
                trigger.ReferencedRelationId == 0
                    ? null
                    : CreateRelationIdentifier(trigger.ReferencedRelationId, triggerName),
                trigger.IsDeferrable,
                trigger.IsInitiallyDeferred);
        Identifier? oldTransitionTable = trigger.OldTransitionTableName is { } oldName
            ? _helper.CreateIdentifier(oldName)
            : null;
        Identifier? newTransitionTable = trigger.NewTransitionTableName is { } newName
            ? _helper.CreateIdentifier(newName)
            : null;
        SqlValueList<string> arguments = DecodeArguments(trigger, triggerName);
        (Expression? when, Expression? normalizedWhen) = MapWhen(
            trigger, triggerName, target as PgTable, events, forEach, time);

        return new PgTrigger(triggerName, target.Name, time, events, functionName, arguments)
        {
            ForEachType = forEach,
            ConstraintOptions = constraintOptions,
            OldTransitionTable = oldTransitionTable,
            NewTransitionTable = newTransitionTable,
            When = when,
            NormalizedWhen = normalizedWhen
        };
    }

    private static TriggerTime GetTriggerTime(TriggerEntity trigger, ObjectIdentifier triggerName)
    {
        bool before = (trigger.TriggerTypeFlags & BeforeFlag) != 0;
        bool insteadOf = (trigger.TriggerTypeFlags & InsteadOfFlag) != 0;
        if (before && insteadOf)
        {
            throw new InvalidOperationException($"Trigger {triggerName} has conflicting timing flags.");
        }
        return insteadOf
            ? TriggerTime.InsteadOf
            : before ? TriggerTime.Before : TriggerTime.After;
    }

    private SqlValueList<TriggerEvent> MapEvents(TriggerEntity trigger, ObjectIdentifier triggerName)
    {
        SqlValueList<TriggerEvent> events = [];
        if ((trigger.TriggerTypeFlags & InsertFlag) != 0)
        {
            events.Add(new TriggerEvent.Insert());
        }
        if ((trigger.TriggerTypeFlags & UpdateFlag) != 0)
        {
            SqlValueList<Identifier>? columns = trigger.UpdateColumnNumbers.Length == 0
                ? null
                : [.. trigger.UpdateColumnNumbers.Select(columnNumber =>
                    GetColumnIdentifier(trigger.RelationId, columnNumber, triggerName))
                    .OrderBy(column => column.Name, StringComparer.Ordinal)];
            events.Add(new TriggerEvent.Update(columns));
        }
        if ((trigger.TriggerTypeFlags & DeleteFlag) != 0)
        {
            events.Add(new TriggerEvent.Delete());
        }
        if ((trigger.TriggerTypeFlags & TruncateFlag) != 0)
        {
            events.Add(new TriggerEvent.Truncate());
        }
        if (events.Count == 0)
        {
            throw new InvalidOperationException($"Trigger {triggerName} has no event flags.");
        }
        return events;
    }

    private Identifier GetColumnIdentifier(uint relationId, short columnNumber, ObjectIdentifier triggerName)
    {
        if (!_snapshot.ColumnsByRelationId.TryGetValue(relationId, out IReadOnlyList<ColumnEntity>? columns))
        {
            throw new InvalidOperationException($"Trigger {triggerName} has no column rows for relation OID {relationId}.");
        }
        ColumnEntity? column = columns.SingleOrDefault(item => item.ColumnNumber == columnNumber)
            ?? throw new InvalidOperationException($"Trigger {triggerName} refers to missing column number {columnNumber} on relation OID {relationId}.");
        return _normalizer.NormalizeSingleIdentifier(_helper.CreateIdentifier(column.Name));
    }

    private ObjectIdentifier CreateRelationIdentifier(uint relationId, ObjectIdentifier triggerName)
    {
        if (!_snapshot.RelationsById.TryGetValue(relationId, out RelationEntity? relation))
        {
            throw new InvalidOperationException(
                $"Trigger {triggerName} refers to missing relation OID {relationId}.");
        }
        return _helper.CreateObjectIdentifier(relation.Name, relation.SchemaId);
    }

    private static SqlValueList<string> DecodeArguments(TriggerEntity trigger, ObjectIdentifier triggerName)
    {
        if (trigger.ArgumentCount < 0)
        {
            throw new InvalidOperationException($"Trigger {triggerName} has a negative argument count.");
        }
        SqlValueList<string> arguments = [];
        int position = 0;
        for (int i = 0; i < trigger.ArgumentCount; i++)
        {
            int terminator = Array.IndexOf(trigger.ArgumentBytes, (byte)0, position);
            if (terminator < 0)
            {
                throw new InvalidOperationException(
                    $"Trigger {triggerName} has malformed argument bytes.");
            }
            arguments.Add(Encoding.UTF8.GetString(trigger.ArgumentBytes, position, terminator - position));
            position = terminator + 1;
        }
        if (position != trigger.ArgumentBytes.Length)
        {
            throw new InvalidOperationException(
                $"Trigger {triggerName} has an argument count inconsistent with its argument bytes.");
        }
        return arguments;
    }

    private (Expression? When, Expression? NormalizedWhen) MapWhen(
        TriggerEntity trigger,
        ObjectIdentifier triggerName,
        PgTable? table,
        SqlValueList<TriggerEvent> events,
        TriggerForEachType forEach,
        TriggerTime time)
    {
        if (!trigger.HasWhenClause)
        {
            return (null, null);
        }
        if (!_snapshot.DeparsedObjectsByObject.TryGetValue(
                (PgSystemTableIds.Trigger, trigger.TriggerId), out DeparsedObjectEntity? deparsed))
        {
            throw new InvalidOperationException($"Trigger {triggerName} has no deparsed definition.");
        }
        if (_helper.ParseStatement(deparsed.Definition) is not CreateTrigger statement
            || statement.PgOptions?.When is not { } predicate)
        {
            throw new InvalidOperationException(
                $"Deparsed definition for trigger {triggerName} has no WHEN expression.");
        }

        var whenNormalizer = new PgTriggerWhenNormalizer(
            _config, _normalizer, table, triggerName, events, forEach, time, new SourceRef(0, 0, 0));
        return (whenNormalizer.NormalizeExpressionNoFlatten(predicate), whenNormalizer.NormalizeExpression(predicate));
    }

    private bool IsManaged(TriggerEntity trigger)
    {
        if (!_snapshot.RelationsById.TryGetValue(trigger.RelationId, out RelationEntity? relation))
        {
            throw new InvalidOperationException($"Trigger {trigger.Name} refers to missing relation OID {trigger.RelationId}.");
        }
        return _scope.IsManaged(PgSystemTableIds.Relation, relation.RelationId, relation.SchemaId, relation.Name)
            && _scope.IsManaged(PgSystemTableIds.Trigger, trigger.TriggerId, relation.SchemaId, trigger.Name);
    }
}
