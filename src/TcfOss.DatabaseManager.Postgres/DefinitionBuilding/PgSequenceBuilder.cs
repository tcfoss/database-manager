using System.Text.RegularExpressions;
using TcfOss.DatabaseManager.Core;
using TcfOss.DatabaseManager.Core.Common;
using TcfOss.DatabaseManager.Core.Configuration.Attributes;
using TcfOss.DatabaseManager.Core.DatabaseObjects.Attributes;
using TcfOss.DatabaseManager.Core.DefinitionBuilding;
using TcfOss.DatabaseManager.Core.Errors;
using TcfOss.DatabaseManager.Core.Expressions;
using TcfOss.DatabaseManager.Core.Expressions.Components;
using TcfOss.DatabaseManager.Core.IO;
using TcfOss.DatabaseManager.Core.StatementAnalysis;
using TcfOss.DatabaseManager.Core.Statements;
using TcfOss.DatabaseManager.Core.Statements.Attributes;
using TcfOss.DatabaseManager.Core.Statements.Components;
using TcfOss.DatabaseManager.Core.Statements.LabelAttributes;
using TcfOss.DatabaseManager.Postgres.Configuration;
using TcfOss.DatabaseManager.Postgres.DatabaseObjects;
using TcfOss.DatabaseManager.Postgres.DatabaseObjects.Components;

namespace TcfOss.DatabaseManager.Postgres.DefinitionBuilding;

internal sealed partial class PgSequenceBuilder(PgConfig config, INormalizeComponents normalizer,
    DatabaseObjectDict<PgTable> tables, SourceManager sourceManager)
{
    private readonly PgConfig _config = config;
    private readonly INormalizeComponents _normalizer = normalizer;
    private readonly DatabaseObjectDict<PgTable> _tables = tables;
    private readonly SourceManager _sourceManager = sourceManager;

    public PgSequence Build(Declaration<CreateSequence> declaration)
    {
        (ObjectIdentifier name, CreateSequence statement, SourceRef source) = declaration;

        var seen = new BuilderDuplicateGuard("sequence", name);

        PgSequenceDataType type = PgSequenceDataType.BigInt;
        long? start = null;
        long increment = 1;
        long? minimum = null;
        long? maximum = null;
        long cache = 1;
        bool cycle = false;
        ColumnIdentifier? owner = null;

        foreach (PgStatementSequenceOption option in statement.Options)
        {
            seen.AddGuarded(option, source);
            switch (option)
            {
                case PgStatementSequenceOption.DataType dataType:
                    type = dataType.Type;
                    break;
                case PgStatementSequenceOption.Start value:
                    start = value.Value;
                    break;
                case PgStatementSequenceOption.Increment value:
                    increment = value.Value;
                    break;
                case PgStatementSequenceOption.MinValue value:
                    minimum = value.Value;
                    break;
                case PgStatementSequenceOption.MaxValue value:
                    maximum = value.Value;
                    break;
                case PgStatementSequenceOption.Cache value:
                    cache = value.Value;
                    break;
                case PgStatementSequenceOption.Cycle value:
                    cycle = value.Enabled;
                    break;
                case PgStatementSequenceOption.OwnedBy ownedBy:
                    owner = ownedBy.Column == null ? null : ResolveOwner(ownedBy.Column, name, source);
                    break;
                default:
                    throw new SqlSyntaxException.UnsupportedDialectClause(SqlDialect.Postgres, $"CREATE SEQUENCE option {option.DuplicateCheckKey}", source);
            }
        }

        (long typeMin, long typeMax) = type.Kind switch
        {
            PgSequenceDataType.ValueKind.SmallInt => (short.MinValue, short.MaxValue),
            PgSequenceDataType.ValueKind.Integer => (int.MinValue, int.MaxValue),
            PgSequenceDataType.ValueKind.BigInt => (long.MinValue, long.MaxValue),
            _ => throw new DefensiveGuardException("sequence data type", type.ToString(), "PgSequenceDataType only defines SMALLINT, INTEGER, and BIGINT.")
        };
        (long min, long max, long first) = ResolveBounds(typeMin, typeMax, increment, minimum, maximum, start, cache, "sequence", source);
        return new PgSequence(name, type, first, increment, min, max, cache, cycle) { OwnedBy = owner, Unlogged = statement.Unlogged };
    }

    public void BindDefaults(DatabaseObjectDict<PgSequence> sequences)
    {
        var names = sequences.ToDictionary(entry => entry.Key, entry => entry.Value.Name);
        foreach (PgTable table in _tables.Values.Where(table => table.PartitionOf == null))
        {
            foreach (PgColumn column in table.Columns)
            {
                if (column.Identity?.BackingSequence.Name is { } name)
                {
                    names.Add(ObjectHandle.Create(name, _config.NameHandling), name);
                }
            }
        }

        foreach ((ObjectHandle handle, PgTable table) in _tables.ToArray())
        {
            SourceRef? source = _sourceManager.GetSourceRef(handle);
            SqlValueList<PgColumn> columns = table.Columns.Map(column => BindDefault(column, table.Name.Schema, names, source));
            _tables[handle] = table with { Columns = columns };
        }
    }

    private PgColumn BindDefault(PgColumn column, SchemaIdentifier schema, Dictionary<ObjectHandle, ObjectIdentifier> sequences, SourceRef? source)
    {
        if (column.Default is not ColumnOption.ColumnDefault.DefaultExpression
            {
                Expression: FunctionCall
                {
                    Over: null, WithinGroup: null, Filter: null,
                    Arguments: FunctionArguments.List
                    {
                        DuplicateTreatment: null, Clauses: null,
                        Arguments: [FunctionArgument.Unnamed { Argument: FunctionArgumentExpression.FunctionExpression argument }]
                    }
                } call
            } defaultExpression || !IsCatalogName(call.Name, "nextval"))
        {
            return column;
        }
        Expression expression = argument.Expression;
        if (expression is Cast { DataType: DataTypeReference.Named type } cast && IsCatalogName(type.Name, "regclass"))
        {
            expression = cast.Expression;
        }
        if (expression is not LiteralValue { Value: Value.SingleQuotedString literal })
        {
            return column;
        }
        string text = literal.GetDecodedText();
        Match match = SequenceNamePattern().Match(text);
        if (!match.Success)
        {
            return column;
        }
        var reference = new ObjectName([.. match.Groups["part"].Captures.Select(part => part.Value[0] == '"'
            ? new Identifier(part.Value[1..^1].Replace("\"\"", "\"", StringComparison.Ordinal), QuoteStyle.Ansi)
            : new Identifier(part.Value))]);
        foreach (ObjectHandle candidate in _config.GetCandidateHandles(reference, schema))
        {
            if (sequences.TryGetValue(candidate, out ObjectIdentifier? name))
            {
                return column with
                {
                    DefaultSequence = name,
                    Default = defaultExpression with
                    {
                        NormalizedExpression = new FunctionCall(new ObjectName([new Identifier("pg_catalog"), new Identifier("nextval")]))
                        {
                            Arguments = new FunctionArguments.List(
                            [
                                new FunctionArgument.Unnamed(new FunctionArgumentExpression.FunctionExpression(
                                    new LiteralValue(Value.SingleQuotedString.FromDecoded(name.ToObjectName(2).ToSql()))))
                            ])
                        }
                    }
                };
            }
            if (_sourceManager.GetSourceRef(candidate) != null)
            {
                break;
            }
        }
        throw new SqlSyntaxException.SelectIdentifierNotFound(reference.ToSql(), source);
    }

    private bool IsCatalogName(ObjectName name, string expected)
    {
        ObjectName normalized = _normalizer.NormalizeObjectName(name);
        return normalized.Values switch
        {
            [{ Name: "pg_catalog" }, Identifier item] => item.Name == expected,
            [Identifier item] => item.Name == expected
                && _normalizer.NormalizeSingleIdentifier(_config.SearchPath[0]).Name == "pg_catalog",
            _ => false
        };
    }

    [GeneratedRegex("""\A\s*(?<part>"(?:[^"\x00]|"")+"|[a-zA-Z_\u0080-\uffff][a-zA-Z0-9_$\u0080-\uffff]*)(?:\s*\.\s*(?<part>"(?:[^"\x00]|"")+"|[a-zA-Z_\u0080-\uffff][a-zA-Z0-9_$\u0080-\uffff]*)){0,2}\s*\z""",
        RegexOptions.ExplicitCapture)]
    private static partial Regex SequenceNamePattern();

    private ColumnIdentifier ResolveOwner(ObjectName reference, ObjectIdentifier sequence, SourceRef source)
    {
        if (reference.Values.Count is < 2 or > 4)
        {
            throw new SqlSyntaxException.UnsupportedDialectClause(SqlDialect.Postgres, $"sequence OWNED BY target {reference}", source);
        }
        var relation = new ObjectName([.. reference.Values[..^1]]);
        foreach (ObjectHandle candidate in _config.GetCandidateHandles(relation, sequence.Schema))
        {
            if (!_tables.TryGetValue(candidate, out PgTable? table))
            {
                if (_sourceManager.GetSourceRef(candidate) != null)
                {
                    break;
                }
                continue;
            }
            Handle columnName = Handle.Create(reference.Values[^1], _config.NameHandling);
            PgColumn column = table.Columns.FirstOrDefault(column => Handle.Create(column.Name, _config.NameHandling) == columnName)
                ?? throw new SqlSyntaxException.TypeOfColumnNotFound(reference, table.Name, source);
            if (sequence.Schema != table.Name.Schema)
            {
                throw new SqlSyntaxException.UnsupportedDialectClause(SqlDialect.Postgres, "sequence OWNED BY a table in a different schema", source);
            }
            return column.Name;
        }
        throw new SqlSyntaxException.TypeOfRelationNotFound(relation, sourceRef: source);
    }

    public static (long Min, long Max, long Start) ResolveBounds(long typeMin, long typeMax, long increment,
        long? minimum, long? maximum, long? start, long cache, string kind, SourceRef? source)
    {
        if (increment == 0)
        {
            throw new SqlSyntaxException.UnsupportedDialectClause(SqlDialect.Postgres, $"zero {kind} increment", source);
        }
        if (cache <= 0)
        {
            throw new SqlSyntaxException.UnsupportedDialectClause(SqlDialect.Postgres, $"nonpositive {kind} cache", source);
        }

        long min = minimum ?? (increment > 0 ? 1 : typeMin);
        long max = maximum ?? (increment > 0 ? typeMax : -1);

        if (min < typeMin || min > typeMax || max < typeMin || max > typeMax)
        {
            throw new SqlSyntaxException.UnsupportedDialectClause(SqlDialect.Postgres, $"{kind} bounds outside the integer type range", source);
        }
        if (min >= max)
        {
            throw new SqlSyntaxException.UnsupportedDialectClause(SqlDialect.Postgres, $"{kind} MINVALUE not less than MAXVALUE", source);
        }

        long first = start ?? (increment > 0 ? min : max);
        if (first < min || first > max)
        {
            throw new SqlSyntaxException.UnsupportedDialectClause(SqlDialect.Postgres, $"{kind} start outside its bounds", source);
        }

        return (min, max, first);
    }
}
