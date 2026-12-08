using TcfOss.DatabaseManager.Core;
using TcfOss.DatabaseManager.Core.BuiltIn;
using TcfOss.DatabaseManager.Core.Common;
using TcfOss.DatabaseManager.Core.DatabaseObjects.Attributes;
using TcfOss.DatabaseManager.Core.DefinitionBuilding;
using TcfOss.DatabaseManager.Core.Errors;
using TcfOss.DatabaseManager.Core.Expressions;
using TcfOss.DatabaseManager.Core.StatementAnalysis;
using TcfOss.DatabaseManager.Core.Statements.Components;
using TcfOss.DatabaseManager.Core.Statements.LabelAttributes;
using TcfOss.DatabaseManager.Postgres.DatabaseObjects;
using TcfOss.DatabaseManager.Postgres.DatabaseObjects.Components;

namespace TcfOss.DatabaseManager.Postgres.DefinitionBuilding;

public class PgTableBuildingHelper(
    INormalizeComponents componentNormalizer,
    INormalizeSql expressionNormalizer
) : TableBuildingHelper(componentNormalizer, expressionNormalizer)
{
    public (PgConstraintOptions NullabilityOptions, ColumnOption.Nullability Nullability) ConstructNullability(
        StatementColumnOption.Nullability nullability,
        ColumnIdentifier columnId,
        SourceRef? sourceRef)
    {
        PgConstraintOptions opts = PgConstraintNormalizer.Normalize(nullability.PgOptions, "NOT NULL", columnId, sourceRef,
            allowNoInherit: nullability is StatementColumnOption.Nullability.NotNull);
        Identifier? constraintName = _componentNormalizer.NormalizeSingleIdentifierNullable(nullability.Name);
        ColumnOption.Nullability realNullability = nullability is StatementColumnOption.Nullability.NotNull
            ? new ColumnOption.Nullability.NotNull(constraintName)
            : new ColumnOption.Nullability.Null(constraintName);
        return (opts, realNullability);
    }

    public ColumnOption.ColumnDefault ConstructColumnDefault(StatementColumnOption.Default option)
    {
        if (option is StatementColumnOption.Default.DefaultExpression expression)
        {
            Expression unwrapped = expression.Expression;
            while (unwrapped is Nested nested)
            {
                unwrapped = nested.Expression;
            }
            if (unwrapped is LiteralValue literal)
            {
                return new ColumnOption.ColumnDefault.DefaultValue(_componentNormalizer.NormalizeValue(literal.Value),
                    _componentNormalizer.NormalizeSingleIdentifierNullable(option.Name));
            }
        }
        return base.NormalizeDefault(option);
    }

    public static ColumnOption.ColumnDefault? FinalizeColumnDefault(ColumnOption.ColumnDefault? columnDefault,
        DataType dataType, PgTypeDefaultsResolver typeDefaultResolver)
    {
        bool nullDefault = columnDefault is ColumnOption.ColumnDefault.DefaultValue { NormalizedValue: Value.Null }
            or ColumnOption.ColumnDefault.DefaultExpression { NormalizedExpression: LiteralValue { Value: Value.Null } };
        return nullDefault && !typeDefaultResolver.IsDomain(dataType) ? null : columnDefault;
    }

    public static void ValidateExpressionColumns(Expression expression, PgTable table, NameHandling nameHandling, SourceRef? sourceRef)
    {
        foreach (SqlValueList<Identifier> identifiers in GetExpressionColumnReferences(expression))
        {
            Identifier column = identifiers[^1];
            string name = Handle.GetNamePart(column, nameHandling);
            if (!table.Columns.Any(item => item.Name.Name == name))
            {
                throw new SqlSyntaxException.SelectIdentifierNotFound(column.Name, sourceRef);
            }
        }
    }
}
