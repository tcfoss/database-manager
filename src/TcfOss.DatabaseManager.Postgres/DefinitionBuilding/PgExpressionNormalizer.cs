using System.Globalization;
using System.Numerics;
using TcfOss.DatabaseManager.Core.BuiltIn;
using TcfOss.DatabaseManager.Core.Common;
using TcfOss.DatabaseManager.Core.Configuration;
using TcfOss.DatabaseManager.Core.Expressions;
using TcfOss.DatabaseManager.Core.StatementAnalysis;
using TcfOss.DatabaseManager.Postgres.BuiltIn;

namespace TcfOss.DatabaseManager.Postgres.DefinitionBuilding;

public class PgExpressionNormalizer(ConfigBase config, ComponentNormalizer componentNormalizer)
    : Normalizer(config, componentNormalizer)
{
    protected override bool ResolveOrderByOutputNames => true;

    public Expression NormalizeRoutineDefault(Expression expression, DataType parameterType)
    {
        Expression normalized = NormalizeExpression(expression);
        // Match ordinary text literals without assuming a standard_conforming_strings setting.
        if (parameterType is DataType.Text
            && normalized is LiteralValue { Value: Value.DollarQuotedString text } literal
            && !text.Value.Contains('\\'))
        {
            return literal with { Value = Value.SingleQuotedString.FromDecoded(text.Value) };
        }
        return normalized;
    }

    protected override INormalizeSql ConstructNewNormalizer()
    {
        return new PgExpressionNormalizer(Config, ComponentNormalizer);
    }

    protected override Expression NormalizeCast(Cast cast, bool inSelect = false, bool flatten = false)
    {
        Cast normalized = (Cast)base.NormalizeCast(cast, inSelect, flatten);
        if (!flatten)
        {
            return normalized;
        }

        if (normalized.Expression is not LiteralValue literal)
        {
            return normalized;
        }

        if (normalized.DataType is DataTypeReference.Named named
            && IsBuiltinRegconfigType(named.Name)
            && literal.Value is Value.SingleQuotedString regconfigName)
        {
            return new LiteralValue(Value.SingleQuotedString.FromDecoded(regconfigName.GetDecodedText()));
        }

        if (normalized.DataType is not DataTypeReference.BuiltIn { DataType: var dataType })
        {
            return normalized;
        }

        if (literal.Value is Value.Null
            && dataType is not PgDataType.Custom
            && dataType is not PgDataType.Array)
        {
            return new LiteralValue(new Value.Null());
        }

        if (literal.Value is not Value.SingleQuotedString stringLiteral)
        {
            return normalized;
        }

        string value = stringLiteral.GetDecodedText();
        return dataType switch
        {
            DataType.Boolean when TryParseBoolean(value, out bool boolean) =>
                new LiteralValue(new Value.Boolean(boolean)),
            PgDataType.PgSmallInt when short.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out short shortValue) =>
                Number(shortValue),
            DataType.Int when int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int intValue) =>
                Number(intValue),
            DataType.BigInt when long.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out long longValue) =>
                Number(longValue),
            DataType.Text or PgDataType.PgVarchar { Length: null }
                or PgDataType.PgBpchar { Length: null } =>
                new LiteralValue(Value.SingleQuotedString.FromDecoded(value)),
            PgDataType.PgBpchar { Length: uint bpcharLength } when bpcharLength == (uint)value.Length =>
                new LiteralValue(Value.SingleQuotedString.FromDecoded(value)),
            PgDataType.PgChar { Length: null or 1 } when value.Length == 1 =>
                new LiteralValue(Value.SingleQuotedString.FromDecoded(value)),
            PgDataType.PgDate or PgDataType.PgTime or PgDataType.PgTimestamp =>
                new TypedString(value, dataType),
            PgDataType.PgInterval =>
                new PgIntervalLiteral(stringLiteral),
            _ => normalized
        };

        static Expression Number<T>(T number) where T : IFormattable
        {
            string value = number.ToString(null, CultureInfo.InvariantCulture);
            if (value.StartsWith('-', StringComparison.Ordinal))
            {
                string magnitude = BigInteger.Abs(BigInteger.Parse(value, CultureInfo.InvariantCulture))
                    .ToString(CultureInfo.InvariantCulture);
                return new Core.Expressions.UnaryOperator(
                    new LiteralValue(new Value.Number(magnitude, IsLong: false)),
                    Core.BuiltIn.UnaryOperator.Minus);
            }
            return new LiteralValue(new Value.Number(value, IsLong: false));
        }
    }

    protected override FunctionCall NormalizeFunctionCall(FunctionCall functionCall, bool inSelect = false, bool flatten = false)
    {
        FunctionCall normalized = base.NormalizeFunctionCall(functionCall, inSelect, flatten);
        if (!flatten)
        {
            return normalized;
        }
        ObjectName name = ComponentNormalizer.NormalizeObjectName(functionCall.Name);
        if (functionCall.Name.Values.Count == 1 && PgFunctionNameProvider.IsKeywordFunction(name.Values[0].Name))
        {
            name = new ObjectName(name.Values[0] with
            {
                QuoteStyle = functionCall.Name.Values[0].QuoteStyle == QuoteStyle.None ? QuoteStyle.None : QuoteStyle.Ansi
            });
        }
        return normalized with
        {
            Name = name
        };
    }

    private static bool TryParseBoolean(string value, out bool result)
    {
        switch (value.Trim().ToLowerInvariant())
        {
            case "true" or "t" or "yes" or "y" or "on" or "1":
                result = true;
                return true;
            case "false" or "f" or "no" or "n" or "off" or "0":
                result = false;
                return true;
            default:
                result = false;
                return false;
        }
    }

    private static bool IsBuiltinRegconfigType(ObjectName name)
    {
        return name.Values switch
        {
            [Identifier { Name: "regconfig", QuoteStyle: QuoteStyle.None }] => true,
            [Identifier { Name: "pg_catalog", QuoteStyle: QuoteStyle.None }, Identifier { Name: "regconfig", QuoteStyle: QuoteStyle.None }] => true,
            _ => false
        };
    }
}
