using System.Globalization;
using TcfOss.DatabaseManager.Core;
using TcfOss.DatabaseManager.Core.BuiltIn;
using TcfOss.DatabaseManager.Core.Common;
using TcfOss.DatabaseManager.Core.DatabaseObjects.Attributes;
using TcfOss.DatabaseManager.Core.DatabaseObjects.Components;
using TcfOss.DatabaseManager.Core.Errors;
using TcfOss.DatabaseManager.Core.Expressions;
using TcfOss.DatabaseManager.Core.Expressions.Components;
using TcfOss.DatabaseManager.Postgres.BuiltIn;
using TcfOss.DatabaseManager.Postgres.Configuration;
using TcfOss.DatabaseManager.Postgres.DatabaseObjects;
using TcfOss.DatabaseManager.Postgres.DatabaseObjects.Components;
using TcfOss.DataStructures.ValueCollections;
using UnaryOperator = TcfOss.DatabaseManager.Core.Expressions.UnaryOperator;

namespace TcfOss.DatabaseManager.Postgres.DefinitionBuilding;

internal sealed class PgTableFinalizer(
    PgConfig config,
    PgTypeDefaultsResolver typeDefaultResolver,
    DatabaseObjectDict<PgStoredFunction> functions,
    DatabaseObjectDict<PgStoredProcedure> procedures,
    DatabaseObjectDict<PgCustomType> types,
    PgExpressionNormalizer normalizer)
{
    private readonly PgConfig _config = config;
    private readonly PgTypeDefaultsResolver _typeDefaultResolver = typeDefaultResolver;
    private readonly DatabaseObjectDict<PgStoredFunction> _functions = functions;
    private readonly DatabaseObjectDict<PgStoredProcedure> _procedures = procedures;
    private readonly PgOperatorClassResolver _operatorClassResolver = new(config, types);
    private readonly PgExpressionNormalizer _normalizer = normalizer;

    public void FinalizeTables(DatabaseObjectDict<PgTable> tables)
    {
        foreach (ObjectHandle handle in tables.Keys)
        {
            PgTable table = tables[handle];
            if (table.PartitionBy is { } partitioning)
            {
                table = table with
                {
                    PartitionBy = partitioning with { KeyBindings = partitioning.Keys.Map(key => BindKey(key, table, partitioning.Strategy)) }
                };
            }
            if (table.Exclusions.Count != 0)
            {
                table = table with
                {
                    Exclusions = table.Exclusions.Map(exclusion => exclusion with
                    {
                        Elements = exclusion.Elements.Map(element => BindExclusionElement(element, exclusion.Method, table))
                    })
                };
            }
            tables[handle] = table;
        }
        foreach (ObjectHandle handle in tables.Keys)
        {
            PgTable table = tables[handle];
            if (table.PartitionOf is { } partition)
            {
                PgPartitioning parent = tables[ObjectHandle.Create(partition.Parent, _config.NameHandling)].PartitionBy!;
                tables[handle] = table with { PartitionOf = partition with { Bound = NormalizeBounds(partition.Bound, parent) } };
            }
        }
    }

    private PgPartitioning.KeyBinding? BindKey(PgPartitionKey key, PgTable table, PgPartitionStrategy strategy)
    {
        if (BindExpression(key.Expression, table) is not { } result)
        {
            return null;
        }

        ObjectName? opClass = _operatorClassResolver.Resolve(strategy == PgPartitionStrategy.Hash ? "hash" : "btree",
            result.Type, key.OperatorClass);
        return new PgPartitioning.KeyBinding(result.Type, result.Collation, opClass);
    }

    private PgTableConstraint.Exclusion.Element BindExclusionElement(PgTableConstraint.Exclusion.Element element,
        IndexMethod method, PgTable table)
    {
        DataType? type = element.Key switch
        {
            PgKeyPart.Column column => BindExclusionColumn(column.Name, table),
            PgKeyPart.IndexExpression expression => BindExpression(expression.Expression, table)?.Type,
            _ => throw new DefensiveGuardException(true, "exclusion key part", element.Key.GetType())
        };
        if (type == null)
        {
            return element;
        }

        string methodName = method switch
        {
            IndexMethod.BuiltIn builtIn => builtIn.Method.ToString().ToLowerInvariant(),
            IndexMethod.Custom custom => custom.Method.Name,
            _ => throw new DefensiveGuardException(true, "exclusion index method", method.GetType())
        };
        return element with
        {
            ResolvedOperatorClass = _operatorClassResolver.Resolve(methodName, type, element.Key.OperatorClass?.Name),
            ResolvedOperator = _operatorClassResolver.ResolveOperator(type, element.Operator)
        };
    }

    private (DataType Type, ObjectName? Collation)? BindExpression(Expression expression, PgTable table)
    {
        return expression switch
        {
            Nested nested => BindExpression(nested.Expression, table),
            Collate collate when BindExpression(collate.Expression, table) is { } binding => ((DataType Type, ObjectName? Collation)?)(binding.Type, _typeDefaultResolver.GetCollation(binding.Type, collate.Collation)),
            SingleIdentifier identifier => BindColumn(identifier.Identifier, table),
            CompoundIdentifier identifier => BindColumn(identifier.Identifiers[^1], table),// The hierarchy resolver has already checked that qualified keys refer to this row.
            FunctionCall
            {
                Over: null, WithinGroup: null, Filter: null,
                Arguments: FunctionArguments.List { DuplicateTreatment: null, Clauses: null } arguments
            } call => BindFunction(call.Name, arguments.Arguments, table),
            _ => null,
        };
    }

    private DataType BindExclusionColumn(Identifier name, PgTable table)
    {
        if (BindColumn(name, table) is not { } bound)
        {
            throw new DefensiveGuardException("exclusion key column", name.ToString(), "PgTableBuilder rejects unknown exclusion columns before finalization.");
        }
        return bound.Type;
    }

    private (DataType Type, ObjectName? Collation)? BindColumn(Identifier name, PgTable table)
    {
        string normalized = Handle.GetNamePart(name, _config.NameHandling);
        PgColumn? column = table.Columns.FirstOrDefault(column => column.Name.Name == normalized);
        return column == null ? null : (column.DataType, column.Collation);
    }

    private (DataType Type, ObjectName? Collation)? BindFunction(ObjectName name, SqlValueList<FunctionArgument>? arguments, PgTable table)
    {
        if (name.Values.Count is < 1 or > 2 || name.Values.Count == 2
            && Handle.GetNamePart(name.Values[0], _config.NameHandling) == "pg_catalog")
        {
            return null;
        }

        var inputs = new List<DataType>();
        foreach (FunctionArgument argument in arguments ?? [])
        {
            if (argument is not FunctionArgument.Unnamed { Argument: FunctionArgumentExpression.FunctionExpression value }
                || BindExpression(value.Expression, table) is not { } binding)
            {
                return null;
            }
            inputs.Add(binding.Type);
        }

        ValueArray<string> signature = PgRoutineIdentityBuilder.GetSignature(inputs);

        foreach (ObjectHandle candidate in _config.GetCandidateHandles(name, table.Name.Schema))
        {
            // Without a built-in routine catalog, an unqualified call is only safe before pg_catalog.
            if (candidate.Schema == "pg_catalog")
            {
                break;
            }

            ObjectHandle handle = candidate with { Parameters = signature };
            if (_procedures.ContainsKey(handle))
            {
                return null;
            }

            if (_functions.Any(entry => (entry.Key with { Parameters = null }) == candidate
                && entry.Value.Parameters.Any(parameter => parameter.DefaultExpression != null
                    || parameter.Direction == RoutineParameterDirection.Variadic)))
            {
                return null;
            }

            if (_functions.TryGetValue(handle, out PgStoredFunction? function))
            {
                // Collatable function results can depend on argument collation derivation.
                return function.ReturnType is FunctionReturn.DataTypeReturn result && _typeDefaultResolver.GetCollation(result.DataType) == null
                    ? (result.DataType, null) : null;
            }
        }
        return null;
    }

    private PgPartitionBounds NormalizeBounds(PgPartitionBounds bound, PgPartitioning parent)
    {
        return bound switch
        {
            PgPartitionBounds.List list => list with
            {
                NormalizedValues = list.Values.Map(value => NormalizeBound(value, parent.KeyBindings[0]?.DataType))
            },
            PgPartitionBounds.Range range => range with { From = NormalizeRange(range.From), To = NormalizeRange(range.To) },
            _ => bound
        };

        SqlValueList<PgPartitionBounds.RangeValue> NormalizeRange(SqlValueList<PgPartitionBounds.RangeValue> values)
        {
            return [.. values.Select((value, index) => value is PgPartitionBounds.RangeValue.ExpressionValue expression
                ? expression with { NormalizedExpression = NormalizeBound(expression.Expression, parent.KeyBindings[index]?.DataType) }
                : value)];
        }
    }

    private Expression? NormalizeBound(Expression expression, DataType? type)
    {
        if (type == null)
        {
            return null;
        }

        if (expression is Cast { DataType: DataTypeReference.BuiltIn { DataType: var castTargetType } }
            && castTargetType != type)
        {
            return null;
        }

        Expression normalized = _normalizer.NormalizeExpression(expression);

        if (normalized is Cast { DataType: DataTypeReference.BuiltIn castType } cast && castType.DataType == type)
        {
            normalized = cast.Expression;
        }

        if (normalized is LiteralValue { Value: Value.Null })
        {
            return type is PgDataType.Custom ? null : normalized;
        }

        if (type is DataType.Text)
        {
            Expression textDefault = _normalizer.NormalizeRoutineDefault(normalized, type);
            return textDefault is LiteralValue { Value: Value.SingleQuotedString } ? textDefault : null;
        }

        if (type is DataType.Boolean && normalized is LiteralValue { Value: Value.Boolean })
        {
            return normalized;
        }

        string? text = normalized switch
        {
            LiteralValue { Value: Value.Number { IsLong: false } number } => number.DecimalText,
            LiteralValue { Value: Value.SingleQuotedString quoted } => quoted.GetDecodedText(),
            UnaryOperator { Expression: LiteralValue { Value: Value.Number { IsLong: false } number } } unary
                when unary.Operator == Core.BuiltIn.UnaryOperator.Plus || unary.Operator == Core.BuiltIn.UnaryOperator.Minus
                => unary.Operator + number.DecimalText,
            _ => null
        };

        if (!long.TryParse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out long integer))
        {
            return null;
        }

        return type switch
        {
            PgDataType.PgSmallInt when integer is >= short.MinValue and <= short.MaxValue => Integer(),
            DataType.Int when integer is >= int.MinValue and <= int.MaxValue => Integer(),
            DataType.BigInt => Integer(),
            _ => null
        };

        LiteralValue Integer()
        {
            return new LiteralValue(new Value.Number(integer.ToString(CultureInfo.InvariantCulture), false));
        }
    }
}
