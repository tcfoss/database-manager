using System.Globalization;
using TcfOss.DatabaseManager.Core;
using TcfOss.DatabaseManager.Core.Common;
using TcfOss.DatabaseManager.Core.Configuration.Attributes;
using TcfOss.DatabaseManager.Core.DatabaseObjects;
using TcfOss.DatabaseManager.Core.DatabaseObjects.Attributes;
using TcfOss.DatabaseManager.Core.DatabaseObjects.Components;
using TcfOss.DatabaseManager.Core.DefinitionBuilding;
using TcfOss.DatabaseManager.Core.Errors;
using TcfOss.DatabaseManager.Core.Expressions;
using TcfOss.DatabaseManager.Core.StatementAnalysis;
using TcfOss.DatabaseManager.Core.Statements;
using TcfOss.DatabaseManager.Core.Statements.Attributes;
using TcfOss.DatabaseManager.Core.Statements.Components;
using TcfOss.DatabaseManager.Core.Statements.LabelAttributes;
using TcfOss.DatabaseManager.Postgres.Configuration;
using TcfOss.DatabaseManager.Postgres.DatabaseObjects;
using TcfOss.DatabaseManager.Postgres.DatabaseObjects.Components;
using TcfOss.DataStructures.ValueCollections;

namespace TcfOss.DatabaseManager.Postgres.DefinitionBuilding;

public class PgTriggerResolutionManager(
    PgConfig config,
    ComponentNormalizer normalizer,
    DatabaseObjectDict<PgTable> tables,
    DatabaseObjectDict<PgStoredFunction> functions,
    DatabaseObjectDict<PgView> views,
    SourceManager sourceManager)
{
    private readonly PgConfig _config = config;
    private readonly ComponentNormalizer _normalizer = normalizer;
    private readonly DatabaseObjectDict<PgTable> _tables = tables;
    private readonly DatabaseObjectDict<PgStoredFunction> _functions = functions;
    private readonly DatabaseObjectDict<PgView> _views = views;
    private readonly SourceManager _sourceManager = sourceManager;

    public PgTrigger Resolve(CreateTrigger statement, SchemaIdentifier activeSchema, SourceRef source)
    {
        IHaveObjectIdentifierName target = ResolveRelation(statement.TableName, activeSchema, source);
        Identifier triggerIdentifier = statement.Name.Values.Count == 1
            ? statement.Name.Values[0]
            : throw new SqlSyntaxException.InvalidTrigger(target.Name, "trigger name must be unqualified", source);
        ObjectIdentifier name = _normalizer.NormalizeObjectIdentifier(new ObjectIdentifier(triggerIdentifier.Name,
            target.Name.Schema, triggerIdentifier.QuoteStyle));

        SqlSyntaxException.InvalidTrigger Invalid(string clause)
        {
            return new SqlSyntaxException.InvalidTrigger(name, clause, source);
        }

        if (statement.IfNotExists || statement.Definer != null
            || statement.Order != null || statement.TableNameBeforeTimeAndEvent || statement.TriggerBodyStartsWithAs)
        {
            throw Invalid("non-PostgreSQL trigger syntax");
        }

        if (statement.Body is not PgTriggerExecute execute)
        {
            throw new SqlSyntaxException.InvalidTrigger(name, "body other than EXECUTE FUNCTION or PROCEDURE", source);
        }

        PgStoredFunction function = ResolveFunction(execute.FunctionName, activeSchema, name, source);
        if (function.Parameters.Count != 0 || function.ReturnType is not FunctionReturn.PseudoType returnType || returnType.Type != PgPseudoType.Trigger)
        {
            throw Invalid("a function with parameters or a return type other than trigger");
        }

        TriggerForEachType quantifier = statement.ExecutionQuantifier switch
        {
            TriggerExecutionQuantifier.ForEach each => each.Type,
            null => TriggerForEachType.Statement,
        };

        bool insteadOf = statement.TriggerTime == TriggerTime.InsteadOf;
        if (target is PgView)
        {
            if (insteadOf ? quantifier != TriggerForEachType.Row : quantifier != TriggerForEachType.Statement)
            {
                throw Invalid("view triggers require INSTEAD OF ROW or BEFORE/AFTER STATEMENT");
            }
            if (insteadOf && statement.PgOptions?.When != null)
            {
                throw Invalid("WHEN on an INSTEAD OF trigger");
            }
        }
        if (statement.TriggerTime != TriggerTime.Before
            && statement.TriggerTime != TriggerTime.After
            && !(target is PgView && insteadOf))
        {
            throw Invalid("timing not supported by the target relation");
        }
        if (statement.CreateOrLabel != null && statement.CreateOrLabel != CreateOrLabel.OrReplace)
        {
            throw Invalid("OR ALTER");
        }

        var eventTypes = new HashSet<Type>();
        SqlValueList<TriggerEvent> events = [];
        foreach (TriggerEvent triggerEvent in statement.Events)
        {
            if (!eventTypes.Add(triggerEvent.GetType()))
            {
                throw new SqlSyntaxException.SpecifiedMoreThanOnce("trigger event", "trigger", name, source);
            }
            events.Add(triggerEvent switch
            {
                TriggerEvent.Update update => NormalizeUpdate(update),
                TriggerEvent.Truncate truncate => ValidateTruncate(truncate),
                TriggerEvent.Insert or TriggerEvent.Delete => triggerEvent
            });
        }

        TriggerEvent.Update NormalizeUpdate(TriggerEvent.Update update)
        {
            SqlValueList<Identifier>? columns = null;
            if (update.Columns != null)
            {
                if (insteadOf)
                {
                    throw Invalid("UPDATE OF on an INSTEAD OF trigger");
                }
                if (update.Columns.Count == 0)
                {
                    throw Invalid("empty UPDATE OF");
                }
                columns = [.. update.Columns.Select(_normalizer.NormalizeSingleIdentifier).OrderBy(column => column.Name, StringComparer.Ordinal)];
                var columnNames = new HashSet<string>();
                foreach (Identifier column in columns)
                {
                    if (!columnNames.Add(column.Name))
                    {
                        throw new SqlSyntaxException.SpecifiedMoreThanOnce(column.Name, "trigger UPDATE OF", name, source);
                    }
                    bool exists = target switch
                    {
                        PgTable table => table.Columns.Any(tableColumn => tableColumn.Name.Name == column.Name),
                        PgView view => view.OutputColumns.Any(outputColumn => outputColumn.Name == column.Name),
                        _ => false
                    };
                    if (!exists)
                    {
                        throw Invalid("UPDATE OF " + column.Name);
                    }
                }
            }
            return new TriggerEvent.Update(columns);
        }

        TriggerEvent.Truncate ValidateTruncate(TriggerEvent.Truncate truncate)
        {
            if (target is PgView)
            {
                throw Invalid("TRUNCATE on a view");
            }
            if (quantifier != TriggerForEachType.Statement)
            {
                throw Invalid("TRUNCATE FOR ROW");
            }
            return truncate;
        }

        if (events.Count == 0)
        {
            throw Invalid("empty event list");
        }

        events = [.. events.OrderBy(triggerEvent => triggerEvent switch
        {
            TriggerEvent.Insert => 0,
            TriggerEvent.Update => 1,
            TriggerEvent.Delete => 2,
            TriggerEvent.Truncate => 3
        })];

        PgTriggerConstraintOptions? constraint = null;
        if (statement.PgOptions?.ConstraintOptions is { } constraintStatement)
        {
            if (statement.TriggerTime != TriggerTime.After || quantifier != TriggerForEachType.Row || statement.CreateOrLabel != null)
            {
                throw Invalid("CONSTRAINT without AFTER ROW, or with OR REPLACE");
            }
            bool initiallyDeferred = constraintStatement.InitiallyDeferred ?? false;
            bool deferrable = constraintStatement.Deferrable ?? initiallyDeferred;
            if (!deferrable && initiallyDeferred)
            {
                throw Invalid("NOT DEFERRABLE INITIALLY DEFERRED");
            }
            constraint = new PgTriggerConstraintOptions(constraintStatement.FromTable != null
                ? ResolveRelation(constraintStatement.FromTable, activeSchema, source, tablesOnly: true).Name : null, deferrable, initiallyDeferred);
        }

        Identifier? oldTable = null;
        Identifier? newTable = null;
        if (statement.PgOptions?.TransitionRelations is { } relations)
        {
            if (target is PgView || relations.Count == 0 || statement.TriggerTime != TriggerTime.After || constraint != null || events.Count != 1
                || events.OfType<TriggerEvent.Update>().Any(update => update.Columns != null))
            {
                throw Invalid("REFERENCING with incompatible timing, events, UPDATE OF or CONSTRAINT");
            }
            if (quantifier == TriggerForEachType.Row && target is PgTable { PartitionBy: not null } or PgTable { PartitionOf: not null })
            {
                throw Invalid("row-level transition tables on partitioned tables or partitions");
            }
            foreach (PgTriggerTransitionRelation relation in relations)
            {
                Identifier relationName = _normalizer.NormalizeSingleIdentifier(relation.Name);
                if (relation.IsNew)
                {
                    if (newTable != null || !events.Any(triggerEvent => triggerEvent is TriggerEvent.Insert or TriggerEvent.Update))
                    {
                        throw Invalid("NEW TABLE");
                    }
                    newTable = relationName;
                }
                else
                {
                    if (oldTable != null || !events.Any(triggerEvent => triggerEvent is TriggerEvent.Delete or TriggerEvent.Update))
                    {
                        throw Invalid("OLD TABLE");
                    }
                    oldTable = relationName;
                }
            }
            if (oldTable?.Name == newTable?.Name)
            {
                throw Invalid("identical OLD TABLE and NEW TABLE names");
            }
        }

        Expression? when = null;
        Expression? normalizedWhen = null;
        if (statement.PgOptions?.When is { } predicate)
        {
            var whenNormalizer = new PgTriggerWhenNormalizer(_config, _normalizer, target as PgTable,
                name, events, quantifier, statement.TriggerTime, source);
            when = whenNormalizer.NormalizeExpressionNoFlatten(predicate);
            normalizedWhen = whenNormalizer.NormalizeExpression(predicate);
        }
        return new PgTrigger(name, target.Name, statement.TriggerTime, events, function.Name,
            [.. execute.Arguments.Select(argument => ResolveArgument(argument, name, source))])
        {
            ForEachType = quantifier,
            ConstraintOptions = constraint,
            OldTransitionTable = oldTable,
            NewTransitionTable = newTable,
            When = when,
            NormalizedWhen = normalizedWhen
        };
    }

    private string ResolveArgument(PgStatementTriggerArgument argument, ObjectIdentifier name, SourceRef source)
    {
        return argument switch
        {
            PgStatementTriggerArgument.Named named => _normalizer.NormalizeSingleIdentifier(named.Name).Name,
            PgStatementTriggerArgument.Literal { Value: Value.SingleQuotedString text } => text.GetDecodedText(),
            PgStatementTriggerArgument.Literal { Value: Value.EscapeString text } => text.DecodedValue,
            PgStatementTriggerArgument.Literal { Value: Value.UnicodeString text } => text.DecodedValue,
            PgStatementTriggerArgument.Literal { Value: Value.DollarQuotedString text } => text.Value,
            PgStatementTriggerArgument.Literal { Value: Value.Number { IsLong: false } number } =>
                        int.TryParse(number.DecimalText, NumberStyles.None, CultureInfo.InvariantCulture, out int integer)
                            ? integer.ToString(CultureInfo.InvariantCulture)
                            : number.Value,
            _ => throw new SqlSyntaxException.InvalidTrigger(name, "trigger argument", source)
        };
    }

    private IHaveObjectIdentifierName ResolveRelation(ObjectName name, SchemaIdentifier schema, SourceRef source, bool tablesOnly = false)
    {
        foreach (ObjectHandle candidate in _config.GetCandidateHandles(name, schema))
        {
            if (_tables.TryGetValue(candidate, out PgTable? table))
            {
                return table;
            }
            if (!tablesOnly && _views.TryGetValue(candidate, out PgView? view))
            {
                return view;
            }
            if (_sourceManager.GetSourceRef(candidate) != null)
            {
                throw new SqlSyntaxException.UnsupportedDialectClause(SqlDialect.Postgres,
                    $"trigger {(tablesOnly ? "FROM" : "ON")} target {name}", name.Source ?? source);
            }
        }
        throw new SqlSyntaxException.TriggerRelationNotFound(name, name.Source ?? source);
    }

    private PgStoredFunction ResolveFunction(ObjectName name, SchemaIdentifier schema, ObjectIdentifier trigger, SourceRef source)
    {
        var noArguments = new ValueArray<string>([]);
        foreach (ObjectHandle candidate in _config.GetCandidateHandles(name, schema))
        {
            if (_functions.TryGetValue(candidate with { Parameters = noArguments }, out PgStoredFunction? function))
            {
                return function;
            }
        }
        if (_config.GetCandidateHandles(name, schema).Any(candidate =>
            _functions.Keys.Any(key => (key with { Parameters = null }) == candidate)))
        {
            throw new SqlSyntaxException.InvalidTrigger(trigger, "a function with parameters or a return type other than trigger", source);
        }
        throw new SqlSyntaxException.TriggerFunctionNotFound(name, name.Source ?? source);
    }
}
