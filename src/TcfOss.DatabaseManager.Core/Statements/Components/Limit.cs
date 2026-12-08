using TcfOss.DatabaseManager.Core.Expressions;
using TcfOss.DatabaseManager.Core.Formatting;
using TcfOss.DatabaseManager.Core.IO;
using TcfOss.DatabaseManager.Core.StatementAnalysis;

namespace TcfOss.DatabaseManager.Core.Statements.Components;

public closed record Limit : IWriteSql
{
    public abstract void ToSql(SqlTextWriter writer);
    public virtual void FormatSql(SqlTextWriter writer, FormatManager manager)
    {
        writer.WriteSql($"{manager.Indent}{this}");
    }

    public abstract IEnumerable<ItemRef> GetReferencedItems(ReferencedItemsManager context);

    protected static IEnumerable<ItemRef> GetItemsFrom(ReferencedItemsManager context, params Expression?[] expressions)
    {
        return expressions.OfType<Expression>().SelectMany(expression => expression.GetReferencedItems(context));
    }

    public sealed record ExpressionLimit(Expression Expression) : Limit
    {
        public override void ToSql(SqlTextWriter writer)
        {
            writer.WriteSql($"LIMIT {Expression}");
        }

        public override IEnumerable<ItemRef> GetReferencedItems(ReferencedItemsManager context)
        {
            return Expression.GetReferencedItems(context);
        }
    }

    public sealed record MyCommaSeparated(Expression LimitExpression, Expression? OffsetExpression) : Limit
    {
        public override void ToSql(SqlTextWriter writer)
        {
            writer.Write("LIMIT ");
            if (OffsetExpression != null)
            {
                writer.WriteSql($"{OffsetExpression}, ");
            }
            writer.WriteSql($"{LimitExpression}");
        }

        public override IEnumerable<ItemRef> GetReferencedItems(ReferencedItemsManager context)
        {
            return GetItemsFrom(context, LimitExpression, OffsetExpression);
        }
    }

    public sealed record MyLimitOffset(Expression LimitExpression, Expression? OffsetExpression) : Limit
    {
        public override void ToSql(SqlTextWriter writer)
        {
            writer.WriteSql($"LIMIT {LimitExpression}");
            if (OffsetExpression != null)
            {
                writer.WriteSql($" OFFSET {OffsetExpression}");
            }
        }

        public override IEnumerable<ItemRef> GetReferencedItems(ReferencedItemsManager context)
        {
            return GetItemsFrom(context, LimitExpression, OffsetExpression);
        }
    }

    public sealed record OffsetFetch(Expression Offset, Expression? Fetch) : Limit
    {
        public override void ToSql(SqlTextWriter writer)
        {
            writer.WriteSql($"OFFSET {Offset} ROWS");
            if (Fetch != null)
            {
                writer.WriteSql($" FETCH NEXT {Fetch} ROWS ONLY");
            }
        }

        public override IEnumerable<ItemRef> GetReferencedItems(ReferencedItemsManager context)
        {
            return GetItemsFrom(context, Offset, Fetch);
        }
    }

    public sealed record PgLimit(Expression? Count, Expression? Offset = null) : Limit
    {
        public override void ToSql(SqlTextWriter writer)
        {
            writer.Write("LIMIT ");
            if (Count == null)
            {
                writer.Write("ALL");
            }
            else
            {
                Count.ToSql(writer);
            }
            if (Offset != null)
            {
                writer.WriteSql($" OFFSET {Offset}");
            }
        }

        public override void FormatSql(SqlTextWriter writer, FormatManager manager)
        {
            writer.WriteSql($"{manager.Indent}LIMIT ");
            if (Count == null)
            {
                writer.Write("ALL");
            }
            else
            {
                Count.FormatSql(writer, manager);
            }
            if (Offset != null)
            {
                writer.Write(" OFFSET ");
                Offset.FormatSql(writer, manager);
            }
        }

        public override IEnumerable<ItemRef> GetReferencedItems(ReferencedItemsManager context)
        {
            return GetItemsFrom(context, Count, Offset);
        }
    }

    public sealed record PgOffset(Expression Offset) : Limit
    {
        public override void ToSql(SqlTextWriter writer)
        {
            writer.WriteSql($"OFFSET {Offset}");
        }

        public override void FormatSql(SqlTextWriter writer, FormatManager manager)
        {
            writer.WriteSql($"{manager.Indent}OFFSET ");
            Offset.FormatSql(writer, manager);
        }

        public override IEnumerable<ItemRef> GetReferencedItems(ReferencedItemsManager context)
        {
            return Offset.GetReferencedItems(context);
        }
    }

    public sealed record PgFetch(Expression? Count, Expression? Offset = null) : Limit
    {
        public bool WithTies { get; init; }

        public override void ToSql(SqlTextWriter writer)
        {
            if (Offset != null)
            {
                writer.WriteSql($"OFFSET {Offset} ");
            }
            writer.Write("FETCH FIRST ");
            if (Count != null)
            {
                writer.WriteSql($"{Count} ");
            }
            writer.Write(WithTies ? "ROWS WITH TIES" : "ROWS ONLY");
        }

        public override void FormatSql(SqlTextWriter writer, FormatManager manager)
        {
            writer.Write(manager.Indent);
            if (Offset != null)
            {
                writer.Write("OFFSET ");
                Offset.FormatSql(writer, manager);
                writer.Write(" ");
            }
            writer.Write("FETCH FIRST ");
            if (Count != null)
            {
                Count.FormatSql(writer, manager);
                writer.Write(" ");
            }
            writer.Write(WithTies ? "ROWS WITH TIES" : "ROWS ONLY");
        }

        public override IEnumerable<ItemRef> GetReferencedItems(ReferencedItemsManager context)
        {
            return GetItemsFrom(context, Count, Offset);
        }
    }
}
