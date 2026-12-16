using System.Globalization;
using TcfOss.DatabaseManager.Core;
using TcfOss.DatabaseManager.Core.BuiltIn;
using TcfOss.DatabaseManager.Core.Common;
using TcfOss.DatabaseManager.Core.DatabaseObjects.Attributes;
using TcfOss.DatabaseManager.Core.DatabaseObjects.Components;
using TcfOss.DatabaseManager.Core.Expressions;
using TcfOss.DatabaseManager.Core.Expressions.Components;
using TcfOss.DatabaseManager.Core.StatementAnalysis;
using TcfOss.DatabaseManager.Postgres.BuiltIn;
using TcfOss.DatabaseManager.Postgres.DatabaseObjects;
using TcfOss.DatabaseManager.Postgres.DatabaseObjects.Components;
using UnaryOperator = TcfOss.DatabaseManager.Core.Expressions.UnaryOperator;

namespace TcfOss.DatabaseManager.Postgres.DefinitionBuilding;

/// <summary>
/// Narrows declared routine overloads by a call's arguments, following PostgreSQL's candidate selection
/// (<c>FuncnameGetCandidates</c> and <c>MatchNamedCall</c>). Exact argument types select an overload only when every
/// argument's type is statically known; implicit coercions are not modeled.
/// </summary>
internal static class PgRoutineCallResolver
{
    private sealed record CallArgument(Expression Value, string? Name);

    public static RoutineCallSelection SelectCandidates(PgDefinition definition, IReadOnlyList<ObjectHandle> overloads,
        FunctionArguments arguments, bool procedureCall, ReferencedItemsManager context)
    {
        if (ReadArguments(arguments, context.NameHandling, out bool variadicMarker) is not { } callArguments)
        {
            return RoutineCallSelection.FromCandidates(overloads);
        }

        List<(ObjectHandle Handle, List<DataType> ParameterTypes)> candidates = [];
        foreach (ObjectHandle overload in overloads)
        {
            SqlValueList<RoutineParameter.Postgres>? parameters = definition.Functions.GetValueOrDefault(overload)?.Parameters
                ?? definition.Procedures.GetValueOrDefault(overload)?.Parameters;
            if (parameters != null
                && MatchParameters(callArguments, variadicMarker, parameters, procedureCall, context.NameHandling) is { } types)
            {
                candidates.Add((overload, types));
            }
        }

        List<ObjectHandle> handles = [.. candidates.Select(candidate => candidate.Handle)];
        if (candidates.Count == 0 || GetArgumentTypes(callArguments, definition, context) is not { } argumentTypes)
        {
            return RoutineCallSelection.FromCandidates(handles);
        }

        // Implicit coercions are not modeled, so a known signature binds only to an exact match. A sole candidate
        // with a different signature stays a candidate, but the call remains unresolved.
        List<ObjectHandle> exact = [.. candidates
            .Where(candidate => candidate.ParameterTypes.SequenceEqual(argumentTypes))
            .Select(candidate => candidate.Handle)];
        return new RoutineCallSelection(handles, exact.Count == 1 ? exact[0] : null);
    }

    /// <summary>
    /// Reads positional and named arguments. Returns null for calls whose candidates cannot be narrowed, such as
    /// aggregate calls with clauses or wildcard arguments.
    /// </summary>
    private static List<CallArgument>? ReadArguments(FunctionArguments arguments, NameHandling nameHandling,
        out bool variadicMarker)
    {
        variadicMarker = false;
        if (arguments is not FunctionArguments.List { DuplicateTreatment: null, Clauses: null } list)
        {
            return null;
        }

        List<CallArgument> result = [];
        SqlValueList<FunctionArgument> items = list.Arguments ?? [];
        for (int i = 0; i < items.Count; i++)
        {
            FunctionArgument argument = items[i];
            if (argument is FunctionArgument.Variadic variadic)
            {
                if (i != items.Count - 1)
                {
                    return null;
                }
                variadicMarker = true;
                argument = variadic.Argument;
            }

            (Identifier? name, FunctionArgumentExpression? value) = argument switch
            {
                FunctionArgument.Named named => (named.Name, named.Argument),
                FunctionArgument.Unnamed unnamed => ((Identifier?)null, unnamed.Argument),
                FunctionArgument.Variadic => (null, null)
            };
            // PostgreSQL requires positional arguments to precede named ones.
            if (value is not FunctionArgumentExpression.FunctionExpression expression
                || (name == null && result is [.., { Name: not null }]))
            {
                return null;
            }
            result.Add(new CallArgument(expression.Expression, name == null ? null : Handle.GetNamePart(name, nameHandling)));
        }
        return result;
    }

    /// <summary>
    /// Returns the normalized parameter type each argument binds to, or null when the overload cannot accept the call.
    /// </summary>
    private static List<DataType>? MatchParameters(List<CallArgument> arguments, bool variadicMarker,
        SqlValueList<RoutineParameter.Postgres> parameters, bool procedureCall, NameHandling nameHandling)
    {
        // CALL supplies arguments for OUT parameters too.
        List<RoutineParameter.Postgres> declared = [.. parameters.Where(parameter =>
            procedureCall || parameter.Direction != RoutineParameterDirection.Out)];
        int requiredCount = declared.Count - declared.Count(parameter => parameter.DefaultExpression != null);
        bool isVariadic = declared is [.., { Direction.Kind: RoutineParameterDirection.ValueKind.Variadic }];
        int count = arguments.Count;
        if (count < requiredCount)
        {
            return null;
        }

        int firstNamed = arguments.FindIndex(argument => argument.Name != null);
        if (firstNamed >= 0)
        {
            // Expanded variadic arguments have no names to match.
            if ((isVariadic && !variadicMarker) || count > declared.Count)
            {
                return null;
            }
            return MatchNamedParameters(arguments, firstNamed, declared, requiredCount, nameHandling);
        }

        bool expandVariadic = isVariadic && !variadicMarker && count >= declared.Count;
        if (count > declared.Count && !expandVariadic)
        {
            return null;
        }
        return [.. arguments.Select((_, index) => PgRoutineIdentityBuilder.NormalizeIdentityType(
            expandVariadic && index >= declared.Count - 1
                ? GetVariadicElementType(declared[^1])
                : declared[index].DataType))];
    }

    private static List<DataType>? MatchNamedParameters(List<CallArgument> arguments, int firstNamed,
        List<RoutineParameter.Postgres> declared, int requiredCount, NameHandling nameHandling)
    {
        bool[] given = new bool[declared.Count];
        List<DataType> types = [];
        for (int i = 0; i < arguments.Count; i++)
        {
            int index = i < firstNamed ? i : declared.FindIndex(parameter =>
                parameter.ParameterName is { } name && Handle.GetNamePart(name, nameHandling) == arguments[i].Name);
            if (index < 0 || given[index])
            {
                return null;
            }
            given[index] = true;
            types.Add(PgRoutineIdentityBuilder.NormalizeIdentityType(declared[index].DataType));
        }
        return given.Take(requiredCount).All(supplied => supplied) ? types : null;
    }

    private static DataType GetVariadicElementType(RoutineParameter.Postgres parameter)
    {
        return parameter.VariadicElementType ?? (parameter.DataType as PgDataType.Array)?.ElementType ?? parameter.DataType;
    }

    private static List<DataType>? GetArgumentTypes(List<CallArgument> arguments, PgDefinition definition,
        ReferencedItemsManager context)
    {
        List<DataType> types = [with(arguments.Count)];
        foreach (CallArgument argument in arguments)
        {
            if (GetStaticType(argument.Value, definition, context) is not { } type)
            {
                return null;
            }
            types.Add(PgRoutineIdentityBuilder.NormalizeIdentityType(type));
        }
        return types;
    }

    /// <summary>
    /// Returns the type PostgreSQL assigns an argument before coercion. String literals and NULL have type
    /// <c>unknown</c>, and other expressions are not typed here, so they return null.
    /// </summary>
    private static DataType? GetStaticType(Expression expression, PgDefinition definition, ReferencedItemsManager context)
    {
        return expression switch
        {
            Nested nested => GetStaticType(nested.Expression, definition, context),
            LiteralValue { Value: Value.Boolean } => new DataType.Boolean(),
            LiteralValue { Value: Value.Number number } => GetNumericLiteralType(number, negated: false),
            // The grammar folds negation into numeric constants.
            UnaryOperator { Expression: LiteralValue { Value: Value.Number number } } unary
                when unary.Operator == Core.BuiltIn.UnaryOperator.Minus => GetNumericLiteralType(number, negated: true),
            Cast cast => ResolveCastType(cast.DataType, definition, context),
            TypedString typed => typed.DataType,
            _ => null
        };
    }

    private static DataType? GetNumericLiteralType(Value.Number number, bool negated)
    {
        if (number.IsLong)
        {
            return null;
        }

        string text = number.Value;
        bool radixPrefixed = text.Length > 1 && text[0] == '0' && char.ToLowerInvariant(text[1]) is 'x' or 'o' or 'b';
        if (!radixPrefixed && text.AsSpan().IndexOfAny('.', 'e', 'E') >= 0)
        {
            return new PgDataType.PgNumeric();
        }

        string digits = negated ? "-" + number.DecimalText : number.DecimalText;
        if (int.TryParse(digits, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out _))
        {
            return new DataType.Int();
        }
        if (long.TryParse(digits, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out _))
        {
            return new DataType.BigInt();
        }
        return new PgDataType.PgNumeric();
    }

    private static DataType? ResolveCastType(DataTypeReference reference, PgDefinition definition, ReferencedItemsManager context)
    {
        return reference switch
        {
            DataTypeReference.BuiltIn builtIn => builtIn.DataType,
            DataTypeReference.Array array => ResolveCastType(array.GetBaseDataType(), definition, context) is { } element
                ? new PgDataType.Array(element)
                : null,
            DataTypeReference.Named named => ResolveNamedType(named.Name, definition, context),
            _ => null
        };
    }

    private static DataType? ResolveNamedType(ObjectName name, PgDefinition definition, ReferencedItemsManager context)
    {
        foreach (ObjectHandle candidate in context.GetCandidateHandles(name.Values))
        {
            if (definition.TypeIdentities.TryGetValue(candidate with { NameScope = PgNameScopes.Type }, out PgTypeIdentity? identity))
            {
                return identity.DataType;
            }
            if (candidate.Schema == "pg_catalog" && PgBuiltInTypes.IsCatalogTypeName(candidate.Name))
            {
                return PgBuiltInTypes.ByCatalogName.GetValueOrDefault(candidate.Name);
            }
        }
        return null;
    }
}
