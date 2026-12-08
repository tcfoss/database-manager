using TcfOss.DatabaseManager.Core.Common;
using TcfOss.DatabaseManager.Core.DatabaseObjects.Attributes;
using TcfOss.DatabaseManager.Core.Errors;
using TcfOss.DatabaseManager.Core.Expressions;
using TcfOss.DatabaseManager.Core.StatementAnalysis;
using TcfOss.DatabaseManager.Core.Statements.Components;

namespace TcfOss.DatabaseManager.Core.DefinitionBuilding;

public class TableBuildingHelper(
    INormalizeComponents componentNormalizer,
    INormalizeSql expressionNormalizer
)
{
    protected INormalizeComponents _componentNormalizer { get; } = componentNormalizer;
    protected INormalizeSql _expressionNormalizer { get; } = expressionNormalizer;

    public Expression GetNormalizedExpression(Expression expression)
    {
        return _expressionNormalizer.NormalizeExpressionNoFlatten(expression);
    }

    public (Expression Normalized, Expression Flattened) GetNormalizedExpressions(Expression expression)
    {
        return (GetNormalizedExpression(expression), _expressionNormalizer.NormalizeExpression(expression));
    }

    public virtual ColumnOption.ColumnDefault NormalizeDefault(StatementColumnOption.Default givenDefault)
    {
        Identifier? name = _componentNormalizer.NormalizeSingleIdentifierNullable(givenDefault.Name);
        switch (givenDefault)
        {
            case StatementColumnOption.Default.DefaultExpression { Expression: LiteralValue literal }:
                return new ColumnOption.ColumnDefault.DefaultValue(_componentNormalizer.NormalizeValue(literal.Value), name);
            case StatementColumnOption.Default.DefaultValue value:
                return new ColumnOption.ColumnDefault.DefaultValue(_componentNormalizer.NormalizeValue(value.Value), name);
            case StatementColumnOption.Default.DefaultExpression expression:
                (Expression normalized, Expression flattened) = GetNormalizedExpressions(expression.Expression);
                return new ColumnOption.ColumnDefault.DefaultExpression(normalized, name)
                {
                    NormalizedExpression = flattened
                };
            default:
                throw new DefensiveGuardException(true, "column default type", givenDefault.GetType());
        }
    }

    public static IEnumerable<SqlValueList<Identifier>> GetExpressionColumnReferences(Expression expression)
    {
        var context = new ReferencedItemsManager { Filters = ObjectNameFilters.All };
        foreach (ItemRef reference in expression.GetReferencedItems(context))
        {
            if (reference is ItemRef.SingleIdentifierRef or ItemRef.CompoundIdentifierRef)
            {
                yield return reference.Identifiers;
            }
        }
    }
}
