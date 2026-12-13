using TcfOss.DatabaseManager.Core;
using TcfOss.DatabaseManager.Core.BuiltIn;
using TcfOss.DatabaseManager.Core.Common;
using TcfOss.DatabaseManager.Core.DatabaseObjects.Attributes;
using TcfOss.DatabaseManager.Core.DatabaseObjects.Components;
using TcfOss.DatabaseManager.Core.Errors;
using TcfOss.DatabaseManager.Core.IO;
using TcfOss.DatabaseManager.Core.StatementAnalysis;
using TcfOss.DatabaseManager.Core.Statements.Components;
using TcfOss.DatabaseManager.Core.Statements.LabelAttributes;
using TcfOss.DatabaseManager.Postgres.DatabaseObjects.Components;

namespace TcfOss.DatabaseManager.Postgres.DefinitionBuilding;

public sealed class PgIndexNormalizer(INormalizeComponents componentNormalizer, INormalizeSql sqlNormalizer)
{
    private readonly INormalizeComponents _componentNormalizer = componentNormalizer;
    private readonly INormalizeSql _sqlNormalizer = sqlNormalizer;

    public PgKeyPart NormalizeKeyPart(StatementKeyPart key, IndexMethod method, SourceRef? sourceRef)
    {
        PgKeyPart normalized = key switch
        {
            StatementKeyPart.Column column => NormalizeColumn(column),
            StatementKeyPart.IndexExpression expression => new PgKeyPart.IndexExpression(_sqlNormalizer.NormalizeExpressionNoFlatten(expression.Expression))
            {
                Direction = expression.Direction,
                NormalizedExpression = _sqlNormalizer.NormalizeExpression(expression.Expression)
            },
        };

        Direction? direction = normalized.Direction;
        NullsOrder? nullsOrder = key.NullsOrder;
        if (IndexMethod.IsBtree(method))
        {
            if (nullsOrder == (direction == Direction.Descending ? NullsOrder.First : NullsOrder.Last))
            {
                nullsOrder = null;
            }
            if (direction == Direction.Ascending)
            {
                direction = null;
            }
        }
        return normalized with
        {
            Direction = direction,
            NullsOrder = nullsOrder,
            OperatorClass = NormalizeOperatorClass(key.OperatorClass, sourceRef)
        };

        PgKeyPart.Column NormalizeColumn(StatementKeyPart.Column column)
        {
            if (column.Length != null)
            {
                throw new SqlSyntaxException.UnsupportedDialectClause("PostgreSQL", "index column prefix lengths", sourceRef);
            }
            return new PgKeyPart.Column(_componentNormalizer.NormalizeSingleIdentifier(column.Name))
            {
                Direction = column.Direction
            };
        }
    }

    private PgKeyPart.OperatorClassOptions? NormalizeOperatorClass(PgStatementOperatorClass? options, SourceRef? sourceRef)
    {
        if (options == null)
        {
            return null;
        }
        var result = new PgKeyPart.OperatorClassOptions(_componentNormalizer.NormalizeObjectName(options.Name));
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (ObjectNameKvp parameter in options.Parameters ?? [])
        {
            ObjectName name = _componentNormalizer.NormalizeObjectName(parameter.Name);
            if (name.Values.Count != 1
                || name.Values[0].Name is not ("siglen" or "numranges")
                || parameter.Value is not Value.Number { IsLong: false } number
                || number.AsInt() is not > 0)
            {
                throw new SqlSyntaxException.UnsupportedDialectClause("PostgreSQL", $"operator class parameter {parameter.ToSql()}", sourceRef);
            }
            if (!seen.Add(name.Values[0].Name))
            {
                throw new SqlSyntaxException.SpecifiedMoreThanOnce(name.Values[0].Name, "operator class", result.Name.Values[^1], sourceRef);
            }
            result = name.Values[0].Name == "siglen"
                ? result with { SignatureLength = number.AsInt() }
                : result with { NumberOfRanges = number.AsInt() };
        }
        return result;
    }

    public static PgBackingIndex ApplyStorageParameters(PgBackingIndex index, SqlValueList<StatementIndexOption>? parameters,
        Identifier name, SourceRef? sourceRef, string owner)
    {
        var seen = new HashSet<Type>();
        foreach (StatementIndexOption parameter in parameters ?? [])
        {
            if (!seen.Add(parameter.GetType()))
            {
                throw new SqlSyntaxException.SpecifiedMoreThanOnce(parameter.GetType().Name, owner, name, sourceRef);
            }
            index = parameter switch
            {
                StatementIndexOption.FillFactor fillFactor => index with { FillFactor = fillFactor.Value },
                StatementIndexOption.PgBuffering buffering => index with { Buffering = buffering.Mode },
                StatementIndexOption.PgDeduplicateItems deduplicateItems => index with { DeduplicateItems = deduplicateItems.IsOn ?? true },
                _ => throw new SqlSyntaxException.UnsupportedDialectClause("PostgreSQL", $"{owner} option {parameter.ToSql()}", sourceRef)
            };
        }
        return index;
    }

    public static uint? GetFillFactor(IndexMethod method, uint? givenFillFactor, SourceRef sourceRef)
    {
        uint? defaultFillFactor = method is IndexMethod.BuiltIn builtIn ? builtIn.Method.Kind switch
        {
            BuiltInIndexMethod.ValueKind.Btree or BuiltInIndexMethod.ValueKind.Gist => 90u,
            BuiltInIndexMethod.ValueKind.Hash => 75u,
            BuiltInIndexMethod.ValueKind.SpGist => 80u,
            _ => null
        } : null;

        if (givenFillFactor == defaultFillFactor || givenFillFactor == null)
        {
            return null;
        }

        if (givenFillFactor is < 10 or > 100)
        {
            throw new SqlSyntaxException.UnsupportedDialectClause("PostgreSQL", $"index fillfactor {givenFillFactor} (expected 10-100)", sourceRef);
        }

        if (method is IndexMethod.BuiltIn
                && givenFillFactor != null
                && defaultFillFactor == null)
        {
            throw new SqlSyntaxException.UnsupportedDialectClause("PostgreSQL", $"storage parameters for {method.ToSql()} indexes", sourceRef);
        }

        return givenFillFactor ?? defaultFillFactor;
    }
}
