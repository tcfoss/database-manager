using TcfOss.DatabaseManager.Core.Common;
using TcfOss.DatabaseManager.Core.Expressions;
using TcfOss.DatabaseManager.Core.Expressions.Components;
using TcfOss.DatabaseManager.Core.Formatting;
using TcfOss.DatabaseManager.Core.IO;
using TcfOss.DatabaseManager.Core.StatementAnalysis;
using TcfOss.DatabaseManager.Core.Statements.Attributes;

namespace TcfOss.DatabaseManager.Core.Statements;

public record PgVariableAssignment(Expression Target, PgAssignmentOperator Op, Expression Value) : Statement
{
    public override void ToSql(SqlTextWriter writer)
    {
        writer.WriteSql($"{Target} {Op} {Value}");
    }

    public override void FormatSql(SqlTextWriter writer, FormatManager manager)
    {
        Meta.FormatPreNonSql(writer, manager);
        Target.FormatSql(writer, manager);
        writer.WriteSql($" {Op} ");
        Value.FormatSql(writer, manager);
        Meta.FormatPostNonSql(writer, manager);
    }

    public override IEnumerable<ItemRef> GetReferencedItems(ReferencedItemsManager context)
    {
        SqlValueList<Identifier> names = [];
        List<ArraySubscriptDimension> dimensions = [];
        CollectTarget(Target, names, dimensions);
        foreach (ItemRef item in context.GetLocalTargetReferences([new ObjectName(names)]))
        {
            yield return item;
        }
        foreach (ArraySubscriptDimension dimension in dimensions)
        {
            foreach (ItemRef item in dimension.GetReferencedItems(context))
            {
                yield return item;
            }
        }
        foreach (ItemRef item in Value.GetReferencedItems(context))
        {
            yield return item;
        }
    }

    private static void CollectTarget(Expression target, SqlValueList<Identifier> names, List<ArraySubscriptDimension> dimensions)
    {
        switch (target)
        {
            case SingleIdentifier identifier:
                names.Add(identifier.Identifier);
                break;
            case PositionalParameter parameter:
                names.Add(new Identifier(FormattableString.Invariant($"${parameter.Number}")) { Source = parameter.Source });
                break;
            case CompositeAccess.Field field:
                CollectTarget(field.Expression, names, dimensions);
                names.Add(field.Name);
                break;
            case ArraySubscript subscript:
                CollectTarget(subscript.Array, names, dimensions);
                dimensions.AddRange(subscript.Dimensions);
                break;
            default:
                throw new ArgumentException("Expected a PostgreSQL assignment target.", nameof(target));
        }
    }
}
