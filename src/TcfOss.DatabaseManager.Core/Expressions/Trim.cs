using TcfOss.DatabaseManager.Core.Expressions.Attributes;
using TcfOss.DatabaseManager.Core.Formatting;
using TcfOss.DatabaseManager.Core.IO;
using TcfOss.DatabaseManager.Core.StatementAnalysis;

namespace TcfOss.DatabaseManager.Core.Expressions;

public record Trim(Expression Expression, Expression? Characters, TrimSpecification? Specification)
    : Expression
{
    public bool PrintFrom { get; init; } = Characters != null || Specification != null;

    public override void ToSql(SqlTextWriter writer)
    {
        WriteTrim(writer, null);
    }

    public override void FormatSql(SqlTextWriter writer, FormatManager manager)
    {
        WriteTrim(writer, manager);
    }

    private void WriteTrim(SqlTextWriter writer, FormatManager? manager)
    {
        writer.Write("TRIM(");
        if (Specification != null)
        {
            writer.WriteSql($"{Specification} ");
        }
        if (PrintFrom)
        {
            if (Characters != null)
            {
                WriteOperand(Characters);
                writer.Write(" ");
            }
            writer.Write("FROM ");
        }
        WriteOperand(Expression);
        if (!PrintFrom && Characters != null)
        {
            writer.Write(", ");
            WriteOperand(Characters);
        }
        writer.Write(")");

        void WriteOperand(Expression operand)
        {
            if (manager == null)
            {
                operand.ToSql(writer);
            }
            else
            {
                operand.FormatSql(writer, manager);
            }
        }
    }

    public override IEnumerable<ItemRef> GetReferencedItems(ReferencedItemsManager context)
    {
        foreach (ItemRef item in Expression.GetReferencedItems(context))
        {
            yield return item;
        }
        if (Characters != null)
        {
            foreach (ItemRef item in Characters.GetReferencedItems(context))
            {
                yield return item;
            }
        }
    }
}
