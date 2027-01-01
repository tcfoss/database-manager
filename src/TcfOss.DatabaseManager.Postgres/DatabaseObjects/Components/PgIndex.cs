using TcfOss.DatabaseManager.Core;
using TcfOss.DatabaseManager.Core.Common;
using TcfOss.DatabaseManager.Core.DatabaseObjects.Attributes;
using TcfOss.DatabaseManager.Core.Expressions;
using TcfOss.DatabaseManager.Core.IO;
using TcfOss.DatabaseManager.Core.StatementAnalysis;
using TcfOss.DatabaseManager.Core.Statements;
using TcfOss.DatabaseManager.Core.Statements.Components;
using TcfOss.DatabaseManager.Postgres.DefinitionBuilding;

namespace TcfOss.DatabaseManager.Postgres.DatabaseObjects.Components;

public record PgIndex(PgIndexDefinition Definition)
{
    public required Identifier Name { get; init; }
    public bool Only { get; init; }

    public SqlValueList<StatementIndexOption>? ToStatementIndexOptions()
    {
        return GetStatementIndexOptions(Definition.FillFactor, Definition.Buffering, Definition.DeduplicateItems);
    }

    internal static SqlValueList<StatementIndexOption>? GetStatementIndexOptions(uint? fillFactor, PgIndexBufferingMode? buffering,
        bool? deduplicateItems)
    {
        SqlValueList<StatementIndexOption> options = [];
        if (fillFactor is { } factor)
        {
            options.Add(new StatementIndexOption.FillFactor(factor));
        }
        if (buffering is { } mode)
        {
            options.Add(new StatementIndexOption.PgBuffering(mode));
        }
        if (deduplicateItems is { } deduplicate)
        {
            options.Add(new StatementIndexOption.PgDeduplicateItems(deduplicate));
        }
        return options.Count == 0 ? null : options;
    }

    internal IEnumerable<ItemRef> GetReferencedItems(ObjectIdentifier target, ReferencedItemsManager context)
    {
        using (context.Enter(ReferencedItemsContext.CreateIndexTable))
        {
            ItemRef? relation = context.CreateObjectRef(target.ToObjectName(2));
            if (relation != null)
            {
                yield return relation;
            }
        }
        using (context.Enter(ReferencedItemsContext.CreateIndexExpression))
        {
            IEnumerable<Expression> expressions = Definition.Columns.OfType<PgKeyPart.IndexExpression>().Select(key => key.Expression);
            if (Definition.Predicate != null)
            {
                expressions = expressions.Append(Definition.Predicate);
            }
            foreach (ItemRef item in expressions.SelectMany(expression => expression.GetReferencedItems(context)).OfType<ItemRef.ObjectNameRef>())
            {
                yield return item;
            }
        }
    }

    public CreateIndex ToCreateStatement(ObjectIdentifier table, bool includeSchema, DifferFormatManager manager)
    {
        ObjectName tableName = table.ToObjectName(includeSchema ? 2 : 1);
        SqlValueList<StatementKeyPart> columns = Definition.Columns.Map(column => column.ToStatementKeyPart(manager.Formatting.OmitModifiersIfDefault));
        Identifier? tablespace = Definition.Tablespace;
        if (manager.Formatting.OmitModifiersIfDefault && manager.PgServerDefaults is { } defaults)
        {
            tablespace = PgStorageDefaults.OmitIfDefault(tablespace, PgStorageDefaults.GetIndexTablespace(defaults));
        }
        return Definition.Unique
            ? new CreateIndex.Unique(columns, Name, tableName)
            {
                IndexMethod = Definition.Method,
                IndexMethodAfterTableName = true,
                IncludedColumns = Definition.IncludedColumns,
                Filter = Definition.Predicate,
                FilterAfterOptions = Definition.Predicate != null,
                Options = ToStatementIndexOptions(),
                PgOptions = Definition.Tablespace == null && !Definition.NullsNotDistinct && !Only
                    ? null
                    : new PgCreateIndexOptions(false, Only)
                    {
                        Tablespace = tablespace,
                        NullsDistinct = Definition.NullsNotDistinct ? false : null
                    }
            }
            : new CreateIndex.Standard(columns, Name, tableName)
            {
                IndexMethod = Definition.Method,
                IndexMethodAfterTableName = true,
                IncludedColumns = Definition.IncludedColumns,
                Filter = Definition.Predicate,
                FilterAfterOptions = Definition.Predicate != null,
                Options = ToStatementIndexOptions(),
                PgOptions = Definition.Tablespace == null && !Only
                    ? null
                    : new PgCreateIndexOptions(false, Only)
                    {
                        Tablespace = tablespace
                    }
            };
    }
}
