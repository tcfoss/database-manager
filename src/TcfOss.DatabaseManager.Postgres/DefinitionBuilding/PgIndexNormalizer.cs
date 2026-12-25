using TcfOss.DatabaseManager.Core;
using TcfOss.DatabaseManager.Core.BuiltIn;
using TcfOss.DatabaseManager.Core.Common;
using TcfOss.DatabaseManager.Core.Configuration.Attributes;
using TcfOss.DatabaseManager.Core.DatabaseObjects.Attributes;
using TcfOss.DatabaseManager.Core.DatabaseObjects.Components;
using TcfOss.DatabaseManager.Core.DefinitionBuilding;
using TcfOss.DatabaseManager.Core.Errors;
using TcfOss.DatabaseManager.Core.Expressions;
using TcfOss.DatabaseManager.Core.IO;
using TcfOss.DatabaseManager.Core.StatementAnalysis;
using TcfOss.DatabaseManager.Core.Statements;
using TcfOss.DatabaseManager.Core.Statements.Components;
using TcfOss.DatabaseManager.Core.Statements.LabelAttributes;
using TcfOss.DatabaseManager.Postgres.Configuration;
using TcfOss.DatabaseManager.Postgres.DatabaseObjects.Components;

namespace TcfOss.DatabaseManager.Postgres.DefinitionBuilding;

public sealed class PgIndexNormalizer(INormalizeComponents componentNormalizer, INormalizeSql sqlNormalizer)
{
    private readonly INormalizeComponents _componentNormalizer = componentNormalizer;
    private readonly INormalizeSql _sqlNormalizer = sqlNormalizer;

    internal PgIndex NormalizeIndex(CreateIndex statement, ObjectIdentifier target, BuiltInIndexMethod defaultMethod,
        PgServerDefaults serverDefaults, NameHandling nameHandling, SourceRef source,
        Func<Identifier, SchemaIdentifier, SourceRef, ObjectNameAndHandle> registerRelationName)
    {
        Identifier name = statement.Name ?? throw new DefinitionException.TableConstraintNameRequired("INDEX", target, source);
        bool unique = statement is CreateIndex.Unique;
        (IndexMethod? indexMethod, Expression? predicate, IncludedColumns? included, SqlValueList<StatementIndexOption>? options, Comment? comment, IndexOrganization? organization, IndexStorageLocation? location) = statement switch
        {
            CreateIndex.Standard index => (index.IndexMethod, index.Filter, index.IncludedColumns, index.Options,
                index.Comment, index.IndexOrganization, index.StorageLocation),
            CreateIndex.Unique index => (index.IndexMethod, index.Filter, index.IncludedColumns, index.Options,
                index.Comment, index.IndexOrganization, index.StorageLocation),
            _ => throw new SqlSyntaxException.UnsupportedDialectClause(SqlDialect.Postgres, $"CREATE INDEX variant {statement.GetType().Name}", source)
        };

        RejectNonPostgresIndexOptions(comment, source, organization: organization, storageLocation: location);

        PgCreateIndexOptions? pgOptions = statement.PgOptions;
        if (pgOptions is { Concurrently: true })
        {
            throw new SqlSyntaxException.UnsupportedDialectClause(SqlDialect.Postgres, "CONCURRENTLY in a definition", source);
        }
        IndexMethod method = indexMethod ?? new IndexMethod.BuiltIn(defaultMethod);
        if (method is IndexMethod.Custom custom)
        {
            method = custom with { Method = _componentNormalizer.NormalizeSingleIdentifier(custom.Method) };
        }
        if (!IndexMethod.IsBtree(method) && statement.Columns.Any(part => part switch
            {
                StatementKeyPart.Column column => column.Direction != null || column.NullsOrder != null,
                StatementKeyPart.IndexExpression expression => expression.Direction != null || expression.NullsOrder != null,
            }))
        {
            throw new SqlSyntaxException.IndexDirectionNotSupported(name.Name, method.ToSql(), target.ToString(), source);
        }
        if (!IndexMethod.IsBtree(method) && unique)
        {
            throw new SqlSyntaxException.UnsupportedDialectClause(SqlDialect.Postgres, $"UNIQUE USING {method.ToSql()}", source);
        }
        if (!unique && pgOptions?.NullsDistinct != null)
        {
            throw new SqlSyntaxException.UnsupportedDialectClause(SqlDialect.Postgres, "NULLS DISTINCT on a nonunique index", source);
        }

        ValidateIncludedColumnMethod(method, included, source);

        if (statement.Columns.Count == 0)
        {
            throw new SqlSyntaxException.EmptyIndexColumnList("An index", source);
        }
        SqlValueList<PgKeyPart> parts = statement.Columns.Map(part => NormalizeKeyPart(part, method, source));
        PgBackingIndex storage = NormalizeStorage(ApplyStorageParameters(new PgBackingIndex(), options, name, source, "index"),
            method, source, preserveExplicitDefaults: false);
        foreach (PgKeyPart.IndexExpression part in parts.OfType<PgKeyPart.IndexExpression>())
        {
            PgTableBuildingHelper.ValidateExpressionScope(part.Expression, target, nameHandling, source);
        }
        (Expression? emittedPredicate, Expression? normalizedPredicate) = NormalizePredicate(predicate);
        if (emittedPredicate != null)
        {
            PgTableBuildingHelper.ValidateExpressionScope(emittedPredicate, target, nameHandling, source);
        }
        name = registerRelationName(name, target.Schema, source).Id.ToSimpleIdentifier();
        var definition = new PgIndexDefinition(parts)
        {
            Unique = unique,
            Method = method,
            Tablespace = _componentNormalizer.NormalizeSingleIdentifier(pgOptions?.Tablespace
                ?? PgStorageDefaults.GetIndexTablespace(serverDefaults)),
            NullsNotDistinct = pgOptions?.NullsDistinct == false,
            FillFactor = storage.FillFactor,
            Buffering = storage.Buffering,
            DeduplicateItems = storage.DeduplicateItems,
            Predicate = emittedPredicate,
            NormalizedPredicate = normalizedPredicate,
            IncludedColumns = NormalizeIncludedColumns(included, parts.OfType<PgKeyPart.Column>().Select(column => column.Name), name, source)
        };
        return new PgIndex(definition)
        {
            Name = name,
            Only = pgOptions?.Only == true
        };
    }

    internal (Expression? Printable, Expression? Comparable) NormalizePredicate(Expression? predicate)
    {
        return predicate == null
            ? (null, null)
            : (_sqlNormalizer.NormalizeExpressionNoFlatten(predicate), _sqlNormalizer.NormalizeExpression(predicate));
    }

    internal static void RejectNonPostgresIndexOptions(Comment? comment, SourceRef? source, IndexMethod? method = null,
        IndexOrganization? organization = null, SqlValueList<StatementIndexOption>? options = null,
        IndexStorageLocation? storageLocation = null)
    {
        string? clause = comment != null ? "inline COMMENT"
            : method is IndexMethod.BuiltIn builtIn && builtIn.Method != BuiltInIndexMethod.Btree
                ? $"USING {builtIn.Method} on PRIMARY KEY or UNIQUE"
                : organization?.ToString() ?? (options is { Count: > 0 }
                    ? options[0].ToSql()
                    : storageLocation?.ToSql());

        if (clause != null)
        {
            throw new SqlSyntaxException.UnsupportedDialectClause(SqlDialect.Postgres, clause, source);
        }
    }

    internal static void ValidateIncludedColumnMethod(IndexMethod method, IncludedColumns? includedColumns, SourceRef? source)
    {
        if (includedColumns != null && !IndexMethod.IsBtree(method) && method is IndexMethod.BuiltIn builtIn
            && builtIn.Method != BuiltInIndexMethod.Gist && builtIn.Method != BuiltInIndexMethod.SpGist)
        {
            throw new SqlSyntaxException.UnsupportedDialectClause(SqlDialect.Postgres, $"INCLUDE with {method.ToSql()} indexes", source);
        }
    }

    internal IncludedColumns? NormalizeIncludedColumns(IncludedColumns? includedColumns, IEnumerable<Identifier> keyColumns,
        Identifier indexName, SourceRef? source)
    {
        if (includedColumns == null)
        {
            return null;
        }
        if (includedColumns.Columns.Count == 0)
        {
            throw new SqlSyntaxException.EmptyIndexColumnList("An index INCLUDE clause", source);
        }
        var seen = keyColumns.Select(column => column.Name).ToHashSet();
        SqlValueList<Identifier> normalized = [];
        foreach (Identifier column in includedColumns.Columns)
        {
            Identifier actual = _componentNormalizer.NormalizeSingleIdentifier(column);
            if (!seen.Add(actual.Name))
            {
                throw new SqlSyntaxException.SpecifiedMoreThanOnce(actual.Name, "index", indexName, source);
            }
            normalized.Add(actual);
        }
        return new IncludedColumns(normalized);
    }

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
                throw new SqlSyntaxException.UnsupportedDialectClause(SqlDialect.Postgres, "index column prefix lengths", sourceRef);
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
                throw new SqlSyntaxException.UnsupportedDialectClause(SqlDialect.Postgres, $"operator class parameter {parameter.ToSql()}", sourceRef);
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
                _ => throw new SqlSyntaxException.UnsupportedDialectClause(SqlDialect.Postgres, $"{owner} option {parameter.ToSql()}", sourceRef)
            };
        }
        return index;
    }

    internal static PgBackingIndex NormalizeStorage(PgBackingIndex storage, IndexMethod method, SourceRef? source,
        bool preserveExplicitDefaults)
    {
        uint? fillFactor = GetFillFactor(method, storage.FillFactor, source);
        if (method is IndexMethod.BuiltIn known
            && (storage.Buffering != null && known.Method != BuiltInIndexMethod.Gist
                || storage.DeduplicateItems != null && known.Method != BuiltInIndexMethod.Btree))
        {
            throw new SqlSyntaxException.UnsupportedDialectClause(SqlDialect.Postgres, $"storage parameters for {method.ToSql()} indexes", source);
        }
        return preserveExplicitDefaults ? storage : storage with
        {
            FillFactor = fillFactor,
            // Built-in methods other than GiST rejected buffering above.
            Buffering = storage.Buffering == PgIndexBufferingMode.Auto && method is IndexMethod.BuiltIn ? null : storage.Buffering,
            DeduplicateItems = storage.DeduplicateItems == true && IndexMethod.IsBtree(method) ? null : storage.DeduplicateItems
        };
    }

    public static uint? GetFillFactor(IndexMethod method, uint? givenFillFactor, SourceRef? sourceRef)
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
            throw new SqlSyntaxException.UnsupportedDialectClause(SqlDialect.Postgres, $"index fillfactor {givenFillFactor} (expected 10-100)", sourceRef);
        }

        if (method is IndexMethod.BuiltIn && defaultFillFactor == null)
        {
            throw new SqlSyntaxException.UnsupportedDialectClause(SqlDialect.Postgres, $"storage parameters for {method.ToSql()} indexes", sourceRef);
        }

        return givenFillFactor;
    }
}
