using TcfOss.DatabaseManager.Core;
using TcfOss.DatabaseManager.Core.BuiltIn;
using TcfOss.DatabaseManager.Core.Common;
using TcfOss.DatabaseManager.Core.Configuration.Attributes;
using TcfOss.DatabaseManager.Core.DatabaseObjects.Attributes;
using TcfOss.DatabaseManager.Core.DatabaseObjects.Components;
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
        ValidateExpressionColumns(expression, name => table.Columns.Any(item => item.Name.Name == name), nameHandling, sourceRef);
    }

    private static void ValidateExpressionColumns(Expression expression, Func<string, bool> hasColumn, NameHandling nameHandling, SourceRef? sourceRef)
    {
        foreach (SqlValueList<Identifier> identifiers in GetExpressionColumnReferences(expression))
        {
            Identifier column = identifiers[^1];
            string name = Handle.GetNamePart(column, nameHandling);
            if (!hasColumn(name))
            {
                throw new SqlSyntaxException.SelectIdentifierNotFound(column.Name, sourceRef);
            }
        }
    }

    internal static void ValidateExpressionScope(Expression expression, ObjectIdentifier target, NameHandling nameHandling, SourceRef? source)
    {
        foreach (SqlValueList<Identifier> identifiers in GetExpressionColumnReferences(expression))
        {
            if (identifiers.Count <= 1)
            {
                continue;
            }
            bool ownRelation = identifiers.Count <= 4
                && Handle.GetNamePart(identifiers[^2], nameHandling) == target.Name
                && (identifiers.Count < 3 || Handle.GetNamePart(identifiers[^3], nameHandling) == target.Schema.Name)
                && (identifiers.Count < 4 || Handle.GetNamePart(identifiers[0], nameHandling) == target.Schema.Catalog.Name);
            if (!ownRelation)
            {
                throw new SqlSyntaxException.UnsupportedDialectClause(SqlDialect.Postgres,
                    $"composite-field or external-table reference {new ObjectName(identifiers)}", source);
            }
        }
    }

    internal static void ValidateIndexColumnReferences(IEnumerable<PgKeyPart> keys, IncludedColumns? includedColumns,
        Identifier indexName, ObjectIdentifier target, HashSet<string> columnNames, SourceRef? source)
    {
        foreach (Identifier column in keys.OfType<PgKeyPart.Column>().Select(key => key.Name).Concat(includedColumns?.Columns ?? []))
        {
            if (!columnNames.Contains(column.Name))
            {
                throw new SqlSyntaxException.IndexColumnNotFound(indexName.Name, target, column, source);
            }
        }
    }

    internal static void ValidateIndexExpressions(IEnumerable<PgKeyPart> keys, Expression? predicate,
        HashSet<string> columnNames, NameHandling nameHandling, SourceRef? source)
    {
        foreach (PgKeyPart.IndexExpression part in keys.OfType<PgKeyPart.IndexExpression>())
        {
            ValidateExpressionColumns(part.Expression, columnNames.Contains, nameHandling, source);
        }
        if (predicate != null)
        {
            ValidateExpressionColumns(predicate, columnNames.Contains, nameHandling, source);
        }
    }
}
