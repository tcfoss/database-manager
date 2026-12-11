using TcfOss.DatabaseManager.Core.BuiltIn;
using TcfOss.DatabaseManager.Core.Common;
using TcfOss.DatabaseManager.Core.DatabaseObjects.Attributes;
using TcfOss.DatabaseManager.Core.Errors;
using TcfOss.DatabaseManager.Core.Expressions;
using TcfOss.DatabaseManager.Core.IO;
using TcfOss.DatabaseManager.Core.Lexing.Tokens;

namespace TcfOss.DatabaseManager.Core.Parsing;

public class DataTypeParser(ParserBase parser)
{
    protected static uint? ParseOptionalSimplePrecision(ParserState state, uint min = 0, uint max = uint.MaxValue, string label = "precision")
    {
        if (!state.ConsumeTokenIs<ParenOpen>())
        {
            return null;
        }

        uint precision = ValueParser.ParseBoundedUInt(state, min, max, false, label);
        state.ExpectRightParen();
        return precision;
    }

    protected static uint ParseSimplePrecision(ParserState state, uint min = 0, uint max = uint.MaxValue, string label = "precision")
    {
        state.ExpectLeftParen();
        uint value = ValueParser.ParseBoundedUInt(state, min, max, false, label);
        state.ExpectRightParen();
        return value;
    }

    public static uint? ParseIntervalPrecision(ParserState state)
    {
        return ParseOptionalSimplePrecision(state, max: 6);
    }

    public static PgIntervalQualifier? ParsePostgresIntervalQualifier(ParserState state)
    {
        DateTimeUnit? start = ParseOptionalIntervalField(state);
        if (start == null)
        {
            return null;
        }
        DateTimeUnit? end = null;
        if (state.ParseKeyword(Keyword.TO))
        {
            Token endToken = state.Peek();
            end = ParseOptionalIntervalField(state) ?? throw state.ExpectedException("interval field");
            bool valid = start == DateTimeUnit.Year && end == DateTimeUnit.Month
                || start.Order <= DateTimeUnit.Day.Order && end.Order < start.Order;
            if (!valid)
            {
                throw new ParseException.InvalidIntervalFieldRange(start.ToString(), end.ToString(), endToken.Location);
            }
        }
        Token precisionToken = state.Peek();
        uint? precision = ParseIntervalPrecision(state);
        if (precision != null && (end ?? start) != DateTimeUnit.Second)
        {
            throw new ParseException.IntervalPrecisionRequiresSecond(precisionToken.Location);
        }
        return new PgIntervalQualifier(start, end, precision);
    }

    private static DateTimeUnit? ParseOptionalIntervalField(ParserState state)
    {
        if (state.Peek() is Word word
            && DateTimeUnit.TryParse(word.Keyword.ToString(), out DateTimeUnit? field)
            && (field == DateTimeUnit.Year || field == DateTimeUnit.Month || field == DateTimeUnit.Day
                || field == DateTimeUnit.Hour || field == DateTimeUnit.Minute || field == DateTimeUnit.Second))
        {
            state.Next();
            return field;
        }
        return null;
    }

    protected static uint? ParseOptionalLength(ParserState state, uint min = 0, uint max = uint.MaxValue)
    {
        return ParseOptionalSimplePrecision(state, min, max, "length");
    }

    protected static uint ParseLength(ParserState state, uint min = 0, uint max = uint.MaxValue)
    {
        return ParseSimplePrecision(state, min, max, "length");
    }

    protected static NumericLength? ParseOptionalNumericLength(ParserState state)
    {
        if (!state.ConsumeTokenIs<ParenOpen>())
        {
            return null;
        }
        uint precision = ValueParser.ParseLiteralUInt(state);

        if (!state.ConsumeTokenIs<Comma>())
        {
            return new NumericLength.Precision(precision);
        }

        uint scale = ValueParser.ParseLiteralUInt(state);
        state.ExpectRightParen();

        return new NumericLength.PrecisionScale(precision, scale);
    }

    protected virtual DataType ParseBoolean()
    {
        return new DataType.Boolean();
    }

    protected virtual DataType ParseTinyInt(ParserState state)
    {
        return new DataType.TinyInt();
    }

    protected virtual DataType ParseInteger(ParserState state)
    {
        return new DataType.Int();
    }

    protected virtual DataType ParseBigInt(ParserState state)
    {
        return new DataType.BigInt();
    }

    protected virtual DataType ParseDecimal(ParserState state)
    {
        NumericLength? numLength = ParseOptionalNumericLength(state);
        return new DataType.Decimal(numLength);
    }

    protected virtual DataType ParseFloat(ParserState state)
    {
        NumericLength? numLength = ParseOptionalNumericLength(state);
        return new DataType.Float(numLength);
    }

    protected virtual DataType ParseDouble(ParserState state)
    {
        NumericLength? numLength = ParseOptionalNumericLength(state);
        return new DataType.Double(numLength);
    }

    protected virtual DataType ParseCharacter(ParserState state)
    {
        return state.ParseKeyword(Keyword.VARYING) ? ParseVarchar(state) : ParseChar(state);
    }

    protected virtual DataType ParseChar(ParserState state)
    {
        uint? length = ParseOptionalLength(state);
        return new DataType.Char(length);
    }

    protected virtual DataType ParseVarchar(ParserState state)
    {
        uint? length = ParseOptionalLength(state);
        return new DataType.Varchar(length);
    }

    protected virtual DataType ParseNationalChar(ParserState state)
    {
        uint? length = ParseOptionalLength(state);
        return new DataType.NationalChar(length);
    }

    protected virtual DataType ParseNationalVarchar(ParserState state)
    {
        uint? length = ParseOptionalLength(state);
        return new DataType.NationalVarchar(length);
    }

    protected virtual DataType ParseText(ParserState state)
    {
        return new DataType.Text();
    }

    private static DataType.Enum ParseEnum(ParserState state)
    {
        return new DataType.Enum(state.ParseParenthesizedCommaSeparated(ValueParser.ParseLiteralString, false));
    }

    private static DataType.Set ParseSet(ParserState state)
    {
        return new DataType.Set(state.ParseParenthesizedCommaSeparated(ValueParser.ParseLiteralString, false));
    }

    public virtual DataType ParseDataType(ParserState state)
    {
        Token token = state.Next();
        Word word = (token as Word) ?? throw ParserState.ExpectedException("data_type".Italic(), token);

        return word.Keyword switch
        {
            Keyword.BOOLEAN or Keyword.BOOL => ParseBoolean(),
            Keyword.INT or Keyword.INTEGER => ParseInteger(state),
            Keyword.TINYINT => ParseTinyInt(state),
            Keyword.BIGINT => ParseBigInt(state),
            Keyword.DECIMAL or Keyword.NUMERIC => ParseDecimal(state),
            Keyword.CHAR => ParseChar(state),
            Keyword.NCHAR => ParseNationalChar(state),
            Keyword.CHARACTER => ParseCharacter(state),
            Keyword.VARCHAR => ParseVarchar(state),
            Keyword.NVARCHAR => ParseNationalVarchar(state),
            Keyword.TEXT => ParseText(state),
            Keyword.DOUBLE => ParseDouble(state),
            Keyword.FLOAT => ParseFloat(state),
            Keyword.ENUM => ParseEnum(state),
            Keyword.SET => ParseSet(state),
            _ => throw ParserState.ExpectedException("data_type".Italic(), word),
        };
    }

    public virtual DataTypeReference ParseDataTypeReference(ParserState state)
    {
        DataTypeReference reference;
        if (state.TryGetPseudoKeyword(out string _, out Keyword keyword) && IsDataTypeKeyword(keyword))
        {
            reference = new DataTypeReference.BuiltIn(ParseDataType(state));
        }
        else
        {
            reference = ParseNamedTypeReference(state);
        }
        return ParseArraySuffix(state, reference);
    }

    private DataTypeReference.Named ParseNamedTypeReference(ParserState state)
    {
        return new DataTypeReference.Named(parser.ComponentParser.ParseObjectName(state, "data_type"));
    }

    public virtual DataTypeReference ParseDeclarationDataTypeReference(ParserState state)
    {
        if (state.PgPl)
        {
            if (state.Peek() is PositionalParameterToken && state.PeekNth(1) is Modulo)
            {
                PositionalParameter parameter = ExpressionParser.ParsePositionalParameterValue(state);
                state.ExpectToken<Modulo>();
                state.ExpectKeyword(Keyword.TYPE);
                return ParseArraySuffix(state, new DataTypeReference.PgParameterTypeOf(parameter));
            }
            if (IsPgAnchoredTypeReferenceAhead(state))
            {
                return ParseArraySuffix(state, ParsePgAnchoredTypeReference(state, allowRowType: true));
            }
        }
        return ParseDataTypeReference(state);
    }

    public virtual DataTypeReference ParseRoutineDataTypeReference(ParserState state, bool allowPgTypeOf = true)
    {
        if (state.PgAny)
        {
            if (allowPgTypeOf && IsPgAnchoredTypeReferenceAhead(state))
            {
                return ParseArraySuffix(state, ParsePgAnchoredTypeReference(state, allowRowType: false));
            }
            if (state.TryGetPseudoKeyword(out string text, out Keyword _, false)
                && PgPseudoType.TryParse(text, out PgPseudoType? pseudoType))
            {
                state.Next();
                return ParseArraySuffix(state, new DataTypeReference.PgPseudoType(pseudoType));
            }
        }
        if (state.TryGetPseudoKeyword(out _, out Keyword keyword) && IsNamedRoutineTypeKeyword(keyword))
        {
            return ParseArraySuffix(state, ParseNamedTypeReference(state));
        }
        return ParseDataTypeReference(state);
    }

    protected virtual bool IsNamedRoutineTypeKeyword(Keyword keyword) => false;

    private static bool IsPgAnchoredTypeReferenceAhead(ParserState state)
    {
        if (state.Peek() is not (Word or StringLiteral))
        {
            return false;
        }

        int tokenIndex = 1;
        while (state.PeekNth(tokenIndex) is Dot)
        {
            if (state.PeekNth(tokenIndex + 1) is not (Word or StringLiteral))
            {
                return false;
            }
            tokenIndex += 2;
        }
        return state.PeekNth(tokenIndex) is Modulo;
    }

    private DataTypeReference ParsePgAnchoredTypeReference(ParserState state, bool allowRowType)
    {
        ObjectName name = parser.ComponentParser.ParseObjectName(state, "data_type");
        state.ExpectToken<Modulo>();
        if (allowRowType && state.ParseKeyword(Keyword.ROWTYPE))
        {
            return new DataTypeReference.PgRowTypeOf(name);
        }
        state.ExpectKeyword(Keyword.TYPE);
        return new DataTypeReference.PgTypeOf(name);
    }

    private static DataTypeReference ParseArraySuffix(ParserState state, DataTypeReference elementType)
    {
        bool useArrayKeyword = state.ParseKeyword(Keyword.ARRAY);
        if (!useArrayKeyword && !state.PeekIs<BracketOpen>())
        {
            return elementType;
        }
        SqlValueList<DataTypeReference.Array.Dimension> dimensions = [];
        if (useArrayKeyword)
        {
            if (state.ConsumeTokenIs<BracketOpen>())
            {
                dimensions.Add(new DataTypeReference.Array.Dimension(ValueParser.ParseBoundedUInt(state, max: int.MaxValue, label: "array_length")));
                state.ExpectToken<BracketClose>();
            }
        }
        else
        {
            while (state.ConsumeTokenIs<BracketOpen>())
            {
                dimensions.Add(new DataTypeReference.Array.Dimension(state.PeekIs<BracketClose>() ? null : ValueParser.ParseBoundedUInt(state, max: int.MaxValue, label: "array_length")));
                state.ExpectToken<BracketClose>();
            }
        }
        return new DataTypeReference.Array(elementType, dimensions) { UseArrayKeyword = useArrayKeyword };
    }

    // Returns true for any keyword that can open a typed-string expression (TYPE 'literal').
    public virtual bool IsDataTypeKeyword(Keyword? keyword)
    {
        return keyword is
        Keyword.BOOLEAN or Keyword.BOOL or
        Keyword.INT or Keyword.INTEGER or
        Keyword.TINYINT or Keyword.BIGINT or
        Keyword.DECIMAL or Keyword.NUMERIC or
        Keyword.CHAR or Keyword.CHARACTER or Keyword.NCHAR or Keyword.VARCHAR or Keyword.NVARCHAR or
        Keyword.TEXT or Keyword.DOUBLE or Keyword.FLOAT or
        Keyword.ENUM or Keyword.SET;
    }

    public virtual bool IsDataTypeStart(Token token)
    {
        return token is Word word && IsDataTypeKeyword(word.Keyword);
    }

    public virtual DataType ParseDataTypeForConvert(ParserState state)
    {
        return ParseDataType(state);
    }

    public virtual DataTypeReference ParseDataTypeReferenceForConvert(ParserState state)
    {
        return ParseDataTypeReference(state);
    }
}
