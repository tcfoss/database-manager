using TcfOss.DatabaseManager.Core;
using TcfOss.DatabaseManager.Core.Common;
using TcfOss.DatabaseManager.Core.DatabaseObjects.Attributes;
using TcfOss.DatabaseManager.Core.DatabaseObjects.Components;
using TcfOss.DatabaseManager.Core.Expressions;
using TcfOss.DatabaseManager.Core.IO;
using TcfOss.DatabaseManager.Core.StatementAnalysis;
using TcfOss.DatabaseManager.Core.Statements;
using TcfOss.DatabaseManager.Core.Statements.Components;

namespace TcfOss.DatabaseManager.Postgres.DatabaseObjects.Components;

public record PgIndex(SqlValueList<PgKeyPart> Columns)
{
    public required Identifier Name { get; init; }
    public Identifier? Tablespace { get; init; }
    public bool Unique { get; init; }
    public bool NullsNotDistinct { get; init; }
    public IndexMethod Method { get; init; } = IndexMethod.Default;
    public Expression? Predicate { get; init; }
    public Expression? NormalizedPredicate { get; init; }
    public IncludedColumns? IncludedColumns { get; init; }
    public uint? FillFactor { get; init; }
    public PgIndexBufferingMode? Buffering { get; init; }
    public bool? DeduplicateItems { get; init; }

    public virtual bool Equals(PgIndex? other)
    {
        return other is not null
            && EqualityContract == other.EqualityContract
            && Name == other.Name
            && Tablespace == other.Tablespace
            && Unique == other.Unique
            && NullsNotDistinct == other.NullsNotDistinct
            && Method == other.Method
            && (NormalizedPredicate ?? Predicate) == (other.NormalizedPredicate ?? other.Predicate)
            && IncludedColumns == other.IncludedColumns
            && Columns.Equals(other.Columns)
            && FillFactor == other.FillFactor
            && Buffering == other.Buffering
            && DeduplicateItems == other.DeduplicateItems;
    }

    public override int GetHashCode()
    {
        return HashCode.Combine(
            HashCode.Combine(EqualityContract, Name, Tablespace, Unique, Method, NormalizedPredicate ?? Predicate, IncludedColumns, Columns),
            FillFactor, Buffering, DeduplicateItems, NullsNotDistinct);
    }

    public SqlValueList<StatementIndexOption>? ToStatementIndexOptions()
    {
        return GetStatementIndexOptions(FillFactor, Buffering, DeduplicateItems);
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
            IEnumerable<Expression> expressions = Columns.OfType<PgKeyPart.IndexExpression>().Select(key => key.Expression);
            if (Predicate != null)
            {
                expressions = expressions.Append(Predicate);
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
        return Unique
            ? new CreateIndex.Unique(Columns.Map(column => column.ToStatementKeyPart(manager.Formatting.OmitModifiersIfDefault)), Name, tableName)
            {
                IndexMethod = Method,
                IndexMethodAfterTableName = true,
                IncludedColumns = IncludedColumns,
                Filter = Predicate,
                FilterAfterOptions = Predicate != null,
                Options = ToStatementIndexOptions(),
                PgOptions = Tablespace == null && !NullsNotDistinct
                    ? null
                    : new PgCreateIndexOptions(false, false)
                    {
                        Tablespace = Tablespace,
                        NullsDistinct = NullsNotDistinct ? false : null
                    }
            }
            : new CreateIndex.Standard(Columns.Map(column => column.ToStatementKeyPart(manager.Formatting.OmitModifiersIfDefault)), Name, tableName)
            {
                IndexMethod = Method,
                IndexMethodAfterTableName = true,
                IncludedColumns = IncludedColumns,
                Filter = Predicate,
                FilterAfterOptions = Predicate != null,
                Options = ToStatementIndexOptions(),
                PgOptions = Tablespace == null ? null : new PgCreateIndexOptions(false, false) { Tablespace = Tablespace }
            };
    }
}
